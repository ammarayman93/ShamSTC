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
/// حدُّ الجلسةِ في #118 سطرٌ في radcheck، والذي يقرّر Accept/Reject هو استعلامُ العدِّ
/// في rlm_sql لا الشيفرةُ هنا. الاستعلامُ الأصلي يعمل LEFT OUTER JOIN nasreload،
/// فغيابُ الجدولِ خطأٌ (1146) لا سطرَ له في السجل: الوحدةُ ترجع FAIL والنواةُ تقرأ
/// FAIL «لا حدَّ» فتُقبلُ الخطَّ الثاني. هذا الملفُ يقيس العدَّ بنصِّه الأصلي على
/// MySQL رمية، ويُثبتُ أنّ سطرَ radacct المفتوحَ هو ما يملأُ الخانةَ وأنّ إغلاقَها
/// هو ما يُخليها — وهو القفلُ الذي كان يورثُه تجديدُ اشتراكٍ عليه بقايا جلسة.
/// </summary>
public sealed class RadiusSessionCountTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _ConnectionString = "";

    public RadiusSessionCountTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_radcount_test_{Guid.NewGuid():N}";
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
    public async Task FreshRadiusSchema_CountsOpenSessions_AndNasreloadIsWhatTheJoinNeeds()
    {
        const string user = "count@sham.net";
        await OpenSessionAsync(user, "S1", "10.0.0.1", hoursAgo: 1);
        Assert.Equal(1L, await CountAsync(user));

        // الجدولُ فارغٌ في الوضعِ الطبيعي ولا صفَّ فيه: reloadtime NULL تعني «هذا
        // الراوتر لم يُعَد إقلاعَه»، فكلُّ سطرٍ مفتوحٍ يُحسب — وهذا هو الحدُّ المطلوب.
        await using (var connection = new MySqlConnection(_ConnectionString))
        {
            await connection.OpenAsync();
            Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM nasreload"));
        }

        // بلا nasreload يستحيل حتى عدُّ جلسةٍ واحدة: الخطأُ الذي كان يُسكِتُ الحدَّ.
        await using (var drop = new MySqlConnection(_ConnectionString))
        {
            await drop.OpenAsync();
            await ExecuteAsync(drop, "DROP TABLE nasreload");
            await Assert.ThrowsAsync<MySqlException>(async () => await CountAsync(user));
        }
    }

    [MySqlFact]
    public async Task SessionOlderThanTheNasReload_FreesTheSlotWithoutAClose()
    {
        // سطرٌ لم يُغلَق بعد انهيارِ الراوتر لا يملكُ الخانةَ: Accounting-On يكتب
        // reloadtime للراوتر، والعدُّ يتجاهلُ ما بدأ قبله ولو بقي acctstoptime NULL.
        const string user = "crash@sham.net";
        await OpenSessionAsync(user, "S2", "10.0.0.2", hoursAgo: 2);
        Assert.Equal(1L, await CountAsync(user));

        await using var connection = new MySqlConnection(_ConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection,
            "INSERT INTO nasreload (nasipaddress, reloadtime) VALUES ('10.0.0.2', NOW()) " +
            "ON DUPLICATE KEY UPDATE reloadtime = NOW()");
        Assert.Equal(0L, await CountAsync(user));
    }

    [MySqlFact]
    public async Task CloseOpenSessions_EmptiesTheCount_ThatLockedOutTheRenewedSubscriber()
    {
        // القياسُ الحيُّ 2026-12-02: سطرٌ واحدٌ مفتوحٌ + تجديدٌ = 200 isActive:true
        // وAccess-Reject، لأنَّ العدَّ يظلُّ 1 مهما كانت البطاقةُ صالحة.
        const string user = "renewed@sham.net";
        await OpenSessionAsync(user, "S3", "10.0.0.3", hoursAgo: 3);
        Assert.Equal(1L, await CountAsync(user));

        Assert.Equal(1, await Service().CloseOpenSessions(user));
        Assert.Equal(0L, await CountAsync(user));
    }

    [MySqlFact]
    public async Task DisconnectWithoutDisable_ClosesAccounting_AndNeverWritesReject()
    {
        // ما صار مسارُ التواريخِ اليدويُ يفعله: يُغلق radacct ولا يُعطّل المشترك،
        // فالتجديدُ بعدَ يومين لا يرثُ بطاقةً مقفولةَ الباب.
        const string user = "dates@sham.net";
        await OpenSessionAsync(user, "S4", "10.0.0.4", hoursAgo: 4);

        Assert.True(await Service().DisconnectUser(user, disableUser: false));

        Assert.Equal(0L, await CountAsync(user));
        await using var connection = new MySqlConnection(_ConnectionString);
        await connection.OpenAsync();
        Assert.Equal(0L, await ScalarAsync(connection,
            "SELECT COUNT(*) FROM radcheck WHERE username = 'dates@sham.net' AND attribute = 'Auth-Type'"));
    }

    private static string CountSql(string user) =>
        // حرفيّاً من mods-config/sql/main/mysql/queries.conf مع acct_table1 = radacct.
        "SELECT COUNT(*) FROM radacct a " +
        "LEFT OUTER JOIN nasreload n USING (nasipaddress) " +
        $"WHERE username = '{user}' AND acctstoptime IS NULL " +
        "AND (a.acctstarttime > n.reloadtime OR n.reloadtime IS NULL)";

    private async Task<long> CountAsync(string user)
    {
        await using var connection = new MySqlConnection(_ConnectionString);
        await connection.OpenAsync();
        return await ScalarAsync(connection, CountSql(user));
    }

    private async Task OpenSessionAsync(string user, string sessionId, string nas, int hoursAgo)
    {
        await using var connection = new MySqlConnection(_ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "INSERT INTO radacct (username, acctsessionid, nasipaddress, acctstarttime) " +
            "VALUES (@u, @s, @n, NOW() - INTERVAL @h HOUR)", connection);
        command.Parameters.AddWithValue("@u", user);
        command.Parameters.AddWithValue("@s", sessionId);
        command.Parameters.AddWithValue("@n", nas);
        command.Parameters.AddWithValue("@h", hoursAgo);
        await command.ExecuteNonQueryAsync();
    }

    private RadiusService Service()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _ConnectionString }).Build();
        return new RadiusService(configuration, NullLogger<RadiusService>.Instance);
    }

    /// <summary>
    /// مخططُ RADIUS الحقيقي حرفيّاً مع إعادة توجيه USE كما يفعل
    /// infra/mysql/03-radius-schema.sh — فالحذفُ من الملفِ يُفشلُ الاختبارَ لا يُمرّه.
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

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync() ?? 0L);
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL session-count tests.";
        }
    }
}
