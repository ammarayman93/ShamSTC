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
/// لقطةُ السطرِ وقتَ الكتابةِ (#12/٤): ما وُقِّعَ يبقى بما قُوِّمَ يومَهُ، لا بما يساويهِ
/// الدولارُ صباحَ القراءةِ. الرأسُ كانَ يحفظُ سعرَهُ وحدَهُ، فسطرٌ يُقرأُ لاحقاً بسعرِ
/// السوقِ يتحرَّكُ تحتَ قدمَي صاحبِهِ: سطرٌ وُقِّعَ بمليونٍ ومئتينِ وثمانينَ ألفَ
/// ليرةٍ يصيرُ بمليونينِ بمجرَّدِ تسجيلِ سعرِ صباحٍ، والميزانُ يقرأُ ما لم
/// يَرَهُ أحدٌ.
/// اللقطةُ تُؤخذُ من سعرِ المستندِ نفسِهِ لا من آخرِ سعرٍ مسجَّلٍ، فلا يتقدَّمُ سطرٌ رأسَهُ.
/// </summary>
public class LineRateSnapshotWriteTests
{
    private const string UsdCard = "ART-USD-SNAP";
    private const string LiraCard = "ART-LIRA-SNAP";
    private const decimal SignedRate = 12_800m;
    private const decimal LaterRate = 20_000m;

    /// <summary>السطرُ المحفوظُ لا يتبعُ السوقَ: سعرٌ جديدٌ بعدَ التوقيعِ يتركُ اللقطةَ
    /// كما هي، لأنَّ إعادةَ تقييمِ ما وُقِّعَ كذبٌ على من رأى الرقمَ يومَهُ.</summary>
    [MySqlFact]
    public async Task ASoldLineKeepsTheRateOfTheDayItWasSignedOn()
    {
        await using var db = await SnapshotPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var router = await db.CardIdAsync(UsdCard);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedStockAsync(context, router, 10);
            var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "عميلُ اللقطةِ",
                PaymentStatus = "Unpaid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 3m, UnitPrice = 100m }
                }
            }, userId: null);

            invoiceId = created.Id;
            var line = Assert.Single(created.Items);
            Assert.Equal(100m, line.UnitPrice);
            Assert.Equal(SignedRate, line.ExchangeRate);
            Assert.Equal(1_280_000m, line.PriceSyp);
        }

        await db.ChangeRateAsync(LaterRate);

        await using (var context = db.CreateContext())
        {
            // السعرُ الجديدُ وصلَ فعلاً: وإلّا مرَّ هذا الاختبارُ بلا شاهدٍ.
            Assert.Equal(LaterRate, await db.ShelfRateAsync(context));

            var read = await db.CreateSales(context).GetById(invoiceId);
            var line = Assert.Single(read.Items);
            Assert.Equal(100m, line.UnitPrice);
            Assert.Equal(SignedRate, line.ExchangeRate);
            Assert.Equal(1_280_000m, line.PriceSyp);

            // الرأسُ والسطرُ رقمٌ واحدٌ لم يتحرَّكْ: ثلاثةُ ملايينَ وثمانمئةٌ وأربعونَ
            // ألفَ ليرةٍ كما قُوِّمَت يومَها، لا ستةُ ملايينَ يساويها سعرُ الصباحِ الجديدُ.
            Assert.Equal(3_840_000m, read.TotalBase);
        }

        // مخزونةٌ لا محسوبةٌ عندَ القراءةِ: العمودُ نفسَهُ يحملُ اللقطةَ بعدَ تبدُّلِ السوقِ.
        Assert.Equal(SignedRate, await db.StoredLineAsync(invoiceId, "SalesInvoiceItems",
            "SalesInvoiceId", "ExchangeRate"));
        Assert.Equal(1_280_000m, await db.StoredLineAsync(invoiceId, "SalesInvoiceItems",
            "SalesInvoiceId", "PriceSyp"));
    }

    /// <summary>سطرٌ يُوقَّعُ على سعرٍ صريحٍ في المستندِ يحملُ ذلكَ السعرَ لا سعرَ السوقِ:
    /// «من سعرِ المستندِ نفسِهِ» تعني أنَّ اللقطةَ تُؤخذُ ممَّا خُتمَ بهِ الرأسُ، ولو خالفَ
    /// آخرَ تسجيلٍ. وإلّا كانَ للسطرِ مالِكانِ يقرَّانِ رقمَهُ في وقتٍ واحدٍ.
    /// والتوقيعُ هاهنا بيدٍ تحملُ رمزَ التسعيرِ المخالِفِ للدفترِ، لا بيدٍ مجهولةٍ — فمن
    /// كتبَ سعراً لا في الدفترِ ولا في يدِهِ رمزٌ يُرَدُّ ٤٠٣ ولا يُكتَبُ سطرٌ.</summary>
    [MySqlFact]
    public async Task ADocumentsOwnRateIsWhatItsLinesCarry()
    {
        await using var db = await SnapshotPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var rater = await db.SeedRateHandAsync("مُوقِّعٌ على سعرِ المُساومةِ");
        var router = await db.CardIdAsync(UsdCard);

        await using var context = db.CreateContext();
        await db.SeedStockAsync(context, router, 10);
        var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
        {
            ClientName = "عميلٌ ساوَمَ على الصرفِ",
            PaymentStatus = "Unpaid",
            ExchangeRate = 13_500m,
            Items = new List<SalesInvoiceItemDto>
            {
                new() { ProductId = router, Quantity = 2m, UnitPrice = 100m }
            }
        }, userId: rater);

        var line = Assert.Single(created.Items);
        Assert.Equal(13_500m, line.ExchangeRate);
        Assert.Equal(1_350_000m, line.PriceSyp);
        Assert.Equal(2_700_000m, created.TotalBase);
    }

    /// <summary>الشراءُ كالبيعِ: ليرةُ الوحدةِ تُجمَّدُ يومَ الدفعةِ، فهيَ ما يدخلُ المتوسطَ
    /// المرجَّحَ بعملةٍ واحدةٍ؛ وسطرٌ يُعادُ تقييمُهُ كلَّ صباحٍ يغيِّرُ تكلفةَ المخزونِ
    /// بلا حركةٍ جديدةٍ عليه.</summary>
    [MySqlFact]
    public async Task APurchasedLineFreezesTheLiraItActuallyPaid()
    {
        await using var db = await SnapshotPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var router = await db.CardIdAsync(UsdCard);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            var created = await db.CreatePurchases(context).Create(new CreatePurchaseInvoiceDto
            {
                SupplierName = "مورِّدُ اللقطةِ",
                PaymentStatus = "Unpaid",
                Items = new List<PurchaseInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 4m, UnitCost = 5m }
                }
            }, userId: null);

            invoiceId = created.Id;
            var line = Assert.Single(created.Items);
            Assert.Equal(5m, line.UnitCost);
            Assert.Equal(SignedRate, line.ExchangeRate);
            Assert.Equal(64_000m, line.PriceSyp);
        }

        await db.ChangeRateAsync(LaterRate);

        await using (var context = db.CreateContext())
        {
            // السوقُ تبدَّلَ فعلاً، وإلّا مرَّ بلا شاهدٍ.
            Assert.Equal(LaterRate, await db.ShelfRateAsync(context));

            var read = await db.CreatePurchases(context).GetById(invoiceId);
            var line = Assert.Single(read.Items);
            Assert.Equal(SignedRate, line.ExchangeRate);
            Assert.Equal(64_000m, line.PriceSyp);
        }

        Assert.Equal(64_000m, await db.StoredLineAsync(invoiceId, "PurchaseInvoiceItems",
            "PurchaseInvoiceId", "PriceSyp"));
    }

    /// <summary>مستندٌ ليرِيٌّ لا يسألُ سوقاً: اللقطةُ واحدٌ والرقمُ نفسُهُ. صفرٌ هنا
    /// يعني «لا سعرَ»، وواحدٌ يعني «الوحدةُ ليرةٌ ذاتُها» — فلا يُختَرَعُ ضربٌ ولا يُترَكُ
    /// السطرُ بلا لقطةٍ فقط لأنَّ البطاقةَ لا تُحوَّلُ.</summary>
    [MySqlFact]
    public async Task ALiraDocumentFreezesOneAndItsOwnNumber()
    {
        await using var db = await SnapshotPlate.CreateAsync();
        await db.SeedCardsAsync();
        var lamp = await db.CardIdAsync(LiraCard);

        await using var context = db.CreateContext();
        await db.SeedStockAsync(context, lamp, 6);
        var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
        {
            ClientName = "عميلٌ ليرِيٌّ",
            PaymentStatus = "Unpaid",
            Items = new List<SalesInvoiceItemDto>
            {
                new() { ProductId = lamp, Quantity = 2m, UnitPrice = 150_000m }
            }
        }, userId: null);

        Assert.Equal("SYP", created.Currency);
        var line = Assert.Single(created.Items);
        Assert.Equal(1m, line.ExchangeRate);
        Assert.Equal(150_000m, line.PriceSyp);
        Assert.Equal(300_000m, created.TotalBase);
    }

    /// <summary>سطرٌ وُقِّعَ قبلَ اللقطةِ يبقى بلا لقطةٍ: الرأسُ يحملُ سعرَهُ، والردُّ على
    /// السطرِ بذلكِ السعرِ اختراعٌ لرقمٍ لم يرَهُ مُوقِّعُهُ — يُقالُ «لا نعلمُ» لا «نُخمِّنُ».</summary>
    [MySqlFact]
    public async Task ALineFromBeforeTheSnapshotIsNotGivenOneAtReading()
    {
        await using var db = await SnapshotPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var router = await db.CardIdAsync(UsdCard);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            await db.SeedStockAsync(context, router, 10);
            var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
            {
                ClientName = "فاتورةٌ قديمةٌ",
                PaymentStatus = "Unpaid",
                Items = new List<SalesInvoiceItemDto>
                {
                    new() { ProductId = router, Quantity = 1m, UnitPrice = 100m }
                }
            }, userId: null);
            invoiceId = created.Id;
        }

        await db.ExecuteAsync(
            $"UPDATE SalesInvoiceItems SET ExchangeRate = NULL, PriceSyp = NULL " +
            $"WHERE SalesInvoiceId = {invoiceId}");

        await using var verify = db.CreateContext();
        var legacy = await verify.SalesInvoices.Include(i => i.Items).SingleAsync(i => i.Id == invoiceId);
        var line = Assert.Single(legacy.Items);

        // الرأسُ عندهُ سعرٌ: فالفراغُ في السطرِ قرارٌ لا غيابُ سؤالٍ.
        Assert.Equal(SignedRate, legacy.ExchangeRate);
        Assert.Null(line.ExchangeRate);
        Assert.Null(line.PriceSyp);

        var read = Assert.Single((await db.CreateSales(verify).GetById(invoiceId)).Items);
        Assert.Null(read.ExchangeRate);
        Assert.Null(read.PriceSyp);
    }

    /// <summary>سطورُ المستندِ الواحدِ تُجمَعُ على رأسِهِ: توثيقُ كلِّ سطرٍ بلحظتِهِ يمنعُ
    /// أن يقرأَ الدفترُ سطراً برقمٍ وسطراً برقمٍ آخرَ ثمَّ يُجمَّعا في خانةٍ واحدةٍ.</summary>
    [MySqlFact]
    public async Task EveryLineOfOneDocumentReconcilesOnItsHeadRate()
    {
        await using var db = await SnapshotPlate.CreateAsync();
        await db.SeedCardsAsync();
        await db.SeedRateAsync(SignedRate);
        var router = await db.CardIdAsync(UsdCard);

        await using var context = db.CreateContext();
        await db.SeedStockAsync(context, router, 10);
        var created = await db.CreateSales(context).Create(new CreateSalesInvoiceDto
        {
            ClientName = "فاتورةٌ بسطرينِ",
            PaymentStatus = "Unpaid",
            Items = new List<SalesInvoiceItemDto>
            {
                new() { ProductId = router, Quantity = 3m, UnitPrice = 100m },
                new() { ProductId = router, Quantity = 1m, UnitPrice = 50m }
            }
        }, userId: null);

        Assert.Equal(2, created.Items.Count);
        Assert.All(created.Items, l => Assert.Equal(SignedRate, l.ExchangeRate));
        Assert.Equal(1_280_000m, created.Items[0].PriceSyp);
        Assert.Equal(640_000m, created.Items[1].PriceSyp);

        // سطرٌ مضروبٌ في عددِهِ يساوي رأسَهُ: لا ضربةَ تقريبٍ ثانيةً ولا سعرٌ ثالثٌ.
        Assert.Equal(created.TotalBase,
            created.Items.Sum(l => Math.Round(l.Quantity * l.PriceSyp.Value, 2)));
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL line-snapshot tests.";
        }
    }

    /// <summary>لوحةٌ رَمِيَّةٌ فيها رفٌّ واحدٌ وبطاقَتانِ وسعرُ صباحٍ: الفواتيرُ تُكتَبُ من
    /// الطريقِ الشرعيِّ وحدَهُ، فالسطرُ الذي لا يُخلِّفُهُ حركةٌ في الرفِّ ليس سطراً.</summary>
    private sealed class SnapshotPlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private bool _disposed;

        private SnapshotPlate(string adminConnectionString, string databaseName,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            Options = options;
            Secrets = secrets;
        }

        public DbContextOptions<AppDbContext> Options { get; }
        public SecretProtector Secrets { get; }

        public static async Task<SnapshotPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_snap_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection,
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var plate = new SnapshotPlate(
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

                // الكتالوجُ والقوالبُ كما تكتبُها شاشةُ الأدوارِ: التوقيعُ على سعرٍ خارجِ
                // الدفترِ رمزٌ لا اسمُ وظيفةٍ، واليدُ التي تُوقِّعُهُ تُسمَّى في القرصِ.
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

        public SalesInvoiceService CreateSales(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateStock(context), CreateAccounting(context),
                NullLogger<SalesInvoiceService>.Instance, CreateBranches(context), CreateAudit(context));

        public PurchaseInvoiceService CreatePurchases(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateStock(context), CreateAccounting(context),
                NullLogger<PurchaseInvoiceService>.Instance, CreateBranches(context), CreateAudit(context),
                CostWitnessKit.For(context));

        public async Task SeedCardsAsync()
        {
            await using var context = CreateContext();
            context.Products.AddRange(new Product
            {
                Code = UsdCard, Name = "راوترٌ بالدولارِ", Unit = "قطعة",
                CostPrice = 40m, SellPrice = 100m, PriceCurrency = "USD",
                Quantity = 0, IsActive = true, CreatedAt = DateTime.Now
            }, new Product
            {
                Code = LiraCard, Name = "مصباحٌ قديمٌ بالليرةِ", Unit = "قطعة",
                CostPrice = 130_000m, SellPrice = 150_000m, PriceCurrency = null,
                Quantity = 0, IsActive = true, CreatedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
        }

        public Task SeedRateAsync(decimal rate)
        {
            return UpsertRateAsync(rate, first: true);
        }

        /// <summary>
        /// يدٌ تحملُ «cashboxes.rate.override» منحاً فردياً على صفٍّ في القرصِ: المستندُ
        /// الذي يوقِّعُ على سعرٍ غيرِ سعرِ الدفترِ قرارُ سلطةٍ لا طلبٌ بلا صاحبٍ، فاللقطةُ
        /// تُقاسُ بيدٍ تُعرَفُ. ومن نزَعَ الرمزَ رُدَّ ٤٠٣ قبلَ أن يُكتَبَ سطرٌ — القياسُ
        /// في «RateAuthorityDbTests»، وهذا الصحنُ لا يُعيدُ قياسَ البابِ بل ترجمةَ السطرِ.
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

        /// <summary>سعرُ اليومِ يتغيَّرُ كما يغيِّرُهُ المشغِّلُ: البطاقةُ اليوميَّةُ واحدةٌ
        /// تُعدَّلُ لا ثانيةٌ تُضافُ، ظهراً كما يخبزُها المسارُ الشرعيُّ.</summary>
        public Task ChangeRateAsync(decimal rate)
        {
            return UpsertRateAsync(rate, first: false);
        }

        private async Task UpsertRateAsync(decimal rate, bool first)
        {
            await using var context = CreateContext();
            // ظهراً لا فجراً: المسارُ الشرعيُّ يخبزُ التاريخَ بلا ساعةٍ عندَ الثانيةِ عشرةَ،
            // فمن كتَبَها منتصفَ الليلِ سبقَ سعرَ صباحِها في ترتيبِ القراءةِ لا في معناها.
            var noon = DateTime.Today.AddHours(12);
            var row = await context.ExchangeRates
                .SingleOrDefaultAsync(r => r.Currency == "USD" && r.EffectiveDate.Date == noon.Date);
            if (row == null)
            {
                Assert.True(first, "لا سعرَ لهذا اليومِ فكيْنَ يُعدَّلُ");
                context.ExchangeRates.Add(new ExchangeRate
                {
                    Currency = "USD", Rate = rate, EffectiveDate = noon,
                    Source = "Manual", CreatedAt = DateTime.Now
                });
            }
            else
            {
                Assert.False(first, "سعرُ اليومِ مسجَّلٌ فلا يُسجَّلُ مرَّةً ثانيةً");
                row.Rate = rate;
            }
            await context.SaveChangesAsync();
        }

        /// <summary>سعرُ الرفِّ كما تقرأُهُ البطاقةُ الآنَ: شاهدٌ على أنَّ السوقَ تبدَّلَ
        /// فعلاً بين التوقيعِ والقراءةِ، لا أنَّ الاختبارَ مرَّ بلا تغييرٍ.</summary>
        public async Task<decimal> ShelfRateAsync(AppDbContext context) =>
            await GoodsShelf.RateAsync(context);

        public async Task<int> CardIdAsync(string code)
        {
            await using var context = CreateContext();
            return await context.Products.Where(p => p.Code == code).Select(p => p.Id).SingleAsync();
        }

        public async Task SeedStockAsync(AppDbContext context, int productId, int quantity)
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
                Notes = "رصيدٌ افتتاحيٌّ للقطَةِ السطرِ"
            });
            await context.SaveChangesAsync();
        }

        public async Task<decimal?> StoredLineAsync(int invoiceId, string table, string headColumn,
            string expression)
        {
            var raw = await ScalarAsync($"SELECT IFNULL(CAST({expression} AS CHAR), 'NULL') FROM {table} " +
                $"WHERE {headColumn} = {invoiceId} LIMIT 1");
            return raw == "NULL" ? null : decimal.Parse(raw, CultureInfo.InvariantCulture);
        }

        public async Task<string> ScalarAsync(string sql)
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
