using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// عقدُ محرّكِ التنبيهات: كلمةُ «متتالية» هي الفارقُ بين جرسٍ يُطفِيءُ نفسَه كلَّ خمسِ دقائق
/// وجرسٍ يُعلنُ عطباً، والفارقُ بين الإغلاقِ التعافي وإغلاقِ المشغّلِ هو اسمٌ وتاريخ.
///
/// النصفُ الأولُ من هذا الملفِ منطقٌ خالصٌ بلا مخزنٍ ولا سؤالٍ إلى الهواء: كم عيّنةً تُفتَح،
/// وأيُّ اهتزازٍ يقطعُ السلسلة، وما الذي لا يُغلَقُ بحُكمِ الصمت. النصفُ الثاني على قاعدةٍ
/// رميٍّ: دورةُ حياةِ التنبيهِ كلُّها — فتحٌ فلا تكرارٌ فاعترافٌ فتعافٍ فإعادةُ فتح — لأنَّ
/// المفتاحَ الفريدَ قرارُ MySQL ولا يُثبَتُ في الذاكرة.
/// </summary>
public sealed class RadioAlertTests
{
    private const int User = 4242;

    // =========================================================
    // القرارُ الخالص
    // =========================================================

    [Fact]
    public void TheThresholdMeansNothingWithoutItsDirection()
    {
        Assert.True(RadioAlertService.Violates("<", -60, -65));
        Assert.False(RadioAlertService.Violates("<", -60, -55));
        Assert.True(RadioAlertService.Violates(">", 90, 97));
        Assert.False(RadioAlertService.Violates(">", 90, 82));
        // كلُّ ما ليس «>» يُقرأُ «<»: الحارسُ رفضَ المشغّلَ الغريبَ قبلَ الحفظ، فلا يصلُ المحرّكَ
        // اتجاهٌ ثالثٌ يبقى معلَّقاً بين قراءتَين.
        Assert.True(RadioAlertService.Violates(null, 10, 4));
        Assert.True(RadioAlertService.Violates("  <  ", 10, 4));
        Assert.True(RadioAlertService.Violates("=", 10, 4));
        // الحدُّ نفسُهُ ليس مخالفةً: ما لم يتجاوزه لم يسقُط.
        Assert.False(RadioAlertService.Violates("<", -60, -60));
        Assert.False(RadioAlertService.Violates(">", -60, -60));
    }

    [Fact]
    public void OnlyTheMetricsTheEngineKnowsAreMeasuredAndTheRestStayUnknown()
    {
        var at = new DateTime(2026, 12, 16, 9, 0, 0);
        var row = Reading(at, signal: -71, noise: -95, snr: 24, cpu: 88, memory: 61, up: false);

        Assert.Equal(-71, RadioAlertService.Measure("signal", row));
        Assert.Equal(-95, RadioAlertService.Measure("noise", row));
        Assert.Equal(24, RadioAlertService.Measure("snr", row));
        Assert.Equal(88, RadioAlertService.Measure("cpu", row));
        Assert.Equal(61, RadioAlertService.Measure("memory", row));
        Assert.Equal(1, RadioAlertService.Measure("unreachable", row));
        Assert.Equal(0, RadioAlertService.Measure("unreachable", Reading(at, signal: -50, up: true)));
        Assert.Null(RadioAlertService.Measure("firmware", row));
        Assert.Null(RadioAlertService.Measure("", row));
        Assert.Null(RadioAlertService.Measure("signal", null));
        // الغيابُ رقمٌ مفقودٌ لا صفر: ضجيجٌ بلا قراءةٍ ليس هواءً صافياً.
        Assert.Null(RadioAlertService.Measure("signal", Reading(at, up: true)));
    }

    [Fact]
    public void ASampleCountsTowardTheStreakOnlyWhenItAnswersAndBreaksTheLimit()
    {
        var rule = new RadioAlertRule { Metric = "signal", Operator = "<", Threshold = -60 };

        Assert.True(RadioAlertService.Supports("signal", rule, Reading(DateTime.Now, signal: -64)));
        Assert.False(RadioAlertService.Supports("signal", rule, Reading(DateTime.Now, signal: -58)));
        Assert.False(RadioAlertService.Supports("signal", rule, Reading(DateTime.Now, up: true)));
        Assert.False(RadioAlertService.Supports("signal", rule, null));
        // الانقطاعُ جوابٌ بحدِّ ذاتِه: بطاقةٌ أجابت ولا رقمَ عندها لا تُعَدُّ مخالفةً لقياسٍ آخر.
        Assert.True(RadioAlertService.Supports("unreachable", new RadioAlertRule { Metric = "unreachable", Threshold = 1 },
            Reading(DateTime.Now, up: false)));
    }

    [Fact]
    public void ThreeStrikesOpenButTwoOnlyWhisper()
    {
        var rule = Rule("signal", "<", -60, 3);
        var at = DateTime.Now;

        var bad = Assess(rule, null,
            Reading(at, signal: -65),
            Reading(at.AddMinutes(-5), signal: -62),
            Reading(at.AddMinutes(-10), signal: -70));

        Assert.Equal(3, bad.Streak);
        Assert.Equal(-65, bad.Value);
        Assert.Equal(at, bad.At);
        Assert.False(bad.ProvesRecovery);

        var shortStreak = Assess(rule, null,
            Reading(at, signal: -65),
            Reading(at.AddMinutes(-5), signal: -62));

        Assert.Equal(2, shortStreak.Streak);
    }

    [Fact]
    public void AGoodSampleInTheMiddleCutsTheStreakAndProvesRecovery()
    {
        var rule = Rule("signal", "<", -60, 3);
        var at = DateTime.Now;

        var verdict = Assess(rule, null,
            Reading(at, signal: -65),
            Reading(at.AddMinutes(-5), signal: -62),
            Reading(at.AddMinutes(-10), signal: -44),
            Reading(at.AddMinutes(-15), signal: -71),
            Reading(at.AddMinutes(-20), signal: -69));

        // السلسلةُ تُقرأُ من الرأس: ما بعدَ الانقطاعِ قصّةٌ أخرى ولا تُجمَعُ معَ الأولى.
        Assert.Equal(2, verdict.Streak);
        Assert.False(verdict.ProvesRecovery);

        var recovered = Assess(rule, null,
            Reading(at, signal: -41),
            Reading(at.AddMinutes(-5), signal: -66),
            Reading(at.AddMinutes(-10), signal: -68));

        Assert.Equal(0, recovered.Streak);
        Assert.Equal(-41, recovered.Value);
        Assert.True(recovered.ProvesRecovery);
    }

    [Fact]
    public void AQuestionThatWasNeverAskedBuildsNoStreakAndBreaksNoStreak()
    {
        var rule = Rule("signal", "<", -60, 2);
        var at = DateTime.Now;

        // «يلزمُ إعداد» لم يُطرَحْ على الهواء: لا شاهدَ فيه ولا نقيضَ له.
        Assert.Null(Assess(rule, null,
            Reading(at, outcome: "NeedsConfig", up: false),
            Reading(at.AddMinutes(-5), outcome: "NeedsConfig", up: false)));

        // وجودُ سؤالٍ لم يُطرَحْ بينَها لا يقطعُ السلسلةَ ولا يبنيها: هو معدومٌ من العدِّ كلِّه.
        var mixed = Assess(rule, null,
            Reading(at, signal: -66),
            Reading(at.AddMinutes(-5), outcome: "NeedsConfig", up: false),
            Reading(at.AddMinutes(-10), signal: -70),
            Reading(at.AddMinutes(-15), signal: -72));

        Assert.Equal(3, mixed.Streak);
        Assert.Equal(-66, mixed.Value);
    }

    [Fact]
    public void SilenceIsNeverReadAsRecovery()
    {
        var rule = Rule("signal", "<", -60, 2);

        // لا عيّنةَ في النافذةِ إطلاقاً: لا حكمَ ولا إغلاق، فالسجّادُ يُطوَى بالشاهدِ لا بالفراغ.
        Assert.Null(Assess(rule, null));
        Assert.Null(RadioAlertService.Assess(rule, null, new List<RadioAlertService.SampleRow>()));
        Assert.Null(RadioAlertService.Assess(null, 99, new List<RadioAlertService.SampleRow>()));

        // البطاقةُ التي أجابت ولا رقمَ عندها تُترَكُ تنبيهَها مفتوحاً.
        Assert.Null(Assess(rule, null, Reading(DateTime.Now, signal: null, up: true)));
    }

    [Fact]
    public void UnreachableCountsItsOwnStreakAndUsesTheSilenceAsTheAnswer()
    {
        var rule = Rule("unreachable", ">", 0, 2);
        var at = DateTime.Now;

        var verdict = Assess(rule, null,
            Reading(at, up: false, outcome: "Failed"),
            Reading(at.AddMinutes(-5), up: false, outcome: "Failed"),
            Reading(at.AddMinutes(-10), signal: -50, up: true));

        Assert.Equal(2, verdict.Streak);
        Assert.Equal(2, verdict.Value);
        Assert.Equal(at, verdict.At);
        Assert.False(verdict.ProvesRecovery);
    }

    [Fact]
    public void AvailabilityIsJudgedFromTheRollupAndNeedsNoSample()
    {
        var rule = Rule("availability", "<", 95, 1);

        // لا رقمٌ في العمودِ المدوَّر: سؤالٌ بلا جوابٍ ولا جرس.
        Assert.Null(RadioAlertService.Assess(rule, null, new List<RadioAlertService.SampleRow>()));

        var down = Assess(rule, 91.4);
        Assert.Equal(1, down.Streak);
        Assert.Equal(91.4, down.Value);
        Assert.False(down.ProvesRecovery);

        var up = Assess(rule, 99.1);
        Assert.True(up.ProvesRecovery);
        Assert.Equal(99.1, up.Value);
    }

    [Fact]
    public void ScopesMatchBlanklesslyAndNeverByPrefix()
    {
        var any = new RadioAlertRule { Name = "عام" };
        Assert.True(RadioAlertService.Applies(any, "Ubiquiti", "PtP"));

        var vendor = new RadioAlertRule { Name = "مشغّل", VendorScope = " ubiquiti " };
        Assert.True(RadioAlertService.Applies(vendor, "Ubiquiti", "Sector"));
        Assert.False(RadioAlertService.Applies(vendor, "MikroTik", "Sector"));

        var kind = new RadioAlertRule { Name = "شكل", KindScope = "PtP" };
        Assert.True(RadioAlertService.Applies(kind, null, "ptp"));
        Assert.False(RadioAlertService.Applies(kind, "Ubiquiti", "Sector"));

        var both = new RadioAlertRule { Name = "مقيّد", VendorScope = "Cambium", KindScope = "PtP" };
        Assert.False(RadioAlertService.Applies(both, "Ubiquiti", "PtP"));
        Assert.True(RadioAlertService.Applies(both, "cambium", "PTP"));
    }

    [Fact]
    public void TheLiveKeyIsTheCardAndTheRuleAlone()
        => Assert.Equal("7|3", RadioAlertService.ActiveKey(7, 3));

    [Fact]
    public void TheWitnessNamesTheNumberTheLimitAndHowManyTimes()
    {
        var rule = Rule("signal", "<", -60, 3);
        rule.Name = "قناةٌ ميتة";

        var text = RadioAlertService.Describe(rule, new RadioAlertService.Verdict
        {
            Streak = 4,
            Value = -71.25,
            At = DateTime.Now
        });

        Says("4 عيّناتٍ متتالية", text);
        Says("-71.25", text);
        Says("ديسيبل", text);
        Says("تحتَ", text);
        Says("-60", text);

        var above = RadioAlertService.Describe(Rule("cpu", ">", 90, 2), new RadioAlertService.Verdict { Streak = 2, Value = 97 });
        Says("فوقَ", above);
        NeverSays("تحتَ", above);

        // لا رقمَ يُختَرَعُ لعطبٍ بلا رقم: الشاشةُ تقرأُ «لا رقم» كما هي.
        Says("لا رقم", RadioAlertService.Describe(Rule("signal", "<", -60, 2),
            new RadioAlertService.Verdict { Streak = 1 }));
    }

    [Fact]
    public void ADescribedRuleRefusesEverythingThatCannotBeEvaluated()
    {
        Assert.Equal("لا قاعدةَ في الطلب", RadioAlertService.ValidateRule(null));
        Assert.Equal("اسمُ القاعدةِ مطلوب", RadioAlertService.ValidateRule(new RadioAlertRuleInput
            { Name = "   ", Metric = "signal" }));
        Says("أطولُ من مئةٍ وعشرينَ حرفاً", RadioAlertService.ValidateRule(new RadioAlertRuleInput
            { Name = new string('أ', 121), Metric = "signal" }));
        Says("مقياسٌ غيرُ معروف", RadioAlertService.ValidateRule(new RadioAlertRuleInput
            { Name = "أ", Metric = "فلاشة" }));
        foreach (var metric in RadioAlertService.KnownMetrics)
            Assert.Null(RadioAlertService.ValidateRule(new RadioAlertRuleInput { Name = "أ", Metric = metric }));
        // «firmware» كانَ مقياساً لا يقيهُ أحدٌ فتُرفضُ القاعدةُ به؛ اليومَ النسخةُ خارجَ
        // مرجعِ الأسطولِ قرارٌ يُقرأُ من بطاقتين، فبقيَ رفضُها هو الخطأَ في العقد.
        Assert.Null(RadioAlertService.ValidateRule(new RadioAlertRuleInput { Name = "أ", Metric = "firmware" }));
        Says("firmware", RadioAlertService.ValidateRule(new RadioAlertRuleInput
            { Name = "أ", Metric = "فلاشة" }));
        Assert.Equal("الاتجاهُ إمّا «<» أو «>»", RadioAlertService.ValidateRule(new RadioAlertRuleInput
            { Name = "أ", Metric = "cpu", Operator = "=>" }));
        Assert.Equal("عددُ العيناتِ المتتاليةِ بين واحدةٍ وأربعٍ وعشرين", RadioAlertService.ValidateRule(
            new RadioAlertRuleInput { Name = "أ", Metric = "cpu", ConsecutiveSamples = 0 }));
        Assert.Equal("عددُ العيناتِ المتتاليةِ بين واحدةٍ وأربعٍ وعشرين", RadioAlertService.ValidateRule(
            new RadioAlertRuleInput { Name = "أ", Metric = "cpu", ConsecutiveSamples = 25 }));
        Assert.Equal("الحدُّ رقمٌ غيرُ مفهوم", RadioAlertService.ValidateRule(new RadioAlertRuleInput
            { Name = "أ", Metric = "cpu", Threshold = double.NaN }));
        Assert.Equal("الحدُّ رقمٌ غيرُ مفهوم", RadioAlertService.ValidateRule(new RadioAlertRuleInput
            { Name = "أ", Metric = "cpu", Threshold = double.PositiveInfinity }));
        Assert.Equal("الشدّةُ info أو warning أو critical", RadioAlertService.ValidateRule(new RadioAlertRuleInput
            { Name = "أ", Metric = "cpu", Severity = "حرج" }));

        // الحروفُ الكبرى والمسافاتُ لا تُفسِدُ القراءة: المقياسُ يُعرَفُ بعدَ التسوية.
        Assert.Null(RadioAlertService.ValidateRule(new RadioAlertRuleInput
            { Name = " قناة ", Metric = " SNR ", Operator = " > ", Threshold = 8, ConsecutiveSamples = 2, Severity = "Critical" }));
    }

    // =========================================================
    // دورةُ الحياةِ على مخزنٍ رمي
    // =========================================================

    [MySqlFact]
    public async Task OpenThenAcknowledgeThenNeverDuplicateThenRecoverThenReopen()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);
        var card = await CardAsync(ctx, "بطاقةُ الدورة");

        var rule = await svc.SaveRuleAsync(null, new RadioAlertRuleInput
        {
            Name = "قناةٌ تحتَ الحد", Metric = "signal", Operator = "<", Threshold = -60,
            ConsecutiveSamples = 2, Severity = "warning"
        }, CancellationToken.None);

        var at = DateTime.Now;
        await ReadAsync(ctx, card.Id, at.AddMinutes(-10), signal: -66);
        await ReadAsync(ctx, card.Id, at.AddMinutes(-5), signal: -64);

        var first = await svc.EvaluateAsync(CancellationToken.None);
        Assert.Equal(1, first.Rules);
        Assert.Equal(1, first.Evaluated);
        Assert.Equal(1, first.Opened);
        Assert.Equal(0, first.Closed);

        var alert = Assert.Single(await ctx.RadioAlerts.ToListAsync());
        Assert.Equal("Open", alert.Status);
        Assert.Equal(RadioAlertService.ActiveKey(card.Id, rule.Id), alert.ActiveKey);
        Assert.Equal(rule.Name, alert.RuleName);
        Says(card.Name, alert.Title);
        Assert.Equal(-64, alert.ObservedValue);
        Assert.Equal(2, alert.SampleCount);
        Says("عيّناتٍ متتالية", alert.Details);
        Assert.Null(alert.ClosedAt);

        // الجولةُ الثانيةُ على الأثرِ نفسِهِ تُحدِّثُ الشاهدَ ولا تلدُ توأمَه.
        var second = await svc.EvaluateAsync(CancellationToken.None);
        Assert.Equal(0, second.Opened);
        Assert.Equal(1, second.Updated);
        Assert.Equal(1, await ctx.RadioAlerts.CountAsync());

        Assert.True(await svc.AcknowledgeAsync(alert.Id, User, CancellationToken.None));
        await ctx.Entry(alert).ReloadAsync();
        Assert.Equal("Acknowledged", alert.Status);
        Assert.NotNull(alert.AcknowledgedAt);
        Assert.Equal(User, alert.AcknowledgedByUserId);
        // الاعترافُ إطفاءُ جرسٍ لا إنكارُ عطلٍ ولا وظيفةٌ تُكرَر.
        Assert.False(await svc.AcknowledgeAsync(alert.Id, User, CancellationToken.None));
        Assert.NotNull(Assert.Single(await svc.ListAsync("acknowledged", null, 10, CancellationToken.None)));
        Assert.Single(await svc.ListAsync("live", null, 10, CancellationToken.None));
        Assert.Empty(await svc.ListAsync("closed", null, 10, CancellationToken.None));

        // التعافيُ يحتاجُ شاهداً: عيّنةٌ جديدةٌ داخلَ الحدِّ تُغلِقُ وتُفرِّغُ المفتاحَ وتُبقي السطر.
        await ReadAsync(ctx, card.Id, at, signal: -48);
        var third = await svc.EvaluateAsync(CancellationToken.None);
        Assert.Equal(1, third.Closed);
        Assert.Equal(0, third.Opened);

        await ctx.Entry(alert).ReloadAsync();
        Assert.Equal("Closed", alert.Status);
        Assert.Equal("Recovered", alert.CloseReason);
        Assert.Null(alert.ActiveKey);
        Assert.NotNull(alert.ClosedAt);
        Assert.Null(alert.ClosedByUserId);
        Assert.Equal(-48, alert.ObservedValue);
        Assert.Empty(await svc.ListAsync("live", null, 10, CancellationToken.None));
        Assert.Single(await svc.ListAsync("closed", null, 10, CancellationToken.None));

        // والسقوطُ من جديدٍ صفحةٌ ثانيةٌ في التاريخِ لا طيٌّ للأولى.
        await ReadAsync(ctx, card.Id, at.AddMinutes(5), signal: -72);
        await ReadAsync(ctx, card.Id, at.AddMinutes(10), signal: -74);
        Assert.Equal(1, (await svc.EvaluateAsync(CancellationToken.None)).Opened);
        Assert.Equal(2, await ctx.RadioAlerts.CountAsync());
        Assert.Single(await svc.ListAsync("open", null, 10, CancellationToken.None));
        Assert.Single(await svc.ListAsync("closed", null, 10, CancellationToken.None));
    }

    [MySqlFact]
    public async Task ManualClosureIsAttributedAndFreesTheSlotForANewerWitness()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);
        var card = await CardAsync(ctx, "بطاقةُ الإغلاق");

        var rule = await svc.SaveRuleAsync(null, new RadioAlertRuleInput
        {
            Name = "ضجيجٌ مرتفع", Metric = "noise", Operator = ">", Threshold = -80, ConsecutiveSamples = 1
        }, CancellationToken.None);

        await ReadAsync(ctx, card.Id, DateTime.Now.AddMinutes(-5), noise: -61);
        Assert.Equal(1, (await svc.EvaluateAsync(CancellationToken.None)).Opened);
        var alert = Assert.Single(await ctx.RadioAlerts.ToListAsync());

        Assert.True(await svc.CloseAsync(alert.Id, User, CancellationToken.None));
        await ctx.Entry(alert).ReloadAsync();
        Assert.Equal("Closed", alert.Status);
        Assert.Equal("Manual", alert.CloseReason);
        Assert.Equal(User, alert.ClosedByUserId);
        Assert.Null(alert.ActiveKey);
        Assert.Equal(1, await ctx.RadioAlerts.CountAsync());
        Assert.False(await svc.CloseAsync(alert.Id, User, CancellationToken.None));

        // المفتاحُ تحرَّرَ، فالقناةُ ما زالتْ ساقطة: جرسٌ جديدٌ باسمِ المشغّلِ لا تزويرُ القديم.
        var again = await svc.EvaluateAsync(CancellationToken.None);
        Assert.Equal(1, again.Opened);
        var fresh = (await ctx.RadioAlerts.OrderBy(a => a.Id).Skip(1).FirstAsync());
        Assert.Equal(RadioAlertService.ActiveKey(card.Id, rule.Id), fresh.ActiveKey);
        Assert.Equal("Open", fresh.Status);
    }

    [MySqlFact]
    public async Task SilenceAndUnaskedQuestionsLeaveTheBellExactlyWhereItWas()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);
        var card = await CardAsync(ctx, "بطاقةٌ صامتة");
        var other = await CardAsync(ctx, "بطاقةٌ لم تُسأل");

        await svc.SaveRuleAsync(null, new RadioAlertRuleInput
        {
            Name = "حرارةٌ عالية", Metric = "cpu", Operator = ">", Threshold = 90, ConsecutiveSamples = 2
        }, CancellationToken.None);

        var at = DateTime.Now;
        await ReadAsync(ctx, card.Id, at.AddMinutes(-10), cpu: 96);
        await ReadAsync(ctx, card.Id, at.AddMinutes(-5), cpu: 94);
        Assert.Equal(1, (await svc.EvaluateAsync(CancellationToken.None)).Opened);
        var alert = Assert.Single(await ctx.RadioAlerts.ToListAsync());

        // البطاقةُ الثانيةُ لا عيّناتٍ لها: لا جرسَ لها ولا شاهدَ يُفتَحُ باسمِها.
        Assert.Equal(1, (await svc.EvaluateAsync(CancellationToken.None)).Updated);
        Assert.Empty(await ctx.RadioAlerts.Where(a => a.DeviceId == other.Id).ToListAsync());

        // ثمّ انقطعتِ القراءاتُ كلُّها: الصمتُ لا يُثبِتُ تعافياً ولا يمسحُ شاهداً.
        await ctx.RadioMetricSamples.ExecuteDeleteAsync();
        var quiet = await svc.EvaluateAsync(CancellationToken.None);
        Assert.Equal(0, quiet.Closed);
        Assert.Equal(0, quiet.Opened);
        await ctx.Entry(alert).ReloadAsync();
        Assert.Equal("Open", alert.Status);
        Assert.Equal(RadioAlertService.ActiveKey(card.Id, alert.RuleId!.Value), alert.ActiveKey);
    }

    [MySqlFact]
    public async Task TheCardThatStoppedAnsweringIsTheOneTheUnreachableRuleHears()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);
        var card = await CardAsync(ctx, "بطاقةٌ ميّتة");

        await svc.SaveRuleAsync(null, new RadioAlertRuleInput
        {
            Name = "لا جواب", Metric = "unreachable", Operator = ">", Threshold = 0,
            ConsecutiveSamples = 2, Severity = "critical"
        }, CancellationToken.None);

        var at = DateTime.Now;
        await ReadAsync(ctx, card.Id, at.AddMinutes(-10), outcome: "Failed", up: false);
        await ReadAsync(ctx, card.Id, at.AddMinutes(-5), outcome: "Timeout", up: false);

        var run = await svc.EvaluateAsync(CancellationToken.None);
        var alert = Assert.Single(await ctx.RadioAlerts.ToListAsync());
        Assert.Equal(1, run.Opened);
        Assert.Equal("critical", alert.Severity);
        Assert.Equal(2, alert.SampleCount);
        Assert.Equal(2, alert.ObservedValue);

        // الجوابُ رجَع: السلسلةُ انقطعت، فالشاهدُ موجودٌ والإغلاقُ تعافٍ لا قرارُ مشغّل.
        await ReadAsync(ctx, card.Id, at, outcome: "Read", up: true, signal: -52);
        Assert.Equal(1, (await svc.EvaluateAsync(CancellationToken.None)).Closed);
        await ctx.Entry(alert).ReloadAsync();
        Assert.Equal("Recovered", alert.CloseReason);
    }

    [MySqlFact]
    public async Task ADeletedRuleClosesItsBellsButNeverItsWitnesses()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);
        var card = await CardAsync(ctx, "بطاقةُ القاعدةِ المحذوفة");

        var rule = await svc.SaveRuleAsync(null, new RadioAlertRuleInput
        {
            Name = "توفّرٌ منخفض", Metric = "availability", Operator = "<", Threshold = 95, ConsecutiveSamples = 1
        }, CancellationToken.None);

        card.Availability30d = 88.5;
        ctx.RadioDevices.Update(card);
        await ctx.SaveChangesAsync();

        Assert.Equal(1, (await svc.EvaluateAsync(CancellationToken.None)).Opened);
        var alert = Assert.Single(await ctx.RadioAlerts.ToListAsync());
        var opened = (await svc.RulesAsync(CancellationToken.None)).Single();
        Assert.Equal(1, opened.OpenAlerts);
        Assert.NotNull(opened.LastTriggeredAt);

        Assert.True(await svc.DeleteRuleAsync(rule.Id, User, CancellationToken.None));
        Assert.False(await svc.DeleteRuleAsync(rule.Id, User, CancellationToken.None));

        await ctx.Entry(alert).ReloadAsync();
        Assert.Equal("Closed", alert.Status);
        Assert.Equal("RuleRemoved", alert.CloseReason);
        Assert.Equal(User, alert.ClosedByUserId);
        Assert.Null(alert.ActiveKey);
        // المفتاحُ الأجنبيُّ يتركُ الصفَّ حيّاً بلا قاعدة: الاسمُ منسوخٌ عندَ الفتحِ لا مستعارٌ من جدولٍ فارغ.
        Assert.Null(alert.RuleId);
        Assert.Equal(rule.Name, alert.RuleName);
        Assert.Empty(await ctx.RadioAlertRules.ToListAsync());
        Assert.Single(await ctx.RadioAlerts.ToListAsync());

        Assert.Equal(0, (await svc.EvaluateAsync(CancellationToken.None)).Rules);
        Assert.Empty(await svc.RulesAsync(CancellationToken.None));
    }

    [MySqlFact]
    public async Task RulesAreNamedOnceStoredAsWrittenAndDisabledSilently()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);
        var card = await CardAsync(ctx, "بطاقةُ القواعد");

        var created = await svc.SaveRuleAsync(null, new RadioAlertRuleInput
        {
            Name = "  إشارةٌ ضعيفة  ", Metric = "Signal", Operator = "<", Threshold = -67,
            ConsecutiveSamples = 3, Severity = "Warning", VendorScope = "  ", Description = ""
        }, CancellationToken.None);

        Assert.Equal("إشارةٌ ضعيفة", created.Name);
        Assert.Equal("signal", created.Metric);
        Assert.Equal("warning", created.Severity);
        Assert.Null(created.VendorScope);
        Assert.Null(created.KindScope);
        Assert.Null(created.Description);
        Assert.True(created.Enabled);
        Assert.NotEqual(default, created.CreatedAt);
        Assert.NotNull(created.UpdatedAt);

        // الاسمُ واحدٌ لا توأمَ له، والتعديلُ على نفسِ السطرِ ليس اسماً ثانياً.
        await Assert.ThrowsAsync<ArgumentException>(() => svc.SaveRuleAsync(null,
            new RadioAlertRuleInput { Name = "إشارةٌ ضعيفة", Metric = "cpu" }, CancellationToken.None));

        var renamed = await svc.SaveRuleAsync(created.Id, new RadioAlertRuleInput
        {
            Name = "إشارةٌ تحتَ الحد", Metric = "signal", Operator = "<", Threshold = -70, ConsecutiveSamples = 2
        }, CancellationToken.None);
        Assert.Equal(created.Id, renamed.Id);
        Assert.Equal(-70, renamed.Threshold);
        Assert.Equal(1, await ctx.RadioAlertRules.CountAsync());

        await Assert.ThrowsAsync<ArgumentException>(() => svc.SaveRuleAsync(null,
            new RadioAlertRuleInput { Name = "قاعدة", Metric = "gps" }, CancellationToken.None));

        // القاعدةُ الموقوفةُ لا تُقيّمُ شيئاً: الحذفُ ليس الإيقاف، والإيقافُ ليس حذفَ شاهد.
        await svc.SaveRuleAsync(created.Id, new RadioAlertRuleInput
        {
            Name = "إشارةٌ تحتَ الحد", Metric = "signal", Operator = "<", Threshold = -70,
            ConsecutiveSamples = 1, Enabled = false
        }, CancellationToken.None);

        var at = DateTime.Now;
        await ReadAsync(ctx, card.Id, at.AddMinutes(-5), signal: -91);
        var halted = await svc.EvaluateAsync(CancellationToken.None);
        Assert.Equal(0, halted.Rules);
        Assert.Equal(0, halted.Opened);
        Assert.Empty(await svc.ListAsync("live", null, 10, CancellationToken.None));

        var listed = Assert.Single(await svc.RulesAsync(CancellationToken.None));
        Assert.False(listed.Enabled);
        Assert.Equal(0, listed.OpenAlerts);
        Assert.Null(listed.LastTriggeredAt);
    }

    [MySqlFact]
    public async Task TheWindowIsFortyEightHoursAndNothingOlderMovesTheBell()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);
        var card = await CardAsync(ctx, "بطاقةُ النافذة");

        await svc.SaveRuleAsync(null, new RadioAlertRuleInput
        {
            Name = "قناةٌ ساقطة", Metric = "signal", Operator = "<", Threshold = -60, ConsecutiveSamples = 2
        }, CancellationToken.None);

        var old = DateTime.Now.AddHours(-RadioAlertService.LookbackHours - 3);
        await ReadAsync(ctx, card.Id, old, signal: -88);
        await ReadAsync(ctx, card.Id, old.AddMinutes(5), signal: -90);

        var outside = await svc.EvaluateAsync(CancellationToken.None);
        Assert.Equal(0, outside.Evaluated);
        Assert.Equal(0, outside.Opened);
        Assert.Equal(0, await ctx.RadioAlerts.CountAsync());

        var inside = DateTime.Now.AddHours(-RadioAlertService.LookbackHours + 2);
        await ReadAsync(ctx, card.Id, inside, signal: -88);
        await ReadAsync(ctx, card.Id, inside.AddMinutes(5), signal: -90);

        Assert.Equal(1, (await svc.EvaluateAsync(CancellationToken.None)).Opened);
    }

    // =========================================================
    // أدواتُ الملف
    // =========================================================

    private static RadioAlertService Alert(AppDbContext context) =>
        new(context, NullLogger<RadioAlertService>.Instance);

    /// <summary>
    /// مطابقةٌ حرفيةٌ لا ثقافية: «Contains» في xUnit تطلبُ IndexOf الافتراضية التي تزنُ
    /// التشكيلَ بميزانِ الثقافة، فتُفلِتُها حركةٌ زائدةٌ وتُحسَبُ شاهداً غائباً وهو موجود.
    /// </summary>
    private static void Says(string expected, string actual)
        => Assert.True(actual != null && actual.IndexOf(expected, StringComparison.Ordinal) >= 0,
            $"لا يوجدُ «{expected}» في «{actual}»");

    private static void NeverSays(string expected, string actual)
        => Assert.True(actual == null || actual.IndexOf(expected, StringComparison.Ordinal) < 0,
            $"وُجِدَ «{expected}» حيثَ لا ينبغي: «{actual}»");

    private static RadioAlertRule Rule(string metric, string op, double threshold, int consecutive)
        => new()
        {
            Id = 5, Name = "قاعدة", Metric = metric, Operator = op, Threshold = threshold,
            ConsecutiveSamples = consecutive, Severity = "warning"
        };

    private static RadioAlertService.SampleRow Reading(DateTime at, double? signal = null, double? noise = null,
        double? snr = null, double? cpu = null, double? memory = null, bool up = true, string outcome = "Read")
        => new()
        {
            DeviceId = 1,
            SampledAt = at,
            Outcome = outcome,
            IsUp = up,
            SignalDbm = signal,
            NoiseDbm = noise,
            SnrDb = snr,
            CpuLoadPercent = cpu,
            MemoryUsedPercent = memory
        };

    private static RadioAlertService.Verdict Assess(RadioAlertRule rule, double? availability,
        params RadioAlertService.SampleRow[] newestFirst)
        => RadioAlertService.Assess(rule, availability, newestFirst.ToList());

    private static async Task<RadioDevice> CardAsync(AppDbContext ctx, string name)
    {
        var device = new RadioDevice
        {
            Name = name, Vendor = "Ubiquiti", Model = "PowerBeam", Kind = "PtP", Role = "Receiver",
            Status = "Online", Firmware = "v8.7.13"
        };
        ctx.RadioDevices.Add(device);
        await ctx.SaveChangesAsync();
        return device;
    }

    private static async Task ReadAsync(AppDbContext ctx, int deviceId, DateTime at, double? signal = null,
        double? noise = null, double? cpu = null, bool up = true, string outcome = "Read")
    {
        ctx.RadioMetricSamples.Add(new RadioMetricSample
        {
            DeviceId = deviceId,
            SampledAt = at,
            Outcome = outcome,
            IsUp = up,
            SignalDbm = signal,
            NoiseDbm = noise,
            CpuLoadPercent = cpu,
            Source = "Telemetry"
        });
        await ctx.SaveChangesAsync();
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL alert-engine tests.";
        }
    }
}
