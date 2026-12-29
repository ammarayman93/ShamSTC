using System;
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
/// لا بابَ يكتبُ ثمنًا بلا شاهدٍ (#9).
///
/// بطاقةُ الموادِ كانت تُبدَّلُ رقمَها ولا تُخبِرُ أحداً: لا مَن كتبَ، ولا من أينَ جاءَ
/// الرقمُ، ولا أيُّ يقينٍ بقيَ بعدَ المزجِ. هكذا صارتِ التكلفةُ المجهولةُ في رفٍّ «مؤكدةً»
/// في تقريرٍ، والمتوسِّطُ الممزوجُ بجهلٍ يُسمَّى ربحَ السنةِ. اليومَ كلُّ كتابةٍ — فاتورةُ
/// شراءٍ، يدُ موظفٍ، بطاقةٌ جديدةٌ، ملفُّ استيرادٍ، عكسُ مستندٍ — تخلِّفُ سطراً في سجلٍّ
/// لا يُعدَّلُ ولا يُمحَى، وتحملُ البطاقةُ وسمَ رقمِهِ لا وسمَ يدِهِ.
///
/// والقاعدةُ على نفسِها تُختَبَرُ لا على قولِها: صفرُ البطاقةِ لا يُسمَّى يقيناً، و«مؤكدةٌ»
/// بلا اسمِ ورقةٍ تُرفَضُ ولا تُخزَّنُ نصفَ رفضٍ، ورقمٌ جديدٌ لا يرثُ شاهدَ القديمِ،
/// ومتوسِّطٌ مع وعاءٍ مجهولٍ يبقى مجهولاً.
/// </summary>
public class CostProvenanceRegisterTests
{
    private const string RouterCard = "ART-COST-ROUTER";
    private const string LampCard = "ART-COST-LAMP";

    private static readonly string[] RegisterTables = { "CostChangeEntries" };

    // العقدُ مكتوبُ اليدِ كما تقرؤُهُ القاعدةُ، لا منسوخاً من النموذجِ: لو قورِنَ النموذجُ
    // بالنموذجِ لانقلبَ الحاجزُ شاهداً زوراً يُبرِّئُ نفسَهُ حين يتغيّرُ الطرفانِ معاً.
    private static readonly (string Table, string Column, string Spec)[] RegisterContract =
    {
        ("CostChangeEntries", "ProductId", "int|NO|-"),
        ("CostChangeEntries", "CostBefore", "decimal(18,2)|YES|-"),
        ("CostChangeEntries", "CostAfter", "decimal(18,2)|NO|-"),
        ("CostChangeEntries", "Confidence", "varchar(16)|YES|-"),
        ("CostChangeEntries", "Source", "varchar(16)|YES|-"),
        ("CostChangeEntries", "SourceReference", "varchar(96)|YES|-"),
        ("CostChangeEntries", "ActorId", "int|YES|-"),
        ("CostChangeEntries", "ActorName", "varchar(80)|YES|-"),
        ("CostChangeEntries", "At", "datetime(6)|NO|-"),
        ("CostChangeEntries", "Note", "longtext|YES|-"),
        ("Products", "CostConfidence", "varchar(16)|YES|-"),
        ("Products", "CostBasis", "varchar(96)|YES|-"),
        ("SalesInvoiceItems", "UnitCostConfidence", "varchar(16)|YES|-"),
    };

    /// <summary>ترقيةُ الإنتاجِ تبني السجلَّ وتُعيدُ عمودَيِ البطاقةِ ووسمَ يقينِ السطرِ:
    /// الجدولُ من مخطَّطِ النموذجِ، والأعمدةُ من «ALTER» اليدويِّ — ومن ظَنَّ أنَّ المرقّعَ
    /// يبني كلَّ شيءٍ تركَ بطاقةً حيّةً بلا خانةٍ يكتبُ فيها يقينَهُ، وتركَ سطورَ الماضي
    /// تحملُ أرقاماً لا شاهدَ لها.</summary>
    [MySqlFact]
    public async Task ThePatcherBuildsTheCostWitnessToo()
    {
        await using var modeled = await CostPlate.CreateAsync();
        await using var upgraded = await CostPlate.CreateAsync();

        await upgraded.DropRegisterAndCardColumnsAsync();
        foreach (var table in RegisterTables)
            Assert.Equal("0", await upgraded.ScalarAsync(
                "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() " +
                $"AND TABLE_NAME = '{table}'"));
        Assert.Equal("", await upgraded.ColumnSpecAsync("Products", "CostConfidence"));
        Assert.Equal("", await upgraded.ColumnSpecAsync("SalesInvoiceItems", "UnitCostConfidence"));

        using (var context = upgraded.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        foreach (var (table, column, spec) in RegisterContract)
        {
            Assert.Equal(spec, await modeled.ColumnSpecAsync(table, column));
            Assert.Equal(spec, await upgraded.ColumnSpecAsync(table, column));
        }

        foreach (var table in RegisterTables)
            Assert.Equal(await modeled.UniqueKeysAsync(table), await upgraded.UniqueKeysAsync(table));

        // الشاهدُ لا يُمحَى بمحوِ البطاقةِ: RESTRICT على ProductId يعني أنَّ حذفَ مادةٍ
        // لها سجلُّ تكلفةٍ يُرفَضُ، لا أنَّ سجلَّها يُسحَبُ بصمتٍ خلفَها.
        Assert.Equal("RESTRICT", await modeled.DeleteRuleAsync("CostChangeEntries", "ProductId"));
        Assert.Equal("RESTRICT", await upgraded.DeleteRuleAsync("CostChangeEntries", "ProductId"));
    }

    /// <summary>بطاقةٌ ثمنُها صفرٌ لا تُسمَّى «مؤكدةً» ولو ادّعى كاتبُها: صفرٌ مُوقَّعٌ
    /// بضاعةٌ مجاناً في كلِّ ميزانٍ وربحٌ كاملٌ في كلِّ فاتورةٍ، والرقمُ الذي لا يُعرَفُ
    /// من أينَ جاءَ جهلٌ مسمّىً لا علمٌ مكتومٌ.</summary>
    [MySqlFact]
    public async Task AZeroCardIsNeverCalledCertain()
    {
        await using var db = await CostPlate.CreateAsync();
        var cardId = await db.SeedCardAsync(RouterCard, cost: 0m, quantity: 0m);

        await using (var context = db.CreateContext())
        {
            var card = await context.Products.SingleAsync(p => p.Id == cardId);
            var entry = await db.CreateCost(context).RecordAsync(card, 0m,
                CostConfidence.Confirmed, "Manual", "وصلُ موردٍ ١٢", actorId: null);
            Assert.NotNull(entry);
            await context.SaveChangesAsync();
        }

        Assert.Equal(CostConfidence.Unknown, await db.CardConfidenceAsync(cardId));
        Assert.Equal("Unknown", await db.RegisterValueAsync(cardId, "Confidence"));
        Assert.Equal("0.00", await db.RegisterValueAsync(cardId, "CostAfter"));
    }

    /// <summary>«مؤكدةٌ» بلا مستندٍ تُرفَضُ ولا تُخزَّنُ نصفَ رفضٍ: البطاقةُ تبقى كما كانتْ،
    /// والسجلُّ يبقى كما كانَ — من مرَّ بالبابِ الخاطئِ لا يُكافَأُ بوسمٍ جديدٍ.</summary>
    [MySqlFact]
    public async Task CertaintyWithoutADocumentIsRefusedAndWritesNothing()
    {
        await using var db = await CostPlate.CreateAsync();
        var cardId = await db.SeedCardAsync(RouterCard, cost: 25m, quantity: 4m);

        await using (var context = db.CreateContext())
        {
            var card = await context.Products.SingleAsync(p => p.Id == cardId);
            var error = await Assert.ThrowsAsync<ArgumentException>(() =>
                db.CreateCost(context).RecordAsync(card, 25m,
                    CostConfidence.Confirmed, "Manual", null, actorId: null));
            Assert.Contains("بلا مستندٍ", error.Message);
        }

        Assert.Equal(CostConfidence.Unknown, await db.CardConfidenceAsync(cardId));
        Assert.Equal(0, await db.RegisterRowsAsync(cardId));
    }

    /// <summary>التكلفةُ اللاحقةُ تُربَطُ بمصدرِها وتُسمّى كاتبَها وساعتَها: هذا هوَ البابُ
    /// الذي طلبَهُ المُدقِّقُ لبطاقاتِ 203 الموادِ — رقمٌ يُدخَلُ اليومَ باسمِ ورقتِهِ لا
    /// بتاريخِ الشاشةِ، ومن لا ورقةَ لهُ وسَمَ تقديرًا فعملَ الدفترُ عليهِ.</summary>
    [MySqlFact]
    public async Task ALaterEntryNamesItsDocumentItsActorAndItsHour()
    {
        await using var db = await CostPlate.CreateAsync();
        var cardId = await db.SeedCardAsync(RouterCard, cost: 0m, quantity: 6m);
        var actorId = await db.SeedActorAsync("ammar");

        await using (var context = db.CreateContext())
        {
            var service = db.CreateMaterials(context);
            await service.Update(cardId, new UpdateMaterialDto
            {
                Name = "بطاقةُ الموادِ",
                CostPrice = 30m,
                SellPrice = 52m,
                CostConfidence = CostConfidence.Confirmed,
                CostSourceReference = "فاتورةُ شراءٍ رقم ٧٧"
            }, actorId);
        }

        Assert.Equal(CostConfidence.Confirmed, await db.CardConfidenceAsync(cardId));
        Assert.Equal("فاتورةُ شراءٍ رقم ٧٧", await db.CardBasisAsync(cardId));
        Assert.Equal(1, await db.RegisterRowsAsync(cardId));
        Assert.Equal("Manual", await db.RegisterValueAsync(cardId, "Source"));
        Assert.Equal("فاتورةُ شراءٍ رقم ٧٧", await db.RegisterValueAsync(cardId, "SourceReference"));
        Assert.Equal("ammar", await db.RegisterValueAsync(cardId, "ActorName"));
        Assert.Equal(actorId.ToString(CultureInfo.InvariantCulture),
            await db.RegisterValueAsync(cardId, "ActorId"));

        // الساعةُ لا اليومُ: ثلاثُ كتاباتٍ في دقيقةٍ قصَةٌ بترتيبِها، ومن ضاعَ ترتيبُها
        // ضاعَ جوابُ «أيُّ رقمٍ كانَ على البطاقةِ حينَ بيعَ هذا الصنفُ؟».
        var at = DateTime.Parse(await db.RegisterValueAsync(cardId, "At"), CultureInfo.InvariantCulture);
        Assert.True((DateTime.Now - at).Duration() < TimeSpan.FromMinutes(5),
            $"ساعةُ الشاهدِ بعيدةٌ عن ساعةِ الطلبِ: {at:O}");
    }

    /// <summary>رقمٌ جديدٌ لا يرثُ شاهدَ الرقمِ القديمِ: بطاقةٌ أُكِّدتْ بفاتورةٍ ثم بدَّلَ
    /// موظفٌ ثمنَها بلا ورقةٍ ثانيةٍ تقديريٌّ من تلكَ اللحظةِ، لأنَّ اليقينَ صفةُ المستندِ
    /// لا صفةُ الشاشةِ — والشاشةُ التي تُبقي «مؤكدةً» بعدَ أن كتبتْ رقمَها وحدَها تكذبُ.</summary>
    [MySqlFact]
    public async Task ANewNumberDoesNotInheritTheOldWitness()
    {
        await using var db = await CostPlate.CreateAsync();
        var cardId = await db.SeedCardAsync(RouterCard, cost: 20m, quantity: 6m);

        await using (var context = db.CreateContext())
            await db.CreateCost(context).RecordAsync(await context.Products.SingleAsync(p => p.Id == cardId),
                20m, CostConfidence.Confirmed, "Purchase", "INV-11", actorId: null);

        await using (var context = db.CreateContext())
            await db.CreateMaterials(context).Update(cardId, new UpdateMaterialDto
            {
                Name = "بطاقةُ الموادِ",
                CostPrice = 35m,
                SellPrice = 52m
            }, userId: null);

        Assert.Equal(2, await db.RegisterRowsAsync(cardId));
        Assert.Equal(CostConfidence.Estimated, await db.CardConfidenceAsync(cardId));
        // السطرُ الأخيرُ (الأحدثُ) رقمٌ بلا ورقةٍ: لا وسمَ «مؤكدةٌ» ولا تسميةٌ مستعارةٌ
        // من شاهدِ الرقمِ الذي مضى.
        Assert.Equal("Estimated", await db.RegisterValueAsync(cardId, "Confidence"));
        Assert.Equal("NULL", await db.RegisterValueAsync(cardId, "SourceReference"));
        Assert.Equal("", await db.CardBasisAsync(cardId));
    }

    /// <summary>متوسِّطٌ مع وعاءٍ مجهولٍ يبقى مجهولاً: فاتورةٌ حقيقيةٌ دخلتْ على بطاقةٍ
    /// ثمنُها من استيرادٍ لا مستندَ لهُ لا تُنتِجُ وعاءً مؤكدًا، لأنَّ الرقمَ القديمَ ما زالَ
    /// في نصيبِ البضاعةِ المباعةِ. التقديرُ أمانةُ كاتبِهِ، والمجهولُ لا يُعدِي بالأقوى.</summary>
    [MySqlFact]
    public async Task AMixIntoAnUnwitnessedPoolStaysUnwitnessed()
    {
        await using var db = await CostPlate.CreateAsync();
        var cardId = await db.SeedCardAsync(RouterCard, cost: 10m, quantity: 10m, confidence: null);

        await using (var context = db.CreateContext())
        {
            var card = await context.Products.SingleAsync(p => p.Id == cardId);
            await db.CreateCost(context).RecordAsync(card, 10m,
                CostConfidence.Confirmed, "Purchase", "INV-40", CostWriteBasis.Averaged, actorId: null);
        }

        Assert.Equal(CostConfidence.Unknown, await db.CardConfidenceAsync(cardId));
        Assert.Equal(CostConfidence.Unknown, await db.RegisterValueAsync(cardId, "Confidence"));
        // المستندُ يبقى مكتوبًا ولو ضعفَ الوسمُ: من حذفَ الشاهدَ لأنَّهُ «غيرُ مفيدٍ»
        // أطفأَ نورَ السؤالِ لا السؤالَ.
        Assert.Equal("INV-40", await db.RegisterValueAsync(cardId, "SourceReference"));
    }

    /// <summary>بابُ الشراءِ السريعِ يشهدُ بما معهُ حرفيّاً: وعاءٌ فارغٌ دخلَهُ رقمٌ معَ
    /// رقمِ فاتورةٍ تأكيدٌ، ومورِّدٌ بلا ورقٍ تقديرٌ — اليقينُ دعوى ورقةٍ مسمّاةٍ لا دعوى
    /// معروفٍ عندَ الناسِ، والاسمُ وحدَهُ لا يُنتِجُ ربحًا نهائيًّا في تقريرٍ.</summary>
    [MySqlFact]
    public async Task TheQuickPurchaseDoorWitnessesWhatItActuallyHolds()
    {
        await using var db = await CostPlate.CreateAsync();
        var withInvoice = await db.SeedCardAsync(RouterCard, cost: 0m, quantity: 0m);
        var supplierOnly = await db.SeedCardAsync(LampCard, cost: 0m, quantity: 0m);

        await using (var context = db.CreateContext())
        {
            var purchases = db.CreatePurchases(context);
            await purchases.Create(new CreatePurchaseDto
            {
                ProductId = withInvoice, Quantity = 4m, CostPerUnit = 12m,
                Supplier = "مورِّدُ القرطاسيةِ", InvoiceNumber = "INV-2026/77",
                UpdateProductCostPrice = true
            });
            await purchases.Create(new CreatePurchaseDto
            {
                ProductId = supplierOnly, Quantity = 4m, CostPerUnit = 12m,
                Supplier = "مورِّدٌ بلا ورقةٍ", UpdateProductCostPrice = true
            });
        }

        Assert.Equal(CostConfidence.Confirmed, await db.CardConfidenceAsync(withInvoice));
        Assert.Equal(CostConfidence.Estimated, await db.CardConfidenceAsync(supplierOnly));
        Assert.Equal("Purchase", await db.RegisterValueAsync(withInvoice, "Source"));
        Assert.Equal("INV-2026/77", await db.RegisterValueAsync(withInvoice, "SourceReference"));
        // الاسمُ باقٍ في السجلِّ ولو ضعفَ الوسمُ: من منعَ اليقينَ فلا يمنعَ السؤالَ،
        // والمُدقِّقُ يحتاجُ أنْ يجدَ أيُّ مورِّدٍ خلفَ هذا الرقمِ.
        Assert.Equal("مورِّدٌ بلا ورقةٍ", await db.RegisterValueAsync(supplierOnly, "SourceReference"));
        Assert.Equal("Estimated", await db.RegisterValueAsync(supplierOnly, "Confidence"));
    }

    /// <summary>العكسُ كتابةٌ ولا يرقى باليقينِ: حُذفَتِ الفاتورةُ فرجعَ الوعاءُ رقمًا
    /// محسوبًا، وبقيَ وسمُهُ ما كانَ — محوُ مستندٍ ليسَ إثباتاً لمستندٍ آخرَ، والسطرُ
    /// الجديدُ في السجلِّ يسمّي الورقةَ التي لُغِيَت لا يُمحِيها.</summary>
    [MySqlFact]
    public async Task ReversalWritesItsWitnessWithoutLiftingCertainty()
    {
        await using var db = await CostPlate.CreateAsync();
        // وعاءٌ مُقدَّرٌ له أصلٌ: بطاقةٌ ثمنُها 20 من ورقةٍ قديمةٍ وعلى الرفِّ عشرتُها.
        var cardId = await db.SeedCardAsync(RouterCard, cost: 20m, quantity: 10m,
            confidence: CostConfidence.Estimated);

        int purchaseId;
        await using (var context = db.CreateContext())
            purchaseId = (await db.CreatePurchases(context).Create(new CreatePurchaseDto
            {
                ProductId = cardId, Quantity = 10m, CostPerUnit = 20m,
                InvoiceNumber = "INV-31", UpdateProductCostPrice = true
            })).Id;

        var beforeDeletion = await db.RegisterRowsAsync(cardId);
        Assert.Equal(1, beforeDeletion);
        Assert.Equal(CostConfidence.Estimated, await db.CardConfidenceAsync(cardId));

        await using (var context = db.CreateContext())
            Assert.True(await db.CreatePurchases(context).Delete(purchaseId, userId: null));

        Assert.Equal(beforeDeletion + 1, await db.RegisterRowsAsync(cardId));
        Assert.Equal("Reversal", await db.RegisterValueAsync(cardId, "Source"));
        Assert.Equal("INV-31", await db.RegisterValueAsync(cardId, "SourceReference"));
        // العكسُ معَ وعاءٍ أضعفَ منهُ لا يُخرِجُ «مؤكدةً»: الأضعفُ يسودُ في الاتجاهينِ.
        Assert.Equal(CostConfidence.Estimated, await db.RegisterValueAsync(cardId, "Confidence"));
        Assert.Equal(CostConfidence.Estimated, await db.CardConfidenceAsync(cardId));
    }

    /// <summary>الشاهدُ لا يُمحَى بحذفِ البطاقةِ: محاولةُ حذفِ مادةٍ لها سجلُّ تكلفةٍ
    /// تُرفَضُ من القاعدةِ نفسها، فلا طريقَ إلى «ربحٍ بلا سؤالٍ» بمسحِ الإثباتِ.</summary>
    [MySqlFact]
    public async Task TheCardCannotTakeItsWitnessWithItWhenDeleted()
    {
        await using var db = await CostPlate.CreateAsync();
        var cardId = await db.SeedCardAsync(RouterCard, cost: 12m, quantity: 3m);
        await using (var context = db.CreateContext())
            await db.CreateCost(context).RecordAsync(await context.Products.SingleAsync(p => p.Id == cardId),
                12m, CostConfidence.Estimated, "Manual", null, actorId: null, note: "وسمٌ بلا تغييرِ الرقمِ");

        await Assert.ThrowsAnyAsync<MySqlException>(() => db.ExecuteAsync(
            $"DELETE FROM Products WHERE Id = {cardId}"));

        Assert.Equal(1, await db.RegisterRowsAsync(cardId));
    }

    // ==================== القاعدةُ العابرةُ (صحنُ الاختبارِ) ====================

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: شاهدُ التكلفةِ صفحةٌ في قاعدةٍ لا في ذاكرة.";
        }
    }

    /// <summary>صحنٌ ببطاقتينِ وكاتبٍ واحدٍ: الأبوابُ كلُّها تُفتَحُ من خدماتِ الإنتاجِ
    /// نفسِها، لأنَّ الاختبارَ الذي يبني وسمًا بيدِهِ يقيسُ شيفرتَهُ لا شيفرةَ المنصةِ.</summary>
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

        public CostProvenanceService CreateCost(AppDbContext context) =>
            new(context, CreateAudit(context));

        public MaterialService CreateMaterials(AppDbContext context) =>
            new(context, CreateStock(context), CreateBranches(context), CreateCost(context));

        public PurchaseService CreatePurchases(AppDbContext context) =>
            new(context, CreateStock(context), CreateBranches(context), CreateCost(context));

        /// <summary>بطاقةٌ بوسمٍ معلومٍ: «null» تعني بطاقةً قديمةً لم تُسألْ قطُّ، وهيَ حالةُ
        /// أكثرِ البطاقاتِ في الإنتاجِ ولا تُختَبَرُ لأنَّ أحداً لم يسألْها.</summary>
        public async Task<int> SeedCardAsync(string code, decimal cost, decimal quantity,
            string confidence = null)
        {
            await using var context = CreateContext();
            var card = new Product
            {
                Code = code, Name = "بطاقةُ الشاهدِ", Unit = "قطعة",
                CostPrice = cost, SellPrice = 52m, PriceCurrency = "USD",
                CostConfidence = confidence, Quantity = quantity,
                IsActive = true, CreatedAt = DateTime.Now
            };
            context.Products.Add(card);
            await context.SaveChangesAsync();
            if (quantity > 0m)
            {
                var shelf = await CreateStock(context).GetMainWarehouseAsync();
                context.ProductStocks.Add(new ProductStock
                {
                    ProductId = card.Id, WarehouseId = shelf.Id, Quantity = quantity
                });
                await context.SaveChangesAsync();
            }
            return card.Id;
        }

        public async Task<int> SeedActorAsync(string username)
        {
            await using var context = CreateContext();
            var user = new User
            {
                Username = username, Password = "x", FullName = username,
                Role = "Admin", Status = "Active", CreatedAt = DateTime.Now
            };
            context.Users.Add(user);
            await context.SaveChangesAsync();
            return user.Id;
        }

        public async Task<string> CardConfidenceAsync(int cardId)
        {
            var raw = await ScalarAsync($"SELECT IFNULL(CostConfidence, 'Unset') FROM Products WHERE Id = {cardId}");
            return raw == "Unset" ? CostConfidence.Unknown : raw;
        }

        public async Task<string> CardBasisAsync(int cardId) =>
            await ScalarAsync($"SELECT IFNULL(CostBasis, '') FROM Products WHERE Id = {cardId}") ?? "";

        public async Task<int> RegisterRowsAsync(int cardId) =>
            int.Parse(await ScalarAsync($"SELECT COUNT(*) FROM CostChangeEntries WHERE ProductId = {cardId}"),
                CultureInfo.InvariantCulture);

        /// <summary>سطرٌ أحدثُهُ أولاً: «الأخيرُ» في السجلِّ هوَ حالةُ البطاقةِ، ومن قرَأَ
        /// ترتيبًا آخرَ قرَأَ رقمًا من الماضي وظنَّهُ حاضرًا.</summary>
        public async Task<string> RegisterValueAsync(int cardId, string column) =>
            await ScalarAsync($"SELECT IFNULL(CAST({column} AS CHAR), 'NULL') FROM CostChangeEntries " +
                $"WHERE ProductId = {cardId} ORDER BY At DESC, Id DESC LIMIT 1") ?? "";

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

        /// <summary>إسقاطُ الجدولِ وعمودَيِ البطاقةِ في اتصالٍ واحدٍ: «FOREIGN_KEY_CHECKS»
        /// جلسةٌ، فمن أسقَطَ في اتصالٍ وفحصَ في آخرَ وجدَ الربطَ يمنعُ الإسقاطَ والقياسُ
        /// يسقطُ هو لا البياناتُ.</summary>
        public async Task DropRegisterAndCardColumnsAsync()
        {
            await using var connection = await OpenAsync();
            await using (var off = new MySqlCommand("SET FOREIGN_KEY_CHECKS = 0", connection))
                await off.ExecuteNonQueryAsync();
            foreach (var table in RegisterTables)
            {
                await using var drop = new MySqlCommand($"DROP TABLE IF EXISTS `{table}`", connection);
                await drop.ExecuteNonQueryAsync();
            }
            await using (var on = new MySqlCommand("SET FOREIGN_KEY_CHECKS = 1", connection))
                await on.ExecuteNonQueryAsync();
            foreach (var (table, column) in new[]
            {
                ("Products", "CostConfidence"), ("Products", "CostBasis"),
                // والسطرُ نفسُهُ يسقطُ معَها: ترقيةٌ تُعيدُ وسمَ البطاقةِ ولا تُعيدُ وسمَ
                // ما خرجَ منها تترُكُ دفترَ الماضي بأرقامٍ لا يُعرَفُ يقينُها.
                ("SalesInvoiceItems", "UnitCostConfidence"),
            })
            {
                await using var drop = new MySqlCommand(
                    $"ALTER TABLE `{table}` DROP COLUMN `{column}`", connection);
                await drop.ExecuteNonQueryAsync();
            }
        }

        public async Task<string> ColumnSpecAsync(string table, string column) =>
            await ScalarAsync("SELECT CONCAT(COLUMN_TYPE, '|', IS_NULLABLE, '|', IFNULL(COLUMN_DEFAULT, '-')) " +
                "FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
                $"AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'");

        public async Task<string> UniqueKeysAsync(string table) =>
            await ScalarAsync("SELECT GROUP_CONCAT(CONCAT(INDEX_NAME, ':', SEQ_IN_INDEX, ':', COLUMN_NAME) " +
                "ORDER BY INDEX_NAME, SEQ_IN_INDEX) FROM information_schema.STATISTICS " +
                "WHERE TABLE_SCHEMA = DATABASE() " +
                $"AND TABLE_NAME = '{table}' AND NON_UNIQUE = 0 AND INDEX_NAME <> 'PRIMARY'") ?? "";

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
