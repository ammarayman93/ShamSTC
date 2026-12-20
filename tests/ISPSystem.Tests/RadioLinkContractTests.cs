using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ISPSystem.DTOs;
using ISPSystem.Models;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// حارسُ عقدِ الوصلة: ما الذي يجعلُ وصلةً «متاحة»، ومن أين يأتي رقمُها، ومتى يُحفَظُ
/// لها ختمُ صعودٍ أو هبوط.
///
/// الوصلةُ لا تُطرَقُ علبةً ثالثةً، فكلُّ رقمٍ عليها مشتَقٌّ من بطاقتي طرفَيها — والخطأُ
/// في الاشتقاقِ لا يظهرُ كخطأ: يظهرُ كبرجٍ يطمئنُّ إليهِ المشغّلُ وهو نصفُ الطريقِ ساقط،
/// أو كانقطاعٍ لم يحدثْ يدخلُ في حسابِ التوفّر. لذلك تُختَبَرُ هنا الحالاتُ الحديّةُ
/// بأسمائِها: الصمتُ بعدَ سؤالٍ، والحيُّ مع ميّتٍ، والإشغالُ الكاملُ، والإشارةُ الواهنة.
/// </summary>
public class RadioLinkContractTests
{
    private static readonly DateTime Now = new DateTime(2026, 12, 20, 12, 0, 0);

    private static RadioDevice Card(int id, string status, DateTime? seen = null,
        double? tx = null, double? rx = null, double? signal = null) => new RadioDevice
    {
        Id = id,
        Name = $"R{id}",
        Status = status,
        LastSeenAt = seen,
        TxMbps = tx,
        RxMbps = rx,
        SignalDbm = signal
    };

    private static PtpLink Link(RadioDevice from, RadioDevice to, int? capacity = 100,
        string status = "Unknown", DateTime? lastSeen = null) => new PtpLink
    {
        Id = 1,
        Name = "A ← B",
        Status = status,
        LastSeenAt = lastSeen,
        CapacityMbps = capacity,
        FromDeviceId = from?.Id,
        FromDevice = from,
        ToDeviceId = to?.Id,
        ToDevice = to
    };

    private static RadioLinkSync.LinkState State(PtpLink link, DateTime? now = null, ICollection<int> asked = null)
        => RadioLinkSync.Derive(link, link.FromDevice, link.ToDevice, now ?? Now, asked);

    // ==== متى يحقُّ للكاتبِ أن يحكمَ أصلاً ====

    [Fact]
    public void SilentOnBothSidesWritesNoVerdictAtAll()
    {
        var link = Link(Card(1, "Online", Now.AddMinutes(-90)), Card(2, "Online", Now.AddMinutes(-90)));

        Assert.Null(State(link));
    }

    [Fact]
    public void FailedReadThisCycleIsNewsEvenWhenTheOldStampIsDaysOld()
    {
        // البطاقةُ لا تُحدِّثُ «آخرَ نجحَ» عندَ الفشل: لو اعتُمدَ الختمُ وحدَه بقيَت
        // وصلةٌ ساقطةٌ منذَ ثلاثةِ أيامٍ تُعرَضُ متاحةً إلى الأبد.
        var down = Card(1, "Unreachable", Now.AddDays(-3));
        var link = Link(down, Card(2, "Online", Now.AddMinutes(-3)), status: "Online");

        var s = State(link, asked: new[] { down.Id });

        Assert.Equal("Offline", s.Status);
        Assert.Equal(Now, s.LastDownAt);
        // ختمُ الوصلة أبردُ طرفَيها: علبةٌ سكتَت منذَ ثلاثةِ أيامٍ لا تصحُّ شهادةُ وصولٍ
        // بتاريخِ جارتِها، والوسلةُ الساقطةُ تُعرَضُ بقايا قديمةً لا قياساً حيّاً.
        Assert.Equal(Now.AddDays(-3), s.LastSeenAt);
    }

    [Fact]
    public void LiveSideWithUnreadPeerIsDegradedNotOnline()
    {
        var s = State(Link(Card(1, "Online", Now.AddMinutes(-4)), Card(2, "Unknown")));

        Assert.Equal("Degraded", s.Status);
    }

    [Fact]
    public void DeadSideTakesTheWholeLinkDownEvenIfTheOtherAnswers()
    {
        var s = State(Link(Card(1, "Online", Now.AddMinutes(-2)), Card(2, "Unreachable", Now.AddMinutes(-2))));

        Assert.Equal("Offline", s.Status);
    }

    [Fact]
    public void SingleSidedLinkIsStillJudgedOnItsOneCard()
    {
        var s = State(Link(Card(1, "Online", Now.AddMinutes(-2)), null));

        Assert.Equal("Online", s.Status);
    }

    // ==== متى تُنسَبُ الوصلةُ إلى حالٍ أسوأَ من أرقامِها ====

    [Theory]
    [InlineData(-74.0, "Online")]      // فوقَ العتبةِ مباشرةً: وصلةٌ تعمل
    [InlineData(-75.0, "Degraded")]    // العتبةُ نفسُها مُعتَرةٌ لا مُستثناة
    [InlineData(-86.0, "Degraded")]
    public void WeakSignalRefusesACertificateOfReachability(double signal, string expected)
    {
        var s = State(Link(Card(1, "Online", Now.AddMinutes(-2), signal: -50),
            Card(2, "Online", Now.AddMinutes(-2), signal: signal)));

        Assert.Equal(expected, s.Status);
        Assert.Equal(signal, s.SignalDbm);
    }

    [Theory]
    [InlineData(40.0, 40.0, "Online")]     // ثمانون بالمئة: ممتلئةٌ لكنها تصل
    [InlineData(50.0, 40.0, "Degraded")]   // وتسعون: سقطَت وإن لم تنقطع
    [InlineData(85.0, 0.0, "Degraded")]    // السقفُ المُعلَنُ داخلُ الحسابِ لا خارجَه
    public void SaturatedCapacityIsNotAGreenLight(double tx, double rx, string expected)
    {
        var s = State(Link(Card(1, "Online", Now.AddMinutes(-2), tx, rx),
            Card(2, "Online", Now.AddMinutes(-2), rx, tx)));

        Assert.Equal(expected, s.Status);
        Assert.Equal(Math.Round((tx + rx) * 100.0 / 100.0, 1), s.UtilizationPercent);
    }

    [Fact]
    public void ZeroCapacityLeavesUtilizationBlankInsteadOfDividing()
    {
        var s = State(Link(Card(1, "Online", Now.AddMinutes(-2), 10, 5),
            Card(2, "Online", Now.AddMinutes(-2), 5, 10), capacity: null));

        Assert.Null(s.UtilizationPercent);
        Assert.Equal("Online", s.Status);
    }

    [Fact]
    public void TrafficOfTheNamedSideFallsBackToTheOthersMirror()
    {
        // الطرفُ المسجَّلُ كمرسِلٍ سكتَ عن الحِملِ والطرفُ الآخرُ يراهُ: صامتٌ لا يعني صفراً.
        var s = State(Link(Card(1, "Online", Now.AddMinutes(-2)),
            Card(2, "Online", Now.AddMinutes(-2), tx: 7, rx: 12)));

        Assert.Equal(12, s.TxMbps);
        Assert.Equal(7, s.RxMbps);
    }

    [Fact]
    public void LinkStampIsTheColdestOfItsTwoCards()
    {
        var s = State(Link(Card(1, "Online", Now.AddMinutes(-5)), Card(2, "Online", Now.AddMinutes(-20))));

        Assert.Equal(Now.AddMinutes(-20), s.LastSeenAt);
    }

    // ==== ختمُ الصعودِ والهبوط: السقوطُ وحدَهُ انقطاع ====

    [Fact]
    public void DegradedTurningGreenIsNotARecovery()
    {
        var before = Now.AddHours(-6);
        var link = Link(Card(1, "Online", Now.AddMinutes(-2), signal: -50),
            Card(2, "Online", Now.AddMinutes(-2), signal: -50), status: "Degraded",
            lastSeen: Now.AddMinutes(-30));
        link.LastUpAt = null;
        link.LastDownAt = before;

        var s = State(link);

        Assert.Equal("Online", s.Status);
        Assert.Null(s.LastUpAt);
        Assert.Equal(before, s.LastDownAt);
    }

    [Fact]
    public void GreenTurningSaturatedDoesNotOpenAnOutage()
    {
        var link = Link(Card(1, "Online", Now.AddMinutes(-2), 60, 40),
            Card(2, "Online", Now.AddMinutes(-2), 40, 60), status: "Online");

        var s = State(link);

        Assert.Equal("Degraded", s.Status);
        Assert.Null(s.LastDownAt);
        Assert.Null(s.LastUpAt);
    }

    [Fact]
    public void OutageOpensAndClosesOnTheDeadEdgeOnly()
    {
        var dead = Link(Card(1, "Unreachable", Now.AddMinutes(-2)), Card(2, "Online", Now.AddMinutes(-2)),
            status: "Online");
        Assert.Equal(Now, State(dead).LastDownAt);

        var back = Link(Card(1, "Online", Now.AddMinutes(-2)), Card(2, "Online", Now.AddMinutes(-2)),
            status: "Offline");
        back.LastDownAt = Now.AddHours(-1);
        var revived = State(back);
        Assert.Equal("Online", revived.Status);
        Assert.Equal(Now, revived.LastUpAt);
        Assert.Equal(Now.AddHours(-1), revived.LastDownAt);
    }

    // ==== الكتابة: لا لمسةَ على ما لم يتغيّر، ولا ختمَ تعديلٍ على قراءة ====

    [Fact]
    public void SecondIdenticalWriteChangesNothing()
    {
        var link = Link(Card(1, "Online", Now.AddMinutes(-2)), Card(2, "Online", Now.AddMinutes(-2)));

        Assert.True(RadioLinkSync.Apply(link, link.FromDevice, link.ToDevice, Now));
        Assert.False(RadioLinkSync.Apply(link, link.FromDevice, link.ToDevice, Now));
    }

    [Fact]
    public void ReadingALinkIsNotEditingIt()
    {
        var edited = Now.AddDays(-9);
        var link = Link(Card(1, "Online", Now.AddMinutes(-2)), Card(2, "Online", Now.AddMinutes(-2)));
        link.UpdatedAt = edited;

        Assert.True(RadioLinkSync.Apply(link, link.FromDevice, link.ToDevice, Now));

        Assert.Equal(edited, link.UpdatedAt);
    }

    // ==== النطاقُ اسمٌ من جدولٍ لا من تخمينٍ ====

    [Theory]
    [InlineData(5745, "5 GHz")]
    [InlineData(5150, "5 GHz")]
    [InlineData(5149, "5 GHz (U-NII-1)")]
    [InlineData(2412, "2.4 GHz")]
    [InlineData(5895, "5 GHz")]
    [InlineData(5900, "6 GHz")]
    [InlineData(11000, "11 GHz")]
    [InlineData(8500, "9/10 GHz")]
    [InlineData(60000, "60 GHz")]
    public void BandNamesComeFromTheAllocationTable(int mhz, string expected)
        => Assert.Equal(expected, RadioDeviceResponse.BandOf(mhz, null));

    [Theory]
    [InlineData(1500)]     // بين مخصَّصَين: لا اسمَ له عندنا
    [InlineData(2700)]
    [InlineData(4000)]
    [InlineData(0)]
    [InlineData(-1)]
    public void BandStaysBlankRatherThanGuessingAnAllocation(int? mhz)
        => Assert.Null(RadioDeviceResponse.BandOf(mhz, null));

    [Theory]
    [InlineData(null, "5 GHz-L")]      // بعضُ العلَبِ تُسمِّي نطاقَها الفرعيَّ بنفسها
    [InlineData(5745, "  60g  ")]      // وجوابُها يسبقُ حسابَنا ولو كانَ الترددُ معلوماً
    public void ReportedBandBeatsArithmetic(int? mhz, string reported)
        => Assert.Equal(reported.Trim(), RadioDeviceResponse.BandOf(mhz, reported));

    // ==== ما تراه بطاقةُ الجهازِ من وصلتها ====

    [Fact]
    public void RelationComputesUtilizationWhenTheColumnWasNeverWritten()
    {
        var link = Link(Card(1, "Online", Now.AddMinutes(-5)), Card(2, "Online", Now.AddMinutes(-5), 5, 10));
        link.TxMbps = 10;
        link.RxMbps = 5;

        var rel = RadioPtpRelation.Of(link, true, null, null, Now);

        Assert.Equal(15.0, rel.UtilizationPercent);
        Assert.False(rel.IsStale);
    }

    [Fact]
    public void UnlinkedRelationClaimsNoTelemetry()
    {
        var link = Link(null, null);
        link.FromDeviceId = 9;   // رقمٌ في السجلّ بلا بطاقةٍ محمّلة: لا قياس، لا حكم

        var rel = RadioPtpRelation.Of(link, true, null, null, Now);

        Assert.True(rel.IsStale);
        Assert.False(rel.HasTelemetry);
        Assert.Null(rel.LastSeenAt);
    }

    [Fact]
    public void EndpointTextSurvivesWhenNeitherSideIsATower()
    {
        var link = Link(Card(1, "Online", Now.AddMinutes(-2)), null);
        link.FromEndpoint = "سطحُ المشن";
        link.ToEndpoint = "موقعُ العميل";

        var rel = RadioPtpRelation.Of(link, true, null, _ => null, Now);

        Assert.Equal("سطحُ المشن", rel.FromTowerName);
        Assert.Equal("موقعُ العميل", rel.ToTowerName);
    }

    [Fact]
    public void RelationStalenessFollowsTheColdestCardNotTheFreshest()
    {
        var link = Link(Card(1, "Online", Now.AddMinutes(-2)), Card(2, "Online", Now.AddMinutes(-45)));

        Assert.True(RadioPtpRelation.Of(link, true, null, null, Now).IsStale);
    }

    // ==== اللوحتانِ نافذةٌ واحدةٌ ====

    [Fact]
    public void TrafficBoardAndDeviceCardAgreeOnWhatCountsAsStale()
    {
        // كانتِ اللوحةُ تسمّي الوصلةَ «بلا قياسٍ» عند الخامسةَ عشرةَ وبطاقةُ الجهازِ
        // تعدُها حيّةً إلى الثلاثين — فتُعلَّمُ على علبةٍ سليمةٍ بخطأٍ في لوحةٍ أخرى.
        // الحكمُ هنا على ساعةِ الآلةِ لا على الآنَ الثابتِ لأنَّ لوحةَ المرورِ تقرأُها وحدها.
        var wall = DateTime.Now;
        var twenty = wall.AddMinutes(-20);

        Assert.NotEqual("stale", LinkHealth("Online", 10, twenty));
        Assert.False(RadioPtpRelation.Of(Link(Card(1, "Online", twenty), Card(2, "Online", twenty)),
            true, null, null, wall).IsStale);
    }

    [Fact]
    public void LinkGoesStaleOnBothBoardsPastTheSharedWindow()
    {
        var wall = DateTime.Now;
        var old = wall.AddMinutes(-31);

        Assert.Equal("stale", LinkHealth("Online", 10, old));
        Assert.True(RadioPtpRelation.Of(Link(Card(1, "Online", old), Card(2, "Online", old)),
            true, null, null, wall).IsStale);
    }

    private static string LinkHealth(string status, double? util, DateTime? lastSeen)
        => (string)typeof(NetworkTrafficService)
            .GetMethod("LinkHealth", BindingFlags.NonPublic | BindingFlags.Static)
            .Invoke(null, new object[] { status, util, lastSeen });

    // ==== كلُّ مقياسٍ يُعرَضُ في قائمةِ القاعدةِ له وحدةٌ تُعرَضُ في البطاقة ====

    [Fact]
    public void EveryOfferedMetricHasAHumanUnit()
    {
        var units = (Dictionary<string, string>)typeof(RadioAlertService)
            .GetField("Units", BindingFlags.NonPublic | BindingFlags.Static)
            .GetValue(null);

        var naked = RadioAlertService.KnownMetrics.Where(m => !units.ContainsKey(m)).ToList();

        Assert.True(naked.Count == 0, "مقاييسُ بلا وحدةٍ في قائمةِ القواعد: " + string.Join("، ", naked));
    }

    [Fact]
    public void NewMetricsMeasureFromTheSampleTheyClaim()
    {
        Assert.Equal(3600d, RadioAlertService.Measure("uptime",
            new RadioAlertService.SampleRow { UptimeSeconds = 3600 }));
        Assert.Equal(1250d, RadioAlertService.Measure("latency",
            new RadioAlertService.SampleRow { DurationMs = 1250 }));

        // عيّنةٌ لا تحملُ المقياسَ جوابُها فراغٌ لا صفر: صفرُ المدةِ إقلاعٌ للتوّ،
        // وصفرُ الاستجابةِ علبةٌ سريعةٌ — والفرقُ بينهما قرارٌ إنذار.
        Assert.Null(RadioAlertService.Measure("uptime", new RadioAlertService.SampleRow()));
        Assert.Null(RadioAlertService.Measure("latency", new RadioAlertService.SampleRow()));
    }

    [Fact]
    public void FirmwareVerdictRefusesToJudgeWithoutABaseline()
    {
        var rule = new RadioAlertRule { Metric = "firmware", Operator = ">", Threshold = 0, ConsecutiveSamples = 1 };

        Assert.Null(RadioAlertService.Assess(rule, null, null, null));

        var drift = RadioAlertService.Assess(rule, null, null, true);
        Assert.Equal(1d, drift.Value);
        Assert.False(drift.ProvesRecovery);

        var matched = RadioAlertService.Assess(rule, null, null, false);
        Assert.Equal(0d, matched.Value);
        Assert.True(matched.ProvesRecovery);
    }

    // ==== البطاقةُ تُجيبُ من عمودِها حين تسكتُ العلبةُ هذه الساعة ====

    private static RadioDevice Box(int? mhz = null, string dialect = null, string country = null,
        string band = null, params (string Key, string Value)[] observed)
    {
        var d = new RadioDevice
        {
            Id = 3, Name = "برجٌ", FrequencyMHz = mhz,
            Dialect = dialect, ReportedCountry = country, ReportedBand = band
        };
        foreach (var (key, value) in observed) d.Observed[key] = value;
        return d;
    }

    private static RadioDeviceResponse Shaped(RadioDevice d)
        => RadioDeviceResponse.From(d, null, null, null, "airOS", Now);

    [Fact]
    public void StoredAnswersSurfaceInTheCardWhenTheBoxSaidNothingThisRead()
    {
        // قائمةٌ سُحبت من القاعدةِ لا تحملُ جواباً حيّاً: قبلَ الأعمدةِ كانت هذه الخاناتُ
        // تُعرَضُ فارغةً فتُوهمُ المشغّلَ أن العلبةَ لا تُخبِرُ عن لهجتِها.
        var card = Shaped(Box(5745, "api8", "SY", "5 GHz-L"));

        Assert.Equal("api8", card.Dialect);
        Assert.Equal("SY", card.Country);
        Assert.Equal("5 GHz-L", card.Band);
        // وحالةُ الواجهةِ لا تُختَرَعُ من الإرث: لم تُحفظْ في الجردِ، فلا تُعرَضُ «عاملة» ولا «راقدة».
        Assert.Null(card.RadioRunning);
    }

    [Fact]
    public void ThisReadsAnswerOutranksTheStoredOneInTheSameReply()
    {
        // تبدّلتِ اللهجةُ اليومَ (airOS 5 ← 8): الردُّ يقولُ الجديدَ ولا يُصرُّ على الإرث،
        // فالشاشةُ التي تُخبِرُ عن مسارِ البروتوكولِ يجب أن تُخبِرَ عن المسارِ الجاري.
        var card = Shaped(Box(5745, "api8", "SY", "5 GHz-L",
            ("dialect", "rpc"), ("country", "TR"), ("band", "5 GHz-U")));

        Assert.Equal("rpc", card.Dialect);
        Assert.Equal("TR", card.Country);
        Assert.Equal("5 GHz-U", card.Band);
    }

    [Fact]
    public void AKeyNobodyInterpretsDoesNotBecomeAnAnswerInTheCard()
    {
        // مشغّلٌ أضافَ مفتاحاً لا خانةَ لهُ عندَنا: لا يُختَرَعُ لهُ رقمٌ في عمودٍ مجاور
        // ولا يمشي للمشغّلِ نصّاً خاماً بلا تفسير، فيبقى في البطاقةِ حتى يُعرَفَ معناه.
        var card = Shaped(Box(5745, observed: new[]
        {
            ("routeros", "7.15.1"), ("running", "true"), ("something_new", "55"), ("band", "5 GHz-L")
        }));

        Assert.Equal("5 GHz-L", card.Band);
        Assert.Null(card.Dialect);
        Assert.Null(card.Country);
    }

    [Fact]
    public void TheInterfaceStateSurvivesWhenTheCardIsReReadFromTheInventory()
    {
        // بطاقةُ التفاصيلِ تُبنى من استعلامٍ جديدٍ لا من ذاكرةِ القراءة: جوابٌ بلا عمودٍ
        // كان يضيعُ هناك، فتبقى «واجهةٌ راقدة» خبراً لا يُرى إلا ساعةَ تُطرَقُ العلبة.
        var stored = Box(5745);
        stored.RadioEnabled = true;
        stored.RadioRunning = false;

        var card = Shaped(stored);

        Assert.True(card.RadioEnabled);
        Assert.False(card.RadioRunning);
    }

    [Fact]
    public void FrequencyStillNamesTheBandWhenTheBoxNeverDid()
    {
        // العمودُ فراغٌ لأن العلبةَ لم تُسمِّ نطاقَها قطّ: الحسابُ من الترددِ يبقى المرجع.
        Assert.Equal("5 GHz", Shaped(Box(5745)).Band);
        Assert.Null(Shaped(Box(1500)).Band);
    }

    // ==== ثوانيُ الانقطاعِ تُغلَقُ عندَ الصعود ====

    [Fact]
    public void ARecoveredLinkBooksTheSecondsItSpentDown()
    {
        var link = Link(Card(1, "Online", Now), Card(2, "Online", Now), status: "Offline");
        link.LastDownAt = Now.AddMinutes(-25);

        var state = State(link);

        Assert.Equal("Online", state.Status);
        Assert.Equal(1500, state.ErrorSeconds);
        Assert.Equal(Now, state.LastUpAt);
    }

    [Fact]
    public void AnOutageStillFallingIsNotBookedAsTimeAlreadySpent()
    {
        // انقطاعٌ لم ينتهِ بعدُ ليس ماضياً يُجمَع: لو أُضيفَ في كلِّ جولةٍ لصارَ ساعتانِ
        // انقطاعاً مدّتهُ نصفُ ساعة، ولقرأَ المشغّلُ في تقريرِ البرجِ رقماً لا يوجد.
        var link = Link(Card(1, "Unreachable", Now), Card(2, "Unreachable", Now), status: "Offline");
        link.LastDownAt = Now.AddMinutes(-40);

        var state = State(link);

        Assert.Equal("Offline", state.Status);
        Assert.Null(state.ErrorSeconds);
        Assert.Equal(Now.AddMinutes(-40), state.LastDownAt);
    }

    [Fact]
    public void AHealthyLinkInventsNoErrorTime()
    {
        // الفراغُ هنا جوابٌ لا صفر: «لم تسقط» غيرُ «سقطت صفرَ ثانية» عندَ من يجمعُ الأعمدة.
        Assert.Null(State(Link(Card(1, "Online", Now), Card(2, "Online", Now), status: "Online")).ErrorSeconds);
    }

    [Fact]
    public void ASecondOutageIsAddedToTheFirstInsteadOfReplacingIt()
    {
        var link = Link(Card(1, "Online", Now), Card(2, "Online", Now), status: "Unreachable");
        link.LastDownAt = Now.AddMinutes(-10);
        link.ErrorSeconds = 600;

        Assert.Equal(1200, State(link).ErrorSeconds);
    }

    [Fact]
    public void AStampFromAheadOfTheClockDoesNotSubtractFromTheBook()
    {
        // ساعَتانِ بين علبةٍ وسيرفرٍ كان تكفي لتُنقِصَ العدّادَ ساعةً كاملةً كلَّ جولة.
        var link = Link(Card(1, "Online", Now), Card(2, "Online", Now), status: "Offline");
        link.LastDownAt = Now.AddMinutes(5);

        Assert.Null(State(link).ErrorSeconds);
    }

    [Fact]
    public void ARepeatOfTheSameCycleBooksTheStreakOnce()
    {
        // الكتابةُ هي ما يُدخِلُ الرقمَ في السجلّ، وإعادةُ الجولةِ لا تُعيدُ الحساب:
        // جامعٌ يعملُ كلَّ خمسِ دقائق كان سيعدُّ الانقطاعَ نفسَه مرتينِ في اليوم.
        var a = Card(1, "Online", Now);
        var b = Card(2, "Online", Now);
        var link = Link(a, b, status: "Offline");
        link.LastDownAt = Now.AddMinutes(-25);

        Assert.True(RadioLinkSync.Apply(link, a, b, Now));
        Assert.Equal(1500, link.ErrorSeconds);

        Assert.False(RadioLinkSync.Apply(link, a, b, Now));
        Assert.Equal(1500, link.ErrorSeconds);
    }
}
