using System;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «تعذّرَ الوصولُ» كلمةٌ واحدةٌ كانت تروي ثلاثَ قصصٍ مختلفةٍ، فأرسلَتِ المشغّلَ إلى
/// سطحِ البرجِ في حينِ أنَّ الخللِ في خانةِ TLS داخلَ البطاقةِ — والقياسُ على شبكةٍ
/// حيّةٍ (2026-12-09) وجدَ علَباً تخدمُ صفحةً عاديّةً على 80 وبطاقاتٌ مكتوبةٌ https،
/// وعلَباً أخرى لا طريقَ إليها من السيرفرِ أصلاً لأنَّ شبكَ إدارتِها خارجَ النفقِ.
/// الرسالةُ الآنَ تسمّي العلّةَ، لأنَّ ما يُسمَّى يُصحَّحُ؛ وما لم يُسمَّ يُعادُ
/// ضبطُ كلمةِ مرورِهِ كلَّ مرةٍ بلا طائل.
/// </summary>
public sealed class RadioLinkWordTests
{
    private static RadioTarget Target(bool useTls, int port) => new()
    {
        Id = 1,
        Name = "Einsham1/4",
        Host = "10.1.4.1",
        Port = port,
        UseTls = useTls,
    };

    private static string Say(RadioTarget t, string why)
        => Assert.IsType<RadioLinkException>(RadioFail.Unreachable(t, why)).Message;

    /// <summary>
    /// «Contains» في xUnit تبحثُ بالثقافةِ، ومضيفُ الاختباراتِ هنا ar-SA، والحركاتُ
    /// تُسقطُ المطابقةَ عندَها: «نفق» لا تُوجدُ في «نفقٍ» بذوقِ اللغةِ وإن وُجدتْ
    /// حرفياً. الاختبارُ يثبتُ الحروفَ لا اللحنَ، فليبحثْ بالترتيبِ العدديِّ.
    /// </summary>
    private static void Says(string needle, string msg)
        => Assert.True(msg.Contains(needle, StringComparison.Ordinal), $"لم تُوجدْ «{needle}» في: {msg}");

    private static void NeverSays(string needle, string msg)
        => Assert.False(msg.Contains(needle, StringComparison.Ordinal), $"لم يكنْ لهذا أن يظهرَ: «{needle}» في: {msg}");

    [Fact]
    public void TlsHandshakeFailure_NamesTheSwitchNotTheTower()
    {
        var msg = Say(Target(true, 80),
            "The SSL connection could not be established, see inner exception.");

        Says("حيٌّ", msg);
        Says("أطفئ TLS", msg);
        // لا يُرسَلُ القارئُ إلى البرجِ: العلّةُ في البطاقةِ، والكلمةُ التي كانت تُطفئُ
        // الشكَّ («الجهاز يعمل») يجبُ ألّا تظهرَ في رسالةٍ عن مصافحةٍ فاشلة.
        NeverSays("تحقق من العنوان والمنفذ وأن الجهاز يعمل", msg);
        NeverSays("تعذّر الوصول", msg);
    }

    [Fact]
    public void PlainTextAnswerOnTlsPort_SaysTurnTlsOn()
    {
        var msg = Say(Target(false, 443),
            "The server returned an invalid response. TLS handshake");

        Says("يتكلّمُ TLS", msg);
        Says("فعّل TLS", msg);
    }

    [Fact]
    public void NoRouteNamesThePathNotTheDevice()
    {
        var msg = Say(Target(true, 443), "No route to host");

        Says("لا طريقَ", msg);
        // النفقُ هو المشتبَهُ الأولُ على هذه الشبكةِ: شبكاتُ الإدارةِ خارجَ AllowedIPs
        // كانت تُخرِجُ الحزمةَ إلى المنفذِ العامِّ فتُفلِسُ بلا جوابٍ.
        Says("نفق", msg);
        Says("شبكةِ الإدارةِ", msg);
        // العنوانُ حيٌّ على الهواءِ وقد لا يُجابُ من هذه الحاويةِ وحدها — فلا كذبَ على البرجِ.
        NeverSays("الجهاز يعمل", msg);
    }

    [Fact]
    public void RefusedPort_NamesThePortAsThePlaceToLook()
    {
        var msg = Say(Target(true, 443), "Connection refused (actively refused)");

        Says("لا أحدَ يسمعُ على المنفذِ 443", msg);
    }

    [Fact]
    public void UnknownCause_KeepsTheRawReasonInsteadOfSilence()
    {
        var msg = Say(Target(true, 443), "Some socket detail");

        Says("تعذّر الوصول", msg);
        Says("Some socket detail", msg);
    }

    [Fact]
    public void Timeout_StatesTheAddressItKnockedOn()
    {
        var msg = RadioFail.Timeout(Target(false, 80)).Message;

        Says("10.1.4.1:80", msg);
        Says("مسدود", msg);
    }
}
