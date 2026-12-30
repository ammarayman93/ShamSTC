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
/// من محَا مستنداً محَا شاهدَهُ: الحارسُ الذي يمانعُ في حذفِ فاتورةٍ تركَتْ سطراً في
/// الدفترِ، ولا يمانعُ في مسودَةٍ لم يقرَأْها رقمٌ (#19/٥).
///
/// البابُ في هذا التطبيقِ هو الحذفُ نفسُهُ: لا حالةَ «ملغاةٌ» على الرأسِ ولا بابَ
/// للارتجاعِ، فالمنعُ المطلقُ يترُكُ الغلطَ الحقيقيَّ معلَّقاً بلا قرارٍ. لذا يرفضُ
/// الحارسُ اليدَ الصامتةَ ويقبلُ اليدَ التي سمَّتْ سببَها، ويكتبُ السببَ حيثُ يُقرَأُ
/// بعدَ شهرٍ: في سطرِ الحركةِ المعاكسةِ الذي لا يُمحى، وفي سجلِّ التدقيقِ.
///
/// والأهمُّ من الرفضِ نفسِهِ ألّا يمسَّ شيئاً: رافضٌ عَكَسَ رفّاً ثم تُرِكَ معكوساً
/// أفشو من الحذفِ لا أنظفُ منهُ، فطبقاتُ الدفترِ تُعَدُّ قبلَ الرفضِ وبعدَهُ ويتثبَّتُ
/// تساويُها سطراً سطراً.
/// </summary>
public class InvoiceDeletionGuardTests
{
    private const string StatedReason = "تصحيحُ إدخالٍ: المستندُ كُتِبَ مرتينِ";

    [MySqlFact]
    public async Task AnInvoiceThatMovedShelvesAndBoxesRefusesABlindEraserAndTouchesNothing()
    {
        await using var db = await GuardPlate.CreateAsync();
        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("مقسِمٌ لاسلكي", cost: 100m, sell: 140m);
        var box = await db.AddBoxAsync("SALES", "SYP", 500_000m);
        await db.AddReceiptAsync(productId, main, box, 10m, 100m, 1_000m);
        var invoiceId = await db.AddSaleAsync(productId, box, 4m, 140m, 560m);

        int journalsBefore, movementsBefore;
        decimal cardBefore, boxBefore;
        await using (var witness = db.CreateContext())
        {
            // الطبقاتُ موجودةٌ فعلاً قبلَ الاختبارِ، وإلا كانَ الرافضُ شاهداً على غيابٍ لا
            // على حارسٍ: رفٌّ تحركَ، وصندوقٌ قبضَ، وقيدُ تكلفةٍ رُحِّلَ.
            journalsBefore = await witness.JournalEntries.CountAsync();
            movementsBefore = await witness.MaterialMovements.CountAsync();
            cardBefore = (await witness.Products.SingleAsync(p => p.Id == productId)).Quantity;
            boxBefore = (await witness.CashBoxes.SingleAsync(b => b.Id == box)).Balance;
            Assert.True(await witness.JournalEntries.AnyAsync(e => e.ReferenceNumber == $"AUTO-COGS-{invoiceId}"),
                "لا قيدَ تكلفةٍ للفاتورةِ — الصحنُ لم يُرحِّلْ، فلا طبقةَ دفترٍ تُسمّى.");
        }

        await using (var context = db.CreateContext())
        {
            var blind = await Record.ExceptionAsync(async () =>
                await db.CreateSalesInvoices(context).Delete(invoiceId, userId: null));
            Assert.NotNull(blind);
            OrdinalText.Has("حركاتُ مخزونٍ", blind.Message);
            OrdinalText.Has("قيودُ دفترٍ", blind.Message);
            OrdinalText.Has("حركاتُ صناديقَ", blind.Message);

            // فراغٌ موقَّعٌ ليس توقياً: الشاشةُ التي ترسلُ سبباً بلا حرفٍ تُحسَبُ عندَ الصمتِ.
            var spaces = await Record.ExceptionAsync(async () =>
                await db.CreateSalesInvoices(context).Delete(invoiceId, userId: null, reason: "   "));
            Assert.NotNull(spaces);
        }

        await using (var after = db.CreateContext())
        {
            // الرفضُ لم يمسَّ رقماً: لا عكسَ رفٍّ، ولا حركةَ صندوقٍ، ولا قيدَ معكوسٍ.
            Assert.NotNull(await after.SalesInvoices.FirstOrDefaultAsync(i => i.Id == invoiceId));
            Assert.Equal(cardBefore, (await after.Products.SingleAsync(p => p.Id == productId)).Quantity);
            Assert.Equal(boxBefore, (await after.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
            Assert.Equal(journalsBefore, await after.JournalEntries.CountAsync());
            Assert.Equal(movementsBefore, await after.MaterialMovements.CountAsync());
            Assert.Equal(0, await after.MaterialMovements.CountAsync(
                m => m.ReferenceType == "SalesInvoiceCancel" && m.ReferenceId == invoiceId));

            // والرافضُ يُشهَدُ عليهِ: «من حاولَ محوَ أثبَتَةٍ؟» سؤالٌ يُطرَحُ بعدَ شهرٍ،
            // وحالةُ Denied وحدَها ما ترفعُ السطرَ إلى شاشةِ الفشلِ.
            var denied = await after.AuditLogs
                .Where(a => a.Action == "InvoiceDeleteRefused" && a.Entity == "SalesInvoice"
                            && a.EntityId == invoiceId)
                .Select(a => new { a.Outcome, a.Details }).ToListAsync();
            Assert.Equal(2, denied.Count);
            Assert.All(denied, d =>
            {
                Assert.Equal("Denied", d.Outcome);
                OrdinalText.Has("والسببُ لم يُسمَّ", d.Details);
                OrdinalText.Has("حركاتُ مخزونٍ", d.Details);
            });
        }
    }

    [MySqlFact]
    public async Task ANamedReasonDeletesAndStampsItsOwnHandIntoEveryRowThatSurvivesIt()
    {
        await using var db = await GuardPlate.CreateAsync();
        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("مودمُ الأليافِ", cost: 60m, sell: 95m);
        var box = await db.AddBoxAsync("SALES", "SYP", 200_000m);
        await db.AddReceiptAsync(productId, main, box, 8m, 60m, 480m);
        var invoiceId = await db.AddSaleAsync(productId, box, 3m, 95m, 285m);

        await using (var context = db.CreateContext())
            Assert.True(await db.CreateSalesInvoices(context)
                .Delete(invoiceId, userId: null, reason: StatedReason));

        await using (var after = db.CreateContext())
        {
            Assert.Null(await after.SalesInvoices.FirstOrDefaultAsync(i => i.Id == invoiceId));

            // السطرُ المعاكسُ لا يُمحى أبداً، فهو الحاملُ الذي يصلحُ للسؤالِ بعدَ عامٍ:
            // أيُّ فاتورةٍ لُغِيَتْ، ولماذا، ومَنِ الذي أمرَ.
            var reversal = Assert.Single(await after.MaterialMovements
                .Where(m => m.ReferenceType == "SalesInvoiceCancel" && m.ReferenceId == invoiceId)
                .ToListAsync());
            OrdinalText.Has("سببُ الحذفِ", reversal.Notes);
            OrdinalText.Has(StatedReason, reversal.Notes);

            var witness = await after.AuditLogs
                .Where(a => a.Action == "InvoiceDeleteOverridden" && a.Entity == "SalesInvoice"
                            && a.EntityId == invoiceId)
                .Select(a => new { a.Outcome, a.Details }).ToListAsync();
            var stamped = Assert.Single(witness);
            Assert.Equal("Success", stamped.Outcome);
            OrdinalText.Has(StatedReason, stamped.Details);
            OrdinalText.Has("حركاتُ مخزونٍ", stamped.Details);
        }
    }

    [MySqlFact]
    public async Task AReceiptWithAPayableJournalIsNotErasedInSilenceEither()
    {
        await using var db = await GuardPlate.CreateAsync();
        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("لوحةُ تغذيةٍ", cost: 90m, sell: 120m);
        var box = await db.AddBoxAsync("PUR", "SYP", 500_000m);
        var receiptId = await db.AddReceiptAsync(productId, main, box, 10m, 100m, 400m);

        await using (var witness = db.CreateContext())
            Assert.True(await witness.JournalEntries.AnyAsync(e => e.ReferenceNumber == $"AUTO-PUR-{receiptId}"),
                "لا قيدَ موردونَ للاستلامِ — الصحنُ لم يُرحِّلْ، فلا طبقةَ دفترٍ تُسمّى.");

        await using (var context = db.CreateContext())
        {
            var blind = await Record.ExceptionAsync(async () =>
                await db.CreatePurchaseInvoices(context).Delete(receiptId, userId: null));
            Assert.NotNull(blind);
            OrdinalText.Has("خلَّفتْ في الدفترِ", blind.Message);
            OrdinalText.Has("حركاتُ صناديقَ", blind.Message);
            OrdinalText.Has("قيودُ دفترٍ", blind.Message);

            await using (var untouched = db.CreateContext())
            {
                Assert.NotNull(await untouched.PurchaseInvoices.FirstOrDefaultAsync(i => i.Id == receiptId));
                Assert.Equal(0, await untouched.MaterialMovements.CountAsync(
                    m => m.ReferenceType == "PurchaseInvoiceCancel" && m.ReferenceId == receiptId));
            }

            Assert.True(await db.CreatePurchaseInvoices(context)
                .Delete(receiptId, userId: null, reason: StatedReason));
        }

        await using (var after = db.CreateContext())
        {
            Assert.Null(await after.PurchaseInvoices.FirstOrDefaultAsync(i => i.Id == receiptId));
            var reversal = Assert.Single(await after.MaterialMovements
                .Where(m => m.ReferenceType == "PurchaseInvoiceCancel" && m.ReferenceId == receiptId)
                .ToListAsync());
            OrdinalText.Has(StatedReason, reversal.Notes);
            Assert.Equal(1, await after.AuditLogs.CountAsync(a =>
                a.Action == "InvoiceDeleteOverridden" && a.Entity == "PurchaseInvoice"
                && a.EntityId == receiptId));
            Assert.Equal(1, await after.AuditLogs.CountAsync(a =>
                a.Action == "InvoiceDeleteRefused" && a.Entity == "PurchaseInvoice"
                && a.EntityId == receiptId && a.Outcome == "Denied"));
        }
    }

    [MySqlFact]
    public async Task ADraftThatNeverReachedTheLedgerStillGoesWithOneHand()
    {
        await using var db = await GuardPlate.CreateAsync();
        var productId = await db.AddMaterialAsync("كابلٌ لم يخرجْ من رفٍّ", cost: 20m, sell: 35m);
        var draftId = await db.AddDraftSaleAsync(productId);

        await using (var context = db.CreateContext())
            Assert.True(await db.CreateSalesInvoices(context).Delete(draftId, userId: null));

        await using (var after = db.CreateContext())
        {
            Assert.Null(await after.SalesInvoices.FirstOrDefaultAsync(i => i.Id == draftId));
            // لا سببَ ولا شاهدَ زائدٍ: من سمّى كلَّ محوٍ «حذفاً بمسؤوليةٍ» لم يبقَ لاسمِهِ معنى.
            Assert.Equal(0, await after.AuditLogs.CountAsync(a => a.Entity == "SalesInvoice"
                && (a.Action == "InvoiceDeleteOverridden" || a.Action == "InvoiceDeleteRefused")));
        }
    }

    [MySqlFact]
    public async Task AJournalNumberedByANeighbourDoesNotStampThisInvoice()
    {
        await using var db = await GuardPlate.CreateAsync();
        var productId = await db.AddMaterialAsync("مُوسِّعُ إشارةٍ", cost: 15m, sell: 26m);
        var draftId = await db.AddDraftSaleAsync(productId);

        // «AUTO-COGS-129» قيدُ فاتورةٍ مجاورةٍ، ومن قرَأَ أوَّلَ الرقمِ لا تمامَهُ عدَّهُ على
        // «AUTO-COGS-12» فمانعَ في مسودَةٍ بريئةٍ — والمانعُ الكاذبُ يُعلِّمُ الموظّفَ أن
        // يتحايلَ على الحارسِ، وهوَ أخطرُ من الحارسِ الغائبِ.
        await using (var context = db.CreateContext())
        {
            context.JournalEntries.Add(new JournalEntry
            {
                ReferenceNumber = $"AUTO-COGS-{draftId}9",
                Description = "قيدُ فاتورةٍ مجاورةٍ للاختبارِ",
                Date = DateTime.Now,
                CreatedBy = "guard-test"
            });
            await context.SaveChangesAsync();
        }

        await using (var context = db.CreateContext())
            Assert.True(await db.CreateSalesInvoices(context).Delete(draftId, userId: null));

        await using (var after = db.CreateContext())
        {
            Assert.Null(await after.SalesInvoices.FirstOrDefaultAsync(i => i.Id == draftId));
            Assert.Equal(1, await after.JournalEntries.CountAsync(e =>
                e.ReferenceNumber == $"AUTO-COGS-{draftId}9"));
        }
    }

    [MySqlFact]
    public async Task TheListCarriesTheFlagSoTheScreenAsksBeforeItPromises()
    {
        await using var db = await GuardPlate.CreateAsync();
        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("سويتشُ مكتبٍ", cost: 40m, sell: 65m);
        var box = await db.AddBoxAsync("SALES", "SYP", 300_000m);
        await db.AddReceiptAsync(productId, main, box, 6m, 40m, 240m);
        var stampedId = await db.AddSaleAsync(productId, box, 2m, 65m, 130m);
        var draftId = await db.AddDraftSaleAsync(productId);

        await using (var context = db.CreateContext())
        {
            var listed = await db.CreateSalesInvoices(context).GetAll(pageSize: 50);
            var rows = (List<SalesInvoiceListDto>)listed.GetType().GetProperty("data").GetValue(listed);

            // الوعدُ قبلَ الضغطَةِ لا الاعتذارُ بعدَها: الشاشةُ تسمّي التي على الدفترِ
            // فتطلبُ سبباً، وتمضي بالمسودَةِ بيدٍ واحدةٍ.
            Assert.True(rows.Single(r => r.Id == stampedId).HasLedgerEffect);
            Assert.False(rows.Single(r => r.Id == draftId).HasLedgerEffect);
        }
    }

    // ==================== القاعدةُ الرمية ====================

    private sealed class GuardPlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly SecretProtector _secrets;
        private bool _disposed;

        private GuardPlate(string adminConnectionString, string databaseName,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            _options = options;
            _secrets = secrets;
        }

        public static async Task<GuardPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_guard_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection,
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var plate = new GuardPlate(admin.ToString(), name,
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

        public AppDbContext CreateContext() => new(_options, _secrets);

        private BranchScopeService CreateBranches(AppDbContext context) =>
            new(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor());

        private AccountingService CreateAccounting(AppDbContext context) => new(context);

        private AuditService CreateAudit(AppDbContext context) =>
            new(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);

        private StockService CreateStock(AppDbContext context) => new(context, CreateBranches(context));

        private CashBoxService CreateCashBoxes(AppDbContext context) =>
            new(context, CreateAccounting(context), CreateBranches(context),
                NullLogger<CashBoxService>.Instance, CreateAudit(context));

        private MaterialService CreateMaterials(AppDbContext context) =>
            new(context, CreateStock(context), CreateBranches(context), CostWitnessKit.For(context));

        public SalesInvoiceService CreateSalesInvoices(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateStock(context), CreateAccounting(context),
                NullLogger<SalesInvoiceService>.Instance, CreateBranches(context), CreateAudit(context));

        public PurchaseInvoiceService CreatePurchaseInvoices(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateStock(context), CreateAccounting(context),
                NullLogger<PurchaseInvoiceService>.Instance, CreateBranches(context),
                CreateAudit(context), CostWitnessKit.For(context));

        public async Task<int> MainWarehouseIdAsync()
        {
            await using var context = CreateContext();
            return (await CreateStock(context).GetMainWarehouseAsync()).Id;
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

        /// <summary>استلامُ شراءٍ من البابِ الشرعيِّ وحدَهُ: رفٌّ يزدادُ، وصندوقٌ يدفعُ،
        /// وقيدُ موردونَ يُرحَّلُ — وهي الطبقاتُ التي يُفترَضُ بالحارسِ أن يسمّيَها.</summary>
        public async Task<int> AddReceiptAsync(int productId, int warehouseId, int boxId,
            decimal quantity, decimal unitCost, decimal paid)
        {
            await using var context = CreateContext();
            var created = await CreatePurchaseInvoices(context).Create(new CreatePurchaseInvoiceDto
            {
                SupplierName = "مورِّدُ الحارسِ",
                Currency = "SYP",
                ExchangeRate = 1m,
                // المدفوعُ كلُّهُ لا يُخلِّفُ قيدَ موردونَ لأنَّ مرآةَ الصندوقِ تكفية،
                // والباقي هو ما يسكنُ 2101: الاختبارُ يريدُ الطبقةَ الثالثةَ موجودةً لا
                // مفترضةً، فالصحْنُ الذي لا يُرحِّلُ يفرحُ بحارسٍ لا شيءَ يحميهِ.
                PaymentStatus = paid < quantity * unitCost ? "Partial" : "Paid",
                PaidAmount = paid,
                CashBoxId = boxId,
                WarehouseId = warehouseId,
                Items = new List<PurchaseInvoiceItemDto>
                {
                    new() { ProductId = productId, Quantity = quantity, UnitCost = unitCost }
                }
            }, userId: null);
            return created.Id;
        }

        /// <summary>فاتورةُ بيعٍ نقديةٌ على بطاقةٍ مُسعَّرةٍ: تخرجُ بضاعةٌ، ويُقبَضُ مالٌ،
        /// ويُرحَّلُ قيدُ تكلفةٍ — ثلاثُ طبقاتٍ في مستندٍ واحدٍ.</summary>
        public async Task<int> AddSaleAsync(int productId, int boxId, decimal quantity,
            decimal unitPrice, decimal paid)
        {
            await using var context = CreateContext();
            var created = await CreateSalesInvoices(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "مشتركُ الحارسِ",
                Currency = "SYP",
                ExchangeRate = 1m,
                PaymentStatus = "Paid",
                PaidAmount = paid,
                CashBoxId = boxId,
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = productId, Quantity = quantity, UnitPrice = unitPrice }
                }
            }, userId: null);
            return created.Id;
        }

        /// <summary>رأسٌ بسطرِهِ بلا حركةٍ ولا قبضٍ ولا قيدٍ: ليست هذهِ «مسودَةً» في
        /// التطبيقِ — فلا حالةَ مسودَةٍ على الجدولِ — بل ما آلَ إليهِ مستندٌ لم يُرحَّلْ
        /// قطٌّ. وهيَ الحالةُ الوحيدةُ التي يجبُ ألّا يقفَ في وجهِها حارسٌ.</summary>
        public async Task<int> AddDraftSaleAsync(int productId)
        {
            await using var context = CreateContext();
            var head = new SalesInvoice
            {
                InvoiceNumber = "DRAFT-GUARD-1",
                ClientName = "مسودَةٌ لم تلمسْ دفتراً",
                Date = DateTime.Now,
                Currency = "SYP",
                ExchangeRate = 1m,
                PaymentStatus = "Unpaid",
                PaymentChannel = "Cash",
                Total = 0m
            };
            context.SalesInvoices.Add(head);
            await context.SaveChangesAsync();

            context.SalesInvoiceItems.Add(new SalesInvoiceItem
            {
                SalesInvoiceId = head.Id,
                ProductId = productId,
                ProductName = "كابلٌ لم يخرجْ من رفٍّ",
                Quantity = 1m,
                UnitPrice = 10m,
                LineTotal = 10m
            });
            await context.SaveChangesAsync();
            return head.Id;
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
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL invoice-deletion guard tests.";
        }
    }
}
