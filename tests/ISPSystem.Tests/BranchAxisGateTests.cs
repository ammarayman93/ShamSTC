using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// محورُ الفروعِ على المالِ لا على الشاشةِ. الجولةُ الرابعةُ تركتْ سؤالاً واحداً بلا جوابٍ
/// مقيسٍ (T5): من يقرؤُ «All» في عمودِ النطاقِ يظنُّ أنَّهُ يملكُ كلَّ جيبٍ في الشركةِ،
/// لأنَّ الاتساعَ كانَ يُفسَّرُ من فراغِ الصفِّ لا من قرارٍ المديرِ. القياسُ هنا على ثمانيةِ
/// أسئلةٍ، كلُّها على طلبٍ داخلَ خدمةِ المالِ نفسها (<see cref="CashBoxService.SettleReferenceAsync"/>
/// عبرَ بابِ الرواتبِ)، لا على مُخرَجِ شاشةٍ ولا على استدعاءٍ للحارسِ وحدَهُ:
/// • المُقيَّدُ («Assigned») يعملُ في مركزِهِ، والجارُ مغلقٌ عليهِ ولو كانَ رقماً في الطلبِ.
/// • رمزُ النطاقِ الواسعِ لا يفتحُ للمُقيَّدِ مركزاً: الاتساعُ أداةُ «All»، والتفويضُ للمُقيَّدِ
///   سطرٌ في <see cref="UserBranchAccess"/> — محورٌ واحدٌ لكلِّ يدٍ، لا بابينِ لقرارٍ واحدٍ.
/// • صاحبُ «All» يقرؤُ الميزانَ كلَّهُ ولا يلمسُ ليرةَ الجارِ إلا برمزٍ مسمّى في الكتالوجِ،
///   والرفضُ يسمّي الرمزَ الناقصَ لا المبلغَ.
/// • الصندوقُ بلا مركزٍ جيبُ الشركةِ: لا يُسألُ أحدٌ عن إذنٍ واسعٍ في مالٍ لا جارَ لهُ.
/// • العميلُ في مركزٍ آخر لا يُقرَأُ بالـ id، والقائمةُ المرشَّحةُ والسؤالُ المباشرُ حارسٌ واحدٌ.
/// • الحارسُ الذي يُجيبُ على منفذِ المالِ هو مركزُ الكتابةِ (سيفٌ قبلَ حجابٍ)، والرؤيةُ تُقاسُ
///   على بابِ القراءةِ بالرقمِ حيثُ هي الحاجزُ — فلكلِّ محورٍ بابُهُ الذي يُجابُ منهُ.
/// كلُّ عددٍ فرقٌ بينَ قبلَ وبعدَ (القاعدةُ رمزيّةٌ واحدةٌ للصفيحةِ كلِّها)، وكلُّ رفضٍ يُثبِتُ
/// أنَّ لا سطرَ في صندوقٍ ولا دفترَ ولا سجلَّ تحرَّك.
/// </summary>
public sealed class BranchAxisGateTests : IClassFixture<BranchAxisGateTests.Harness>
{
    private const decimal BookedUsd = 15000m;
    private const string WideCode = "cashboxes.scope.wide";
    private const decimal BoxLira = 20_000_000m;
    private const decimal RunUsd = 1000m;
    private const decimal RunLira = BookedUsd * RunUsd;

    // النصوصُ من مواضعِ الرَفضِ نفسها، لا من تخمينِ القارئِ.
    private const string SightNeedle = "ليس ضمن مراكزك المصرّح بها";
    private const string DelegationNeedle = "ليس من مراكزكَ المسندة";
    private const string ClientNeedle = "لعميلٍ خارج مراكزك المصرّح بها";

    private readonly Harness _plate;

    public BranchAxisGateTests(Harness plate) => _plate = plate;

    /// <summary>
    /// صحنٌ رَميٌّ يُنحَتُ مرّةً واحدةً للقسمِ كلِّهِ: الفصلُ يُنشَأُ من جديدٍ لكلِّ اختبارٍ،
    /// فلو بقيَ البناءُ على كاهلِهِ لتكرّرَ نحتُ المخطّطِ ثمانِيَ مرّاتٍ — دقيقةٌ عن كلِّ
    /// قياسٍ لا تُخبِرُ شيئاً عنِ المركزِ.
    /// </summary>
    public sealed class Harness : IAsyncLifetime
    {
        private readonly string _serverConnectionString;
        private readonly string _databaseName;
        private string _connectionString = "";
        private ServerVersion? _serverVersion;
        private DbContextOptions<AppDbContext>? _options;
        private SecretProtector? _secrets;

        public ServiceProvider Provider { get; private set; } = null!;

        public Harness()
        {
            _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
            _databaseName = $"shamstc_branch_{Guid.NewGuid():N}";
        }

        public async Task InitializeAsync()
        {
            if (string.IsNullOrWhiteSpace(_serverConnectionString)) return;

            IsolatedMySqlGuard.RequireDatabase(_databaseName);

            var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection,
                    $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            _connectionString = new MySqlConnectionStringBuilder(_serverConnectionString)
            {
                Database = _databaseName
            }.ToString();

            _serverVersion = ServerVersion.AutoDetect(_connectionString);
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(_connectionString, _serverVersion).Options;
            _secrets = new SecretProtector(
                new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

            await using (var context = NewContext())
            {
                await context.Database.EnsureCreatedAsync();
                await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();
                var wallets = await context.CashBoxes
                    .Where(b => b.Code == "SHAMCASH" || b.Code == "SHAMCASH-USD")
                    .ToListAsync();
                foreach (var wallet in wallets) wallet.IsActive = false;
                context.ExchangeRates.Add(new ExchangeRate
                {
                    Currency = "USD",
                    Rate = BookedUsd,
                    EffectiveDate = DateTime.Today,
                    Source = "Manual",
                    CreatedBy = "branch-axis-test"
                });
                await context.SaveChangesAsync();
                // القوالبُ والكتالوجُ كما تكتبُها الشاشةُ: الرمزُ المقيَسُ سطرٌ موجودٌ لا سطرٌ مُختَرَعٌ.
                PermissionSeed.Seed(context);
            }

            var services = new ServiceCollection();
            services.AddMemoryCache();
            services.AddSingleton(_secrets);
            services.AddDbContext<AppDbContext>(o => o.UseMySql(_connectionString, _serverVersion!));
            services.AddScoped<PermissionService>();
            Provider = services.BuildServiceProvider();
        }

        public async Task DisposeAsync()
        {
            Provider?.Dispose();
            if (string.IsNullOrEmpty(_connectionString)) return;
            var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
            await using var connection = new MySqlConnection(admin.ToString());
            await connection.OpenAsync();
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }

        public AppDbContext NewContext() => new(_options!, _secrets!);

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    // ==================== اليدُ المُقيَّدةُ ====================

    /// <summary>
    /// الضبطُ يعملُ قبلَ أن يُتَّهَمَ: مُقيَّدٌ في مركزِهِ يمرُّ بلا رمزٍ ولا سؤالٍ، لأنَّ
    /// المركزَ مركزُهُ والحاجزُ لا يُبنى ليُعطِّلَ العملَ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task AssignedHand_PaysInOwnCentre_NoCodeWasEverAsked()
    {
        var home = await BranchAsync("BR-HOME");
        var hand = await StaffAsync("Assigned", home);
        var box = await BoxAsync("BA-HOME", home, BoxLira);
        var run = await RunAsync(1);
        var before = await CensusAsync();

        var (status, _) = await PayAsync(run, box, hand);

        Assert.Equal(200, status);
        await using var db = NewContext();
        Assert.Equal(before.Transactions + 1, (await CensusNowAsync(db)).Transactions);
        Assert.Equal(BoxLira - RunLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        Assert.All(await db.CashBoxTransactions.Where(t => t.CashBoxId == box).ToListAsync(),
            t => Assert.Equal(hand, t.CreatedBy));
        await AssertLedgerBalancedAsync(db);
    }

    /// <summary>
    /// رقمُ الصندوقِ في الطلبِ لا يصنعُ مركزاً: مُقيَّدٌ يرسلُ صندوقَ الجارِ يُرَدُّ، ولا
    /// يتركُ الرفضُ سطراً في جيبٍ ولا دفترٍ ولا سجلَّ — الأثرُ الصِّفرِيُّ هو الدليلُ، لا
    /// رمزُ الحالةِ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task AssignedHand_ForeignCentreIsRefused_NoRowMovesAnywhere()
    {
        var home = await BranchAsync("BR-A");
        var foreign = await BranchAsync("BR-B");
        var hand = await StaffAsync("Assigned", home);
        var box = await BoxAsync("BA-FOREIGN", foreign, BoxLira);
        var run = await RunAsync(2);
        var before = await CensusAsync();

        var (status, message) = await PayAsync(run, box, hand);

        Assert.Equal(403, status);
        // السيفُ قبلَ الحجابِ: على منفذِ المالِ يجيبُ حارسُ مركزِ الكتابةِ أولَ سؤالٍ
        // («PickSettlementBoxAsync» ← «EnsureCenterWritableAsync»)، فلا يصلُ الطلبُ إلى
        // سؤالِ الرؤيةِ أصلاً. النصُّ المقيَسُ هو ما يردُّهُ البابُ لا ما يُتوقَّعُ منهُ،
        // والرؤيةُ تُقابَلُ في الأسفلِ على البابِ الذي هي حاجزُهُ حقّاً: القراءةُ بالرقمِ.
        OrdinalText.Has(DelegationNeedle, message);
        await using var db = NewContext();
        Assert.Equal(before, await CensusNowAsync(db));
        Assert.Equal(BoxLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        Assert.Equal("Approved", (await db.PayrollRuns.SingleAsync(r => r.Id == run)).Status);

        // العينُ محروسةٌ هي الأُخرى، في موضعِ الحراسةِ: صندوقُ الجارِ لا يُقرَأُ بالـ id.
        OrdinalText.Has(SightNeedle, await BoxSightRefusalAsync(box, hand));
    }

    /// <summary>
    /// المحورُ لا البابُ: رمزُ النطاقِ الواسعِ أداةُ صاحبِ «All» في الكتابةِ بينَ المراكزِ،
    /// فلا يفتحُ للمُقيَّدِ مركزاً لم تُسمِّهِ الشاشةُ — وإلا كانَ للمقيَّدِ طريقٌ يلتفُّ بهِ
    /// على سِجلِّ مراكزِهِ. البابُ الحقيقيُّ للمُقيَّدِ سطرٌ واحدٌ في <see cref="UserBranchAccess"/>،
    /// وذاكَ تفويضٌ مكتوبٌ لا تفسيرٌ لفراغٍ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task WideCode_IsNotASkeletonKey_TheDelegationRowIs()
    {
        var home = await BranchAsync("BR-C");
        var foreign = await BranchAsync("BR-D");
        var hand = await StaffAsync("Assigned", home);
        var box = await BoxAsync("BA-WIDE", foreign, BoxLira);
        var run = await RunAsync(3);

        await GrantAsync(hand, WideCode, granted: true);
        var (refused, _) = await PayAsync(run, box, hand);
        Assert.Equal(403, refused);

        await using (var probe = NewContext())
        {
            Assert.True((await MoneyAuthority.CodesAsync(probe, hand)).Contains(WideCode),
                "الرمزُ منحوتٌ في القرصِ يقيناً — فالرافضُ هو المحورُ لا غيابُ السطرِ");
            Assert.Equal(0, await probe.CashBoxTransactions.CountAsync(t => t.CashBoxId == box));
        }

        // التفويضُ كما تكتبُهُ شاشةُ الموظّفينِ: سطرٌ ثم إبطالُ ذاكرةِ النطاقِ
        // (UserService.Invalidate هو ما يفعلُهُ الطلبُ الحقيقيُّ بعدَ الحفظِ).
        await DelegateAsync(hand, foreign);
        InvalidateScope(hand);
        var (granted, _) = await PayAsync(run, box, hand);
        Assert.Equal(200, granted);

        await using var after = NewContext();
        Assert.Equal(BoxLira - RunLira, (await after.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        Assert.Equal(1, await after.CashBoxTransactions.CountAsync(t => t.CashBoxId == box));
    }

    /// <summary>
    /// لا مركزَ لهُ أصلاً: المُقيَّدُ بلا فرعٍ أمٍّ لا يصيرُ «كلَّ المراكزِ الفارغةِ».
    /// الحارسانِ يُغلِقانِ الصندوقَ كلٌّ في بابِهِ — حارسُ المركزِ على منفذِ المالِ (وهوَ ما
    /// يجيبُ أولاً)، وحارسُ الرؤيةِ على القراءةِ بالرقمِ — وحتى معَ الرمزِ الواسعِ يبقى
    /// الرفضُ، فالفراغُ في العمودِ ليس وكالةً.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task HomelessAssignedHand_IsConfined_EmptyColumnIsNotALicence()
    {
        var foreign = await BranchAsync("BR-E");
        var hand = await StaffAsync("Assigned", branchId: null);
        var box = await BoxAsync("BA-HOMELESS", foreign, BoxLira);
        var run = await RunAsync(4);
        var before = await CensusAsync();

        var (status, message) = await PayAsync(run, box, hand);

        Assert.Equal(403, status);
        OrdinalText.Has(DelegationNeedle, message);
        await using var db = NewContext();
        Assert.Equal(before, await CensusNowAsync(db));

        // فراغُ العمودِ يُغلِقُ العينَ كما يُغلِقُ اليدَ: لا قائمةَ ولا تفصيلَ.
        OrdinalText.Has(SightNeedle, await BoxSightRefusalAsync(box, hand));

        // العمقُ الثاني مقيَسٌ على نفسِ النطاقِ: رمزٌ واسعٌ لا يُورِثُ مركزاً لم تُسمِّهِ الشاشةُ.
        var branches = NewBranchService(db);
        var scope = await branches.ResolveAsync(hand, "Technician");
        Assert.False(scope.Unrestricted);
        Assert.Null(scope.HomeBranchId);
        var refusal = Assert.Throws<BranchScopeException>(() =>
            branches.EnsureCenterWritable(scope, foreign, "قبضٌ أو صرفٌ", wideAuthorized: true));
        OrdinalText.Has(DelegationNeedle, refusal.Message);
    }

    // ==================== يدُ «All»: قراءةٌ لا وكالةٌ ====================

    /// <summary>
    /// الاتساعُ قرارٌ لا نتيجةٌ لضبطِ صفٍّ: صاحبُ «All» يقرؤُ كلَّ ميزانٍ في الشركةِ، فإذا
    /// أرادَ أن يُخرجَ ليرةً من مركزٍ ليس مركزَهُ سُئِلَ عن رمزٍ مسمّى — والرفضُ يسمّي
    /// الرمزَ والسببُ واحدٌ: النطاقُ الشاملُ قراءةٌ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task AllScopeHand_ForeignCentreNamesTheWideCode_AndMovesNothing()
    {
        var home = await BranchAsync("BR-F");
        var foreign = await BranchAsync("BR-G");
        var hand = await StaffAsync("All", home);
        var box = await BoxAsync("BA-ALL", foreign, BoxLira);
        var run = await RunAsync(5);
        var before = await CensusAsync();

        var (status, message) = await PayAsync(run, box, hand);

        Assert.Equal(403, status);
        OrdinalText.Has(WideCode, message, "الرفضُ يسمّي الرمزَ الناقصَ، لا يرمي باللومِ على الرصيدِ");
        OrdinalText.Has("النطاقُ الشاملُ قراءةٌ", message);
        await using var db = NewContext();
        Assert.Equal(before, await CensusNowAsync(db));
        Assert.Equal(BoxLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
    }

    /// <summary>
    /// الرمزُ يفتحُ ما غلقَهُ الاتساعُ وحدَهُ لا أكثر: الحركةُ تُختمُ بيدِ حاملِهِ، والدفترُ
    /// يتوازنُ، والمسيرُ يبقى قابلاً للمراجعةِ برقمٍ واحدٍ لكلِّ موظفٍ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task AllScopeHand_WithWideCode_WritesInForeignCentreAndNamesItsHand()
    {
        var home = await BranchAsync("BR-H");
        var foreign = await BranchAsync("BR-I");
        var hand = await StaffAsync("All", home);
        await GrantAsync(hand, WideCode, granted: true);
        var box = await BoxAsync("BA-ALL-WIDE", foreign, BoxLira);
        var run = await RunAsync(6);

        var (status, message) = await PayAsync(run, box, hand);

        Assert.Equal(200, status);
        await using var db = NewContext();
        var movements = await db.CashBoxTransactions.Where(t => t.CashBoxId == box).ToListAsync();
        Assert.Equal(1, movements.Count);
        Assert.All(movements, t => Assert.Equal(hand, t.CreatedBy));
        Assert.Equal(BoxLira - RunLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        Assert.Equal("Paid", (await db.PayrollRuns.SingleAsync(r => r.Id == run)).Status);
        await AssertLedgerBalancedAsync(db);
    }

    /// <summary>
    /// جيبُ الشركةِ لا جيبُ أحدٍ: صندوقٌ بلا مركزٍ لا يُسألُ عنهُ إذنٌ واسعٌ، لأنَّ لا مركزَ
    /// يُتجاوَزُ. وهذا هوَ الفرقُ بينَ «مشاعٌ لكلِّ الموظّفينِ» و«مفتوحٌ لكلِّ المراكزِ».
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task BranchlessBox_IsTheCompanyPurse_AssignedHandNeedsNoWideCode()
    {
        var home = await BranchAsync("BR-J");
        var hand = await StaffAsync("Assigned", home);
        var box = await BoxAsync("BA-SHARED", branchId: null, BoxLira);
        var run = await RunAsync(7);

        var (status, _) = await PayAsync(run, box, hand);

        Assert.Equal(200, status);
        await using var db = NewContext();
        Assert.Equal(BoxLira - RunLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        Assert.Equal(1, await db.CashBoxTransactions.CountAsync(t => t.CashBoxId == box));
    }

    // ==================== القراءةُ بالـ id ====================

    /// <summary>
    /// القائمةُ المرشَّحةُ نظرةٌ، والمنفذُ بالرقمِ تعديلاً: الحارسُ الواحدُ يسدُّ الاثنينِ.
    /// مُقيَّدٌ يسألُ عميلَ مركزٍ آخر بالـ id يُرَدُّ باسمِ العميلِ لا باسمِ الصندوقِ،
    /// وصاحبُ «All» يمرُّ لأنَّهُ لا مركزَ يُتجاوَزُ معَهُ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task ClientOfForeignBranch_IsInvisibleById_ToTheAssignedHandOnly()
    {
        var home = await BranchAsync("BR-K");
        var foreign = await BranchAsync("BR-L");
        var clerk = await StaffAsync("Assigned", home);
        var wide = await StaffAsync("All", home);
        var ownClient = await ClientAsync(home);
        var foreignClient = await ClientAsync(foreign);

        await using var db = NewContext();
        var branches = NewBranchService(db);

        var restricted = await branches.ResolveAsync(clerk, "Technician");
        Assert.False(restricted.Unrestricted);
        var refusal = await Assert.ThrowsAsync<BranchScopeException>(() =>
            branches.EnsureClientVisible(restricted, foreignClient, "الفاتورة"));
        OrdinalText.Has(ClientNeedle, refusal.Message);
        await branches.EnsureClientVisible(restricted, ownClient, "الفاتورة");

        // القائمةُ والسؤالُ المباشرُ حارسٌ واحدٌ: المُقيَّدُ لا يرى في الترشيحِ غيرَ صفِّهِ.
        var visible = await branches.Filter(db.Clients.AsNoTracking(), restricted, c => c.BranchId)
            .Select(c => c.Id).ToListAsync();
        Assert.Contains(ownClient, visible);
        Assert.DoesNotContain(foreignClient, visible);

        var open = await branches.ResolveAsync(wide, "Technician");
        Assert.True(open.Unrestricted);
        await branches.EnsureClientVisible(open, foreignClient, "الفاتورة");
        // الاتساعُ في القراءةِ باقٍ كما كانَ — الذي تغيّرَ هوَ اليدُ لا العينُ.
        var openVisible = await branches.Filter(db.Clients.AsNoTracking(), open, c => c.BranchId)
            .Select(c => c.Id).ToListAsync();
        Assert.Contains(foreignClient, openVisible);
        Assert.Contains(ownClient, openVisible);
    }

    // ==================== أدوات القياس ====================

    private readonly record struct Census(int Transactions, int Entries, int Journals, int Lines);

    private async Task<Census> CensusAsync()
    {
        await using var db = NewContext();
        return await CensusNowAsync(db);
    }

    private static async Task<Census> CensusNowAsync(AppDbContext db) => new(
        await db.CashBoxTransactions.CountAsync(),
        await db.CashBoxEntries.CountAsync(),
        await db.JournalEntries.CountAsync(),
        await db.JournalEntryLines.CountAsync());

    private static async Task AssertLedgerBalancedAsync(AppDbContext context)
    {
        var debit = await context.JournalEntryLines.SumAsync(l => (decimal?)l.Debit) ?? 0m;
        var credit = await context.JournalEntryLines.SumAsync(l => (decimal?)l.Credit) ?? 0m;
        Assert.Equal(Math.Round(debit, 2), Math.Round(credit, 2));
    }

    private AppDbContext NewContext() => _plate.NewContext();

    /// <summary>
    /// ذاكرةُ النطاقِ هي ذاكرةُ الطلبِ نفسها (مفردةُ «IMemoryCache» في الصحنِ): خدمةٌ
    /// بذاكرةٍ جديدةٍ تُبطِلُ ذاكرتَها هي ولا تلمَسُ ما قرأَهُ الطلبُ، فيقاسُ حينئذٍ كسلٌ
    /// وهميٌّ ويُحسَبُ التفويضُ غائباً وهوَ موجودٌ.
    /// </summary>
    private BranchScopeService NewBranchService(AppDbContext db) => new(
        db, _plate.Provider.GetRequiredService<IMemoryCache>(), new HttpContextAccessor());

    /// <summary>
    /// بابُ القراءةِ بالرقمِ كما يدخلُ الطلبُ: هُويّةٌ في «HttpContext» ثم «GetById» على
    /// الخدمةِ نفسها. هذا هو الموضعُ الذي يكونُ فيهِ حارسُ الرؤيةِ هو الحاجزَ — منفذُ المالِ
    /// يُجيبُ قبلَهُ بحارسِ المركزِ، فلا يُسألُ سؤالُ العينِ في مسارِ الصرفِ. القياسُ على
    /// الخدمةِ لا على استدعاءِ الحارسِ باليدِ، لأنَّ الشاشةَ لا تستدعي الحارسَ بل البابَ.
    /// </summary>
    private async Task<string> BoxSightRefusalAsync(int boxId, int userId)
    {
        using var scope = _plate.Provider.CreateScope();
        var services = scope.ServiceProvider;
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Method = "GET";
        http.Request.Path = $"/api/cashboxes/{boxId}";
        http.User = StaffPrincipal(userId);

        var db = services.GetRequiredService<AppDbContext>();
        var accessors = new HttpContextAccessor { HttpContext = http };
        var branches = new BranchScopeService(db, services.GetRequiredService<IMemoryCache>(), accessors);
        var cash = new CashBoxService(db, new AccountingService(db), branches,
            NullLogger<CashBoxService>.Instance,
            new AuditService(db, accessors, NullLogger<AuditService>.Instance));

        try
        {
            await cash.GetById(boxId);
            throw new InvalidOperationException("صندوقُ الجارِ قُرِئَ بالـ id — فالعينُ بلا حاجزٍ");
        }
        catch (BranchScopeException refusal)
        {
            return refusal.Message;
        }
    }

    private static ClaimsPrincipal StaffPrincipal(int userId) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
        new Claim(ClaimTypes.Name, $"staff-{userId}"),
        new Claim(ClaimTypes.Role, "Technician"),
        new Claim("Type", "employee")
    }, "TestAuth"));

    /// <summary>
    /// الطلبُ كما يدخلُ: هُويّةٌ في «HttpContext»، فالنطاقُ يُحسَبُ من الصفِّ لا من وسْمِ
    /// المطالِبِ، و«المشرفُ» يُقرَأُ منَ القرصِ عبرَ البابِ نفسِهِ الذي تقرأُهُ الشاشةُ.
    /// </summary>
    private async Task<(int Status, string Message)> PayAsync(int runId, int boxId, int userId)
    {
        using var scope = _plate.Provider.CreateScope();
        var services = scope.ServiceProvider;
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Method = "POST";
        http.Request.Path = $"/api/hr/payroll/{runId}/pay";
        http.User = StaffPrincipal(userId);

        var db = services.GetRequiredService<AppDbContext>();
        var accessors = new HttpContextAccessor { HttpContext = http };
        var audit = new AuditService(db, accessors, NullLogger<AuditService>.Instance);
        var accounting = new AccountingService(db);
        var branches = new BranchScopeService(db, services.GetRequiredService<IMemoryCache>(), accessors);
        var cash = new CashBoxService(db, accounting, branches,
            NullLogger<CashBoxService>.Instance, audit);
        var controller = new HrPayrollController(db, audit, new HrService(db, audit, cash), branches)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };

        try
        {
            var result = await controller.Pay(runId, new PayPayrollDto { CashBoxId = boxId });
            return result switch
            {
                OkObjectResult ok => (200, MessageOf(ok.Value)),
                ObjectResult obj => (obj.StatusCode ?? 0, MessageOf(obj.Value)),
                _ => throw new InvalidOperationException(
                    "نتيجةٌ غيرُ متوقعةٍ من البابِ: " + result.GetType().Name)
            };
        }
        catch (BranchScopeException refusal)
        {
            // الوسيطُ يردُّ رفضَ النطاقِ 403 بالنصِّ نفسِهِ (ExceptionMiddleware) —
            // والكنترولرُ يُعيدُ رميَهُ ولا يبتلعُهُ، فالقياسُ على الاستثناءِ قياسٌ على الردِّ.
            return (403, refusal.Message);
        }
    }

    private static string MessageOf(object? envelope) => envelope switch
    {
        ApiResponse<string> text => text.Message,
        ApiResponse<object> data => data.Message,
        _ => ""
    };

    private async Task<int> BranchAsync(string code)
    {
        await using var db = NewContext();
        var branch = new Branch
        {
            Code = code,
            Name = $"مركزُ {code}",
            City = "قياسٌ",
            IsActive = true,
            CreatedAt = DateTime.Now
        };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();
        return branch.Id;
    }

    /// <summary>يدٌ بضبطِ نطاقٍ صريحٍ: «Assigned» تقييدٌ، و«All» اتساعٌ — لا فراغٌ يُفسَّرُ.</summary>
    private async Task<int> StaffAsync(string branchScope, int? branchId)
    {
        await using var db = NewContext();
        var user = new User
        {
            Username = $"hand-{Guid.NewGuid():N}".Substring(0, 24),
            Password = "not-a-real-hash",
            FullName = "يدٌ على محورِ المراكزِ",
            Role = "Technician",
            Status = "Active",
            BranchId = branchId,
            BranchScope = branchScope,
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task<int> BoxAsync(string code, int? branchId, decimal balance)
    {
        await using var db = NewContext();
        var box = new CashBox
        {
            Code = code,
            Name = code,
            Currency = "SYP",
            Balance = balance,
            BranchId = branchId,
            IsActive = true,
            CreatedAt = DateTime.Now
        };
        db.CashBoxes.Add(box);
        await db.SaveChangesAsync();
        return box.Id;
    }

    private async Task<int> ClientAsync(int branchId)
    {
        await using var db = NewContext();
        var tag = Guid.NewGuid().ToString("N");
        var client = new Client
        {
            Username = $"cl-{tag}".Substring(0, 24),
            Password = "not-a-real-hash",
            FullName = "مشتركٌ في مركزٍ للقياسِ",
            Phone = "0900000000",
            Status = "Active",
            BranchId = branchId,
            CreatedAt = DateTime.Now
        };
        db.Clients.Add(client);
        await db.SaveChangesAsync();
        return client.Id;
    }

    /// <summary>مسيرٌ دولاريٌّ بصافيِ ألفِ دولارٍ، يُدفَعُ من صندوقِ ليرةٍ بسعرِ الدفترِ.</summary>
    private async Task<int> RunAsync(int month)
    {
        await using var db = NewContext();
        var run = new PayrollRun
        {
            Year = 2033,
            Month = month,
            Status = "Approved",
            Currency = "USD",
            EmployeeCount = 1,
            BaseTotal = RunUsd,
            AdditionsTotal = 0m,
            DeductionsTotal = 0m,
            NetTotal = RunUsd,
            ApprovedAt = DateTime.Now,
            CreatedAt = DateTime.Now
        };
        db.PayrollRuns.Add(run);
        await db.SaveChangesAsync();

        var employee = new Employee
        {
            FullName = "موظفُ محورِ المراكزِ",
            JobTitle = "قياسٌ",
            BaseSalary = RunUsd,
            SalaryCurrency = "USD",
            Status = "Active",
            HireDate = DateTime.Today.AddYears(-1),
            AnnualLeaveDays = 0,
            CreatedAt = DateTime.Now
        };
        db.Employees.Add(employee);
        await db.SaveChangesAsync();

        db.PayrollItems.Add(new PayrollItem
        {
            PayrollRunId = run.Id,
            EmployeeId = employee.Id,
            BaseSalary = RunUsd,
            Additions = 0m,
            Deductions = 0m,
            Net = RunUsd,
            PresentDays = 26
        });
        await db.SaveChangesAsync();
        return run.Id;
    }

    private async Task GrantAsync(int userId, string code, bool granted)
    {
        await using var db = NewContext();
        var permissionId = await db.Permissions.Where(p => p.Code == code).Select(p => p.Id).SingleAsync();
        db.UserPermissions.Add(new UserPermission
        {
            UserId = userId,
            PermissionId = permissionId,
            IsGranted = granted
        });
        await db.SaveChangesAsync();
    }

    private async Task DelegateAsync(int userId, int branchId)
    {
        await using var db = NewContext();
        db.UserBranchAccesses.Add(new UserBranchAccess
        {
            UserId = userId,
            BranchId = branchId,
            CreatedAt = DateTime.Now
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// النطاقُ يُخبَّأُ كالصلاحياتِ، وشاشةُ الموظّفينِ تُبطِلُ ذاكرتَهُ بعدَ الحفظِ
    /// (<c>UserService.Invalidate</c>). بلا هذهِ الخطوةِ يقيسُ القسمُ ذاكرةَ الاختبارِ لا
    /// قرارَ المديرِ الذي حفظَهُ للتوّ.
    /// </summary>
    private void InvalidateScope(int userId)
    {
        using var db = NewContext();
        NewBranchService(db).Invalidate(userId);
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: محورُ الفروعِ يُقاسُ على قاعدةٍ رَمِيّةٍ لا على ذاكرةٍ.";
        }
    }
}
