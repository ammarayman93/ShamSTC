using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace ISPSystem.Tests;

/// <summary>
/// الخطرُ الذي لا يُرى: «Assert.Contains» في xUnit يقارنُ بثقافةِ النظامِ، وعلى جهازٍ
/// عربيٍّ تُطابَقُ «سجلٌ» مع «سِجِلُّ» وتمرُّ الرسالةُ التي لا تحملُ النصَّ حرفيّاً. الاختبارُ
/// الذي يعتمدُ على لغةِ الجهازِ يعطي حكماً مختلفاً على جهازِ زميلٍ أو في مُنفِّذٍ آليٍّ،
/// فالحلُّ ليسَ إعادةَ كتابةِ كلِّ مطالعةٍ بل تثبيتُ الثقافةِ عندَ إقلاعِ المجموعِ كلِّهِ:
/// من بعدها المقارنةُ الثقافيةُ والمقارنةُ الترتيبيةُ سيّانِ أمامَ النصِّ العربيِّ، ولا
/// يبقى أيُّ اختبارٍ أخضرَ لأنَّ الحاسوبَ مضبوطٌ على دمشق.
/// التثبيتُ يسري على الخيوطِ التي ينشئُها المُنفِّذُ بعدَ الإقلاعِ (عمالُ xUnit المتوازي)
/// وعلى الخيطِ الجاري، ولا يمسُّ إعداداتِ المنتجِ ولا سلوكَ التطبيقِ المنشور.
/// </summary>
internal static class TestCulturePin
{
    internal const string PinnedName = "en-US";

    [ModuleInitializer]
    internal static void Pin()
    {
        var culture = new CultureInfo(PinnedName);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}
