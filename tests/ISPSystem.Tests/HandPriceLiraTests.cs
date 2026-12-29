using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// اليدُ تكتبُ الليرةَ، والبطاقةُ لا تحملُ إلا دولارَها. الفرقُ بينَ رقمَينِ على رفٍّ واحدٍ
/// أنَّ أحدهما قد كَتَبَهُ إنسانٌ يقصدُ ليرةَ الشارعِ والآخرَ ضربٌ جارٍ في سعرِ الصباحِ:
/// لو خُزِّنَ الرقمُ الليرِيُّ لَبقِيَ يتيمًا فوقَ سعرِ صرفٍ تالٍ، وقرأَ الميزَانُ ثمنًا لم
/// يوقِّعْهُ أحدٌ منذُ شهورٍ (قرارُ ق١ = أ). العقودُ المقيسةُ هنا أربعٌ: يدٌ ليريّةٌ واحدةٌ
/// تتركُ عددًا واحدًا مخزونًا ووسمًا واحدًا مرفوعًا، ولا طلبٍ يكتبُ الدولارَ والليرةَ للحقلِ
/// نفسِه، ولا تغييرَ عملةٍ مع يدٍ ليريّةٍ في الطلبِ نفسِه، ووسمٌ يتقاعدُ حين تُعيدُ شاشةٌ
/// أخرى تسعيرَ البطاقةِ بالدولارِ — فالوسمُ خبرٌ عن أصلِ العددِ لا زينةٌ على الشاشةِ.
/// </summary>
public sealed class HandPriceLiraTests
{
    private const string UsdCard = "ART-USD-HAND";
    private const string LiraCard = "ART-LIRA-HAND";

    /// <summary>ليرةٌ لكلِ دولارٍ تُكتبُ في كلِّ اختبارٍ: سوقٌ معروفٌ لا سعرُ يومٍ مجهولٍ.</summary>
    private const decimal Rate = 12_800m;

    /// <summary>
    /// اليدُ الليريّةُ تُخزِّنُ دولارًا لا ليرةً، والدولارُ لا يوازيها حرفيًّا لأنَّهُ يُقرَّبُ
    /// إلى قرشينِ: 130٬000 ⇒ 10.16 ⇒ تُقرأُ 130٬048. الفرقُ أربعةٌ وأربعونَ ليرةً هو ثمنُ
    /// عدمِ تخزينِ الليرةِ، والوسمُ هو ما يُخبِرُ المُشغِّلَ أنَّهُ دفعَهُ.
    /// </summary>
    [Fact]
    public void ALiraHandOnADollarCardBecomesOneDollar()
    {
        Assert.Equal(10.16m, GoodsPricing.PriceFromLira(130_000m, "USD", Rate));
        Assert.Equal(130_048.00m, GoodsPricing.ShelfPriceLira(10.16m, "USD", Rate));
        // سعرٌ صحيحٌ بلا كسرٍ يمرُّ بلا خسارةٍ: التقريبُ لا يختَرِعُ حين لا حاجةَ لهُ.
        Assert.Equal(100m, GoodsPricing.PriceFromLira(1_280_000m, "USD", Rate));
    }

    /// <summary>البطاقةُ الليرِيَّةُ لا تُحوَّلُ: رقمُها هو رقمُها، وسوقُها لا يُسألُ ولا
    /// يُفهَمُ مِنْهُ شيءٌ — ضربُها في سعرِ اليومِ يُضاعِفُ ما هو ليرةٌ أصلاً.</summary>
    [Fact]
    public void ALiraHandOnALiraCardNeedsNoMarket()
    {
        Assert.Equal(130_000.00m, GoodsPricing.PriceFromLira(130_000m, null, 0m));
        Assert.Equal(150_000.00m, GoodsPricing.PriceFromLira(150_000m, "SYP", Rate));
        // ولا نصفُ قرشٍ يُبقي كسرًا في عملةٍ لا كسرَ لَهَا في العرفِ: التقريبُ كسعرِ الرفِ.
        Assert.Equal(130_000.40m, GoodsPricing.PriceFromLira(130_000.404m, "SYP", Rate));
    }

    /// <summary>بلا سوقٍ لا تُترجَمُ الليرةُ: بطاقةٌ دولاريّةٌ تُخبَّأُ فيها ليرةٌ بسعرٍ
    /// مخزونٍ من يومٍ آخرَ قرأتْهُ الشاشةُ اليومَ رقمًا لم تكتبْهُ.</summary>
    [Fact]
    public void ADollarCardRefusesALiraHandWithoutAMarket()
    {
        var missing = Assert.Throws<Exception>(() => GoodsPricing.PriceFromLira(130_000m, "USD", 0m));
        Assert.Contains("لا سعرَ صرفٍ", missing.Message);
        // السعرُ السالبُ خطأُ إدخالٍ لا خصمٌ: نفسُ الحاجزِ يردُّهُ، فلا تُقلبِ البطاقةُ مدينةً.
        Assert.Throws<Exception>(() => GoodsPricing.PriceFromLira(130_000m, "USD", -12_800m));
    }

    /// <summary>
    /// العقدُ من الخدمةِ إلى القرصِ: يدٌ ليريّةٌ واحدةٌ تكتبُ عددًا واحدًا وترفعُ وسمًا واحدًا،
    /// ثم يتغيَّرُ السوقُ فتتحركُ الليرةُ وحدَها — لا رقمَ ليرِيَّ يتيمًا ولا دولارٌ يُعادُ
    /// تقييمُهُ في العمودِ.
    /// </summary>
    [MySqlFact]
    public async Task OneLiraHandLeavesOneNumberAndAHandTag()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await SeedAsync(db);
        await AddRateAsync(db, Rate, DateTime.Now.Date.AddHours(9));
        var id = await CardIdAsync(db, UsdCard);

        await using (var context = db.CreateContext())
        {
            var saved = await Materials(context).Update(id, new UpdateMaterialDto
            {
                Name = "راوترٌ بيدٍ ليريّةٍ",
                SellPriceSyp = 130_000m
            });

            Assert.Equal(10.16m, saved.SellPrice);
            Assert.Equal(130_048.00m, saved.SellPriceSyp);
            Assert.True(saved.PriceManualOverride);
            // التكلفةُ لم تُرسَلْ في الطلبِ: يدٌ على البيعِ لا تمسُّ الشراءَ.
            Assert.Equal(40m, saved.CostPrice);
            Assert.Equal(512_000.00m, saved.CostPriceSyp);
        }

        // القرصُ لا يحملُ إلا دولارًا ووسمًا: لا عمودَ ليرةٍ ولا ليرةٌ في خانةِ الدولارِ.
        Assert.Equal("10.16", await StoredAsync(db, "CAST(SellPrice AS CHAR)"));
        Assert.Equal("40.00", await StoredAsync(db, "CAST(CostPrice AS CHAR)"));
        Assert.Equal("1", await StoredAsync(db, "CAST(PriceManualOverride AS SIGNED)"));

        // السوقُ يتغيَّرُ بسجلٍّ ثانٍ في اليومِ نفسِهِ: لا «الآنَ + ثلاثُ ساعاتٍ»، لأنَّ
        // الرفَّ لا يقرأُ إلا ما EffectiveDate < نهايةِ اليومِ — فذلكَ السجلُّ يختفي عنهُ
        // بعدَ التاسعةِ مساءً وتبقى الليرةُ على سعرِ الصباحِ. بوابةٌ تنجحُ ظهراً وتفشلُ
        // ليلاً ليست بوابةً، بل ساعةُ حائطٍ تتنكَّرُ في عقدٍ.
        await AddRateAsync(db, 13_000m, DateTime.Now.Date.AddHours(23));
        await using (var context = db.CreateContext())
        {
            var after = await Materials(context).GetById(id);
            Assert.Equal(10.16m, after.SellPrice);
            Assert.Equal(132_080.00m, after.SellPriceSyp);
            Assert.True(after.PriceManualOverride);
        }
        Assert.Equal("10.16", await StoredAsync(db, "CAST(SellPrice AS CHAR)"));
    }

    /// <summary>رقمٌ واحدٌ لكلِّ حقلٍ: الطلبُ الذي يحملُ الدولارَ والليرةَ للسعرِ نفسِهِ
    /// يُرفَضُ، والبطاقةُ تبقى كما كانتْ — لا نصفُ طلبٍ يكتبُ ما بقيَ منهُ نصفًا.</summary>
    [MySqlFact]
    public async Task TwoNumbersForOneFieldNeverReachTheCard()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await SeedAsync(db);
        await AddRateAsync(db, Rate, DateTime.Now);
        var id = await CardIdAsync(db, UsdCard);

        await using var context = db.CreateContext();
        var service = Materials(context);

        var sell = await Record.ExceptionAsync(async () => await service.Update(id, new UpdateMaterialDto
        {
            Name = "راوترٌ برقمَينِ",
            SellPrice = 45m,
            SellPriceSyp = 130_000m
        }));
        Assert.Contains("طلبٍ واحدٍ", sell.Message);

        var cost = await Record.ExceptionAsync(async () => await service.Update(id, new UpdateMaterialDto
        {
            Name = "راوترٌ برقمَينِ",
            CostPrice = 9m,
            CostPriceSyp = 130_000m
        }));
        Assert.Contains("طلبٍ واحدٍ", cost.Message);

        // ولا أثرَ للطلبِ المردودِ: الحقلانِ كما وُضِعَا وقتَ البذرِ، والوسمُ لم تلمسْهُ يدٌ.
        Assert.Equal("100.00", await StoredAsync(db, "CAST(SellPrice AS CHAR)"));
        Assert.Equal("40.00", await StoredAsync(db, "CAST(CostPrice AS CHAR)"));
        Assert.Equal("NULL", await StoredAsync(db, "IFNULL(CAST(PriceManualOverride AS SIGNED), 'NULL')"));
    }

    /// <summary>حقلانِ وطريقتانِ لا تتضادَّانِ: تكلفةٌ بالدولارِ ويدٌ ليريّةٌ على البيعِ
    /// طلبٌ سليمٌ، لأنَّ كلَّ حقلٍ لا يحملُ إلا رقمًا واحدًا.</summary>
    [MySqlFact]
    public async Task TwoFieldsMayTakeTwoDifferentHands()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await SeedAsync(db);
        await AddRateAsync(db, Rate, DateTime.Now);
        var id = await CardIdAsync(db, UsdCard);

        await using var context = db.CreateContext();
        var saved = await Materials(context).Update(id, new UpdateMaterialDto
        {
            Name = "راوترٌ بسعريَن",
            CostPrice = 50m,
            SellPriceSyp = 130_000m
        });

        Assert.Equal(50m, saved.CostPrice);
        Assert.Equal(10.16m, saved.SellPrice);
        Assert.Equal("1", await StoredAsync(db, "CAST(PriceManualOverride AS SIGNED)"));
    }

    /// <summary>اليدُ الدولاريّةُ تُحيلُ الوسمَ: الرقمُ صارَ مكتوبًا لا محسوبًا من ليرةِ
    /// أحَدٍ، فلو بقيَ الوسمُ لقرأتِ الشاشةُ «سعرًا يدويًّا» كَذَبَتْ على صاحبِها مرتينِ.</summary>
    [MySqlFact]
    public async Task ADollarRewriteRetiresTheHandTag()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await SeedAsync(db);
        await AddRateAsync(db, Rate, DateTime.Now);
        var id = await CardIdAsync(db, UsdCard);

        await using (var context = db.CreateContext())
            await Materials(context).Update(id, new UpdateMaterialDto
            {
                Name = "راوترٌ بيدٍ ليريّةٍ",
                SellPriceSyp = 130_000m
            });
        Assert.Equal("1", await StoredAsync(db, "CAST(PriceManualOverride AS SIGNED)"));

        await using (var context = db.CreateContext())
        {
            var back = await Materials(context).Update(id, new UpdateMaterialDto
            {
                Name = "راوترٌ بيدٍ ليريّةٍ",
                SellPrice = 45m
            });
            Assert.Equal(45m, back.SellPrice);
            Assert.False(back.PriceManualOverride);
            Assert.Equal(576_000.00m, back.SellPriceSyp);
        }
        Assert.Equal("0", await StoredAsync(db, "CAST(PriceManualOverride AS SIGNED)"));
    }

    /// <summary>تغييرُ العملةِ تحويلٌ لرقمٍ موقَّعٍ، واليدُ الليريّةُ طلبُ قراءةٍ بسعرِ
    /// اليومِ: اجتماعُهما في طلبٍ واحدٍ يسألُ البطاقةَ أن تُحوِّلَ عددًا ثم ترميَهُ.</summary>
    [MySqlFact]
    public async Task ACurrencyChangeAndALiraHandDoNotShareOneRequest()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await SeedAsync(db);
        await AddRateAsync(db, Rate, DateTime.Now);
        var id = await CardIdAsync(db, UsdCard);

        await using var context = db.CreateContext();
        var error = await Record.ExceptionAsync(async () => await Materials(context).Update(id,
            new UpdateMaterialDto
            {
                Name = "راوترٌ بتحوّلٍ ويدٍ",
                PriceCurrency = "SYP",
                PricesRewritten = true,
                CostPrice = 40m,
                SellPriceSyp = 130_000m
            }));

        Assert.Contains("عملةُ البطاقةِ", error.Message);
        Assert.Equal("100.00", await StoredAsync(db, "CAST(SellPrice AS CHAR)"));
        Assert.Equal("USD", await StoredAsync(db, "PriceCurrency"));
        Assert.Equal("NULL", await StoredAsync(db, "IFNULL(CAST(PriceManualOverride AS SIGNED), 'NULL')"));
    }

    /// <summary>
    /// الشاشةُ القديمةُ (/products) تكتبُ في البطاقةِ نفسِها: إعادةُ إرسالِ الرقمِ كما هو لا
    /// تَمسُّ الوسمَ، وعددٌ جديدٌ يُميتُهُ. وإلا صارَ لكلِّ شاشةٍ روايةٌ عن أصلِ العددِ.
    /// </summary>
    [MySqlFact]
    public async Task TheOldProductsScreenKeepsTheHandOnlyWhileTheNumberStands()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await SeedAsync(db);
        await AddRateAsync(db, Rate, DateTime.Now);
        var id = await CardIdAsync(db, UsdCard);

        await using (var context = db.CreateContext())
            await Materials(context).Update(id, new UpdateMaterialDto
            {
                Name = "راوترٌ بيدٍ ليريّةٍ",
                SellPriceSyp = 130_000m
            });

        await using (var context = db.CreateContext())
        {
            // البطاقةُ تُقرأُ من /products بعدَ اليدِ: 10.16 دولارًا و130٬048 ليرةً.
            var read = await context.Products.SingleAsync(p => p.Id == id);
            Assert.Equal(10.16m, read.SellPrice);
            Assert.True(read.PriceManualOverride);

            // حفظٌ لا يُغيِّرُ سعرًا (تعديلُ وصفٍ فقط) يبقي خبرَ اليدِ كما هو.
            await Products(context).Update(id, new UpdateProductDto
            {
                Name = read.Name,
                CostPrice = read.CostPrice,
                SellPrice = read.SellPrice,
                Description = "وُصفَ من الشاشةِ القديمةِ"
            });
        }
        Assert.Equal("1", await StoredAsync(db, "CAST(PriceManualOverride AS SIGNED)"));

        await using (var context = db.CreateContext())
        {
            // عددٌ جديدٌ من الشاشةِ القديمةِ: اليدُ الليريّةُ لم تعدْ أصلَ الرقمِ.
            await Products(context).Update(id, new UpdateProductDto
            {
                Name = "راوترٌ أعيدَ تسعيرُهُ",
                CostPrice = 40m,
                SellPrice = 77m
            });
        }
        Assert.Equal("0", await StoredAsync(db, "CAST(PriceManualOverride AS SIGNED)"));
        Assert.Equal("77.00", await StoredAsync(db, "CAST(SellPrice AS CHAR)"));
    }

    /// <summary>البطاقةُ الليرِيَّةُ القديمةُ تُقبلُ يدًا ليريّةً بلا سوقٍ ولا وسمٍ: لا شيءَ
    /// يُحاسَبُ فيها حتى تُوسَمَ يدٌ كتبَتْهُ.</summary>
    [MySqlFact]
    public async Task ALiraCardTakesTheHandAsItsOwnNumber()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await SeedAsync(db);
        var id = await CardIdAsync(db, LiraCard);

        await using (var context = db.CreateContext())
        {
            var saved = await Materials(context).Update(id, new UpdateMaterialDto
            {
                Name = "بطاقةٌ ليرِيَّةٌ بيدٍ",
                SellPriceSyp = 165_000m
            });
            Assert.Equal(165_000m, saved.SellPrice);
            Assert.Equal(165_000.00m, saved.SellPriceSyp);
            Assert.False(saved.PriceManualOverride);
        }
        // لا سعرَ صرفٍ في القاعدةِ أصلًا: الطلبُ لم يسألْهُ لأنَّ البطاقةَ لا تُحوَّل.
        Assert.Equal("165000.00", await StoredAsync(db, LiraCard, "CAST(SellPrice AS CHAR)"));
        Assert.Equal("0", await StoredAsync(db, LiraCard, "CAST(PriceManualOverride AS SIGNED)"));
    }

    private static async Task SeedAsync(RadioTestDb db)
    {
        await using var context = db.CreateContext();
        context.Products.AddRange(new Product
        {
            Code = UsdCard, Name = "راوترٌ باليدِ الليريّةِ", Unit = "قطعة",
            CostPrice = 40m, SellPrice = 100m, PriceCurrency = "USD",
            Quantity = 3, MinStockAlert = 5, IsActive = true, CreatedAt = DateTime.Now
        }, new Product
        {
            Code = LiraCard, Name = "بطاقةٌ ليرِيَّةٌ قديمة", Unit = "قطعة",
            CostPrice = 130_000m, SellPrice = 150_000m, PriceCurrency = null,
            Quantity = 2, MinStockAlert = 5, IsActive = true, CreatedAt = DateTime.Now
        });
        await context.SaveChangesAsync();
    }

    private static async Task AddRateAsync(RadioTestDb db, decimal rate, DateTime effective)
    {
        await using var context = db.CreateContext();
        context.ExchangeRates.Add(new ExchangeRate
        {
            Currency = "USD", Rate = rate, EffectiveDate = effective, Source = "Manual"
        });
        await context.SaveChangesAsync();
    }

    private static async Task<int> CardIdAsync(RadioTestDb db, string code)
    {
        await using var context = db.CreateContext();
        return await context.Products.Where(p => p.Code == code).Select(p => p.Id).SingleAsync();
    }

    private static Task<string> StoredAsync(RadioTestDb db, string expression) =>
        StoredAsync(db, UsdCard, expression);

    private static Task<string> StoredAsync(RadioTestDb db, string code, string expression) =>
        db.ScalarAsync($"SELECT {expression} FROM Products WHERE Code = '{code}'");

    private static MaterialService Materials(AppDbContext context) =>
        new(context,
            new StockService(context, new BranchScopeService(context,
                new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor())),
            new BranchScopeService(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor()),
            CostWitnessKit.For(context));

    private static ProductService Products(AppDbContext context) =>
        new(context,
            new StockService(context, new BranchScopeService(context,
                new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor())),
            CostWitnessKit.For(context));

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL hand-price tests.";
        }
    }
}
