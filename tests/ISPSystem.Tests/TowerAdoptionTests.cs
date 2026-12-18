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
using Microsoft.Extensions.Configuration;
using System.Threading;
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
        OrdinalText.Has("لم تُقرَأْ تجهيزاتُهُ", unread.Sentence);
        OrdinalText.Has("الراوتر لا يستجيب", unread.Sentence);
        Assert.False(unread.EquipmentRead);

        var read = new TowerAdoptionReport { TowerName = "برج المزة", TowerIsNew = true, EquipmentSeen = 4, EquipmentAdded = 4 };
        OrdinalText.Has("4 تجهيزاً", read.Sentence);
        OrdinalText.Lacks("لم تُقرَأْ", read.Sentence);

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
        Assert.Equal(1, first.RadiosAdded);

        // عنوانُ الإدارةِ تبدّلَ بينَ مساءٍ وصباح: البطاقةُ نفسُها تنتقلُ لا تتكرّر.
        seen[0].Address = "10.5.0.22";
        var second = new TowerAdoptionReport();
        await service.MergeEquipmentAsync(device, tower, seen, second);

        Assert.Equal(0, second.RadiosAdded);
        Assert.Equal(1, second.RadiosRefreshed);

        var cards = await context.RadioDevices.Where(a => a.TowerSiteId == tower.Id).ToListAsync();
        Assert.Single(cards);
        Assert.Equal("10.5.0.22", cards[0].ManagementIp);
        Assert.Equal("sector-1", cards[0].Name);
        Assert.Equal("AA:BB:CC:DD:EE:01", cards[0].MacAddress);
    }

    [MySqlFact]
    public async Task ACardTheOperatorWroteKeepsItsNameAndIntentionalBlanks()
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
        Assert.Null(card.Model);
        Assert.Null(card.MacAddress);
        Assert.True(Assert.Single(await context.DiscoveryOwnerships.ToListAsync()).IsManual);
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
        Assert.Contains(report.Notes, n => OrdinalText.In("برجٍ آخر", n));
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
        Assert.Contains(report.Notes, n => OrdinalText.In("سيرفر", n));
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

    [Theory]
    [InlineData("LHG 5", "MikroTik", "backbone-transmitter", "MikroTik", false)]
    [InlineData("NanoBeam 5AC", "Ubiquiti", "ptp-to-other-tower", "Ubiquiti", false)]
    [InlineData("airFiber 5XHD", "Ubiquiti", "sector", "Ubiquiti", true)]
    [InlineData("B5c", "Mimosa", "receiver", "Mimosa", true)]
    [InlineData("PTP 670", "Cambium", "ap", "Cambium", true)]
    [InlineData("CRS326", "MikroTik", "airFiber-PTP-transmitter", null, false)]
    [InlineData("UniFi Switch", "Ubiquiti", "LHG 5", null, false)]
    public void HardwareNotIdentityDeterminesRadioClassification(string model, string platform, string name, string? vendor, bool ptp)
    {
        var actual = TowerAdoptionService.Classify(new RouterNeighbor { Model = model, Platform = platform, Identity = name });
        Assert.Equal(vendor, actual.Vendor);
        Assert.Equal(ptp, actual.PtpOnly);
    }

    [Theory]
    [InlineData("aa-bb-cc-dd-ee-02", "AA:BB:CC:DD:EE:02")]
    [InlineData("aabb.ccdd.ee02", "AA:BB:CC:DD:EE:02")]
    [InlineData("AABBCCDDEE02", "AA:BB:CC:DD:EE:02")]
    [InlineData("00:00:00:00:00:00", null)]
    [InlineData("FF:FF:FF:FF:FF:FF", null)]
    [InlineData("01:00:5E:00:00:01", null)]
    [InlineData("not-aa:bb:cc:dd:ee:02", null)]
    public void OnlyValidUnicastMacsAreIdentities(string value, string? expected)
        => Assert.Equal(expected, DiscoveryInventory.Mac(value));

    [Fact]
    public void DiscoveryOwnershipUsesBoundedUniqueIdentityAndNonCascadingTarget()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql("Server=localhost;Database=unused;User=test", new MySqlServerVersion(new Version(8, 0, 36))).Options;
        using var context = new AppDbContext(options,
            new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));
        var entity = context.Model.FindEntityType(typeof(DiscoveryOwnership))!;
        Assert.Equal(16, entity.FindProperty(nameof(DiscoveryOwnership.Kind))!.GetMaxLength());
        Assert.Equal(96, entity.FindProperty(nameof(DiscoveryOwnership.Identity))!.GetMaxLength());
        Assert.Contains(entity.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name)
            .SequenceEqual(new[] { "Kind", "Identity" }));
        Assert.Empty(entity.GetForeignKeys());
    }

    [MySqlFact]
    public async Task SightingsCreateUnknownRadiosAndOnlyIncompletePtpDraftsWithoutSecrets()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        device.Username = "router-admin";
        device.Password = "not-for-neighbors";
        await context.SaveChangesAsync();
        var sightings = new List<RouterNeighbor>
        {
            Neighbor("LHG 5", "10.5.0.1", "AA:BB:CC:DD:EE:01"),
            Neighbor("airFiber 5XHD", "10.5.0.2", "AA:BB:CC:DD:EE:02"),
            Neighbor("CRS326", "10.5.0.3", "AA:BB:CC:DD:EE:03")
        };
        sightings.Add(sightings[0]);
        var report = await Service(context).MergeSightingsAsync(device, sightings);
        Assert.Equal(2, report.RadiosAdded);
        Assert.Equal(1, report.EquipmentAdded);
        Assert.Equal(1, report.PtpDraftsAdded);
        Assert.Equal(3, report.EquipmentSeen);
        Assert.Single(await context.NasRouters.Where(n => n.MikroTikDeviceId == device.Id && n.TowerSiteId == report.TowerSiteId).ToListAsync());
        Assert.All(await context.RadioDevices.ToListAsync(), r =>
        {
            Assert.Null(r.Username);
            Assert.Null(r.Password);
            Assert.Null(r.TemplateId);
            Assert.Equal("Unknown", r.Role);
            Assert.Equal("NeedsConfig", r.Status);
        });
        Assert.Equal("Unknown", (await context.RadioDevices.SingleAsync(r => r.Model == "LHG 5")).Kind);
        var link = Assert.Single(await context.PtpLinks.ToListAsync());
        Assert.Equal(report.TowerSiteId, link.FromTowerSiteId);
        Assert.Equal("10.5.0.2", link.FromIp);
        Assert.Null(link.ToTowerSiteId);
        Assert.Null(link.ToEndpoint);
        Assert.Null(link.ToIp);
        Assert.Null(link.ToMac);
        Assert.Null(link.FromUsername);
        Assert.Null(link.FromPassword);
        Assert.Null(link.FromUnlockKey);
        Assert.Null(link.ToPassword);
        Assert.Equal("Unknown", link.LinkRole);
        OrdinalText.Has("غير متحقق", link.Name);
        OrdinalText.Has("غير مكتملة", link.Notes);
        var again = await Service(context).MergeSightingsAsync(device, sightings);
        Assert.Equal(0, again.RadiosAdded + again.PtpDraftsAdded + again.EquipmentAdded);
        Assert.Equal(2, await context.RadioDevices.CountAsync());
    }

    [MySqlFact]
    public async Task MacOnlyRadioDiscoveryAndClearingWorkWithLegacyRequiredManagementIp()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        await context.Database.ExecuteSqlRawAsync("ALTER TABLE RadioDevices MODIFY COLUMN ManagementIp VARCHAR(64) NOT NULL");
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        var n = Neighbor("LHG 5", null!, "AA:BB:CC:DD:EE:01");
        var first = await Service(context).MergeSightingsAsync(device, new() { n });
        Assert.Equal(1, first.RadiosAdded);
        var radio = await context.RadioDevices.AsNoTracking().SingleAsync();
        Assert.Equal(string.Empty, radio.ManagementIp);
        Assert.True(RadioControlService.NeedsConfiguration(radio));

        n.Address = "10.5.0.1";
        await Service(context).MergeSightingsAsync(device, new() { n });
        Assert.Equal(n.Address, (await context.RadioDevices.AsNoTracking().SingleAsync()).ManagementIp);
        await RadioService(context).Update(radio.Id, new RadioDevice
        {
            Name = "عنوان محذوف يدوياً", Vendor = "MikroTik", TowerSiteId = radio.TowerSiteId,
            ManagementIp = null, MacAddress = n.MacAddress, Port = 8728
        });
        Assert.Equal(string.Empty, (await context.RadioDevices.AsNoTracking().SingleAsync()).ManagementIp);

        await using var fresh = db.CreateContext();
        n.Address = "10.5.0.2";
        var again = await Service(fresh).MergeSightingsAsync(device, new() { n });
        Assert.Equal(0, again.RadiosAdded);
        var cleared = await fresh.RadioDevices.AsNoTracking().SingleAsync();
        Assert.Equal(radio.Id, cleared.Id);
        Assert.Equal(string.Empty, cleared.ManagementIp);
        Assert.True(RadioControlService.NeedsConfiguration(cleared));
    }

    [MySqlFact]
    public async Task LongNeighborInterfaceAndVersionFitLegacyPtpColumns()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        await context.Database.ExecuteSqlRawAsync(
            "ALTER TABLE PtpLinks MODIFY COLUMN FromPort VARCHAR(40) NULL, MODIFY COLUMN Notes VARCHAR(600) NULL");
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        var n = Neighbor("airFiber 5XHD", "10.5.0.1", "AA:BB:CC:DD:EE:01");
        n.Interface = new string('س', 140);
        n.Version = new string('ن', 1200);
        var report = await Service(context).MergeSightingsAsync(device, new() { n });
        Assert.Equal(1, report.RadiosAdded);
        Assert.Equal(1, report.PtpDraftsAdded);
        var tracked = context.PtpLinks.Local.Single();
        Assert.Equal(n.Interface[..40], tracked.FromPort);
        Assert.Equal(600, tracked.Notes.Length);
        var link = await context.PtpLinks.AsNoTracking().SingleAsync();
        Assert.Equal(n.Interface[..40], link.FromPort);
        Assert.Equal(600, link.Notes.Length);
        OrdinalText.Has("غير مكتملة", link.Notes);
        OrdinalText.Has(n.Version[..100], link.Notes);
    }

    [MySqlFact]
    public async Task RadioEditsBlanksAndRelocationSurviveRediscoveryAndDeletionSurvivesNewContext()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج أول", "10.200.0.1");
        var n = Neighbor("LHG 5", "10.5.0.1", "AA:BB:CC:DD:EE:01");
        await Service(context).MergeSightingsAsync(device, new() { n });
        var radio = await context.RadioDevices.SingleAsync();
        var elsewhere = new TowerSite { Name = "برج آخر" };
        context.TowerSites.Add(elsewhere);
        await context.SaveChangesAsync();
        await RadioService(context).Update(radio.Id, new RadioDevice
        {
            Name = "اسمي اليدوي", Vendor = "MikroTik", Role = "Unknown", Kind = "Unknown",
            TowerSiteId = elsewhere.Id, ManagementIp = "", MacAddress = "", Model = "", Notes = "", Port = 8728
        });
        n.Address = "10.5.0.99";
        n.Model = "LHG XL 5";
        await Service(context).MergeSightingsAsync(device, new() { n });
        Assert.Equal(elsewhere.Id, radio.TowerSiteId);
        Assert.Equal("اسمي اليدوي", radio.Name);
        Assert.Equal("Unknown", radio.Role);
        Assert.Equal(string.Empty, radio.ManagementIp);
        Assert.Null(radio.Model);
        Assert.Null(radio.MacAddress);
        Assert.Null(radio.Notes);
        Assert.True(await RadioService(context).Delete(radio.Id));
        await using var fresh = db.CreateContext();
        var report = await Service(fresh).MergeSightingsAsync(device, new() { n });
        Assert.Equal(1, report.Suppressed);
        Assert.Empty(await fresh.RadioDevices.ToListAsync());
    }

    [MySqlFact]
    public async Task IpOnlyEquipmentPromotesToMacAndKeepsDeletionAcrossAddressChanges()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        var n = Neighbor("CRS326", "10.5.0.1", null);
        await Service(context).MergeSightingsAsync(device, new() { n });
        var ap = await context.AccessPoints.SingleAsync();
        n.MacAddress = "aa-bb-cc-dd-ee-01";
        await Service(context).MergeSightingsAsync(device, new() { n });
        Assert.Equal("AA:BB:CC:DD:EE:01", ap.MacAddress);
        Assert.Equal(2, await context.DiscoveryOwnerships.CountAsync());
        var other = new TowerSite { Name = "موقع يدوي" };
        context.TowerSites.Add(other);
        await context.SaveChangesAsync();
        var inventory = new NetworkInventoryService(context, Audit(context), null!);
        await inventory.UpdateAccessPoint(ap.Id, "اسمي", other.Id, "", "", "", "");
        n.Address = "10.5.0.9";
        await Service(context).MergeSightingsAsync(device, new() { n });
        Assert.Equal("", ap.ManagementIp);
        Assert.Equal("", ap.Model);
        Assert.Equal(other.Id, ap.TowerSiteId);
        Assert.True(await inventory.DeleteAccessPoint(ap.Id));
        await using var fresh = db.CreateContext();
        var report = await Service(fresh).MergeSightingsAsync(device, new() { n });
        Assert.Equal(1, report.Suppressed);
        Assert.Empty(await fresh.AccessPoints.ToListAsync());
    }

    [MySqlFact]
    public async Task EditedIpAliasesPreventMaclessResurrectionForEveryInventoryKind()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        var apNeighbor = Neighbor("CRS326", "10.5.0.1", "AA:BB:CC:DD:EE:01");
        var radioNeighbor = Neighbor("airFiber 5XHD", "10.5.0.2", "AA:BB:CC:DD:EE:02");
        var initial = await Service(context).MergeSightingsAsync(device, new() { apNeighbor, radioNeighbor });
        var ap = await context.AccessPoints.SingleAsync();
        var radio = await context.RadioDevices.SingleAsync();
        var link = await context.PtpLinks.SingleAsync();
        var inventory = new NetworkInventoryService(context, Audit(context), null!);
        var ptp = new PtpLinkService(context, Audit(context));
        await inventory.UpdateAccessPoint(ap.Id, "عنوان جديد", initial.TowerSiteId, "", "", "10.5.0.11", "");
        await RadioService(context).Update(radio.Id, new RadioDevice
        {
            Name = "عنوان جديد", Vendor = "Ubiquiti", TowerSiteId = initial.TowerSiteId,
            ManagementIp = "10.5.0.12", MacAddress = radioNeighbor.MacAddress, Port = 443, UseTls = true
        });
        await ptp.UpdateLink(link.Id, new PtpLinkInput
        {
            Name = "عنوان جديد", FromTowerSiteId = initial.TowerSiteId, FromIp = "10.5.0.12",
            FromMac = radioNeighbor.MacAddress, LinkRole = "Unknown"
        });

        foreach (var (kind, id, oldIp, newIp) in new[]
        {
            (DiscoveryInventory.AccessPointKind, ap.Id, "10.5.0.1", "10.5.0.11"),
            (DiscoveryInventory.RadioKind, radio.Id, "10.5.0.2", "10.5.0.12"),
            (DiscoveryInventory.PtpKind, link.Id, "10.5.0.2", "10.5.0.12")
        })
        {
            var aliases = await context.DiscoveryOwnerships.AsNoTracking()
                .Where(o => o.Kind == kind && o.TargetId == id).ToListAsync();
            Assert.Equal(3, aliases.Count);
            Assert.Contains(aliases, o => o.Identity == $"ip:{initial.TowerSiteId}:{oldIp}");
            Assert.Contains(aliases, o => o.Identity == $"ip:{initial.TowerSiteId}:{newIp}");
            Assert.All(aliases, o => Assert.True(o.IsManual));
        }
        Assert.True(await RadioService(context).Delete(radio.Id));
        Assert.All(await context.DiscoveryOwnerships.AsNoTracking().Where(o => o.Kind == DiscoveryInventory.PtpKind).ToListAsync(),
            o => Assert.False(o.IsSuppressed));
        Assert.True(await ptp.DeleteLink(link.Id));
        Assert.True(await inventory.DeleteAccessPoint(ap.Id));
        Assert.All(await context.DiscoveryOwnerships.AsNoTracking().ToListAsync(), o => Assert.True(o.IsSuppressed));

        await using var fresh = db.CreateContext();
        var sightings = new List<RouterNeighbor>
        {
            Neighbor(null!, "10.5.0.1", null), Neighbor(null!, "10.5.0.11", null),
            Neighbor(null!, "10.5.0.2", null), Neighbor(null!, "10.5.0.12", null)
        };
        var report = await Service(fresh).MergeSightingsAsync(device, sightings);
        Assert.Equal(6, report.Suppressed);
        Assert.Equal(0, report.EquipmentAdded + report.RadiosAdded + report.PtpDraftsAdded);
        Assert.Empty(await fresh.AccessPoints.ToListAsync());
        Assert.Empty(await fresh.RadioDevices.ToListAsync());
        Assert.Empty(await fresh.PtpLinks.ToListAsync());
    }

    [MySqlFact]
    public async Task RelocationKeepsOldAndNewScopedIpAliasesWithoutSuppressingOtherTowers()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var a = await db.AddDeviceAsync(context, "البرج الأول", "10.200.0.1");
        var b = await db.AddDeviceAsync(context, "البرج الثاني", "10.200.0.2");
        var c = await db.AddDeviceAsync(context, "البرج الثالث", "10.200.0.3");
        var n = Neighbor("LHG 5", "10.5.0.1", "AA:BB:CC:DD:EE:01");
        var first = await Service(context).MergeSightingsAsync(a, new() { n });
        var second = await Service(context).MergeSightingsAsync(b, new());
        var radio = await context.RadioDevices.SingleAsync();
        await RadioService(context).Update(radio.Id, new RadioDevice
        {
            Name = "بطاقة منقولة", Vendor = "MikroTik", TowerSiteId = second.TowerSiteId,
            ManagementIp = n.Address, MacAddress = n.MacAddress, Port = 8728
        });
        Assert.True(await RadioService(context).Delete(radio.Id));
        var aliases = await context.DiscoveryOwnerships.AsNoTracking().ToListAsync();
        Assert.Contains(aliases, o => o.Identity == $"ip:{first.TowerSiteId}:{n.Address}");
        Assert.Contains(aliases, o => o.Identity == $"ip:{second.TowerSiteId}:{n.Address}");
        Assert.All(aliases, o => Assert.True(o.IsSuppressed));

        await using var fresh = db.CreateContext();
        n.MacAddress = null;
        n.Model = null;
        Assert.Equal(1, (await Service(fresh).MergeSightingsAsync(a, new() { n })).Suppressed);
        Assert.Equal(1, (await Service(fresh).MergeSightingsAsync(b, new() { n })).Suppressed);
        Assert.Empty(await fresh.RadioDevices.ToListAsync());
        Assert.Empty(await fresh.AccessPoints.ToListAsync());
        n.Model = "LHG 5";
        var third = await Service(fresh).MergeSightingsAsync(c, new() { n });
        Assert.Equal(1, third.RadiosAdded);
        Assert.Equal(third.TowerSiteId, (await fresh.RadioDevices.AsNoTracking().SingleAsync()).TowerSiteId);
    }

    [MySqlFact]
    public async Task ALongLivedSweepReloadsOwnershipAfterCrudWithoutLosingUnrelatedChanges()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var sweep = db.CreateContext();
        var device = await db.AddDeviceAsync(sweep, "برج", "10.200.0.1");
        var service = Service(sweep);
        var n = Neighbor("airFiber 5XHD", "10.5.0.1", "AA:BB:CC:DD:EE:01");
        var first = await service.MergeSightingsAsync(device,
            new() { Neighbor(n.Model, n.Address, null), n });
        var tower = await sweep.TowerSites.SingleAsync(t => t.Id == first.TowerSiteId);
        var radio = await sweep.RadioDevices.SingleAsync();
        var link = await sweep.PtpLinks.SingleAsync();
        Assert.Equal(4, sweep.DiscoveryOwnerships.Local.Count);
        Assert.All(sweep.DiscoveryOwnerships.Local, o => Assert.False(o.IsManual));
        await using (var edit = db.CreateContext())
        {
            await RadioService(edit).Update(radio.Id, new RadioDevice
            {
                Name = "تسمية يدوية", Vendor = "Ubiquiti", TowerSiteId = tower.Id,
                ManagementIp = n.Address, MacAddress = n.MacAddress, Port = 443, UseTls = true
            });
            await new PtpLinkService(edit, Audit(edit)).UpdateLink(link.Id, new PtpLinkInput
            {
                Name = "وصلة يدوية", FromTowerSiteId = tower.Id, FromIp = n.Address,
                FromMac = n.MacAddress, LinkRole = "Unknown"
            });
        }
        Assert.All(sweep.DiscoveryOwnerships.Local, o => Assert.False(o.IsManual));
        tower.Notes = "تعديل محلي لم يحفظ بعد";
        var unrelated = new TowerSite { Name = "برج محلي لم يحفظ بعد" };
        sweep.TowerSites.Add(unrelated);
        n.Address = "10.5.0.2";
        var second = new TowerAdoptionReport();
        await service.MergeEquipmentAsync(device, tower, new() { n }, second);
        Assert.Equal(0, second.RadiosAdded + second.PtpDraftsAdded);
        Assert.Equal(1, second.RadiosRefreshed);
        Assert.Equal(1, second.PtpDraftsRefreshed);
        await using var fresh = db.CreateContext();
        var savedRadio = await fresh.RadioDevices.SingleAsync();
        var savedLink = await fresh.PtpLinks.SingleAsync();
        Assert.Equal("10.5.0.1", savedRadio.ManagementIp);
        Assert.Equal("10.5.0.1", savedLink.FromIp);
        Assert.Equal("تسمية يدوية", savedRadio.Name);
        Assert.Equal("وصلة يدوية", savedLink.Name);
        Assert.All(await fresh.DiscoveryOwnerships.ToListAsync(), o => Assert.True(o.IsManual));
        Assert.Equal(tower.Notes, (await fresh.TowerSites.SingleAsync(t => t.Id == tower.Id)).Notes);
        Assert.True(unrelated.Id > 0);
        Assert.True(await fresh.TowerSites.AnyAsync(t => t.Id == unrelated.Id));
    }

    [MySqlFact]
    public async Task ConflictingMacsNeverMergeViaSharedIp()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        var first = Neighbor("LHG 5", "10.5.0.1", "AA:BB:CC:DD:EE:01");
        var other = Neighbor("LHG 5", "10.5.0.1", "AA:BB:CC:DD:EE:02");
        var conflict = await Service(context).MergeSightingsAsync(device, new() { first, other });
        Assert.Equal(2, conflict.Skipped);
        Assert.Empty(await context.RadioDevices.ToListAsync());
        await Service(context).MergeSightingsAsync(device, new() { first });
        var later = await Service(context).MergeSightingsAsync(device, new() { other });
        Assert.Equal(1, later.Skipped);
        Assert.Equal(first.MacAddress, (await context.RadioDevices.SingleAsync()).MacAddress);
        other.Address = "10.5.0.2";
        await Service(context).MergeSightingsAsync(device, new() { other });
        Assert.Equal(2, await context.RadioDevices.CountAsync());
    }

    [MySqlFact]
    public async Task ConflictingEditDoesNotStealOrSuppressAnotherCardsIpAlias()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        var first = Neighbor("LHG 5", "10.5.0.1", "AA:BB:CC:DD:EE:01");
        var other = Neighbor("LHG 5", "10.5.0.2", "AA:BB:CC:DD:EE:02");
        var initial = await Service(context).MergeSightingsAsync(device, new() { first, other });
        var cards = await context.RadioDevices.OrderBy(r => r.Id).ToListAsync();
        var service = RadioService(context);
        foreach (var card in cards)
            await service.Update(card.Id, new RadioDevice
            {
                Name = "عنوان يدوي", Vendor = "MikroTik", TowerSiteId = initial.TowerSiteId,
                ManagementIp = first.Address, MacAddress = card.MacAddress, Port = 8728
            });
        Assert.True(await service.Delete(cards[1].Id));
        var alias = await context.DiscoveryOwnerships.AsNoTracking()
            .SingleAsync(o => o.Kind == DiscoveryInventory.RadioKind && o.Identity == $"ip:{initial.TowerSiteId}:{first.Address}");
        Assert.Equal(cards[0].Id, alias.TargetId);
        Assert.False(alias.IsSuppressed);
        Assert.All(await context.DiscoveryOwnerships.AsNoTracking()
            .Where(o => o.Kind == DiscoveryInventory.RadioKind && o.TargetId == cards[1].Id).ToListAsync(),
            o => Assert.True(o.IsSuppressed));

        await using var fresh = db.CreateContext();
        first.MacAddress = null;
        var again = await Service(fresh).MergeSightingsAsync(device, new() { first });
        Assert.Equal(0, again.Suppressed);
        Assert.Equal(0, again.RadiosAdded);
        Assert.Equal(1, again.RadiosRefreshed);
        Assert.Equal(cards[0].Id, (await fresh.RadioDevices.SingleAsync()).Id);
    }

    [MySqlFact]
    public async Task IpFallbackIsScopedToTower()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var a = await db.AddDeviceAsync(context, "أ", "10.200.0.1");
        var b = await db.AddDeviceAsync(context, "ب", "10.200.0.2");
        var n = Neighbor("LHG 5", "10.5.0.1", null);
        var one = await Service(context).MergeSightingsAsync(a, new() { n });
        var two = await Service(context).MergeSightingsAsync(b, new() { n });
        Assert.NotEqual(one.TowerSiteId, two.TowerSiteId);
        Assert.Equal(2, await context.RadioDevices.CountAsync());
    }

    [MySqlFact]
    public async Task PtpDraftEditsAndDeletionAreIndependentOfRadioOwnership()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        var n = Neighbor("airFiber 5XHD", "10.5.0.1", "AA:BB:CC:DD:EE:01");
        await Service(context).MergeSightingsAsync(device, new() { n });
        var link = await context.PtpLinks.SingleAsync();
        var service = new PtpLinkService(context, Audit(context));
        await service.UpdateLink(link.Id, new PtpLinkInput
        {
            Name = "مسودتي", FromTowerSiteId = link.FromTowerSiteId, FromIp = "", FromMac = "",
            FromModel = "", LinkRole = "Unknown", Notes = ""
        });
        n.Address = "10.5.0.2";
        await Service(context).MergeSightingsAsync(device, new() { n });
        Assert.Equal("مسودتي", link.Name);
        Assert.Null(link.FromIp);
        Assert.Null(link.FromMac);
        Assert.Null(link.FromModel);
        Assert.Null(link.ToTowerSiteId);
        Assert.Null(link.ToEndpoint);
        Assert.True(await service.DeleteLink(link.Id));
        await using var fresh = db.CreateContext();
        var report = await Service(fresh).MergeSightingsAsync(device, new() { n });
        Assert.Equal(1, report.Suppressed);
        Assert.Empty(await fresh.PtpLinks.ToListAsync());
        Assert.Single(await fresh.RadioDevices.ToListAsync());
    }

    [MySqlFact]
    public async Task UnconfiguredRadioReadAndRefreshNeverReachDriverOrCircuitBreaker()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        await Service(context).MergeSightingsAsync(device, new() { Neighbor("LHG 5", "10.5.0.1", "AA:BB:CC:DD:EE:01") });
        var radio = await context.RadioDevices.SingleAsync();
        var service = RadioService(context);
        var read = await service.Read(radio.Id, CancellationToken.None);
        Assert.Equal("NeedsConfig", read.Status);
        OrdinalText.Has("يلزم إعداد", read.LastError);
        Assert.Null(read.ConfigReadAt);
        // الشاشةُ تسألُ القراءةَ وحدَها: خدماتُ التاريخِ والتنبيهاتِ لا تُلمَسُ في هذا المسار.
        var response = await new ISPSystem.Controllers.RadiosController(service, null!, null!, null!, null!)
            .Read(radio.Id, CancellationToken.None);
        Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(response);
        var result = Assert.Single(await service.Refresh(null, null!, CancellationToken.None));
        Assert.False(result.Ok);
        Assert.Equal("NeedsConfig", result.Status);
        OrdinalText.Has("يلزم إعداد", result.Message);
        Assert.Null(result.ConfigReadAt);
    }

    [MySqlFact]
    public async Task OverlappingBatchesAcrossContextsCreateOneTowerNasAndInventory()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var seed = db.CreateContext();
        var device = await db.AddDeviceAsync(seed, "برج", "10.200.0.1");
        async Task Merge()
        {
            await using var context = db.CreateContext();
            await Service(context).MergeSightingsAsync(device,
                new() { Neighbor("airFiber 5XHD", "10.5.0.1", "AA:BB:CC:DD:EE:01") });
        }
        await Task.WhenAll(Merge(), Merge(), Merge());
        Assert.Equal(1, await seed.TowerSites.CountAsync());
        Assert.Equal(1, await seed.NasRouters.CountAsync());
        Assert.Equal(1, await seed.RadioDevices.CountAsync());
        Assert.Equal(1, await seed.PtpLinks.CountAsync());
        Assert.Equal(2, await seed.DiscoveryOwnerships.CountAsync());
    }

    [Fact]
    public void AccessMustBeConfiguredBeforeAnyRadioLogin()
    {
        Assert.True(RadioControlService.NeedsConfiguration(new RadioDevice { ManagementIp = "10.5.0.1" }));
        Assert.True(RadioControlService.NeedsConfiguration(new RadioDevice { ManagementIp = "10.5.0.1", Username = "admin" }));
        Assert.False(RadioControlService.NeedsConfiguration(new RadioDevice
        { ManagementIp = "10.5.0.1", Username = "operator", Password = "configured", Port = 8728 }));
    }

    [MySqlFact]
    public async Task MissingModelOnLaterScanDoesNotDowngradeRadioOrBypassTombstone()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        var n = Neighbor("airFiber 5XHD", "10.5.0.1", "AA:BB:CC:DD:EE:01");
        await Service(context).MergeSightingsAsync(device, new() { n });
        n.Model = null;
        n.Address = "10.5.0.2";
        await Service(context).MergeSightingsAsync(device, new() { n });
        Assert.Empty(await context.AccessPoints.ToListAsync());
        Assert.Equal("10.5.0.2", (await context.RadioDevices.SingleAsync()).ManagementIp);
        Assert.Equal("10.5.0.2", (await context.PtpLinks.SingleAsync()).FromIp);
        await RadioService(context).Delete((await context.RadioDevices.SingleAsync()).Id);
        await new PtpLinkService(context, Audit(context)).DeleteLink((await context.PtpLinks.SingleAsync()).Id);
        await using var fresh = db.CreateContext();
        var result = await Service(fresh).MergeSightingsAsync(device, new() { n });
        Assert.Equal(2, result.Suppressed);
        Assert.Empty(await fresh.AccessPoints.ToListAsync());
        Assert.Empty(await fresh.RadioDevices.ToListAsync());
        Assert.Empty(await fresh.PtpLinks.ToListAsync());
    }

    [MySqlFact]
    public async Task ExistingPtpFarEndpointIsRecognizedWithoutChangingEitherManualEndpoint()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        var existing = new PtpLink
        {
            Name = "وصلتي", FromEndpoint = "أ", ToEndpoint = "ب", FromIp = "10.9.0.1", ToIp = "10.9.0.2",
            ToMac = "AA-BB-CC-DD-EE-01", FromPassword = "local-secret", ToPassword = "peer-secret"
        };
        context.PtpLinks.Add(existing);
        await context.SaveChangesAsync();
        await using var fresh = db.CreateContext();
        await Service(fresh).MergeSightingsAsync(device,
            new() { Neighbor("airFiber 5XHD", "10.5.0.1", "AA:BB:CC:DD:EE:01") });
        var result = await context.PtpLinks.AsNoTracking().SingleAsync();
        Assert.Equal(existing.Id, result.Id);
        Assert.Equal("10.9.0.1", result.FromIp);
        Assert.Equal("10.9.0.2", result.ToIp);
        Assert.Equal("local-secret", result.FromPassword);
        Assert.Equal("peer-secret", result.ToPassword);
        Assert.Null(result.FromTowerSiteId);
        Assert.Null(result.ToTowerSiteId);
        Assert.True((await context.DiscoveryOwnerships.SingleAsync(o => o.Kind == DiscoveryInventory.PtpKind)).TargetIsTo);
    }

    [MySqlFact]
    public async Task FailedTombstoneWriteRollsBackDelete()
    {
        await using var db = await AdoptDb.CreateAsync();
        await using var context = db.CreateContext();
        var device = await db.AddDeviceAsync(context, "برج", "10.200.0.1");
        await Service(context).MergeSightingsAsync(device,
            new() { Neighbor("LHG 5", "10.5.0.1", "AA:BB:CC:DD:EE:01") });
        var radio = await context.RadioDevices.SingleAsync();
        await RadioService(context).Update(radio.Id, new RadioDevice
        {
            Name = "عنوان جديد", Vendor = "MikroTik", TowerSiteId = radio.TowerSiteId,
            ManagementIp = "10.5.0.2", MacAddress = radio.MacAddress, Port = 8728
        });
        Assert.Equal(3, await context.DiscoveryOwnerships.CountAsync());
        await context.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectOwnership BEFORE UPDATE ON DiscoveryOwnerships FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'رفض اختباري'");
        await Assert.ThrowsAsync<DbUpdateException>(() => RadioService(context).Delete(radio.Id));
        await using var fresh = db.CreateContext();
        Assert.True(await fresh.RadioDevices.AnyAsync(r => r.Id == radio.Id));
        var aliases = await fresh.DiscoveryOwnerships.ToListAsync();
        Assert.Equal(3, aliases.Count);
        Assert.All(aliases, o => Assert.False(o.IsSuppressed));
    }

    private static RouterNeighbor Neighbor(string model, string ip, string? mac) => new()
    { Model = model, Address = ip, MacAddress = mac, Identity = "اسم لا يحدد الدور", Interface = "ether4", Method = "MNDP" };

    private static AuditService Audit(AppDbContext context)
        => new(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);

    private static RadioControlService RadioService(AppDbContext context)
        => new(context, Audit(context), new ConfigurationBuilder().Build(), null!,
            NullLogger<RadioControlService>.Instance, Array.Empty<IRadioDriver>());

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
