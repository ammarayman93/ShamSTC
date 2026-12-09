using System.Text.Json;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

public sealed class NetworkRouterStatusTests : IAsyncLifetime
{
    private readonly string _server = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
    private readonly string _database = $"shamstc_network_status_{Guid.NewGuid():N}";
    private string _connectionString = "";
    private DbContextOptions<AppDbContext> _options = null!;
    private SecretProtector _secrets = null!;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_server)) return;
        await ExecuteAdminAsync($"CREATE DATABASE `{_database}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
        _connectionString = new MySqlConnectionStringBuilder(_server) { Database = _database }.ToString();
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString)).Options;
        _secrets = new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);
        await using var context = Context();
        await context.Database.EnsureCreatedAsync();
        await context.Database.ExecuteSqlRawAsync(@"
            CREATE TABLE radacct (
                username VARCHAR(80), nasipaddress VARCHAR(45), acctstarttime DATETIME,
                acctstoptime DATETIME NULL, acctupdatetime DATETIME,
                acctinputoctets BIGINT, acctoutputoctets BIGINT)");
        await context.Database.ExecuteSqlRawAsync(@"
            CREATE TABLE nas (nasname VARCHAR(45), shortname VARCHAR(80), description VARCHAR(80))");
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrEmpty(_connectionString))
            await ExecuteAdminAsync($"DROP DATABASE IF EXISTS `{_database}`");
    }

    [MySqlFact]
    public async Task MapBoardAndTopology_NormalizeReachabilityWithoutRefreshingPartialMetrics()
    {
        var cases = new[]
        {
            new ReadingCase("api-current", "ApiOnline", 1, true, 2, true, "Online"),
            new ReadingCase("snmp-current", "SnmpOnline", 1, true, 2, true, "Online"),
            new ReadingCase("api-stale", "ApiOnline", 30, true, 30, true, "Unknown"),
            new ReadingCase("snmp-stale", "SnmpOnline", 30, true, 30, true, "Unknown"),
            new ReadingCase("api-disabled", "ApiOnline", 1, true, 1, false, "Disabled"),
            new ReadingCase("snmp-disabled", "SnmpOnline", 1, true, 1, false, "Disabled"),
            new ReadingCase("api-unlinked", "ApiOnline", 1, null, null, null, "Online"),
            new ReadingCase("snmp-unlinked", "SnmpOnline", 1, null, null, null, "Online"),
            new ReadingCase("api-rescue", "Offline", 30, true, 1, true, "Online"),
            new ReadingCase("api-failure", "ApiOnline", 2, false, 1, true, "Unreachable"),
            new ReadingCase("snmp-survives-api-failure", "SnmpOnline", 2, false, 1, true, "Online"),
            new ReadingCase("legacy-offline", "Offline", 1, null, null, null, "Unreachable"),
            new ReadingCase("stale-failure", "Unreachable", 30, false, 30, true, "Unknown"),
            new ReadingCase("never-read", "Unknown", null, false, null, true, "Unknown"),
            new ReadingCase("complete-snmp", "Online", 1, false, 2, true, "Online", Stale: false),
            new ReadingCase("missing-metrics", "Online", 1, false, 2, true, "Online", HasMetrics: false)
        };
        var now = DateTime.Now;
        now = new DateTime(now.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond);
        await using (var seed = Context())
        {
            for (var i = 0; i < cases.Length; i++)
            {
                var c = cases[i];
                var ip = $"192.0.2.{i + 1}";
                seed.NasRouters.Add(new NasRouter
                {
                    Name = c.Name,
                    ManagementIp = ip,
                    Status = c.Status,
                    LastSeenAt = At(now, c.NasMinutes),
                    CpuLoadPercent = 96,
                    MemoryUsedPercent = 92,
                    UptimeSeconds = c.HasMetrics ? 500L : null,
                    ActiveSessions = 12,
                    TowerSite = new TowerSite
                    {
                        Name = c.Name, Code = $"NR-{i}", Region = "Test",
                        Latitude = 33.5m, Longitude = 36.3m
                    },
                    MikroTikDevice = c.Enabled.HasValue ? new MikroTikDevice
                    {
                        Name = c.Name, Region = "Test", IpAddress = ip,
                        IsEnabled = c.Enabled.Value, IsOnline = c.ApiOnline ?? false,
                        LastCheckedAt = At(now, c.ApiMinutes)
                    } : null!
                });
                await seed.Database.ExecuteSqlInterpolatedAsync($@"
                    INSERT INTO radacct
                        (username, nasipaddress, acctstarttime, acctstoptime, acctupdatetime,
                         acctinputoctets, acctoutputoctets)
                    VALUES ({c.Name}, {ip}, {now.AddHours(-1)}, NULL, {now}, 1000, 2000)");
            }
            await seed.SaveChangesAsync();
        }

        await using var context = Context();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:RadiusConnection"] = _connectionString
        }).Build();
        var traffic = new NetworkTrafficService(config, context, NullLogger<NetworkTrafficService>.Instance, null!);
        var controller = new NetworkInventoryController(new NetworkInventoryService(context, null!, null!), null!);
        var map = JsonSerializer.SerializeToElement(await traffic.GetMapAsync(), JsonOptions);
        var board = JsonSerializer.SerializeToElement(await traffic.GetBoardAsync(), JsonOptions);
        var result = Assert.IsType<OkObjectResult>(await controller.GetRouters(null));
        var envelope = Assert.IsType<ApiResponse<object>>(result.Value);
        Assert.True(envelope.Success);
        var topology = JsonSerializer.SerializeToElement(envelope.Data, JsonOptions);

        Assert.Equal(cases.Length, topology.GetArrayLength());
        Assert.Equal(cases.Length, board.GetProperty("nas").GetArrayLength());
        foreach (var c in cases)
        {
            var tower = Assert.Single(map.GetProperty("towers").EnumerateArray(),
                t => t.GetProperty("name").GetString() == c.Name);
            var router = Assert.Single(tower.GetProperty("routers").EnumerateArray());
            var topologyRouter = Assert.Single(topology.EnumerateArray(),
                r => r.GetProperty("name").GetString() == c.Name);
            var nas = Assert.Single(board.GetProperty("nas").EnumerateArray(),
                r => r.GetProperty("nasName").GetString() == c.Name);

            Assert.Equal(c.ExpectedStatus, router.GetProperty("status").GetString());
            Assert.Equal(c.ExpectedStatus, topologyRouter.GetProperty("status").GetString());
            Assert.Equal(c.ExpectedStatus, nas.GetProperty("routerStatus").GetString());
            Assert.Equal(c.Stale, router.GetProperty("stale").GetBoolean());
            Assert.Equal(c.ExpectedStatus switch
            {
                "Online" => "up", "Unreachable" => "down", _ => "unknown"
            }, tower.GetProperty("health").GetString());

            var expectedSeen = At(now, c.NasMinutes);
            if (c.ApiOnline == true && c.ApiMinutes.HasValue
                && (!c.NasMinutes.HasValue || c.ApiMinutes.Value < c.NasMinutes.Value))
                expectedSeen = At(now, c.ApiMinutes);
            Assert.Equal(expectedSeen, router.GetProperty("lastSeenAt").Deserialize<DateTime?>());
            Assert.Equal(expectedSeen, topologyRouter.GetProperty("lastSeenAt").Deserialize<DateTime?>());
            Assert.Equal(96d, router.GetProperty("cpu").GetDouble());
            Assert.Equal(92d, router.GetProperty("memory").GetDouble());
            Assert.Equal(12, router.GetProperty("sessions").GetInt32());
        }

        var stats = map.GetProperty("stats");
        Assert.Equal(cases.Length, stats.GetProperty("routers").GetInt32());
        Assert.Equal(cases.Count(c => c.ExpectedStatus == "Online"), stats.GetProperty("onlineRouters").GetInt32());
        Assert.Equal(cases.Count(c => c.ExpectedStatus == "Unreachable"), stats.GetProperty("offlineRouters").GetInt32());
        Assert.Equal(cases.Count(c => c.ExpectedStatus == "Unreachable"),
            board.GetProperty("alerts").EnumerateArray().Count(a => a.GetProperty("kind").GetString() == "nas"));

        var stored = await context.NasRouters.AsNoTracking().ToListAsync();
        foreach (var c in cases)
            Assert.Equal(c.Status, stored.Single(r => r.Name == c.Name).Status);
    }

    private AppDbContext Context() => new(_options, _secrets);

    private static DateTime? At(DateTime now, int? minutes)
        => minutes.HasValue ? now.AddMinutes(-minutes.Value) : null;

    private async Task ExecuteAdminAsync(string sql)
    {
        var admin = new MySqlConnectionStringBuilder(_server) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed record ReadingCase(string Name, string Status, int? NasMinutes,
        bool? ApiOnline, int? ApiMinutes, bool? Enabled, string ExpectedStatus,
        bool Stale = true, bool HasMetrics = true);

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "يلزم ضبط SHAMSTC_TEST_MYSQL لاختبار حالات الراوتر على قاعدة معزولة.";
        }
    }
}
