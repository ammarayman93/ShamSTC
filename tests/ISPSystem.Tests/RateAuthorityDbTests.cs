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
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «السعرُ في جسمِ الطلبِ» لم يعد رقماً يُنفَّذُ لأنَّهُ كُتِبَ. الجولةُ الرابعةُ (T6)
/// قاستْهُ حيّاً: دفعٌ بخمسِ القيمةِ المسجَّلةِ خرجَ من الصندوقِ لأنَّ الحركةَ والقيدَ
/// والرصيدَ كلَّها تُحسَبُ من الرقمِ الذي أرسلَهُ الدافعُ نفسُهُ. القياسُ هنا من بوابةِ
/// الشاشةِ (كنترولرُ الفواتيرِ بحاملِ هُويّةٍ) على قاعدةٍ رميّةٍ — لا بإخفاءِ الحقلِ:
/// • من لا يحملُ «cashboxes.rate.override» يردُّهُ الخادمُ 403 ويسمّي لهُ الرمزَ، ولا
///   يتركُ سطراً في مستندٍ ولا رفٍّ ولا صندوقٍ ولا دفترٍ.
/// • من يحملُهُ يمرُّ بسعرِهِ ويُشهَدُ عليهِ في سجلِّ التدقيقِ معَ الحركةِ نفسِها.
/// • من سكَتَ عن السعرِ أو أعادَ كتابةَ سعرِ الدفترِ أُخِذَ برقمِ الدفترِ بلا شاهدٍ،
///   فالشاشةُ تعرضُ السعرَ فتُرسِلُهُ ولا تُعاقَبُ على أمانَتِها.
/// والسلطةُ سطرٌ في صفوفِ المنحِ لا لقبُ وظيفةٍ: منحٌ في قالبِ الدورِ يفتحُ البابَ،
/// ونزعُهُ يُغلِقُهُ من فورِهِ، ومنعٌ صريحٌ على موظفٍ يُبطِلُ قالبَ دورِهِ.
/// كلُّ عددٍ يُقرَأُ فرقاً قبلَ الفعلِ وبعدَهُ، فلا قياسَ يفسدُ لأنَّ جارةً لهُ كتَبَت.
/// </summary>
public sealed class RateAuthorityDbTests : IClassFixture<RateAuthorityDbTests.Harness>
{
    private const decimal BookedUsd = 15000m;
    private const decimal ForgedUsd = 12000m;
    private const string RateCode = "cashboxes.rate.override";

    private readonly Harness _plate;

    public RateAuthorityDbTests(Harness plate) => _plate = plate;

    /// <summary>
    /// صحنُ القياسِ يُبنى مرّةً واحدةً للقسمِ كلِّهِ لا قبلَ كلِّ سطرٍ فيهِ: «xUnit»
    /// يُنشِئُ نسخةً جديدةً منَ الفصلِ لكلِّ اختبارٍ، فلو بقيَ البناءُ على كاهلِ الفصلِ
    /// لتكرّرَ نحتُ المخطّطِ وزرعُ الكتالوجِ تسعَ مرّاتٍ — نحوُ دقيقةٍ عن كلِّ قياسٍ لا
    /// تُخبِرُ شيئاً عنِ السعرِ. النقلُ إلىَ حاملِ الفصلِ يُبقي القياساتِ التسعةَ على
    /// قاعدةٍ واحدةٍ، لذا وجبَ أن يكونَ كلُّ عددٍ فرقاً بينَ قبلَ وبعدَ، لا مِئذنةً
    /// يقارنُ بها الواحدُ نفسَهُ: القياسُ على القرصِ المشتركِ يقرَأُ جيرانَهُ معَهُ.
    /// </summary>
    public sealed class Harness : IAsyncLifetime
    {
        private readonly string _serverConnectionString;
        private readonly string _databaseName;
        private string _connectionString = "";
        public DbContextOptions<AppDbContext>? Options { get; private set; }
        public SecretProtector? Secrets { get; private set; }

        public Harness()
        {
            _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
            _databaseName = $"shamstc_rate_{Guid.NewGuid():N}";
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

            Options = new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
                .Options;
            Secrets = new SecretProtector(
                new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

            await using var context = NewContext();
            await context.Database.EnsureCreatedAsync();
            await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();
            // دليلُ الحسابات يزرع صناديقَ عملتِهِ، والشام كاش جيوبُ قناةٍ لا جيوبُ نقدٍ:
            // تُطفَأُ كي يبقى الصندوقُ المختارُ في كلِّ قياسٍ صندوقاً واحداً لا احتمالينِ.
            var wallets = await context.CashBoxes
                .Where(b => b.Code == "SHAMCASH" || b.Code == "SHAMCASH-USD")
                .ToListAsync();
            foreach (var wallet in wallets) wallet.IsActive = false;
            // سعرُ الدفترِ وحدَهُ: لا منحَ ولا دورَ يُغني عنهُ، والقياسُ كلُّهُ على مخالفتِهِ.
            context.ExchangeRates.Add(new ExchangeRate
            {
                Currency = "USD",
                Rate = BookedUsd,
                EffectiveDate = DateTime.Today,
                Source = "Manual",
                CreatedBy = "rate-authority-test"
            });
            await context.SaveChangesAsync();
            // الكتالوجُ والقوالبُ كما تكتبُها شاشةُ الأدوارِ، لا رمزٌ مُختَرَعٌ للقياسِ.
            PermissionSeed.Seed(context);
        }

        public async Task DisposeAsync()
        {
            if (string.IsNullOrEmpty(_connectionString)) return;
            var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
            await using var connection = new MySqlConnection(admin.ToString());
            await connection.OpenAsync();
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }

        public AppDbContext NewContext() => new(Options!, Secrets!);

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    // ==================== اليدُ العاديةُ: لا سعرَ في طلبٍ يُمضي مالاً ====================

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task ForgedDocumentRate_ByPlainHand_IsRefused_NamingTheCode_AndLeavesNoRow()
    {
        var hand = await AddStaffAsync("قابضٌ عاديٌّ", "Employee");
        var liraBox = await AddBoxAsync("SALES", "SYP", 0m);
        var router = await AddProductAsync("راوترٌ دولار", sell: 100m, cost: 40m, qty: 5, "USD");
        var before = await CensusAsync();

        // الطلبُ يحملُ سعراً من عندِهِ: دولارٌ باثني عشرَ ألفٍ بدلَ خمسةَ عشرَ ألفٍ.
        var (status, body) = Await(await Gate(hand, "Employee").Create(
            UsdInvoice(router, liraBox, exchangeRate: ForgedUsd)));

        Assert.Equal(403, status);
        Assert.False(body.Success);
        OrdinalText.Has(RateCode, body.Message, "الرفضُ يسمّي الرمزَ ولا يُغمغمُ بسببٍ");
        OrdinalText.Has("مخالفٌ لسعرِ الدفترِ", body.Message);

        await using var db = NewContext();
        Assert.Equal(before, await CensusAsync());
        Assert.Equal(0m, (await db.CashBoxes.SingleAsync(b => b.Id == liraBox)).Balance);
        Assert.Equal(5m, (await db.Products.SingleAsync(p => p.Id == router)).Quantity);
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task PlainHand_SilentOnRate_TakesTheBookedNumber_AndCallsForNoWitness()
    {
        var hand = await AddStaffAsync("قابضٌ صامتٌ", "Employee");
        var liraBox = await AddBoxAsync("SALES-SILENT", "SYP", 0m);
        var router = await AddProductAsync("راوترٌ صامتٌ", sell: 100m, cost: 40m, qty: 5, "USD");
        var before = await CensusAsync();

        var created = Created(await Gate(hand, "Employee").Create(UsdInvoice(router, liraBox)));

        Assert.Equal("USD", created.Currency);
        Assert.Equal(BookedUsd, created.ExchangeRate);
        Assert.Equal(Lira(100m), created.TotalBase);
        Assert.Equal("SYP", created.SettlementCurrency);
        // الجيبُ ليرِيٌّ: سعرُ التسويةِ واحدٌ لأنَّ الليرةَ هي الدفترُ نفسُهُ.
        Assert.Equal(1m, created.SettlementRate!.Value);
        Assert.Equal(Lira(100m), created.SettlementAmount!.Value);

        await using var db = NewContext();
        Assert.Equal(Lira(100m), (await db.CashBoxes.SingleAsync(b => b.Id == liraBox)).Balance);
        Assert.Equal(before.Overrides, await CensusOverridesAsync(db));
        await AssertLedgerBalancedAsync(db);
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task PlainHand_EchoingTheLedgerRate_IsAccepted_AndTheLedgerNumberWins()
    {
        // الشاشةُ تعرضُ سعرَ الدفترِ فتُرسِلُهُ معَ الطلبِ: منعُ ذلكَ يعطّلُ البيعَ بلا سببٍ،
        // والحاكمُ القرصُ لا فمُ المُرسِلِ — فمهما كتَبَت يُحفَظُ رقمُ الدفترِ.
        var hand = await AddStaffAsync("قابضٌ مُعادٍ", "Employee");
        var box = await AddBoxAsync("SALES-ECHO", "SYP", 0m);
        var exact = await AddProductAsync("راوترٌ مطابقٌ", sell: 100m, cost: 40m, qty: 5, "USD");
        var rounded = await AddProductAsync("راوترٌ مُقارَبٌ", sell: 100m, cost: 40m, qty: 5, "USD");
        var before = await CensusAsync();

        var echoed = Created(await Gate(hand, "Employee").Create(
            UsdInvoice(exact, box, exchangeRate: BookedUsd)));
        // مخالفٌ في العشرِ الخامسِ: المُقارنةُ أربعةَ عشرَاتٍ فيُقرَأُ موافقاً ولا يُشهَدُ عليهِ.
        var nearMiss = Created(await Gate(hand, "Employee").Create(
            UsdInvoice(rounded, box, exchangeRate: 14999.99999m)));

        Assert.Equal(BookedUsd, echoed.ExchangeRate);
        Assert.Equal(BookedUsd, nearMiss.ExchangeRate);

        await using var db = NewContext();
        Assert.Equal(before.Invoices + 2, await db.SalesInvoices.CountAsync());
        // لا شاهدَ على الأمانَةِ: الفرقُ في سجلِّ التجاوزاتِ صفرٌ، ولو كانَ العدُّ شاملاً
        // لاتَّهَمَ هذا القياسُ جارَتَهُ التي مرَّ مالُها بتفويضٍ صريحٍ.
        Assert.Equal(before.Overrides, await CensusOverridesAsync(db));
        Assert.Equal(Lira(200m), (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        await AssertLedgerBalancedAsync(db);
    }

    // ==================== اليدُ الحاملةُ للرمزِ: تمرُّ ويُشهَدُ عليْها ====================

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task CodeHolder_ForgedDocumentRate_BooksQuotedLira_AndIsWitnessedOnce()
    {
        var hand = await AddStaffAsync("مُحصِّلٌ مُفوَّضٌ", "Employee");
        await OverrideAsync(hand, RateCode, granted: true);
        var liraBox = await AddBoxAsync("SALES-CODED", "SYP", 0m);
        var router = await AddProductAsync("راوترٌ مفوَّضٌ", sell: 100m, cost: 40m, qty: 5, "USD");
        var before = await CensusAsync();

        var created = Created(await Gate(hand, "Employee").Create(
            UsdInvoice(router, liraBox, exchangeRate: ForgedUsd)));

        Assert.Equal(100m, created.Total);
        Assert.Equal(ForgedUsd, created.ExchangeRate);
        Assert.Equal(Math.Round(100m * ForgedUsd, 2), created.TotalBase);
        Assert.Equal("SYP", created.SettlementCurrency);
        Assert.Equal(1m, created.SettlementRate!.Value);
        Assert.Equal(Math.Round(100m * ForgedUsd, 2), created.SettlementAmount!.Value);

        await using var db = NewContext();
        Assert.Equal(Math.Round(100m * ForgedUsd, 2),
            (await db.CashBoxes.SingleAsync(b => b.Id == liraBox)).Balance);

        var movement = await db.CashBoxTransactions.SingleAsync(t => t.ReferenceId == created.Id
            && t.ReferenceType == "SalesInvoice");
        Assert.Equal("USD", movement.SourceCurrency);
        Assert.Equal(100m, movement.SourceAmount!.Value);
        Assert.Equal(ForgedUsd, movement.ExchangeRate);
        Assert.Equal(Math.Round(100m * ForgedUsd, 2), movement.BaseAmount);

        // التكلفةُ تُقيَّمُ بالسعرِ الذي مُنِحَتْهُ اليدُ: أربعونَ دولاراً باثني عشرَ ألفاً.
        var cogs = await LinePair(db, $"AUTO-COGS-{created.Id}");
        Assert.Equal(Math.Round(40m * ForgedUsd, 2), cogs.Debit["5101"]);

        // الشاهدُ واحدٌ لا سطرينِ، يقعُ معَ الحركةِ في المعاملةِ نفسِها ويسمّي الرمزَ واليدَ.
        Assert.Equal(before.Overrides + 1, await CensusOverridesAsync(db));
        var witness = await OverrideLineAsync(db, movement.Id);
        Assert.Equal("Success", witness.Outcome);
        Assert.Equal((int?)hand, witness.UserId);
        OrdinalText.Has(RateCode, witness.Details, "الشاهدُ يسمّي الرمزَ الذي مرَّ منهُ المالُ");
        OrdinalText.Has("USD @", witness.Details);
        OrdinalText.Has("قُيِّمَ المالُ بسعرٍ من الطلبِ", witness.Details);
        await AssertLedgerBalancedAsync(db);
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task UserDenial_BeatsTheRoleTemplate_AndTheSameHandIsRefused()
    {
        // قالبُ «Accountant» يملِكُ الرمزَ، لكنَّ الحقَّ يُسحَبُ من الشاشةِ: منعٌ صريحٌ على
        // هذا الموظفِ وحدَهُ يردُّهُ كما يردُّ عاملاً لا يملِكُ شيئاً — اليدُ تُقاسُ بما بقيَ
        // لَها لا بما سُمِّيَ لَها يوماً.
        var hand = await AddStaffAsync("محاسبٌ منزوعُ التسعيرِ", "Accountant");
        await OverrideAsync(hand, RateCode, granted: false);
        var liraBox = await AddBoxAsync("SALES-DENIED", "SYP", 0m);
        var router = await AddProductAsync("راوترٌ ممنوعٌ", sell: 100m, cost: 40m, qty: 5, "USD");
        var before = await CensusAsync();

        // وشاهدٌ على أنَّ المنعَ لم يمسُ سائرَ المحاسبينَ: قالبُ الدورِ باقٍ لم يُنقَصْ.
        Assert.True(await TemplateHoldsRateAsync("Accountant"));

        var (status, body) = Await(await Gate(hand, "Accountant").Create(
            UsdInvoice(router, liraBox, exchangeRate: ForgedUsd)));

        Assert.Equal(403, status);
        OrdinalText.Has(RateCode, body.Message);
        await using var db = NewContext();
        Assert.Equal(before, await CensusAsync());
        Assert.Equal(5m, (await db.Products.SingleAsync(p => p.Id == router)).Quantity);
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task AuthorityIsTheGrantRow_NotTheJobTitle_GrantedThenWithdrawn()
    {
        // اليدُ نفسُها والدورُ نفسُهُ والبابُ نفسُهُ: لا يملِكُ شيئاً، ثم سطرٌ في قالبِ
        // دورِهِ كما تكتبُهُ شاشةُ الأدوارِ فيمرُّ المالُ ويُشهَدُ عليهِ، ثم يُنزَعُ السطرُ
        // فيعودُ الرفضُ من فورِهِ — بلا إعادةِ تشغيلٍ ولا تعديلِ شيفرةٍ. السلطانُ رقمٌ في
        // القرصِ يُراجَعُ، لا كلمةٌ في عمودِ الوظيفةِ تُفسَّرُ عندَ النداءِ.
        var hand = await AddStaffAsync("موظفٌ مُجازٌ", "Employee");
        var liraBox = await AddBoxAsync("SALES-GRANTS", "SYP", 0m);
        var router = await AddProductAsync("راوترُ المنحِ", sell: 100m, cost: 40m, qty: 9, "USD");

        var refused = Await(await Gate(hand, "Employee").Create(
            UsdInvoice(router, liraBox, exchangeRate: ForgedUsd)));
        Assert.Equal(403, refused.Status);

        await AddTemplateGrantAsync("Employee", RateCode);
        try
        {
            var granted = Created(await Gate(hand, "Employee").Create(
                UsdInvoice(router, liraBox, exchangeRate: ForgedUsd)));
            Assert.Equal(ForgedUsd, granted.ExchangeRate);

            await using var db = NewContext();
            Assert.Equal(1, await OverrideLinesForBoxAsync(db, liraBox));
            Assert.Equal(Math.Round(100m * ForgedUsd, 2),
                (await db.CashBoxes.SingleAsync(b => b.Id == liraBox)).Balance);
        }
        finally
        {
            // النزعُ في النهايةِ لا في المتنِ: قياسٌ يتلو هذا لا يجوزُ أن يبقى في أثرِ منحٍ
            // رُمِّمَ لأجلِهِ، والقاعدةُ كلُّها زائلةٌ بعدَ القياسِ لكنَّ الترتيبَ ليس سبباً.
            await DropTemplateGrantAsync("Employee", RateCode);
        }

        Assert.False(await TemplateHoldsRateAsync("Employee"));
        var after = Await(await Gate(hand, "Employee").Create(
            UsdInvoice(router, liraBox, exchangeRate: ForgedUsd)));
        Assert.Equal(403, after.Status);
        OrdinalText.Has(RateCode, after.Body.Message);

        await using var verify = NewContext();
        // الرفضُ الأخيرُ لم يُنقِصِ الرفَّ مرّةً ثانيةً: تسعةٌ بقيَت بعدَ قطعَةٍ واحدةٍ.
        Assert.Equal(8m, (await verify.Products.SingleAsync(p => p.Id == router)).Quantity);
        Assert.Equal(1, await verify.SalesInvoices.CountAsync(i => i.CashBoxId == liraBox));
        Assert.Equal(1, await OverrideLinesForBoxAsync(verify, liraBox));
        await AssertLedgerBalancedAsync(verify);
    }

    // ==================== شقُّ «settlementRate»: جيبُ الدولارِ لا ليراتُهُ ====================

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task ForgedSettlementRate_IntoUsdBox_ByPlainHand_IsRefusedAndMovesNothing()
    {
        // المستندُ ليرةٌ والجيبُ دولارٌ: الرقمُ المرسَلُ هو عددُ الدولاراتِ التي تدخلُ اليدَ،
        // فالتلاعبُ بِهِ لا يبدّلُ قيداً فحسب، بل يبدّلُ ما في الصندوقِ من ورقٍ.
        var hand = await AddStaffAsync("قابضُ الجيبِ الدولارِيِّ", "Employee");
        var usdBox = await AddBoxAsync("USD-PLAIN", "USD", 0m);
        var cable = await AddProductAsync("كيبلٌ ليرِيٌّ", sell: 150000m, cost: 90000m, qty: 4, "SYP");
        var before = await CensusAsync();

        var (status, body) = Await(await Gate(hand, "Employee").Create(
            SypInvoiceInUsdBox(cable, usdBox, settlementRate: ForgedUsd)));

        Assert.Equal(403, status);
        OrdinalText.Has(RateCode, body.Message);
        await using var db = NewContext();
        Assert.Equal(before, await CensusAsync());
        Assert.Equal(0m, (await db.CashBoxes.SingleAsync(b => b.Id == usdBox)).Balance);
        Assert.Equal(4m, (await db.Products.SingleAsync(p => p.Id == cable)).Quantity);
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task PlainHand_LeavesSettlementRateBlank_UsdBoxTakesTheBookedDollars()
    {
        var hand = await AddStaffAsync("قابضٌ أمينٌ", "Employee");
        var usdBox = await AddBoxAsync("USD-BLANK", "USD", 0m);
        var cable = await AddProductAsync("كيبلٌ وفِيٌّ", sell: 150000m, cost: 90000m, qty: 4, "SYP");
        var before = await CensusAsync();

        var created = Created(await Gate(hand, "Employee").Create(SypInvoiceInUsdBox(cable, usdBox)));

        Assert.Equal("SYP", created.Currency);
        Assert.Equal(1m, created.ExchangeRate);
        Assert.Equal(150000m, created.TotalBase);
        Assert.Equal("USD", created.SettlementCurrency);
        Assert.Equal(BookedUsd, created.SettlementRate!.Value);
        Assert.Equal(10m, created.SettlementAmount!.Value);

        await using var db = NewContext();
        Assert.Equal(10m, (await db.CashBoxes.SingleAsync(b => b.Id == usdBox)).Balance);
        Assert.Equal(before.Overrides, await CensusOverridesAsync(db));
        await AssertLedgerBalancedAsync(db);
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task CodeHolder_ForgedSettlementRate_MovesTheDollarsHeNamed_AndKeepsTheLedgerLira()
    {
        var hand = await AddStaffAsync("مُفوَّضُ الجيبِ الدولارِيِّ", "Employee");
        await OverrideAsync(hand, RateCode, granted: true);
        var usdBox = await AddBoxAsync("USD-CODED", "USD", 0m);
        var cable = await AddProductAsync("كيبلٌ مفوَّضٌ", sell: 150000m, cost: 90000m, qty: 4, "SYP");
        var before = await CensusAsync();

        var created = Created(await Gate(hand, "Employee").Create(
            SypInvoiceInUsdBox(cable, usdBox, settlementRate: ForgedUsd)));

        // مئةٌ وخمسونَ ألفَ ليرةٍ باثني عشرَ ألفاً = اثنا عشرَ ونصفَ دولارٌ في الجيبِ.
        Assert.Equal(ForgedUsd, created.SettlementRate!.Value);
        Assert.Equal(12.5m, created.SettlementAmount!.Value);
        Assert.Equal(150000m, created.TotalBase);

        await using var db = NewContext();
        Assert.Equal(12.5m, (await db.CashBoxes.SingleAsync(b => b.Id == usdBox)).Balance);

        var movement = await db.CashBoxTransactions.SingleAsync(t => t.ReferenceId == created.Id
            && t.ReferenceType == "SalesInvoice");
        Assert.Equal("SYP", movement.SourceCurrency);
        Assert.Equal(150000m, movement.SourceAmount!.Value);
        Assert.Equal("USD", movement.Currency);
        Assert.Equal(12.5m, movement.Amount);
        Assert.Equal(ForgedUsd, movement.SettlementRate);
        // القيدُ يبقى ليرِيًّا بسعرِ المستندِ: التجاوزُ يمسُ عددَ الورقِ في اليدِ لا ثمنَ الدفترِ.
        Assert.Equal(150000m, movement.BaseAmount);

        var entry = await db.CashBoxEntries.SingleAsync(e => e.Reference == $"AUTO-CBT-{movement.Id}");
        Assert.Equal("USD", entry.Currency);
        Assert.Equal(12.5m, entry.ForeignAmount);
        Assert.Equal(ForgedUsd, entry.ExchangeRate);
        Assert.Equal(150000m, entry.SypAmount);

        Assert.Equal(before.Overrides + 1, await CensusOverridesAsync(db));
        var witness = await OverrideLineAsync(db, movement.Id);
        OrdinalText.Has(RateCode, witness.Details);
        OrdinalText.Has("USD @", witness.Details);
        await AssertLedgerBalancedAsync(db);
    }

    // ==================== أدوات القياس ====================

    /// <summary>
    /// عدٌّ للجدولِ قبلَ الفعلِ وبعدَهُ: القاعدةُ واحدةٌ لكلِّ القياساتِ، فالعددُ الشاملُ
    /// يتّهِمُ جارتَهُ في الصفِّ حين يُقالُ «سطرٌ واحدٌ زائدٌ»، والفرقُ وحدَهُ يُبرّئُ الجميعَ.
    /// </summary>
    private readonly record struct Census(int Invoices, int Movements, int Transactions,
        int Entries, int Journals, int Overrides);

    private async Task<Census> CensusAsync()
    {
        await using var db = NewContext();
        return await CensusAsync(db);
    }

    private static async Task<Census> CensusAsync(AppDbContext db) => new(
        await db.SalesInvoices.CountAsync(),
        await db.MaterialMovements.CountAsync(),
        await db.CashBoxTransactions.CountAsync(),
        await db.CashBoxEntries.CountAsync(),
        await db.JournalEntries.CountAsync(),
        await CensusOverridesAsync(db));

    private static async Task<int> CensusOverridesAsync(AppDbContext db) =>
        await db.AuditLogs.CountAsync(a => a.Action == "SettlementRateOverride");

    private async Task<bool> TemplateHoldsRateAsync(string role)
    {
        await using var db = NewContext();
        return await db.RolePermissions.AnyAsync(rp =>
            rp.Role == role && rp.Permission.Code == RateCode);
    }

    private static async Task<int> OverrideLinesForBoxAsync(AppDbContext db, int cashBoxId)
    {
        var trxIds = await db.CashBoxTransactions
            .Where(t => t.CashBoxId == cashBoxId).Select(t => t.Id).ToListAsync();
        return await db.AuditLogs.CountAsync(a =>
            a.Action == "SettlementRateOverride" && trxIds.Contains(a.EntityId));
    }

    private static async Task<AuditLog> OverrideLineAsync(AppDbContext db, int transactionId) =>
        await db.AuditLogs.SingleAsync(a =>
            a.Action == "SettlementRateOverride" && a.EntityId == transactionId);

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

    private static decimal Lira(decimal dollars) => Math.Round(dollars * BookedUsd, 2);

    private AppDbContext NewContext() => _plate.NewContext();

    private CreateSalesInvoiceDto UsdInvoice(int productId, int cashBoxId, decimal? exchangeRate = null) => new()
    {
        ClientName = "عميلٌ يشتري بالدولارِ",
        PaymentStatus = "Paid",
        CashBoxId = cashBoxId,
        SettlementCurrency = "SYP",
        ExchangeRate = exchangeRate ?? 0m,
        Items = new List<SalesInvoiceItemDto>
        {
            new() { ProductId = productId, Quantity = 1m, UnitPrice = 100m }
        }
    };

    private CreateSalesInvoiceDto SypInvoiceInUsdBox(int productId, int cashBoxId,
        decimal? settlementRate = null) => new()
    {
        ClientName = "عميلٌ يدفعُ ليرةً في جيبٍ دولارِيٍّ",
        PaymentStatus = "Paid",
        CashBoxId = cashBoxId,
        SettlementCurrency = "USD",
        SettlementRate = settlementRate,
        Items = new List<SalesInvoiceItemDto>
        {
            new() { ProductId = productId, Quantity = 1m, UnitPrice = 150000m }
        }
    };

    private static (int Status, ApiResponse<string> Body) Await(IActionResult result)
    {
        var obj = Assert.IsType<ObjectResult>(result);
        return (obj.StatusCode!.Value, Assert.IsType<ApiResponse<string>>(obj.Value));
    }

    private static SalesInvoiceDetailDto Created(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        var envelope = Assert.IsType<ApiResponse<object>>(ok.Value);
        Assert.True(envelope.Success);
        return Assert.IsType<SalesInvoiceDetailDto>(envelope.Data);
    }

    private BranchScopeService Branches(AppDbContext context) =>
        new(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor());

    /// <summary>
    /// بوابةُ الشاشةِ بحاملِ هُويّةٍ: ما يُقاسُ رمزُ الحالةِ الذي يخرجُ من الكنترولرِ وسطرُ
    /// السجلِّ المكتوبُ باسمِ صاحبِ الطلبِ، والسؤالُ عن «من يملِكُ» يقرؤُ القرصَ كما تكتبُهُ
    /// شاشةُ الأدوارِ لا كما يتوهَّمُهُ المُستدعي.
    /// </summary>
    private SalesInvoicesController Gate(int userId, string role)
    {
        var db = NewContext();
        var http = new DefaultHttpContext { User = Staff(userId, role) };
        http.Request.Method = "POST";
        http.Request.Path = "/api/sales-invoices";
        var audit = new AuditService(db, new HttpContextAccessor { HttpContext = http },
            NullLogger<AuditService>.Instance);
        var accounting = new AccountingService(db);
        var branches = Branches(db);
        var cash = new CashBoxService(db, accounting, branches,
            NullLogger<CashBoxService>.Instance, audit);
        var service = new SalesInvoiceService(db, cash, new StockService(db, branches), accounting,
            NullLogger<SalesInvoiceService>.Instance, branches, audit);
        return new SalesInvoicesController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static ClaimsPrincipal Staff(int userId, string role) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
        new Claim(ClaimTypes.Name, $"staff-{userId}"),
        new Claim(ClaimTypes.Role, role),
        new Claim("Type", "employee")
    }, "TestAuth"));

    private async Task<int> AddStaffAsync(string fullName, string role)
    {
        await using var db = NewContext();
        var user = new User
        {
            Username = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}".Substring(0, 24),
            Password = "x",
            FullName = fullName,
            Role = role,
            Status = "Active",
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>منحٌ أو منعٌ على موظفٍ بعينِهِ — ما تصنعُهُ الشاشةُ حين تُخاصِصُ يداً.</summary>
    private async Task OverrideAsync(int userId, string code, bool granted)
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

    /// <summary>سطرٌ في قالبِ الدورِ كما تكتبُهُ شاشةُ الأدوارِ عندَ تحقيقِ بابٍ كلِّهِ.</summary>
    private async Task AddTemplateGrantAsync(string role, string code)
    {
        await using var db = NewContext();
        var permissionId = await db.Permissions.Where(p => p.Code == code).Select(p => p.Id).SingleAsync();
        db.RolePermissions.Add(new RolePermission { Role = role, PermissionId = permissionId });
        await db.SaveChangesAsync();
    }

    private async Task DropTemplateGrantAsync(string role, string code)
    {
        await using var db = NewContext();
        var rows = await db.RolePermissions
            .Where(rp => rp.Role == role && rp.Permission.Code == code)
            .ToListAsync();
        db.RolePermissions.RemoveRange(rows);
        await db.SaveChangesAsync();
    }

    private async Task<int> AddBoxAsync(string code, string currency, decimal balance)
    {
        await using var db = NewContext();
        var box = await db.CashBoxes.FirstOrDefaultAsync(b => b.Code == code)
                  ?? db.CashBoxes.Add(new CashBox
                  {
                      Code = code,
                      Name = code,
                      CreatedAt = DateTime.Now
                  }).Entity;
        box.Name = code;
        box.Currency = currency;
        box.Balance = balance;
        box.IsActive = true;
        await db.SaveChangesAsync();
        return box.Id;
    }

    private async Task<int> AddProductAsync(string name, decimal sell, decimal cost, int qty, string priceCurrency)
    {
        await using var db = NewContext();
        var product = new Product
        {
            Code = $"{name}-{Guid.NewGuid():N}".Substring(0, 24),
            Name = name,
            Unit = "قطعة",
            CostPrice = cost,
            SellPrice = sell,
            PriceCurrency = priceCurrency,
            Quantity = qty,
            IsActive = true,
            CreatedAt = DateTime.Now
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product.Id;
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: بابُ السعرِ يُقاسُ على قاعدةٍ رميّةٍ لا على ذاكرةٍ.";
        }
    }
}
