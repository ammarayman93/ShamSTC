using System;
using System.IO;
using ISPSystem.backend.Controllers;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «باقاتٌ محدودةٌ»: الخانةُ التي كانت تُرى في نافذةِ الباقةِ ولا تصلُ إلى radreply ولا
/// إلى radacct. القرارُ كلُّهُ هنا — كم بايتًا تُغلِقُ الباب، ومتى تبدأُ الدورة، وهل
/// المساويةُ للحدِّ قطعٌ أم لا — يُقاسُ بلا MySQL، لأنَّ الخطأَ فيهِ قطعُ مشتركٍ حيٍّ
/// لا سطرٌ أحمرُ في اختبار.
///
/// الدورةُ هي المفخخة: من عدَّ من StartDate أبداً قطعَ المُجدِّدَ في لحظتِهِ، ومن عدَّ
/// من أولِ الجلسةِ صدَّقَ Mikrotik-Total-Limit الذي يُعيَدُ صفرَهُ بكلِّ إعادةِ اتصال.
/// </summary>
public sealed class PlanQuotaGuardTests
{
    private const long GB = 1024L * 1024 * 1024;

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-5)]
    public void NoQuotaMeansNoCeilingNotAZeroByteWall(int? quotaGB)
        => Assert.True(QuotaGuardService.QuotaBytes(quotaGB).GetValueOrDefault() <= 0);

    [Fact]
    public void QuotaIsGibibytesBecauseTheRouterCountsBytes()
        => Assert.Equal(30L * GB, QuotaGuardService.QuotaBytes(30));

    [Fact]
    public void RenewOpensANewPeriodSoTheFreshSubscriberIsNotCutOnArrival()
    {
        var start = new DateTime(2026, 1, 5, 12, 0, 0);
        var renewed = start.AddMonths(1);

        Assert.Equal(renewed, QuotaGuardService.WindowStart(start, renewed));
        Assert.Equal(start, QuotaGuardService.WindowStart(start, null));
        // يدٌ كتبتْ renewً أقدمَ من بدايةِ الاشتراكِ لا تنقلُ العدَّ إلى الوراء.
        Assert.Equal(start, QuotaGuardService.WindowStart(start, start.AddDays(-3)));
    }

    [Theory]
    [InlineData(29 * GB, false)]
    [InlineData(30 * GB, true)]
    [InlineData(31 * GB, true)]
    public void TheLastByteClosesTheDoor(long used, bool expected)
        => Assert.Equal(expected, QuotaGuardService.IsExhausted(used, 30 * GB));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NoCeilingIsNeverExhaustedRegardlessOfTheReading(long used)
        => Assert.False(QuotaGuardService.IsExhausted(used, null));

    [Fact]
    public void CutSentenceNamesTheQuotaAndWhatHappenedToTheSession()
    {
        var survived = QuotaGuardService.ExhaustedSentence("ahmad", 31 * GB, 30 * GB, PppSessionState.Survived);
        Assert.Contains("انتهت حصةُ ahmad", survived);
        Assert.Contains("31 GB", survived);
        Assert.Contains("30 GB", survived);
        // الجلسةُ الباقيةُ تُذكَرُ هنا لا في سجلٍّ لا يفتحُهُ أحدٌ وقتَ التجربةِ.
        Assert.Contains("بقِيَتِ الجلسةُ", survived);

        Assert.Contains("ولا جلسةَ",
            QuotaGuardService.ExhaustedSentence("ahmad", 31 * GB, 30 * GB, PppSessionState.None));
        Assert.Contains("فُصِلَتِ الجلسةُ",
            QuotaGuardService.ExhaustedSentence("ahmad", 31 * GB, 30 * GB, PppSessionState.Dropped));
    }

    [Fact]
    public void RestoredSaysTheNumberThatOpenedTheDoor()
    {
        var s = QuotaGuardService.RestoredSentence("ahmad", 5 * GB, 30 * GB);
        Assert.Contains("رجَعَتِ الحصةُ لـahmad", s);
        Assert.Contains("5 GB", s);
    }

    [Fact]
    public void NumbersAreShownTheWayAnOperatorReadsThem()
    {
        Assert.Equal("0 B", QuotaGuardService.Human(0));
        Assert.Equal("1 KB", QuotaGuardService.Human(1024));
        Assert.Equal("1.5 GB", QuotaGuardService.Human(1536L * 1024 * 1024));
        Assert.Equal("1 TB", QuotaGuardService.Human(1024L * GB));
    }

    // ===== الباقةُ نفسها: ما يُقبَلُ حفظُهُ هو ما يقرؤُهُ الراوترُ والرقيبُ معاً =====

    [Theory]
    [InlineData(-1)]
    [InlineData(PlansController.MaxQuotaGB + 1)]
    public void AbsurdQuotasAreRefusedBeforeTheyReachAnyPlan(int? quotaGB)
        => Assert.NotNull(PlansController.QuotaErrorIfBad(quotaGB));

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(50)]
    public void PlainAndBlankQuotasAreAccepted(int? quotaGB)
        => Assert.Null(PlansController.QuotaErrorIfBad(quotaGB));

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-3)]
    public void ZeroAndBlankCollapseToUnlimitedOnSave(int? quotaGB)
        => Assert.Null(PlansController.NormalizeQuota(quotaGB));

    // ===== السقفُ المكتوبُ في radreply: وعاءٌ ثلاثينيٌّ لا أكثر =====
    // ما لا يدخُلُ الوعاءَ يُترَكُ فارغاً لا مُقلَّصاً: «٤ غيغا» لو كُتِبَت بعدَ لفِّ
    // الواعيةِ صارتْ صفراً، والراوترُ يقرؤُ صفراً باباً مُغلَقاً لا باباً مفتوحاً.

    [Theory]
    [InlineData(3, "3221225472")]
    [InlineData(1, "1073741824")]
    public void QuotasThatFitTheRouterContainerAreWrittenAsBytes(int quotaGB, string expected)
        => Assert.Equal(expected, RadiusService.RouterCeilingValue(GB * quotaGB));

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(30)]
    [InlineData(102400)]
    public void QuotasThatOverflowTheContainerWriteNothing(int quotaGB)
        => Assert.Null(RadiusService.RouterCeilingValue(GB * quotaGB));

    [Fact]
    public void TheDeployKnobThatCutsIsOffByDefaultBecauseItDropsALiveSubscriber()
    {
        var appsettings = new ConfigurationBuilder()
            .SetBasePath(RepositoryRoot())
            .AddJsonFile("appsettings.json", optional: false)
            .Build();

        Assert.False(appsettings.GetValue("Quota:EnforceEnabled", true));
        Assert.Equal(5, appsettings.GetValue("Quota:IntervalMinutes", 0));
        Assert.False(appsettings.GetValue("Quota:SendCoaDisconnect", true));
    }

    /// <summary>جذرُ المستودعِ من ملفِّ النشرِ نفسِهِ، لا من عددِ المجلداتِ فوقَ مخرجِ الاختبارِ.</summary>
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "appsettings.json")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("appsettings.json");
    }
}
