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
/// تغيير اسم المستخدم ليس تعديلَ خانةٍ في البطاقةِ: الاسمُ هو مفتاحُ الحسابِ في
/// radcheck وradreply وradusergroup وradacct. هذه الاختباراتُ تثبتُ أنَّ النقلَ
/// يحفظ السرعةَ والسرَّ والانتهاءَ والسجلَّ كما هي، وأنَّ الاسمَ المحجوزَ يُرفض
/// بلا أن يُخدشَ الحسابُ القديم، وأنَّ الجلسةَ المفتوحةَ تُغلق مع النقل.
/// </summary>
public sealed class ClientUsernameRenameTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";

    public ClientUsernameRenameTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_rename_{Guid.NewGuid():N}";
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

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("user name")]
    [InlineData("a@b@c")]
    [InlineData("user@")]
    [InlineData("user.")]
    [InlineData("a..b")]
    [InlineData("user@.sham.net")]
    [InlineData("@user")]
    [InlineData("a%%{b")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void ValidateUsernamePolicy_RejectsWhatFreeradiusOrTheColumnRejects(string candidate)
    {
        Assert.NotNull(RadiusService.ValidateUsernamePolicy(candidate));
    }

    [Theory]
    [InlineData("user@sham.net")]
    [InlineData("03310011711-1@sham.net")]
    [InlineData("a_b-c.d@sham.net")]
    [InlineData("plainuser")]
    [InlineData(" user ")]
    public void ValidateUsernamePolicy_AcceptsOrdinaryNames(string candidate)
    {
        Assert.Null(RadiusService.ValidateUsernamePolicy(candidate));
    }

    [MySqlFact]
    public async Task Rename_MovesTheWholeIdentityAndClosesOpenSessions()
    {
        const string oldUser = "old-rename@sham.net";
        const string newUser = "new-rename@sham.net";
        var radius = Service();
        const string expiration = "01 Jan 2031 12:00:00";
        Assert.True(await radius.CreateUser(oldUser, "12345", "10M/10M", new DateTime(2031, 1, 1, 12, 0, 0)));
        await ExecuteSqlAsync(
            "INSERT INTO radusergroup (username, groupname, priority) VALUES (@u, 'vip', 1)", ("@u", oldUser));
        await ExecuteSqlAsync(
            "INSERT INTO radacct (acctsessionid, acctuniqueid, username, nasipaddress, acctstarttime, " +
            "calledstationid, callingstationid, acctterminatecause, framedipaddress) " +
            "VALUES ('sess-1', 'uniq-1', @u, '10.0.0.1', NOW(), '', '', '', '')", ("@u", oldUser));

        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var rename = await radius.RenameIdentityInTransactionAsync(connection, transaction, oldUser, newUser);
        Assert.True(rename.Renamed, rename.Error);
        Assert.Equal(1, rename.ClosedSessions);
        await transaction.CommitAsync();

        Assert.Equal(0, await CountRowsAsync("radcheck", oldUser));
        Assert.Equal(0, await CountRowsAsync("radreply", oldUser));
        Assert.Equal(0, await CountRowsAsync("radusergroup", oldUser));
        Assert.Equal(0, await CountRowsAsync("radacct", oldUser));
        Assert.True(await CountRowsAsync("radcheck", newUser) >= 2);
        Assert.Equal("12345", await SingleAsync("radcheck", "value", newUser, "attribute", "Cleartext-Password"));
        Assert.Equal(expiration,
            await SingleAsync("radcheck", "value", newUser, "attribute", "Expiration"));
        Assert.Equal("10M/10M",
            await SingleAsync("radreply", "value", newUser, "attribute", "Mikrotik-Rate-Limit"));
        Assert.Equal("vip", await SingleAsync("radusergroup", "groupname", newUser, "username", newUser));

        await using (var cmd = new MySqlCommand(
            "SELECT acctstoptime, acctterminatecause FROM radacct WHERE username=@u", connection))
        {
            cmd.Parameters.AddWithValue("@u", newUser);
            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync(), "سطرُ radacct لم ينتقل إلى الاسم الجديد");
            Assert.False(reader.IsDBNull(0), "الجلسةُ المفتوحةُ لم تُغلق مع النقل");
            Assert.Equal("Admin-Reset", reader.GetString(1));
        }
    }

    [MySqlFact]
    public async Task Rename_RefusesALiveNewIdentityAndLeavesTheOldOneUntouched()
    {
        const string oldUser = "old-busy@sham.net";
        const string newUser = "taken-busy@sham.net";
        var radius = Service();
        Assert.True(await radius.CreateUser(oldUser, "11111", "4M/4M", null));
        Assert.True(await radius.CreateUser(newUser, "99999", "8M/8M", null));

        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var rename = await radius.RenameIdentityInTransactionAsync(connection, transaction, oldUser, newUser);
        await transaction.RollbackAsync();

        Assert.False(rename.Renamed);
        OrdinalText.Has("محجوز", rename.Error, "الرفضُ يسمّي الاسمَ محجوزاً");
        Assert.True(await CountRowsAsync("radcheck", oldUser) >= 2);
        Assert.Equal("11111", await SingleAsync("radcheck", "value", oldUser, "attribute", "Cleartext-Password"));
        Assert.Equal("99999", await SingleAsync("radcheck", "value", newUser, "attribute", "Cleartext-Password"));
    }

    [MySqlFact]
    public async Task Rename_ToTheBareOfTheSameIdentityMovesTheRowsWithEverything()
    {
        const string oldUser = "respelling@sham.net";
        const string newUser = "respelling";
        var radius = Service();
        Assert.True(await radius.CreateUser(oldUser, "42424", "6M/6M", new DateTime(2031, 2, 2, 12, 0, 0)));

        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var rename = await radius.RenameIdentityInTransactionAsync(connection, transaction, oldUser, newUser);
        Assert.True(rename.Renamed, rename.Error);
        await transaction.CommitAsync();

        Assert.Equal(0, await CountRowsAsync("radcheck", oldUser));
        Assert.Equal("42424", await SingleAsync("radcheck", "value", newUser, "attribute", "Cleartext-Password"));
        Assert.Equal("6M/6M",
            await SingleAsync("radreply", "value", newUser, "attribute", "Mikrotik-Rate-Limit"));
    }

    [MySqlFact]
    public async Task Rename_RefusesANewNameThatHasOldAccountingHistory()
    {
        const string oldUser = "old-history@sham.net";
        const string newUser = "used-history@sham.net";
        var radius = Service();
        Assert.True(await radius.CreateUser(oldUser, "55555", "4M/4M", null));
        await ExecuteSqlAsync(
            "INSERT INTO radacct (acctsessionid, acctuniqueid, username, nasipaddress, acctstarttime, " +
            "acctstoptime, calledstationid, callingstationid, acctterminatecause, framedipaddress) " +
            "VALUES ('old-s', 'uniq-old', @u, '10.0.0.1', NOW(), NOW(), '', '', 'User-Request', '')",
            ("@u", newUser));

        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var rename = await radius.RenameIdentityInTransactionAsync(connection, transaction, oldUser, newUser);
        await transaction.RollbackAsync();

        Assert.False(rename.Renamed);
        OrdinalText.Has("سجل", rename.Error, "الرفضُ يسمّي السجلَّ القديمَ سبباً");
        Assert.True(await CountRowsAsync("radcheck", oldUser) >= 2);
    }

    [Fact]
    public void UpdateEndpoint_RoutesUsernameChangesThroughTheAtomicRename()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "Controllers", "ClientsController.cs"));
        var start = source.IndexOf("[HttpPut(\"{id}\")]", StringComparison.Ordinal);
        Assert.True(start > 0);
        var end = source.IndexOf("\n        [Http", start + 10, StringComparison.Ordinal);
        var action = source.Substring(start, end > start ? end - start : Math.Min(9000, source.Length - start));

        OrdinalText.Has("RenameIdentityInTransactionAsync", action);
        OrdinalText.Has("BeginTransactionAsync", action);
        OrdinalText.Has("KickClientSession(client, oldUsername)", action);
        OrdinalText.Has("SharesDatabase", action);
    }

    private RadiusService Service()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _connectionString }).Build();
        return new RadiusService(configuration, NullLogger<RadiusService>.Instance);
    }

    private async Task<int> CountRowsAsync(string table, string username)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var cmd = new MySqlCommand(
            $"SELECT COUNT(*) FROM {table} WHERE username=@u", connection);
        cmd.Parameters.AddWithValue("@u", username);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    private async Task<string?> SingleAsync(string table, string column, string username,
        string filterColumn, string filterValue)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var cmd = new MySqlCommand(
            $"SELECT {column} FROM {table} WHERE username=@u AND {filterColumn}=@f LIMIT 1", connection);
        cmd.Parameters.AddWithValue("@u", username);
        cmd.Parameters.AddWithValue("@f", filterValue);
        return (await cmd.ExecuteScalarAsync())?.ToString();
    }

    private async Task ExecuteSqlAsync(string sql, params (string Name, object Value)[] ps)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var cmd = new MySqlCommand(sql, connection);
        foreach (var p in ps) cmd.Parameters.AddWithValue(p.Name, p.Value);
        await cmd.ExecuteNonQueryAsync();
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
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL username-rename tests.";
        }
    }
}
