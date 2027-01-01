using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using ISPSystem.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// بطاقةُ جامعِ القياساتِ كانت تُخرِجُ «متوقف» لأربعةِ أشياءَ مختلفةٍ لا جامعَ بينها إلا الصفر:
/// قرارُ مالكٍ أطفأَ الجامعَ، ونطاقٌ لم يُبقِ فيهِ التصفيةُ بطاقةً واحدة، وجولةٌ لم تبدأ بعدُ،
/// وجولةٌ سكتتْ بعدَ أن قطرت. والأولُ قرارٌ إداريٌّ لا عطلٌ، فإذا لُبِسَ لبسَهُ هرَبَ الناظرُ
/// يفتّشُ عن وصلةٍ مقطوعةٍ وهي سليمة، وأما الرابعُ فبلا سببٍ يُذكرُ لا يُعرَفُ أهو انقطاعُ
/// شبكةٍ أم رفضُ علبةٍ أم مهلة. وضجيجُ التحليلاتِ من البلاءِ نفسِه: «معطّلةٌ» بلا اسمِ مفتاحٍ
/// تُقرأُ عطلاً في فتحِ تذكرةٍ على لوحةٍ تعملُ كما صُمِّمَت. لذلك يُقاسُ هنا ثلاثُ دوائر:
/// التفسيرُ يسمّي المفتاحَ في القاعدةِ وفي البيئةِ معاً، ولا يُختلَقُ سببٌ لم تجِبْ به بطاقةٌ،
/// واللوحةُ تعرضُ ما قالَهُ الخادمُ ولا تُعيدُ اشتقاقَ الحالةِ من علمٍ ثنائيّ.
/// </summary>
[Collection(EnvGlobalCollection.Name)]
public sealed class StatusMessageTruthTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 9, 0, 0);

    // =========================================================
    // أ.٢ — خمسةُ أحوالٍ لا «متوقفٌ» واحد
    // =========================================================

    [Fact]
    public void AnOwnersSwitchIsNamedAsASwitch()
    {
        var (state, note) = RadioTelemetryService.Explain(false, 300, 7, Now.AddMinutes(-1), null, Now);

        Assert.Equal(RadioTelemetryService.StateOff, state);
        OrdinalText.Has("Radio:Telemetry:Enabled=false", note);
        OrdinalText.Has("RADIO_TELEMETRY_ENABLED", note);
        // إطفاءٌ لا انقطاعٌ: لا بدَّ أن يُقالَ متى استُؤنِفَ وبأيِّ دورةٍ يعود.
        OrdinalText.Has("تُستأنَفُ", note);
    }

    [Fact]
    public void SilenceDoesNotOutrankAnOwnerDecision()
    {
        // صمتٌ طويلٌ وبطاقةٌ رافضةٌ تحتَ جامعٍ مطفوء: لا يجوزُ أن تُقرأَ العطلَ، فالسببُ قرار.
        var (state, note) = RadioTelemetryService.Explain(false, 300, 7,
            Now.AddHours(-9), "Connection refused", Now);
        Assert.Equal(RadioTelemetryService.StateOff, state);
        OrdinalText.Has("لا دورةَ قراءةٍ", note);
    }

    [Fact]
    public void AnEmptyScopeIsReportedAsAnEmptyScope()
    {
        var (state, note) = RadioTelemetryService.Explain(true, 300, 0, null, null, Now);

        Assert.Equal(RadioTelemetryService.StateNoTarget, state);
        OrdinalText.Has("TargetDeviceIds", note);
        OrdinalText.Has("TargetTowerIds", note);
        OrdinalText.Has("لا عطلَ", note);
    }

    [Fact]
    public void ACollectionThatNeverRanIsNotCalledStalled()
    {
        var (state, note) = RadioTelemetryService.Explain(true, 300, 3, null, null, Now);

        Assert.Equal(RadioTelemetryService.StateNoCycle, state);
        OrdinalText.Has("لم تُختَمْ دورةٌ بعدُ", note);
        OrdinalText.Has("3", note);
        OrdinalText.Lacks("سكتت", note);
    }

    [Fact]
    public void TheStallLineIsTheWorkersOwnBackoffCeiling()
    {
        // الحدُّ الذي يُدفَعُ من الانتظارِ إلى العطلِ مأخوذٌ من العاملِ لا مُقدَّرٌ هنا: سقفُ
        // تراجعِهِ أربعةُ أمثالِ الدورة، فما جاوزَهُ لا يُنتظَرُ أن يعودَ وحدَه.
        var ceiling = RadioTelemetryWorker.NextDelaySeconds(300, 99);
        Assert.Equal(1200, ceiling);

        var (atCeiling, _) = RadioTelemetryService.Explain(true, 300, 2,
            Now.AddSeconds(-ceiling), null, Now);
        var (oneSecondBeyond, _) = RadioTelemetryService.Explain(true, 300, 2,
            Now.AddSeconds(-ceiling - 1), null, Now);

        Assert.Equal(RadioTelemetryService.StateRunning, atCeiling);
        Assert.Equal(RadioTelemetryService.StateStalled, oneSecondBeyond);
    }

    [Fact]
    public void AStalledRoundQuotesTheAnswerTheCardGave()
    {
        var (state, note) = RadioTelemetryService.Explain(true, 300, 2,
            Now.AddHours(-3), "Connection refused", Now);

        Assert.Equal(RadioTelemetryService.StateStalled, state);
        OrdinalText.Has("«Connection refused»", note);
        OrdinalText.Has("ساعةً", note);
    }

    [Fact]
    public void AStallWithNoStoredAnswerInventsNone()
    {
        // «`Connection refused`» تُنسَبُ إلى العلبةِ أو لا تُنسَبُ: اختلاقُ سببٍ يوجّهُ الناظرَ إلى
        // مقبسٍ لا خطأَ فيه، والصوابُ أن يُقالَ إنَّ جواباً محفوظاً لم يَبلُغْ.
        var (state, note) = RadioTelemetryService.Explain(true, 300, 2, Now.AddDays(-2), null, Now);

        Assert.Equal(RadioTelemetryService.StateStalled, state);
        OrdinalText.Has("لا جوابَ خطأٍ محفوظٌ", note);
        OrdinalText.Lacks("«", note);
        OrdinalText.Has("يوماً", note);
    }

    [Fact]
    public void AFreshRoundStaysRunningEvenWithAnOldRefusal()
    {
        // بطاقةٌ رَفَضَت ثمَّ قُرِئتْ في آخرِ جولةٍ ليست شاهداً على سكونِ الجامعِ: الحالةُ للجولةِ
        // لا للخطإِ، والخطأُ يُروى جنبَها لا مكانَها.
        var (state, note) = RadioTelemetryService.Explain(true, 300, 2,
            Now.AddSeconds(-60), "401 Unauthorized", Now);

        Assert.Equal(RadioTelemetryService.StateRunning, state);
        OrdinalText.Has("401 Unauthorized", note);
        OrdinalText.Has("يعملُ", note);
    }

    [Fact]
    public void AnIntervalUnderTheFloorIsMeasuredAtTheFloor()
    {
        // الدورةُ الفعليةُ ثلاثونَ ثانيةً لا خمساً، فحدُّ الصمتِ مأخوذٌ من السقفِ المطبَّقِ وإلا
        // صارَ كلُّ تأخُّرٍ ثوانٍ «جامعاً ساقطاً».
        var (state, note) = RadioTelemetryService.Explain(true, 5, 2, Now.AddSeconds(-200), null, Now);

        Assert.Equal(RadioTelemetryService.StateStalled, state);
        OrdinalText.Has("الدورةُ كلَّ 30", note);
    }

    [Fact]
    public void TheExplanationHasOneAuthorAndOneCallSite()
    {
        var service = CodeOnly(RepoFile("Services", "RadioTelemetryService.cs"));

        // الجملةُ تُنسَجُ في مكانٍ واحدٍ وتُلزَمُ في بطاقةِ الحالةِ: لا نسخةٌ ثانيةٌ تتباعَدُ عنها.
        Assert.Equal(2, service.Split(new[] { "Explain(" }, StringSplitOptions.None).Length - 1);
        OrdinalText.Has("State = state", service);
        OrdinalText.Has("Note = note", service);
        OrdinalText.Has("SampleError = firstError", service);
    }

    [Fact]
    public void TheSentenceHasOneAuthor()
    {
        // ما يقرؤُهُ المالكُ يُنسَجُ في مكانٍ واحدٍ فقط: اسمُ المفتاحِ قد يُذكَرُ حيثُ يُقرأُ،
        // أمَّا الجملةُ فلو تكاثرتْ تباعَدَتْ نسخةٌ عن أخرى وبقيَتِ الشاشةُ تروي ما لا يفعَلُهُ الجامعُ.
        var speakers = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "Services"), "*.cs")
            .Where(f => File.ReadAllText(f).Contains("مطفوءٌ بإعدادِ المالكِ", StringComparison.Ordinal))
            .Select(Relative)
            .ToList();

        Assert.True(speakers.Count == 1 && speakers[0] == "Services/RadioTelemetryService.cs",
            "جملةُ الإطفاءِ تُقالُ في مواضعَ تتعدّدُ فتتباعَد: " + string.Join("، ", speakers));
    }

    // =========================================================
    // الواجهةُ تروي ما قالَهُ الخادمُ ولا تُفسّرُهُ من جديد
    // =========================================================

    [Fact]
    public void TheBoardRendersTheSentenceTheServerExplained()
    {
        var board = RepoFile("frontend", "src", "pages", "RadioHistory.tsx");

        OrdinalText.Has("{status.note}", board);
        OrdinalText.Has("TONE[status.state]", board);
        OrdinalText.Has("?? 'info'", board);

        // لا «مفعّل/متوقف» تُشتَقُّ في المتصفّحِ من علمٍ ثنائيّ، ولا جملةٌ من عندِهِ تُغطّي الجملة.
        OrdinalText.Lacks("status.enabled ?", board);
        OrdinalText.Lacks("status.enabled)", board);
        OrdinalText.Lacks("جامع القياسات", board);
    }

    [Fact]
    public void TheBoardColorsExactlyTheStatesTheServiceNames()
    {
        var service = CodeOnly(RepoFile("Services", "RadioTelemetryService.cs"));
        var named = Regex.Matches(service, @"internal const string State\w+\s*=\s*""(\w+)""")
            .Cast<Match>().Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(5, named.Count);

        var board = RepoFile("frontend", "src", "pages", "RadioHistory.tsx");
        var declaration = board.IndexOf("const TONE", StringComparison.Ordinal);
        Assert.True(declaration >= 0, "لا خريطةُ ألوانٍ للحالاتِ في صفحةِ السجلِ.");
        // من القوسِ المفتوحِ لا من السطرِ: وإلا صارَ اسمُ الخريطةِ نفسِهِ حالةً لا يسمّيها الخادمُ.
        var from = board.IndexOf('{', declaration);
        var tone = board.Substring(from, board.IndexOf("};", from, StringComparison.Ordinal) - from);

        foreach (var state in named)
            OrdinalText.Has(state + ":", tone, $"حالةٌ بلا لونٍ لها في اللوحةِ: {state}");
        foreach (Match key in Regex.Matches(tone, @"(?<=[ ,{])(?<key>[A-Z]\w*)\s*:"))
            Assert.True(named.Contains(key.Groups["key"].Value),
                "لونٌ لحالةٍ لا يسمّيها الخادمُ: " + key.Groups["key"].Value);
    }

    // =========================================================
    // أ.٣ — الطبقةُ المصاحبةُ للتحليلاتِ: قرارٌ لا عطل
    // =========================================================

    [Fact]
    public void AServiceSwitchedOffIsNotSoldAsAnOutage()
    {
        var reason = Bridge(enabled: false).Readiness();

        OrdinalText.Has("Analytics:Service:Enabled=false", reason);
        OrdinalText.Has("ANALYTICS_SERVICE_ENABLED=true", reason);
        OrdinalText.Has("ANALYTICS_INTERNAL_TOKEN", reason);
        // رفعُها نافذةُ بنيةٍ لا زرٌّ في الشاشةِ، وإلا ضُغِطَ الزرُّ على بيئةٍ لا سطرَ لها.
        OrdinalText.Has("نافذةً", reason);
        // ليست رسالةَ شبكةٍ: «تعذّر الوصولُ» جوابُ علبةٍ حيّةٍ لم تُجبْ، لا جوابُ إطفاء.
        OrdinalText.Lacks("تعذّر الوصول", reason);
        OrdinalText.Lacks("انتهت مهلة", reason);
    }

    [Fact]
    public void AnEnabledBridgeWithoutItsTokenNamesTheToken()
    {
        var had = Environment.GetEnvironmentVariable(AnalyticsServiceOptions.TokenEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(AnalyticsServiceOptions.TokenEnvVar, null);
            var reason = Bridge(enabled: true).Readiness();

            OrdinalText.Has("ANALYTICS_INTERNAL_TOKEN", reason);
            OrdinalText.Has("http://127.0.0.1:8000", reason);
            OrdinalText.Has("مفعولةٌ", reason);
            // المفتاحُ مفعولٌ هنا، فلا يُرمى على المطفأِ سببُ الصمت.
            OrdinalText.Lacks("Analytics:Service:Enabled=false", reason);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AnalyticsServiceOptions.TokenEnvVar, had);
        }
    }

    [Fact]
    public void NothingHereTurnsEitherServiceOn()
    {
        // البندانِ يوضحانِ الرسالةَ ولا يرفعانِ السقفَ: لا يُفعَّلُ جامعٌ ولا طبقةٌ مصاحبةً بتمريرةِ شيفرة.
        var settings = RepoFile("appsettings.json");
        var from = settings.IndexOf("\"Service\": {", StringComparison.Ordinal);
        Assert.True(from >= 0, "لا مقطعَ Analytics:Service في الإعداداتِ.");
        var service = settings.Substring(from, settings.IndexOf('}', from) - from);
        OrdinalText.Has("\"Enabled\": false", service);

        var compose = RepoFile("docker-compose.yml");
        OrdinalText.Has("Analytics__Service__Enabled: ${ANALYTICS_SERVICE_ENABLED:-false}", compose);
        OrdinalText.Has("Radio__Telemetry__Enabled: ${RADIO_TELEMETRY_ENABLED:-false}", compose);
    }

    // =========================================================
    // أدواتٌ
    // =========================================================

    private static AnalyticsServiceClient Bridge(bool enabled) => new(new HttpClient(),
        Options.Create(new AnalyticsServiceOptions { Enabled = enabled }));

    private static string Relative(string file)
        => Path.GetRelativePath(RepositoryRoot(), file).Replace('\\', '/');

    private static string CodeOnly(string source) =>
        string.Join("\n", source.Split('\n')
            .Where(line => !Regex.IsMatch(line, @"^\s*(//|/\*|\*)"))
            .Select(line => Regex.Replace(line, "//.*$", "")));

    private static string RepoFile(params string[] parts)
    {
        var pieces = new List<string> { RepositoryRoot() };
        pieces.AddRange(parts);
        var path = Path.Combine(pieces.ToArray());
        Assert.True(File.Exists(path), $"لم يُقرَأْ {string.Join("/", parts)} — عقدُ الرسالةِ بلا مرجعٍ.");
        return File.ReadAllText(path);
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new FileNotFoundException("لم يُعثر على جذر المستودع.");
    }
}
