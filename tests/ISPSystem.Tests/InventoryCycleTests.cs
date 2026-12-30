using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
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
/// دورةُ المخزونِ والمشترياتِ من الرفِّ إلى المرتجعِ على قاعدةٍ رميةٍ معزولة:
/// استلامُ فاتورةِ شراءٍ ← صرفُ فاتورةِ بيعٍ ← ارتجاع ← تحويلٌ بين رفّين ← تسويةُ جرد ←
/// ترميمُ انحراف. القاعدةُ التي تُختبَر هنا واحدةٌ لا استثناءاتٍ لها: بطاقةُ المادةِ
/// هي الإجمالي، ومجموعُ الرفوفِ يساويها، وكلُّ فرقٍ سطرٌ في سجلٍّ لا يُمحى.
/// كلُّ رقمٍ يُقرأُ بعدَ سياقٍ جديدٍ من القاعدة، لا من رسالةِ نجاح.
/// </summary>
public class InventoryCycleTests
{
    private const decimal UsdToLira = 15000m;

    [MySqlFact]
    public async Task MainWarehouse_IsBuiltOnceAndDuplicateCodesAreRefused()
    {
        await using var db = await StockPlate.CreateAsync();

        await using var context = db.CreateContext();
        var first = await db.CreateStock(context).GetMainWarehouseAsync();
        var second = await db.CreateStock(context).GetMainWarehouseAsync();

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(StockPlate.MainCode, first.Code);
        Assert.Equal(1, await context.Warehouses.CountAsync(w => w.IsMain));

        await db.CreateStock(context).CreateWarehouseAsync(new CreateWarehouseDto
        {
            Code = "BR-RIF",
            Name = "رفٌّ خارجيّ",
            Notes = "مستودعُ اختبار"
        });

        var duplicate = await Record.ExceptionAsync(async () =>
            await db.CreateStock(db.CreateContext()).CreateWarehouseAsync(new CreateWarehouseDto
            {
                Code = "br-rif",
                Name = "رفٌّ مكرَّر"
            }));

        Assert.NotNull(duplicate);
        Assert.Equal(2, await context.Warehouses.CountAsync());
    }

    [MySqlFact]
    public async Task ReceiptIssueAndReturn_KeepCardShelvesAndHistoryInAgreement()
    {
        await using var db = await StockPlate.CreateAsync();

        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("مقسِمٌ لاسلكي", cost: 100m, sell: 140m);
        var liraBox = await db.AddBoxAsync("PUR", "SYP", 500_000m);

        int receiptId;
        await using (var context = db.CreateContext())
        {
            var created = await db.CreatePurchaseInvoices(context).Create(new CreatePurchaseInvoiceDto
            {
                SupplierName = "مورّدُ الاختبار",
                Currency = "SYP",
                ExchangeRate = 1m,
                PaymentStatus = "Paid",
                PaidAmount = 1_000m,
                CashBoxId = liraBox,
                WarehouseId = main,
                Items = new List<PurchaseInvoiceItemDto>
                {
                    new() { ProductId = productId, Quantity = 10m, UnitCost = 100m }
                }
            }, userId: null);
            receiptId = created.Id;
        }

        await using (var after = db.CreateContext())
        {
            Assert.Equal(10, (await after.Products.SingleAsync(p => p.Id == productId)).Quantity);
            Assert.Equal(10, (await after.ProductStocks.SingleAsync(s => s.ProductId == productId)).Quantity);

            var inbound = await after.MaterialMovements
                .Where(m => m.ProductId == productId && m.ReferenceType == "PurchaseInvoice" && m.ReferenceId == receiptId)
                .ToListAsync();
            Assert.Single(inbound);
            Assert.Equal("In", inbound[0].Direction);
            Assert.Equal(10, inbound[0].BalanceAfter);
            Assert.Equal(499_000m, (await after.CashBoxes.SingleAsync(b => b.Id == liraBox)).Balance);
        }

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            var sold = await db.CreateSalesInvoices(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "مشتركُ الاختبار",
                Currency = "SYP",
                ExchangeRate = 1m,
                PaymentStatus = "Paid",
                PaidAmount = 560m,
                CashBoxId = liraBox,
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = productId, Quantity = 4m, UnitPrice = 140m }
                }
            }, userId: null);
            invoiceId = sold.Id;
        }

        await using (var after = db.CreateContext())
        {
            Assert.Equal(6, (await after.Products.SingleAsync(p => p.Id == productId)).Quantity);
            Assert.Equal(6, (await after.ProductStocks.SumAsync(s => (int?)s.Quantity) ?? 0));

            var outbound = await after.MaterialMovements
                .Where(m => m.ProductId == productId && m.ReferenceType == "SalesInvoice" && m.ReferenceId == invoiceId)
                .ToListAsync();
            Assert.Single(outbound);
            Assert.Equal("Out", outbound[0].Direction);
            Assert.Equal(6, outbound[0].BalanceAfter);
        }

        // الارتجاعُ حركةٌ معاكسةٌ بنفس المرجع، لا محوٌ للوثيقة: السجلُّ يبقى شرحاً للرقم.
        // والفاتورةُ هنا على الدفترِ (حرَّكتْ رفّاً وقُبِضَ لها مالٌ)، فنقضُها لا يمرُّ إلا
        // بسببٍ يُنسبُ إليه. حارسُ الحذفِ مُثبتٌ وحدَهُ في InvoiceDeletionGuardTests.cs.
        // والسببُ هنا لعبورِ الحارسِ لا موضوعُ هذا الاختبارِ.
        await using (var context = db.CreateContext())
        {
            Assert.True(await db.CreateSalesInvoices(context)
                .Delete(invoiceId, userId: null, reason: "تصحيحُ فاتورةٍ أُدخِلَتْ سهواً"));
        }

        await using (var after = db.CreateContext())
        {
            Assert.Equal(10, (await after.Products.SingleAsync(p => p.Id == productId)).Quantity);
            Assert.Equal(10, (await after.ProductStocks.SingleAsync(s => s.ProductId == productId)).Quantity);
            Assert.Null(await after.SalesInvoices.FirstOrDefaultAsync(i => i.Id == invoiceId));

            var reversed = await after.MaterialMovements
                .Where(m => m.ProductId == productId && m.ReferenceType == "SalesInvoiceCancel")
                .ToListAsync();
            Assert.Single(reversed);
            Assert.Equal("In", reversed[0].Direction);
            Assert.Equal(4, reversed[0].Quantity);
            Assert.Equal(invoiceId, reversed[0].ReferenceId);

            // التاريخُ لا يُمحى: حركةُ الصرفِ الأصليةُ باقيةٌ بجانبِ عكسِها. المرجعُ
            // يُقرأ مع نوعِهِ دائماً: رقمُ الفاتورةٍ يتكرّرُ بين الشراءِ والبيعِ لأن
            // لكلٍّ جدولَهُ، فبلا النوعِ تُحسَبُ حركةُ الشراءِ ضمن تاريخِ البيع.
            Assert.Equal(2, await after.MaterialMovements.CountAsync(m => m.ProductId == productId
                && m.ReferenceId == invoiceId
                && (m.ReferenceType == "SalesInvoice" || m.ReferenceType == "SalesInvoiceCancel")));
            Assert.True(await after.MaterialMovements.AnyAsync(m => m.ProductId == productId
                && m.ReferenceType == "PurchaseInvoice" && m.ReferenceId == receiptId));
        }

        await using (var context = db.CreateContext())
        {
            // الاستلامُ أدخلَ بضاعةً ودفعَ ثمنَها: على الدفترِ أثرٌ، فنقضُهُ بسببٍ لا بصمتٍ.
            Assert.True(await db.CreatePurchaseInvoices(context)
                .Delete(receiptId, userId: null, reason: "تصحيحُ استلامٍ أُدخِلَ سهواً"));
        }

        await using (var verify = db.CreateContext())
        {
            Assert.Equal(0, (await verify.Products.SingleAsync(p => p.Id == productId)).Quantity);
            Assert.Equal(0, await verify.ProductStocks.SumAsync(s => (int?)s.Quantity) ?? 0);
            Assert.Equal(4, await verify.MaterialMovements.CountAsync(m => m.ProductId == productId));
        }
    }

    [MySqlFact]
    public async Task Transfer_MovesShelvesNotTheTotal_AndUndoRestoresBothShelves()
    {
        await using var db = await StockPlate.CreateAsync();

        var main = await db.MainWarehouseIdAsync();
        var remote = await db.AddWarehouseAsync("BR-HM", "رفُّ حمص");
        var productId = await db.AddMaterialAsync("كيبةُ أوبتيك", cost: 20m, sell: 35m);

        await using (var context = db.CreateContext())
            await db.SeedStockAsync(context, productId, main, 9);

        TransferDto transfer;
        await using (var context = db.CreateContext())
        {
            transfer = await db.CreateStock(context).TransferAsync(new TransferStockDto
            {
                FromWarehouseId = main,
                ToWarehouseId = remote,
                Notes = "تحويلٌ للاختبار",
                Items = new List<TransferLineDto> { new() { ProductId = productId, Quantity = 4 } }
            }, userId: null);
        }

        await using (var after = db.CreateContext())
        {
            // التحويلُ يُعيدُ التوزيعَ لا الإجمالي: لولا ذلك لتضاعفت الكميةُ في البطاقة.
            Assert.Equal(9, (await after.Products.SingleAsync(p => p.Id == productId)).Quantity);
            Assert.Equal(5, (await after.ProductStocks.SingleAsync(s => s.WarehouseId == main)).Quantity);
            Assert.Equal(4, (await after.ProductStocks.SingleAsync(s => s.WarehouseId == remote)).Quantity);

            var moved = await after.MaterialMovements
                .Where(m => m.ReferenceType == "Transfer" && m.ReferenceId == transfer.Id)
                .OrderBy(m => m.Id)
                .ToListAsync();
            Assert.Equal(new[] { "Out", "In" }, moved.Select(m => m.Direction));
            Assert.Equal(new[] { 5m, 4m }, moved.Select(m => m.BalanceAfter));
        }

        await using (var context = db.CreateContext())
        {
            var undone = await db.CreateStock(context).UndoTransferAsync(transfer.Id, "موظفُ الاختبار");
            Assert.Equal("Reverted", undone.Status);
        }

        await using (var after = db.CreateContext())
        {
            Assert.Equal(9, (await after.Products.SingleAsync(p => p.Id == productId)).Quantity);
            Assert.Equal(9, (await after.ProductStocks.SingleAsync(s => s.WarehouseId == main)).Quantity);
            Assert.Equal(0, (await after.ProductStocks.SingleAsync(s => s.WarehouseId == remote)).Quantity);
            Assert.Equal(2, await after.MaterialMovements.CountAsync(m => m.ReferenceType == "TransferUndo"));

            var again = await Record.ExceptionAsync(async () =>
                await db.CreateStock(db.CreateContext()).UndoTransferAsync(transfer.Id, "موظفُ الاختبار"));
            Assert.NotNull(again);
        }
    }

    [MySqlFact]
    public async Task Oversell_IsRefusedAndLeavesNoPartialMovementOrShelfChange()
    {
        await using var db = await StockPlate.CreateAsync();

        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("عدادُ طاقة", cost: 5m, sell: 9m);
        await using (var context = db.CreateContext())
            await db.SeedStockAsync(context, productId, main, 2);

        var error = await Record.ExceptionAsync(async () =>
        {
            await using var context = db.CreateContext();
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            await db.CreateStock(context).PostAsync(new StockPosting
            {
                Product = product,
                WarehouseId = main,
                Direction = "Out",
                Quantity = 5,
                ReferenceType = "Manual",
                Notes = "صرفٌ يفوق الرفّ"
            });
            await context.SaveChangesAsync();
        });

        Assert.NotNull(error);
        OrdinalText.Has("الكمية غير كافية", error.Message);

        await using (var verify = db.CreateContext())
        {
            // الرفضُ كاملٌ لا جزئيّ: لا حركةَ ولا نقصَ رفٍّ ولا عبثَ بالبطاقة.
            Assert.Equal(0, await verify.MaterialMovements.CountAsync(m => m.ReferenceType == "Manual"));
            Assert.Equal(2, (await verify.ProductStocks.SingleAsync(s => s.ProductId == productId)).Quantity);
            Assert.Equal(2, (await verify.Products.SingleAsync(p => p.Id == productId)).Quantity);
        }
    }

    [MySqlFact]
    public async Task Stocktake_WritesAnAdjustmentMovementInsteadOfSilentEdit()
    {
        await using var db = await StockPlate.CreateAsync();

        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("مُوسيعُ إشارة", cost: 12m, sell: 20m);
        await using (var context = db.CreateContext())
            await db.SeedStockAsync(context, productId, main, 8);

        await using (var context = db.CreateContext())
        {
            await db.CreateMaterials(context).AdjustStock(productId, new AdjustStockDto
            {
                Mode = "Set",
                Quantity = 5,
                WarehouseId = main,
                Notes = "جردُ نهايةِ الشهر"
            }, userId: null);
        }

        await using (var after = db.CreateContext())
        {
            Assert.Equal(5, (await after.Products.SingleAsync(p => p.Id == productId)).Quantity);
            Assert.Equal(5, (await after.ProductStocks.SingleAsync(s => s.WarehouseId == main)).Quantity);

            // بابُ البطاقةِ لا بابُ شاشةِ المطابقةِ: تسويةٌ من البطاقةِ لا تُرحِّلُ قيداً،
            // فاسمُ «تسويةِ جردٍ» الذي سياسةُهُ 1501 مقابلَ 1201 كانَ يخبّئُ الفجوةَ.
            var adjustment = Assert.Single(await after.MaterialMovements
                .Where(m => m.ReferenceType == "CardAdjust").ToListAsync());
            Assert.Equal("Out", adjustment.Direction);
            Assert.Equal(3, adjustment.Quantity);
            Assert.Equal(5, adjustment.BalanceAfter);
            // البطاقةُ ليريّةٌ، فسطرُها ليرةٌ لا سكوتٌ: رقمٌ أُخِذَ من البطاقةِ يُشهَدُ
            // بعملةِ البطاقةِ، ومن قرأَ الفراغَ ليرةً أضاعَ الشاهدَ لا الرقمَ وحدَهُ.
            var card = await after.Products.SingleAsync(p => p.Id == productId);
            Assert.Equal("SYP", card.PriceCurrency);
            Assert.Equal("SYP", adjustment.CostCurrency);
            OrdinalText.Has("جرد", adjustment.Notes);
        }
    }

    [MySqlFact]
    public async Task DriftedShelf_IsReportedThenRepairedWithADocumentedMovement()
    {
        await using var db = await StockPlate.CreateAsync();

        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("لوحةُ تغذية", cost: 30m, sell: 44m);
        await using (var context = db.CreateContext())
            await db.SeedStockAsync(context, productId, main, 6);

        // انحرافٌ صناعيٌّ بيدٍ خارجَ النظام: رفٌّ زادَ سطرُه بلا حركةٍ تشرحه.
        await db.ExecuteAsync($"UPDATE ProductStocks SET Quantity = 9 WHERE ProductId = {productId}");

        await using (var dry = db.CreateContext())
        {
            var report = await db.CreateStock(dry).ReconcileAsync(apply: false);
            Assert.False(report.Applied);
            Assert.True(report.Drifted >= 1, "انحرافٌ مزروعٌ لم يُكتَشَف");
            Assert.Equal(6, (await db.CreateContext().Products.SingleAsync(p => p.Id == productId)).Quantity);
        }

        // صافيُ السجلِ قبلَ الترميمِ هو الشاهدُ الذي يجبُ ألّا يتغيّر: الانحرافُ في الرفِّ
        // وحده، فلا يبرّرُ تحريكُ البطاقةِ أن تدخلَ البضاعةُ أو تخرجَ مرةً أخرى.
        decimal netBefore;
        await using (var witness = db.CreateContext())
            netBefore = await LedgerNetAsync(witness, productId);

        await using (var apply = db.CreateContext())
        {
            var report = await db.CreateStock(apply).ReconcileAsync(apply: true);
            Assert.True(report.Applied);
            Assert.True(report.Repaired >= 1);
        }

        await using (var after = db.CreateContext())
        {
            var card = (await after.Products.SingleAsync(p => p.Id == productId)).Quantity;
            var shelves = await after.ProductStocks.Where(s => s.ProductId == productId).SumAsync(s => (int?)s.Quantity) ?? 0;
            Assert.Equal(card, shelves);

            // الضلعُ الثالثُ للثالوثِ لا بطاقةٌ ورفٌّ فقط: صافيُ الحركاتِ يساوي الرفَّ،
            // ولو اختلفا لعادَ الجردُ يرمّمُ نفسَ الرقمِ في كلِّ جولةٍ بلا نهاية.
            var net = await LedgerNetAsync(after, productId);
            Assert.Equal(netBefore, net);
            Assert.Equal(card, net);

            // الترميمُ يتركُ أثرينِ متقابلينِ لا سطراً واحداً: الأولُ يُنزلُ الرفَّ إلى
            // البطاقةِ، والثانيُ يعيدُ عدَّادَ السجلِ إلى الرصيدِ الصحيحِ بعدَ الإنزال.
            // سطرٌ واحدٌ كان سيُخلفُ فجوةً (السجلُ ٣ والرفُّ ٦) تُكتَشَفُ في كلِّ جردٍ بعدها.
            var repair = await after.MaterialMovements
                .Where(m => m.ReferenceType == "Reconcile" && m.ProductId == productId).ToListAsync();
            Assert.Equal(new[] { "In", "Out" }, repair.Select(m => m.Direction).OrderBy(d => d));
            Assert.All(repair, m => Assert.Equal(3, m.Quantity));
            Assert.All(repair, m => Assert.Equal(6, m.BalanceAfter));
            Assert.All(repair, m => Assert.False(string.IsNullOrWhiteSpace(m.Notes)));
        }

        // الجردُ مُكرَّرٌ لا مُتراكم: بعدَ الترميمِ لا منحرفَ يبقى، فلا حركةَ ثانيةَ ولا رقمٌ يتضخّم.
        await using (var again = db.CreateContext())
        {
            var report = await db.CreateStock(again).ReconcileAsync(apply: true);
            Assert.Equal(0, report.Drifted);
            Assert.Equal(0, report.Repaired);
            Assert.Equal(2, await again.MaterialMovements.CountAsync(m =>
                m.ReferenceType == "Reconcile" && m.ProductId == productId));
            Assert.Equal(netBefore, await LedgerNetAsync(again, productId));
        }
    }

    private static async Task<decimal> LedgerNetAsync(AppDbContext context, int productId)
    {
        var rows = await context.MaterialMovements.AsNoTracking()
            .Where(m => m.ProductId == productId)
            .Select(m => new { m.Direction, m.Quantity })
            .ToListAsync();
        return rows.Sum(r => r.Direction == "In" ? r.Quantity : -r.Quantity);
    }

    [MySqlFact]
    public async Task DeletingMaterialWithHistory_DisablesItAndKeepsEveryMovementReadable()
    {
        await using var db = await StockPlate.CreateAsync();

        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("مِقرِنٌ جداري", cost: 40m, sell: 65m);
        await using (var context = db.CreateContext())
            await db.SeedStockAsync(context, productId, main, 4);

        await using (var context = db.CreateContext())
        {
            await db.CreateStock(context).ManualMovementAsync(new ManualStockDto
            {
                ProductId = productId,
                WarehouseId = main,
                Direction = "Out",
                Quantity = 1,
                Notes = "عطلٌ في المخزن"
            }, userId: null);
        }

        // الحذفُ طلبٌ لا وعدٌ بمحوِ الصفّ: مادةٌ لها حركةٌ تُعطَّلُ وتبقى، لأن محوَها كان
        // سينفجرُ بحاجزِ المفتاحِ الأجنبي — أو أسوأ، كان سيجرُّ السجلَّ الذي يشرحُه معه.
        await using (var context = db.CreateContext())
            Assert.True(await db.CreateMaterials(context).Delete(productId));

        await using (var after = db.CreateContext())
        {
            var kept = await after.Products.SingleAsync(p => p.Id == productId);
            Assert.False(kept.IsActive);
            Assert.Equal(3, kept.Quantity);
            Assert.Equal(3, await after.ProductStocks.Where(s => s.ProductId == productId)
                .SumAsync(s => (int?)s.Quantity) ?? 0);
            Assert.Equal(2, await after.MaterialMovements.CountAsync(m => m.ProductId == productId));
            Assert.Equal(new[] { "In", "Out" }, (await after.MaterialMovements
                .Where(m => m.ProductId == productId).OrderBy(m => m.Id).ToListAsync())
                .Select(m => m.Direction));
        }

        // التعطيلُ بابٌ ذو وجهين: ما لم تلمسهُ يدٌ يُمحى فعلاً، فلا تتراكم في قوائمِ
        // الجردِ موادُ لم تُنشأ لها حركةٌ ولا فاتورةٌ ولا ثمنٌ قطّ.
        var freshId = await db.AddMaterialAsync("كابلٌ لم يُستعمل", cost: 0m, sell: 9m);
        await using (var context = db.CreateContext())
            Assert.True(await db.CreateMaterials(context).Delete(freshId));

        await using (var after = db.CreateContext())
        {
            Assert.Null(await after.Products.FirstOrDefaultAsync(p => p.Id == freshId));
            Assert.Equal(0, await after.MaterialMovements.CountAsync(m => m.ProductId == freshId));
        }

        // ورقَةٌ لم تخرجْ من رفٍّ لكنها سُجِّلَ ثمنُها: السجلُّ يسمِّي اليدَ والتاريخَ،
        // فمحوُ البطاقةِ يترُكُ شاهدةً تتدلّى على رقمٍ لا بطاقةَ لهُ. العلةُ ليست الحركةَ
        // بل الشاهدَ، لذا تُعطَّلُ كما تُعطَّلُ ذاتُ الحركةِ.
        var pricedId = await db.AddMaterialAsync("راوترٌ بثمنٍ لم يبعْ", cost: 40m, sell: 100m);
        await using (var context = db.CreateContext())
            Assert.True(await db.CreateMaterials(context).Delete(pricedId));

        await using (var after = db.CreateContext())
        {
            var keptPriced = await after.Products.SingleAsync(p => p.Id == pricedId);
            Assert.False(keptPriced.IsActive);
            Assert.Equal(1, await after.CostChangeEntries.CountAsync(e => e.ProductId == pricedId));
        }
    }

    // ==================== القاعدةُ الرمية ====================

    private sealed class StockPlate : IAsyncDisposable
    {
        public const string MainCode = "MAIN";

        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private bool _disposed;

        private StockPlate(string adminConnectionString, string databaseName, string connectionString,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            Options = options;
            Secrets = secrets;
        }

        public DbContextOptions<AppDbContext> Options { get; }
        public SecretProtector Secrets { get; }

        public static async Task<StockPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_stock_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection,
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var plate = new StockPlate(
                admin.ToString(),
                name,
                connectionString,
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)).Options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
                await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();

                // دليلُ الحسابات يزرع جيوبَ محافظَ إلكترونية: تُطفأ كي يبقى النقدُ هو الصندوق.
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

        public MaterialService CreateMaterials(AppDbContext context) =>
            new(context, CreateStock(context), CreateBranches(context), CostWitnessKit.For(context));

        public PurchaseInvoiceService CreatePurchaseInvoices(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateStock(context), CreateAccounting(context),
                NullLogger<PurchaseInvoiceService>.Instance, CreateBranches(context), CreateAudit(context),
                CostWitnessKit.For(context));

        public SalesInvoiceService CreateSalesInvoices(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateStock(context), CreateAccounting(context),
                NullLogger<SalesInvoiceService>.Instance, CreateBranches(context), CreateAudit(context));

        public async Task<int> MainWarehouseIdAsync()
        {
            await using var context = CreateContext();
            return (await CreateStock(context).GetMainWarehouseAsync()).Id;
        }

        public async Task<int> AddWarehouseAsync(string code, string name)
        {
            await using var context = CreateContext();
            return (await CreateStock(context).CreateWarehouseAsync(new CreateWarehouseDto
            {
                Code = code,
                Name = name
            })).Id;
        }

        public async Task<int> AddMaterialAsync(string name, decimal cost, decimal sell)
        {
            await using var context = CreateContext();
            return (await CreateMaterials(context).Create(new CreateMaterialDto
            {
                Code = name,
                Name = name,
                Unit = "قطعة",
                Category = "شبكات",
                CostPrice = cost,
                SellPrice = sell,
                PriceCurrency = "SYP",
                Quantity = 0,
                IsActive = true
            })).Id;
        }

        public async Task<int> AddBoxAsync(string code, string currency, decimal balance)
        {
            await using var context = CreateContext();
            var box = await context.CashBoxes.FirstOrDefaultAsync(b => b.Code == code)
                      ?? context.CashBoxes.Add(new CashBox
                      {
                          Code = code,
                          Name = code,
                          CreatedAt = DateTime.Now
                      }).Entity;
            box.Currency = currency;
            box.Balance = balance;
            box.IsActive = true;
            await context.SaveChangesAsync();
            return box.Id;
        }

        /// <summary>رصيدٌ افتتاحيٌّ مكتوبٌ من الطريقِ الشرعيِّ وحده: حركةٌ في السجلِّ ورقمٌ على الرفّ.</summary>
        public async Task SeedStockAsync(AppDbContext context, int productId, int warehouseId, int quantity)
        {
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            await CreateStock(context).PostAsync(new StockPosting
            {
                Product = product,
                WarehouseId = warehouseId,
                Direction = "In",
                Quantity = quantity,
                ReferenceType = "Opening",
                UnitCost = product.CostPrice,
                CostCurrency = Helpers.GoodsPricing.Effective(product.PriceCurrency),
                Notes = "رصيدُ افتتاحيٌّ للاختبار"
            });
            await context.SaveChangesAsync();
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new MySqlConnection(
                new MySqlConnectionStringBuilder(_adminConnectionString) { Database = _databaseName }.ToString());
            await connection.OpenAsync();
            await ExecuteAsync(connection, sql);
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

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL inventory-cycle tests.";
        }
    }
}
