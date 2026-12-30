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
/// ربحُ البضاعةِ يُقرَأُ من يقينِ صاحبِهِ لا من رقمٍ واحدٍ (#12).
///
/// الدفترُ كانَ يسمّي تحصيلَ الدفعاتِ ناقصَ مصروفاتٍ مسجَّلةٍ «ربحاً»، فبقيت تجارةُ
/// البضاعةِ — إيرادُها وثمنُ ما خرجَ من رفوفِها — بلا سؤالٍ واحدٍ: السطرُ الذي خرجَ
/// بثمنٍ لهُ ورقةٌ كالذي خرجَ برقمٍ كتبتْهُ يدٌ ولم يسألْ أحداً، والذي لا ثمنَ لهُ
/// يُجمَدُ صِفراً فيُعلَنُ ربحاً كاملاً. ومنَ الفارقِ بينَ ثلاثتِها يقرّرُ الميزانُ هل
/// يوقّعُ على السنةِ أم ينتظرُ.
///
/// الاختبارُ هنا على أربعةٍ لا تُخلَطُ: مؤكَّدٌ، تقديرٌ، رقمٌ لم تُسألْ بطاقتُهُ، وبلا
/// ثمنٍ البتّةَ — ويُطلَبُ من العمودِ لا من الشاشةِ، لأنَّ ما لا يُرى في الورقةِ لا يُحاسَبُ
/// عليهِ أحدٌ. والرفُّ نفسُهُ يُسألُ: قيمةٌ لها شاهدٌ وقيمةٌ تنتظرُهُ ووحداتٌ لا ثمنَ لها،
/// فلا تُعرَضُ بضاعةُ الجهلِ بضاعةً مجانيةً.
/// </summary>
public class GoodsMarginCertaintyTests
{
    private const decimal SignedRate = 12_800m;
    private const decimal CostUsd = 40m;
    private const decimal SellUsd = 100m;
    private const decimal LineUnits = 3m;

    // ثلاثٌ بمئةِ دولارٍ بسعرِ المستندِ، وأربعةٌ وثلاثونَ ألفاً وثمنُها مُجمَّدٌ كذلكَ.
    private const decimal LineRevenueSyp = 3_840_000m;
    private const decimal LineCostSyp = 1_536_000m;
    private const decimal LineMarginSyp = 2_304_000m;

    /// <summary>اليقينُ يُجمَّدُ معَ الرقمِ يومَ يخرجُ الرفُّ: البطاقةُ تُغيِّرُ رأيَها
    /// غداً، وربحُ هذا السطرِ يبقى بما كانَ عليهِ اليقينُ ساعةَ التوقيعِ — فتجميدُ
    /// الرقمِ وحدَهُ بلا تجميدٍ ليقينِهِ يُبدِّلُ الماضي بصمتٍ.</summary>
    [MySqlFact]
    public async Task TheWitnessIsFrozenAlongWithTheNumber()
    {
        await using var db = await MarginPlate.CreateAsync();
        await db.SeedRateAsync(SignedRate);
        var card = await db.SeedCardAsync("ART-MARGIN-CERTAIN", CostUsd, CostConfidence.Confirmed, 10m);

        int invoiceId;
        await using (var context = db.CreateContext())
        {
            invoiceId = (await db.CreateSales(context).Create(NewInvoice(card), userId: null)).Id;
        }

        // من العمودِ لا منَ المتتبِّعِ: الوسمُ مكتوبٌ في سطرِ الفاتورةِ لا محسوبٌ من البطاقةِ.
        Assert.Equal(CostConfidence.Confirmed, await db.LineConfidenceAsync(invoiceId));

        // والبطاقةُ تُقلِبُ وسمَها بعدَ البيعِ — هذا هوَ الاختبارُ لا السطرُ: من قرَأَ
        // البطاقةَ الحيّةَ في تقريرِ الماضي فقدَ أعادَ كتابةَ ما وُقِّعَ.
        await db.SetCardConfidenceAsync(card, CostConfidence.Unknown);
        Assert.Equal(CostConfidence.Confirmed, await db.LineConfidenceAsync(invoiceId));

        await using (var context = db.CreateContext())
        {
            var margin = await db.SummarizeAsync(context);
            Assert.True(margin.HasSales);
            Assert.True(margin.IsFinal);
            Assert.Equal(1, margin.Invoices);
            Assert.Equal(1, margin.Lines);
            Assert.Equal(LineRevenueSyp, margin.RevenueSyp);
            Assert.Equal(LineCostSyp, margin.CostConfirmedSyp);
            Assert.Equal(0m, margin.CostPendingSyp);
            Assert.Equal(LineMarginSyp, margin.MarginConfirmedSyp);
            Assert.Equal(0m, margin.MarginPendingSyp);
            Assert.Equal(100m, margin.ConfirmedRevenueShare);

            var certain = margin.Classes.Single(c => c.Confidence == GoodsMarginService.Confirmed);
            Assert.Equal(LineUnits, certain.Units);
            Assert.Equal("مؤكدةٍ", certain.ConfidenceArabic);
            Assert.Equal(0, margin.Classes.Single(c => c.Confidence == GoodsMarginService.Unpriced).Lines);
        }
    }

    /// <summary>رقمٌ كتبتْهُ يدٌ بلا ورقةٍ يعملُ عليهِ التاجرُ ولا يوقّعُ عليهِ الميزانُ:
    /// الهامشُ يُحسَبُ ويوضعُ في خانةِ المعلَّقِ، و«مؤكَّدٌ» يبقى صفراً لا يرقى إليهِ
    /// التقديرُ بمجرَّدِ أنَّ رقمًا وُجدَ.</summary>
    [MySqlFact]
    public async Task AnEstimatedNumberWorksButNeverBecomesCertain()
    {
        await using var db = await MarginPlate.CreateAsync();
        await db.SeedRateAsync(SignedRate);
        var card = await db.SeedCardAsync("ART-MARGIN-GUESSED", CostUsd, CostConfidence.Estimated, 10m);

        int invoiceId;
        await using (var context = db.CreateContext())
            invoiceId = (await db.CreateSales(context).Create(NewInvoice(card), userId: null)).Id;

        Assert.Equal(CostConfidence.Estimated, await db.LineConfidenceAsync(invoiceId));

        await using (var context = db.CreateContext())
        {
            var margin = await db.SummarizeAsync(context);
            Assert.False(margin.IsFinal);
            Assert.Equal(0m, margin.CostConfirmedSyp);
            Assert.Equal(0m, margin.MarginConfirmedSyp);
            Assert.Equal(LineCostSyp, margin.CostPendingSyp);
            Assert.Equal(LineMarginSyp, margin.MarginPendingSyp);
            Assert.Equal(LineCostSyp, margin.CostTotalSyp);
            Assert.Equal(0m, margin.ConfirmedRevenueShare);

            var guessed = margin.Classes.Single(c => c.Confidence == GoodsMarginService.Estimated);
            Assert.Equal(1, guessed.Lines);
            Assert.Equal("تقديريةٍ", guessed.ConfidenceArabic);
        }
    }

    /// <summary>بطاقةٌ لم تُسألْ قطُّ: رقمٌ على السطرِ وشاهدٌ لا أحدَ يعرفُهُ. هذا لا
    /// «مؤكدٌ» ولا «بلا ثمنٍ»، ويُبقى في المعلَّقِ بوسمٍ يسمّي جهلَهُ، فخلطُهُ بالمؤكَّدِ
    /// تزكيةٌ لم تصدرْ من أحدٍ.</summary>
    [MySqlFact]
    public async Task APriceThatWasNeverAskedIsNotACertainty()
    {
        await using var db = await MarginPlate.CreateAsync();
        await db.SeedRateAsync(SignedRate);
        var card = await db.SeedCardAsync("ART-MARGIN-BLIND", CostUsd, null, 10m);

        int invoiceId;
        await using (var context = db.CreateContext())
            invoiceId = (await db.CreateSales(context).Create(NewInvoice(card), userId: null)).Id;

        // الفراغُ في البطاقةِ يُقرَأُ «مجهولاً» ولا يُترَكُ فراغاً يملؤُهُ كلُّ قارئٍ برأيِهِ.
        Assert.Equal(CostConfidence.Unknown, await db.LineConfidenceAsync(invoiceId));

        await using (var context = db.CreateContext())
        {
            var margin = await db.SummarizeAsync(context);
            Assert.False(margin.IsFinal);
            Assert.Equal(0m, margin.CostConfirmedSyp);
            Assert.Equal(LineCostSyp, margin.CostPendingSyp);

            var blind = margin.Classes.Single(c => c.Confidence == GoodsMarginService.Unverified);
            Assert.Equal(1, blind.Lines);
            // الوسمُ يسمّي جهلَهُ صراحةً، ولا يسمّي رقمًا لم يُسألْ رقمَ مستندٍ.
            Assert.Equal("مجهولةٍ", blind.ConfidenceArabic);
        }
    }

    /// <summary>سطرٌ لا ثمنَ لهُ: إيرادُهُ معروفٌ وهامشُهُ لا يُعرَفُ. الصفرُ هنا ليسَ
    /// ثمنَ شراءٍ بل غيابَ سؤالٍ، فمن جمَعَهُ معَ التكلفةِ صِفراً أعلنَ بضاعةً مجانيةٍ
    /// لم يقلْها أحدٌ، ومن أخرجَهُ بلا عددٍ أخفى كمَ الرفِّ الذي لا يُدرى ثمنُهُ.</summary>
    [MySqlFact]
    public async Task ALineWithoutACostIsDeclaredNotInvented()
    {
        await using var db = await MarginPlate.CreateAsync();
        await db.SeedRateAsync(SignedRate);
        var card = await db.SeedCardAsync("ART-MARGIN-FREE", 0m, null, 10m);

        int invoiceId;
        await using (var context = db.CreateContext())
            invoiceId = (await db.CreateSales(context).Create(NewInvoice(card), userId: null)).Id;

        Assert.Equal("Unpriced", await db.LineSourceAsync(invoiceId));
        Assert.Equal("NULL", await db.LineConfidenceRawAsync(invoiceId));

        await using (var context = db.CreateContext())
        {
            var margin = await db.SummarizeAsync(context);
            Assert.True(margin.HasSales);
            Assert.False(margin.IsFinal);
            Assert.Equal(LineRevenueSyp, margin.RevenueSyp);
            Assert.Equal(0m, margin.CostTotalSyp);
            Assert.Equal(0m, margin.MarginConfirmedSyp);
            Assert.Equal(1, margin.MarginUnknownLines);
            Assert.Equal(LineUnits, margin.MarginUnknownUnits);
            Assert.Equal(LineRevenueSyp, margin.MarginUnknownRevenueSyp);

            var free = margin.Classes.Single(c => c.Confidence == GoodsMarginService.Unpriced);
            Assert.Equal("بلا ثمنِ شراءٍ", free.ConfidenceArabic);
            Assert.Equal(0m, free.MarginSyp);
            Assert.Equal(LineRevenueSyp, free.RevenueSyp);
        }
    }

    /// <summary>فاتورةٌ فيها مُوقَّعٌ وبلا ثمنٍ: الهامشُ المؤكَّدُ يحسبُ سطرَهُ وحدَهُ،
    /// والإيرادُ يُجمَعُ كلُّهُ، والفارقُ بينَ الرقمينِ هوَ بالضبطِ ما يمنعُ تسميةَ
    /// هذهِ الفاتورةِ ربحاً نهائياً.</summary>
    [MySqlFact]
    public async Task AMixedBillSplitsByWitnessNotByHope()
    {
        await using var db = await MarginPlate.CreateAsync();
        await db.SeedRateAsync(SignedRate);
        var certain = await db.SeedCardAsync("ART-MARGIN-MIX-A", CostUsd, CostConfidence.Confirmed, 10m);
        var free = await db.SeedCardAsync("ART-MARGIN-MIX-B", 0m, null, 10m);

        await using (var context = db.CreateContext())
        {
            var dto = NewInvoice(certain);
            dto.Items.Add(new SalesInvoiceItemDto { ProductId = free, Quantity = LineUnits, UnitPrice = SellUsd });
            await db.CreateSales(context).Create(dto, userId: null);
        }

        await using (var context = db.CreateContext())
        {
            var margin = await db.SummarizeAsync(context);
            Assert.Equal(2, margin.Lines);
            Assert.Equal(1, margin.Invoices);
            Assert.Equal(2 * LineRevenueSyp, margin.RevenueSyp);
            Assert.Equal(LineCostSyp, margin.CostTotalSyp);
            Assert.Equal(LineMarginSyp, margin.MarginConfirmedSyp);
            Assert.Equal(1, margin.MarginUnknownLines);
            Assert.False(margin.IsFinal);
            Assert.Equal(50m, margin.ConfirmedRevenueShare);
        }
    }

    /// <summary>خصمٌ على رأسِ الفاتورةِ لا على سطرٍ: إيرادُ السطورِ أعلى من إيرادِ
    /// الدفترِ، ومن سَكَتَ عنِ الفرقِ بدتْ بضاعتُهُ أقلَ مِمّا قبضَتْ يدُهُ. الفرقُ يُسمَّى
    /// بعددِهِ السالبِ، لا يُلغى ولا يُوَزَّعُ على الأسطُرِ اختراعاً.</summary>
    [MySqlFact]
    public async Task AHeaderDiscountIsNamedNotSwallowed()
    {
        await using var db = await MarginPlate.CreateAsync();
        await db.SeedRateAsync(SignedRate);
        var card = await db.SeedCardAsync("ART-MARGIN-DISCOUNT", CostUsd, CostConfidence.Confirmed, 10m);

        await using (var context = db.CreateContext())
        {
            var dto = NewInvoice(card);
            dto.Discount = 20m;
            await db.CreateSales(context).Create(dto, userId: null);
        }

        await using (var context = db.CreateContext())
        {
            var margin = await db.SummarizeAsync(context);
            Assert.Equal(LineRevenueSyp, margin.RevenueSyp);
            Assert.Equal(3_584_000m, margin.LedgerRevenueSyp);
            Assert.Equal(-256_000m, margin.DocumentAdjustmentSyp);
            // والوصلُ بينَ السطورِ والرأسِ رقمٌ واحدٌ لا خانتانِ تتّفقانِ بالصدفةِ.
            Assert.Equal(margin.LedgerRevenueSyp, margin.RevenueSyp + margin.DocumentAdjustmentSyp);
        }
    }

    /// <summary>رفٌّ لا يُعامَلُ المجهولُ فيهِ مجاناً: قيمةٌ لها شاهدٌ وقيمةٌ تنتظرُهُ
    /// ووحداتٌ لا ثمنَ لها تُعلَنُ بوحداتِها. ومنَ المجموعِ نفسِهِ يُسألُ القارئُ كمَ
    /// اليقينِ فيهِ، فلا يقرَأُ ٢٤٠ دولاراً وهماً كلُّهُ مُوقَّعاً.</summary>
    [MySqlFact]
    public async Task TheShelfKeepsSignedValueApartFromUnsigned()
    {
        await using var db = await MarginPlate.CreateAsync();
        await db.SeedRateAsync(SignedRate);
        await db.SeedCardAsync("ART-SHELF-CERTAIN", 40m, CostConfidence.Confirmed, 5m);
        await db.SeedCardAsync("ART-SHELF-GUESSED", 10m, CostConfidence.Estimated, 4m);
        await db.SeedCardAsync("ART-SHELF-FREE", 0m, null, 3m);

        await using var context = db.CreateContext();
        var shelf = (await db.CreateStock(context).GetWarehousesAsync()).Single(w => w.IsMain);

        Assert.Equal("USD", shelf.StockValueCurrency);
        Assert.Equal(240m, shelf.StockValue);
        Assert.Equal(200m, shelf.StockValueConfirmed);
        Assert.Equal(40m, shelf.StockValuePending);
        // الشطرانِ يلمّانِ الرقمَ ولا يزيدانِ عليهِ: لا قيمةٌ تُحصَى مرتينِ ولا تُفقَدُ.
        Assert.Equal(shelf.StockValue, shelf.StockValueConfirmed + shelf.StockValuePending);
        // والمجهولُ الثمنِ خارجَ القيمةِ داخلَ الإعلانِ: ثلاثُ وحداتٍ وسطرٌ واحدٌ.
        Assert.Equal(3m, shelf.UnpricedUnits);
        Assert.Equal(1, shelf.UnpricedLines);
    }

    /// <summary>الدفترُ لا يوقّعُ على صافٍ بناهُ رقمٌ غيرُ موثَّقٍ: الاسمُ والحالةُ
    /// والشاهدُ الثلاثةُ تُخبِرُ أنَّ الرقمَ أوليٌّ، فإذا وُقّعَ ثمنُ السطرِ رجَعَ
    /// الصافيُ حكماً بلا تحذيرٍ. ومنَ الصفِّ لا منَ الشاشةِ تُقلَّبُ الحالُ، فذاكَ
    /// الطريقُ الذي يمشي فيهِ الإنتاجُ.</summary>
    [MySqlFact]
    public async Task TheLedgerRefusesToSignAPreliminaryNet()
    {
        await using var db = await MarginPlate.CreateAsync();
        await db.SeedRateAsync(SignedRate);
        var card = await db.SeedCardAsync("ART-LEDGER-PENDING", CostUsd, CostConfidence.Estimated, 10m);

        int invoiceId;
        await using (var context = db.CreateContext())
            invoiceId = (await db.CreateSales(context).Create(NewInvoice(card), userId: null)).Id;

        var pending = await IncomeAsync(db);
        Assert.False((bool)Property(pending, "netIncomeIsFinal"));
        ContainsArabic((string)Property(pending, "netIncomeLabel"), "مبدئي");
        var note = (string)Property(pending, "costAssuranceNote");
        Assert.NotNull(note);
        ContainsArabic(note, "مبدئي");
        ContainsArabic(note, "بطاقت");
        Assert.Equal(LineCostSyp, (decimal)Property(pending, "costPendingSyp"));
        Assert.Equal(0m, (decimal)Property(pending, "costConfirmedSyp"));
        Assert.Equal(0, (int)Property(pending, "unpricedSalesLines"));

        // والرقمُ نفسُهُ لا يتحرَّكُ بتغيُّرِ اليقينِ: الذي تغيَّرَ هوَ التوقيعُ لا الحسابُ.
        var netBefore = (decimal)Property(pending, "netIncome");
        await db.SetLineConfidenceAsync(invoiceId, CostConfidence.Confirmed);

        var signed = await IncomeAsync(db);
        Assert.True((bool)Property(signed, "netIncomeIsFinal"));
        Assert.Null(Property(signed, "costAssuranceNote"));
        Assert.Equal(LineCostSyp, (decimal)Property(signed, "costConfirmedSyp"));
        Assert.Equal(0m, (decimal)Property(signed, "costPendingSyp"));
        Assert.Equal(netBefore, (decimal)Property(signed, "netIncome"));
    }

    private static CreateSalesInvoiceDto NewInvoice(int productId) => new()
    {
        ClientName = "عميلُ الهامشِ",
        PaymentStatus = "Unpaid",
        Currency = "USD",
        Items = new List<SalesInvoiceItemDto>
        {
            new() { ProductId = productId, Quantity = LineUnits, UnitPrice = SellUsd }
        }
    };

    private static async Task<object> IncomeAsync(MarginPlate db)
    {
        await using var context = db.CreateContext();
        return await db.CreateAccounting(context).GetIncomeStatementAsync();
    }

    private static object Property(object value, string name) =>
        value.GetType().GetProperty(name)?.GetValue(value);

    /// <summary>الوسمُ يُقارَنُ ترتيبًا لا ثقافةً: البحثُ الحسّاسُ للثقافةِ يُخطِئُ الوسمَ
    /// إذا تولّى طرفَهُ تشكيلٌ، والدفاترُ كلُّها مكتوبةٌ بالتشكيلِ — فمن فحصَ بالعربيةِ
    /// كما يقرؤها الميزانُ وجدَ النصَّ، ومن فحصَ كما يُقارَنُ بالعادةِ وجدَ غياباً كذوباً.</summary>
    private static void ContainsArabic(string haystack, string needle) =>
        Assert.True(haystack != null && haystack.IndexOf(needle, StringComparison.Ordinal) >= 0,
            $"«{needle}» غيرُ مكتوبٍ في: {haystack}");

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: الهامشُ تصنيفٌ في صفٍّ لا في ذاكرة.";
        }
    }

    /// <summary>لوحةٌ بأربعِ بطاقاتٍ الطريقُ الشرعيُّ وحدَهُ يصلُ إليها: الفاتورةُ تُختمُ
    /// منَ الخدمةِ لا منَ الإدراجِ، فسطرٌ لا يُخلِّفُ حركةً في الرفِّ لا يسألُ عنهُ
    /// الميزانُ، وتكلفةٌ لا تمرُّ بالرفِّ رقمٌ في عمودٍ لا شاهدٌ في دفترٍ.</summary>
    private sealed class MarginPlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private readonly string _connectionString;
        private bool _disposed;

        private MarginPlate(string admin, string databaseName, string connectionString,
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

        public static async Task<MarginPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_margin_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await using var command = new MySqlCommand(
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", connection);
                await command.ExecuteNonQueryAsync();
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var plate = new MarginPlate(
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

        public SalesInvoiceService CreateSales(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateStock(context), CreateAccounting(context),
                NullLogger<SalesInvoiceService>.Instance, CreateBranches(context), CreateAudit(context));

        public GoodsMarginService CreateMargin(AppDbContext context) =>
            new(context, CreateBranches(context));

        public async Task SeedRateAsync(decimal rate)
        {
            await using var context = CreateContext();
            context.ExchangeRates.Add(new ExchangeRate
            {
                Currency = "USD", Rate = rate, EffectiveDate = DateTime.Today.AddHours(12),
                Source = "Manual", CreatedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
        }

        /// <summary>بطاقةٌ بثمنٍ وبوسمٍ وبكميةٍ على الرفِّ: الرفُّ يُطعَمُ منَ الخدمةِ
        /// لأنَّ البيعَ لا يمرُّ على بطاقةٍ لا رفَّ تحتَها.</summary>
        public async Task<int> SeedCardAsync(string code, decimal cost, string confidence, decimal quantity)
        {
            int cardId;
            await using (var context = CreateContext())
            {
                var card = new Product
                {
                    Code = code, Name = "بطاقةُ الهامشِ", Unit = "قطعة",
                    CostPrice = cost, SellPrice = SellUsd, PriceCurrency = "USD",
                    CostConfidence = confidence, Quantity = 0,
                    IsActive = true, CreatedAt = DateTime.Now
                };
                context.Products.Add(card);
                await context.SaveChangesAsync();
                cardId = card.Id;
            }

            await using (var context = CreateContext())
            {
                var product = await context.Products.SingleAsync(p => p.Id == cardId);
                await CreateStock(context).PostAsync(new StockPosting
                {
                    Product = product,
                    WarehouseId = (await CreateStock(context).GetMainWarehouseAsync()).Id,
                    Direction = "In",
                    Quantity = quantity,
                    ReferenceType = "Opening",
                    UnitCost = cost,
                    CostCurrency = GoodsPricing.Effective(product.PriceCurrency),
                    Notes = "رصيدٌ افتتاحيٌّ لهامشِ البضاعةِ"
                });
                await context.SaveChangesAsync();
            }

            return cardId;
        }

        public async Task SetCardConfidenceAsync(int cardId, string confidence) =>
            await ExecuteAsync($"UPDATE Products SET CostConfidence = '{confidence}' WHERE Id = {cardId}");

        /// <summary>الوسمُ يُقلَّبُ في العمودِ لا في الذاكرةِ: السطرُ الذي حُفِظَ قبلَ
        /// الترقيةِ لا يملِكُ أحداً أنْ يُزيِّنَهُ، وهذا طريقُ الوصولِ إليهِ.</summary>
        public async Task SetLineConfidenceAsync(int invoiceId, string confidence) =>
            await ExecuteAsync($"UPDATE SalesInvoiceItems SET UnitCostConfidence = '{confidence}' " +
                $"WHERE SalesInvoiceId = {invoiceId}");

        public async Task<string> LineConfidenceAsync(int invoiceId)
        {
            var raw = await LineConfidenceRawAsync(invoiceId);
            return raw == "NULL" ? null : raw;
        }

        public async Task<string> LineConfidenceRawAsync(int invoiceId) =>
            await ScalarAsync("SELECT IFNULL(CAST(UnitCostConfidence AS CHAR), 'NULL') FROM SalesInvoiceItems " +
                $"WHERE SalesInvoiceId = {invoiceId} LIMIT 1");

        public async Task<string> LineSourceAsync(int invoiceId) =>
            await ScalarAsync("SELECT IFNULL(CAST(CostSource AS CHAR), 'NULL') FROM SalesInvoiceItems " +
                $"WHERE SalesInvoiceId = {invoiceId} LIMIT 1");

        /// <summary>السؤالُ منَ البطاقةِ العليا لا منَ الوظيفةِ الخاصةِ: النطاقُ بلا
        /// يدٍ فوقَهُ دفترٌ كلُّهُ، وهوَ ما تقرؤُهُ شاشةُ المركزِ لمالكِهِ.</summary>
        public async Task<GoodsMarginDto> SummarizeAsync(AppDbContext context) =>
            await CreateMargin(context).SummarizeAsync(DateTime.Now.AddYears(-1), DateTime.Now);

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
