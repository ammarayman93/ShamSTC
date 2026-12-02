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
/// «ويكونُ حسبَ السرعةِ المحددةِ» لا تُقرَّرُ في الباقةِ بل في السطرِ الذي يكتبُهُ البرنامجُ
/// في radreply. كانَ الفراغُ في تلكِ السلسلةِ يورثُ «1M/1M» بلا سطرِ خطأٍ: بطاقةٌ بلا سرعةٍ
/// تُنزِلُ مشتركَ العشرينَ ميغا إلى ميغا واحدةٍ عندَ أيِّ إعادةِ بناءٍ (كلمةِ مرورٍ أو تفعيلٍ)
/// وحلقتُها تُمسحُ قبلَ أن يُقرأَ النصُّ، فالفشلُ المتأخرُ يتركُ العميلَ بلا بطاقةٍ أصلاً.
/// هذه الاختباراتُ تقيسُ البابَينِ على MySQL رميةٍ: لا كتابةَ مع فراغٍ، ولا مسحَ قبلَ تحقّقٍ.
/// </summary>
public sealed class PlanSpeedProvisioningTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _ConnectionString = "";

    public PlanSpeedProvisioningTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_planspeed_test_{Guid.NewGuid():N}";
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
    public async Task BlankPlanSpeed_LeavesTheExistingCardAndItsRateAlone()
    {
        const string user = "speed-blank@sham.net";
        var radius = Service();

        Assert.True(await radius.CreateUser(user, "pass1", "8Mb/s"));
        Assert.Equal("8M/8M", await RateOf(user));

        // السرعةُ الفارغةُ ليست «ميغاً واحدةً»: لا كتابةٌ ولا ترقيةٌ ولا تخفيضٌ.
        Assert.False(await radius.CreateUser(user, "pass2", ""));
        Assert.Equal("8M/8M", await RateOf(user));

        // المسارُ الأخطرُ: حلقةُ إعادةِ بناءِ كلمةِ المرورِ كانت تمسحُ البطاقةَ ثم تفشلُ،
        // فيبقى العميلُ بلا radcheckَ ولا radreplyَ وهو في اللوحةِ «نشِطٌ».
        Assert.False(await radius.UpdateSpeed(user, null));
        Assert.Equal("8M/8M", await RateOf(user));
        Assert.Equal("pass1", await ValueOfAsync("radcheck", user, "Cleartext-Password"));
    }

    [MySqlFact]
    public async Task PlanSpeed_WritesTheRateTheRouterWillSee()
    {
        const string user = "speed-real@sham.net";
        Assert.True(await Service().CreateUser(user, "pass1", "20M"));
        Assert.Equal("20M/20M", await RateOf(user));

        // غيرُ المتماثلةِ تبقى كما هي — فرفعُ التنزيلِ لا يرفعُ الرفعَ معه.
        Assert.True(await Service().UpdateSpeed(user, "5M/20M"));
        Assert.Equal("5M/20M", await RateOf(user));
    }

    [Fact]
    public void RateParser_HasNoSilentFloorAndRejectsWhatRouterOSWouldGuess()
    {
        Assert.Throws<ArgumentException>(() => RadiusService.NormalizeRateOrThrow(null));
        Assert.Throws<ArgumentException>(() => RadiusService.NormalizeRateOrThrow("   "));
        Assert.Throws<ArgumentException>(() => RadiusService.NormalizeRateOrThrow("abc"));
        Assert.Throws<ArgumentException>(() => RadiusService.NormalizeRateOrThrow("0M"));
        Assert.Throws<ArgumentException>(() => RadiusService.NormalizeRateOrThrow("8M/"));

        Assert.Equal("2M/2M", RadiusService.NormalizeRateOrThrow("2Mb/s"));
        Assert.Equal("16M/16M", RadiusService.NormalizeRateOrThrow("16"));
        Assert.Equal("5M/20M", RadiusService.NormalizeRateOrThrow("5M/20M"));
        Assert.Equal("1024k/1024k", RadiusService.NormalizeRateOrThrow("1024 Kbps"));
        Assert.Equal("1000M/1000M", RadiusService.NormalizeRateOrThrow("1G"));
    }

    private RadiusService Service()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _ConnectionString }).Build();
        return new RadiusService(configuration, NullLogger<RadiusService>.Instance);
    }

    private async Task<string?> RateOf(string username) =>
        await ValueOfAsync("radreply", username, "Mikrotik-Rate-Limit");

    private async Task<string?> ValueOfAsync(string table, string username, string attribute)
    {
        await using var connection = new MySqlConnection(_ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            $"SELECT value FROM {table} WHERE username=@u AND attribute=@a LIMIT 1", connection);
        command.Parameters.AddWithValue("@u", username);
        command.Parameters.AddWithValue("@a", attribute);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// مخططُ RADIUS من الملفِّ نفسِهِ الذي يطبّقُهُ `03-radius-schema.sh` على القاعدةِ الحيّةِ،
    /// مع إعادةِ توجيهِ USE إلى الرميةِ — فما يُقاسُ هنا هو نفسُ ما يعملُ هناك.
    /// </summary>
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
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL plan-speed tests.";
        }
    }
}
