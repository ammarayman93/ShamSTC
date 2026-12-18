using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

public sealed class RadioInventoryTests
{
    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string>()).Build();

    private static AuditService Audit(AppDbContext context) =>
        new(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);

    private static RadioControlService RadioService(AppDbContext context) =>
        new(context, Audit(context), Config(),
            new RouterCircuitBreaker(Config(), NullLogger<RouterCircuitBreaker>.Instance),
            NullLogger<RadioControlService>.Instance, new IRadioDriver[]
            {
                new RadioRouterOsDriver(TimeSpan.FromSeconds(1)),
                new RadioAirOsDriver(TimeSpan.FromSeconds(1)),
                new RadioMimosaDriver(TimeSpan.FromSeconds(1)),
                new RadioTemplateDriver(TimeSpan.FromSeconds(1))
            });

    private static PtpLinkService LinkService(AppDbContext context) =>
        new(context, Audit(context));

    [MySqlFact]
    public async Task ReceiverLinksToTransmitterAndRefusesGuessesAndOrphans()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = RadioService(ctx);

        var tx = await svc.Create(new RadioDevice
        {
            Name = "مرسِل المزة", Vendor = "MikroTik", Role = "Transmitter", Kind = "PtP",
            ManagementIp = "10.5.4.1", Port = 443, UseTls = true
        });
        var rx = await svc.Create(new RadioDevice
        {
            Name = "مستقبِل صحنايا", Vendor = "Ubiquiti", Role = "Receiver", Kind = "Dish",
            ManagementIp = "10.5.4.9", Port = 443, UseTls = true, ParentDeviceId = tx.Id
        });
        Assert.Equal(tx.Id, rx.ParentDeviceId);

        var detailTx = await svc.GetDetail(tx.Id);
        Assert.Equal(rx.Id, Assert.Single(detailTx.Children).Id);
        Assert.Null(detailTx.Parent);
        var detailRx = await svc.GetDetail(rx.Id);
        Assert.Equal(tx.Id, detailRx.Parent.Id);
        Assert.Empty(detailRx.ReviewNotes);

        // مستقبلٌ بلا مرسِل يبقى بلا علاقة ويُعرض للمراجعة ولا يُخمَّن له أب.
        var orphan = await svc.Create(new RadioDevice
        {
            Name = "مستقبِل بلا مرسِل", Vendor = "MikroTik", Role = "Receiver", Kind = "Dish",
            ManagementIp = "10.5.4.10", Port = 443, UseTls = true
        });
        Assert.Null(orphan.ParentDeviceId);
        var detailOrphan = await svc.GetDetail(orphan.Id);
        Assert.Null(detailOrphan.Parent);
        Assert.Contains(detailOrphan.ReviewNotes, n => OrdinalText.In("مستقبِل بلا مرسِل", n));

        // المرسِل لا يحمل أباً ولو أُرسل له: العلاقة للمستقبلات وحدها.
        var tx2 = await svc.Create(new RadioDevice
        {
            Name = "مرسِل ثانٍ", Vendor = "MikroTik", Role = "Transmitter", Kind = "PtP",
            ManagementIp = "10.5.4.2", Port = 443, UseTls = true, ParentDeviceId = tx.Id
        });
        Assert.Null(tx2.ParentDeviceId);

        // المستقبل لا يُربط بمستقبل آخر.
        var wrongParent = await Assert.ThrowsAsync<Exception>(() => svc.Update(orphan.Id, new RadioDevice
        {
            Name = "مستقبِل بلا مرسِل", Vendor = "MikroTik", Role = "Receiver", Kind = "Dish",
            ManagementIp = "10.5.4.10", Port = 443, UseTls = true, ParentDeviceId = rx.Id
        }));
        OrdinalText.Has("يجب أن يكون مرسِلاً", wrongParent.Message);

        // لا يرتبط الجهاز بنفسه.
        var selfParent = await Assert.ThrowsAsync<Exception>(() => svc.Update(rx.Id, new RadioDevice
        {
            Name = "مستقبِل صحنايا", Vendor = "Ubiquiti", Role = "Receiver", Kind = "Dish",
            ManagementIp = "10.5.4.9", Port = 443, UseTls = true, ParentDeviceId = rx.Id
        }));
        OrdinalText.Has("لا يرتبط الجهاز بنفسه", selfParent.Message);

        // لا يُحذف مرسِلٌ تحته مستقبلات مرتبطة.
        var blocked = await Assert.ThrowsAsync<Exception>(() => svc.Delete(tx.Id));
        OrdinalText.Has("مستقبلات مرتبطة", blocked.Message);

        Assert.True(await svc.Delete(orphan.Id));
        Assert.True(await svc.Delete(rx.Id));
        Assert.True(await svc.Delete(tx.Id));
    }

    [MySqlFact]
    public async Task CategoriesFiltersAndLinkedPtpLinksSelectExactSets()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = RadioService(ctx);
        var links = LinkService(ctx);

        var tower1 = new TowerSite { Name = "برج المزة", Code = "TW-MZ" };
        var tower2 = new TowerSite { Name = "برج صحنايا", Code = "TW-SN" };
        ctx.TowerSites.AddRange(tower1, tower2);
        await ctx.SaveChangesAsync();

        var tx = await svc.Create(new RadioDevice
        {
            Name = "مرسِل المزة", Vendor = "MikroTik", Role = "Transmitter", Kind = "PtP",
            Model = "LHG 5", TowerSiteId = tower1.Id, ManagementIp = "10.5.4.1", Port = 443, UseTls = true
        });
        var rx = await svc.Create(new RadioDevice
        {
            Name = "مستقبِل صحنايا", Vendor = "Ubiquiti", Role = "Receiver", Kind = "Dish",
            Model = "LHG 5", TowerSiteId = tower1.Id, ParentDeviceId = tx.Id,
            ManagementIp = "10.5.4.9", Port = 443, UseTls = true, Lifecycle = "Pending"
        });
        var ap = await svc.Create(new RadioDevice
        {
            Name = "قطاع المزة", Vendor = "MikroTik", Role = "Unknown", Kind = "Sector",
            Model = "NetMetal", TowerSiteId = tower2.Id, ManagementIp = "10.6.0.5", Port = 443, UseTls = true
        });
        var rx2 = await svc.Create(new RadioDevice
        {
            Name = "مستقبِل درعا", Vendor = "Cambium", Role = "Receiver", Kind = "CPE",
            Model = "ePMP", TowerSiteId = tower2.Id, ManagementIp = "10.10.0.7", Port = 443, UseTls = true,
            Lifecycle = "Rejected"
        });
        await ctx.Database.ExecuteSqlRawAsync("UPDATE RadioDevices SET Status = 'Online' WHERE Id = {0}", rx.Id);

        var link = await links.CreateLink(new PtpLinkInput
        {
            Name = "المزة ← صحنايا", FromTowerSiteId = tower1.Id, ToTowerSiteId = tower2.Id,
            FromDeviceId = tx.Id, ToDeviceId = rx.Id, LinkRole = "Backbone"
        });
        Assert.Equal(tx.Id, link.FromDeviceId);
        Assert.Equal(rx.Id, link.ToDeviceId);

        async Task<int[]> Ids(string category = null, int? towerId = null, string vendor = null,
            string model = null, string status = null, string lifecycle = null, string ipRange = null)
        {
            var list = await svc.GetDevices(towerId, vendor, status, null, model, ipRange, null, null, lifecycle, category);
            return list.Select(d => d.Id).OrderBy(id => id).ToArray();
        }

        int[] Expect(params RadioDevice[] devices) => devices.Select(d => d.Id).OrderBy(id => id).ToArray();

        Assert.Equal(Expect(tx, rx), await Ids(category: "ptp"));
        Assert.Equal(new[] { tx.Id }, await Ids(category: "transmitters"));
        Assert.Equal(Expect(rx, rx2), await Ids(category: "receivers"));
        Assert.Equal(Expect(tx, rx, ap, rx2), await Ids(category: "all"));

        Assert.Equal(Expect(tx, rx), await Ids(towerId: tower1.Id));
        Assert.Equal(new[] { rx.Id }, await Ids(vendor: "Ubiquiti"));
        Assert.Equal(Expect(tx, rx), await Ids(model: "LHG 5"));
        Assert.Equal(new[] { rx.Id }, await Ids(status: "Online"));
        Assert.Equal(new[] { rx.Id }, await Ids(lifecycle: "Pending"));
        Assert.Equal(new[] { rx2.Id }, await Ids(lifecycle: "Rejected"));

        Assert.Equal(Expect(tx, rx), await Ids(ipRange: "10.5.4.0/24"));
        Assert.Equal(Expect(rx, ap), await Ids(ipRange: "10.5.4.9-10.6.0.5"));
        Assert.Equal(Expect(tx, rx), await Ids(ipRange: "10.5.4."));
        Assert.Equal(new[] { ap.Id }, await Ids(ipRange: "10.6.0.5"));
        Assert.Equal(new[] { rx.Id }, await Ids(category: "receivers", towerId: tower1.Id));

        await Assert.ThrowsAsync<Exception>(() => svc.GetDevices(null, null, null, null, null, null, null, null, "UnknownLC"));
        await Assert.ThrowsAsync<Exception>(() => svc.GetDevices(null, null, null, null, null, null, null, null, null, "bogus"));
        await Assert.ThrowsAsync<Exception>(() => svc.GetDevices(null, null, null, null, null, "10.0.0.0/99"));

        var meta = await svc.GetMeta();
        Assert.Contains("MikroTik", meta.Vendors);
        Assert.Contains("Ubiquiti", meta.Vendors);
        Assert.Contains("Cambium", meta.Vendors);
        Assert.Contains("LHG 5", meta.Models);
        Assert.Contains("Online", meta.Statuses);
        Assert.Contains("PtP", meta.Kinds);
        Assert.Contains("Pending", meta.Lifecycles);

        var shaped = await svc.ShapeMany(await svc.GetDevices(null, null, null, null));
        var shapeRx = shaped.Single(d => d.Id == rx.Id);
        Assert.Equal(tx.Name, shapeRx.ParentDeviceName);
        Assert.False(shapeRx.NeedsRelationReview);
        Assert.True(shaped.Single(d => d.Id == rx2.Id).NeedsRelationReview);
        Assert.True(shaped.Single(d => d.Id == ap.Id).NeedsRelationReview);
        Assert.Equal("Approved", shaped.Single(d => d.Id == tx.Id).Lifecycle);

        var detailTx = await svc.GetDetail(tx.Id);
        var rel = Assert.Single(detailTx.PtpLinks);
        Assert.Equal(link.Id, rel.LinkId);
        Assert.Equal(rx.Id, rel.PeerDeviceId);
        Assert.Equal(rx.Name, rel.PeerDeviceName);
        Assert.True(rel.FromLinked);
        Assert.True(rel.ToLinked);
        Assert.Empty(detailTx.ReviewNotes);

        var detailRx2 = await svc.GetDetail(rx2.Id);
        Assert.Contains(detailRx2.ReviewNotes, n => OrdinalText.In("مستقبِل بلا مرسِل", n));

        // حذف المرسِل الذي تحته مستقبلات ممنوع، وحذف المستقبِل المرتبط بوصلة PTP ممنوع.
        var blockedByChildren = await Assert.ThrowsAsync<Exception>(() => svc.Delete(tx.Id));
        OrdinalText.Has("مستقبلات مرتبطة", blockedByChildren.Message);
        var blockedByLink = await Assert.ThrowsAsync<Exception>(() => svc.Delete(rx.Id));
        OrdinalText.Has("مرتبط بوصلة PTP", blockedByLink.Message);
    }

    [MySqlFact]
    public async Task DeviceAndLinkSecretsAreEncryptedStoredAndLegacyPlaintextStillReads()
    {
        await using var db = await RadioTestDb.CreateAsync();
        const string deviceSecret = "device-secret-777";
        const string linkFrom = "link-from-secret-111";
        const string linkTo = "link-to-secret-222";
        const string linkKey = "license-key-333";

        RadioDevice tx;
        RadioDevice rx;
        PtpLink link;
        using (var ctx = db.CreateContext())
        {
            var svc = RadioService(ctx);
            tx = await svc.Create(new RadioDevice
            {
                Name = "مرسِل", Vendor = "MikroTik", Role = "Transmitter", Kind = "PtP",
                ManagementIp = "10.5.4.1", Port = 443, UseTls = true, Password = deviceSecret
            });
            rx = await svc.Create(new RadioDevice
            {
                Name = "مستقبِل", Vendor = "Ubiquiti", Role = "Receiver", Kind = "Dish",
                ManagementIp = "10.5.4.9", Port = 443, UseTls = true, ParentDeviceId = tx.Id
            });

            var storedDevice = await db.ScalarAsync($"SELECT Password FROM RadioDevices WHERE Id = {tx.Id}");
            Assert.StartsWith(SecretProtector.Prefix, storedDevice);
            Assert.NotEqual(deviceSecret, storedDevice);
            Assert.DoesNotContain(deviceSecret, storedDevice);

            var shaped = await svc.Shape(await svc.GetDevice(tx.Id));
            Assert.True(shaped.HasPassword);
            Assert.DoesNotContain(deviceSecret, JsonSerializer.Serialize(shaped));
            Assert.DoesNotContain(deviceSecret, JsonSerializer.Serialize(await svc.GetDetail(tx.Id)));

            var links = LinkService(ctx);
            link = await links.CreateLink(new PtpLinkInput
            {
                Name = "المزة ← صحنايا", FromDeviceId = tx.Id, ToDeviceId = rx.Id,
                FromPassword = linkFrom, ToPassword = linkTo, FromUnlockKey = linkKey,
                LinkRole = "Backbone"
            });

            foreach (var (exp, plain) in new[]
                     {
                         ("FromPassword", linkFrom), ("ToPassword", linkTo), ("FromUnlockKey", linkKey)
                     })
            {
                var stored = await db.ScalarAsync($"SELECT `{exp}` FROM PtpLinks WHERE Id = {link.Id}");
                Assert.StartsWith(SecretProtector.Prefix, stored);
                Assert.DoesNotContain(plain, stored);
            }

            // فك التشفير يعمل عند القراءة عبر الكيان.
            ctx.ChangeTracker.Clear();
            var loaded = await links.GetLink(link.Id);
            Assert.Equal(linkFrom, loaded.FromPassword);
            Assert.Equal(linkTo, loaded.ToPassword);
            Assert.Equal(linkKey, loaded.FromUnlockKey);

            // صف قديم بنص صريح: يُقرأ كما هو دون فقد ولا يُفسد القراءة.
            await ctx.Database.ExecuteSqlRawAsync(@"INSERT INTO RadioDevices
                (Name, Vendor, Role, Kind, ManagementIp, Port, UseTls, Password, Lifecycle, Status, CreatedAt)
                VALUES ('قديم', 'MikroTik', 'Unknown', 'Unknown', '10.9.9.9', 80, 0,
                        'legacy-plain-555', 'Approved', 'Unknown', NOW())");
        }

        using (var ctx2 = db.CreateContext())
        {
            var legacy = await ctx2.RadioDevices.AsNoTracking().FirstAsync(d => d.Name == "قديم");
            Assert.Equal("legacy-plain-555", legacy.Password);

            // تغيير السرّ عبر الخدمة يشفّره في المخزن ويُقرأ بعده بالقيمة الجديدة.
            var svc2 = RadioService(ctx2);
            await svc2.Update(legacy.Id, new RadioDevice
            {
                Name = "قديم", Vendor = "MikroTik", Role = "Unknown", Kind = "Unknown",
                ManagementIp = "10.9.9.9", Port = 80, UseTls = false, Password = "rotated-secret-666"
            });
        }

        var rotated = await db.ScalarAsync("SELECT Password FROM RadioDevices WHERE Name = 'قديم'");
        Assert.StartsWith(SecretProtector.Prefix, rotated);
        OrdinalText.Lacks("rotated-secret-666", rotated);
        OrdinalText.Lacks("legacy-plain-555", rotated);

        using (var ctx3 = db.CreateContext())
        {
            var reread = await ctx3.RadioDevices.AsNoTracking().FirstAsync(d => d.Name == "قديم");
            Assert.Equal("rotated-secret-666", reread.Password);
        }
    }

    [MySqlFact]
    public async Task LinkSidesMustBeDistinctExistingDevicesOrNamedEndpoints()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = RadioService(ctx);
        var links = LinkService(ctx);

        var a = await svc.Create(new RadioDevice
        {
            Name = "جهاز أ", Vendor = "MikroTik", Role = "Transmitter", Kind = "PtP",
            ManagementIp = "10.5.4.1", Port = 443, UseTls = true
        });

        var same = await Assert.ThrowsAsync<Exception>(() => links.CreateLink(new PtpLinkInput
        {
            Name = "وصلة لنفسها", FromDeviceId = a.Id, ToDeviceId = a.Id, LinkRole = "Backbone"
        }));
        OrdinalText.Has("لا يكونان الجهاز نفسه", same.Message);

        var missing = await Assert.ThrowsAsync<Exception>(() => links.CreateLink(new PtpLinkInput
        {
            Name = "وصلة لجهاز وهمي", FromDeviceId = a.Id, ToDeviceId = 99999, LinkRole = "Backbone"
        }));
        OrdinalText.Has("جهاز الطرف الثاني غير موجود", missing.Message);

        var missingSide = await Assert.ThrowsAsync<Exception>(() => links.CreateLink(new PtpLinkInput
        {
            Name = "وصلة بلا طرف", FromDeviceId = a.Id, LinkRole = "Backbone"
        }));
        OrdinalText.Has("الطرف الثاني", missingSide.Message);

        // وصلة قديمة بطرفٍ اسمي حر تبقى مقبولة.
        var legacy = await links.CreateLink(new PtpLinkInput
        {
            Name = "وصلة قديمة", FromEndpoint = "موقع أ", ToEndpoint = "موقع ب", LinkRole = "Backbone"
        });
        Assert.Null(legacy.FromDeviceId);
        Assert.Null(legacy.ToDeviceId);
        Assert.Equal("موقع أ", legacy.FromEndpoint);
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL radio-inventory tests.";
        }
    }
}

internal sealed class RadioTestDb : IAsyncDisposable
{
    private readonly string _adminConnectionString;
    private readonly string _databaseName;
    private readonly string _connectionString;
    private bool _disposed;

    private RadioTestDb(string adminConnectionString, string databaseName, string connectionString,
        DbContextOptions<AppDbContext> options, SecretProtector secrets)
    {
        _adminConnectionString = adminConnectionString;
        _databaseName = databaseName;
        _connectionString = connectionString;
        Options = options;
        Secrets = secrets;
    }

    public DbContextOptions<AppDbContext> Options { get; }
    public SecretProtector Secrets { get; }

    public static async Task<RadioTestDb> CreateAsync()
    {
        var server = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")
            ?? throw new InvalidOperationException("SHAMSTC_TEST_MYSQL is not set");
        var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
        var name = $"shamstc_radio_{Guid.NewGuid():N}";

        await using (var connection = new MySqlConnection(admin.ToString()))
        {
            await connection.OpenAsync();
            await using var command = new MySqlCommand(
                $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", connection);
            await command.ExecuteNonQueryAsync();
        }

        var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
        var db = new RadioTestDb(
            admin.ToString(),
            name,
            connectionString,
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

    public async Task<string> ScalarAsync(string sql)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync());
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<List<string>> QueryStringsAsync(string sql)
    {
        var rows = new List<string>();
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0)));
        return rows;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await using var cleanup = new MySqlConnection(_adminConnectionString);
        await cleanup.OpenAsync();
        await using var command = new MySqlCommand($"DROP DATABASE IF EXISTS `{_databaseName}`", cleanup);
        await command.ExecuteNonQueryAsync();
    }
}
