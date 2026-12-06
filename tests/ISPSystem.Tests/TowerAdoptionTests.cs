using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «عندَ إضافةِ سيرفرٍ ياخذهُ كبرجٍ ويتعرّفُ على جميعِ التجهيزاتِ الموصولةِ عليهِ».
/// ما يُقاسُ هنا ليسَ الكتابةَ بلِ التكرار: إضافةٌ ثانيةٌ يجبُ ألا تُخرِجَ برجاً ثانياً،
/// وقطاعٌ تبدّلَ عنوانُهُ يجبُ ألا يُخرِجَ بطاقةً ثانية، وماكتُهُ المسجَّلةُ في برجٍ آخرَ
/// يجبُ ألا تُنسَخَ إلى هذا. الأشباحُ في الجردِ لا تُرى في يومِ الإضافةِ — تُرى بعدَ
/// شهرٍ حينَ يسألُ المشغّلُ كم نقطةً على هذا البرجِ فلا يصدّقُ العدد.
///
/// القراءةُ من الراوترِ تُترَكُ للاختبارِ الحيّ: ما يُقاسُ هنا هو قرارُ الدمجِ بعدَ أن
/// تُعرَفَ الجيران، لا البَابُ عليهِ.
/// </summary>
public sealed class TowerAdoptionTests
{
    // ===== القرارُ بلا قاعدة =====

    [Fact]
    public void TheTowerIsTiedToTheCardIdNotToItsNameOrAddress()
        => Assert.Equal("SRV-17", TowerAdoptionService.TowerCodeFor(17));

    [Theory]
    [InlineData("برج المزة")]
    [InlineData("  tower-01  ")]
    public void AServerAlwaysGetsATowerName(string deviceName)
    {
        var name = TowerAdoptionService.TowerNameFor(deviceName);
        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.Equal(deviceName.Trim(), name);
    }

    [Fact]
    public void ASilentServerStillBecomesATowerJustNotAnEmptyOne()
        => Assert.Equal("برج بلا اسم", TowerAdoptionService.TowerNameFor("   "));

    [Theory]
    [InlineData("MNDP", true)]
    [InlineData("MAC-Server", false)]
    [InlineData(null, false)]
    public void OnlyBoxesThatAnnounceThemselvesAreEquipment(string? method, bool expected)
        => Assert.Equal(expected, TowerAdoptionService.IsEquipment(
            new RouterNeighbor { Address = "10.5.0.7", Method = method }));

    [Fact]
    public void ANameTheFieldCanSayOutLoudOrTheAddressAlone()
    {
        Assert.Equal("sector-mz-3", TowerAdoptionService.EquipmentName(
            new RouterNeighbor { Identity = "sector-mz-3", Model = "LHG 5" }));
        Assert.Equal("LHG 5 على ether4", TowerAdoptionService.EquipmentName(
            new RouterNeighbor { Model = "LHG 5", Interface = "ether4" }));
        Assert.Equal("جارٍ بلا اسم 10.5.0.9", TowerAdoptionService.EquipmentName(
            new RouterNeighbor { Address = "10.5.0.9" }));
    }

    [Fact]
    public void TheUnreadCaseSaysSoInsteadOfPromisingZeroRadios()
    {
        var unread = new TowerAdoptionReport
        {
            TowerName = "برج المزة",
            TowerIsNew = true,
            ReadFailure = "الراوتر لا يستجيب على 10.200.0.9"
        };
        Assert.Contains("لم تُقرَأْ تجهيزاتُهُ", unread.Sentence);
        Assert.Contains("الراوتر لا يستجيب", unread.Sentence);
        Assert.False(unread.EquipmentRead);

        var read = new TowerAdoptionReport { TowerName = "برج المزة", TowerIsNew = true, EquipmentSeen = 4, EquipmentAdded = 4 };
        Assert.Contains("4 تجهيزاً", read.Sentence);
        Assert.DoesNotContain("لم تُقرَأْ", read.Sentence);

        // برجٌ قائمٌ من قبلُ: الجملةُ لا توهمُ المشغّلَ أنَّهُ بناهُ الآن.
        Assert.Contains("قائمٌ من قبلُ",
            new TowerAdoptionReport { TowerName = "برج المزة", EquipmentSeen = 1, EquipmentAdded = 0 }.Sentence);
    }

    // ===== الدمجُ على MySQL رمية =====

    [MySqlFact]
    public async Task TheSecondAdoptionOfOneServerIsStillOneTowerAndOneRouterRow()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برجُ الميدان", "10.200.0.31");
        var service = Service(context);

        var (tower, isNew) = await service.EnsureTowerAsync(device);
        Assert.True(isNew);
        Assert.Equal("برجُ الميدان", tower.Name);
        Assert.Equal("SRV-" + device.Id, tower.Code);

        await service.EnsureRouterRowAsync(device, tower);

        var (again, isNewAgain) = await service.EnsureTowerAsync(device);
        Assert.False(isNewAgain);
        Assert.Equal(tower.Id, again.Id);
        await service.EnsureRouterRowAsync(device, again);

        Assert.Equal(1, await context.TowerSites.CountAsync(t => t.Code == $"SRV-{device.Id}"));
        var rows = await context.NasRouters.CountAsync(n => n.MikroTikDeviceId == device.Id);
        Assert.Equal(1, rows);
    }

    [MySqlFact]
    public async Task AMovedManagementAddressIsTheSameRadioNotANewCard()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برجُ غرب", "10.200.0.41");
        var service = Service(context);
        var (tower, _) = await service.EnsureTowerAsync(device);

        var seen = new List<RouterNeighbor>
        {
            new() { Address = "10.5.0.2", MacAddress = "AA:BB:CC:DD:EE:01", Identity = "sector-1", Model = "LHG 5", Interface = "ether4", Method = "MNDP" }
        };

        var first = new TowerAdoptionReport();
        await service.MergeEquipmentAsync(device, tower, seen, first);
        Assert.Equal(1, first.EquipmentAdded);

        // عنوانُ الإدارةِ تبدّلَ بينَ مساءٍ وصباح: البطاقةُ نفسُها تنتقلُ لا تتكرّر.
        seen[0].Address = "10.5.0.22";
        var second = new TowerAdoptionReport();
        await service.MergeEquipmentAsync(device, tower, seen, second);

        Assert.Equal(0, second.EquipmentAdded);
        Assert.Equal(1, second.EquipmentRefreshed);

        var cards = await context.AccessPoints.Where(a => a.TowerSiteId == tower.Id).ToListAsync();
        Assert.Single(cards);
        Assert.Equal("10.5.0.22", cards[0].ManagementIp);
        Assert.Equal("sector-1", cards[0].Name);
        Assert.Equal("AA:BB:CC:DD:EE:01", cards[0].MacAddress);
    }

    [MySqlFact]
    public async Task ACardTheOperatorWroteKeepsItsNameAndOnlyGainsWhatItLacked()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برجُ شرق", "10.200.0.51");
        var service = Service(context);
        var (tower, _) = await service.EnsureTowerAsync(device);

        context.AccessPoints.Add(new AccessPoint
        {
            Name = "قطاعُ الشمالِ كما سماهُ الفنيّ",
            TowerSiteId = tower.Id,
            ManagementIp = "10.5.0.7",
            Status = "Unknown",
            CreatedAt = DateTime.Now
        });
        await context.SaveChangesAsync();

        await service.MergeEquipmentAsync(device, tower, new List<RouterNeighbor>
        {
            new() { Address = "10.5.0.7", MacAddress = "AA:BB:CC:DD:EE:07", Identity = "mndp-name", Model = "Dish", Method = "MNDP" }
        }, new TowerAdoptionReport());

        var card = Assert.Single(await context.AccessPoints.Where(a => a.TowerSiteId == tower.Id).ToListAsync());
        Assert.Equal("قطاعُ الشمالِ كما سماهُ الفنيّ", card.Name);
        Assert.Equal("Dish", card.Model);
        Assert.Equal("AA:BB:CC:DD:EE:07", card.MacAddress);
    }

    [MySqlFact]
    public async Task ARadioAlreadyInventoriedOnAnotherTowerIsNotCopiedHere()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برجُ الجنوب", "10.200.0.61");
        var service = Service(context);
        var (tower, _) = await service.EnsureTowerAsync(device);

        var elsewhere = new TowerSite { Name = "برجٌ آخر", Code = "TW-OTHER", IsActive = true, CreatedAt = DateTime.Now };
        context.TowerSites.Add(elsewhere);
        await context.SaveChangesAsync();
        context.AccessPoints.Add(new AccessPoint
        {
            Name = "العلبةُ هناك",
            TowerSiteId = elsewhere.Id,
            MacAddress = "aa:bb:cc:dd:ee:99",
            ManagementIp = "10.9.0.9",
            Status = "Unknown",
            CreatedAt = DateTime.Now
        });
        await context.SaveChangesAsync();

        var report = new TowerAdoptionReport();
        await service.MergeEquipmentAsync(device, tower, new List<RouterNeighbor>
        {
            new() { Address = "10.5.0.9", MacAddress = "AA:BB:CC:DD:EE:99", Identity = "same-box", Method = "MNDP" }
        }, report);

        Assert.Equal(0, report.EquipmentAdded);
        Assert.Empty(await context.AccessPoints.Where(a => a.TowerSiteId == tower.Id).ToListAsync());
        Assert.Contains(report.Notes, n => n.Contains("برجٍ آخر"));
    }

    [MySqlFact]
    public async Task AServerInTheNeighbourListStaysAmongServers()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برجُ القنيطرة", "10.200.0.71");
        await db.AddDeviceAsync(context, "النواة", "10.200.0.5");
        var service = Service(context);
        var (tower, _) = await service.EnsureTowerAsync(device);

        var report = new TowerAdoptionReport();
        await service.MergeEquipmentAsync(device, tower, new List<RouterNeighbor>
        {
            new() { Address = "10.200.0.5", MacAddress = "AA:BB:CC:00:00:01", Identity = "core", Method = "MNDP" },
            new() { Address = "10.5.0.3", MacAddress = "AA:BB:CC:00:00:02", Identity = "sector-2", Method = "MNDP" }
        }, report);

        // النواةُ ليست علبةً على هذا البرجِ بل سيرفرٌ في صفحتِهِ — أمّا القطاعُ فيُعرَّف.
        Assert.Equal(1, report.EquipmentAdded);
        Assert.Contains(report.Notes, n => n.Contains("سيرفر"));
        var card = Assert.Single(await context.AccessPoints.Where(a => a.TowerSiteId == tower.Id).ToListAsync());
        Assert.Equal("sector-2", card.Name);
    }

    [MySqlFact]
    public async Task TheDhcpListIsClientsNotTowerEquipment()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برجُ نقطةٍ لاسلكية", "10.200.0.81");
        var service = Service(context);
        var (tower, _) = await service.EnsureTowerAsync(device);

        var report = new TowerAdoptionReport();
        await service.MergeEquipmentAsync(device, tower, new List<RouterNeighbor>
        {
            new() { Address = "192.168.10.11", MacAddress = "F4:1E:57:00:00:01", Identity = "phone-a", Method = "MAC-Server" },
            new() { Address = "192.168.10.12", MacAddress = "F4:1E:57:00:00:02", Identity = "laptop-b", Method = "MAC-Server" }
        }, report);

        Assert.Equal(0, report.EquipmentSeen);
        Assert.Equal(0, report.EquipmentAdded);
        Assert.Empty(await context.AccessPoints.Where(a => a.TowerSiteId == tower.Id).ToListAsync());
    }

    // ===== العتاد =====

    /// <summary>
    /// المُجمِّعُ وحدَهُ يُختبَرُ هنا، فلا قراءةَ من راوتر: المايكروتيكُ يُمرَّرُ فارغاً
    /// لأنَّ الدمجَ لا يلمسُهُ — وإن لمسَهُ يوماً فالاختبارُ يصرخُ لا ينفذُ بصمت.
    /// </summary>
    private static TowerAdoptionService Service(AppDbContext context) =>
        new(context, null!,
            new AuditService(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
            NullLogger<TowerAdoptionService>.Instance);

    private sealed class AdoptDb : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private bool _disposed;

        private AdoptDb(string adminConnectionString, string databaseName,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            Options = options;
            Secrets = secrets;
        }

        public DbContextOptions<AppDbContext> Options { get; }
        public SecretProtector Secrets { get; }

        public static async Task<AdoptDb> CreateAsync()
        {
            var server = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")!;
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_toweradopt_{Guid.NewGuid():N}";

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await ExecAsync(connection, $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var db = new AdoptDb(
                admin.ToString(),
                name,
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)).Options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = db.CreateContext();
                await context.Database.EnsureCreatedAsync();
                return db;
            }
            catch
            {
                await db.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateContext() => new(Options, Secrets);

        public async Task<MikroTikDevice> AddDeviceAsync(AppDbContext context, string name, string ip)
        {
            var device = new MikroTikDevice
            {
                Name = name,
                Region = "ريف دمشق",
                IpAddress = ip,
                IsEnabled = true,
                CreatedAt = DateTime.Now
            };
            context.MikroTikDevices.Add(device);
            await context.SaveChangesAsync();
            return device;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await using var cleanup = new MySqlConnection(_adminConnectionString);
            await cleanup.OpenAsync();
            await ExecAsync(cleanup, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }

        private static async Task ExecAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL tower-adoption tests.";
        }
    }
}
