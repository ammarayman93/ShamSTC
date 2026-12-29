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
/// أساسُ التسويةِ التاريخية: الحركةُ تُوقَّعُ بتاريخِ وثيقِها، والكميةُ تُقرَأُ كما كُتِبَت
/// لا كما يوازيها عددٌ صحيح، والسطرُ لا يُرحَّلُ مرتين.
///
/// ثلاثتُها شرطٌ واحدٌ لا ثلاثةُ شروطٍ: من دُوِّلَ في 29/12 ما وقعَ في 25/11 يدخلُ منتصفَ
/// السلسلةِ، ومن دخلَ منتصفَها فعمودُ «الرصيدُ بعدَهُ» الذي كُتِبَ لحظةَ الإدخالِ يكذبُ على
/// كلِّ شاشةِ «رصيدُ كلِّ يومٍ». ومن وُزِّنَ بالكَسرِ ثمَّ قُرِّبَ إلى صحاحٍ في السطرِ لا في
/// الرفِّ تُركَ فارقٌ بينَ ما بِيعَ وما نقصَ لا يشرحُهُ مستندٌ. والحارسُ الأخيرُ هوَ ما
/// يجعلُ إعادةَ تشغيلِ دفعةٍ مقطوعةٍ آمناً: لا حركةَ ثانيةَ لسطرٍ رُحِّلَ، ولا فاتورةٌ فيها
/// المادةُ مرّتينِ تُرفَضُ لأنَّ الحدَّ وُضِعَ في المكانِ الخطأ.
/// </summary>
[Collection("DatabaseUpgrader")]
public sealed class GoodsLedgerFoundationTests
{
    [MySqlFact]
    public async Task BackDatedPosting_LandsInItsOwnDateAndTheRunningBalanceFollows()
    {
        await using var db = await Plate.CreateAsync();
        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("كابلُ شبكةٍ بمترٍ", cost: 100m, sell: 140m);

        await using (var context = db.CreateContext())
        {
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            var stock = db.CreateStock(context);

            await stock.PostAsync(new StockPosting
            {
                Product = product, WarehouseId = main, Direction = "In", Quantity = 10,
                ReferenceType = "Opening", AsOfDate = new DateTime(2026, 11, 1, 9, 0, 0),
            });
            await stock.PostAsync(new StockPosting
            {
                Product = product, WarehouseId = main, Direction = "Out", Quantity = 4,
                ReferenceType = "Manual", AsOfDate = new DateTime(2026, 11, 20, 9, 0, 0),
            });
            await context.SaveChangesAsync();
        }

        // واردٌ وُقِّعَ في 10/11 ودُوِّلَ أخيراً: بالكتابةِ وحدَها يأخذُ Idَ آخرَ السلسلةِ،
        // ففرزُ الشاشةِ بالتاريخِ يُعرِضُ رصيداً لا يليقُ بسطرِهِ.
        await using (var context = db.CreateContext())
        {
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            var late = await db.CreateStock(context).PostAsync(new StockPosting
            {
                Product = product, WarehouseId = main, Direction = "In", Quantity = 5,
                ReferenceType = "Manual", AsOfDate = new DateTime(2026, 11, 10, 9, 0, 0),
            });
            Assert.Equal(11, late.Single().BalanceAfter);
            Assert.Equal(new DateTime(2026, 11, 10, 9, 0, 0), late.Single().Date);
            Assert.True(late.Single().CreatedAt.Date >= new DateTime(2026, 12, 1).Date,
                "ساعةُ الإدخالِ يجبُ أن تبقى ساعةَ الكتابةِ لا تاريخَ الوثيقةِ");
            await context.SaveChangesAsync();
        }

        List<int> drifted;
        await using (var context = db.CreateContext())
        {
            drifted = await db.CreateStock(context).RestateBalancesAsync(new[] { productId });
            await context.SaveChangesAsync();
        }

        Assert.Empty(drifted);

        await using (var after = db.CreateContext())
        {
            var byDate = await after.MaterialMovements
                .Where(m => m.ProductId == productId)
                .OrderBy(m => m.Date).ThenBy(m => m.Id)
                .Select(m => new { m.Date, m.Direction, m.Quantity, m.BalanceAfter })
                .ToListAsync();

            Assert.Equal(
                new[] { new DateTime(2026, 11, 1), new DateTime(2026, 11, 10), new DateTime(2026, 11, 20) },
                byDate.Select(r => r.Date.Date).ToArray());
            Assert.Equal(new[] { 10m, 15m, 11m }, byDate.Select(r => r.BalanceAfter).ToArray());
            Assert.Equal(11m, (await after.Products.SingleAsync(p => p.Id == productId)).Quantity);
            Assert.Equal(11m, await after.ProductStocks
                .Where(s => s.ProductId == productId).SumAsync(s => s.Quantity));
        }
    }

    /// <summary>
    /// الصدعُ إعلانٌ لا تسكينٌ: من كُسِرَت سلسلتُهُ تُرجَعُ مادّتُهُ لا يُعادُ رصيدُها بصمتٍ
    /// إلى رقمٍ لا يشرَحُهُ سطرٌ في السجلِّ.
    /// </summary>
    [MySqlFact]
    public async Task Restate_ReportsTheCardThatTheLedgerNoLongerExplains()
    {
        await using var db = await Plate.CreateAsync();
        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("مُوجِّهٌ لاسلكي", cost: 100m, sell: 140m);

        await using (var context = db.CreateContext())
        {
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            await db.CreateStock(context).PostAsync(new StockPosting
            {
                Product = product, WarehouseId = main, Direction = "In", Quantity = 8,
                ReferenceType = "Opening",
            });
            await context.SaveChangesAsync();
        }

        await using (var broken = db.CreateContext())
        {
            (await broken.Products.SingleAsync(p => p.Id == productId)).Quantity = 6m;
            await broken.SaveChangesAsync();
        }

        await using (var context = db.CreateContext())
        {
            var drifted = await db.CreateStock(context).RestateBalancesAsync(new[] { productId });
            Assert.Equal(new[] { productId }, drifted);
        }

        // لا شيءَ يُصلَحُ بيدِ القراءةِ: لا مادةَ في الطلبِ لا حركةَ لها ولا بطاقةٍ تُلمَس.
        await using (var clean = db.CreateContext())
            Assert.Empty(await db.CreateStock(clean).RestateBalancesAsync(Array.Empty<int>()));
    }

    /// <summary>
    /// الكسرُ رقمٌ واحدٌ في أربعةِ أماكن: السطرُ والحركةُ والرفُّ والبطاقةُ. التقريبُ إلى
    /// صحاحٍ في مكانٍ من هذهِ الأربعةِ يتركُ الإيرادَ على ٢٫٤ والصادرَ على ٢.
    /// </summary>
    [MySqlFact]
    public async Task FractionalLine_KeepsOneQuantityAcrossInvoiceLedgerShelfAndCard()
    {
        await using var db = await Plate.CreateAsync();
        var liraBox = await db.AddBoxAsync("PLATE-PUR", "SYP", 1_000_000m);
        var productId = await db.AddMaterialAsync("شريطُ لصقٍ ببِيعُ بالمترِ", cost: 40m, sell: 70m);

        await using (var context = db.CreateContext())
        {
            await db.CreatePurchaseInvoices(context).Create(new CreatePurchaseInvoiceDto
            {
                SupplierName = "مورّدُ الكسرِ",
                Currency = "SYP",
                ExchangeRate = 1m,
                PaymentStatus = "Paid",
                PaidAmount = 100m,
                CashBoxId = liraBox,
                Items = new List<PurchaseInvoiceItemDto>
                {
                    new() { ProductId = productId, Quantity = 2.5m, UnitCost = 40m }
                }
            }, userId: null);
        }

        await using (var afterReceipt = db.CreateContext())
        {
            Assert.Equal(2.5m, (await afterReceipt.Products.SingleAsync(p => p.Id == productId)).Quantity);
            var inbound = await afterReceipt.MaterialMovements
                .Where(m => m.ProductId == productId && m.ReferenceType == "PurchaseInvoice")
                .ToListAsync();
            Assert.Equal(2.5m, Assert.Single(inbound).Quantity);
            Assert.Equal(2.5m, await afterReceipt.ProductStocks.SumAsync(s => s.Quantity));
        }

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            var sold = await db.CreateSalesInvoices(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "مشترِكُ المترِ",
                Currency = "SYP",
                ExchangeRate = 1m,
                PaymentStatus = "Paid",
                PaidAmount = 87.5m,
                CashBoxId = liraBox,
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = productId, Quantity = 1.25m, UnitPrice = 70m }
                }
            }, userId: null);
            invoiceId = sold.Id;
        }

        await using (var afterSale = db.CreateContext())
        {
            var line = Assert.Single(await afterSale.SalesInvoiceItems
                .Where(i => i.SalesInvoiceId == invoiceId).ToListAsync());
            Assert.Equal(1.25m, line.Quantity);
            Assert.Equal(87.50m, line.LineTotal);

            var outbound = await afterSale.MaterialMovements
                .Where(m => m.ReferenceType == "SalesInvoice" && m.ReferenceId == invoiceId)
                .ToListAsync();
            Assert.Equal(1.25m, Assert.Single(outbound).Quantity);

            // سطرُ الحركةِ مُنسوبٌ إلى سطرِ الفاتورةِ: الحدُّ الذي يمنعُ الترحيلَ المكررَ
            // لا يعرفُ أيَّ سطرٍ رُحِّلَ ما لم يُكْتَبْ لهُ.
            Assert.Equal(line.Id, outbound[0].SourceLineId);

            Assert.Equal(1.25m, (await afterSale.Products.SingleAsync(p => p.Id == productId)).Quantity);
            Assert.Equal(1.25m, await afterSale.ProductStocks.SumAsync(s => s.Quantity));

            var legacy = Assert.Single(await afterSale.Sales.Where(s => s.ProductId == productId).ToListAsync());
            Assert.Equal(1.25m, legacy.Quantity);
        }
    }

    /// <summary>
    /// الحارسُ في مكانِهِ الصحيحِ: سطرٌ واحدٌ لا يُرحَّلُ مرتين، وسطرانِ للمادةِ نفسِها
    /// في المستندِ نفسِهِ مشروعانِ — من وُضِعَ الحدُّ على الرأسِ رُفِضَت فاتورةٌ صحيحة.
    /// </summary>
    [MySqlFact]
    public async Task LedgerPostingGuard_RefusesADuplicatedLineAndAllowsTwoLinesOfOneMaterial()
    {
        await using var db = await Plate.CreateAsync();
        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("رفُّ الحارسِ", cost: 5m, sell: 9m);

        using (var context = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        // صفوفُ إحصاءِ المخططِ تعدُّ الأعمدةَ لا الفهارسَ، فـ«واحدٌ» كانَ دعوى وجودٍ
        // برقمٍ لا معنى لَهُ: القائمةُ نفسُها هي البيّنةُ على الفهرسِ وحدِهِ وعلى ترتيبِهِ.
        Assert.Equal("ReferenceType,ReferenceId,SourceLineId,WarehouseId,Direction",
            await db.ScalarAsync(
                @"SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX)
                  FROM information_schema.statistics
                  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'MaterialMovements'
                    AND INDEX_NAME = 'UX_MaterialMovements_Posting' AND NON_UNIQUE = 0"));

        var first =
            @"INSERT INTO MaterialMovements (ProductId, WarehouseId, Direction, Quantity, BalanceAfter,
                ReferenceType, ReferenceId, SourceLineId, Date, CreatedAt)
              VALUES (@p, @w, 'Out', 3, 7, 'SalesInvoice', 900, 41, '2026-11-25 10:00:00', '2026-12-29 10:00:00')";

        await db.ExecuteAsync(first.Replace("@p", productId.ToString())
                                .Replace("@w", main.ToString()));

        // سطرٌ ثانٍ للمادةِ نفسِها في الفاتورةِ نفسِها: تكرارُ البندِ على الورقِ ليس تكرارَ
        // الترحيلِ، ومن خَلَطَهُما ضيّعَ فاتورةً صحيحةً ثمَّ صدَّمَ المُدخِلَ على جدارٍ بلا سببٍ.
        var secondLine = first.Replace("41", "42");
        await db.ExecuteAsync(secondLine.Replace("@p", productId.ToString())
                                        .Replace("@w", main.ToString()));

        var sameLineAgain = first.Replace("3, 7", "1, 6");
        var refused = await Record.ExceptionAsync(() =>
            db.ExecuteRaw(sameLineAgain.Replace("@p", productId.ToString()).Replace("@w", main.ToString())));

        var error = Assert.IsType<MySqlException>(refused);
        Assert.Equal(MySqlErrorCode.DuplicateKeyEntry, error.ErrorCode);

        Assert.Equal("2", await db.ScalarAsync(
            @"SELECT COUNT(*) FROM MaterialMovements
              WHERE ReferenceType = 'SalesInvoice' AND ReferenceId = 900"));
    }

    /// <summary>
    /// التوسيعُ لا يُبدّلُ رقماً: ٣٨٠٤ صفاً تدخلُ DECIMAL(18,3) وتخرجُ ٣٨٠٤٫٠٠٠. العمودُ
    /// الصحيحُ يُقلَبُ عُشرِيّاً والمُقلوبُ من قبلُ لا يُمَسُّ، والعمودُ الجديدُ يُولَدُ
    /// فارغاً لأنَّ نسبةَ حركةٍ قديمةٍ إلى سطرٍ لم يُحفَظْ لهُ رقمٌ اختراعٌ لا ترميمٌ.
    /// </summary>
    [MySqlFact]
    public async Task Upgrade_WidensLedgerQuantitiesAndLeavesEveryExistingNumberAlone()
    {
        await using var db = await Plate.CreateAsync();
        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("مِترُ كابلَ قديم", cost: 10m, sell: 20m);

        await using (var context = db.CreateContext())
        {
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            await db.CreateStock(context).PostAsync(new StockPosting
            {
                Product = product, WarehouseId = main, Direction = "In", Quantity = 3804,
                ReferenceType = "Import", AsOfDate = new DateTime(2026, 11, 18),
            });
            await context.SaveChangesAsync();
        }

        await db.ExecuteAsync("ALTER TABLE MaterialMovements MODIFY COLUMN Quantity INT NOT NULL");
        await db.ExecuteAsync("ALTER TABLE MaterialMovements MODIFY COLUMN BalanceAfter INT NOT NULL");
        await db.ExecuteAsync("ALTER TABLE Products MODIFY COLUMN Quantity INT NOT NULL");
        await db.ExecuteAsync("ALTER TABLE ProductStocks MODIFY COLUMN Quantity INT NOT NULL");
        await db.ExecuteAsync("ALTER TABLE MaterialMovements DROP COLUMN SourceLineId");

        Assert.Equal("int|NO", await db.ColumnTypeAsync("MaterialMovements", "Quantity"));
        Assert.Equal("", await db.ColumnTypeAsync("MaterialMovements", "SourceLineId"));

        using (var context = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        foreach (var (table, column) in new[]
                 {
                     ("MaterialMovements", "Quantity"), ("MaterialMovements", "BalanceAfter"),
                     ("Products", "Quantity"), ("ProductStocks", "Quantity"),
                     ("Sales", "Quantity"), ("Purchases", "Quantity"),
                 })
        {
            var widened = await db.ColumnTypeAsync(table, column);
            Assert.True(widened.StartsWith("decimal(18,3)", StringComparison.Ordinal),
                $"{table}.{column} لم يتوسّعْ إلى اتّساعِ سطرِ الفاتورةِ، بل بقِيَ «{widened}»");
        }

        Assert.Equal("int|YES", await db.ColumnTypeAsync("MaterialMovements", "SourceLineId"));

        // القديمُ رقمُهُ حرفاً بحرفٍ، والفراغُ لم يُملَأْ بيدِ الترقيةِ.
        Assert.Equal("3804.000", await db.ScalarAsync(
            "SELECT CAST(Quantity AS CHAR) FROM MaterialMovements WHERE ReferenceType = 'Import' LIMIT 1"));
        Assert.Equal("3804.000", await db.ScalarAsync(
            "SELECT CAST(BalanceAfter AS CHAR) FROM MaterialMovements WHERE ReferenceType = 'Import' LIMIT 1"));
        Assert.Equal("0", await db.ScalarAsync("SELECT COUNT(*) FROM MaterialMovements WHERE SourceLineId IS NOT NULL"));

        // الترقيةُ الثانيةُ لا تُحرّكُ بنيةً ولا رقماً: البابُ يُفتَحُ كلَّ إقلاعٍ.
        var fingerprint = await SchemaFingerprintAsync(db);
        using (var context = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }
        Assert.Equal(fingerprint, await SchemaFingerprintAsync(db));
    }

    /// <summary>النافذةُ تُغلَقُ من جهةٍ واحدةٍ: PostAsync لا يكتبُ تاريخَ المستندِ وحدَهُ،
    /// فلو تحوَّلَ CreatedAt إليهِ لفقدَ الدفترُ ساعةَ الإدخالِ التي يَطلبُها التدقيقُ.</summary>
    [MySqlFact]
    public async Task PostingWithoutAnAsOfDate_StillTimestampsTheLedgerRowNow()
    {
        await using var db = await Plate.CreateAsync();
        var main = await db.MainWarehouseIdAsync();
        var productId = await db.AddMaterialAsync("بطاقةُ اليومِ", cost: 5m, sell: 9m);

        await using (var context = db.CreateContext())
        {
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            var created = await db.CreateStock(context).PostAsync(new StockPosting
            {
                Product = product, WarehouseId = main, Direction = "In", Quantity = 1,
                ReferenceType = "Manual",
            });
            await context.SaveChangesAsync();

            var row = Assert.Single(created);
            Assert.True(Math.Abs((DateTime.Now - row.Date).TotalMinutes) < 5,
                "بلا تاريخِ مستندٍ تبقى الحركةُ بتاريخِ الآنِ");
        }
    }

    private static async Task<string> SchemaFingerprintAsync(Plate db)
        => string.Join(";", await db.QueryStringsAsync(
            @"SELECT CONCAT(TABLE_NAME, '.', COLUMN_NAME, '=', COLUMN_TYPE, '|', IS_NULLABLE, '|', IFNULL(COLUMN_DEFAULT, '<null>'))
              FROM information_schema.COLUMNS
              WHERE TABLE_SCHEMA = DATABASE()
                AND ((TABLE_NAME = 'MaterialMovements' AND COLUMN_NAME IN ('Quantity', 'BalanceAfter', 'SourceLineId'))
                  OR (TABLE_NAME = 'Products' AND COLUMN_NAME = 'Quantity')
                  OR (TABLE_NAME = 'ProductStocks' AND COLUMN_NAME = 'Quantity'))
              ORDER BY TABLE_NAME, COLUMN_NAME"));

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: السجلُّ مخزنٌ حقيقيٌّ لا ذاكرة.";
        }
    }

    /// <summary>لوحةُ رفٍّ واحدةٍ بموادِّها وصناديقِها — تبنيها من EnsureCreated، فالاتّساعُ
    /// المقاسُ هنا هو ما تبنيهِ الشيفرةُ لا ما كتبتَهُ يدٌ في ملفٍ.</summary>
    internal sealed class Plate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private readonly string _connectionString;
        private bool _disposed;

        private Plate(string admin, string databaseName, string connectionString,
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

        public static async Task<Plate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_ledger_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await using var command = new MySqlCommand(
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", connection);
                await command.ExecuteNonQueryAsync();
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var plate = new Plate(
                admin.ToString(), name, connectionString,
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)).Options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
                await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();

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
                IsActive = true,
            })).Id;
        }

        public async Task<int> AddBoxAsync(string code, string currency, decimal balance)
        {
            await using var context = CreateContext();
            var box = await context.CashBoxes.FirstOrDefaultAsync(b => b.Code == code)
                      ?? context.CashBoxes.Add(new CashBox
                      {
                          Code = code, Name = code, CreatedAt = DateTime.Now
                      }).Entity;
            box.Currency = currency;
            box.Balance = balance;
            box.IsActive = true;
            await context.SaveChangesAsync();
            return box.Id;
        }

        public async Task<string> ScalarAsync(string sql)
        {
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            return Convert.ToString(await command.ExecuteScalarAsync());
        }

        public async Task<List<string>> QueryStringsAsync(string sql)
        {
            var rows = new List<string>();
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                rows.Add(reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0)));
            return rows;
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        /// <summary>استثناؤُهُ يُقرَأُ لا يُبتَلَعُ: الحارسُ إن لم يُرَفَّعْ إليهِ يبقى
        /// «فهرسٌ موجودٌ» دعوى بلا بيّنة.</summary>
        public Task ExecuteRaw(string sql) => ExecuteAsync(sql);

        public async Task<string> ColumnTypeAsync(string table, string column)
        {
            var rows = await QueryStringsAsync(
                $@"SELECT CONCAT(COLUMN_TYPE, '|', IS_NULLABLE) FROM information_schema.COLUMNS
                   WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'");
            return rows.Count == 0 ? "" : rows[0];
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
