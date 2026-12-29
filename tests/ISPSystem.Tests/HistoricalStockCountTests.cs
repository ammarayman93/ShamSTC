using System;
using System.Collections.Generic;
using System.Globalization;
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
/// رصيدٌ لا مصدرَ لهُ لا يُعتمَدُ: ورقةُ جردٍ تاريخيةٌ تُثبِتُ يومَ العدِّ لا يومَ الإدخالِ (#12/٢).
///
/// استيرادُ ShamTechPOS كتبَ في 30/11 أرصدةً باسمِهِ، والجردُ الفعليُّ كانَ في 18/11 — اثنا
/// عشرَ يوماً من الحركةِ تُنسَبُ إلى رفٍّ لم يُرَدَّ عليهِ سؤالٌ: من أينَ هذا الرقمُ؟ والمحرِّكُ
/// كانَ يقرأُ البطاقةَ ولا يسألُ السجلَّ، فأيُّ تسويةٍ لاحقةٍ تبني على أساسٍ لا شاهدَ لهُ.
///
/// الورقةُ هنا لا تُمحِي ولا تُبدِّلُ: نسبتُها حركةٌ قائمةٌ كتابةٌ في عمودينِ فارغينِ
/// (ReferenceId وSourceLineId)، وتاريخُ العدِّ يسبقُ تاريخَ الإدخالِ في صفٍّ واحدٍ، والسطرُ
/// الذي لا يفسِّرُ رصيدَ الرفِّ يُرفَضُ بسببٍ مسمّى ولا يُعتمَدُ نصفَ اعتمادٍ. ومن راجعَ
/// نفسَهُ بعدَ يومٍ لا يجدُ رصيدَهُ مرّتينِ، ومن فكَّ النسبةَ بقيَتِ الحركةُ كمّا هي.
/// </summary>
public class HistoricalStockCountTests
{
    private static readonly DateTime CountDate = new DateTime(2026, 11, 18);
    private const string RouterCard = "ART-COUNT-ROUTER";
    private const string LampCard = "ART-COUNT-LAMP";

    private static readonly string[] CountTables = { "StockCountDocuments", "StockCountLines" };

    // العقدُ مكتوبُ اليدِ: النوعُ وقابليةُ الفراغِ والقيمةُ الافتراضيّةُ كما تُقرؤُها القاعدةُ.
    // «-» تعني لا افتراضيّاً — والنموذجُ لا يضعُ افتراضيّاً لعمودٍ منطقيٍّ، فمن كتبَهُ في
    // المرقّعِ اختلفَتِ القاعدتانِ بصمتٍ لا برقمٍ.
    private static readonly (string Table, string Column, string Spec)[] CountContract =
    {
        ("StockCountDocuments", "DocumentNumber", "varchar(32)|YES|-"),
        ("StockCountDocuments", "CountDate", "datetime(6)|NO|-"),
        ("StockCountDocuments", "EnteredAt", "datetime(6)|NO|-"),
        ("StockCountDocuments", "Scope", "varchar(16)|YES|-"),
        ("StockCountDocuments", "SourceReference", "varchar(96)|YES|-"),
        ("StockCountDocuments", "Status", "varchar(16)|YES|-"),
        ("StockCountDocuments", "WarehouseId", "int|YES|-"),
        ("StockCountDocuments", "ApprovedBy", "int|YES|-"),
        ("StockCountDocuments", "ApprovedAt", "datetime(6)|YES|-"),
        ("StockCountDocuments", "Notes", "longtext|YES|-"),
        ("StockCountLines", "StockCountDocumentId", "int|NO|-"),
        ("StockCountLines", "ProductId", "int|NO|-"),
        ("StockCountLines", "WarehouseId", "int|NO|-"),
        ("StockCountLines", "Quantity", "decimal(18,3)|NO|-"),
        ("StockCountLines", "UnitCost", "decimal(18,2)|YES|-"),
        ("StockCountLines", "CostSource", "varchar(16)|YES|-"),
        ("StockCountLines", "SourceVerified", "tinyint(1)|NO|-"),
    };

    private static readonly (string Table, string Column, string Rule)[] CountDeleteRules =
    {
        ("StockCountLines", "StockCountDocumentId", "RESTRICT"),
        ("StockCountLines", "ProductId", "RESTRICT"),
        ("StockCountLines", "WarehouseId", "RESTRICT"),
        ("StockCountDocuments", "WarehouseId", "SET NULL"),
    };

    /// <summary>الورقةُ تُرسَمُ من حركةِ الاستيرادِ لا من البطاقةِ: «ما عُدَّ» هوَ ما خرجَ منَ
    /// الملفِّ إلى السجلِّ، والبطاقةُ الحيّةُ قد تكونُ عدَّلَها أحدٌ بعدَ العدِّ.</summary>
    [MySqlFact]
    public async Task DraftIsDrawnFromTheImportMovementNotFromTheCard()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var draft = await db.CreateCount().AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");

        var line = Assert.Single(draft.Lines);
        Assert.Equal(12m, line.CountedQuantity);
        Assert.Equal(12m, line.ShelfQuantity);
        Assert.Equal(1, line.MovementCount);
        Assert.True(line.SourceVerified);
        Assert.Null(line.RejectionReason);
        Assert.Equal("Card", line.CostSource);
        Assert.Equal(30m, line.UnitCost);
        Assert.Equal(1, draft.VerifiedLines);
        Assert.Equal(0, draft.UnverifiedLines);
    }

    /// <summary>رفٌّ لا يُنتِجُهُ سجلُّهُ سطرٌ مرفوضٌ بسببٍ مسمّى، والورقةُ كلُّها لا تُوقَّعُ
    /// بسطرٍ واحدٍ غامضٍ: نصفُ تسويةٍ معتمدةٍ أخطرُ على الميزانِ من تسويةٍ معلَّقةٍ.</summary>
    [MySqlFact]
    public async Task UnexplainableShelfIsRefusedByNameNotSilently()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        // يدٌ في القاعدةِ تُنقصُ الرفَّ بلا حركةٍ: هذا بعينِهِ الرصيدُ الذي لا يفسِّرُهُ مصدرٌ.
        await db.ExecuteAsync($"UPDATE ProductStocks SET Quantity = Quantity - 1 WHERE ProductId = " +
            $"(SELECT Id FROM Products WHERE Code = '{RouterCard}')");

        var draft = await db.CreateCount().AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");

        var line = Assert.Single(draft.Lines);
        Assert.False(line.SourceVerified);
        Assert.Equal("سجلُّ الحركةِ لا يُنتِجُ رصيدَ الرفِّ", line.RejectionReason);
        Assert.Equal(1, draft.UnverifiedLines);

        var error = await Assert.ThrowsAsync<Exception>(() =>
            db.CreateCount().ApproveBaselineAsync(draft, userId: null));
        Assert.Contains("بلا مصدرٍ مُفسَّرٍ", error.Message);
        Assert.Equal(0, await db.CountAsync("StockCountDocuments"));
    }

    /// <summary>النسبةُ تُثبِتُ ولا تُغيِّرُ: العمودانِ يمتلئانِ، والكمّيَةُ والتاريخُ والاتجاهُ
    /// تبقى حرفياً كما كتبَها الاستيرادُ — لا عكسَ ولا إعادةَ كتابةٍ لبياناتٍ سابقةٍ.</summary>
    [MySqlFact]
    public async Task AttributionLinksTheMovementWithoutTouchingItsNumbers()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var before = await db.MovementRowAsync(RouterCard);
        Assert.Null(before.ReferenceId);
        Assert.Null(before.SourceLineId);

        var draft = await db.CreateCount().AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        var documentId = await db.CreateCount().ApproveBaselineAsync(draft, userId: null);

        var after = await db.MovementRowAsync(RouterCard);
        Assert.Equal(before.Quantity, after.Quantity);
        Assert.Equal(before.Date, after.Date);
        Assert.Equal(before.Direction, after.Direction);
        Assert.Equal("Import", after.ReferenceType);
        Assert.Equal(documentId, after.ReferenceId);
        Assert.NotNull(after.SourceLineId);

        // الورقةُ تحملُ تاريخَ العدِّ لا ساعةَ الإدخالِ: الفرقُ اثنا عشرَ يوماً من الحركةِ
        // لا يُقرأُ من أيِّ عمودٍ آخرَ، ومن خلطَهما بنى رصيدَ 18/11 ببيعِ 29/11.
        var stored = await db.ScalarAsync($"SELECT DATE_FORMAT(CountDate, '%Y-%m-%d') FROM StockCountDocuments WHERE Id = {documentId}");
        Assert.Equal("2026-11-18", stored);
        Assert.Equal("Approved", await db.ScalarAsync($"SELECT Status FROM StockCountDocuments WHERE Id = {documentId}"));
        Assert.Equal(1, await db.CountAsync("StockCountLines"));
    }

    /// <summary>لا يُحسَبُ الرصيدُ مرّتينِ: بعدَ اعتمادِ الورقةِ لا يبقى للاستيرادِ صاحبٌ
    /// فارغٌ يُنسَبُ إليهِ، ومن حاولَ ثانيةً يُرفَضُ بلفظِ الازدواجِ لا بصمتِ التحديثِ.</summary>
    [MySqlFact]
    public async Task ApprovedSourceIsNeverCountedTwice()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var count = db.CreateCount();
        var first = await count.AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        await count.ApproveBaselineAsync(first, userId: null);

        var again = await db.CreateCount().AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        var line = Assert.Single(again.Lines);
        Assert.False(line.SourceVerified);
        Assert.Contains("لا يُحسَبُ الرصيدُ مرّتينِ", line.RejectionReason);

        await Assert.ThrowsAsync<Exception>(() =>
            db.CreateCount().ApproveBaselineAsync(again, userId: null));
        Assert.Equal(1, await db.CountAsync("StockCountDocuments"));
        Assert.Equal(12m, await db.ShelfQuantityAsync(RouterCard));
    }

    /// <summary>التراجعُ عنِ الورقةِ يُمحُو نسبتَها لا أثرَ الحركةِ: العمودانِ يفرغانِ وتبقى
    /// الكمّيَةُ والتاريخُ، فالسجلُّ شاهدٌ لا مسودّةٌ تُعادُ رسمُها.</summary>
    [MySqlFact]
    public async Task UnattributionClearsTheLinkAndKeepsTheMovement()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var count = db.CreateCount();
        var draft = await count.AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        var documentId = await count.ApproveBaselineAsync(draft, userId: null);

        var released = await db.CreateCount().UnattributeAsync(documentId);

        Assert.Equal(1, released);
        var movement = await db.MovementRowAsync(RouterCard);
        Assert.Null(movement.ReferenceId);
        Assert.Null(movement.SourceLineId);
        Assert.Equal(12m, movement.Quantity);
        Assert.Equal("Draft", await db.ScalarAsync($"SELECT Status FROM StockCountDocuments WHERE Id = {documentId}"));
        Assert.Equal(12m, await db.ShelfQuantityAsync(RouterCard));
    }

    /// <summary>جوابُ السؤالِ الذي لا تسألُهُ المنصةُ اليومَ: كم على الرفِّ نهايةَ يومِ العدِّ،
    /// وما دخلَ وخرجَ بعدَهُ، وكم بقِيَ عندَ مساءِ كلِّ يومٍ — والعددُ يُنسَبُ إلى الورقةِ.</summary>
    [MySqlFact]
    public async Task BalanceTrailAnswersEveryDayAfterTheCount()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        var routerId = await db.CardIdAsync(RouterCard);
        var warehouseId = await db.MainWarehouseIdAsync();

        var count = db.CreateCount();
        var draft = await count.AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        await count.ApproveBaselineAsync(draft, userId: null);

        // صادرٌ بعدَ العدِّ بسبعةِ أيامٍ: لا بدَّ أنْ يظهرَ يومَهُ لا يومَ الورقةِ.
        await db.PostOutAsync(routerId, warehouseId, 5m, new DateTime(2026, 11, 25));
        await db.PostOutAsync(routerId, warehouseId, 2m, new DateTime(2026, 11, 27));

        var trail = await db.CreateCount().GetBalanceTrailAsync(routerId, warehouseId, CountDate,
            new DateTime(2026, 11, 30));

        Assert.Equal(12m, trail.OpeningQuantity);
        Assert.Contains("ورقةُ جردٍ", trail.OpeningSource);
        Assert.Equal(new[] { new DateTime(2026, 11, 25), new DateTime(2026, 11, 27) },
            trail.Days.Select(d => d.Date).ToArray());
        Assert.Equal(5m, trail.Days[0].OutQty);
        Assert.Equal(7m, trail.Days[0].Closing);
        Assert.Equal(2m, trail.Days[1].OutQty);
        Assert.Equal(5m, trail.Days[1].Closing);
        Assert.Equal(5m, trail.ClosingQuantity);
    }

    /// <summary>مسردُ الثمنِ المجهولِ يسمّي رفوفاً لا ثمنَ لها ولا يخترعُ لها واحداً: قيمةُ
    /// المخزونِ وربحُ العامِ كلاهما يُبنى على هذا الفراغِ، ومن ملأَهُ بصفرٍ قرَأَ بضاعةً مجاناً.</summary>
    [MySqlFact]
    public async Task CostGapRegisterNamesUnpricedShelvesOnly()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        await db.SeedImportedCardAsync(LampCard, quantity: 7m, cost: 0m, asOf: CountDate);

        var gaps = await db.CreateCount().GetCostGapsAsync();

        var gap = Assert.Single(gaps);
        Assert.Equal(LampCard, gap.Code);
        Assert.Equal(7m, gap.Quantity);

        var draft = await db.CreateCount().AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        Assert.Equal(2, draft.Lines.Count);
        Assert.Equal(1, draft.UnpricedLines);
        Assert.Contains(draft.Lines, l => l.Code == LampCard && l.CostSource == "Unpriced" && l.UnitCost == null);
        Assert.Contains(draft.Lines, l => l.Code == RouterCard && l.SourceVerified);
    }

    /// <summary>العقدُ مسمّىٌ حرفياً لا منسوخٌ من أحدِ الطرفَينِ: لو قُسَّ النموذجُ مقابلَ
    /// المرقّعِ لانقلبَ الحاجزُ شاهداً زوراً يُبرِّئُ نفسَهُ حين يتغيّرُ الطرفانِ معاً — وهوَ ما
    /// حدثَ بالتمامِ في هذهِ الورقةِ، إذ مرَّ أخضرَ على «DEFAULT 0» لا يبنيهِ النموذجُ لأنَّ
    /// المرقّعَ يبني جدولاً ناقصاً من النموذجِ لا من نصِّهِ. الآنَ الاتّساعُ مكتوبٌ رقماً:
    /// من بدَّلَ HasPrecision حمَرَ المقياسُ، وعلى قاعدةٍ لا تعرفُ الجدولَينِ تُبنى الورقةُ
    /// بمخطَّطِ الإنتاجِ نفسِهِ فلا تُقرَأُ تسويةُ المعزولةِ غيرَ التي تُكتَبُ على الحيّةِ.</summary>
    [MySqlFact]
    public async Task ThePatcherBuildsWhatTheModelDescribes()
    {
        await using var modeled = await CountPlate.CreateAsync();
        await using var upgraded = await CountPlate.CreateAsync();

        await upgraded.DropCountTablesAsync();
        foreach (var table in CountTables)
            Assert.True("0" == await upgraded.ScalarAsync(
                    "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() " +
                    $"AND TABLE_NAME = '{table}'"),
                $"{table} كانَ موجوداً قبلَ النداءِ — السؤالُ لا يسألُ ترقيةً.");

        using (var context = upgraded.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        foreach (var (table, column, spec) in CountContract)
        {
            Assert.Equal(spec, await modeled.ColumnSpecAsync(table, column));
            Assert.Equal(spec, await upgraded.ColumnSpecAsync(table, column));
        }

        // الفهرسُ الفريدُ معنى الورقةِ لا زينةُ أدائِها: سطرانِ لمادةٍ في رفٍّ واحدٍ
        // في وثيقةٍ واحدةٍ رصيدٌ يُعدُّ مرّتينِ — فيُسمَّى القيدُ ويُطلَبُ لا يُقارَنُ بهدوءٍ.
        foreach (var table in CountTables)
            Assert.Equal(await modeled.UniqueKeysAsync(table), await upgraded.UniqueKeysAsync(table));
        Assert.Contains("IX_StockCountLines_StockCountDocumentId_ProductId_WarehouseId",
            await upgraded.UniqueKeysAsync("StockCountLines"));

        // الحذفُ لا يُمحِي الشاهدَ: سطرُ الجردِ يتبعُ وثيقَتَهُ ومادتَهُ ورفَّهُ بالتقييدِ،
        // ورأسُ الورقةِ يُطلِقُ مستودعَهُ إلى الفراغِ. لو انقلبت واحدةٌ إلى CASCADE مُحِيَت
        // شهادةُ رصيدٍ بحذفِ بطاقةٍ، وهوَ عينُ ما جاءت هذهِ الورقةُ لتمنعَهُ.
        foreach (var (table, column, rule) in CountDeleteRules)
        {
            Assert.Equal(rule, await modeled.DeleteRuleAsync(table, column));
            Assert.Equal(rule, await upgraded.DeleteRuleAsync(table, column));
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: الجردُ صفحةٌ في قاعدةٍ لا في ذاكرة.";
        }
    }

    /// <summary>لوحةٌ رَمِيّةٌ بمصدرٍ واحدٍ: الاستيرادُ يُخلِّفُ حركةً واحدةً لكلِّ مادةٍ،
    /// واليدُ في القاعدةِ هي ما يكسرُ التطابقَ لأنَّ الورقةَ تُسألُ عنهُ لا عن البطاقةِ.</summary>
    private sealed class CountPlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private readonly string _connectionString;
        private bool _disposed;

        private CountPlate(string admin, string databaseName, string connectionString,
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

        public static async Task<CountPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_count_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await using var command = new MySqlCommand(
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", connection);
                await command.ExecuteNonQueryAsync();
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var plate = new CountPlate(
                admin.ToString(), name, connectionString,
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)).Options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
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

        public StockService CreateStock(AppDbContext context) => new(context, CreateBranches(context));

        public AuditService CreateAudit(AppDbContext context) =>
            new(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);

        public StockCountService CreateCount()
        {
            var context = CreateContext();
            return new StockCountService(context, CreateAudit(context));
        }

        /// <summary>بطاقةٌ دخلَتِ الرفَّ باسمِ الاستيرادِ: الطريقُ الشرعيُّ وحدَهُ، لأنَّ صِفراً
        /// يُكتَبُ في ProductStocks بيدِهِ رصيدٌ لا حركةَ لهُ — وهوَ ما تجيءُ الورقةُ
        /// لتكشفَهُ لا لتُعيدَهُ.</summary>
        public async Task SeedImportedCardAsync(string code, decimal quantity, decimal cost, DateTime asOf)
        {
            await using var context = CreateContext();
            var product = new Product
            {
                Code = code, Name = "مادةُ الجردِ", Unit = "قطعة",
                CostPrice = cost, SellPrice = 100m, PriceCurrency = "USD",
                Quantity = 0, IsActive = true, CreatedAt = DateTime.Now,
            };
            context.Products.Add(product);
            await context.SaveChangesAsync();

            product.Quantity = quantity;
            await CreateStock(context).AlignToAsync(product, null, "Import",
                "رصيدٌ من استيرادِ ShamTechPOS", null, adoptLegacy: false);
            await context.SaveChangesAsync();

            await ExecuteAsync($"UPDATE MaterialMovements SET Date = '{asOf:yyyy-MM-dd HH:mm:ss}' " +
                $"WHERE ProductId = {product.Id} AND ReferenceType = 'Import'");
        }

        public async Task PostOutAsync(int productId, int warehouseId, decimal quantity, DateTime asOf)
        {
            await using var context = CreateContext();
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            await CreateStock(context).PostAsync(new StockPosting
            {
                Product = product,
                WarehouseId = warehouseId,
                Direction = "Out",
                Quantity = quantity,
                ReferenceType = "Manual",
                Notes = "صادرٌ بعدَ الجردِ",
                EnforceAvailability = true,
                AsOfDate = asOf,
            });
            await context.SaveChangesAsync();
        }

        public async Task<int> CardIdAsync(string code)
        {
            await using var context = CreateContext();
            return await context.Products.Where(p => p.Code == code).Select(p => p.Id).SingleAsync();
        }

        public async Task<int> MainWarehouseIdAsync()
        {
            await using var context = CreateContext();
            return (await CreateStock(context).GetMainWarehouseAsync()).Id;
        }

        public async Task<decimal> ShelfQuantityAsync(string code)
        {
            await using var context = CreateContext();
            var id = await CardIdAsync(code);
            return await context.ProductStocks.Where(s => s.ProductId == id).SumAsync(s => s.Quantity);
        }

        public async Task<(decimal Quantity, DateTime Date, string Direction, string ReferenceType,
            int? ReferenceId, int? SourceLineId)> MovementRowAsync(string code)
        {
            var raw = await ScalarAsync(
                "SELECT CONCAT(IFNULL(CAST(m.Quantity AS CHAR), 'NULL'), '|', " +
                "DATE_FORMAT(m.Date, '%Y-%m-%d %H:%i:%s'), '|', m.Direction, '|', m.ReferenceType, '|', " +
                "IFNULL(m.ReferenceId, 'NULL'), '|', IFNULL(m.SourceLineId, 'NULL')) " +
                $"FROM MaterialMovements m JOIN Products p ON p.Id = m.ProductId WHERE p.Code = '{code}' " +
                "AND m.ReferenceType = 'Import' LIMIT 1");
            var parts = raw.Split('|');
            return (
                decimal.Parse(parts[0], CultureInfo.InvariantCulture),
                DateTime.Parse(parts[1], CultureInfo.InvariantCulture),
                parts[2], parts[3],
                parts[4] == "NULL" ? null : int.Parse(parts[4], CultureInfo.InvariantCulture),
                parts[5] == "NULL" ? null : int.Parse(parts[5], CultureInfo.InvariantCulture));
        }

        public async Task<int> CountAsync(string table) =>
            int.Parse(await ScalarAsync($"SELECT COUNT(*) FROM {table}"), CultureInfo.InvariantCulture);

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

        /// <summary>إسقاطُ الجدولَينِ في اتصالٍ واحدٍ: «FOREIGN_KEY_CHECKS» اسمُها جلسةٌ،
        /// فمن أسقَطَ في اتصالٍ وأعادَ الفحصَ في آخرَ تركَ الربطَ يمنعُ الإسقاطَ — والقياسُ
        /// حينَها يسقطُ هو لا البياناتُ.</summary>
        public async Task DropCountTablesAsync()
        {
            await using var connection = await OpenAsync();
            await using (var off = new MySqlCommand("SET FOREIGN_KEY_CHECKS = 0", connection))
                await off.ExecuteNonQueryAsync();
            foreach (var table in CountTables)
            {
                await using var drop = new MySqlCommand($"DROP TABLE IF EXISTS `{table}`", connection);
                await drop.ExecuteNonQueryAsync();
            }
            await using var on = new MySqlCommand("SET FOREIGN_KEY_CHECKS = 1", connection);
            await on.ExecuteNonQueryAsync();
        }

        /// <summary>الاتّساعُ كما تقرؤُهُ القاعدةُ: النوعُ وقابليةُ الفراغِ والافتراضيُّ —
        /// ثلاثةُها معاً، لأنَّ «decimal» بلا دقّتِهِ رقمٌ آخرُ لا يُفرَّقُ عن (65,30).</summary>
        public async Task<string> ColumnSpecAsync(string table, string column) =>
            await ScalarAsync("SELECT CONCAT(COLUMN_TYPE, '|', IS_NULLABLE, '|', IFNULL(COLUMN_DEFAULT, '-')) " +
                "FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
                $"AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'");

        /// <summary>مفاتيحُ التفرُّدِ باسمِها وترتيبِ أعمدتِها: «موجودٌ» لا تكفي، فعمودٌ
        /// زائدٌ أو تسلسلٌ مقلوبٌ يُبطلُ قيدَ العدِّ الواحدِ.</summary>
        public async Task<string> UniqueKeysAsync(string table) =>
            await ScalarAsync("SELECT GROUP_CONCAT(CONCAT(INDEX_NAME, ':', SEQ_IN_INDEX, ':', COLUMN_NAME) " +
                "ORDER BY INDEX_NAME, SEQ_IN_INDEX) FROM information_schema.STATISTICS " +
                "WHERE TABLE_SCHEMA = DATABASE() " +
                $"AND TABLE_NAME = '{table}' AND NON_UNIQUE = 0 AND INDEX_NAME <> 'PRIMARY'") ?? "";

        /// <summary>قاعدةُ الحذفِ لا وجودُ الربطِ وحدَهُ: «RESTRICT» معنى الورقةِ لا زينةُ
        /// أدائِها، فربطٌ يحذفُ بصمتٍ أوراقَ الجردِ كلَّما حذفتَ مادةً هو ضدُّ ما جاءتْ لهُ.
        /// لا صفٌّ = لا ربطَ على العمودِ أصلاً، والاختبارُ يقرأُ «NO-FOREIGN-KEY» لا فراغاً.</summary>
        public async Task<string> DeleteRuleAsync(string table, string column)
        {
            var rule = await ScalarAsync(
                "SELECT rc.DELETE_RULE FROM information_schema.REFERENTIAL_CONSTRAINTS rc " +
                "JOIN information_schema.KEY_COLUMN_USAGE kcu " +
                "ON kcu.CONSTRAINT_SCHEMA = rc.CONSTRAINT_SCHEMA AND kcu.CONSTRAINT_NAME = rc.CONSTRAINT_NAME " +
                "WHERE rc.CONSTRAINT_SCHEMA = DATABASE() " +
                $"AND kcu.TABLE_NAME = '{table}' AND kcu.COLUMN_NAME = '{column}'");
            return string.IsNullOrEmpty(rule) ? "NO-FOREIGN-KEY" : rule;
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
