using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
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
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// دورةُ الرواتبِ كما يقرؤُها الطلبُ الداخلُ، لا كما تسمّيها الشاشةُ. الجولةُ الرابعةُ
/// قاستْها حيّاً (T6): بابُ الصرفِ يقرؤُ «hr.payroll.pay» ثم يُمضي ما في جسمِ الطلبِ من
/// سعرٍ، فيخرجُ من جيبِ الشركةِ ضعفُ الراتبِ أو نصفُهُ بيدٍ لا يُلزِمُها شيءٌ بأنَّ
/// الرقمَ من دفترِ الأسعارِ. القياسُ هنا على خمسةِ أسئلةٍ منفصلةٍ:
/// • الاعتمادُ إذنٌ بالرقمِ والصرفُ إذنٌ بالمالِ: لا يُمضي أحدُهُما الآخرَ، ولا يجمَعُهُما
///   شرطٌ خفيٌّ في الخدمةِ ولا سطرٌ في البابِ.
/// • المسودةُ لا تُصرفُ، والرفضُ لا يتركُ سطراً في صندوقٍ ولا دفترٍ ولا سجلٍّ.
/// • الصرفُ مرّةٌ واحدةٌ: الثاني يُردُّ، وما خرجَ من الجيبِ حركةٌ واحدةٌ لكلِّ موظفٍ.
/// • السعرُ في الطلبِ لا يملكُ شيئاً إلا برمزِهِ، والسجلُّ يسمّي العددَ الذي خرجَ فعلاً.
/// • العهدةُ والمركزُ لَهما رمزٌ يُمنَحُ ويُنزَعُ، فلا لقبَ وظيفةٍ يفتحُ جيبَ غيرِهِ.
/// اليدُ «العاديّةُ» هنا تكنيكٌ لا محاسبٌ: قالبُ «Accountant» يملِكُ رمزَ التسعيرِ
/// ورمزَ العهدةِ ورمزَ النطاقِ الواسعِ سطوراً مكتوبةً في الكتالوجِ — لا تجاوزاً ضمنِيّاً —
/// فالقياسُ على قالبٍ لا يملِكُ شيئاً، ثم على المنعِ الصِّفرِيِّ الذي يُسكِتُ يدَ المحاسبِ.
/// كلُّ بابٍ يُقاسُ برمزِهِ لا بلقبِهِ، وكلُّ عددٍ فرقٌ بينَ قبلَ وبعدَ لأنَّ القاعدةَ
/// رمزيّةٌ واحدةٌ للقياساتِ كلِّها.
/// </summary>
public sealed class PayrollLifecycleGateTests : IClassFixture<PayrollLifecycleGateTests.Harness>
{
    private const decimal BookedUsd = 15000m;
    private const decimal ForgedUsd = 12000m;
    private const string PayCode = "hr.payroll.pay";
    private const string ManageCode = "hr.payroll.manage";
    private const string RateCode = "cashboxes.rate.override";
    private const string CustodyCode = "cashboxes.custody.override";
    private const string WideCode = "cashboxes.scope.wide";
    private const decimal BoxLira = 20_000_000m;
    private const decimal RunUsd = 1000m;

    private readonly Harness _plate;

    public PayrollLifecycleGateTests(Harness plate) => _plate = plate;

    /// <summary>
    /// صحنُ القياسِ يُبنى مرّةً واحدةً للقسمِ كلِّهِ: يُنشِئُ «xUnit» نسخةً جديدةً منَ
    /// الفصلِ لكلِّ اختبارٍ، فلو بقيَ البناءُ على كاهلِ الفصلِ لتكرّرَ نحتُ المخطّطِ
    /// وزرعُ الكتالوجِ إحدى عشرةَ مرّةً — دقيقةٌ عن كلِّ قياسٍ لا تُخبِرُ شيئاً عنِ الراتبِ.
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
            _databaseName = $"shamstc_payroll_{Guid.NewGuid():N}";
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
                // جيوبُ القناةِ لا جيوبُ نقدٍ: تُطفَأُ كي لا يتردّدَ الاختيارُ بينَ صندوقينِ.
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
                    CreatedBy = "payroll-lifecycle-test"
                });
                await context.SaveChangesAsync();
                // الكتالوجُ والقوالبُ كما تكتبُها شاشةُ الأدوارِ، لا رمزٌ مُختَرَعٌ للقياسِ.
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

    // ==================== البابُ والرمزُ ====================

    /// <summary>
    /// الرمزُ قبلَ القياسِ: سطرٌ في الكتالوجِ لا اختراعٌ في الاختبارِ، وبابُ الصرفِ يسمّي
    /// «hr.payroll.pay» وحدَهُ لا قائمةً واسعةً تبتلعُ الأخوَينِ. وقوالبُ المنحِ تُقرَأُ:
    /// لا يدٌ تملِكُ الصرفَ وهي محرومةٌ من الاعتمادِ، وإلا كانَ البابانِ باباً واحداً.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task PayrollDoors_NameTheirCodes_CatalogHoldsThemBoth()
    {
        Assert.Equal(new[] { PayCode }, CodesOf(nameof(HrPayrollController.Pay)));
        Assert.Equal(new[] { ManageCode }, CodesOf(nameof(HrPayrollController.Approve)));
        Assert.Equal(new[] { ManageCode }, CodesOf(nameof(HrPayrollController.Generate)));
        Assert.Equal(new[] { ManageCode }, CodesOf(nameof(HrPayrollController.Cancel)));

        await using var db = NewContext();
        Assert.Equal(2, await db.Permissions.CountAsync(p => p.Code == PayCode || p.Code == ManageCode));

        var managed = await TemplatesAsync(db, ManageCode);
        var paid = await TemplatesAsync(db, PayCode);
        Assert.NotEmpty(paid);
        Assert.Equal(managed.OrderBy(c => c, StringComparer.Ordinal),
            paid.OrderBy(c => c, StringComparer.Ordinal));
    }

    /// <summary>
    /// «لا تجعلْ «Accountant» تجاوزاً ضمنِيّاً غيرَ موثَّقٍ» — القياسُ على القرصِ: قوةُ
    /// المحاسبِ على المالِ ثلاثةُ رموزٍ مسمّاةٍ في قالبِهِ، تُرى في شاشةِ الأدوارِ وتُنزَعُ.
    /// ثمَّ المنعُ الصريحُ على يدٍ واحدةٍ يقطعُ العهدةَ ويُبقي بقِيَّتَها — فالسلطانُ سطرٌ
    /// لا لقبٌ، ومنعٌ واحدٌ يُبطِلُ قالباً كلَّهُ في هذهِ اليدِ وحدَها.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task AccountantMoneyPowers_AreNamedRows_AndOneDenialCutsCustody()
    {
        await using var seed = NewContext();
        var held = await seed.RolePermissions.Where(rp => rp.Role == "Accountant")
            .Where(rp => rp.Permission.Code.StartsWith("cashboxes."))
            .Select(rp => rp.Permission.Code).ToListAsync();
        Assert.Equal(new[] { CustodyCode, "cashboxes.manage", "cashboxes.rate.override",
                "cashboxes.scope.wide", "cashboxes.settle", "cashboxes.view" }
            .OrderBy(c => c, StringComparer.Ordinal),
            held.Distinct().OrderBy(c => c, StringComparer.Ordinal));

        var keeper = await StaffAsync("Employee");
        var titled = await StaffAsync("Accountant");
        var revoked = await StaffAsync("Accountant");
        await GrantAsync(revoked, CustodyCode, granted: false);

        // اللقبُ واحدٌ والقالبُ واحدٌ: فرقٌ سطرٌ واحدٌ في صفوفِ المنحِ.
        var box = await BoxAsync("PR-TITLES", "SYP", BoxLira, custodianId: keeper);
        Assert.Equal(200, (await PayAsync(await RunAsync(1, "USD", "Approved", 400m, 600m),
            new PayPayrollDto { CashBoxId = box }, titled, "Accountant")).Status);

        var otherBox = await BoxAsync("PR-REVOKED", "SYP", BoxLira, custodianId: keeper);
        var otherRun = await RunAsync(2, "USD", "Approved", 400m, 600m);
        var before = await CensusAsync();

        var refused = await PayAsync(otherRun, new PayPayrollDto { CashBoxId = otherBox },
            revoked, "Accountant");

        Assert.Equal(403, refused.Status);
        OrdinalText.Has("عهدَةُ موظّفٍ آخر", refused.Message);
        Assert.Equal(before, await CensusAsync());
        await using var db = NewContext();
        Assert.Equal(BoxLira, (await db.CashBoxes.SingleAsync(b => b.Id == otherBox)).Balance);
        Assert.Equal("Approved", (await db.PayrollRuns.SingleAsync(r => r.Id == otherRun)).Status);
        // الرمزُ المنزوعُ لم يمسْ سائرَ المحاسبينَ: يدُ القالبِ باقيةٌ لم تُنقَصْ.
        Assert.True(await MoneyAuthority.HasAsync(seed, titled, CustodyCode));
        Assert.False(await MoneyAuthority.HasAsync(seed, revoked, CustodyCode));
    }

    /// <summary>
    /// يدٌ تعتمدُ ولا تصرفُ: الحاجزُ الحقيقيُّ يُسألُ (وسيطُ MVC فوقَ محقّقٍ يسألُ
    /// القاعدةَ)، فالجوابُ ردُّ البابِ برمزِهِ لا نصُّ سطرٍ في ملفٍ. والاعتمادُ يمشي في
    /// اليدِ نفسِها، فالبابانِ بابانِ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task ManageOnlyHand_ApprovesTheRun_ButThePayDoorNamesItsCode()
    {
        var hand = await StaffAsync("Technician");
        await GrantAsync(hand, ManageCode, granted: true);
        var box = await BoxAsync("PR-MANAGE", "SYP", BoxLira);
        var run = await RunAsync(3, "USD", "Draft", 400m, 600m);

        Assert.Equal(200, (await DoorAsync(new[] { ManageCode }, hand, "Technician")).Status);
        var shut = await DoorAsync(new[] { PayCode }, hand, "Technician");
        Assert.Equal(403, shut.Status);
        Assert.Contains(PayCode, shut.Required, StringComparer.Ordinal);

        // الحاجزُ هو المانعُ لا نصُّ الخدمةِ: «PayRunAsync» لا يدعُوهُ سوى كنترولرٍ واحدٍ
        // وبابُهُ رمزُ الصرفِ، فمن رُدَّ عندَ البابِ لم يبلغِ الجيبَ بطريقٍ آخرَ في الشيفرةِ.
        Assert.Equal(200, (await ApproveAsync(run, hand, "Technician")).Status);

        await using var db = NewContext();
        var saved = await db.PayrollRuns.SingleAsync(r => r.Id == run);
        Assert.Equal("Approved", saved.Status);
        Assert.Null(saved.PaidAt);
        Assert.Null(saved.PaidBy);
        Assert.Equal(0, await db.CashBoxTransactions.CountAsync(t => t.CashBoxId == box));
        Assert.Equal(BoxLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
    }

    /// <summary>
    /// اليدُ الأخرى: تملِكُ المالَ ولا تملِكُ الرقمَ. تدفعُ مسيرٍ اعتمدَهُ غيرُهُ — فليسَ
    /// في البابِ شرطٌ خفيٌّ يجمَعُ الرمزينِ — ويرتدُّ بابُ الاعتمادِ باسمِ رمزِهِ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task PayOnlyHand_PaysAnApprovedRun_ButTheApproveDoorStaysShut()
    {
        var hand = await StaffAsync("Technician");
        await GrantAsync(hand, PayCode, granted: true);
        var box = await BoxAsync("PR-PAYONLY", "SYP", BoxLira);
        var run = await RunAsync(4, "USD", "Approved", 400m, 600m);

        Assert.Equal(200, (await DoorAsync(new[] { PayCode }, hand, "Technician")).Status);
        var shut = await DoorAsync(new[] { ManageCode }, hand, "Technician");
        Assert.Equal(403, shut.Status);
        Assert.Contains(ManageCode, shut.Required, StringComparer.Ordinal);

        Assert.Equal(200, (await PayAsync(run, new PayPayrollDto { CashBoxId = box },
            hand, "Technician")).Status);

        await using var db = NewContext();
        var saved = await db.PayrollRuns.SingleAsync(r => r.Id == run);
        Assert.Equal("Paid", saved.Status);
        Assert.Equal(hand, saved.PaidBy);
        Assert.Equal(BookedUsd * RunUsd, saved.NetBase);
        Assert.Equal(2, await db.CashBoxTransactions.CountAsync(t =>
            t.ReferenceType == "Payroll" && t.CashBoxId == box));
        Assert.Equal(BoxLira - BookedUsd * RunUsd,
            (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
    }

    /// <summary>
    /// قالبُ «Accountant» يملِكُ الرمزينِ، والمنعُ الصريحُ على أحادِيهِما يقطعُ المالَ
    /// ويُبقِي الرقمَ: الفصلُ بينَ البابِ والبابِ ليسَ زينةَ شاشةٍ بل سطرٌ في القرصِ
    /// يقرؤُهُ الحاجزُ كلَّ طلبٍ — والقياسُ على ما بقيَ لليدِ لا على ما سُمِّيَ لَها يوماً.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task DenialOfPayCode_SilencesTheMoney_ButNotTheApproval()
    {
        var hand = await StaffAsync("Accountant");
        await GrantAsync(hand, PayCode, granted: false);
        var box = await BoxAsync("PR-DENIED", "SYP", BoxLira);
        var run = await RunAsync(5, "USD", "Draft", 400m, 600m);

        var codes = await CodesOfAsync(hand);
        Assert.Contains(ManageCode, codes, StringComparer.Ordinal);
        Assert.DoesNotContain(PayCode, codes, StringComparer.Ordinal);

        var shut = await DoorAsync(new[] { PayCode }, hand, "Accountant");
        Assert.Equal(403, shut.Status);
        Assert.Contains(PayCode, shut.Required, StringComparer.Ordinal);
        Assert.Equal(200, (await DoorAsync(new[] { ManageCode }, hand, "Accountant")).Status);

        Assert.Equal(200, (await ApproveAsync(run, hand, "Accountant")).Status);

        await using var db = NewContext();
        Assert.Equal("Approved", (await db.PayrollRuns.SingleAsync(r => r.Id == run)).Status);
        Assert.Equal(0, await db.CashBoxTransactions.CountAsync(t => t.CashBoxId == box));
        Assert.Equal(BoxLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
    }

    // ==================== المسارُ: مسودةٌ لا تُدفَعُ، ودفعٌ لا يتكرّرُ ====================

    /// <summary>
    /// المسودةُ لم يقرأها أحدٌ بعدُ: تُردُّ بالتحامٍ لا بإكمالٍ، والردُّ لا يتركُ حركةَ
    /// صندوقٍ ولا قيداً ولا سطراً في السجلِّ — لا «نصفَ راتبٍ» على القرصِ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task DraftRun_Pay_IsRefused_AndNotASingleRowIsWritten()
    {
        var hand = await PayerAsync();
        var box = await BoxAsync("PR-DRAFT", "SYP", BoxLira);
        var run = await RunAsync(6, "USD", "Draft", 400m, 600m);
        var before = await CensusAsync();

        var (status, message) = await PayAsync(run, new PayPayrollDto { CashBoxId = box },
            hand, "Technician");

        Assert.Equal(409, status);
        OrdinalText.Has("مسودة", message, "الردُّ يسمّي الحالةَ المانعةَ ولا يُغمغمُ");

        await using var db = NewContext();
        Assert.Equal(before, await CensusAsync());
        var saved = await db.PayrollRuns.SingleAsync(r => r.Id == run);
        Assert.Equal("Draft", saved.Status);
        Assert.Null(saved.PaidAt);
        Assert.Null(saved.PaidBy);
        Assert.Null(saved.CashBoxId);
        Assert.Equal(BoxLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
    }

    /// <summary>
    /// الذمّةُ تُدفَعُ مرّةً: الطلبُ الثاني على المسيرِ نفسِهِ يُردُّ، والجيبُ لا ينقصُ
    /// مرّةً ثانيةً، وحركةٌ واحدةٌ لكلِّ موظفٍ لا اثنتانِ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task PaidRun_SecondPay_IsRefused_AndTheBoxBledsOnce()
    {
        var hand = await PayerAsync();
        var box = await BoxAsync("PR-DOUBLE", "SYP", BoxLira);
        var run = await RunAsync(7, "USD", "Approved", 400m, 600m);

        Assert.Equal(200, (await PayAsync(run, new PayPayrollDto { CashBoxId = box },
            hand, "Technician")).Status);

        await using var db = NewContext();
        var firstBalance = (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance;
        var firstCount = await MovementsAsync(db, box);
        var before = await CensusNowAsync(db);

        var (status, message) = await PayAsync(run, new PayPayrollDto { CashBoxId = box },
            hand, "Technician");

        Assert.Equal(409, status);
        OrdinalText.Has("مدفوع", message);

        Assert.Equal(before, await CensusNowAsync(db));
        Assert.Equal(2, firstCount);
        Assert.Equal(BookedUsd * RunUsd, BoxLira - firstBalance);
        Assert.Equal(firstBalance, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        Assert.Equal(2, await MovementsAsync(db, box));
        Assert.Equal("Paid", (await db.PayrollRuns.SingleAsync(r => r.Id == run)).Status);
    }

    /// <summary>
    /// السجلُّ يقرؤُ ما خرجَ لا ما طُلِبَ: عددُ الموظفينَ ورمزُ الجيبِ والصافيُ بعملةِ
    /// المستندِ وصافيُ الدفترِ وسعرُ اللحظةِ كلُّها تُعادُ من حركاتِ الصندوقِ الفعليّةِ ثم
    /// تُقارَنُ بسطرِ التدقيقِ. رقمٌ في السجلِّ لا يطابقُ الدفترَ شاهدٌ كاذبٌ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task PayRun_AuditNumbersMatchWhatActuallyLeftTheBox()
    {
        var hand = await PayerAsync();
        const string boxCode = "PR-WITNESS";
        var box = await BoxAsync(boxCode, "SYP", BoxLira);
        var run = await RunAsync(8, "USD", "Approved", 400m, 600m);

        Assert.Equal(200, (await PayAsync(run, new PayPayrollDto { CashBoxId = box },
            hand, "Technician")).Status);

        await using var db = NewContext();
        var movements = await db.CashBoxTransactions
            .Where(t => t.ReferenceType == "Payroll" && t.CashBoxId == box).ToListAsync();
        var left = movements.Sum(t => t.Amount);
        var valued = movements.Sum(t => t.BaseAmount);
        var runRow = await db.PayrollRuns.SingleAsync(r => r.Id == run);

        Assert.Equal(2, movements.Count);
        Assert.Equal(BoxLira - left, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        Assert.All(movements, m => Assert.Equal(BookedUsd, m.ExchangeRate));

        var witness = await db.AuditLogs.SingleAsync(a =>
            a.Action == "PayPayroll" && a.Entity == "PayrollRun" && a.EntityId == run);
        Assert.Equal(hand, witness.UserId);
        Assert.NotNull(witness.Details);
        OrdinalText.Has($"صرف {movements.Count} موظف", witness.Details!);
        OrdinalText.Has($"«{boxCode}»", witness.Details!);
        // عددُ المستندِ من المستندِ، وعددُ الدفترِ من الدفترِ، والسعرُ من القرصِ.
        // والصيغةُ مأخوذةٌ من السطرِ كما كُتِبَ لا من تخمينِ القارئِ: «@» بلا فراغٍ،
        // فحرفُ زيادةٍ واحدٌ يُسكِتُ القياسَ ولا يُسكِتُ المالَ.
        OrdinalText.Has(Suffix(runRow.NetTotal), witness.Details!);
        OrdinalText.Has(Suffix(runRow.NetBase) + " ليرة", witness.Details!);
        OrdinalText.Has("@" + Suffix(movements[0].ExchangeRate), witness.Details!);
        OrdinalText.Lacks(Suffix(ForgedUsd), witness.Details!, "لا رقمَ في السجلِّ لم يخرجْ من الجيبِ");

        Assert.Equal(BookedUsd, runRow.ExchangeRate);
        Assert.Equal(valued, runRow.NetBase);
        Assert.Equal(box, runRow.CashBoxId);
        Assert.Equal("SYP", runRow.SettlementCurrency);
        await AssertLedgerBalancedAsync(db);
    }

    // ==================== السعرُ في الطلبِ ====================

    /// <summary>
    /// بابُ الرواتبِ يرثُ حارسَ السعرِ لأنّهُ يمرُّ من المصبِّ نفسِهِ: «دولارٌ باثني عشرَ
    /// ألفاً» على يدٍ لا تملِكُ الرمزَ يرتدُّ 403، والمسيرُ يبقى معتمداً قابلاً للدفعِ
    /// بسعرِهِ — فالرفضُ لا يُتلفُ المستندَ ولا يترُكُ صاحبَهُ يخمِنُ السببَ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task ForgedPayrollRate_ByPlainHand_IsRefusedAndMovesNothing()
    {
        var hand = await PayerAsync();
        var box = await BoxAsync("PR-RATE-PLAIN", "SYP", BoxLira);
        var run = await RunAsync(9, "USD", "Approved", 400m, 600m);
        var before = await CensusAsync();

        var (status, message) = await PayAsync(run,
            new PayPayrollDto { CashBoxId = box, ExchangeRate = ForgedUsd }, hand, "Technician");

        Assert.Equal(403, status);
        OrdinalText.Has(RateCode, message, "الرفضُ يسمّي الرمزَ الناقصَ لا المبلغَ الخاطئَ");
        OrdinalText.Has("مخالفٌ لسعرِ الدفترِ", message);

        await using var db = NewContext();
        Assert.Equal(before, await CensusAsync());
        var saved = await db.PayrollRuns.SingleAsync(r => r.Id == run);
        Assert.Equal("Approved", saved.Status);
        Assert.Null(saved.PaidAt);
        Assert.Equal(BoxLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);

        // الرفضُ لم يُفسِدِ المستندَ: ذاتُ اليدِ تُكملُ اليومَ برقمِ الدفترِ.
        Assert.Equal(200, (await PayAsync(run, new PayPayrollDto { CashBoxId = box },
            hand, "Technician")).Status);
        // القراءةُ من سياقٍ جديدٍ: «db» التقطَ السطرَ قبلَ الدفعِ، والدفترُ يُراجَعُ
        // كما هو على القرصِ لا كما قرأَهُ آخرُ سؤالٍ.
        await using var control = NewContext();
        Assert.Equal(BoxLira - BookedUsd * RunUsd,
            (await control.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        Assert.Equal(2, await MovementsAsync(control, box));
    }

    /// <summary>
    /// من حملَ الرمزَ مرَّ بسعرِهِ ويُشهَدُ عليهِ: الجيبُ يفقدُ ما سماهُ لا ما سماهُ
    /// الدفترُ، والحركةُ تَحفظُ الرقمَينِ، وسطرٌ واحدٌ لكلِّ حركةٍ يربطُها بالرمزِ واليدِ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task PayrollRateOverride_BooksTheQuotedLira_AndWitnessesEachMovement()
    {
        var hand = await PayerAsync(RateCode);
        var box = await BoxAsync("PR-RATE-CODED", "SYP", BoxLira);
        var run = await RunAsync(10, "USD", "Approved", 400m, 600m);
        var before = await CensusAsync();
        var forgedLira = ForgedUsd * RunUsd;

        Assert.Equal(200, (await PayAsync(run,
            new PayPayrollDto { CashBoxId = box, ExchangeRate = ForgedUsd },
            hand, "Technician")).Status);

        await using var db = NewContext();
        Assert.Equal(before.Overrides + 2, (await CensusNowAsync(db)).Overrides);

        var movements = await db.CashBoxTransactions
            .Where(t => t.ReferenceType == "Payroll" && t.CashBoxId == box).ToListAsync();
        Assert.Equal(2, movements.Count);
        Assert.All(movements, m => Assert.Equal(ForgedUsd, m.ExchangeRate));
        Assert.Equal(forgedLira, movements.Sum(m => m.BaseAmount));
        Assert.Equal(BoxLira - forgedLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);

        var saved = await db.PayrollRuns.SingleAsync(r => r.Id == run);
        Assert.Equal(ForgedUsd, saved.ExchangeRate);
        Assert.Equal(forgedLira, saved.NetBase);

        // شاهدٌ لكلِّ حركةٍ لا شاهدٌ للمسيرِ كلِّهِ مرّةً: من يراجعُ راتباً يجدُ رقمَهُ
        // وسعرَهُ ويدَهُ، لا مجاميعَ لا تُنسَبُ لأحدٍ.
        foreach (var movement in movements)
        {
            var witness = await db.AuditLogs.SingleAsync(a =>
                a.Action == "SettlementRateOverride" && a.EntityId == movement.Id);
            Assert.Equal("Success", witness.Outcome);
            Assert.Equal((int?)hand, witness.UserId);
            OrdinalText.Has(RateCode, witness.Details!);
            OrdinalText.Has("USD @", witness.Details!);
            OrdinalText.Has("قُيِّمَ المالُ بسعرٍ من الطلبِ", witness.Details!);
        }
        await AssertLedgerBalancedAsync(db);
    }

    // ==================== العهدةُ: جيبُ الزميلِ برمزٍ لا بلقبٍ ====================

    /// <summary>
    /// الصندوقُ في عهدةِ زميلٍ لا يُمسُّ بيدٍ لا تملِكُ «cashboxes.custody.override»،
    /// والرفضُ يسبقُ أيَّ قلمٍ لأنَّ الجيبَ يُختارُ قبلَ أن تُفتَحَ المعاملةُ. ثم تملِكُ
    /// اليدُ الرمزَ سطوراً فتصرفُ، ويبقى الجيبُ المسمّى في السجلِّ دليلاً على أنَّ مالَ
    /// الحاملِ تحرّكَ بيدِ غيرِهِ — لا على أنَّ أحداً تجاوزَ بصفتِهِ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task CustodyBox_PlainPayerIsRefused_TheNamedCodeOpensIt()
    {
        var keeper = await StaffAsync("Employee");
        var hand = await PayerAsync();
        var box = await BoxAsync("PR-CUSTODY", "SYP", BoxLira, custodianId: keeper);
        var run = await RunAsync(11, "USD", "Approved", 400m, 600m);
        var before = await CensusAsync();

        var (status, message) = await PayAsync(run, new PayPayrollDto { CashBoxId = box },
            hand, "Technician");

        Assert.Equal(403, status);
        OrdinalText.Has("عهدَةُ موظّفٍ آخر", message);

        await using var db = NewContext();
        Assert.Equal(before, await CensusAsync());
        Assert.Equal(BoxLira, (await db.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        Assert.Equal("Approved", (await db.PayrollRuns.SingleAsync(r => r.Id == run)).Status);

        // الرمزُ لا اللقبُ: يدٌ رُدَّتْ بالأمسِ تملِكُ اليومَ سطرًا واحدًا فيتمرُّ.
        await GrantAsync(hand, CustodyCode, granted: true);
        Assert.Equal(200, (await PayAsync(run, new PayPayrollDto { CashBoxId = box },
            hand, "Technician")).Status);

        await using var after = NewContext();
        Assert.Equal(BoxLira - BookedUsd * RunUsd,
            (await after.CashBoxes.SingleAsync(b => b.Id == box)).Balance);
        Assert.Equal(2, await MovementsAsync(after, box));

        var witness = await after.AuditLogs.SingleAsync(a =>
            a.Action == "PayPayroll" && a.Entity == "PayrollRun" && a.EntityId == run);
        OrdinalText.Has("«PR-CUSTODY»", witness.Details!);
        Assert.Equal(hand, witness.UserId);
        Assert.Equal(keeper, (await after.CashBoxes.SingleAsync(b => b.Id == box)).CustodianUserId);
    }

    // ==================== أدوات القياس ====================

    private readonly record struct Census(int Transactions, int Entries, int Journals,
        int Lines, int Overrides);

    private async Task<Census> CensusAsync()
    {
        await using var db = NewContext();
        return await CensusNowAsync(db);
    }

    private static async Task<Census> CensusNowAsync(AppDbContext db) => new(
        await db.CashBoxTransactions.CountAsync(),
        await db.CashBoxEntries.CountAsync(),
        await db.JournalEntries.CountAsync(),
        await db.JournalEntryLines.CountAsync(),
        await db.AuditLogs.CountAsync(a => a.Action == "SettlementRateOverride"));

    private static async Task<int> MovementsAsync(AppDbContext db, int boxId) =>
        await db.CashBoxTransactions.CountAsync(t => t.ReferenceType == "Payroll"
            && t.CashBoxId == boxId);

    private static async Task AssertLedgerBalancedAsync(AppDbContext context)
    {
        var debit = await context.JournalEntryLines.SumAsync(l => (decimal?)l.Debit) ?? 0m;
        var credit = await context.JournalEntryLines.SumAsync(l => (decimal?)l.Credit) ?? 0m;
        Assert.Equal(Math.Round(debit, 2), Math.Round(credit, 2));
    }

    /// <summary>التنسيقُ نفسُهُ الذي يكتبُهُ السجلُّ: «0.##» بلا فواصلَ ولا ثقافةٍ.</summary>
    private static string Suffix(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private AppDbContext NewContext() => _plate.NewContext();

    private static string[] CodesOf(string action)
    {
        var method = typeof(HrPayrollController).GetMethod(action);
        Assert.NotNull(method);
        var attribute = method!.GetCustomAttribute<HasPermissionAttribute>();
        Assert.NotNull(attribute);
        return (string[])typeof(HasPermissionAttribute)
            .GetField("_codes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(attribute)!;
    }

    private static async Task<List<string>> TemplatesAsync(AppDbContext db, string code) =>
        await db.RolePermissions.Where(rp => rp.Permission.Code == code)
            .Select(rp => rp.Role).Distinct().ToListAsync();

    private async Task<List<string>> CodesOfAsync(int userId)
    {
        await using var db = NewContext();
        return (await MoneyAuthority.CodesAsync(db, userId))
            .OrderBy(c => c, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// الحاجزُ كما يقرؤُهُ الطلبُ الداخلُ: الردُّ برمزِهِ لا بنصِّ سطرٍ في ملفٍ، والردُّ
    /// الفارغُ معناهُ «مُرّ».
    /// </summary>
    private async Task<(int Status, string[] Required)> DoorAsync(string[] codes, int userId, string role)
    {
        using var scope = _plate.Provider.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.User = Principal(userId, role);

        var context = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var filter = new AuthorizationFilterContext(context, new List<IFilterMetadata>());
        await new HasPermissionAttribute(codes).OnAuthorizationAsync(filter);

        if (filter.Result == null) return (200, Array.Empty<string>());
        var refusal = Assert.IsType<ObjectResult>(filter.Result);
        var required = refusal.Value!.GetType().GetProperty("required")?.GetValue(refusal.Value)
            as string[] ?? Array.Empty<string>();
        return (refusal.StatusCode ?? 0, required);
    }

    private async Task<(int Status, string Message)> PayAsync(int runId, PayPayrollDto dto,
        int userId, string role)
    {
        using var scope = _plate.Provider.CreateScope();
        return Read(await Gate(scope.ServiceProvider, userId, role).Pay(runId, dto));
    }

    private async Task<(int Status, string Message)> ApproveAsync(int runId, int userId, string role)
    {
        using var scope = _plate.Provider.CreateScope();
        return Read(await Gate(scope.ServiceProvider, userId, role).Approve(runId));
    }

    /// <summary>
    /// بوابةُ الشاشةِ على وسائطَ واحدةٍ كما في الطلبِ الحقيقيِّ: «المشرفُ» يُقرَأُ منَ
    /// القرصِ عبرَ <see cref="CustodyDoor"/> لا من قيمةٍ ثابتةٍ يضعُها الاختبارُ بيدِهِ،
    /// وإلا قِسنا نيّةَ المُختبِرِ لا قرارَ الخادمِ.
    /// </summary>
    private static HrPayrollController Gate(IServiceProvider services, int userId, string role)
    {
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Method = "POST";
        http.Request.Path = "/api/hr/payroll";
        http.User = Principal(userId, role);

        var db = services.GetRequiredService<AppDbContext>();
        var accessors = new HttpContextAccessor { HttpContext = http };
        var audit = new AuditService(db, accessors, NullLogger<AuditService>.Instance);
        var accounting = new AccountingService(db);
        var branches = new BranchScopeService(db, services.GetRequiredService<IMemoryCache>(), accessors);
        var cash = new CashBoxService(db, accounting, branches,
            NullLogger<CashBoxService>.Instance, audit);
        var hr = new HrService(db, audit, cash);
        return new HrPayrollController(db, audit, hr, branches)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static ClaimsPrincipal Principal(int userId, string role) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
        new Claim(ClaimTypes.Name, $"staff-{userId}"),
        new Claim(ClaimTypes.Role, role),
        new Claim("Type", "employee")
    }, "TestAuth"));

    private static (int Status, string Message) Read(IActionResult result) => result switch
    {
        OkObjectResult ok => (200, MessageOf(ok.Value)),
        ObjectResult obj => (obj.StatusCode ?? 0, MessageOf(obj.Value)),
        ForbidResult => (403, ""),
        UnauthorizedResult => (401, ""),
        _ => throw new InvalidOperationException("نتيجةٌ غيرُ متوقعةٍ من البابِ: "
            + result.GetType().Name)
    };

    private static string MessageOf(object? envelope) => envelope switch
    {
        ApiResponse<string> text => text.Message,
        ApiResponse<object> data => data.Message,
        _ => ""
    };

    private async Task<int> StaffAsync(string role)
    {
        await using var db = NewContext();
        var user = new User
        {
            Username = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}".Substring(0, 24),
            Password = "not-a-real-hash",
            FullName = $"يدٌ من دورِ {role}",
            Role = role,
            Status = "Active",
            BranchScope = "All",
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>
    /// يدُ الصرفِ: قالبٌ لا يملِكُ شيئاً وسطرٌ واحدٌ بالرمزِ — بلا تسعيرٍ ولا عهدةٍ ولا
    /// نطاقٍ واسعٍ، فكلُّ زيادةٍ في القالبِ تُفسِدُ سؤالَ «من يملِكُ؟».
    /// </summary>
    private async Task<int> PayerAsync(params string[] extraCodes)
    {
        var hand = await StaffAsync("Technician");
        await GrantAsync(hand, PayCode, granted: true);
        foreach (var code in extraCodes) await GrantAsync(hand, code, granted: true);
        return hand;
    }

    /// <summary>منحٌ أو منعٌ على موظفٍ بعينِهِ — سطرٌ تصنعُهُ شاشةُ الصلاحياتِ.</summary>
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

    private async Task<int> BoxAsync(string code, string currency, decimal balance,
        int? custodianId = null)
    {
        await using var db = NewContext();
        var box = new CashBox
        {
            Code = code,
            Name = code,
            Currency = currency,
            Balance = balance,
            IsActive = true,
            CustodianUserId = custodianId,
            CreatedAt = DateTime.Now
        };
        db.CashBoxes.Add(box);
        await db.SaveChangesAsync();
        return box.Id;
    }

    /// <summary>
    /// مسيرٌ بحالتِهِ لا بمُولِّدِهِ: ما يُقاسُ هو البابُ والحالةُ، فأسطرُ الرواتبِ تُكتبُ
    /// كما يخلّفُها التوليدُ (صافٍ مجمّدٌ لكلِّ موظفٍ) بلا حاجةٍ إلى بصماتِ الشهرِ.
    /// </summary>
    private async Task<int> RunAsync(int month, string currency, string status, params decimal[] nets)
    {
        await using var db = NewContext();
        var run = new PayrollRun
        {
            Year = 2031,
            Month = month,
            Status = status,
            Currency = currency,
            EmployeeCount = nets.Length,
            BaseTotal = nets.Sum(),
            AdditionsTotal = 0m,
            DeductionsTotal = 0m,
            NetTotal = nets.Sum(),
            CashBoxId = null,
            CreatedAt = DateTime.Now
        };
        if (status != "Draft") run.ApprovedAt = DateTime.Now;
        db.PayrollRuns.Add(run);
        await db.SaveChangesAsync();

        foreach (var net in nets)
        {
            var employee = new Employee
            {
                FullName = $"موظفُ الشهرِ {month}",
                JobTitle = "قياسٌ",
                BaseSalary = net,
                SalaryCurrency = currency,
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
                BaseSalary = net,
                Additions = 0m,
                Deductions = 0m,
                Net = net,
                PresentDays = 26
            });
        }
        await db.SaveChangesAsync();
        return run.Id;
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: دورةُ الرواتبِ تُقاسُ على قاعدةٍ رميّةٍ لا على ذاكرةٍ.";
        }
    }
}
