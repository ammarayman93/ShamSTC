using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الثقافةُ جزءٌ من النتيجةِ لا من البيئةِ: «Assert.Contains(سلسلةٌ، سلسلةٌ)» في xUnit يقارنُ
/// مقارنةً لغويةً، والقياسُ الذي أجرَاهُ المسبارُ على المطالعتينِ «محجوز» و«سجل» أعطى حُكماً
/// لغويّاً يخالفُ الحكمَ الترتيبيَّ في الثقافتينِ معاً: مطالعةٌ تنفي نصّاً موجوداً حرفيّاً
/// («سجل» داخلَ «له سجلُّ») تمرُّ خضراءَ بالشهادةِ الزائفة، وأخرى تثبّتُهُ تفشلُ بلا ذنبٍ
/// للشيفرة. ولغةُ الجهازِ تُقلبُ النتيجةَ أيضاً: «CurrentCultureIgnoreCase» قبلَتِ المدبوسَ
/// تحتَ ar-SA وأبتْهُ تحتَ en-US. للحمايةِ وجهانِ لا يغني أحدهما عن الآخر: تثبيتُ ثقافةِ
/// المُضيفِ حتى لا تتغيّرَ النتيجةُ بلغةِ الويندوزِ بين جهازٍ وجهازٍ، ومقارنةٌ ترتيبيةٌ
/// صريحةٌ (OrdinalText) تقيسُ النصَّ كما كُتبَ ولا تسألُ اللغةَ أصلاً. هذه الإثباتاتُ تحرسُ
/// الوجهينِ، فزوالُ المثبَّتِ أو انحرافُ المرتَّبِ يظهرُ هنا لا بعدَ شهرٍ على آلةٍ أخرى.
/// </summary>
public sealed class CultureIndependenceTests
{
    /// <summary>الحالتانِ من مجسّ التدقيقِ الأصليِّ حرفيّاً، لا صياغةً جديدةً لهما.</summary>
    private static readonly (string Needle, string Haystack)[] ProbeCases =
    {
        ("محجوز", "اسم المستخدم الجديد محجوزٌ في RADIUS — اختر اسماً آخر"),
        ("سجل", "اسم المستخدم الجديد له سجلُّ استخدامٍ قديم في RADIUS — اختر اسماً آخر"),
    };

    [Fact]
    public void Host_RunsOnThePinnedCultureNotTheMachineOne()
    {
        Assert.Equal(TestCulturePin.PinnedName, CultureInfo.CurrentCulture.Name);
        Assert.Equal(TestCulturePin.PinnedName, CultureInfo.CurrentUICulture.Name);
    }

    /// <summary>
    /// الإثباتُ لا يفترضُ شيئاً في مكتبةِ المقارنةِ: يُلغِمُ الخيطَ بلغةٍ عربيةٍ ثم يسألُ ما
    /// الذي يقطعُهُ OrdinalText. بقاؤُهُ على حكمِ القرصِ — وجوداً وعدماً — هو ما يجعلُ
    /// اختباراتِ الرسائلِ العربيةِ صالحةً على أيِّ جهازٍ، بينما المقارنةُ الثقافيةُ تنقلبُ.
    /// </summary>
    [Fact]
    public void OrdinalText_KeepsItsVerdictWhenTheCultureTurnsArabic()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            foreach (var (needle, haystack) in ProbeCases)
            {
                var ordinal = haystack.IndexOf(needle, StringComparison.Ordinal) >= 0;
                var viaHas = Records(() => OrdinalText.Has(needle, haystack));
                Assert.True(ordinal == viaHas,
                    $"«{needle}»: حكمُ المرتّبِ={viaHas} وحُكمُ القرصِ={ordinal} تحتَ لغةٍ عربيةٍ");

                var viaLacks = Records(() => OrdinalText.Lacks(needle, haystack));
                Assert.True(ordinal != viaLacks,
                    $"«{needle}»: النفيُ والاثباتُ رضِيا معاً — أحدهما يكذبُ");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    /// <summary>
    /// المُثبَّتُ يعملُ لأنَّهُ موسومٌ بإقلاعِ الوحدةِ: بلا الوسمِ يبقى الملفُ ثابتاً ميتاً
    /// وتعودُ المطالعاتُ إلى لغةِ الجهازِ من غيرِ أن يلاحظَ أحدٌ.
    /// </summary>
    [Fact]
    public void Pin_IsStillMountedOnTheModuleInitializer()
    {
        var pin = typeof(CultureIndependenceTests).Assembly
            .GetType("ISPSystem.Tests.TestCulturePin", throwOnError: false);
        Assert.NotNull(pin);

        var mounted = pin!.GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .SelectMany(m => m.GetCustomAttributesData())
            .Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.ModuleInitializerAttribute");
        Assert.True(mounted, "مثبّتُ الثقافةِ فقدَ وسمَ إقلاعِ الوحدةِ فلم يعدْ يعملُ");
    }

    /// <summary>هل مرّتِ المطالعةُ بلا فشلٍ؟ الفشلُ هنا رسالةُ xUnit لا استثناءُ شيفرةٍ.</summary>
    private static bool Records(Action assertion)
    {
        try { assertion(); return true; }
        catch (Xunit.Sdk.XunitException) { return false; }
    }
}
