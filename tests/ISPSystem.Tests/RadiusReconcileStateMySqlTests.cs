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
/// الجردُ كلُّهُ يعتمدُ على قراءةٍ واحدةٍ: هل لهذه الهوية كلمةُ مرورٍ؟ هل عليها Auth-Type
/// Reject؟ وما سطرُ انتهائِها؟ لو قرأَتِ الاستعلاماتُ هذه الثلاثةَ خطأً، صارتِ المُصالحةُ
/// تكتبُ Reject على حيٍّ أو تتركُ ميتاً داخلَ الشبكةِ — ولا خطأَ يظهرُ في اللوحةِ، لأنَّ
/// السطرَ المكتوبَ هو الذي يقرّرُ. لذلك تُقاسُ القراءةُ هنا على MySQL رميةٍ بمخطّطِ
/// النشرِ نفسِهِ، لا على قائمةٍ اصطناعيةٍ تُسلَّمُ للخدمةِ.
///
/// القياسُ الذي دعا هذهِ الطبقةَ 2026-12-21: بطاقةٌ تقولُ موقوفاً وسطرُها في radcheck بلا
/// رفضٍ، فالحكمُ كلُّهُ معلَّقٌ على أنَّ MAX(attribute = 'Auth-Type' AND value = 'Reject')
/// يجيبُ بصوابٍ عندَ من له أسطرُ Auth-Type أخرى كـ Clear.
/// </summary>
public sealed class RadiusReconcileStateMySqlTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";

    public RadiusReconcileStateMySqlTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_recon_state_{Guid.NewGuid():N}";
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
    public async Task BulkReadSeparatesOpenRejectedAndDatelessIdentities()
    {
        await Row("rc-alive", "Cleartext-Password", ":=", "11111");
        await Row("rc-alive", "Expiration", ":=", "01 Feb 2027 10:00:00");
        await Row("rc-alive", "Simultaneous-Use", ":=", "1");

        await Row("rc-blocked", "Cleartext-Password", ":=", "22222");
        await Row("rc-blocked", "Auth-Type", ":=", "Reject");

        await Row("rc-onlysim", "Simultaneous-Use", ":=", "1");

        // Auth-Type := Clear ليس رفضاً: من عدَّ العمودَ وحدهُ «مرفوضاً» أيقنَ أنَّ الحيَّ
        // محجوبٌ، ثمَّ مدَّ يدَهُ يرفعُ عنه رفضاً غيرَ موجودٍ ويكتبُ في السجلِّ أنه أصلَحَ.
        await Row("rc-clear", "Cleartext-Password", ":=", "33333");
        await Row("rc-clear", "Auth-Type", ":=", "Clear");

        var states = (await Service().GetIdentityStatesAsync())
            .ToDictionary(s => s.Username, StringComparer.OrdinalIgnoreCase);

        Assert.True(states["rc-alive"].HasCredentials);
        Assert.False(states["rc-alive"].IsRejected);
        Assert.Equal("01 Feb 2027 10:00:00", states["rc-alive"].Expiration);

        Assert.True(states["rc-blocked"].IsRejected);
        Assert.True(states["rc-blocked"].HasCredentials);

        // أسطرٌ بلا كلمةِ مرورٍ: موجودةٌ في radcheck ولا تقبلُ مصادقةً — حكمٌ مستقلٌّ لا «مفتوحٌ».
        Assert.False(states["rc-onlysim"].HasCredentials);
        Assert.False(states["rc-onlysim"].IsRejected);
        Assert.Null(states["rc-onlysim"].Expiration);

        Assert.False(states["rc-clear"].IsRejected);
        Assert.True(states["rc-clear"].HasCredentials);
    }

    [MySqlFact]
    public async Task EveryRealmSpellingOfOneIdentityIsReturnedOnItsOwn()
    {
        // المُصالحةُ تُصلِحُ كلَ صيغةٍ باسمِها الدقيقِ لأنَّ DisableUser وEnableUser تسألانِ
        // عن الصيغِ الحيّةِ: لو رجَعَ الجردُ اسماً واحداً مُجرَّداً، بقِيَ realm مفتوحاً
        // واللوحةُ تقولُ «أُغلِقَ».
        await Row("rc-dual", "Cleartext-Password", ":=", "44444");
        await Row("rc-dual@sham.net", "Cleartext-Password", ":=", "44444");
        await Row("rc-dual@sham.net", "Auth-Type", ":=", "Reject");

        var states = await Service().GetIdentityStatesAsync();
        var names = states.Select(s => s.Username).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

        Assert.Equal(new[] { "rc-dual", "rc-dual@sham.net" }, names);
        Assert.False(states.Single(s => s.Username == "rc-dual").IsRejected);
        Assert.True(states.Single(s => s.Username == "rc-dual@sham.net").IsRejected);
        Assert.Equal("rc-dual", RadiusService.IdentityKey("rc-dual@sham.net"));
    }

    private RadiusService Service()
    {
        Assert.False(string.IsNullOrWhiteSpace(_connectionString),
            "لم تُقَمْ قاعدةُ MySQL المعزولةُ — عقدُ الجردِ بلا قياسٍ.");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _connectionString }).Build();
        return new RadiusService(configuration, NullLogger<RadiusService>.Instance);
    }

    private async Task Row(string username, string attribute, string op, string value)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u, @a, @o, @v)", connection);
        command.Parameters.AddWithValue("@u", username);
        command.Parameters.AddWithValue("@a", attribute);
        command.Parameters.AddWithValue("@o", op);
        command.Parameters.AddWithValue("@v", value);
        await command.ExecuteNonQueryAsync();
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
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL reconcile-state tests.";
        }
    }
}
