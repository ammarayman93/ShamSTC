using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ISPSystem.Controllers;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// مشتركٌ بلا ربطٍ في بطاقتِهِ ليسَ مشتركاً لا سبيلَ إليهِ: جلستُهُ في radacct تسمّي
/// راوترَها، والفصلُ والحدُّ يُبلَّغَانِ من هناك. كانَ `ChangeSpeedRequest` يحملُ رقماً
/// غيرَ قابلٍ للغيابِ، فالطلبُ بلا ربطٍ يهبُ «صفرًا» — جهازٌ لا وجودَ لهُ — وتسقطُ
/// البطاقةُ بخطأٍ لا ذنبَ لهُ فيهِ. هذه الحواجزُ تُثبِتُ أنَّ الغيابَ يُحمَلُ غياباً،
/// لا أنَّ صفرًا يقفُ مكانَهُ.
/// </summary>
public class UnboundSubscriberControlTests
{
    private const string User = "03330012484@sham.net";

    [Fact]
    public void ChangeSpeedRequest_CarriesAbsenceOfRouter_RatherThanDeviceZero()
    {
        // صفرٌ غيرُ قابلٍ للتمييزِ عن «لم يُرسَلْ شيءٌ»، والجهازُ رقمُ صفرَ لا وجودَ لهُ
        // في الجردِ، فالرسالةُ التي تخرجُ «جهازٌ غيرُ موجودٍ» تُعلِنُ عيباً في الطلبِ.
        var property = typeof(ChangeSpeedRequest).GetProperty("MikroTikDeviceId");
        Assert.NotNull(property);
        Assert.Equal(typeof(int?), property!.PropertyType);

        var request = new ChangeSpeedRequest { Username = User, Profile = "20M" };
        Assert.Null(request.MikroTikDeviceId);
    }

    [Fact]
    public void ControlMethods_AcceptAnUnboundRequest_AndSeparateItFromZero()
    {
        var change = typeof(DeviceControlService).GetMethod("ChangeSpeedAsync")!;
        var target = change.GetParameters().First(p => p.Name == "mikrotikDeviceId");
        Assert.Equal(typeof(int?), target.ParameterType);

        var update = typeof(MikroTikService).GetMethod("UpdateUserSpeedByDeviceId")!;
        var device = update.GetParameters().First(p => p.Name == "deviceId");
        Assert.Equal(typeof(int?), device.ParameterType);
    }

    [Fact]
    public void SpeedSentence_WithoutARouterNamesRadiusOnly_AndRefusesTheLocalSecretClaim()
    {
        // لا راوترَ دُخِلَ إليهِ، فلا يجوزُ القطعُ بأنَّ الاسمَ لا سِرَّ لهُ في الشبكةِ؛
        // الجملةُ التي تقولُ هذا تُقرِئُ المشغّلَ سبباً لم يُختبَرْ.
        var unbound = DeviceControlService.SpeedSentence(User, "50M", profileUpdated: false,
            rateWritten: true, PppSessionState.None, new List<CoaResult>(),
            applyNow: false, radacctClosed: false, routerReached: false);
        Has("لم يُعرَفْ راوترُ هذا الحسابِ", unbound);
        Has("radreply", unbound);
        Hasnt("لا سِرَّ محليًّا لهذا الاسمِ", unbound);
    }

    [Fact]
    public void SpeedSentence_WithARouterReached_KeepsTheLocalSecretReading()
    {
        var reached = DeviceControlService.SpeedSentence(User, "50M", profileUpdated: false,
            rateWritten: true, PppSessionState.None, new List<CoaResult>(),
            applyNow: false, radacctClosed: false, routerReached: true);
        Has("لا سِرَّ محليًّا لهذا الاسمِ على الراوترِ", reached);
        Hasnt("لم يُعرَفْ راوترُ هذا الحسابِ", reached);
    }

    // الحركاتُ جزءٌ من النصِّ، والمقارنةُ الثقافيّةُ تُسقِطُها فتَنفي «جلسةٍ» عن «جلسةِ»
    // كذباً في الأداةِ لا في الشاشةِ (انظرْ MikroTikSessionProofTests).
    private static void Has(string needle, string haystack)
        => Assert.True(haystack.Contains(needle, StringComparison.Ordinal),
            $"غيابُ {Codepoints(needle)} عن {Codepoints(haystack)}");

    private static void Hasnt(string needle, string haystack)
        => Assert.False(haystack.Contains(needle, StringComparison.Ordinal),
            $"حضورُ {Codepoints(needle)} في {Codepoints(haystack)}");

    private static string Codepoints(string value)
        => string.Join(" ", value.Select(c => ((int)c).ToString("X4")));
}
