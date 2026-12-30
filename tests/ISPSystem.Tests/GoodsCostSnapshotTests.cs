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
/// تكلفةُ البضاعةِ المباعةِ تُجمَّدُ على السطرِ يومَ يخرجُ من الرفِّ، ولا تُقرَأُ من البطاقةِ
/// حينَ يحتاجُها أحدٌ (#12/٤).
///
/// الدفترُ كانَ يسألُ البطاقةَ الحيّةَ في لحظةِ الترحيلِ: قيدُ 5101 يُحسَبُ ممّا هوَ مكتوبٌ
/// اليومَ على بطاقةِ المادةِ، لا ممّا خرجَ في هذا السطرِ. ومنَ المُحالِ أنْ يكونَ ذلكَ صحيحاً
/// مرتينِ — فبطاقةٌ يُعادُ تسعيرُها صباحَ الغدِ تُبدِّلُ ربحَ عامٍ مضى، وحذفُ فاتورةٍ قديمةٍ
/// يوسِمُ العودَ إلى الرفِّ بثمنٍ لم تعرفْهُ البطاقةُ يومَ بِيعَت، فيقرَأُ سجلُّ الحركاتِ
/// رقماً لم يَرَهُ أحدٌ. والسطرُ الذي تُرِكَ بلا ثمنِ شراءٍ يُرحَّلُ صِفراً،
/// فينقصُ 5101 ويعلو ربحٌ لا شاهدَ لهُ — وهذا بعينِهِ ما منعَ اعتمادَ أرباحِ 2026.
///
/// فلَقطةُ السطرِ (UnitCostSyp) هيَ الشاهدُ: تُكتَبُ مرّةً معَ سعرِ البيعِ لا بعدَهُ،
/// ويُسأَلُ القيدُ عندَ الحذفِ والإلغاءُ عندَ العكسِ، والغيابُ يُعلَنُ (Unpriced) ولا
/// يُمَّلُ رقماً. والحارسُ الأخيرُ هوَ ما لا يُرى من الشاشةِ: فاتورةٌ نجحتْ وقيدُها لم
/// يُرحَّلْ مالٌ خرجَ من الرفِّ بلا دفترٍ، فلا تُترَكْ «ناجحةً» بل تُوسَمُ وتُشهَدُ.
/// </summary>
public class GoodsCostSnapshotTests
{
    private const string UsdCard = "ART-COST-USD";
    private const string FreeCard = "ART-COST-FREE";
    private const decimal SignedRate = 12_800m;
    private const decimal LaterRate = 20_000m;

    /// <summary>سطرٌ خرجَ من الرفِّ يحملُ تكلفتَهُ، وقيدُ 5101 يُقرَأُ منَ السطرِ لا منَ
    /// البطاقةِ: اللقطةُ مخزونةٌ في العمودِ لا محسوبةٌ عندَ القراءةِ، والقيدُ يساوي
    /// مجموعَ الكميةِ في ثمنِ الوحدةِ المُجمَّدِ لا في سعرِ صباحٍ آخرَ.</summary>
    [MySqlFact]
    public async Task SoldLineCarriesItsOwnCostAndTheJournalReadsIt()
    {
        await using var db = await CostPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var router = await db.CardIdAsync(UsdCard);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedStockAsync(context, router, 10);
            var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلُ التكلفةِ",
                PaymentStatus = "Unpaid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 3m, UnitPrice = 100m }
                }
            }, userId: null);

            invoiceId = created.Id;
            var line = Assert.Single(created.Items);

            // أربعونَ دولاراً بسعرِ المستندِ نفسِهِ: لا 12800 ولا 20000 بل ما خُتمَ بهِ الرأسُ.
            Assert.Equal(512_000m, line.UnitCostSyp);
            Assert.Equal("Card", line.CostSource);
            Assert.Equal("Confirmed", created.CostingStatus);
        }

        // البطاقةُ تتغيَّرُ بعدَ البيعِ — وهذا هوَ الاختبارُ لا هذا السطرُ: منَ التكلفةِ
        // تُقرأُ من هنا فالقيدُ يتحرَّكُ خلفَ ظهرِ من وقَّعَهُ.
        await db.SetCardCostAsync(router, 90m);

        var cogsReference = $"AUTO-COGS-{invoiceId}";
        Assert.Equal(1_536_000m, await db.JournalSideAsync(cogsReference, "5101", debit: true));
        Assert.Equal(1_536_000m, await db.JournalSideAsync(cogsReference, "1201", debit: false));

        // من العمودِ لا من الشاشةِ: 3 × 512000 رقمٌ واحدٌ في السطرِ والدفترِ.
        Assert.Equal(512_000m, await db.StoredLineAsync(invoiceId, "UnitCostSyp"));
        Assert.Equal("Card", await db.ScalarAsync(
            $"SELECT CostSource FROM SalesInvoiceItems WHERE SalesInvoiceId = {invoiceId} LIMIT 1"));

        // وحركةُ الرفِّ نفسِها تحملُ اللقطةَ: سجلُّ الصادرِ يقرأُهُ من يسألُ «بكم خرجَت»
        // بعدَ شهرٍ، فلا يجدُ ثمنَ بطاقةٍ أُعيدَ تسعيرُها في غيبتِهِ.
        Assert.Equal(40m, await db.MovementCostAsync("SalesInvoice", invoiceId));
    }

    /// <summary>بطاقةٌ بلا ثمنِ شراءٍ تُعلَنُ ولا يُمَّلُ لها رقمٌ: لا صفرٌ في 5101 ولا
    /// ربحٌ بلا شاهدٍ. الفرجُ في تسويةٍ تُدخِلُ ثمنَ الشراءِ لا في اختراعِهِ هُنا،
    /// فالحالةُ تخرجُ إلى الشاشةِ ويَبقى السطرُ فارغاً.</summary>
    [MySqlFact]
    public async Task UnpricedCardIsDeclaredNotInvented()
    {
        await using var db = await CostPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var lamp = await db.CardIdAsync(FreeCard);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedStockAsync(context, lamp, 5);
            var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلُ البطاقةِ العمياءِ",
                PaymentStatus = "Unpaid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = lamp, Quantity = 2m, UnitPrice = 120m }
                }
            }, userId: null);

            invoiceId = created.Id;
            var line = Assert.Single(created.Items);
            Assert.Null(line.UnitCostSyp);
            Assert.Equal("Unpriced", line.CostSource);
            Assert.Equal("CostPending", created.CostingStatus);
        }

        // لا قيدَ لسطرٍ لا ثمنَ لهُ: 5101 يبقى ساكناً ولا يُملأُ بصفرٍ يُشبيهُ الرقمَ.
        Assert.Equal(0m, await db.JournalSideAsync($"AUTO-COGS-{invoiceId}", "5101", debit: true));
        Assert.Equal(0m, await db.AccountBalanceAsync("5101"));
        Assert.Equal("NULL", await db.StoredTextAsync(invoiceId, "UnitCostSyp"));

        // والصادرُ مجهولُ الثمنِ يبقى مجهولاً في سجلِّ الرفِّ: صفرٌ مكتوبٌ هناك يُقرأُ
        // «بضاعةٌ مجانيةٌ خرجَت»، وهوَ زعمٌ لم يقلْهُ أحدٌ.
        Assert.Null(await db.MovementCostAsync("SalesInvoice", invoiceId));

        // وإلغاءُ هذا السطرِ نفسِهِ لا يخترعُ لهُ ثمنًا: البطاقةُ بلا لقطةٍ من قبلُ
        // وبلا ثمنٍ اليومَ، والعائدُ يجبُ أنْ يبقى صامتاً في السجلِّ. (سطرٌ قديمٌ أُلغِيَ
        // بعدَ الترقيةِ يمرُّ بهذا الفرعِ نفسِهِ: لا لقطةَ لهُ فلا رقمَ يُنسَجُ لهُ.)
        await using (var context = db.CreateContext())
            Assert.True(await db.CreateSales(context).Delete(invoiceId,
                reason: "نقضٌ للاختبارِ: سطرٌ بثمنٍ لا لقطةَ لهُ"));
        Assert.Null(await db.MovementCostAsync("SalesInvoiceCancel", invoiceId));
    }

    /// <summary>فاتورةٌ فيها مُسعَّرٌ وغيرُ مُسعَّرٍ: القيدُ يحمِلُ ما لهُ شاهدٌ وحدَهُ،
    /// والحالةُ تُعلِنُ أنَّ شيئاً ناقصٌ. «الثلاثةُ أرباعُ مُقيَّدةٍ» لا تُرى في الرقمِ
    /// ولا في الشاشةِ، فمنَ المُحالِ تمييزُها عندَ الميزانِ بلا الحالةِ.</summary>
    [MySqlFact]
    public async Task MixedLinesJournalOnlyWhatHasAWitness()
    {
        await using var db = await CostPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var router = await db.CardIdAsync(UsdCard);
        var lamp = await db.CardIdAsync(FreeCard);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedStockAsync(context, router, 10);
            await db.SeedStockAsync(context, lamp, 10);
            var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلُ السطرينِ",
                PaymentStatus = "Unpaid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 2m, UnitPrice = 100m },
                    new() { ProductId = lamp, Quantity = 4m, UnitPrice = 120m },
                }
            }, userId: null);

            invoiceId = created.Id;
            Assert.Equal(2, created.Items.Count);
            Assert.Equal("CostPending", created.CostingStatus);
            Assert.Equal(512_000m, created.Items.Single(l => l.ProductCode == UsdCard).UnitCostSyp);
            Assert.Null(created.Items.Single(l => l.ProductCode == FreeCard).UnitCostSyp);
        }

        // 2 × 512000 = مليونٌ ومئتانِ وأربعةٌ وعشرونَ ألفاً: السطرُ الأعمى لم يدخلْهُ
        // صفرٌ ولا تُخْمةٌ، والقيدُ يساوي ما عُرفَ ثمنُهُ لا كلَّ ما خرجَ.
        Assert.Equal(1_024_000m, await db.JournalSideAsync($"AUTO-COGS-{invoiceId}", "5101", debit: true));
    }

    /// <summary>الفاتورةُ تُلغى فتَرجِعُ البضاعةُ بثمنِ ما خرجَت لا بثمنِ البطاقةِ اليومَ:
    /// لو رجَعَت بالتكلفةِ الجديدةِ عادَ الرفُّ برقمٍ لا يساوي ما نُقِصَ منهُ، فبقيَ في
    /// وعاءِ المتوسطِ فارقٌ لا يشرحُهُ مستندٌ — والقيدُ ينعكِسُ بقيدٍ معاكسٍ لا بمحوٍ.</summary>
    [MySqlFact]
    public async Task CancelledInvoiceReturnsAtTheCostItLeftAt()
    {
        await using var db = await CostPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var router = await db.CardIdAsync(UsdCard);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedStockAsync(context, router, 10);
            var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلُ الإلغاءِ",
                PaymentStatus = "Unpaid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 2m, UnitPrice = 100m }
                }
            }, userId: null);
            invoiceId = created.Id;
            Assert.Equal(512_000m, Assert.Single(created.Items).UnitCostSyp);
        }

        // السوقُ تحرَّكَ بينَ البيعِ والإلغاءِ: البطاقةُ 90 دولاًراً والحركةُ يجبُ أنْ
        // تبقى على أربعينَ، فسجلُّ الرفِّ يحكي ما وقعَ يومَ البيعِ لا ما تساوِيهِ البطاقةُ
        // صباحَ الإلغاءِ — ومن بنى تسويةً على هذا السجلِ لا يُرادُ لهُ رقمٌ لم يَرَهُ أحدٌ.
        await db.SetCardCostAsync(router, 90m);

        await using (var context = db.CreateContext())
            Assert.True(await db.CreateSales(context).Delete(invoiceId,
                reason: "نقضٌ للاختبارِ: سطرٌ بثمنٍ لا لقطةَ لهُ"));

        Assert.Equal(40m, await db.MovementCostAsync("SalesInvoiceCancel", invoiceId));
        Assert.Equal(90m, await db.CardCostAsync(router));

        // العكسُ قيدٌ لا محوٌ: 5101 يعودُ عمّا أُدينَ بهِ بدفترٍ شاهدٍ.
        Assert.Equal(1_024_000m, await db.JournalSideAsync($"AUTO-REV-AUTO-COGS-{invoiceId}", "5101", debit: false));
    }

    /// <summary>الفاتورةُ تنجحُ والدفترُ يتعذَّرُ: تُوسَمُ ولا تُكتَمُ. «نجحَ الحفظُ» معَ
    /// قيدِ تكلفةٍ لم يُرحَّلْ مالٌ خرجَ من الرفِّ بلا دفترٍ، وهوَ أوَّلُ ما يسألُهُ
    /// الميزانُ — فلا تُترَكْ حالةُ الطلبِ تكتبُ «Confirmed» بيدِ ناجحٍ نصفُهُ مقطوعٌ.</summary>
    [MySqlFact]
    public async Task JournalFailureLeavesTheInvoiceMarkedNotSilent()
    {
        await using var db = await CostPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var router = await db.CardIdAsync(UsdCard);

        // الحسابُ يُعطَّلُ بعدَ أنْ وُجِدَ: ومنَ المُحالِ أنْ يكونَ «غيرَ موجودٍ» في
        // لوحةٍ بُنِيَت عليهِ، والمحرِّكُ يرفضُ التقييدَ عليهِ لا أنْ يخلقَهُ.
        await db.ExecuteAsync("UPDATE Accounts SET IsActive = 0 WHERE Code = '5101'");

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedStockAsync(context, router, 10);
            var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلُ القيدِ الفاشلِ",
                PaymentStatus = "Unpaid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 3m, UnitPrice = 100m }
                }
            }, userId: null);

            invoiceId = created.Id;

            // الفاتورةُ محفوظةٌ والسطرُ حملَ تكلفتَهُ: لا يُجهَضُ بيعٌ صحيحٌ لأنَّ الدفترَ
            // تعذَّرَ، والحالةُ تُخبَرُ للموظّفِ في الجوابِ لا تُترَكُ للقارئِ يخمِّنُها.
            Assert.Equal(512_000m, Assert.Single(created.Items).UnitCostSyp);
            Assert.Equal("JournalPending", created.CostingStatus);
        }

        await using (var context = db.CreateContext())
        {
            var invoice = await context.SalesInvoices.AsNoTracking()
                .SingleAsync(i => i.Id == invoiceId);
            Assert.Equal("JournalPending", invoice.CostingStatus);

            // لا قيدَ ولا نصفَ قيدٍ: الدفترُ ساكنٌ، والرفُّ نقصَ — وهذا هوَ الفارقُ الذي
            // يجبُ أنْ تراهَ شاشةُ السجلِّ.
            Assert.False(await context.JournalEntries.AnyAsync(e => e.ReferenceNumber == $"AUTO-COGS-{invoiceId}"));
            Assert.Equal(0m, await db.AccountBalanceAsync("1201"));

            var witness = await context.AuditLogs.AsNoTracking()
                .SingleAsync(a => a.Action == "JournalMirrorFailed" && a.Entity == "SalesInvoiceCOGS"
                                  && a.EntityId == invoiceId);
            Assert.Equal("Failed", witness.Outcome);
            Assert.Contains("5101", witness.Details ?? "");
        }
    }

    /// <summary>سعرُ صرفٍ جديدٌ بعدَ التوقيعِ لا يمسُّ ما وُقِّعَ: لا اللقطةَ في السطرِ،
    /// ولا القيدَ في الدفترِ، ولا رقمَ المستندِ في رأسِهِ (#12/٥). إعادةُ تقييمِ الماضيِ
    /// تُعيدُ كتابةَ أرباحٍ رآها أصحابُها، والميزانُ يقرأُ فاتورةً لم يرها أحدٌ.</summary>
    [MySqlFact]
    public async Task NewRateLeavesTheFrozenCostAndItsJournalAlone()
    {
        await using var db = await CostPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var router = await db.CardIdAsync(UsdCard);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedStockAsync(context, router, 10);
            var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلُ السوقينِ",
                PaymentStatus = "Unpaid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 2m, UnitPrice = 100m }
                }
            }, userId: null);
            invoiceId = created.Id;
            // إيرادُ السطرِ دولارانِ وسعرُ يومِها، وتُمرتُهُ ألفٌ وثمانيةٌ وعشرونَ ألفاً:
            // رقمَانِ مختلفَانِ لا يخلطُهُما اختبارٌ واحدٌ.
            Assert.Equal(2_560_000m, created.TotalBase);
        }

        await db.ChangeRateAsync(LaterRate);

        await using (var context = db.CreateContext())
        {
            // السوقُ وصلَ فعلاً: وإلا مرَّ هذا الاختبارُ بلا سوقٍ يتغيَّرُ.
            Assert.Equal(LaterRate, await db.ShelfRateAsync(context));
        }

        var read = await ReadAsync(db, invoiceId);
        Assert.Equal(512_000m, Assert.Single(read.Items).UnitCostSyp);
        Assert.Equal("Card", read.Items[0].CostSource);
        Assert.Equal(SignedRate, read.ExchangeRate);
        Assert.Equal(2_560_000m, read.TotalBase);
        Assert.Equal("Confirmed", read.CostingStatus);

        // القيدُ باقٍ بما رحَّلَهُ يومَهُ: لا 1_600_000 ولا إعادةَ تقييمٍ للصافي.
        Assert.Equal(1_024_000m, await db.JournalSideAsync($"AUTO-COGS-{invoiceId}", "5101", debit: true));
        Assert.Equal(1_024_000m, await db.AccountBalanceAsync("5101"));
    }

    /// <summary>مرجعُ القيدِ فريدٌ في القاعدةِ لا في الشيفرةِ وحدَها: منْ رحَّلَ تكلفةَ
    /// فاتورةٍ مرّتينِ — بإعادةِ تشغيلٍ بعدَ انقطاعٍ أو بمسارٍ ثانٍ — يصطدمُ بالحاجزِ
    /// نفسِهِ الذي يصطدمُ بهِ تكرارُ سطرِ الرفِّ.</summary>
    [MySqlFact]
    public async Task CostOfOneInvoiceIsNotPostedTwice()
    {
        await using var db = await CostPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var router = await db.CardIdAsync(UsdCard);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedStockAsync(context, router, 10);
            invoiceId = (await db.CreateSales(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلُ الكرّةِ الثانيةِ",
                PaymentStatus = "Unpaid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 1m, UnitPrice = 100m }
                }
            }, userId: null)).Id;
        }

        Assert.Equal(512_000m, await db.JournalSideAsync($"AUTO-COGS-{invoiceId}", "5101", debit: true));

        var error = await Assert.ThrowsAsync<Exception>(() => PostAgainAsync(db, invoiceId));
        Assert.Contains("مرحَّل من قبل", error.Message);
        Assert.Contains("لا يُكرَّر", error.Message);

        // الرقمُ لم يتضاعفْ: الكرّةُ الثانيةُ رُفِضَت في القاعدةِ لا في الذاكرةِ.
        Assert.Equal(512_000m, await db.JournalSideAsync($"AUTO-COGS-{invoiceId}", "5101", debit: true));
        Assert.Equal(512_000m, await db.AccountBalanceAsync("5101"));
    }

    private static async Task<SalesInvoiceDetailDto> ReadAsync(CostPlate db, int invoiceId)
    {
        await using var context = db.CreateContext();
        return await db.CreateSales(context).GetById(invoiceId);
    }

    private static async Task PostAgainAsync(CostPlate db, int invoiceId)
    {
        await using var context = db.CreateContext();
        await db.CreateAccounting(context).PostJournalEntryAsync(
            $"تكلفة مبيعات مكرَّرة {invoiceId}",
            new Dictionary<string, decimal> { { "5101", 512_000m } },
            new Dictionary<string, decimal> { { "1201", 512_000m } },
            DateTime.Now, "auto:sales", $"AUTO-COGS-{invoiceId}");
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: التكلفةُ لقطةٌ في صفٍّ لا ذاكرة.";
        }
    }

    /// <summary>لوحةٌ رَمِيّةٌ ببطاقتينِ (مُسعَّرةٌ وعمياءُ) وسعرِ صباحٍ: التكلفةُ تُختبَرُ
    /// منَ الطريقِ الشرعيِّ وحدَهُ، فسطرٌ لا يُخلِّفُ حركةً في الرفِّ ليس سطراً،
    /// واتجاهٌ لا يُمَرُّ عبرَ StockService لا يُلزِمُ أحداً بشيءٍ.</summary>
    private sealed class CostPlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private readonly string _connectionString;
        private bool _disposed;

        private CostPlate(string admin, string databaseName, string connectionString,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = admin;
            _databaseName = databaseName;
            _connectionString = connectionString;
            Options = options;
            Secrets = secrets;
        }

        public DbContextOptions<AppDbContext> Options { get; }
        public SecretProtector Secrets { get; }

        public static async Task<CostPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_cost_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await using var command = new MySqlCommand(
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", connection);
                await command.ExecuteNonQueryAsync();
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var plate = new CostPlate(
                admin.ToString(), name, connectionString,
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)).Options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
                await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();

                // جيوبُ المحافظِ تُطفَأُ: النقدُ وحدَهُ جيبٌ والاختيارُ التلقائي لا يتردَّدُ.
                var wallets = await context.CashBoxes
                    .Where(b => b.Code == "SHAMCASH" || b.Code == "SHAMCASH-USD").ToListAsync();
                foreach (var wallet in wallets) wallet.IsActive = false;
                await context.SaveChangesAsync();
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

        public SalesInvoiceService CreateSales(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateStock(context), CreateAccounting(context),
                NullLogger<SalesInvoiceService>.Instance, CreateBranches(context), CreateAudit(context));

        public async Task SeedCardsAsync()
        {
            await using var context = CreateContext();
            context.Products.AddRange(new Product
            {
                Code = UsdCard, Name = "راوترٌ بثمنِ شراءٍ", Unit = "قطعة",
                CostPrice = 40m, SellPrice = 100m, PriceCurrency = "USD",
                Quantity = 0, IsActive = true, CreatedAt = DateTime.Now
            }, new Product
            {
                Code = FreeCard, Name = "مصباحٌ لا ثمنَ لهُ", Unit = "قطعة",
                CostPrice = 0m, SellPrice = 120m, PriceCurrency = "USD",
                Quantity = 0, IsActive = true, CreatedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
        }

        public async Task SeedRateAsync(decimal rate)
        {
            await using var context = CreateContext();
            // ظهراً لا فجراً: المسارُ الشرعيُّ يخبزُ التاريخَ بلا ساعةٍ.
            context.ExchangeRates.Add(new ExchangeRate
            {
                Currency = "USD", Rate = rate, EffectiveDate = DateTime.Today.AddHours(12),
                Source = "Manual", CreatedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
        }

        /// <summary>سعرُ اليومِ يتغيَّرُ كما يغيِّرُهُ المشغِّلُ: البطاقةُ اليوميّةُ واحدةٌ
        /// تُعدَّلُ، لا ثانيةٌ تُضافُ — وإلا كانَ التغييرُ إضافةً لا تبدّيلاً.</summary>
        public async Task ChangeRateAsync(decimal rate)
        {
            await using var context = CreateContext();
            var noon = DateTime.Today.AddHours(12);
            var row = await context.ExchangeRates.SingleAsync(r =>
                r.Currency == "USD" && r.EffectiveDate.Date == noon.Date);
            row.Rate = rate;
            await context.SaveChangesAsync();
        }

        /// <summary>البطاقةُ تُعادُ تسعيرُها منَ العمودِ لا منَ الشاشةِ: ما يُختبَرُ هنا
        /// هوَ أنَّ البطاقةَ الحيّةَ تحرَّكَتْ فعلاً، فلا يمرُّ الاختبارُ بلا مُغيِّرٍ.</summary>
        public Task SetCardCostAsync(int productId, decimal cost) =>
            ExecuteAsync($"UPDATE Products SET CostPrice = {cost.ToString(CultureInfo.InvariantCulture)} WHERE Id = {productId}");

        public async Task<decimal> CardCostAsync(int productId) =>
            decimal.Parse(await ScalarAsync($"SELECT CostPrice FROM Products WHERE Id = {productId}"),
                CultureInfo.InvariantCulture);

        public async Task<int> CardIdAsync(string code)
        {
            await using var context = CreateContext();
            return await context.Products.Where(p => p.Code == code).Select(p => p.Id).SingleAsync();
        }

        public async Task SeedStockAsync(AppDbContext context, int productId, decimal quantity)
        {
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            await CreateStock(context).PostAsync(new StockPosting
            {
                Product = product,
                WarehouseId = (await CreateStock(context).GetMainWarehouseAsync()).Id,
                Direction = "In",
                Quantity = quantity,
                ReferenceType = "Opening",
                UnitCost = product.CostPrice,
                CostCurrency = GoodsPricing.Effective(product.PriceCurrency),
                Notes = "رصيدٌ افتتاحيٌّ للقطةِ التكلفةِ"
            });
            await context.SaveChangesAsync();
        }

        /// <summary>كميةُ القيدِ على حسابٍ بمرجعِهِ: منَ الجداولِ لا منَ المتتبِّعِ،
        /// فالدعوى أنَّ الدفترَ كُتِبَ لا أنَّ الشاشةَ عرضَت.</summary>
        public async Task<decimal> JournalSideAsync(string reference, string accountCode, bool debit)
        {
            var raw = await ScalarAsync(
                $"SELECT IFNULL(SUM(l.{(debit ? "Debit" : "Credit")}), 0) FROM JournalEntries j " +
                "JOIN JournalEntryLines l ON l.JournalEntryId = j.Id " +
                "JOIN Accounts a ON a.Id = l.AccountId " +
                $"WHERE j.ReferenceNumber = '{reference}' AND a.Code = '{accountCode}'");
            return decimal.Parse(raw, CultureInfo.InvariantCulture);
        }

        public async Task<decimal> AccountBalanceAsync(string code) =>
            decimal.Parse(await ScalarAsync($"SELECT IFNULL(CurrentBalance, 0) FROM Accounts WHERE Code = '{code}'"),
                CultureInfo.InvariantCulture);

        /// <summary>ثمنُ الوحدةِ كما كُتِبَ في سجلِّ الرفِّ: منَ الصفِّ لا منَ المتتبِّعِ.
        /// و«NULL» تعني غيرَ مُدوَّنٍ لا مجاناً، فتُرجَعُ null لا صفراً يقرَأُهُ أحمرُ.</summary>
        public async Task<decimal?> MovementCostAsync(string referenceType, int invoiceId)
        {
            var raw = await ScalarAsync(
                "SELECT IFNULL(CAST(UnitCost AS CHAR), 'NULL') FROM MaterialMovements " +
                $"WHERE ReferenceType = '{referenceType}' AND ReferenceId = {invoiceId} ORDER BY Id LIMIT 1");
            Assert.NotNull(raw);
            return raw == "NULL" ? null : decimal.Parse(raw, CultureInfo.InvariantCulture);
        }

        public async Task<decimal?> StoredLineAsync(int invoiceId, string column)
        {
            var raw = await StoredTextAsync(invoiceId, column);
            return raw == "NULL" ? null : decimal.Parse(raw, CultureInfo.InvariantCulture);
        }

        public async Task<string> StoredTextAsync(int invoiceId, string column) =>
            await ScalarAsync($"SELECT IFNULL(CAST({column} AS CHAR), 'NULL') FROM SalesInvoiceItems " +
                $"WHERE SalesInvoiceId = {invoiceId} LIMIT 1");

        public async Task<decimal> ShelfRateAsync(AppDbContext context) =>
            await GoodsShelf.RateAsync(context);

        public async Task<string> ScalarAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            return Convert.ToString(await command.ExecuteScalarAsync());
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        private async Task<MySqlConnection> OpenAsync()
        {
            var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            return connection;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await using var cleanup = new MySqlConnection(_adminConnectionString);
            await cleanup.OpenAsync();
            await using var command = new MySqlCommand($"DROP DATABASE IF EXISTS `{_databaseName}`", cleanup);
            await command.ExecuteNonQueryAsync();
        }
    }
}
