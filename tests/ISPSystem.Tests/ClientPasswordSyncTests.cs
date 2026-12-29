using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// نصفُ رفضِ الدخولِ في الإنتاجِ ليسَ خللاً في السلكِ بل في سطرِ الكلمةِ نفسِه: البطاقةُ
/// تحملُ سرّاً واحداً مُوحِّداً والمشتركُ يكتبُ ما أُعطيَ يومَ التركيبِ. كانتِ اللوحةُ تعرفُ
/// طريقاً واحداً للكتابةِ — «إعادةُ تعيينٍ» تخترعُ رقماً عشوائياً — فلا وسيلةَ لتسويةِ
/// بطاقةٍ على السرِّ المعروفِ إلّا يدٌ في القاعدةِ تكتبُ البصمةَ وتنسى radcheck، أو العكسُ.
/// لذلكَ يُثبَتُ هنا أمرانِ: أنَّ القيمةَ الحرفيّةَ تصلُ إلى سطرِها ولا تمسُّ جاراتِها
/// (وإلا صارَ تصحيحُ سرٍّ إسقاطاً للسرعةِ أو للحصةِ أو للانتهاءِ بصمتٍ)، وأنَّ البابَ
/// الجديدَ لا يُفتحُ لغيرِ الإدارةِ ولا يُرجعُ الكلمةَ ولا يدعُها في سجلٍّ — فالذي أرسلَها
/// يعرفُها، ومن لا يعرفُها لا يحتاجُ أن يقرأَها من الردِّ.
/// </summary>
public sealed class ClientPasswordSyncTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";

    public ClientPasswordSyncTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_pw_sync_{Guid.NewGuid():N}";
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_serverConnectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using (var connection = new MySqlConnection(admin.ToString()))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection,
                $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
        }

        _connectionString = new MySqlConnectionStringBuilder(_serverConnectionString)
        {
            Database = _databaseName
        }.ToString();

        await using var db = new MySqlConnection(_connectionString);
        await db.OpenAsync();
        foreach (var statement in RadiusSchemaStatements())
            await ExecuteAsync(db, statement);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    [MySqlFact]
    public async Task ChangePassword_WritesTheNamedValueNotAGeneratedOne()
    {
        const string user = "pw-sync@sham.net";
        var radius = Service();

        Assert.True(await radius.CreateUser(user, "11111", "4M/4M", new DateTime(2031, 3, 1, 12, 0, 0)));
        Assert.True(await radius.ChangePassword(user, "40815"));

        // القيمةُ الحرفيّةُ هي المقياسُ، لا «نجاحُ العمليةِ»: مسارٌ يولّدُ رقماً ويُبلِغُ
        // أنَّ الكتابةَ تمتْ يتركُ المشتركَ على بابٍ لا يفتحُهُ إلا رقمٌ لا يعرفُهُ أحدٌ.
        Assert.Equal("40815", await ValueOfAsync(user, "Cleartext-Password"));
    }

    [MySqlFact]
    public async Task ChangePassword_KeepsTheOtherCardRowsAlive()
    {
        const string user = "pw-keeps@sham.net";
        var radius = Service();

        Assert.True(await radius.CreateUser(user, "22222", "20M/20M", new DateTime(2031, 5, 1, 12, 0, 0)));
        var expirationBefore = await ValueOfAsync(user, "Expiration");
        Assert.False(string.IsNullOrWhiteSpace(expirationBefore));

        Assert.True(await radius.ChangePassword(user, "51597"));

        // كانتْ CreateUserُ تَمسحُ البطاقةَ كلَّها وتعيدُ بناءَ ما تعرفُهُ وحدَهُ، فيخرجُ
        // تصحيحُ سرٍّ من بطاقةِ عشرينَ ميغا بأُلفٍ صامتةٍ وبلا تاريخِ انتهاءٍ.
        Assert.Equal("51597", await ValueOfAsync(user, "Cleartext-Password"));
        Assert.Equal(expirationBefore, await ValueOfAsync(user, "Expiration"));
        Assert.Equal("20M/20M", await RateOfAsync(user));
        Assert.Equal(1, await CountAsync(user, "Cleartext-Password"));
    }

    [MySqlFact]
    public async Task ChangePassword_OnAnAbsentCardIsFalseNotCrash()
    {
        var radius = Service();

        // «لا بطاقةَ» حالةٌ ثالثةٌ في المزامنةِ: اسمٌ في دفترِ المصدرِ لا يملكُ سطراً في
        // radcheck — لا يُنشَأُ له اعتمادٌ نصفُهُ سرٌّ ونصفُهُ لا شيء، ويُعدُّ في التقريرِ مفقوداً.
        Assert.False(await radius.ChangePassword("pw-ghost@sham.net", "77889"));
    }

    [MySqlFact]
    public async Task ChangePassword_WhenTheTableIsGoneIsFalseNotCrash()
    {
        const string user = "pw-blocked@sham.net";
        var radius = Service();

        Assert.True(await radius.CreateUser(user, "33333", "2M/2M", null));
        await DropRadcheck();

        Assert.False(await radius.ChangePassword(user, "91234"));
    }

    /// <summary>
    /// الضمانُ ثلاثيٌّ بعدَ م٤ من #422: البابُ يقرَأُ «clients.password.set»، ولا قائمةَ
    /// أدوارٍ على فعلِ الكتابةِ تُزيّنُهُ، ولا قالبَ يملِكُ الرمزَ — فاليدُ الواحدةُ هي
    /// الإدارةُ المتجاوزةُ، كما كانَ حالُ سطرِ «Admin» الذي حلَّ الرمزُ محلَّهُ.
    /// </summary>
    [Fact]
    public void TheExactWriteEndpoint_IsAdminOnly_AndNeverEchoesTheSecret()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "Controllers", "ClientsController.cs"));
        var start = source.IndexOf("[HttpPut(\"{id}/password\")]", StringComparison.Ordinal);
        Assert.True(start > 0, "منفذُ PUT /api/clients/{id}/password مفقودٌ — لا كاتبَ للسرِّ الحرفيِّ.");

        var action = source.Substring(start, source.IndexOf("\n        [Http", start + 10, StringComparison.Ordinal) > 0
            ? source.IndexOf("\n        [Http", start + 10, StringComparison.Ordinal) - start
            : Math.Min(3000, source.Length - start));

        OrdinalText.Has("[HasPermission(\"clients.password.set\")]", action);
        OrdinalText.Lacks("Roles =", action);
        Assert.DoesNotContain("clients.password.set",
            RoleListRatchetTests.SeedGrants().Values.SelectMany(codes => codes), StringComparer.Ordinal);
        OrdinalText.Lacks("password = dto.Password", action);
        OrdinalText.Lacks("password = set.NewPassword", action);
        Assert.Contains("radiusUpdated = set.RadiusSynced", action,
            StringComparison.Ordinal);
    }

    [Fact]
    public void TheSetPath_DoesNotCarryThePasswordBackToTheCaller()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "Services", "AuthSecurityService.cs"));

        // التوليدُ يُرجعُ الكلمةَ مرّةً واحدةً ليقرأَها الموظفُ، والضبطُ الحرفيُّ لا:
        // خاصيةُ NewPassword في مسارِ المزامنةِ يجبُ أن تظلَّ فارغةً.
        Assert.Contains("NewPassword = reveal ? newPassword : null", source, StringComparison.Ordinal);
        Assert.Contains(
            "ApplyClientPasswordAsync(clientId, password, via, \"SetPassword\", false)",
            source, StringComparison.Ordinal);
    }

    private RadiusService Service()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _connectionString }).Build();
        return new RadiusService(configuration, NullLogger<RadiusService>.Instance);
    }

    private async Task DropRadcheck()
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, "DROP TABLE radcheck");
    }

    private async Task<string?> ValueOfAsync(string username, string attribute)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "SELECT value FROM radcheck WHERE username=@u AND attribute=@a LIMIT 1", connection);
        command.Parameters.AddWithValue("@u", username);
        command.Parameters.AddWithValue("@a", attribute);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private async Task<int> CountAsync(string username, string attribute)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "SELECT COUNT(*) FROM radcheck WHERE username=@u AND attribute=@a", connection);
        command.Parameters.AddWithValue("@u", username);
        command.Parameters.AddWithValue("@a", attribute);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private async Task<string?> RateOfAsync(string username)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "SELECT value FROM radreply WHERE username=@u AND attribute='Mikrotik-Rate-Limit' LIMIT 1", connection);
        command.Parameters.AddWithValue("@u", username);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private IEnumerable<string> RadiusSchemaStatements()
    {
        var path = Path.Combine(RepositoryRoot(), "radius", "database", "radius_schema.sql");
        var sql = File.ReadAllText(path).Replace("\r\n", "\n").Replace("USE isp_system;", $"USE `{_databaseName}`;");
        var kept = new List<string>();
        foreach (var line in sql.Split('\n'))
            if (!line.TrimStart().StartsWith("--")) kept.Add(line);
        var statements = new List<string>();
        foreach (var chunk in string.Join("\n", kept).Split(';'))
            if (chunk.Trim().Length > 0) statements.Add(chunk.Trim());
        return statements;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !File.Exists(Path.Combine(directory.FullName, "radius", "database", "radius_schema.sql")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("radius/database/radius_schema.sql");
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL password-sync tests.";
        }
    }
}
