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
/// المسارُ الذي يقررُ «هل بلغَ الكتابةَ؟» لا يقرِّرُهُ المتصلُ بهِ وحدَهُ: نقطةُ Delete في
/// اللوحةِ كانتْ ترمي القيمةَ المنطقيةَ أرضاً فتُحصي عميلاً محذوفاً وبطاقَتُهُ في radcheck
/// حيّةٌ تَقبلُ الدخولَ بلا فاتورةٍ ولا شاشةٍ تُمسكُها، والتجديدُ كانَ يقولُ «تمَّ» وسطرُ
/// Expirationِ لم يَصلْ. وبلغَ ذلكَ طبقةَ الفصلِ نفسِها: «DisconnectUserَ» كانَ يُغلقُ
/// radacctَ ويُلقي بردِّ DisableUserِ أرضاً فيردُّ صواباً دائماً ولو بقيَ البابُ مفتوحاً.
/// الكسرُ هنا لا يظهرُ إلا حينَ تُرفَضُ الكتابةُ، فقيسَ على MySQL رَميٍّ:
/// مع الجدولِ يردّ true ويُكتبُ السطرُ، وبلاهُ يردّ false ويُبقي السطرَ القديمَ — لا استثناءً
/// يصلُ إلى المتصلِ ولا «صوابٌ» مُفترَضٌ. بهذا تكونُ الحواجزُ المضافةُ في Controllers مبنيةً
/// على إشارةٍ لا على زينةٍ، ويكونُ «غيرُ قابلٍ للقراءةِ» حالةً ثالثةً لا «لا بطاقةَ».
/// وأُضيفَ طبقتا الإنشاءِ والحذفِ النهائيِّ: كانتْ نتيجةُ CreateUserِ تُطبعُ في Console
/// والردُّ يقولُ «أُضيفَ إلى RADIUS»، وكانتْ DeleteUserُ تُرمى وحذفُ Clients يُضاءُ أخضرَ
/// وبطاقَتُهُ حيّةٌ لا صاحبَ لها.
/// </summary>
public sealed class RadiusWriteFailureTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _ConnectionString = "";

    public RadiusWriteFailureTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_radiuswrite_test_{Guid.NewGuid():N}";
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

        _ConnectionString = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = _databaseName }.ToString();
        await using var radius = new MySqlConnection(_ConnectionString);
        await radius.OpenAsync();
        foreach (var statement in RadiusSchemaStatements())
            await ExecuteAsync(radius, statement);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_ConnectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    [MySqlFact]
    public async Task DisableUser_IsTrueAndWritesRejectWhileTheTableIsThere()
    {
        const string user = "write-ok@sham.net";
        var radius = Service();

        Assert.True(await radius.DisableUser(user));
        Assert.Equal("Reject", await ValueOfAsync(user, "Auth-Type"));
    }

    [MySqlFact]
    public async Task DisableUser_ReportsFailureWhenTheCardCannotBeWritten()
    {
        const string user = "write-blocked@sham.net";
        var radius = Service();

        Assert.True(await radius.DisableUser(user));
        await DropRadcheck();

        // الصمتُ هنا حذفٌ لعميلٍ وبطاقةٌ تظلُ تَقبلُ الدخولَ بعدَهُ: الإشارةُ تصلُ false،
        // ولا استثناءَ يتصاعدُ إلى المتصلِ فيبقى الموظفُ لا يدري أن الحذفَ لم يكتملْ.
        Assert.False(await radius.DisableUser(user));
    }

    [MySqlFact]
    public async Task DisconnectUser_ReportsFailureWhenTheRejectRowCannotBeWritten()
    {
        const string user = "write-cut@sham.net";
        var radius = Service();

        // كانَ الردُّ صوابًاً دائماً: الحلقةُ تسمعُ «فُصلَ وعُطِّلَ» وسطرُ الرفضِ لم
        // يَصلْ، فيبقى البابُ مفتوحاً واللوحةُ تقولُ موقوفاً.
        Assert.True(await radius.DisconnectUser(user));
        Assert.Equal("Reject", await ValueOfAsync(user, "Auth-Type"));
        await DropRadcheck();

        Assert.False(await radius.DisconnectUser(user));
    }

    [MySqlFact]
    public async Task DisconnectUser_CloseOnly_DoesNotAskTheCardForAnything()
    {
        const string user = "write-close@sham.net";
        var radius = Service();

        Assert.True(await radius.DisableUser(user));
        await DropRadcheck();

        // «أغلِقِ الجلسةَ فقط» لا تلمسُ radcheck، ففقدانُ الطاولةِ لا يجعلُ الردَّ
        // كاذباً — وإلا صارَ تغييرُ السرعةِ يُعلِنُ فشلاً لا سببَ له.
        Assert.True(await radius.DisconnectUser(user, disableUser: false));
    }

    [MySqlFact]
    public async Task UpdateExpiration_ReportsFailureWhenTheCardCannotBeWritten()
    {
        const string user = "write-belt@sham.net";
        var radius = Service();

        Assert.True(await radius.UpdateExpiration(user, new DateTime(2030, 1, 5, 12, 0, 0)));
        Assert.Equal("05 Jan 2030 12:00:00", await ValueOfAsync(user, "Expiration"));
        await DropRadcheck();

        Assert.False(await radius.UpdateExpiration(user, new DateTime(2031, 6, 1, 0, 0, 0)));
    }

    [MySqlFact]
    public async Task HasAccount_WhenUnreadableIsUnknownNotAbsent()
    {
        const string user = "write-unknown@sham.net";
        var radius = Service();

        var before = await radius.HasAccountAsync(user);
        Assert.True(before.Known);

        await DropRadcheck();

        // «لا بطاقةَ» و«لا تُقرَأُ» حالتانِ: الثانيةُ تنبيهٌ لا ضوءٌ أخضرُ، وإلا مرَّ حذفٌ
        // ييتّمُ بطاقةً حيّةً لأنَّ أحداً لم يستطعْ أن يسألَ.
        var after = await radius.HasAccountAsync(user);
        Assert.False(after.Known);
        Assert.False(after.Exists);
    }

    [MySqlFact]
    public async Task CreateUser_ReportsFailureWhenTheCardCannotBeWritten()
    {
        const string user = "write-new@sham.net";
        var radius = Service();

        Assert.True(await radius.CreateUser(user, "25846913", "8M/8M", new DateTime(2030, 1, 5, 12, 0, 0)));
        Assert.Equal("25846913", await ValueOfAsync(user, "Cleartext-Password"));
        Assert.NotNull(await RateOfAsync(user));
        await DropRadcheck();

        // الإنشاءُ أوسعُ عملٍ يدويٍّ في اللوحةِ: كانَ الردُّ يُكتبُ في Console واللوحةُ
        // تقولُ «أُضيفَ إلى RADIUS» فلا يعرفُ الموظفُ أن الصفَّ بلا بطاقةٍ حتى يتصلَ المشتركُ.
        Assert.False(await radius.CreateUser("write-late@sham.net", "14725836", "4M/4M", null));
    }

    [MySqlFact]
    public async Task DeleteUser_ReportsFailureWhenTheCardCannotBeWritten()
    {
        const string user = "write-gone@sham.net";
        var radius = Service();

        Assert.True(await radius.CreateUser(user, "36925814", "10M/10M", null));
        await DropRadcheck();

        // الحذفُ النهائيُّ كنسَ Clients ثمَّ ألقى بالردِّ أرضاً: تبقى البطاقةُ حيّةً بلا
        // صاحبٍ، وهوَ حالٌ يُعَدُّ في §9 يتيماءً مفتوحةً لا تنبهُ إليها شاشةٌ.
        Assert.False(await radius.DeleteUser(user));
    }

    [MySqlFact]
    public async Task DeleteUser_LeavesNoRowsAndIsTrueWhenTheCardIsThere()
    {
        const string user = "write-clean@sham.net";
        var radius = Service();

        Assert.True(await radius.CreateUser(user, "96325874", "2M/2M", null));
        Assert.True(await radius.DeleteUser(user));

        // الصفرُ هنا معنى الحذفِ: لا سطرَ في radcheck ولا في radreply ولا في radusergroup،
        // فبقيَ واحدٌ منها حسابٌ حيٌّ باسمٍ لا يعرفُهُ أحدٌ.
        Assert.Null(await ValueOfAsync(user, "Cleartext-Password"));
        Assert.Equal(0, await CardRowsAsync(user));
    }

    private RadiusService Service()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _ConnectionString }).Build();
        return new RadiusService(configuration, NullLogger<RadiusService>.Instance);
    }

    private async Task DropRadcheck()
    {
        await using var connection = new MySqlConnection(_ConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, "DROP TABLE radcheck");
    }

    private async Task<string?> ValueOfAsync(string username, string attribute)
    {
        await using var connection = new MySqlConnection(_ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "SELECT value FROM radcheck WHERE username=@u AND attribute=@a LIMIT 1", connection);
        command.Parameters.AddWithValue("@u", username);
        command.Parameters.AddWithValue("@a", attribute);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private async Task<string?> RateOfAsync(string username)
    {
        await using var connection = new MySqlConnection(_ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "SELECT value FROM radreply WHERE username=@u AND attribute='Mikrotik-Rate-Limit' LIMIT 1", connection);
        command.Parameters.AddWithValue("@u", username);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private async Task<int> CardRowsAsync(string username)
    {
        await using var connection = new MySqlConnection(_ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "SELECT (SELECT COUNT(*) FROM radcheck WHERE username=@u)" +
            " + (SELECT COUNT(*) FROM radreply WHERE username=@u)" +
            " + (SELECT COUNT(*) FROM radusergroup WHERE username=@u)", connection);
        command.Parameters.AddWithValue("@u", username);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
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
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL radius-write tests.";
        }
    }
}
