using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// سطرٌ واحدٌ بعنوانٍ لا يُرسَلُ إليهِ كانَ يقتلُ الدورةَ كلَّها. في الإنتاجِ: نقطتا وصولٍ
/// كُتبَ عنوانُهُما `fe80::…`، ومقبسُ العاملِ IPv4ٌ فقط، فيرمي `UdpClient.GetEndpoint`
/// استثناءً في منتصفِ الحلقةِ قبلَ `SaveChangesAsync` — فتُمحى حالاتُ كلِّ راوترٍ ونقطةٍ
/// قُرِئَت قبلَها، ولا يبلُغُ جرسُ الانقطاعِ أحداً، كلَّ ستينَ ثانيةٍ إلى أبدِ الآبدين.
/// والضلعُ الثاني حُكمُ الحالةِ نفسِهِ: «لم تُقرأْ» ليست «سقطَتْ» — فلا وسمٌ أحمرُ لعنوانٍ
/// لم يُسألْ، ولا إشعارَ بسؤالٍ لم يُطرَحْ.
/// </summary>
public sealed class TelemetryCycleSurvivalTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public TelemetryCycleSurvivalTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_cycle_survival_{Guid.NewGuid():N}";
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

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .Options;
        _secrets = new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

        await using var context = new AppDbContext(_options!, _secrets!);
        await context.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    [Fact]
    public void ALinkLocalIpv6IsNotAnAddressThisSocketCanAsk()
    {
        // عنوانٌ محليٌّ للرابطِ بلا نطاقٍ لا يُرسَلُ إليهِ من مقبسِ IPv4: السؤالُ عنهُ
        // ليس سكوناً بل استثناءً — والفرقُ هوَ الذي يُمحو الدورةَ أو يتركُها.
        Assert.False(SnmpClient.CanAddress("fe80::d6ca:6dff:fe04:201e"));
        Assert.False(SnmpClient.CanAddress("::1"));
        Assert.False(SnmpClient.CanAddress(""));
        Assert.False(SnmpClient.CanAddress(null));
    }

    [Fact]
    public void ANumberedHostAndANameAreStillWorthAsking()
    {
        // IPv4ٌ يسألُهُ المقبسُ، واسمٌ يحلُّهُ الجذرُ: الحارسُ لا يقطعُ الطريقَ على سؤالٍ
        // مشروعٍ، وإلا صارتِ الشاشةُ «لم تُقرأْ» لكلِّ برجٍ باسمٍ لا برقمٍ.
        Assert.True(SnmpClient.CanAddress("10.5.5.1"));
        Assert.True(SnmpClient.CanAddress("  192.168.88.1  "));
        Assert.True(SnmpClient.CanAddress("ap5.tower.local"));
    }

    [Fact]
    public void EverySnmpQuestionIsAskedThroughTheGuard()
    {
        var body = StripCommentLines(Source("Services", "TowerTelemetryWorker.cs"));
        var guard = body.IndexOf("Task<SnmpProbe> ProbeAsync", StringComparison.Ordinal);
        Assert.True(guard > 0, "لا حارسَ للسبرِ في العاملِ — فسؤالٌ واحدٌ يرمي الدورةَ.");

        var asks = Regex.Matches(body, @"snmp\.GetAsync\(");
        Assert.True(asks.Count == 1,
            $"العاملُ يسألُ SNMP في {asks.Count} موضعاً — والواحدُ وحدَهُ المحروسُ: لا سطرٌ بلا حارسٍ.");
        Assert.True(asks[0].Index > guard, "سؤالُ SNMPٌ خارجَ الحارسِ — فاستثناءٌ واحدٌ يُمحو الدورةَ.");
        Assert.Contains("catch (Exception ex)", body[guard..], StringComparison.Ordinal);
    }

    [Fact]
    public void EachLoopKeepsItsOwnNotAskedBranch()
    {
        // ثلاثُ حلقاتٍ تسألُ (راوتراتٌ/نقاطٌ/أجهزةُ مشتركينَ): حارسُ واحدةٍ لا يحرسُ البقيّةَ،
        // ولا جرسَ على سؤالٍ لم يُطرَحْ — فالانتقالُ إلى Unknown بلا إشعارٍ هوَ الصدقُ.
        var body = StripCommentLines(Source("Services", "TowerTelemetryWorker.cs"));
        foreach (var name in new[] { "probe", "apProbe", "cpeProbe" })
        {
            var at = body.IndexOf($"if (!{name}.Asked)", StringComparison.Ordinal);
            Assert.True(at > 0, $"حلقةٌ بلا فرعِ «لم يُسألْ»: {name}");
            var until = body.IndexOf("continue;", at, StringComparison.Ordinal);
            Assert.True(until > at, $"فرعُ {name} لا يُكملُ الدورةَ");
            var branch = body[at..until];
            Assert.Contains("\"Unknown\"", branch, StringComparison.Ordinal);
            Assert.DoesNotContain("transitions.Add", branch);
        }
    }

    [MySqlFact]
    public async Task ARowThatCannotBeAskedDoesNotVoidTheWholeCycle()
    {
        var (silentId, unparsableId) = await SeedAsync();

        var silence = await new SnmpClient(1, retries: 0)
            .GetAsync("127.0.0.1", "public", new[] { SnmpClient.OidSysUpTime });
        Assert.True(silence.Count == 0, "لم يجدِ الاختبارُ صمتاً على 161: SNMP حيٌّ هنا، فالقياسُ لا يُؤمَنُ.");

        var worker = new TowerTelemetryWorker(
            new OneContextScopeFactory(NewContext()),
            Options.Create(new TelemetryOptions
            {
                SnmpTimeoutMs = 1,
                PollCpeEveryCycles = 0,
                PollSessionsEveryCycles = 0
            }),
            NullLogger<TowerTelemetryWorker>.Instance);

        // قبلَ التصحيحِ: هذا السطرُ يرمي ArgumentException ولا يبلُغُ الحفظَ.
        await worker.PollOnceAsync(CancellationToken.None);

        await using var reader = NewContext();
        var silent = await reader.AccessPoints.AsNoTracking().SingleAsync(a => a.Id == silentId);
        Assert.Equal("Offline", silent.Status);

        var unparsable = await reader.AccessPoints.AsNoTracking().SingleAsync(a => a.Id == unparsableId);
        Assert.Equal("Unknown", unparsable.Status);
        Assert.Null(unparsable.LastSeenAt);
    }

    private async Task<(int silentId, int unparsableId)> SeedAsync()
    {
        await using var db = NewContext();
        var tower = new TowerSite { Name = "برجُ الدورةِ", Region = "ريف دمشق" };
        db.TowerSites.Add(tower);
        await db.SaveChangesAsync();

        var first = new AccessPoint
        {
            Name = "صامتةٌ على 161",
            TowerSiteId = tower.Id,
            ManagementIp = "127.0.0.1",
            Status = "Unknown"
        };
        var second = new AccessPoint
        {
            Name = "بعنوانٍ لا يُسألُ",
            TowerSiteId = tower.Id,
            ManagementIp = "fe80::d6ca:6dff:fe04:201e",
            Status = "Unknown"
        };
        db.AccessPoints.AddRange(first, second);
        await db.SaveChangesAsync();
        return (first.Id, second.Id);
    }

    private AppDbContext NewContext() => new(_options!, _secrets!);

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static string StripCommentLines(string text)
        => string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));

    private static string Source(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray()));

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new FileNotFoundException("لم يُعثر على جذر المستودع بجانب اختبارات ISPSystem.Tests.");
    }

    private sealed class OneContextScopeFactory : IServiceScopeFactory
    {
        private readonly IServiceProvider _provider;

        public OneContextScopeFactory(AppDbContext db)
            => _provider = new ServiceCollection().AddSingleton(db).BuildServiceProvider();

        public IServiceScope CreateScope() => new SharedScope(_provider);

        private sealed class SharedScope : IServiceScope
        {
            public SharedScope(IServiceProvider provider) => ServiceProvider = provider;
            public IServiceProvider ServiceProvider { get; }
            public void Dispose() { }
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: قياسُ الدورةِ يحتاجُ قاعدةً حقيقيةً لا ذاكرةً.";
        }
    }
}
