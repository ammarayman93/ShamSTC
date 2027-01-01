using System;
using System.Collections.Generic;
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
/// إثباتات المحاسبة متعددة العملات على قاعدةٍ رمية. القاسم المشترك بينها أن المستندَ
/// بعملةٍ والدفترَ ليرةٌ دائماً: فلا يُقوَّم دولارٌ بليرةٍ واحدة حين ينسى المُدخِل السعر،
/// ولا يُترجَم رقمٌ قديمٌ إلى عملةٍ جديدة حين تتغيّر بطاقةُ مادةٍ أو ملفُ موظف.
/// كل رقمٍ يُقرأ بعد سياقٍ جديد — ما لا يُحفظ لا يُحتسب.
/// </summary>
public class MultiCurrencyAccountingTests
{
    private const decimal UsdToLira = 15000m;

    private static decimal Lira(decimal dollars) => Math.Round(dollars * UsdToLira, 2);

    [MySqlFact]
    public async Task UsdSalesInvoice_SettledIntoLiraBox_BooksLiraAtStoredRate()
    {
        await using var db = await MoneyDb.CreateAsync();
        await db.SeedUsdRateAsync();
        var liraBox = await db.AddBoxAsync("SALES", "SYP", 0m);
        var router = await db.AddProductAsync("راوتر دولار", sell: 100m, cost: 40m, qty: 5, priceCurrency: "USD");

        int invoiceId;
        string invoiceNumber;
        await using (var context = db.CreateContext())
        {
            var created = await db.CreateSalesInvoices(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلٌ يشتري بالدولار",
                PaymentStatus = "Paid",
                CashBoxId = liraBox,
                SettlementCurrency = "SYP",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 1m, UnitPrice = 100m }
                }
            }, userId: null);

            invoiceId = created.Id;
            invoiceNumber = created.InvoiceNumber;

            // الفاتورة تُختم بعملةِ موادّها، وقيمتُها بالدفتر ليراتٌ بسعرِ يومِها.
            Assert.Equal("USD", created.Currency);
            Assert.Equal(UsdToLira, created.ExchangeRate);
            Assert.Equal(100m, created.Total);
            Assert.Equal(Lira(100m), created.TotalBase);
            Assert.Equal("SYP", created.SettlementCurrency);
            Assert.Equal(1m, created.SettlementRate!.Value);
            Assert.Equal(Lira(100m), created.SettlementAmount!.Value);
        }

        await using (var verify = db.CreateContext())
        {
            var box = await verify.CashBoxes.SingleAsync(b => b.Id == liraBox);
            Assert.Equal(Lira(100m), box.Balance);

            var movement = await verify.CashBoxTransactions.SingleAsync(t => t.ReferenceType == "SalesInvoice");
            Assert.Equal("USD", movement.SourceCurrency);
            Assert.Equal(100m, movement.SourceAmount!.Value);
            Assert.Equal("SYP", movement.Currency);
            Assert.Equal(Lira(100m), movement.Amount);
            Assert.Equal(Lira(100m), movement.BaseAmount);
            Assert.Equal(invoiceId, movement.ReferenceId);

            var receipt = await LinePair(verify, $"AUTO-CBT-{movement.Id}");
            Assert.Equal(Lira(100m), receipt.Debit["1101"]);
            Assert.Equal(Lira(100m), receipt.Credit["4101"]);

            // تكلفةُ البضاعة المباعة من بطاقةٍ دولاريةٍ تُرحَّل ليراتٍ لا دولاراتٍ:
            // أربعون دولاراً تكلفةً = ستّمئةِ ألفِ ليرة في 5101 مقابلَها من المخزون.
            var cost = await LinePair(verify, $"AUTO-COGS-{invoiceId}");
            Assert.Equal(Lira(40m), cost.Debit["5101"]);
            Assert.Equal(Lira(40m), cost.Credit["1201"]);

            await AssertLedgerBalancedAsync(verify);
        }

        Assert.StartsWith("SI-", invoiceNumber);
    }

    [MySqlFact]
    public async Task UsdSalesInvoice_SettledIntoUsdBox_KeepsUnitsInBoxAndLiraInLedger()
    {
        await using var db = await MoneyDb.CreateAsync();
        await db.SeedUsdRateAsync();
        await db.AddBoxAsync("SALES", "SYP", 0m);
        var usdBox = await db.AddBoxAsync("USD", "USD", 0m);
        var router = await db.AddProductAsync("راوتر دولار", sell: 100m, cost: 40m, qty: 5, priceCurrency: "USD");

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            // لا صندوقَ مسمًّى ولا عملةَ تسويةٍ مطلوبة: الجيبُ يُختار بعملةِ المال.
            var created = await db.CreateSalesInvoices(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلٌ يشتري بالدولار",
                PaymentStatus = "Paid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 2m, UnitPrice = 50m }
                }
            }, userId: null);

            invoiceId = created.Id;
            Assert.Equal((int?)usdBox, created.CashBoxId);
            Assert.Equal("USD", created.SettlementCurrency);
            Assert.Equal(100m, created.SettlementAmount!.Value);
            Assert.Equal(UsdToLira, created.SettlementRate!.Value);
        }

        await using (var verify = db.CreateContext())
        {
            var box = await verify.CashBoxes.SingleAsync(b => b.Id == usdBox);
            Assert.Equal(100m, box.Balance);

            var movement = await verify.CashBoxTransactions.SingleAsync(t => t.ReferenceType == "SalesInvoice");
            Assert.Equal(100m, movement.Amount);
            Assert.Equal(Lira(100m), movement.BaseAmount);

            // صندوقُ عملةٍ أجنبيةٍ يُسجَّل في طبقةِ العملة بعددِ وحداته، وفي الدفترِ
            // بقيمتِه ليراتٍ — فالرصيدُ لا يُرى مرّتين في الميزان.
            var foreign = await verify.CashBoxEntries.SingleAsync(e => e.Reference == $"AUTO-CBT-{movement.Id}");
            Assert.Equal("1103", foreign.AccountCode);
            Assert.Equal(100m, foreign.ForeignAmount);
            Assert.Equal(UsdToLira, foreign.ExchangeRate);
            Assert.Equal(Lira(100m), foreign.SypAmount);

            var receipt = await LinePair(verify, $"AUTO-CBT-{movement.Id}");
            Assert.Equal(Lira(100m), receipt.Debit["1103"]);
            Assert.Equal(Lira(100m), receipt.Credit["4101"]);

            var cost = await LinePair(verify, $"AUTO-COGS-{invoiceId}");
            Assert.Equal(Lira(80m), cost.Debit["5101"]);

            await AssertLedgerBalancedAsync(verify);
        }
    }

    [MySqlFact]
    public async Task UsdSalesInvoice_NamedLiraBoxWithoutCurrency_IsRefusedBeforeWriting()
    {
        await using var db = await MoneyDb.CreateAsync();
        await db.SeedUsdRateAsync();
        var liraBox = await db.AddBoxAsync("SALES", "SYP", 0m);
        var router = await db.AddProductAsync("راوتر دولار", sell: 100m, cost: 40m, qty: 5, priceCurrency: "USD");

        await using var context = db.CreateContext();
        var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
            db.CreateSalesInvoices(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلٌ يشتري بالدولار",
                PaymentStatus = "Paid",
                CashBoxId = liraBox,
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 1m, UnitPrice = 100m }
                }
            }, userId: null));

        OrdinalText.Has("التسوية مطلوبة", exception.Message);

        await using var verify = db.CreateContext();
        Assert.Equal(0, await verify.SalesInvoices.CountAsync());
        Assert.Equal(0, await verify.CashBoxTransactions.CountAsync());
        Assert.Equal(0m, (await verify.CashBoxes.SingleAsync(b => b.Id == liraBox)).Balance);
        Assert.Equal(0, await verify.JournalEntries.CountAsync());
    }

    [MySqlFact]
    public async Task UsdSalesInvoice_WithoutStoredRate_IsRefusedAndLeavesNothingBehind()
    {
        await using var db = await MoneyDb.CreateAsync();
        var usdBox = await db.AddBoxAsync("USD", "USD", 0m);
        var router = await db.AddProductAsync("راوتر دولار", sell: 100m, cost: 40m, qty: 5, priceCurrency: "USD");

        await using var context = db.CreateContext();
        var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
            db.CreateSalesInvoices(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلٌ يشتري بالدولار",
                PaymentStatus = "Paid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 1m, UnitPrice = 100m }
                }
            }, userId: null));

        OrdinalText.Has("لا سعر", exception.Message);

        await using var verify = db.CreateContext();
        Assert.Equal(0, await verify.SalesInvoices.CountAsync());
        Assert.Equal(0, await verify.CashBoxEntries.CountAsync());
        Assert.Equal(0m, (await verify.CashBoxes.SingleAsync(b => b.Id == usdBox)).Balance);
    }

    [MySqlFact]
    public async Task MixedCurrencyMaterials_CannotShareOneInvoice()
    {
        await using var db = await MoneyDb.CreateAsync();
        await db.SeedUsdRateAsync();
        await db.AddBoxAsync("SALES", "SYP", 0m);
        var router = await db.AddProductAsync("راوتر دولار", sell: 100m, cost: 40m, qty: 5, priceCurrency: "USD");
        var cable = await db.AddProductAsync("كيبل ليرة", sell: 130_000m, cost: 90_000m, qty: 5, priceCurrency: "SYP");

        await using var context = db.CreateContext();
        var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
            db.CreateSalesInvoices(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلٌ يخلط العملتين",
                PaymentStatus = "Paid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 1m, UnitPrice = 100m },
                    new() { ProductId = cable, Quantity = 1m, UnitPrice = 130_000m }
                }
            }, userId: null));

        Assert.True(exception.Message.Contains("ليست بعملة", StringComparison.Ordinal), exception.Message);

        await using var verify = db.CreateContext();
        Assert.Equal(0, await verify.SalesInvoices.CountAsync());
    }

    [MySqlFact]
    public async Task UsdSalary_PaidFromLiraBox_LeavesLiraAtPayTimeRate()
    {
        await using var db = await MoneyDb.CreateAsync();
        await db.SeedUsdRateAsync();
        var cashBox = await db.AddBoxAsync("CASH", "SYP", Lira(2_000m));
        await db.AddBoxAsync("USD", "USD", 0m);
        await db.AddEmployeeAsync("موظفٌ راتبه دولار", 500m, "USD");

        await using var context = db.CreateContext();
        var hr = db.CreateHr(context);
        var run = await hr.GenerateRunAsync(DateTime.Today.Year, DateTime.Today.Month,
            new GeneratePayrollOptions { DeductForAbsence = false }, userId: 1);
        Assert.Equal("USD", run.Currency);

        // المسيرُ لا يُصرفُ مسوّدةً: شاشةُ الرواتبِ لا تعرضُ زرَّ الدفعِ إلا بعدَ الاعتمادِ،
        // والخادمُ يُعيدُ الشرطَ نفسَهُ — فلا يُقاسُ أثرُ السعرِ على مسارٍ مرفوضٍ سببُهُ غيرُ السعرِ.
        await hr.ApproveRunAsync(run.Id);

        var paid = await hr.PayRunAsync(run.Id, new PayPayrollDto { CashBoxId = cashBox }, userId: 1);

        Assert.Equal("SYP", paid.SettlementCurrency);
        Assert.Equal(UsdToLira, paid.ExchangeRate!.Value);
        Assert.Equal(500m, paid.NetTotal);
        Assert.Equal(Lira(500m), paid.SettlementAmount!.Value);
        Assert.Equal(Lira(500m), paid.NetBase);

        await using var verify = db.CreateContext();
        var box = await verify.CashBoxes.SingleAsync(b => b.Id == cashBox);
        Assert.Equal(Lira(1_500m), box.Balance);

        var movement = await verify.CashBoxTransactions.SingleAsync(t => t.ReferenceType == "Payroll");
        Assert.Equal("USD", movement.SourceCurrency);
        Assert.Equal(500m, movement.SourceAmount!.Value);
        Assert.Equal("SYP", movement.Currency);
        Assert.Equal(Lira(500m), movement.Amount);

        var entry = await LinePair(verify, $"AUTO-CBT-{movement.Id}");
        Assert.Equal(Lira(500m), entry.Debit["5301"]);
        Assert.Equal(Lira(500m), entry.Credit["1101"]);

        await AssertLedgerBalancedAsync(verify);
    }

    [MySqlFact]
    public async Task UsdSalary_WithoutStoredRate_LeavesRunUnpaidAndBoxUntouched()
    {
        await using var db = await MoneyDb.CreateAsync();
        var cashBox = await db.AddBoxAsync("CASH", "SYP", Lira(2_000m));
        await db.AddEmployeeAsync("موظفٌ راتبه دولار", 500m, "USD");

        int runId;
        await using (var context = db.CreateContext())
        {
            var hr = db.CreateHr(context);
            runId = (await hr.GenerateRunAsync(DateTime.Today.Year, DateTime.Today.Month,
                new GeneratePayrollOptions { DeductForAbsence = false }, userId: 1)).Id;
            await hr.ApproveRunAsync(runId);

            var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
                hr.PayRunAsync(runId, new PayPayrollDto { CashBoxId = cashBox }, userId: 1));
            OrdinalText.Has("لا سعر", exception.Message);
        }

        await using (var verify = db.CreateContext())
        {
            // «Approved» لا «Paid»: الرفضُ في منتصفِ المسارِ لا يتركُ نصفاً — الحالةُ كما
            // كانتْ، والصندوقُ كما كانَ، والدفترُ لم يُولَدْ فيهِ سطرٌ.
            Assert.Equal("Approved", await verify.PayrollRuns
                .Where(r => r.Id == runId).Select(r => r.Status).SingleAsync());
            Assert.Equal(0, await verify.CashBoxTransactions.CountAsync());
            Assert.Equal(0, await verify.JournalEntries.CountAsync());
            Assert.Equal(Lira(2_000m), (await verify.CashBoxes.SingleAsync(b => b.Id == cashBox)).Balance);
        }
    }

    [MySqlFact]
    public async Task LiraRenewal_IntoUsdBox_StoresUnitsAndValuesOnce()
    {
        await using var db = await MoneyDb.CreateAsync();
        await db.SeedUsdRateAsync();
        var usdBox = await db.AddBoxAsync("USD", "USD", 0m);

        int movementId;
        await using (var context = db.CreateContext())
        {
            // الباقةُ ليرةٌ والجيبُ دولار: يدخل الصندوقَ بعددِ الدولارات التي تساويها
            // الليراتُ يومَ القبض، لا بعددِ الليرات المكتوب على الفاتورة.
            var movement = await db.CreateCashBoxes(context).PostLiraReceiptAsync(
                usdBox, Lira(100m), null, "Renewal", 1, "تجديد باقة", userId: null);
            movementId = movement.Id;

            Assert.Equal("SYP", movement.SourceCurrency);
            Assert.Equal(Lira(100m), movement.SourceAmount!.Value);
            Assert.Equal("USD", movement.Currency);
            Assert.Equal(100m, movement.Amount);
            Assert.Equal(Lira(100m), movement.BaseAmount);
        }

        await using (var verify = db.CreateContext())
        {
            Assert.Equal(100m, (await verify.CashBoxes.SingleAsync(b => b.Id == usdBox)).Balance);
            var entry = await LinePair(verify, $"AUTO-CBT-{movementId}");
            Assert.Equal(Lira(100m), entry.Debit["1103"]);
            Assert.Equal(Lira(100m), entry.Credit["4103"]);
            await AssertLedgerBalancedAsync(verify);
        }

        // السعرُ المحفوظُ يومَ الحركة هو ما يُرَدّ بها، لا سعرُ اليوم.
        await using (var reverse = db.CreateContext())
        {
            await db.CreateCashBoxes(reverse).ReverseSettlementAsync("Renewal", 1, null, "إلغاء تجديد");
            var box = await reverse.CashBoxes.SingleAsync(b => b.Id == usdBox);
            Assert.Equal(0m, box.Balance);
            await AssertLedgerBalancedAsync(reverse);
        }
    }

    [MySqlFact]
    public async Task BackdatedRenewal_ValuedAtTheRateOfItsOwnDay()
    {
        await using var db = await MoneyDb.CreateAsync();
        const decimal oldRate = 12_000m;
        await db.SeedUsdRateAsync(oldRate, DateTime.Today.AddDays(-10));
        await db.SeedUsdRateAsync();
        var usdBox = await db.AddBoxAsync("USD", "USD", 0m);

        // يومَ كان الدولار باثني عشر ألفاً قُبض المال، فسعرُ اليوم لا يعيد تقييمَ أمس.
        var moment = DateTime.Today.AddDays(-5);
        var lira = Math.Round(100m * oldRate, 2);

        int movementId;
        await using (var context = db.CreateContext())
        {
            movementId = (await db.CreateCashBoxes(context).PostLiraReceiptAsync(
                usdBox, lira, null, "Renewal", 11, "تجديدٌ بأثرٍ رجعي", userId: null, date: moment)).Id;
        }

        await using (var verify = db.CreateContext())
        {
            var movement = await verify.CashBoxTransactions.SingleAsync(t => t.Id == movementId);
            Assert.Equal(moment, movement.Date);
            Assert.Equal(oldRate, movement.SettlementRate);
            Assert.Equal(100m, movement.Amount);
            Assert.Equal(lira, movement.BaseAmount);
            Assert.Equal(100m, (await verify.CashBoxes.SingleAsync(b => b.Id == usdBox)).Balance);

            var entry = await LinePair(verify, $"AUTO-CBT-{movementId}");
            Assert.Equal(lira, entry.Debit["1103"]);
            Assert.Equal(lira, entry.Credit["4103"]);
            await AssertLedgerBalancedAsync(verify);

            // تاريخٌ قبلَ أولِ سجلٍّ: لا سعرَ يُختَرَع ولا قيدٌ يُكتب.
            var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
                db.CreateCashBoxes(verify).PostLiraReceiptAsync(
                    usdBox, 1_000_000m, null, "Renewal", 12, "تجديدٌ أقدمُ من السجل",
                    userId: null, date: DateTime.Today.AddDays(-400)));
            OrdinalText.Has("لا سعر", exception.Message);
        }

        await using (var untouched = db.CreateContext())
        {
            Assert.Equal(1, await untouched.CashBoxTransactions.CountAsync());
            Assert.Equal(1, await untouched.CashBoxEntries.CountAsync());
            Assert.Equal(100m, (await untouched.CashBoxes.SingleAsync(b => b.Id == usdBox)).Balance);
        }
    }

    [MySqlFact]
    public async Task SettlementReversal_KeepsTheStoredRate_AndTheSecondRequestWritesNothing()
    {
        await using var db = await MoneyDb.CreateAsync();
        const decimal oldRate = 12_000m;
        await db.SeedUsdRateAsync(oldRate, DateTime.Today.AddDays(-10));
        await db.SeedUsdRateAsync();
        var usdBox = await db.AddBoxAsync("USD", "USD", 0m);

        int movementId;
        await using (var context = db.CreateContext())
        {
            movementId = (await db.CreateCashBoxes(context).PostLiraReceiptAsync(
                usdBox, Math.Round(100m * oldRate, 2), null, "Renewal", 21, "تجديد",
                userId: null, date: DateTime.Today.AddDays(-5))).Id;
        }

        await using (var reverse = db.CreateContext())
        {
            await db.CreateCashBoxes(reverse).ReverseSettlementAsync("Renewal", 21, null, "إلغاءٌ أول");
        }

        await using (var verify = db.CreateContext())
        {
            // العكسُ يُرَدّ بالسعر المكتوب على الحركة الأصلية، وبلا سعرِ اليوم.
            var reversal = await verify.CashBoxTransactions.SingleAsync(t => t.ReversesTransactionId == movementId);
            Assert.Equal("Out", reversal.Direction);
            Assert.Equal(100m, reversal.Amount);
            Assert.Equal(oldRate, reversal.SettlementRate);
            Assert.Equal(Math.Round(100m * oldRate, 2), reversal.BaseAmount);
            Assert.Equal(0m, (await verify.CashBoxes.SingleAsync(b => b.Id == usdBox)).Balance);

            var entry = await LinePair(verify, $"AUTO-REV-AUTO-CBT-{movementId}");
            Assert.Equal(Math.Round(100m * oldRate, 2), entry.Debit["4103"]);
            Assert.Equal(Math.Round(100m * oldRate, 2), entry.Credit["1103"]);

            var layers = await verify.CashBoxEntries
                .Where(e => e.Reference == $"AUTO-CBT-{movementId}" || e.Reference == $"AUTO-REV-AUTO-CBT-{movementId}")
                .Select(e => new { e.Direction, e.ForeignAmount })
                .ToListAsync();
            Assert.Equal(2, layers.Count);
            Assert.Equal(0m, layers.Sum(l => l.Direction == "In" ? l.ForeignAmount : -l.ForeignAmount));

            await AssertLedgerBalancedAsync(verify);
        }

        // الطلبُ الثاني لاغٍ: الصافي صفرٌ، فإعادةُ العكس كانت ستُخرج مالاً لم يُقبَض مرتين.
        await using (var again = db.CreateContext())
        {
            await db.CreateCashBoxes(again).ReverseSettlementAsync("Renewal", 21, null, "إلغاءٌ ثانٍ");
        }

        await using (var verifyAgain = db.CreateContext())
        {
            Assert.Equal(2, await verifyAgain.CashBoxTransactions
                .CountAsync(t => t.ReferenceType == "Renewal" && t.ReferenceId == 21));
            Assert.Equal(2, await verifyAgain.CashBoxEntries.CountAsync());
            Assert.Equal(1, await verifyAgain.JournalEntries
                .CountAsync(e => e.ReferenceNumber == $"AUTO-REV-AUTO-CBT-{movementId}"));
            Assert.Equal(0m, (await verifyAgain.CashBoxes.SingleAsync(b => b.Id == usdBox)).Balance);
            await AssertLedgerBalancedAsync(verifyAgain);
        }
    }

    [MySqlFact]
    public async Task Material_CurrencyChange_WithoutRate_KeepsOldNumbers()
    {
        await using var db = await MoneyDb.CreateAsync();
        var router = await db.AddProductAsync("راوتر ليري", sell: 130_000m, cost: 100_000m, qty: 0, priceCurrency: "SYP");

        await using var context = db.CreateContext();
        var materials = db.CreateMaterials(context);

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => materials.Update(router,
            new UpdateMaterialDto { Name = "راوتر ليري", PriceCurrency = "USD" }));
        OrdinalText.Has("أسعار البطاقة", exception.Message);

        await using (var untouched = db.CreateContext())
        {
            var card = await untouched.Products.SingleAsync(p => p.Id == router);
            Assert.Equal("SYP", GoodsPricing.Effective(card.PriceCurrency));
            Assert.Equal(130_000m, card.SellPrice);
        }

        // بتصريحٍ بأن السعرين كُتبا أصلاً بالدولار لا يُضربان في سعرٍ ثالث.
        var rewritten = await materials.Update(router, new UpdateMaterialDto
        {
            Name = "راوتر ليري",
            PriceCurrency = "USD",
            SellPrice = 9m,
            CostPrice = 7m,
            PricesRewritten = true
        });
        Assert.Equal("USD", rewritten.PriceCurrency);
        Assert.Equal(9m, rewritten.SellPrice);
        Assert.Equal(7m, rewritten.CostPrice);

        // وبسعرٍ صريحٍ يُحوَّل الرقمُ لا يُعاد تفسيرُه.
        var converted = await materials.Update(router, new UpdateMaterialDto
        {
            Name = "راوتر ليري",
            PriceCurrency = "SYP",
            PriceConversionRate = UsdToLira
        });
        Assert.Equal("SYP", converted.PriceCurrency);
        Assert.Equal(135_000m, converted.SellPrice);
        Assert.Equal(105_000m, converted.CostPrice);
    }

    [MySqlFact]
    public async Task Salary_CurrencyChange_WithoutRate_IsRefused_AndBlockedByOpenRun()
    {
        await using var db = await MoneyDb.CreateAsync();
        await db.SeedUsdRateAsync();
        await db.AddBoxAsync("CASH", "SYP", 0m);
        var employeeId = await db.AddEmployeeAsync("موظفٌ ليرِيّ", 800_000m, "SYP");

        await using var context = db.CreateContext();
        var hr = db.CreateHr(context);
        var employee = await context.Employees.SingleAsync(e => e.Id == employeeId);

        var rateless = await Assert.ThrowsAnyAsync<Exception>(() =>
            hr.ResolveSalaryAsync(employee, "USD", null, salariesRewritten: false, 53.33m));
        OrdinalText.Has("راتب", rateless.Message);

        var (currency, salary) = await hr.ResolveSalaryAsync(employee, "USD", UsdToLira,
            salariesRewritten: false, 800_000m);
        Assert.Equal("USD", currency);
        Assert.Equal(53.33m, salary);

        // أسطرُ المسير المفتوح جُمّدت بعملةٍ، فقلبُ العملة تحتها يترك صافياً بعملتين.
        await hr.GenerateRunAsync(DateTime.Today.Year, DateTime.Today.Month,
            new GeneratePayrollOptions { DeductForAbsence = false }, userId: 1);

        var openRun = await Assert.ThrowsAnyAsync<Exception>(() =>
            hr.ResolveSalaryAsync(employee, "USD", UsdToLira, salariesRewritten: true, 53.33m));
        OrdinalText.Has("مسير", openRun.Message);
    }

    [MySqlFact]
    public async Task UsdExpense_FromUsdBox_StampsLiraValueAndBooksLiraLedger()
    {
        await using var db = await MoneyDb.CreateAsync();
        await db.SeedUsdRateAsync();
        // صندوقُ المصروفات دولاريٌّ: الخمسون فيه خمسون دولاراً لا خمسون ألف ليرة.
        var expBox = await db.AddBoxAsync("EXP", "USD", 100m);

        int expenseId;
        await using (var context = db.CreateContext())
        {
            var created = await db.CreateExpenses(context).Create(new CreateExpenseDto
            {
                Amount = 50m,
                Reason = "صيانة برج",
                Category = "Equipment",
                CashBoxId = expBox
            }, userId: null);

            expenseId = created.Id;
            Assert.Equal("USD", created.Currency);
            Assert.Equal(UsdToLira, created.ExchangeRate);
            Assert.Equal(Lira(50m), created.BaseAmount);
        }

        await using (var verify = db.CreateContext())
        {
            var box = await verify.CashBoxes.SingleAsync(b => b.Id == expBox);
            Assert.Equal(50m, box.Balance);

            var movement = await verify.CashBoxTransactions.SingleAsync(t => t.ReferenceType == "Expense");
            Assert.Equal("USD", movement.Currency);
            Assert.Equal(50m, movement.Amount);
            Assert.Equal(Lira(50m), movement.BaseAmount);
            Assert.Equal(expenseId, movement.ReferenceId);

            // الدفترُ لا يرى إلا الليرة: خمسون دولاراً = سبعمةٍ وخمسين ألف ليرة في 5501
            // مقابلَ صندوق العملات الأجنبية، لا خمسون يجاورها في العمود نفسه.
            var entry = await LinePair(verify, $"AUTO-CBT-{movement.Id}");
            Assert.Equal(Lira(50m), entry.Debit["5501"]);
            Assert.Equal(Lira(50m), entry.Credit["1103"]);

            await AssertLedgerBalancedAsync(verify);
        }
    }

    [MySqlFact]
    public async Task LiraExpense_KeepsOneCurrency_WithNoRateInflation()
    {
        await using var db = await MoneyDb.CreateAsync();
        var expBox = await db.AddBoxAsync("EXP", "SYP", 1_000_000m);

        await using var context = db.CreateContext();
        var created = await db.CreateExpenses(context).Create(new CreateExpenseDto
        {
            Amount = 250_000m,
            Reason = "أجرة مولّد",
            Category = "Utilities",
            CashBoxId = expBox
        }, userId: null);

        // الليرةُ لا تُضرب بسعر: وسمُها ليرِيٌّ وسعرُها واحدٌ بحكم التعريف، فلو
        // تَقوَّمت بسعر الدولار لانصرف ربعُ المبلغ مرّتين.
        Assert.Equal("SYP", created.Currency);
        Assert.Equal(1m, created.ExchangeRate);
        Assert.Equal(250_000m, created.BaseAmount);

        await using var verify = db.CreateContext();
        var box = await verify.CashBoxes.SingleAsync(b => b.Id == expBox);
        Assert.Equal(750_000m, box.Balance);
        await AssertLedgerBalancedAsync(verify);
    }

    // ==================== أدوات القياس ====================

    private readonly record struct EntryPair(Dictionary<string, decimal> Debit, Dictionary<string, decimal> Credit);

    private static async Task<EntryPair> LinePair(AppDbContext context, string reference)
    {
        var entry = await context.JournalEntries
            .Include(e => e.Lines).ThenInclude(l => l.Account)
            .SingleAsync(e => e.ReferenceNumber == reference);

        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
        return new EntryPair(
            entry.Lines.Where(l => l.Debit > 0).ToDictionary(l => l.Account.Code, l => l.Debit),
            entry.Lines.Where(l => l.Credit > 0).ToDictionary(l => l.Account.Code, l => l.Credit));
    }

    private static async Task AssertLedgerBalancedAsync(AppDbContext context)
    {
        var debit = await context.JournalEntryLines.SumAsync(l => (decimal?)l.Debit) ?? 0m;
        var credit = await context.JournalEntryLines.SumAsync(l => (decimal?)l.Credit) ?? 0m;
        Assert.Equal(Math.Round(debit, 2), Math.Round(credit, 2));
    }

    private sealed class MoneyDb : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private bool _disposed;

        private MoneyDb(string adminConnectionString, string databaseName, string connectionString,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            ConnectionString = connectionString;
            Options = options;
            Secrets = secrets;
        }

        public string ConnectionString { get; }
        public DbContextOptions<AppDbContext> Options { get; }
        public SecretProtector Secrets { get; }

        public static async Task<MoneyDb> CreateAsync()
        {
            var serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")!;
            var adminBuilder = new MySqlConnectionStringBuilder(serverConnectionString) { Database = "" };
            var databaseName = $"shamstc_money_test_{Guid.NewGuid():N}";

            await using var admin = new MySqlConnection(adminBuilder.ToString());
            await admin.OpenAsync();
            await ExecuteAsync(admin,
                $"CREATE DATABASE `{databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");

            var builder = new MySqlConnectionStringBuilder(serverConnectionString) { Database = databaseName };
            var connectionString = builder.ToString();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString))
                .Options;
            var secrets = new SecretProtector(
                new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);
            var database = new MoneyDb(
                adminBuilder.ToString(), databaseName, connectionString, options, secrets);

            try
            {
                await using var context = database.CreateContext();
                await context.Database.EnsureCreatedAsync();
                await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();
                // دليلُ الحسابات يزرع صناديقَ عمله، والمحافظُ الإلكترونية جيوبُ قناةٍ
                // لا جيبُ نقدٍ: تُطفأ كي لا يتردّد الاختيارُ التلقائي بين صندوقين بدولارٍ واحد.
                var wallets = await context.CashBoxes
                    .Where(b => b.Code == "SHAMCASH" || b.Code == "SHAMCASH-USD")
                    .ToListAsync();
                foreach (var wallet in wallets) wallet.IsActive = false;
                await context.SaveChangesAsync();
                return database;
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateContext() => new(Options, Secrets);

        public BranchScopeService CreateBranches(AppDbContext context) =>
            new(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor());

        public AccountingService CreateAccounting(AppDbContext context) => new(context);

        public AuditService CreateAudit(AppDbContext context) =>
            new(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);

        public CashBoxService CreateCashBoxes(AppDbContext context) =>
            new(context, CreateAccounting(context), CreateBranches(context),
                NullLogger<CashBoxService>.Instance, CreateAudit(context));

        private StockService CreateStock(AppDbContext context) => new(context, CreateBranches(context));

        public SalesInvoiceService CreateSalesInvoices(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateStock(context), CreateAccounting(context),
                NullLogger<SalesInvoiceService>.Instance, CreateBranches(context), CreateAudit(context));

        public MaterialService CreateMaterials(AppDbContext context) =>
            new(context, CreateStock(context), CreateBranches(context), CostWitnessKit.For(context));

        public HrService CreateHr(AppDbContext context) =>
            new(context, CreateAudit(context), CreateCashBoxes(context));

        public ExpenseService CreateExpenses(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateAudit(context), CreateBranches(context));

        public async Task SeedUsdRateAsync(decimal rate = UsdToLira, DateTime? effectiveDate = null)
        {
            await using var context = CreateContext();
            context.ExchangeRates.Add(new ExchangeRate
            {
                Currency = "USD",
                Rate = rate,
                EffectiveDate = effectiveDate ?? DateTime.Today,
                Source = "Manual",
                CreatedBy = "test"
            });
            await context.SaveChangesAsync();
        }

        public async Task<int> AddBoxAsync(string code, string currency, decimal balance)
        {
            await using var context = CreateContext();
            // الرمزُ فريدٌ في الجدول، ودليلُ الحسابات يزرع صناديقَه بنفس الرموز:
            // من كان موجوداً يُضبط لا يُكرَّر، وإلا صار الاختيارُ التلقائي بين جيبين.
            var box = await context.CashBoxes.FirstOrDefaultAsync(b => b.Code == code)
                      ?? context.CashBoxes.Add(new CashBox
                      {
                          Code = code,
                          Name = code,
                          CreatedAt = DateTime.Now
                      }).Entity;
            box.Name = code;
            box.Currency = currency;
            box.Balance = balance;
            box.IsActive = true;
            await context.SaveChangesAsync();
            return box.Id;
        }

        public async Task<int> AddProductAsync(string name, decimal sell, decimal cost, int qty, string priceCurrency)
        {
            await using var context = CreateContext();
            var product = new Product
            {
                Code = name,
                Name = name,
                Unit = "قطعة",
                CostPrice = cost,
                SellPrice = sell,
                PriceCurrency = priceCurrency,
                Quantity = qty,
                IsActive = true,
                CreatedAt = DateTime.Now
            };
            context.Products.Add(product);
            await context.SaveChangesAsync();
            return product.Id;
        }

        public async Task<int> AddEmployeeAsync(string fullName, decimal salary, string salaryCurrency)
        {
            await using var context = CreateContext();
            var employee = new Employee
            {
                FullName = fullName,
                BaseSalary = salary,
                SalaryCurrency = salaryCurrency,
                Status = "Active",
                HireDate = DateTime.Today.AddYears(-1),
                CreatedAt = DateTime.Now
            };
            context.Employees.Add(employee);
            await context.SaveChangesAsync();
            return employee.Id;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await using var cleanup = new MySqlConnection(_adminConnectionString);
            await cleanup.OpenAsync();
            await ExecuteAsync(cleanup, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL multi-currency tests.";
        }
    }
}
