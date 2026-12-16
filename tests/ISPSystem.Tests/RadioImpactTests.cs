using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// عقدُ دائرةِ الأثر: السؤالُ «إن انطفأت هذه، مَن ينطفئُ معها؟» والجوابُ من السجلِّ وحده.
///
/// أكثرُ ما هنا قرارٌ هندسيٌّ خالصٌ على رسمٍ مبنيٍّ في الذاكرة: أيُّ ضلعٍ حيٌّ، وأيُّ بطاقةٍ
/// ينجيها طريقٌ ثانٍ، وأيُّ وصلةٍ لا يُدرى اتجاهُها فيخرجُ من الرسمِ ولا يُخمَّنُ له اتجاه.
/// أمّا البنيةُ نفسُها — أيُّ عمودٍ في أيِّ جدولٍ وأيُّ فهرسٍ على أيٍّ منها — فأسئلتُها على
/// قاعدةِ رميٍّ في ملفاتِ الترقيةِ لا هنا.
///
/// الاختبارانِ الأخيرانِ يقرآنِ من المخزنِ لا من الذاكرة: أحدهما يُثبتُ أنَّ الخدمةَ لا تجيبُ
/// عن بطاقةٍ ليست في السجل، والثاني يُثبتُ أنَّ صمَمَ المحاكاةِ يرفضُ السيناريو الفارغَ
/// والسيناريو الذي يتجاوزُ العدَّ الذي يُقرَأُ في شاشة.
/// </summary>
public sealed class RadioImpactTests
{
    private const int None = 0;

    // =========================================================
    // أدواتُ الرسمِ في الذاكرة
    // =========================================================

    /// <summary>
    /// مطابقةٌ حرفيةٌ لا ثقافية: «Contains» في xUnit تطلبُ IndexOf الافتراضية التي تزنُ
    /// التشكيلَ بميزانِ الثقافة، فتُفلِتُها حركةٌ زائدةٌ وتُحسَبُ شاهداً غائباً وهو موجود.
    /// </summary>
    private static bool In(string actual, string expected)
        => actual != null && expected != null && actual.IndexOf(expected, StringComparison.Ordinal) >= 0;

    private static void Says(string expected, string actual)
        => Assert.True(In(actual, expected), $"لا يوجدُ «{expected}» في «{actual}»");

    private static RadioDevice Card(int id, string name, string role = "Receiver",
        int? parent = null, string lifecycle = "Approved", int? clientId = null, int? boxes = null,
        DateTime? telemetryAt = null, DateTime? configAt = null, DateTime? seenAt = null)
        => new()
        {
            Id = id,
            Name = name,
            Vendor = "Ubiquiti",
            Role = role,
            Kind = "PtP",
            Lifecycle = lifecycle,
            ParentDeviceId = parent,
            ClientId = clientId,
            ConnectedClients = boxes,
            TelemetryReadAt = telemetryAt,
            ConfigReadAt = configAt,
            LastSeenAt = seenAt
        };

    private static PtpLink Link(int id, int from, int to, string status = "Online",
        bool backup = false, string name = "وصلة")
        => new()
        {
            Id = id,
            Name = name,
            FromDeviceId = from,
            ToDeviceId = to,
            Status = status,
            IsBackup = backup
        };

    private static RadioBlastRadiusService.Graph Draw(IEnumerable<RadioDevice> devices,
        IEnumerable<PtpLink>? links = null)
        => RadioBlastRadiusService.Build(
            devices.ToList(),
            links?.ToList(),
            new Dictionary<int, string>(),
            new Dictionary<int, string>());

    // =========================================================
    // السلسلةُ والتتابع
    // =========================================================

    [Fact]
    public void AFallingHeadTakesTheWholeChainAndNamesTheDistance()
    {
        var graph = Draw(new[]
        {
            Card(1, "رأس", "Transmitter"),
            Card(2, "وسيط", parent: 1),
            Card(3, "طرف", parent: 2)
        });

        Assert.Single(graph.Roots);
        Assert.Contains(1, graph.Roots);
        Assert.Equal(3, graph.Alive.Count);

        var blast = RadioBlastRadiusService.Evaluate(graph, new[] { 1 });

        var direct = Assert.Single(blast.Direct);
        Assert.Equal(2, direct.DeviceId);
        Assert.Equal(1, direct.Depth);
        Assert.Equal("بطاقةُ تغذيةٍ مسجَّلة", direct.Via);

        var deep = Assert.Single(blast.Transitive);
        Assert.Equal(3, deep.DeviceId);
        Assert.Equal(2, deep.Depth);

        Assert.Empty(blast.Surviving);
        Assert.Empty(blast.Detached);
        // ثلاثُ بطاقاتٍ سقطت ولا علَبَ لواحدةٍ منها: تُذكَرُ مجهولةً ولا تُقرَأُ صِفراً.
        Assert.Equal(3, blast.NodesWithoutReading);
        Assert.Single(blast.Failed);
    }

    [Fact]
    public void ASecondLiveFeedSparesTheChildAndSaysWhichRoadSavedIt()
    {
        var graph = Draw(
            new[]
            {
                Card(1, "رأسٌ ساقط", "Transmitter"),
                Card(2, "مغذَّتان", parent: 1),
                Card(3, "رأسٌ ثانٍ", "Transmitter")
            },
            new[] { Link(9, from: 3, to: 2) });

        var blast = RadioBlastRadiusService.Evaluate(graph, new[] { 1 });

        Assert.Empty(blast.Direct);
        Assert.Empty(blast.Transitive);
        var spared = Assert.Single(blast.Surviving);
        Assert.Equal(2, spared.DeviceId);
        Says("من طريقٍ آخرَ لم يسقط", spared.Reason);
        Assert.Equal("وصلةٌ مسجَّلة", spared.Via);
        Assert.Equal(9, spared.ViaLinkId);
    }

    [Fact]
    public void TwoRemovalsKillWhatASingleRemovalSpared()
    {
        var graph = Draw(
            new[]
            {
                Card(1, "رأسٌ أول", "Transmitter"),
                Card(2, "مغذَّتان", parent: 1),
                Card(3, "رأسٌ ثانٍ", "Transmitter")
            },
            new[] { Link(9, from: 3, to: 2) });

        Assert.Single(RadioBlastRadiusService.Evaluate(graph, new[] { 1 }).Surviving);

        var both = RadioBlastRadiusService.Evaluate(graph, new[] { 1, 3 });

        Assert.Empty(both.Surviving);
        var down = Assert.Single(both.Direct);
        Assert.Equal(2, down.DeviceId);
        Assert.Equal(2, both.Failed.Count);
    }

    [Fact]
    public void ABackupLinkKeepsItsCardButIsNamedAsABackup()
    {
        var graph = Draw(
            new[]
            {
                Card(1, "رأسٌ ساقط", "Transmitter"),
                Card(2, "مغذَّتان", parent: 1),
                Card(3, "احتياطي", "Transmitter")
            },
            new[] { Link(9, from: 3, to: 2, backup: true) });

        var spared = Assert.Single(RadioBlastRadiusService.Evaluate(graph, new[] { 1 }).Surviving);
        Says("احتياطية", spared.Reason);
    }

    // =========================================================
    // ما ليس طريقاً: ساقطةٌ ومجهولةُ الاتجاهِ ومحذوفة
    // =========================================================

    [Fact]
    public void AnOfflineLinkIsRecordedButNeverRescues()
    {
        var graph = Draw(
            new[]
            {
                Card(1, "رأسٌ ساقط", "Transmitter"),
                Card(2, "تحتَ رأسين", parent: 1),
                Card(3, "رأسٌ صامت", "Transmitter")
            },
            new[] { Link(9, from: 3, to: 2, status: "Offline") });

        Assert.Equal(1, graph.LinkEdges);
        Assert.Equal(1, graph.DeadLinkEdges);
        Assert.Contains(graph.Warnings, w => In(w, "ساقطة"));

        var blast = RadioBlastRadiusService.Evaluate(graph, new[] { 1 });

        Assert.Empty(blast.Surviving);
        Assert.Equal(2, Assert.Single(blast.Direct).DeviceId);
    }

    [Fact]
    public void ALinkWhoseRolesDoNotTellLeavesTheDrawingInsteadOfGuessing()
    {
        var graph = Draw(
            new[] { Card(1, "مستقبِلٌ أ", "Receiver"), Card(2, "مستقبِلٌ ب", "Receiver") },
            new[] { Link(9, from: 1, to: 2) });

        Assert.Equal(1, graph.AmbiguousLinks);
        Assert.Equal(None, graph.LinkEdges);
        Assert.Empty(graph.Nodes[1].Out);
        Assert.Empty(graph.Nodes[2].In);

        // وصلةٌ لا اتجاهَ لها لا تُحصَى في المنطفئة: اليقينُ المفترضُ يقينٌ لم تبنِهِ البيانات.
        var blast = RadioBlastRadiusService.Evaluate(graph, new[] { 1 });
        Assert.Empty(blast.Direct);
        Assert.Empty(blast.Transitive);
    }

    [Fact]
    public void ALinkCarryingAGoneCardOrNoCardIsCountedNotDrawn()
    {
        var graph = Draw(new[] { Card(1, "حاضرة", "Transmitter") }, new[]
        {
            Link(9, from: 77, to: 1, name: "طرَفٌ محذوف"),
            new PtpLink { Id = 10, Name = "طرفٌ ناقص", FromDeviceId = 1, ToDeviceId = null }
        });

        Assert.Equal(2, graph.LinksMissingDevice);
        Assert.Equal(None, graph.LinkEdges);
        Assert.Contains(graph.Warnings, w => In(w, "بطاقةً محذوفة"));
    }

    // =========================================================
    // الحلقاتُ الدائرية
    // =========================================================

    [Fact]
    public void AReturningParentChainTerminatesAndIsNamedOnce()
    {
        var graph = Draw(new[]
        {
            Card(1, "أ", parent: 2),
            Card(2, "ب", parent: 3),
            Card(3, "ج", parent: 1)
        });

        var loop = Assert.Single(graph.Loops);
        Says("أ", loop);
        Says("ب", loop);
        Says("ج", loop);

        // لا رأسَ في دورةٍ مغلقة، فلا شيءَ فيها حيٌّ أصلاً: تُذكَرُ منقطعةً ولا تُنسَبُ لأثرِ السقوط.
        Assert.Empty(graph.Roots);
        Assert.Empty(graph.Alive);

        var blast = RadioBlastRadiusService.Evaluate(graph, new[] { 1 });
        Assert.Empty(blast.Direct);
        Assert.Empty(blast.Transitive);
        Assert.Equal(2, blast.Detached.Count);
    }

    [Fact]
    public void ACardFeedingItselfIsAnnouncedAndNeverBecomesAnEdge()
    {
        var graph = Draw(new[] { Card(1, "دوّار", parent: 1) });

        Assert.Contains(graph.Loops, l => In(l, "البطاقةُ تُغذِّي نفسَها"));
        // مرةً واحدة: البناءُ قالَها، فلا تُعادُ الدورةُ على لسانِ كاشفِ السلاسل.
        Assert.Single(graph.Loops);
        Assert.Equal(None, graph.ParentEdges);
        Assert.Empty(graph.Nodes[1].In);
        Assert.Empty(graph.Nodes[1].Out);
        Assert.Single(graph.Roots);
        Assert.Contains(1, graph.Alive);
    }

    [Fact]
    public void AnUnknownParentIsAnnouncedInsteadOfInventingAFeed()
    {
        var graph = Draw(new[] { Card(1, "يتيمةٌ بأبٍ مفقود", parent: 55) });

        Assert.Contains(graph.Warnings, w => In(w, "غيرِ مسجَّلة"));
        Assert.Equal(None, graph.ParentEdges);
        Assert.Single(graph.Roots);
    }

    // =========================================================
    // العزلُ بلا تخمين: غيرُ المعتمدةِ والتي لم تُقرأ
    // =========================================================

    [Fact]
    public void AnUnapprovedCardUnderAFallenHeadIsReviewNotImpact()
    {
        var graph = Draw(new[]
        {
            Card(1, "رأس", "Transmitter"),
            Card(2, "لم تُعتمد", parent: 1, lifecycle: "NeedsReview"),
            Card(3, "معتمدة", parent: 1)
        });

        var blast = RadioBlastRadiusService.Evaluate(graph, new[] { 1 });

        var review = Assert.Single(blast.NeedsReview);
        Assert.Equal(2, review.DeviceId);
        Says("لم تُعتمد", review.Reason);
        Assert.Equal(3, Assert.Single(blast.Direct).DeviceId);
    }

    [Fact]
    public void ASimulatedUnapprovedCardStaysInFailedWithItsOwnReason()
    {
        var graph = Draw(new[] { Card(1, "لم تُعتمد", "Transmitter", lifecycle: "Pending") });

        var failed = Assert.Single(RadioBlastRadiusService.Evaluate(graph, new[] { 1 }).Failed);
        Says("لم تُعتمد بعد", failed.Reason);
    }

    [Fact]
    public void UnreadAndStaleCardsAreAnnouncedApartFromAComfortableZero()
    {
        var now = DateTime.Now;
        var graph = Draw(new[]
        {
            Card(1, "رأس", "Transmitter"),
            Card(2, "قراءةٌ جديدة", parent: 1, boxes: 7, telemetryAt: now),
            Card(3, "قراءةٌ قديمة", parent: 1, boxes: 3, telemetryAt: now.AddDays(-3)),
            Card(4, "عميلٌ بلا قراءة", parent: 1, clientId: 44),
            Card(5, "لم تُقرأ قطّ", parent: 1)
        });

        var blast = RadioBlastRadiusService.Evaluate(graph, new[] { 1 });

        Assert.Equal(10, blast.SubscribersFromCards);
        Assert.Equal(1, blast.StaleReadings);
        Assert.Equal(1, blast.LinkedClientRecords);
        // الرأسُ المنطفئُ نفسُه بلا قراءةٍ داخلَ العدّ: أثرُهُ مجهولٌ كما هو معلَنٌ لا صفرٌ مُخمَّن.
        Assert.Equal(2, blast.NodesWithoutReading);
    }

    [Fact]
    public void TheReadingTimeFallsBackThroughConfigThenLastSighting()
    {
        var telemetry = new DateTime(2026, 12, 1, 8, 0, 0);
        var config = new DateTime(2026, 11, 20, 8, 0, 0);
        var seen = new DateTime(2026, 11, 2, 8, 0, 0);

        Assert.Equal(telemetry,
            RadioBlastRadiusService.ReadAt(Card(1, "أ", telemetryAt: telemetry, configAt: config, seenAt: seen)));
        Assert.Equal(config, RadioBlastRadiusService.ReadAt(Card(2, "ب", configAt: config, seenAt: seen)));
        Assert.Equal(seen, RadioBlastRadiusService.ReadAt(Card(3, "ج", seenAt: seen)));
        Assert.Null(RadioBlastRadiusService.ReadAt(Card(4, "د")));
    }

    // =========================================================
    // الاتجاهُ والاعتمادُ والمشيُ في الرسم
    // =========================================================

    [Fact]
    public void DirectionComesFromTheRolesAndSilenceMeansSilence()
    {
        var tx = Card(1, "مرسِل", "Transmitter");
        var rx = Card(2, "مستقبِل", "Receiver");

        Assert.Equal(1, RadioBlastRadiusService.Direction(tx, rx));
        Assert.Equal(-1, RadioBlastRadiusService.Direction(rx, tx));
        Assert.Equal(None, RadioBlastRadiusService.Direction(rx, Card(3, "مستقبِلٌ آخر", "Receiver")));
        Assert.Equal(None, RadioBlastRadiusService.Direction(tx, Card(4, "مرسِلٌ آخر", "Transmitter")));
        Assert.Equal(None, RadioBlastRadiusService.Direction(
            Card(5, "بلا دور", role: ""), Card(6, "بلا دورٍ آخر", role: null!)));
    }

    [Fact]
    public void ApprovalIsReadCaselesslyAndAnEmptyRecordIsNotApproval()
    {
        Assert.True(RadioBlastRadiusService.Approved(Card(1, "أ", lifecycle: "approved")));
        Assert.True(RadioBlastRadiusService.Approved(Card(2, "ب", lifecycle: " Approved ")));
        Assert.False(RadioBlastRadiusService.Approved(Card(3, "ج", lifecycle: "Pending")));
        Assert.False(RadioBlastRadiusService.Approved(Card(4, "د", lifecycle: null!)));
    }

    [Fact]
    public void DescendantsWalkLiveFeedsOnlyAndVisitEachCardOnce()
    {
        var graph = Draw(
            new[]
            {
                Card(1, "رأس", "Transmitter"),
                Card(2, "تحتَه", parent: 1),
                Card(3, "تحتَ ابنِه", parent: 2),
                Card(4, "بلا طريقٍ حيّ", "Transmitter")
            },
            new[] { Link(9, from: 4, to: 3, status: "Offline") });

        var under = RadioBlastRadiusService.Descendants(graph, new[] { 1 });

        Assert.Contains(1, under);
        Assert.Contains(2, under);
        Assert.Contains(3, under);
        Assert.DoesNotContain(4, under);
    }

    [Fact]
    public void AliveWithoutAHeadKeepsTheRootsAndLosesOnlyWhatHungFromIt()
    {
        var graph = Draw(new[]
        {
            Card(1, "رأسٌ ساقط", "Transmitter"),
            Card(2, "ابنُه", parent: 1),
            Card(3, "رأسٌ آخر", "Transmitter")
        });

        var alive = RadioBlastRadiusService.AliveWithout(graph, new[] { 1 });

        Assert.Equal(new[] { 3 }, alive.OrderBy(x => x));
        Assert.DoesNotContain(2, alive);
    }

    // =========================================================
    // حدودُ الطلبِ الغليظة
    // =========================================================

    [Fact]
    public async Task AnEmptyScenarioAndAnImpossibleOneAreBothRefusedInWords()
    {
        var svc = new RadioBlastRadiusService(null!, NullLogger<RadioBlastRadiusService>.Instance);

        var empty = await Assert.ThrowsAsync<ArgumentException>(() => svc.SimulateAsync(new List<int>(), CancellationToken.None));
        Says("بطاقةً واحدةً على الأقلِّ", empty.Message);

        var tooMany = await Assert.ThrowsAsync<ArgumentException>(() =>
            svc.SimulateAsync(Enumerable.Range(1, RadioBlastRadiusService.MaxSimulatedDevices + 1).ToList(), CancellationToken.None));
        Assert.Contains(RadioBlastRadiusService.MaxSimulatedDevices.ToString(), tooMany.Message);

        var nulls = await Assert.ThrowsAsync<ArgumentException>(() => svc.SimulateAsync(null, CancellationToken.None));
        Says("بطاقةً واحدةً على الأقلِّ", nulls.Message);
    }

    // =========================================================
    // على مخزنٍ رميٍّ: الجوابُ من السجلِّ لا من الذاكرة
    // =========================================================

    [MySqlFact]
    public async Task TheServiceAnswersOnlyForCardsThatAreInTheRegister()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = new RadioBlastRadiusService(ctx, NullLogger<RadioBlastRadiusService>.Instance);

        var head = Card(0, "رأسُ المخزن", "Transmitter");
        head.ConnectedClients = 6;
        head.LastSeenAt = DateTime.Now;
        ctx.RadioDevices.Add(head);
        await ctx.SaveChangesAsync();

        var child = Card(0, "ابنُ المخزن", parent: head.Id);
        child.ConnectedClients = 4;
        child.TelemetryReadAt = DateTime.Now;
        ctx.RadioDevices.Add(child);
        await ctx.SaveChangesAsync();

        Assert.Null(await svc.ForDeviceAsync(head.Id + 5000, CancellationToken.None));

        var impact = await svc.ForDeviceAsync(head.Id, CancellationToken.None);
        Assert.NotNull(impact);
        Assert.Equal("device", impact.Scope);
        Assert.Equal(head.Name, impact.DeviceName);
        Assert.Equal(1, impact.FeedRoots);
        var down = Assert.Single(impact.Direct);
        Assert.Equal(child.Id, down.DeviceId);
        Assert.Equal(child.Name, down.Name);
        // الرأسُ نفسُهُ منطفئٌ وابنتُهُ معَهُ: اثنانِ لا واحد.
        Assert.Equal(2, impact.DevicesDown);
        // ستٌّ على الرأسِ وأربعٌ تحتَهُ: العددُ مأخوذٌ من قراءتَي البطاقتينِ لا من صفرةِ الشاشة.
        Assert.Equal(10, impact.SubscribersFromCards);
        Assert.Equal(10, impact.SubscribersFloor);
        Assert.Equal(None, impact.StaleReadings);
        Assert.Equal(None, impact.NodesWithoutReading);

        var mixed = await svc.SimulateAsync(new List<int> { head.Id, head.Id + 7000 }, CancellationToken.None);
        Assert.NotNull(mixed);
        Assert.Contains(mixed.Warnings, w => In(w, "لا وجودَ لها في السجلِّ"));
    }

    [MySqlFact]
    public async Task GraphHealthAndASiteQuestionSeparatePendingFromProven()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = new RadioBlastRadiusService(ctx, NullLogger<RadioBlastRadiusService>.Instance);

        var tower = new TowerSite { Name = "برجُ الاختبار", Code = "TW-IMPACT" };
        ctx.TowerSites.Add(tower);
        await ctx.SaveChangesAsync();

        var head = Card(0, "رأسُ البرج", "Transmitter");
        head.TowerSiteId = tower.Id;
        ctx.RadioDevices.Add(head);
        await ctx.SaveChangesAsync();

        var child = Card(0, "ابنٌ معتمد", parent: head.Id);
        child.TowerSiteId = tower.Id;
        child.ConnectedClients = 3;
        ctx.RadioDevices.Add(child);

        // معلَّقةٌ تحتَ الرأسِ لكنْ خارجَ الموقع: سقوطُ البرجِ لا يمسُّها فيُترَكُ أثرُها للمراجعة.
        var pending = Card(0, "ابنٌ لم يُعتمد", parent: head.Id, lifecycle: "NeedsReview");
        ctx.RadioDevices.Add(pending);

        var alone = Card(0, "بطاقةٌ بلا وصل");
        alone.TowerSiteId = tower.Id;
        ctx.RadioDevices.Add(alone);
        await ctx.SaveChangesAsync();

        var health = await svc.HealthAsync(CancellationToken.None);
        Assert.Equal(4, health.Devices);
        Assert.Equal(2, health.ParentEdges);
        Assert.Equal(2, health.FeedRoots);
        Assert.Equal(None, health.Detached);
        Assert.Equal(1, health.NeedsReview);
        Assert.Equal(1, health.Unlinked);
        var headRow = Assert.Single(health.Heads, h => h.Name == head.Name);
        // غيرُ المعتمدِ لا يدخلُ عدَّ الرأسِ ولا يُترَكُ بلا ذكرٍ في صفحتِه الخاصة.
        Assert.Equal(1, headRow.Downstream);
        Assert.Equal(3, headRow.SubscribersFloor);
        Assert.Contains(health.Warnings, w => In(w, "بلا أبٍ ولا وصلةٍ مسجَّلة"));

        var site = await svc.ForSiteAsync(tower.Id, CancellationToken.None);
        Assert.NotNull(site);
        Assert.Equal("site", site.Scope);
        Assert.Equal(tower.Name, site.SiteName);
        // ثلاثُ بطاقاتٍ على الموقعِ تنطفئُ معَه، والرابعةُ معلَّقةٌ في المراجعةِ لا في العدد.
        Assert.Equal(3, site.DevicesDown);
        Assert.Equal(1, site.PendingReview);
        var unlinked = Assert.Single(site.Unlinked);
        Assert.Equal(alone.Id, unlinked.DeviceId);
        Says("لا أبَ لها", unlinked.Reason);

        Assert.Null(await svc.ForSiteAsync(tower.Id + 900, CancellationToken.None));
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL blast-radius tests.";
        }
    }
}
