using System;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «Assert.Contains(string,string)» في xUnit 2.9.3 يقارنُ مقارنةً لغويةً لا ترتيبية، وقد
/// قيسَ عليها وجهانِ من الخطإ: «سجل» تُحسَبُ غيرَ موجودةٍ داخل «له سجلُّ استخدامٍ» مع أنها
/// حرفيّاً كذلك (الحركةُ بعدَ اللامِ تُسقطُ المطابقةَ)، ثمَّ «Assert.DoesNotContain» تمرُّ
/// على النصِّ نفسه فتشهدُ بغيابِ ما هو موجودٌ — وهو الأخطرُ لأنَّهُ يختبرُ التسرّبَ.
/// ولا يُطمأنُّ إلى نتيجةِ جهازٍ واحد: «CurrentCultureIgnoreCase» وجدتِ المدبوسَ تحت
/// ar-SA وأبتهُ تحت en-US. القياسُ هنا ترتيبيٌّ بحتٌ: الحروفُ كما كُتبتْ، بلا إهمالِ
/// حركةٍ ولا المطابقةِ اللغويةِ. الرسالةُ المقروءةُ تُرفقُ بالفشلِ حتى لا يكونَ التصحيحُ أعمى.
/// </summary>
internal static class OrdinalText
{
    /// <summary>
    /// الجوابُ المنطقيُّ للتضمينِ الترتيبيِّ. «x.Contains(y)» في .NET ترتيبيةٌ على هذا
    /// الإطارِ أصلاً (قاسَها المسبارُ مطابقةً لـ«Ordinal» في كلِّ حالة)، فاستعمالُ هذه الدالةِ
    /// في نعوتِ المجموعاتِ لا يُصلحُ خطئاً بل يُسمِّي النيةَ ويُبقي صيغةً واحدةً يُجردُ بها
    /// التضمينُ اللغويُّ المحفوظُ في «Assert».
    /// </summary>
    internal static bool In(string expected, string? actual) =>
        actual != null && actual.IndexOf(expected, StringComparison.Ordinal) >= 0;

    internal static void Has(string expected, string? actual, string? label = null)
    {
        var present = In(expected, actual);
        Assert.True(present,
            (label == null ? "" : label + ": ") +
            "substring (ordinal) not found: [" + expected + "] in [" + (actual ?? "<null>") + "]");
    }

    internal static void Lacks(string forbidden, string? actual, string? label = null)
    {
        var absent = actual == null || actual.IndexOf(forbidden, StringComparison.Ordinal) < 0;
        Assert.True(absent,
            (label == null ? "" : label + ": ") +
            "forbidden substring present (ordinal): [" + forbidden + "] in [" + (actual ?? "<null>") + "]");
    }
}
