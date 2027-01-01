using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using ISPSystem.Helpers;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// قاعدةُ الصفحةِ في مكانٍ واحدٍ لا في كلِّ بابٍ على وحدتِهِ: الرقمُ الذي لا يُقرأُ صفحةً يعودُ
/// إلى افتراضيِّ الدالةِ، والرقمُ الذي يُقرأُ صفحةً يمرُّ كما طُلبَ بالضبطِ، والقفزةُ تُحسَبُ على
/// مدىً اتسَعَ لها. الاختبارُ هنا يثبِتُ القاعدةَ وحدَها — أمّا أنَّ الأبوابَ تسألُها فعلياً
/// فذلكَ في «PagingCeilingDbTests» على صفيحةِ القاعدةِ المعزولةِ، لأنَّ حارسَ النصِّ يثبِتُ سطراً
/// ولا يثبِتُ أنَّ الطلبَ لا يقرأُ الجدولَ كلَّهُ.
/// </summary>
public class PagingHelperTests
{
    /// <summary>
    /// السقفُ ليسَ رقمَ رأسِ قلمٍ: ١٠٠٠ هو أكبرُ حجمٍ تطلبُهُ الواجهةُ اليومَ
    /// («CPE_FETCH_CAP» في frontend/src/pages/Topology.tsx:89)، فأيُّ خفضٍ تحتَهُ يقطعُ
    /// خريطةَ الشبكةِ صامتاً، وأيُّ رفعٍ فوقَهُ يتركُ البابَ مفتوحاً على ما تُرسلُهُ علبةٌ.
    /// </summary>
    [Fact]
    public static void MaxSize_IsTheLargestNumberTheInterfaceActuallyAsksFor() =>
        Assert.Equal(1000, Paging.MaxSize);

    [Theory]
    [InlineData(0, 20)]            // «pageSize=0»: صفحةٌ فارغةٌ توحي بلا سجلٍ وهي طلبٌ مكلَّفٌ
    [InlineData(-5, 20)]           // LIMIT سالبٌ: استثناءُ MySQL أي ٥٠٠، لا ٤٠٠
    [InlineData(1001, 20)]         // فوقَ السقفِ المقيسِ بواحدٍ
    [InlineData(int.MaxValue, 20)] // الطلبُ الذي يبتلعُ الجدولَ كلَّهُ
    [InlineData(20, 20)]           // الافتراضيُّ نفسُهُ يمرُّ ولا يُستبدلُ
    [InlineData(1, 1)]             // صفحةٌ بحجمٍ واحدٍ قرارٌ سليمٌ لا خطأٌ
    [InlineData(1000, 1000)]       // حدُّ السقفِ داخلٌ: خريطةُ الشبكةِ تُقرأُ كاملةً
    [InlineData(500, 500)]         // ما تطلبُهُ شاشةُ المنتجاتِ والـIPAM اليوم
    public static void Size_KeepsLegalShapesAndFallsBackOnOthers(int requested, int expected) =>
        Assert.Equal(expected, Paging.Size(requested, 20));

    /// <summary>الافتراضيُّ ملكُ الدالةِ لا ملكُ القاعدةِ: كلُّ بابٍ يردُّ إلى حجمِهِ هو.</summary>
    [Theory]
    [InlineData(0, 50)]
    [InlineData(-1, 50)]
    [InlineData(2000, 50)]
    [InlineData(49, 49)]
    public static void Size_FallsBackToTheCallersOwnDefault(int requested, int expected) =>
        Assert.Equal(expected, Paging.Size(requested, 50));

    [Theory]
    [InlineData(0, 1)]     // «page=0» كانت Skip(-pageSize) أي صفراً من كلٍ لا أولِ كلٍ
    [InlineData(-3, 1)]
    [InlineData(1, 1)]
    [InlineData(7, 7)]
    public static void Page_NeverGoesBeforeTheFirstPage(int requested, int expected) =>
        Assert.Equal(expected, Paging.Page(requested));

    /// <summary>
    /// بابُ «take» لا يملكُ سقفَ الأداةِ: شاشةُ حركةِ الصناديقِ تكتفي بمئةٍ، فلوَ رُفِعَ
    /// السقفُ إلى «MaxSize» لكانَ الإصلاحُ قدْ فتحَ باباً كانَ مُغلقاً. المحورانِ معاً مطلوبانِ:
    /// السالبُ والصفرُ يعودانِ إلى الافتراضيِّ، وما فوقَ السقفِ يُقلَّمُ إلى السقفِ لا إلى
    /// الافتراضيِّ — لأنَّ طالبَ مئتينِ يريدُ مئتينِ لا ثلاثينَ، ولا يستحقُّ مئةً وسبعينَ.
    /// </summary>
    [Theory]
    [InlineData(-5, 30)]     // «Math.Min(-5, 100)» كانتْ تمرُّ كما هيَ ⇒ LIMIT سالبٌ ⇒ ٥٠٠
    [InlineData(0, 30)]      // صفرٌ يردُّ دفترٌ نقدةٍ لم يتحرَّك
    [InlineData(7, 7)]       // رقمٌ سليمٌ تحتَ السقفِ لا يُمَسُّ
    [InlineData(30, 30)]     // الافتراضيُّ نفسُهُ يمرُّ ولا يُستبدلُ
    [InlineData(100, 100)]   // حدُّ السقفِ داخلٌ
    [InlineData(500, 100)]   // السقفُ المحليُّ لا يتوسّعُ إلى سقفِ الأداةِ
    [InlineData(int.MaxValue, 100)]
    public static void Take_FallsBackBelowOneAndClampsAboveCeiling(int requested, int expected) =>
        Assert.Equal(expected, Paging.Take(requested, 30, 100));

    /// <summary>السقفُ بيدِ البابِ لا بيدِ القاعدةِ: بابٌ سقفُهُ ألفٌ يردُّ ما طُلبَ بالضبطِ.</summary>
    [Theory]
    [InlineData(500, 500)]
    [InlineData(1000, 1000)]
    [InlineData(1001, 1000)]
    public static void Take_UsesTheDoorsOwnCeiling(int requested, int expected) =>
        Assert.Equal(expected, Paging.Take(requested, 25, 1000));

    /// <summary>
    /// المحورُ الثانيُ الذي تُرِكَ بلا حارسٍ: «page» يُقلَّمُ من الأسفلِ وحدَهُ والضربُ في «int»،
    /// فـ«?page=2147483647» ينعطفُ إلى سالبٍ يرفضُهُ MySQL ويصيرُ ٥٠٠. المطلوبُ تشبّعٌ عندَ أقصى
    /// صحيحٍ: الصفحةُ الفارغةُ الصادقةُ خيرٌ من التفافٍ يعيدُ الاستثناءَ، وخفضُ «page» إلى سقفٍ
    /// كانَ يردُّ نافذةً غيرَ التي طُلبتْ إنِ امتلأَ الجدولُ.
    /// </summary>
    [Theory]
    [InlineData(1, 20, 0)]
    [InlineData(2, 20, 20)]
    [InlineData(7, 10, 60)]
    [InlineData(0, 50, 0)]
    [InlineData(-3, 50, 0)]
    [InlineData(1, -5, 0)]
    [InlineData(1000000, 25, 24999975)]            // داخلُ المدى: قفزةٌ صادقةٌ لا تُمَسُّ
    [InlineData(43000000, 50, int.MaxValue)]       // تجاوزَتِ المدى بسطرٍ واحدٍ
    [InlineData(int.MaxValue, 50, int.MaxValue)]   // كانَ ينعطفُ إلى سالبِ مئةٍ
    [InlineData(int.MaxValue, 100, int.MaxValue)]  // كانَ ينعطفُ إلى سالبِ مئتينِ
    [InlineData(int.MaxValue, 1000, int.MaxValue)] // كانَ ينعطفُ إلى سالبِ ألفينِ
    public static void Offset_SaturatesInsteadOfWrapping(int page, int size, int expected) =>
        Assert.Equal(expected, Paging.Offset(page, size));

    /// <summary>لا قفزةَ قبلَ الأولى: «page=1» صفرٌ من القفزاتِ مهما كانَ الحجمُ معتلاً.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(0)]
    [InlineData(-7)]
    public static void Offset_FirstPageNeverSkips(int size) =>
        Assert.Equal(0, Paging.Offset(1, size));

    private static readonly Regex InlineOffset = new(@"\.Skip\([^;]*- 1\)", RegexOptions.Compiled);

    /// <summary>
    /// حارسُ النصِّ: العطلُ لم يسكنْ دالةً بل كلَّ سطرٍ كتبَ «(page - 1) * pageSize» بيدِهِ،
    /// فألفاظُ القفزةِ محصورةٌ اليومَ في «Paging.Offset». يُقرأُ مصدرُ الخادمِ لا ذاكرتُهُ لأنَّ
    /// اختبارَ القاعدةِ يمسُّ أبواباً مختارةً، والبابُ الذي يُضافُ غداً لا يُرى إلا هُنا.
    /// القياسيُّ أرضيةٌ لا سقفٌ: بابٌ يُحذفُ يُرى، وبابٌ يُضافُ محروساً لا يُعاقَبُ.
    /// </summary>
    [Fact]
    public static void NoDoorComputesItsOwnOffset()
    {
        var root = RepositoryRoot();
        var offenders = new List<string>();
        var guarded = 0;

        foreach (var dir in new[] { "Services", "Controllers" })
        {
            foreach (var file in Directory.GetFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
            {
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var comment = lines[i].IndexOf("//", StringComparison.Ordinal);
                    var code = comment >= 0 ? lines[i].Substring(0, comment) : lines[i];
                    if (InlineOffset.IsMatch(code))
                        offenders.Add($"{Path.GetFileName(file)}:{i + 1}: {code.Trim()}");
                    guarded += Count(code, ".Skip(Paging.Offset(");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "قفزةٌ محسوبةٌ في المصدرِ خارجَ «Paging.Offset»، فالالتفافُ عائدٌ:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
        Assert.True(guarded >= 34,
            $"لم يبقَ إلا {guarded} باباً يسألُ القاعدةَ، والمرجوعُ أربعةٌ وثلاثونَ.");
    }

    private static int Count(string haystack, string needle)
    {
        var found = 0;
        var at = haystack.IndexOf(needle, StringComparison.Ordinal);
        while (at >= 0)
        {
            found++;
            at = haystack.IndexOf(needle, at + needle.Length, StringComparison.Ordinal);
        }
        return found;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
