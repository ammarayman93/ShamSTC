using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// قواعدُ اليقينِ خالصَةٌ بلا قاعدةٍ بياناتٍ: من أخطَأَ هنا أخطَأَ في كلِّ بابٍ يكتبُ
/// ثمنًا، لأنَّ الأبوابَ كلَّها تمرُّ بسطرٍ واحدٍ من الشيفرةِ. القياسُ على الرقمِ لا على
/// الشاشةِ: «تقديريٌّ» لا يرقى إلى «مؤكَّدٍ» بمرورِ الطلبِ، ومتوسِّطٌ يمزجُ وعاءً مجهولًا
/// بفاتورةٍ يبقى وعاءً فيه مجهولٌ.
/// </summary>
public class CostConfidenceRuleTests
{
    [Theory]
    [InlineData(null, CostConfidence.Unknown)]
    [InlineData("", CostConfidence.Unknown)]
    [InlineData("   ", CostConfidence.Unknown)]
    [InlineData("Confirmed", CostConfidence.Confirmed)]
    [InlineData("Estimated", CostConfidence.Estimated)]
    [InlineData("Unknown", CostConfidence.Unknown)]
    [InlineData("مؤكدة", CostConfidence.Unknown)]
    public void UnsetLabelReadsAsIgnoranceNotAsCertainty(string stored, string expected)
        => Assert.Equal(expected, CostConfidence.Read(stored));

    [Theory]
    [InlineData(CostConfidence.Confirmed, CostConfidence.Estimated, CostConfidence.Estimated)]
    [InlineData(CostConfidence.Estimated, CostConfidence.Confirmed, CostConfidence.Estimated)]
    [InlineData(CostConfidence.Confirmed, CostConfidence.Unknown, CostConfidence.Unknown)]
    [InlineData(null, CostConfidence.Confirmed, CostConfidence.Unknown)]
    [InlineData(CostConfidence.Unknown, CostConfidence.Unknown, CostConfidence.Unknown)]
    public void TheWeakestWitnessRulesThePool(string a, string b, string expected)
        => Assert.Equal(expected, CostConfidence.Weakest(a, b));

    /// <summary>المتوسِّطُ المرجَّحُ رقمٌ مخلوطٌ: وعاءٌ فيه مجهولٌ لا يصيرُ مؤكدًا لأنَّ
    /// سطرَ الفاتورةِ دخلَهُ. أمّا اليدُ والعددُ وملفُّ الاستيرادِ فيأخذانِ يقينَ كاتبِهِما.</summary>
    [Theory]
    [InlineData(CostConfidence.Unknown, CostConfidence.Confirmed, CostWriteBasis.Averaged, CostConfidence.Unknown)]
    [InlineData(CostConfidence.Estimated, CostConfidence.Confirmed, CostWriteBasis.Averaged, CostConfidence.Estimated)]
    [InlineData(CostConfidence.Confirmed, CostConfidence.Confirmed, CostWriteBasis.Averaged, CostConfidence.Confirmed)]
    [InlineData(CostConfidence.Unknown, CostConfidence.Confirmed, CostWriteBasis.Direct, CostConfidence.Confirmed)]
    [InlineData(CostConfidence.Unknown, CostConfidence.Confirmed, CostWriteBasis.TookNewPool, CostConfidence.Confirmed)]
    public void MixingTakesTheWeakerOfTheTwo(string prior, string incoming, CostWriteBasis basis, string expected)
        => Assert.Equal(expected, CostConfidence.Settle(prior, incoming, basis));

    /// <summary>بابٌ رُفِصَ قبلَ أنْ يكتبَ لا يتركُ وسمًا: لو تبدَّلَ اليقينُ معَ رفضِ الرقمِ
    /// لقَرَأَتِ البطاقةُ يقينًا لم يحدثْ، وهوَ كذبٌ في السجلِّ لا فرقَ بينَهُ وبينَ كذبٍ في التقريرِ.</summary>
    [Fact]
    public void ARejectedWriteLeavesTheLabelUntouched()
    {
        Assert.Equal(CostConfidence.Confirmed,
            CostConfidence.Settle(CostConfidence.Confirmed, CostConfidence.Unknown, CostWriteBasis.Rejected));
        Assert.Equal(CostConfidence.Unknown,
            CostConfidence.Settle(CostConfidence.Unknown, CostConfidence.Confirmed, CostWriteBasis.Rejected));
    }

    /// <summary>الفراغُ لا يمرُّ شاهدًا: رقمُ الفاتورةِ قبلَ اسمِ المورّدِ، ومن لا اسمَ لورقتِهِ
    /// لا شاهدَ لرقمِهِ — ولا تُختَرَعُ تسميةٌ من فراغٍ ليعبرَ الحاجزُ.</summary>
    [Theory]
    [InlineData(null, null, null)]
    [InlineData("  ", "", null)]
    [InlineData(null, "موردُ القرطاسية", "موردُ القرطاسية")]
    [InlineData(" INV-77 ", "مورد", "INV-77")]
    [InlineData("", "  ", null)]
    public void TheFirstNamedDocumentWins(string invoice, string supplier, string expected)
        => Assert.Equal(expected, CostProvenanceService.FirstNonBlank(invoice, supplier));

    [Fact]
    public void EveryDoorIsNamedAndNoDoorIsFreeText()
        => Assert.Equal(new[] { "Purchase", "Manual", "CountSheet", "Import", "Reversal" },
            CostProvenanceService.Sources);

    /// <summary>البابُ الذي يقرؤُهُ المُدقِّقُ عربيًّا: «Import» في تقريرِ الميزانِ جملةٌ
    /// لا تُفهَمُ، والوسمُ الذي لا يُقرَأُ لا يمنعُ شيئًا.</summary>
    [Theory]
    [InlineData("Purchase", "فاتورةِ شراءٍ")]
    [InlineData("Manual", "يدِ موظفٍ")]
    [InlineData("CountSheet", "ورقةِ جردٍ")]
    [InlineData("Import", "ملفِ استيرادٍ")]
    [InlineData("Reversal", "عكسِ مستندٍ")]
    [InlineData("Whatever", "Whatever")]
    public void SourcesAreTranslatedForTheHumanReadingThem(string source, string expected)
        => Assert.Equal(expected, CostProvenanceService.ArabicSource(source));

    /// <summary>وسمُ الليرةِ على بطاقةٍ لا عملةَ لها: الرقمُ بعملةِ البطاقةِ، والشاهدُ لا
    /// يُختَرَعُ لبطاقةٍ لم تُسألْ قطُّ — فراغُ العمودِ يقينٌ مجهولٌ لا يقينٌ مكتومٌ.</summary>
    [Fact]
    public void ACardThatWasNeverAskedHasNoWitness()
    {
        var card = new Product { Code = "ART-RULE-1", Name = "بطاقةٌ قديمةٌ", CostPrice = 0m };
        Assert.Null(card.CostConfidence);
        Assert.Null(card.CostBasis);
        Assert.Equal(CostConfidence.Unknown, CostConfidence.Read(card.CostConfidence));
        Assert.Equal(InvoiceCurrency.Base, GoodsPricing.Effective(card.PriceCurrency));
    }
}
