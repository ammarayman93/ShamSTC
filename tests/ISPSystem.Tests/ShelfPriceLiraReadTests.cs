using System;
using System.Collections.Generic;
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
/// الرفُّ لا يخزنُ ليرتَهُ. الليرةُ هنا نتيجةُ ضربٍ في سعرٍ يتغيَّرُ كلَّ صباحٍ، فلو
/// حُفِظَت على البطاقةِ لَبقِيَ رقمُ الأمسِ يُقرأُ بعدَ سعرِ اليومِ كاذباً في كلِّ تقريرٍ
/// حتى يلمسَها إنسانٌ — وهذا هو وجهُ الكسرِ في «البطاقةُ تُظهرُ دولاراً والدفترُ يحسبُ
/// ليرةً». العقودُ المقاسةُ هنا ثلاثةٌ: بطاقةٌ ليرِيَّةٌ لا يمسُّها السوقُ (ضربُها في سعرِ
/// اليومِ يُضاعِفُ ما هو ليرةٌ أصلاً)، وبطاقةٌ دولارِيَّةٌ تتبعُ سعرَ اليومِ وحدهُ بينما
/// يبقى رقمُها الدولارِيُّ كما كُتِبَ، وبطاقةٌ دولارِيَّةٌ قبلَ أولِ تسجيلِ سعرٍ تُعيدُ
/// null لا صفراً — فـ«لا رقمَ بعدَ» غيرُ «البطاقةُ بلا ثمنٍ»، والثانيَ يُقرأُ في الميزانِ.
/// ويُقاسُ على المسالكِ كلِّها (البطاقةُ، القائمةُ، المسحُ) أن تتَّفِقَ، لأنَّ شاشةً تُظهرُ
/// رقماً وأخرى تُظهرُ غيرَهُ تُعلِّمُ الموظفَ ألا يصدِّقَ أيّاً منهما.
/// </summary>
public sealed class ShelfPriceLiraReadTests
{
    private const string UsdCard = "ART-USD-SHELF";
    private const string LiraCard = "ART-LIRA-SHELF";

    /// <summary>البطاقةُ الليرِيَّةُ لا تُضربُ: لا بسعرٍ، ولا بصفرٍ، ولا بسعرٍ سلبيٍّ.</summary>
    [Fact]
    public void ALiraCardIsItsOwnNumberWhateverTheMarketDoes()
    {
        Assert.Equal(130_000.00m, GoodsPricing.ShelfPriceLira(130_000m, null, 12_800m));
        Assert.Equal(130_000.00m, GoodsPricing.ShelfPriceLira(130_000m, "SYP", 12_800m));
        // بلا سعرٍ محفوظٍ تبقى الليرةُ مقروءةً: البطاقةُ لم تحتجْ سوقاً يوماً.
        Assert.Equal(130_000.00m, GoodsPricing.ShelfPriceLira(130_000m, "SYP", 0m));
        // ولا صفرُ السوقِ يقلبُها صفراً — الضربُ ممنوعٌ لا مُعلَّقٌ.
        Assert.Equal(150_000.00m, GoodsPricing.ShelfPriceLira(150_000m, null, -1m));
    }

    /// <summary>الدولارُ يتبعُ السعرَ، ويعودُ null حين لا سعرَ: لا اختراعَ بضربٍ في واحدٍ.</summary>
    [Fact]
    public void AUsdCardFollowsTodaysRateAndStaysSilentWhenThereIsNone()
    {
        Assert.Equal(1_234_567.89m, GoodsPricing.ShelfPriceLira(100m, "USD", 12_345.6789m));
        Assert.Null(GoodsPricing.ShelfPriceLira(100m, "USD", 0m));
        Assert.Null(GoodsPricing.ShelfPriceLira(40m, "usd", -7m));
        // البطاقةُ التي تُسجَّلُ بالدولارِ حرفاً صغيراً أو زائداً تُقرأُ دولاراً كما يفعلُ
        // Effective: ولا واحدةٌ منها تُقوَّمُ ليرةً بضربٍ لا يعنيه.
        Assert.Equal(512_000.00m, GoodsPricing.ShelfPriceLira(40m, " USD ", 12_800m));
    }

    /// <summary>نصفُ القرشِ يصعدُ: تقريبُ Banker يجعلُ 92,890.625 نصفَ قرشٍ إلى 62 ويتركُ
    /// السطرَ لا يطابقُ مجموعَ الفاتورةِ في الصندوقِ.</summary>
    [Fact]
    public void HalfAPennyOnTheComputedLineRoundsUp()
    {
        Assert.Equal(92_890.63m, GoodsPricing.ShelfPriceLira(12.5m, "USD", 7_431.25m));
    }

    /// <summary>
    /// العقدُ المُقاسُ من الخدمةِ نفسها: سعرٌ مختلفٌ ⇒ ليرةٌ مختلفةٌ، ودولارٌ ثابتٌ،
    /// ولا عمودٌ على البطاقةِ يخبّئُ ما تحسبُهُ السوقُ.
    /// </summary>
    [MySqlFact]
    public async Task TheShelfPricesFromTodaysRateWithoutAskingTheCard()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await SeedAsync(db);

        await AddRateAsync(db, 12_000m, DateTime.Now.AddDays(-6));
        await AddRateAsync(db, 12_800m, DateTime.Now.AddMinutes(-30));
        // سعرٌ يومُهُ غداً لا سعرُ رفٍّ اليومَ: قراءتُهُ تُسعِّرُ البطاقةَ بسوقٍ لم يَجِئْ.
        await AddRateAsync(db, 99_000m, DateTime.Now.AddDays(1));

        var first = await ReadAsync(db);
        AssertUsd(first, 512_000.00m, 1_280_000.00m);
        AssertLira(first, 130_000m, 150_000m);

        // تسجيلٌ ثانٍ في اليومِ نفسِهِ يرفعُ الليرةَ وحدها. الطلبُ صباحاً لا يُسعَّرُ بما
        // يوازيهِ ظهراً، والبطاقةُ لا تُكتَبُ من جديدٍ حين يتغيَّرُ السوقُ.
        await AddRateAsync(db, 13_000m, DateTime.Now);
        var second = await ReadAsync(db);
        AssertUsd(second, 520_000.00m, 1_300_000.00m);
        AssertLira(second, 130_000m, 150_000m);

        // ولا لقطةُ البطاقةِ تحرَّكَتْ: الليرةُ تُقرأُ من سعرِ اليومِ لا من البطاقةِ،
        // فعمودٌ يخبّئُها يعني رقمَ أمسٍ في تقريرِ اليومِ.
        Assert.Equal("100.00", await db.ScalarAsync(
            $"SELECT SellPrice FROM Products WHERE Code = '{UsdCard}'"));
        Assert.Equal("40.00", await db.ScalarAsync(
            $"SELECT CostPrice FROM Products WHERE Code = '{UsdCard}'"));
        Assert.Equal("150000.00", await db.ScalarAsync(
            $"SELECT SellPrice FROM Products WHERE Code = '{LiraCard}'"));

        // بلا سعرٍ محفوظٍ البتَّةَ: البطاقةُ الليرِيَّةُ تُقرأُ، والدولارِيَّةُ تسكتُ.
        await db.ExecuteAsync("DELETE FROM ExchangeRates");
        var bare = await ReadAsync(db);
        Assert.Null(bare.UsdCard.CostPriceSyp);
        Assert.Null(bare.UsdCard.SellPriceSyp);
        AssertLira(bare, 130_000m, 150_000m);
        Assert.Equal(100m, bare.UsdCard.SellPrice);
    }

    /// <summary>
    /// الليرةُ حسابٌ لا عمودٌ: البطاقةُ تحملُ دولارَها وعملتَها وحدَهُما. عمودٌ مخزونٌ
    /// يصدأُ بصمتٍ حين يتغيَّرُ السوقُ ولا يلمسُهُ أحدٌ، ثمَّ يُقرأُ في الميزانِ.
    /// </summary>
    [MySqlFact]
    public async Task NoColumnOnTheCardHidesWhatTheMarketComputes()
    {
        await using var db = await RadioTestDb.CreateAsync();
        var stored = await db.QueryStringsAsync(
            "SELECT COLUMN_NAME FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Products' " +
            "AND (COLUMN_NAME LIKE '%Syp%' OR COLUMN_NAME LIKE '%Lira%')");

        // الفراغُ لا يُثبتُ شيئاً وحدَهُ: السؤالُ نفسه قد يكونُ مخطِئاً في اسمِ الجدولِ.
        // عمودُ العملةِ موجودٌ في السؤالِ نفسِهِ، فالسبرُ حيٌّ والغيابُ قرارٌ.
        Assert.Empty(stored);
        Assert.Contains("PriceCurrency", await db.QueryStringsAsync(
            "SELECT COLUMN_NAME FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Products' " +
            "AND COLUMN_NAME LIKE '%Currency%'"));
    }

    private sealed record ShelfReading(MaterialDto UsdCard, MaterialDto LiraCard,
        List<MaterialDto> List, List<MaterialDto> Scanned);

    private static void AssertUsd(ShelfReading r, decimal cost, decimal sell)
    {
        Assert.Equal(40m, r.UsdCard.CostPrice);
        Assert.Equal(100m, r.UsdCard.SellPrice);
        Assert.Equal("USD", r.UsdCard.PriceCurrency);
        Assert.Equal(cost, r.UsdCard.CostPriceSyp);
        Assert.Equal(sell, r.UsdCard.SellPriceSyp);
        AssertEqualCards(r.UsdCard, r.List.Single(x => x.Code == UsdCard));
        AssertEqualCards(r.UsdCard, r.Scanned.Single(x => x.Code == UsdCard));
    }

    private static void AssertLira(ShelfReading r, decimal cost, decimal sell)
    {
        Assert.Equal(cost, r.LiraCard.CostPrice);
        Assert.Equal(sell, r.LiraCard.SellPrice);
        Assert.Equal("SYP", r.LiraCard.PriceCurrency);
        Assert.Equal(cost, r.LiraCard.CostPriceSyp);
        Assert.Equal(sell, r.LiraCard.SellPriceSyp);
        AssertEqualCards(r.LiraCard, r.List.Single(x => x.Code == LiraCard));
        AssertEqualCards(r.LiraCard, r.Scanned.Single(x => x.Code == LiraCard));
    }

    /// <summary>المسالكُ ثلاثةٌ والرقمُ واحدٌ: شاشةُ البطاقةِ وشاشةُ القائمةِ وماسحُ
    /// الباركودِ — تختلفُ أرقامُها فيُعلَّمُ الموظفُ ألا يصدِّقَ واحدةً منها.</summary>
    private static void AssertEqualCards(MaterialDto card, MaterialDto other)
    {
        Assert.Equal(card.CostPriceSyp, other.CostPriceSyp);
        Assert.Equal(card.SellPriceSyp, other.SellPriceSyp);
        Assert.Equal(card.CostPrice, other.CostPrice);
        Assert.Equal(card.SellPrice, other.SellPrice);
        Assert.Equal(card.PriceCurrency, other.PriceCurrency);
    }

    private static async Task<ShelfReading> ReadAsync(RadioTestDb db)
    {
        await using var context = db.CreateContext();
        var materials = Materials(context);
        var ids = await context.Products
            .Where(p => p.Code == UsdCard || p.Code == LiraCard)
            .Select(p => new { p.Id, p.Code })
            .ToListAsync();
        var usd = ids.Single(x => x.Code == UsdCard).Id;
        var lira = ids.Single(x => x.Code == LiraCard).Id;

        var list = (List<MaterialDto>) await materials.GetLowStock();
        var scanned = new List<MaterialDto>
        {
            await materials.FindByScanAsync(UsdCard),
            await materials.FindByScanAsync(LiraCard)
        };
        return new ShelfReading(
            await materials.GetById(usd),
            await materials.GetById(lira),
            list,
            scanned);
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

    /// <summary>بطاقتانِ قليلَتا الرصيدِ لتظهرا في قائمةِ الناقصِ: دولاريَّةٌ موسومةٌ،
    /// وليرِيَّةٌ قديمةٌ لا عملةَ لها لأنَّ عملتَها هي غيابُ العملةِ.</summary>
    private static async Task SeedAsync(RadioTestDb db)
    {
        await using var context = db.CreateContext();
        context.Products.AddRange(new Product
        {
            Code = UsdCard, Name = "راوترٌ بالسعرِ الدولاريِّ", Unit = "قطعة",
            CostPrice = 40m, SellPrice = 100m, PriceCurrency = "USD",
            Quantity = 1, MinStockAlert = 5, IsActive = true, CreatedAt = DateTime.Now
        }, new Product
        {
            Code = LiraCard, Name = "بطاقةٌ ليرِيَّةٌ قديمة", Unit = "قطعة",
            CostPrice = 130_000m, SellPrice = 150_000m, PriceCurrency = null,
            Quantity = 2, MinStockAlert = 5, IsActive = true, CreatedAt = DateTime.Now
        });
        await context.SaveChangesAsync();
    }

    private static MaterialService Materials(AppDbContext context) =>
        new(context,
            new StockService(context, new BranchScopeService(context,
                new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor())),
            new BranchScopeService(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor()),
            CostWitnessKit.For(context));

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL shelf-price tests.";
        }
    }
}
