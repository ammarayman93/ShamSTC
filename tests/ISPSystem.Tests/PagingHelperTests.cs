using ISPSystem.Helpers;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// قاعدةُ حجمِ الصفحةِ في بابٍ واحدٍ لا في ثمانيةَ عشرَ ملفّاً: الرقمُ الذي لا يُقرأُ صفحةً
/// يعودُ إلى افتراضيِّ الدالةِ، والرقمُ الذي يُقرأُ صفحةً يمرُّ كما طُلبَ بالضبطِ. الاختبارُ
/// هنا يثبِتُ القاعدةَ وحدَها — أمّا أنَّ الأبوابَ تسألُها فعلياً فذلكَ في
/// «PagingCeilingDbTests» على صفيحةِ القاعدةِ المعزولةِ، لأنَّ حارسَ النصِّ يثبِتُ سطراً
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
}
