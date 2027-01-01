using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// المتوسطُ المرجَّحُ بعملةٍ واحدةٍ (#12/٥): وعاءُ التكلفةِ رقمٌ واحدٌ بعملةِ البطاقةِ،
/// فكلُّ سطرِ شراءٍ يدخلُهُ مُترجَماً بالسعرِ الذي وُقِّعَ عليهِ لا خاماً كما كُتِبَ في
/// المستندِ. البطاقةُ قد تكونُ ليرِيَّةً والرافدُ دولارياً؛ وعندَ النقضِ العكسُ: بطاقةٌ
/// تحوَّلَتْ إلى الدولارِ بعدَ أن دُفِعَتْ فواتيرُها ليرةً تظلُّ سطورُها ليرياً — فمن طرحَ
/// منها ليرةً خاماً أفرَغَ الوعاءَ إلى السالبِ فبقيَ المتوسطُ على ما هو، والكميةُ خرجَتْ.
/// الخوارزميةُ نفسُها لم تُمَسَّ (قرارُ ق٢): ما تغيَّرَ عملةُ الرقمِ الذي يدخلُها.
/// </summary>
public class AverageCostSingleCurrencyTests
{
    private const string UsdCard = "ART-USD-AVG";
    private const string LiraCard = "ART-LIRA-AVG";

    /// <summary>سوقُ اليومِ العاشرِ قبلَ النقضِ: الليرةُ التي تُترجَمُ بتاريخِ المستندِ تُقرَأُ منهُ.</summary>
    private const decimal MarketRate = 12_800m;

    /// <summary>سوقٌ أوسعُ بَعدَ عشرةِ أيّامٍ: إن استُعمِلَ عندَ النقضِ خرجَ رقمٌ آخرُ،
    /// فهوَ الشاهدُ على أنَّ الترجمةَ بسوقِ التاريخِ لا بسوقِ اللحظةِ.</summary>
    private const decimal LaterRate = 20_000m;

    /// <summary>سعرٌ ساوَمَهُ صاحبُ الفاتورةِ لا سوقُها: اللقطةُ المجمعَةُ على السطرِ مالكةٌ.</summary>
    private const decimal SignedRate = 13_500m;

    // ==================== الوعاءُ رقمٌ واحدٌ (حالاتُ وحدةٍ بلا قاعدةٍ) ====================

    /// <summary>رافدٌ دولارٌ على بطاقةٍ ليرِيَّةٍ يدخلُ الوعاءَ ليرةً: عشرةٌ بمئةِ ألفِ
    /// ليرةٍ، وعشرةٌ بخمسةِ دولاراتٍ بسعرِ اثني عشرَ ألفاً وثمانمئةٍ — أي أربعةٌ
    /// وستونَ ألفَ ليرةٍ — فيصيرُ المتوسطُ اثنينِ وثمانينَ ألفاً. وبلا ترجمةٍ صارَ
    /// خمسينَ ألفاً واثنينِ ونصفَ ليرةٍ، أي رفّاً بكُسرِ كلفتِهِ.</summary>
    [Fact]
    public void ADollarReceiptEntersALiraPoolAsLira()
    {
        var card = new Product { CostPrice = 100_000m, Quantity = 10, PriceCurrency = null };

        AccountingService.ApplyReceiptCost(card, 10, 5m, "USD", MarketRate);

        Assert.Equal(82_000m, card.CostPrice);
    }

    /// <summary>والعكسُ سارٍ: بطاقةٌ دولاريَةٌ لا تُجمَعُ مع ليرةِ السطرِ، وإلّا صارَ
    /// متوسطُ الراوترَ اثنينِ وثلاثينَ ألفاً وعشرينَ دولاراً يقرؤُهُ الميزانُ سعرَ رفٍّ.</summary>
    [Fact]
    public void ALiraReceiptEntersADollarPoolAsDollars()
    {
        var card = new Product { CostPrice = 40m, Quantity = 10, PriceCurrency = "USD" };

        AccountingService.ApplyReceiptCost(card, 10, 64_000m, "SYP", MarketRate);

        Assert.Equal(22.5m, card.CostPrice);
    }

    /// <summary>سطرٌ بعملةِ البطاقةِ لا يسألُ سوقاً: صفرُ السعرِ يعني «لا سجلَّ لهذا
    /// اليومِ»، والمستندُ الليرِيُّ لا يحتاجُ سجلاً. ومن أوجبَ السوقَ لكلِّ سطرٍ منعَ
    /// بطاقةً تشتري بليرتِها في فجرٍ لم يُبرَجْ فيهِ سعرُهُ.</summary>
    [Fact]
    public void ASameCurrencyReceiptNeverAsksTheMarket()
    {
        var card = new Product { CostPrice = 100_000m, Quantity = 10, PriceCurrency = null };

        AccountingService.ApplyReceiptCost(card, 10, 150_000m, "SYP", 0m);

        Assert.Equal(125_000m, card.CostPrice);
    }

    /// <summary>بلا سوقٍ لا ترجمةَ، والرفضُ يسبقُ الوعاءَ: فلا يبقى المتوسطُ نصفَ
    /// مصحَّحٍ بين رقمٍ قديمٍ ورقمٍ لم يُكتَبْ. ومن قَوَّمَ الدولارَ بليرةٍ واحدةٍ أسقطَ
    /// كلفةَ رفٍّ بأسرِهِ وسكتَ الدفترُ.</summary>
    [Fact]
    public void ACrossCurrencyReceiptWithoutARateLeavesThePoolUntouched()
    {
        var card = new Product { CostPrice = 100_000m, Quantity = 10, PriceCurrency = null };

        var exception = Assert.ThrowsAny<Exception>(() =>
            AccountingService.ApplyReceiptCost(card, 10, 5m, "USD", 0m));

        OrdinalText.Has("لا سعر تحويل", exception.Message);
        Assert.Equal(100_000m, card.CostPrice);
    }

    /// <summary>النقضُ كالإثباتِ: ليرةٌ قديمَةٌ تخرجُ من وعاءٍ دولاريٍّ دولاراتٍ، فيبقى
    /// الباقي بكلفتِهِ الحقيقيةِ. وطرحُها خاماً يُنقصُ الوعاءَ تحتَ الصفرِ فترجِعُ الدالةُ
    /// بلا تغييرٍ — حركةٌ عُكِسَتْ في الرفِّ وبقيتْ في البطاقةِ.</summary>
    [Fact]
    public void ALiraRemovalFromADollarPoolIsTranslatedFirst()
    {
        var card = new Product { CostPrice = 22.5m, Quantity = 10, PriceCurrency = "USD" };

        AccountingService.ApplyRemovalCost(card, 10, 64_000m, "SYP", MarketRate);

        // ( عشرونَ × 22٫5 − عشرةٌ × 5 ) ÷ عشرةٌ = أربعونَ دولاراً، وهي كلفةُ الرافدِ الأولِ بعينِها
        Assert.Equal(40m, card.CostPrice);
    }

    /// <summary>البطاقةُ الفارغةُ تخزنُ الرافدَ مُترجَماً: أولُ رقمٍ على البطاقةِ هو ما
    /// يقرؤُهُ كلُّ تقريرٍ بعدها، فخطؤُهُ يسري في كلِّ حركةٍ لاحقةٍ.</summary>
    [Fact]
    public void AFirstBatchIsStoredTranslatedToo()
    {
        var card = new Product { CostPrice = 0m, Quantity = 0, PriceCurrency = null };

        AccountingService.ApplyReceiptCost(card, 5, 5m, "USD", MarketRate);

        Assert.Equal(64_000m, card.CostPrice);
    }

    /// <summary>حارسُ قرارِ ق٢: خوارزميةُ المتوسطِ نفسُها لم تُمَسَّ — لا فِيفُو ولا
    /// تكلفةٌ قياسيةٌ ولا تقريبٌ جديدٌ، والوسطُ يبقى وسطاً على الحدودِ القديمَةِ.</summary>
    [Fact]
    public void TheWeightedAverageItselfIsUnchanged()
    {
        Assert.Equal(30m, AccountingService.CalculateWeightedAverageCost(10, 40m, 4, 5m));
        Assert.Equal(7m, AccountingService.CalculateWeightedAverageCost(0, 0m, 5, 7m));
        Assert.Equal(2.2052m, AccountingService.CalculateWeightedAverageCost(7, 1.234567m, 1, 9m));
    }

    // ==================== المسالكُ من المستندِ إلى البطاقةِ ====================

    /// <summary>فاتورةٌ دولاريَةٌ على بطاقةٍ دولاريَةٍ: المتوسطُ دولارٌ، ولقطةُ الليرةِ
    /// على السطرِ تقفُ عندَ الدفترِ ولا تدخلُ الوعاءَ. ولو دخلَتْهُ لكانَ المتوسطُ
    /// ثمانيةَ عشرَ ألفاً وثلاثمئةً وأربعةَ عشرَ دولاراً يقرؤُهُ الميزانُ سعرَ راوترٍ.</summary>
    [MySqlFact]
    public async Task AUsdInvoiceOnADollarCardAveragesInDollars()
    {
        await using var db = await AveragePlate.CreateAsync();
        var router = await db.SeedCardAsync(UsdCard, "راوترٌ بالدولارِ", 40m, "USD");
        await db.SeedRateAsync(DateTime.Today, MarketRate);

        await using var context = db.CreateContext();
        await db.SeedShelfAsync(context, router, 10, 40m);
        var created = await db.CreatePurchases(context).Create(new CreatePurchaseInvoiceDto
        {
            SupplierName = "مورِّدُ الدولاراتِ",
            PaymentStatus = "Unpaid",
            Items = new List<PurchaseInvoiceItemDto>
            {
                new() { ProductId = router, Quantity = 4m, UnitCost = 5m }
            }
        }, userId: null);

        // ( عشرةٌ × 40 + أربعةٌ × 5 ) ÷ أربعةَ عشرَ = 30 دولاراً
        Assert.Equal(30m, await db.CardCostAsync(router));
        Assert.Equal(14m, await db.CardQuantityAsync(router));

        // والسطرُ نفسُهُ يحملُ ليرتَهُ مجمَّدةً: وعاءٌ بالدولارِ ودفترٌ بالليرةِ.
        var line = Assert.Single(created.Items);
        Assert.Equal(MarketRate, line.ExchangeRate);
        Assert.Equal(64_000m, line.PriceSyp);
    }

    /// <summary>حاجزُ الخلطِ يسبقُ الرفَّ: فاتورةٌ تجمعُ بطاقةٍ ليرِيَّةٍ وأخرى دولاريَةً
    /// تُرفَضُ، والبطاقتانِ لم تُمَسَّ رفوفُهما ولا متوسطُهما. من حسَبَ ثمَّ رَفَضَ تركَ
    /// رفّاً نَقَصَ وفاتورةً لم تُكتَبْ — دفتراً لا يطابقُ الرفَّ.</summary>
    [MySqlFact]
    public async Task AMixedCardInvoiceIsRefusedBeforeTheShelfMoves()
    {
        await using var db = await AveragePlate.CreateAsync();
        var router = await db.SeedCardAsync(UsdCard, "راوترٌ بالدولارِ", 40m, "USD");
        var lamp = await db.SeedCardAsync(LiraCard, "مصباحٌ قديمٌ بالليرةِ", 100_000m, null);
        await db.SeedRateAsync(DateTime.Today, MarketRate);

        await using var context = db.CreateContext();
        await db.SeedShelfAsync(context, router, 10, 40m);
        await db.SeedShelfAsync(context, lamp, 10, 100_000m);

        var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
            db.CreatePurchases(context).Create(new CreatePurchaseInvoiceDto
            {
                SupplierName = "مورِّدٌ يخلطُ العملتينِ",
                PaymentStatus = "Unpaid",
                Items = new List<PurchaseInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 4m, UnitCost = 5m },
                    new() { ProductId = lamp, Quantity = 2m, UnitCost = 150_000m }
                }
            }, userId: null));

        OrdinalText.Has("ليست بعملة", exception.Message);

        Assert.Equal(0, await context.PurchaseInvoices.CountAsync());
        Assert.Equal(40m, await db.CardCostAsync(router));
        Assert.Equal(10m, await db.CardQuantityAsync(router));
        Assert.Equal(100_000m, await db.CardCostAsync(lamp));
        Assert.Equal(10m, await db.CardQuantityAsync(lamp));
    }

    /// <summary>فاتورةٌ ليرِيَةٌ لُغِيَتْ بعدَ أن صارتِ البطاقةُ دولاراتٍ: الليرةُ تُطرَحُ
    /// بسوقِ تاريخِها (اثنا عشرَ ألفاً وثمانمئةٌ) لا بسوقِ النقضِ (عشرونَ ألفاً). فيبقى
    /// العشرةُ الباقيةَ على كلفةِ الرافدِ الأصليِّ: سبعةُ دولاراتٍ واثنانِ وثمانونَ
    /// سنتاً، وهي مئةُ ألفِ ليرةٍ بسعرِ ذلكَ اليومِ على فارقِ سنتٍ واحدٍ جرَّاءَ
    /// تقريبِ البطاقةِ. بلا ترجمةٍ لم يتحرَّكِ الوعاءُ ( بقيَ 9٫77 ) وخرجتِ الكميةُ؛
    /// وبسوقِ اللحظةِ صارَ الباقي 12٫04 دولارٍ — فكلُّ رقمٍ منهُ يسمي الخطأَ الذي نفاهُ.</summary>
    [MySqlFact]
    public async Task ACancelledLiraInvoiceLeavesADollarCardAtItsRealCost()
    {
        await using var db = await AveragePlate.CreateAsync();
        var issued = DateTime.Today.AddDays(-10);
        await db.SeedRateAsync(issued, MarketRate);
        await db.SeedRateAsync(DateTime.Today, LaterRate);
        var lamp = await db.SeedCardAsync(LiraCard, "مصباحٌ قديمٌ بالليرةِ", 100_000m, null);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedShelfAsync(context, lamp, 10, 100_000m);
            var invoice = await db.CreatePurchases(context).Create(new CreatePurchaseInvoiceDto
            {
                SupplierName = "مورِّدٌ ليرِيٌّ",
                PaymentStatus = "Unpaid",
                Date = issued,
                Items = new List<PurchaseInvoiceItemDto>
                {
                    new() { ProductId = lamp, Quantity = 10m, UnitCost = 150_000m }
                }
            }, userId: null);
            invoiceId = invoice.Id;
        }

        // ( عشرةٌ × 100٬000 + عشرةٌ × 150٬000 ) ÷ عشرونَ = 125٬000 ليرةً
        Assert.Equal(125_000m, await db.CardCostAsync(lamp));

        // البطاقةُ انتقلتْ إلى الدولارِ بيدِ صاحبِها: 125٬000 ÷ 12٬800 = 9٫77
        await db.FlipCardCurrencyAsync(lamp, "USD", MarketRate);
        Assert.Equal(9.77m, await db.CardCostAsync(lamp));

        await using (var context = db.CreateContext())
            Assert.True(await db.CreatePurchases(context).Delete(invoiceId, userId: null,
                reason: "نقضٌ للاختبارِ: فاتورةٌ لم تُستلَمْ بضاعتُها"));

        // ( عشرونَ × 9٫77 − عشرةٌ × 11٫72 ) ÷ عشرةٌ = 7٫82 ≈ مئةُ ألفِ ليرةٍ ÷ 12٬800 = 7٫81
        Assert.Equal(7.82m, await db.CardCostAsync(lamp));
        Assert.Equal(10m, await db.CardQuantityAsync(lamp));
    }

    /// <summary>سطرٌ دولارٌ وُقِّعَ على سعرٍ ساوَمَهُ صاحبُهُ ( ثلاثةَ عشرَ ألفاً وخمسمئةٍ )
    /// يُلغَى بسعرِهِ هو: لقطةُ السطرِ مالكتُهُ لا سوقُ ذلكَ التاريخِ. ولو استُعمِلَ
    /// السوقُ لكانَ الباقي مئةً وثلاثةً وثمانينَ ألفاً وخمسمئةٍ ليرةٍ بدلَ كلفةِ الرافدِ
    /// الأصليِّ: عشرةُ دولاراتٍ بثلاثةَ عشرَ ألفاً وخمسمئةٍ = مئةٌ وخمسةٌ وثلاثونَ ألفاً.
    /// والتوقيعُ بيدٍ تحملُ «cashboxes.rate.override» لا بيدٍ لا تُشهَدُ: السعرُ المخالِفُ
    /// للدفترِ يُقبَلُ من سلطةٍ مسمّاةٍ ويُردُّ على غيرها ٤٠٣ (القياسُ في
    /// «RateAuthorityDbTests»)، فاللقطةُ هنا شاهدةٌ على ترجمةِ النقضِ لا على بابِ التسعيرِ.</summary>
    [MySqlFact]
    public async Task ACancelledDollarInvoiceUsesTheRateItWasSignedAt()
    {
        await using var db = await AveragePlate.CreateAsync();
        var issued = DateTime.Today.AddDays(-10);
        await db.SeedRateAsync(issued, MarketRate);
        var rater = await db.SeedRateHandAsync("مُوقِّعٌ على سعرِ المُساومةِ");
        var router = await db.SeedCardAsync(UsdCard, "راوترٌ بالدولارِ", 10m, "USD");

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedShelfAsync(context, router, 10, 10m);
            var invoice = await db.CreatePurchases(context).Create(new CreatePurchaseInvoiceDto
            {
                SupplierName = "مورِّدٌ ساوَمَ على الصرفِ",
                PaymentStatus = "Unpaid",
                Date = issued,
                ExchangeRate = SignedRate,
                Items = new List<PurchaseInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 10m, UnitCost = 5m }
                }
            }, userId: rater);
            invoiceId = invoice.Id;

            var line = Assert.Single(invoice.Items);
            Assert.Equal(SignedRate, line.ExchangeRate);
        }

        // ( عشرةٌ × 10 + عشرةٌ × 5 ) ÷ عشرونَ = 7٫5 دولارٌ
        Assert.Equal(7.5m, await db.CardCostAsync(router));

        // البطاقةُ رجعتْ ليرِيَّةً بسعرِ مستندِها: 7٫5 × 13٬500 = 101٬250
        await db.FlipCardCurrencyAsync(router, "SYP", SignedRate);
        Assert.Equal(101_250m, await db.CardCostAsync(router));

        await using (var context = db.CreateContext())
            Assert.True(await db.CreatePurchases(context).Delete(invoiceId, userId: null,
                reason: "نقضٌ للاختبارِ: فاتورةٌ لم تُستلَمْ بضاعتُها"));

        // ( عشرونَ × 101٬250 − عشرةٌ × 67٬500 ) ÷ عشرةٌ = 135٬000 = الرافدُ الأصليُّ
        Assert.Equal(135_000m, await db.CardCostAsync(router));
        Assert.Equal(10m, await db.CardQuantityAsync(router));
    }

    /// <summary>لا سوقَ لتاريخِ المستندِ فلا نقضَ: البطاقةُ دولاراتٌ والفاتورةُ ليرةً،
    /// ومن اخترعَ واحداً أسقطَ كلفةَ الرفِّ بعشراتِ الأضعافِ. والرفضُ داخلَ المعاملةِ
    /// يتركُ الرفَّ والبطاقةَ والسجلَّ كما كانتْ — حركةٌ لم تُكتَبْ ومتوسطٌ لم يُمَسَّ.</summary>
    [MySqlFact]
    public async Task ACancelWithoutARateForThatDateRefusesAndRollsBack()
    {
        await using var db = await AveragePlate.CreateAsync();
        var issued = DateTime.Today.AddDays(-10);
        var lamp = await db.SeedCardAsync(LiraCard, "مصباحٌ بلا سوقٍ", 100_000m, null);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedShelfAsync(context, lamp, 10, 100_000m);
            invoiceId = (await db.CreatePurchases(context).Create(new CreatePurchaseInvoiceDto
            {
                SupplierName = "مورِّدٌ ليرِيٌّ",
                PaymentStatus = "Unpaid",
                Date = issued,
                Items = new List<PurchaseInvoiceItemDto>
                {
                    new() { ProductId = lamp, Quantity = 10m, UnitCost = 150_000m }
                }
            }, userId: null)).Id;
        }

        // البطاقةُ صارتْ دولاراتٍ، ولا سعرَ لذلكَ التاريخِ في اللوحةِ إطلاقاً.
        await db.FlipCardCurrencyAsync(lamp, "USD", MarketRate);

        await using (var context = db.CreateContext())
        {
            var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
                // السببُ مُعطىً عمداً: الحارسُ يمانعُ في المحوِ قبلَ أن تُفتحَ المعاملةُ،
                // والشاهدُ هنا علّةٌ أخرى — لا سعرَ لذلكَ التاريخِ — يجبُ أن تصلَ سالمةً.
                db.CreatePurchases(context).Delete(invoiceId, userId: null,
                    reason: "نقضٌ بلا سوقٍ لتاريخِ المستندِ"));
            OrdinalText.Has("لا سعرَ صرفٍ مسجَّل بتاريخ", exception.Message);
        }

        Assert.Equal(9.77m, await db.CardCostAsync(lamp));
        Assert.Equal(20m, await db.CardQuantityAsync(lamp));
        Assert.Equal(1, await db.CountAsync($"SELECT COUNT(*) FROM PurchaseInvoices WHERE Id = {invoiceId}"));
    }

    /// <summary>مشترياتُ الشاشةِ القديمةِ تُنقَضُ كالفاتورةِ: سجلٌّ عملةُهُ ليرةٌ على
    /// بطاقةٍ صارتْ دولاراتٍ يُطرَحُ مترجَماً بسعرِ تاريخِهِ، فتبقى البطاقةُ على كلفةِ ما
    /// بقيَ على رفِّها فعلاً.</summary>
    [MySqlFact]
    public async Task ALegacyLiraPurchaseDeletedFromADollarCardIsTranslated()
    {
        await using var db = await AveragePlate.CreateAsync();
        await db.SeedRateAsync(DateTime.Today, MarketRate);
        var lamp = await db.SeedCardAsync(LiraCard, "مصباحٌ قديمٌ بالليرةِ", 100_000m, null);

        int purchaseId;
        await using (var context = db.CreateContext())
        {
            await db.SeedShelfAsync(context, lamp, 10, 100_000m);
            purchaseId = (await db.CreateQuickPurchase(context).Create(new CreatePurchaseDto
            {
                ProductId = lamp,
                Quantity = 10,
                CostPerUnit = 150_000m,
                Supplier = "مورِّدٌ سريعٌ",
                UpdateProductCostPrice = true
            })).Id;
        }

        Assert.Equal("SYP", await db.PurchaseCurrencyAsync(purchaseId));
        Assert.Equal(125_000m, await db.CardCostAsync(lamp));

        await db.FlipCardCurrencyAsync(lamp, "USD", MarketRate);

        await using (var context = db.CreateContext())
            Assert.True(await db.CreateQuickPurchase(context).Delete(purchaseId, userId: null));

        Assert.Equal(7.82m, await db.CardCostAsync(lamp));
        Assert.Equal(10m, await db.CardQuantityAsync(lamp));
    }

    // ==================== القاعدةُ العابرةُ (صحنُ الاختبارِ) ====================

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL average-cost tests.";
        }
    }

    /// <summary>صحنٌ فيه بطاقةٌ وعملتانِ وأسعارٌ بتواريخِها: الشراءُ والرفُّ يُكتبانِ من
    /// المسلكِ الشرعيِّ وحدَهُ، وتقليبُ عملةِ البطاقةِ كتابةٌ مباشرةٌ بنتيجةِ مُحوِّلِها
    /// نفسِهِ (تحويلُ البطاقةِ مُختبَرٌ في #12/٣) — فالمرئيُّ هنا ما يفعلُهُ الوعاءُ بالرقمِ.</summary>
    private sealed class AveragePlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private bool _disposed;

        private AveragePlate(string adminConnectionString, string databaseName,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            Options = options;
            Secrets = secrets;
        }

        public DbContextOptions<AppDbContext> Options { get; }
        public SecretProtector Secrets { get; }

        public static async Task<AveragePlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_avg_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection,
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var plate = new AveragePlate(
                admin.ToString(),
                name,
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)).Options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
                await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();

                // جيوبُ المحافظِ تُطفَأُ: النقدُ وحدهُ جيبٌ، والاختيارُ التلقائي لا يتردَّدُ.
                var wallets = await context.CashBoxes
                    .Where(b => b.Code == "SHAMCASH" || b.Code == "SHAMCASH-USD").ToListAsync();
                foreach (var wallet in wallets) wallet.IsActive = false;
                await context.SaveChangesAsync();

                // الكتالوجُ موجودٌ: اليدُ التي تُوقِّعُ على سعرٍ خارجَ الدفترِ تُسمَّى برمزٍ
                // من الشاشةِ لا باستثناءٍ في الكودِ، فقياسُ السطرِ المُوقَّعِ يسألُ عن يدٍ.
                PermissionSeed.Seed(context);
                return plate;
            }
            catch
            {
                await plate.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateContext() => new(Options, Secrets);

        public BranchScopeService CreateBranches(AppDbContext context) =>
            new(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor());

        public AccountingService CreateAccounting(AppDbContext context) => new(context);

        public AuditService CreateAudit(AppDbContext context) =>
            new(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);

        public StockService CreateStock(AppDbContext context) => new(context, CreateBranches(context));

        public CashBoxService CreateCashBoxes(AppDbContext context) =>
            new(context, CreateAccounting(context), CreateBranches(context),
                NullLogger<CashBoxService>.Instance, CreateAudit(context));

        public PurchaseInvoiceService CreatePurchases(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateStock(context), CreateAccounting(context),
                NullLogger<PurchaseInvoiceService>.Instance, CreateBranches(context), CreateAudit(context),
                CostWitnessKit.For(context));

        public PurchaseService CreateQuickPurchase(AppDbContext context) =>
            new(context, CreateStock(context), CreateBranches(context), CostWitnessKit.For(context));

        public async Task<int> SeedCardAsync(string code, string name, decimal cost, string priceCurrency)
        {
            await using var context = CreateContext();
            var card = new Product
            {
                Code = code, Name = name, Unit = "قطعة",
                CostPrice = cost, SellPrice = cost * 1.3m,
                PriceCurrency = priceCurrency, Quantity = 0,
                IsActive = true, CreatedAt = DateTime.Now
            };
            context.Products.Add(card);
            await context.SaveChangesAsync();
            return card.Id;
        }

        /// <summary>سعرُ الصرفِ سطرٌ بتاريخِهِ: الفهرسُ الفريدُ (العملةُ، التاريخُ) يسمحُ
        /// بسطرٍ لكلِّ يومٍ، فسوقُ العاشرِ قبلَ النقضِ وسوقُ يومِهِ سطرانِ لا يمحُو أحدُهما الآخرَ.</summary>
        public async Task SeedRateAsync(DateTime day, decimal rate)
        {
            await using var context = CreateContext();
            context.ExchangeRates.Add(new ExchangeRate
            {
                Currency = "USD", Rate = rate, EffectiveDate = day.Date.AddHours(12),
                Source = "Manual", CreatedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
        }

        /// <summary>
        /// يدٌ تملكُ أن تُوقِّعَ على سعرٍ مخالِفٍ لسعرِ الدفترِ: «cashboxes.rate.override»
        /// منحٌ فرديٌّ في القرصِ لا واسطةُ اختبارٍ — فالسعرُ الساوَمَ عليهِ صاحبُ الفاتورةِ
        /// قرارُ سلطةٍ، واليدُ بلا رمزٍ تُرَدُّ ٤٠٣ كما تُرَدُّ في «RateAuthorityDbTests».
        /// من أزالَ الرمزَ عن هذه اليدِ انكسرَ السطرُ المُوقَّعُ في هذا الصحنِ، لا البابُ.
        /// </summary>
        public async Task<int> SeedRateHandAsync(string fullName)
        {
            await using var context = CreateContext();
            var user = new User
            {
                Username = $"rater-{Guid.NewGuid():N}".Substring(0, 24),
                Password = "x",
                FullName = fullName,
                Role = "Employee",
                Status = "Active",
                CreatedAt = DateTime.Now
            };
            context.Users.Add(user);
            await context.SaveChangesAsync();

            var permissionId = await context.Permissions
                .Where(p => p.Code == MoneyAuthority.RateOverride)
                .Select(p => p.Id).SingleAsync();
            context.UserPermissions.Add(new UserPermission
            {
                UserId = user.Id, PermissionId = permissionId, IsGranted = true
            });
            await context.SaveChangesAsync();
            return user.Id;
        }

        /// <summary>الرافدُ يدخلُ الرفَّ بحركةٍ: بطاقةٌ نُقِصَتْ بلا واردٍ ليستْ رفّاً،
        /// والنقضُ بعدَهُ لا يجدُ ما يُخرِجُهُ فيصمتُ الاختبارُ بدلَ أن يفشلَ.</summary>
        public async Task SeedShelfAsync(AppDbContext context, int productId, int quantity, decimal unitCost)
        {
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            await CreateStock(context).PostAsync(new StockPosting
            {
                Product = product,
                WarehouseId = (await CreateStock(context).GetMainWarehouseAsync()).Id,
                Direction = "In",
                Quantity = quantity,
                ReferenceType = "Opening",
                UnitCost = unitCost,
                CostCurrency = GoodsPricing.Effective(product.PriceCurrency),
                Notes = "رصيدٌ افتتاحيٌّ لصحنِ المتوسطِ"
            });
            await context.SaveChangesAsync();
        }

        /// <summary>تقليبُ عملةِ البطاقةِ كما يكتبُهُ مُحوِّلُها: رقمٌ مُترجَمٌ وعملَةٌ
        /// جديدةٌ، والحركاتُ القديمةُ لا تُمَسُّ — كلٌّ يحملُ عملتَهُ التي قُوِّمَ بها.</summary>
        public async Task FlipCardCurrencyAsync(int productId, string toCurrency, decimal liraPerDollar)
        {
            var from = await ScalarAsync($"SELECT IFNULL(PriceCurrency, 'NULL') FROM Products WHERE Id = {productId}");
            var cost = await CardCostAsync(productId);
            var converted = GoodsPricing.ConvertPrice(cost, from, toCurrency, liraPerDollar);
            await ExecuteAsync($"UPDATE Products SET PriceCurrency = '{toCurrency}', " +
                $"CostPrice = {MoneyText(converted)} WHERE Id = {productId}");
        }

        public async Task<decimal> CardCostAsync(int productId)
        {
            var raw = await ScalarAsync($"SELECT CAST(CostPrice AS CHAR) FROM Products WHERE Id = {productId}");
            return decimal.Parse(raw, CultureInfo.InvariantCulture);
        }

        /// <summary>الرفُّ يُقرَأُ كما يُكتبُ: العمودُ decimal(18,3) من بعدُ، فمن قرأَهُ
        /// صحاحاً انكسرَ عندَ أوّلِ كسرٍ — لا عندَ أوّلِ خطأٍ في المخزونِ.</summary>
        public async Task<decimal> CardQuantityAsync(int productId) =>
            decimal.Parse(await ScalarAsync($"SELECT Quantity FROM Products WHERE Id = {productId}"),
                CultureInfo.InvariantCulture);

        public async Task<string> PurchaseCurrencyAsync(int purchaseId) =>
            await ScalarAsync($"SELECT Currency FROM Purchases WHERE Id = {purchaseId}");

        public async Task<long> CountAsync(string sql) => await ScalarLongAsync(sql);

        private async Task<long> ScalarLongAsync(string sql)
        {
            var raw = await ScalarAsync(sql);
            return long.Parse(raw, CultureInfo.InvariantCulture);
        }

        private static string MoneyText(decimal value) =>
            Math.Round(value, 4).ToString("0.0000", CultureInfo.InvariantCulture);

        private async Task<string> ScalarAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            return Convert.ToString(await command.ExecuteScalarAsync());
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await ExecuteAsync(connection, sql);
        }

        private async Task<MySqlConnection> OpenAsync()
        {
            var connection = new MySqlConnection(new MySqlConnectionStringBuilder(_adminConnectionString)
            {
                Database = _databaseName
            }.ToString());
            await connection.OpenAsync();
            return connection;
        }

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await using var cleanup = new MySqlConnection(_adminConnectionString);
            await cleanup.OpenAsync();
            await ExecuteAsync(cleanup, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }
    }
}
