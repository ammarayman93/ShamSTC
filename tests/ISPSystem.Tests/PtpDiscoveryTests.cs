using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// اكتشافُ أطرافِ PTP: البطاقةُ تظهرُ لأنَّ الجردَ مصنَّفٌ PtP أو لأنَّ العلبةَ أجابتْ بوضعِ
/// نقطةٍ لنقطةٍ — لا لأنَّ أحداً كتبَ وصلةً يدويّاً. والمكتشَفُ لا يقرنُ نفسَهُ بطرفٍ آخر:
/// القياسُ أنَّ الوصلةَ لم تُنشَأ، وأنَّ المشغّلَ هو من يقرّرُ الطرفَ الثاني.
/// </summary>
public sealed class PtpDiscoveryTests
{
    private static AuditService Audit(AppDbContext context) =>
        new(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);

    private static PtpLinkService Links(AppDbContext context) => new(context, Audit(context));

    private static RadioDevice Card(string name, string kind, string mode, string ip,
        int? towerId = null, DateTime? telemetryAt = null) => new RadioDevice
        {
            Name = name,
            Vendor = "Ubiquiti",
            Model = "PowerBeam 500",
            Kind = kind,
            Mode = mode,
            Role = "Transmitter",
            ManagementIp = ip,
            Port = 443,
            UseTls = true,
            TowerSiteId = towerId,
            Status = "Unknown",
            TelemetryReadAt = telemetryAt,
            CreatedAt = DateTime.Now
        };

    private static async Task<int> TowerAsync(AppDbContext ctx, string name)
    {
        var tower = new TowerSite
        {
            Name = name,
            Code = $"TW-{Guid.NewGuid():N}"[..12],
            Region = "ريف دمشق",
            IsActive = true,
            CreatedAt = DateTime.Now
        };
        ctx.TowerSites.Add(tower);
        await ctx.SaveChangesAsync();
        return tower.Id;
    }

    [MySqlFact]
    public async Task DeclaredKindAndBoxModeBothSurfaceWithoutManualEntry()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var tx = Card("مرسِلُ اليادودة", "PtP", null, "10.7.1.1");
        var rx = Card("مستقبِلُ اليادودة", "Dish", "sta-ptp", "10.7.1.2");
        var sector = Card("قطاعُ اليادودة", "Sector", "ap-ptmp", "10.7.1.3");
        var cpe = Card("هوائيُ مشترك", "CPE", "sta", "10.7.1.4");
        var omni = Card("موزّعُ الساحة", "Omni", null, "10.7.1.5");
        ctx.RadioDevices.AddRange(tx, rx, sector, cpe, omni);
        await ctx.SaveChangesAsync();

        // لا وصلةَ مكتوبةٍ يدويّاً في هذا الاختبارِ كلِّهِ، ومع ذلك تظهرُ البطاقتانِ.
        var found = await Links(ctx).DiscoverAsync();

        Assert.Contains(found, r => r.DeviceId == tx.Id);
        Assert.Contains(found, r => r.DeviceId == rx.Id);
        Assert.DoesNotContain(found, r => r.DeviceId == sector.Id);
        Assert.DoesNotContain(found, r => r.DeviceId == cpe.Id);
        Assert.DoesNotContain(found, r => r.DeviceId == omni.Id);

        var declared = found.Single(r => r.DeviceId == tx.Id);
        Assert.True(declared.PtpDeclared);
        Assert.False(declared.PtpRead);
        OrdinalText.Has("الجرد", declared.Reason);

        var read = found.Single(r => r.DeviceId == rx.Id);
        Assert.True(read.PtpRead);
        Assert.False(read.PtpDeclared);
        OrdinalText.Has("sta-ptp", read.Reason);

        Assert.All(found, r => Assert.False(r.IsLinked));
        Assert.False(await ctx.PtpLinks.AnyAsync());
    }

    [MySqlFact]
    public async Task ModeParserAcceptsBoxSpellingsAndRejectsMultipoint()
    {
        // الفرقُ حرفٌ واحدٌ بين ptp وptmp، والمساواةُ تَقبلُ الاثنينِ معاً.
        Assert.True(PtpLinkService.IsPtpMode("ap-ptp"));
        Assert.True(PtpLinkService.IsPtpMode("STA-PTP"));
        Assert.True(PtpLinkService.IsPtpMode(" PtP "));
        Assert.False(PtpLinkService.IsPtpMode("ap-ptmp"));
        Assert.False(PtpLinkService.IsPtpMode("STA-PTMP"));
        Assert.False(PtpLinkService.IsPtpMode("station"));
        Assert.False(PtpLinkService.IsPtpMode(null));
        Assert.False(PtpLinkService.IsPtpMode("   "));

        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var box = Card("علبةٌ تجيبُ ap-ptp", "Dish", "ap-ptp", "10.7.2.1");
        var multipoint = Card("علبةٌ تجيبُ ap-ptmp", "Dish", "ap-ptmp", "10.7.2.2");
        ctx.RadioDevices.AddRange(box, multipoint);
        await ctx.SaveChangesAsync();

        var found = await Links(ctx).DiscoverAsync();
        Assert.Single(found);
        Assert.Equal(box.Id, found[0].DeviceId);
    }

    [MySqlFact]
    public async Task LinkedCandidateReportsPeerAndSideAndOnlyUnlinkedHidesIt()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var a = Card("مرسِلُ زاكية", "PtP", "ap-ptp", "10.7.3.1");
        var b = Card("مستقبِلُ زاكية", "PtP", "sta-ptp", "10.7.3.2");
        var free = Card("بطاقةٌ لم تُربط", "PtP", null, "10.7.3.3");
        ctx.RadioDevices.AddRange(a, b, free);
        await ctx.SaveChangesAsync();

        var links = Links(ctx);
        var link = await links.CreateLink(new PtpLinkInput
        {
            Name = "زاكية ← قدسيا", FromDeviceId = a.Id, ToDeviceId = b.Id, LinkRole = "Backbone"
        });

        var all = await links.DiscoverAsync();
        var from = all.Single(r => r.DeviceId == a.Id);
        var to = all.Single(r => r.DeviceId == b.Id);
        Assert.True(from.IsLinked);
        Assert.True(to.IsLinked);
        Assert.Equal("From", Assert.Single(from.Links).Side);
        Assert.Equal("To", Assert.Single(to.Links).Side);
        Assert.Equal(link.Id, Assert.Single(from.Links).LinkId);
        Assert.Equal(b.Name, from.Links[0].PeerName);
        Assert.Equal(a.Name, to.Links[0].PeerName);

        var unlinked = await links.DiscoverAsync(onlyUnlinked: true);
        Assert.DoesNotContain(unlinked, r => r.DeviceId == a.Id);
        Assert.DoesNotContain(unlinked, r => r.DeviceId == b.Id);
        Assert.Contains(unlinked, r => r.DeviceId == free.Id);
    }

    [MySqlFact]
    public async Task StalenessUsesTheFifteenMinuteRuleOnTheOldestReliableRead()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var now = DateTime.Now;
        var fresh = Card("مرسِلُ عقربا", "PtP", null, "10.7.4.1", telemetryAt: now.AddMinutes(-3));
        var old = Card("مرسِلُ حجة", "PtP", null, "10.7.4.2", telemetryAt: now.AddMinutes(-31));
        var seenOnly = Card("مرسِلُ بقثة", "PtP", null, "10.7.4.3");
        var configOnly = Card("مرسِلُ تلمنس", "PtP", null, "10.7.4.4");
        var never = Card("مرسِلُ جباتا", "PtP", null, "10.7.4.5");
        seenOnly.LastSeenAt = now.AddMinutes(-4);
        configOnly.ConfigReadAt = now.AddMinutes(-2);
        ctx.RadioDevices.AddRange(fresh, old, seenOnly, configOnly, never);
        await ctx.SaveChangesAsync();

        Assert.Equal(15, PtpLinkService.StaleMinutes);

        var found = (await Links(ctx).DiscoverAsync()).ToDictionary(r => r.DeviceId);
        SameInstant(fresh.TelemetryReadAt, found[fresh.Id].LastReadAt);
        Assert.False(found[fresh.Id].IsStale);
        Assert.True(found[old.Id].IsStale);
        SameInstant(seenOnly.LastSeenAt, found[seenOnly.Id].LastReadAt);
        Assert.False(found[seenOnly.Id].IsStale);
        SameInstant(configOnly.ConfigReadAt, found[configOnly.Id].LastReadAt);
        Assert.False(found[configOnly.Id].IsStale);
        Assert.Null(found[never.Id].LastReadAt);
        Assert.True(found[never.Id].IsStale);
    }

    /// <summary>
    /// العمودُ التاريخيُّ في القاعدةِ لا يردُّ آخرَ خانةٍ من أجزاءِ الثانيةِ ولا يحملُ إزاحةَ
    /// المنطقةِ، فالمطابقةُ الحرفيةُ تُفشلُ اختباراً يريدُ إثباتَ المصدرِ لا البصمةَ.
    /// والفارقُ المسموحُ به ثانيةٌ واحدةٌ: المُرادُ التقاطُ دقائقُ لا أجزاءُ الثانيةِ.
    /// </summary>
    private static void SameInstant(DateTime? expected, DateTime? actual)
    {
        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.True(System.Math.Abs((expected.Value - actual.Value).TotalSeconds) < 1,
            $"expected {expected.Value:O} got {actual.Value:O}");
    }

    [MySqlFact]
    public async Task TowerAndSearchFiltersSelectExactSets()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var t1 = await TowerAsync(ctx, "برجُ اليادودة");
        var t2 = await TowerAsync(ctx, "برجُ قدسيا");
        var on1 = Card("موجهُ اليادودةِ الشرقي", "PtP", "ap-ptp", "10.7.5.1", t1);
        var on2 = Card("موجهُ قدسياَ الغربي", "PtP", "ap-ptp", "10.7.5.2", t2);
        var unbridged = Card("بطاقةٌ بلا برج", "PtP", null, "10.7.5.3");
        ctx.RadioDevices.AddRange(on1, on2, unbridged);
        await ctx.SaveChangesAsync();

        var links = Links(ctx);
        Assert.Equal(new[] { on1.Id }, (await links.DiscoverAsync(towerId: t1)).Select(r => r.DeviceId).ToArray());
        Assert.Equal(new[] { on2.Id }, (await links.DiscoverAsync(towerId: t2)).Select(r => r.DeviceId).ToArray());

        // البرجُ غيرِ المبرجَدِ لا يختفي: لا towerId له، فيبقى في كلِّ كشفٍ بلا فلترِ برجٍ.
        var all = await links.DiscoverAsync();
        Assert.Contains(all, r => r.DeviceId == unbridged.Id);
        Assert.Null(all.Single(r => r.DeviceId == unbridged.Id).TowerName);
        OrdinalText.Has("اليادودة", all.Single(r => r.DeviceId == on1.Id).TowerName);

        Assert.Equal(new[] { on2.Id }, (await links.DiscoverAsync(search: "10.7.5.2")).Select(r => r.DeviceId).ToArray());
        Assert.Single(await links.DiscoverAsync(search: "قدسيا"));
        Assert.Empty(await links.DiscoverAsync(search: "لا شيءٌ كهذا"));
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL PTP-discovery tests.";
        }
    }
}
