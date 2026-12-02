using ISPSystem.Helpers;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// قاعدةُ التقريبِ النقديةِ مرةً واحدة: نصفُ القرشِ يعلو ولا يهبط إلى الزوجِ الأقرب.
/// التقريبُ المصرفي لا يترك خطأً نظرياً — الضربَ بسعرٍ غيرِ زوجي يُنشئ أنصافَ قروشٍ
/// كلَّ يوم، فتقريبُها إلى الأسفل يخصم من ليرةِ الدفاتر قرشاً هنا وقرشاً هناك، ويظهر
/// الفرقُ حين لا يصدّق أحدٌ رصيدَ الصندوق.
/// </summary>
public class CurrencyRoundingTests
{
    /// <summary>سعرٌ فرديُّ آخرِ الخانة: نصفُ القرشِ يولدُ من ضربه في أيِّ مبلغٍ فردي.</summary>
    private const decimal OddRate = 14000.05m;

    [Fact]
    public void HalfPenny_GoesUp_NotToTheNearestEven()
    {
        Assert.Equal(2.67m, InvoiceCurrency.Round(2.665m));
        // هذا بالضبط ما كان يفعله Math.Round: نصَفُ القروشِ تذهب إلى الأسفل نصفَ الوقت.
        Assert.Equal(2.66m, System.Math.Round(2.665m, 2));
    }

    [Fact]
    public void ForeignGoodsPrice_LiraValueIsHalfUp_NotBankers()
    {
        // نصفُ دولارٍ بسعرٍ فرديٍّ = 7000.025 ليرة: الليرةُ تُقرَّر مرةً واحدةً وتعلو.
        Assert.Equal(7000.03m, GoodsPricing.ToBase(0.5m, "USD", OddRate));
        Assert.Equal(7000.02m, System.Math.Round(0.5m * OddRate, 2));

        // طبقةُ التسويةُ الموحّدة تقول الرقمَ نفسَه: لا مسارٌ يعلو ومسارٌ يهبط.
        Assert.Equal(7000.03m, CurrencyConverter.ToBase(0.5m, "USD", OddRate).BaseAmount);
    }

    [Fact]
    public void PriceCurrencyChange_RoundTrips_WithoutLosingThePenny()
    {
        // ليرةٌ إلى دولارٍ ثم إليه: القسمةُ على السعرِ لا تسرقُ قرشاً بتقريبٍ إلى الأسفل.
        var lira = GoodsPricing.ConvertPrice(0.5m, "USD", "SYP", OddRate);
        Assert.Equal(7000.03m, lira);
        Assert.Equal(0.5m, GoodsPricing.ConvertPrice(lira, "SYP", "USD", OddRate));
    }

    [Fact]
    public void SalaryConversion_UsesTheSameRulingAsGoods()
    {
        Assert.Equal(799950m, SalaryPricing.Convert(53.33m, "USD", "SYP", 15000m));
        Assert.Equal(53.33m, SalaryPricing.Convert(799950m, "SYP", "USD", 15000m));
        Assert.Equal(7000.03m, SalaryPricing.Convert(0.5m, "USD", "SYP", OddRate));
    }

    [Fact]
    public void LiraAmounts_PassThroughUnchanged()
    {
        // الليرةُ لا تُضرب ولا تُقوَّم: سعرُها واحدٌ بحكم التعريف، وتقريبُها مرّةً
        // زائدةٌ يعني أن رقمَ المُدخِل لا يخرجَ من الشاشة كما دخل.
        Assert.Equal(130000m, GoodsPricing.ToBase(130_000.004m, "SYP", OddRate));
        var money = CurrencyConverter.ToBase(250_000m, "SYP", 1m);
        Assert.Equal(250_000m, money.BaseAmount);
        Assert.Equal(1m, money.Rate);
        Assert.False(money.IsForeign);
    }
}
