using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الحصةُ التي تُقرَّرُ في الباقةِ لا تُطبَّقُ إلّا بسطرٍ في radreply وقياسٍ في radacct.
/// هذا الملفُ يقيسُ القناتينِ على MySQL رميةٍ بمخطّطِ النشرِ نفسِهِ:
/// السقفُ الثلاثينيُّ البتِّ إن كُتِبَ مُقلَّصاً قطعَ المشتركَ في أوّلِ يومِهِ، والقياسُ
/// إن عدَّ الجلسةَ كلَّها بدلَ قسطِها أكلَ دورةً سابقةً في الحاليةِ فقطعَ بريئاً —
/// وكلاهما يمرُّ بلا خطأٍ في اللوحةِ ويظهرُ في الشبكةِ فقطعٌ لا يفهمُهُ أحد.
/// </summary>
public sealed class PlanQuotaRadiusTests : IAsyncLifetime
{
    private const long GB = 1024L * 1024 * 1024;

    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";

    public PlanQuotaRadiusTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_quotatest_{Guid.NewGuid():N}";
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_serverConnectionString)) return;

        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using (var connection = new MySqlConnection(admin.ToString()))
        {
            await connection.OpenAsync();
            await ExecAsync(connection,
                $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
        }

        _connectionString = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = _databaseName }.ToString();
        await using var radius = new MySqlConnection(_connectionString);
        await radius.OpenAsync();
        foreach (var statement in RadiusSchemaStatements())
            await ExecAsync(radius, statement);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    // ===== القناةُ الأولى: السقفُ في radreply =====

    [MySqlFact]
    public async Task AQuotaThatFitsIsWrittenAndABiggerOneIsNot()
    {
        const string user = "quota-ceiling@sham.net";
        var radius = Service();

        Assert.True(await radius.UpdateQuota(user, 3 * GB));
        Assert.Equal("3221225472", await CeilingOf(user));

        // ثلاثونَ غيغابايتاً لا تدخُلُ الوعاءَ الثلاثينيَّ: لا سطرَ أصلاً، لا سطرٌ صغير.
        Assert.True(await radius.UpdateQuota(user, 30 * GB));
        Assert.Null(await CeilingOf(user));

        // بلا حصةٍ = بلا بابٍ مُغلَق: الصفرُ عندَ بعضِ الإصداراتِ قطعٌ لا إطلاق.
        Assert.True(await radius.UpdateQuota(user, null));
        Assert.Null(await CeilingOf(user));
    }

    [MySqlFact]
    public async Task TheOlderSpellingOfTheCeilingIsClearedWithTheNew()
    {
        const string user = "quota-gigawords@sham.net";

        // صيغةٌ قديمةٌ كتبتِ الجزءَ الأعلى من الرقمِ وحدَهُ تبقى حيّةً فتُقرَأُ الحصةُ
        // أكبرَ مما هي، والقطعُ لا يأتي أبداً — فمسحُ الاسمِ وحدَهُ لا يكفي.
        await InsertAsync("radreply", user, "Mikrotik-Total-Limit-Gigawords", "2");
        Assert.True(await Service().UpdateQuota(user, 2 * GB));

        Assert.Equal("2147483648", await ValueOfAsync("radreply", user, "Mikrotik-Total-Limit"));
        Assert.Null(await ValueOfAsync("radreply", user, "Mikrotik-Total-Limit-Gigawords"));
    }

    [MySqlFact]
    public async Task TheCardIsBuiltWithItsQuotaBecauseRebuildWipesRadreply()
    {
        const string user = "quota-card@sham.net";
        var radius = Service();

        Assert.True(await radius.CreateUser(user, "pass1", "20M", null, 2));
        Assert.Equal("20M/20M", await ValueOfAsync("radreply", user, "Mikrotik-Rate-Limit"));
        Assert.Equal("2147483648", await CeilingOf(user));

        // بطاقةٌ من باقةٍ بلا حصةٍ لا تتركُ سقفاً من البطاقةِ القديمة: إعادةُ البناءِ
        // تمسحُ radreply، فلو نُقِلَتِ الحصةُ وحدها بقيَ سقفُ دورةٍ مضتْ حيّاً.
        Assert.True(await radius.CreateUser(user, "pass2", "20M", null, null));
        Assert.Null(await CeilingOf(user));
    }

    // ===== القناةُ الثانية: القياسُ على radacct =====

    [MySqlFact]
    public async Task ASessionAcrossTheBoundaryCountsItsSliceNotItsWhole()
    {
        var from = new DateTime(2026, 1, 2, 0, 0, 0);
        var to = from.AddDays(1);
        const string user = "quota-prorate";

        // (بدايةٌ، إيقافٌ، تحديثٌ، سحبٌ، دفعٌ، القسطُ المرتقَبُ من النافذة)
        var rows = new (DateTime Start, DateTime? Stop, DateTime? Update, long In, long Out, long Expected)[]
        {
            (from.AddHours(1), from.AddHours(2), from.AddHours(2), 1000, 500, 1500),
            (from.AddDays(-1), from.AddDays(3), from.AddDays(3), 2000, 2000, 1000),
            (from.AddDays(2), from.AddDays(2).AddHours(1), from.AddDays(2).AddHours(1), 9000, 9000, 0),
            (from.AddHours(22), null, from.AddHours(23), 300, 300, 600),
            (from, from, from, 10, 20, 30),
        };

        long total = 0;
        foreach (var r in rows)
        {
            await SeedSessionAsync(user, r.Start, r.Stop, r.Update, r.In, r.Out);
            total += r.Expected;
        }

        Assert.Equal(total, await Service().GetPeriodBytesAsync(user, from, to));
    }

    [MySqlFact]
    public async Task EverySpellingOfTheIdentityFeedsOneNumber()
    {
        var from = new DateTime(2026, 3, 1, 0, 0, 0);
        var to = from.AddDays(7);

        // الراوترُ قد يُرسِلُ الاسمَ مجرَّداً والبطاقةُ مقيَّدةٌ Realm، أو العكس، أو
        // realmٌ ثالثٌ لم تكتبِهِ البطاقةُ قطّ. من عدَّ صيغةً واحدةً قرأَ صفرَ مشتركٍ
        // يأكلُ حصَّتَهُ فترَكَهُ حيّاً لأنَّ العددَ كذب.
        await SeedSessionAsync("quota-realm@sham.net", from.AddHours(1), from.AddHours(2), from.AddHours(2), 400, 600);
        await SeedSessionAsync("quota-realm", from.AddHours(3), from.AddHours(4), from.AddHours(4), 100, 100);
        await SeedSessionAsync("quota-realm@mesh.net", from.AddHours(5), from.AddHours(6), from.AddHours(6), 50, 50);

        Assert.Equal(1300L, await Service().GetPeriodBytesAsync("quota-realm@sham.net", from, to));
        Assert.Equal(1300L, await Service().GetPeriodBytesAsync("quota-realm", from, to));
    }

    [MySqlFact]
    public async Task NoSessionsIsAZeroReadingNotAnUnreadOne()
    {
        var from = new DateTime(2026, 5, 1, 0, 0, 0);
        Assert.Equal(0L, await Service().GetPeriodBytesAsync("quota-nobody", from, from.AddDays(1)));

        // نافذةٌ مقلوبةٌ أو فارغةٌ لا تُرجِعُ «لم تُقرَأ»: الرقيبُ يُبقِي المشتركَ حيّاً
        // على null ويقطَعُ على صفر، فخلطُ الواجبةِ بالمستحيلةِ يقطعُ أو يُبقِي بلا سببٍ.
        Assert.Equal(0L, await Service().GetPeriodBytesAsync("quota-nobody", from, from));
        Assert.Equal(0L, await Service().GetPeriodBytesAsync("quota-nobody", from, from.AddDays(-1)));
    }

    // ===== العتاد =====

    private RadiusService Service()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _connectionString }).Build();
        return new RadiusService(configuration, NullLogger<RadiusService>.Instance);
    }

    private async Task<string?> CeilingOf(string username) =>
        await ValueOfAsync("radreply", username, "Mikrotik-Total-Limit");

    private async Task SeedSessionAsync(string username, DateTime start, DateTime? stop,
        DateTime? update, long inputOctets, long outputOctets)
    {
        const string sql = @"INSERT INTO radacct
            (acctsessionid, acctuniqueid, username, nasipaddress, acctstarttime,
             acctupdatetime, acctstoptime, acctsessiontime, acctinputoctets, acctoutputoctets)
            VALUES (@s,@q,@n,'10.50.0.1',@st,@up,@sp,@sec,@in,@out)";

        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        var id = Guid.NewGuid().ToString("N");
        command.Parameters.AddWithValue("@s", $"QUOTA-{id}");
        command.Parameters.AddWithValue("@q", id);
        command.Parameters.AddWithValue("@n", username);
        command.Parameters.AddWithValue("@st", start);
        command.Parameters.AddWithValue("@up", (object?)update ?? start);
        command.Parameters.AddWithValue("@sp", (object?)stop ?? DBNull.Value);
        command.Parameters.AddWithValue("@sec", stop.HasValue ? (stop.Value - start).TotalSeconds : 0);
        command.Parameters.AddWithValue("@in", inputOctets);
        command.Parameters.AddWithValue("@out", outputOctets);
        await command.ExecuteNonQueryAsync();
    }

    private async Task InsertAsync(string table, string username, string attribute, string value)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            $"INSERT INTO {table} (username, attribute, op, value) VALUES (@u,@a,':=',@v)", connection);
        command.Parameters.AddWithValue("@u", username);
        command.Parameters.AddWithValue("@a", attribute);
        command.Parameters.AddWithValue("@v", value);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<string?> ValueOfAsync(string table, string username, string attribute)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            $"SELECT value FROM {table} WHERE username=@u AND attribute=@a LIMIT 1", connection);
        command.Parameters.AddWithValue("@u", username);
        command.Parameters.AddWithValue("@a", attribute);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private static async Task ExecAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>مخطّطُ RADIUS من ملفِّ النشرِ نفسِهِ، مُعادُ توجيهِ USE إلى القاعدةِ الرميّة.</summary>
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
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL quota tests.";
        }
    }
}
