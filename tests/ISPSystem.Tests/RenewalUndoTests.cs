using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «تراجعٌ عن تجديدٍ بالخطأِ» جملةٌ سهلةٌ في الشاشةِ وخطِرةٌ في الدفاترِ: التجديدُ يمسُّ
/// تسعةَ أشياءَ في خمسةِ مواضعَ — البطاقةُ وأسطرُ RADIUS والجلسةِ والفاتورةُ والدفعَةُ
/// وحركةُ الصندوقِ وقيدُها وحالةُ العميلِ ورسالةُ التفعيلِ. الحارسُ هنا لا يقيسُ حسنَ
/// النيةِ بل ما استقرَّ في القاعدةِ بعدَ كلِّ رجوعٍ: الرصيدُ، وعددُ السطورِ المعكوسةِ،
/// وتاريخُ البطاقةِ، وسطْرُ radcheck. والذرّيةُ التي تُقاسُ مرتين: عكسُ المالِ بالمعرّفِ
/// لا بالمرجعِ، لأنَّ «Renewal, 42» جمعٌ لقبوضِ سنواتٍ، ومن يعكسْ بالمرجعِ محَاعاملاً
/// نظيفةً وهو يظنُّ أنَّه محا خطأً واحداً.
/// </summary>
public sealed class RenewalUndoTests : IAsyncLifetime
{
    private const decimal OpeningBalance = 500_000m;
    private const decimal RenewalAmount = 200_000m;

    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;
    private IConfiguration _configuration = new ConfigurationBuilder().Build();

    public RenewalUndoTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_renewal_undo_{Guid.NewGuid():N}";
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_serverConnectionString)) return;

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

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .Options;
        _secrets = new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

        // راوترُ الإثباتِ بلا عنوانٍ: لا جلسةَ تُقرَأُ ولا اتصالٌ يُفتَحُ في الاختبارِ،
        // فحكمُ الشبكةِ يُقاسُ على أسطرِ RADIUS لا على وعدِ الراوترِ.
        _configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = _connectionString,
            ["ConnectionStrings:RadiusConnection"] = _connectionString,
            ["MikroTik:Ip"] = "",
            ["MikroTik:User"] = "proof",
            ["MikroTik:Pass"] = "proof",
            ["MikroTik:Timeout"] = "500",
            ["MikroTik:ConnectTimeout"] = "200",
            ["MikroTik:Attempts"] = "1",
            ["MikroTik:FailThreshold"] = "50",
        }).Build();

        await using (var context = Context())
        {
            await context.Database.EnsureCreatedAsync();
        }

        // جداولُ RADIUS ليستْ في نموذجِ التطبيقِ، فـ EnsureCreated لا يخلقُها. بلا radcheck
        // يصيرُ حكمُ الشبكةِ قياساً على ذاكرةِ الخدمةِ لا على البطاقةِ الحقيقيةِ التي يقرأها
        // الراوترُ، وهذا كلُّ ما يفرّقُ «حدَّثناَ التاريخَ» عن «قطعَ المشتركَ في وقتِهِ».
        await ExecuteAsync(
            "CREATE TABLE radcheck (id INT AUTO_INCREMENT PRIMARY KEY, username VARCHAR(255) NOT NULL, " +
            "attribute VARCHAR(64) NOT NULL, op VARCHAR(11) NOT NULL, value VARCHAR(255) NULL, " +
            "KEY username (username(64))) CHARACTER SET utf8mb4");
        await ExecuteAsync(
            "CREATE TABLE radreply (id INT AUTO_INCREMENT PRIMARY KEY, username VARCHAR(255) NOT NULL, " +
            "attribute VARCHAR(64) NOT NULL, op VARCHAR(11) NOT NULL, value TEXT NULL, " +
            "KEY username (username(64))) CHARACTER SET utf8mb4");
        // «EnableUser» و«DisableUser» يسألانِ عن صيغِ الاسمِ في الجداولِ الثلاثةِ معاً:
        // غيابُ radusergroup يجعلُ السؤالَ استثناءً تبتلعُهُ طبقةُ RADIUSِ، فتبدو البطاقةُ
        // مغلقةً في الشاشةِ وهي مفتوحةٌ على الراوترِ.
        await ExecuteAsync(
            "CREATE TABLE radusergroup (id INT AUTO_INCREMENT PRIMARY KEY, username VARCHAR(64) NOT NULL DEFAULT '', " +
            "groupname VARCHAR(64) NOT NULL DEFAULT '', priority INT NOT NULL DEFAULT 1, " +
            "KEY username (username(32))) CHARACTER SET utf8mb4");
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    // ==================== اللقطةُ ====================

    /// <summary>
    /// لا تجديدَ بلا خريطةِ رجوعٍ: إن لم تُكتَبِ الحالةُ القديمةُ في حفظةِ التجديدِ نفسِها
    /// صارَ الرجوعُ تخمينَ تاريخٍ بعدَ شهرٍ، والتخمينُ على بطاقةٍ حيّةٍ قطعُ اتصالٍ أو
    /// تسهيلُ سرقةِ خدمةٍ. السطرُ يُقرأُ من القاعدةِ لا من الذاكرةِ لأنَّ الحفظَةَ هي الحكم.
    /// </summary>
    [MySqlFact]
    public async Task EveryRenewalLeavesARoadmapBehindIt()
    {
        var world = await SeedAsync("roadmap");
        var previousEnd = world.PreviousEnd;

        int renewalId;
        DateTime renewedEnd;
        await using (var writer = Context())
        {
            var (sub, snap) = await Subscriptions(writer)
                .RenewWithSnapshotAsync(world.ClientId, world.NewPlanId);
            Assert.NotNull(snap);
            renewalId = snap.Id;
            renewedEnd = sub.EndDate;
        }

        await using var proof = Context();
        var saved = await proof.SubscriptionRenewals.AsNoTracking().SingleAsync(r => r.Id == renewalId);
        Assert.Equal(previousEnd, saved.OldEndDate);
        Assert.Equal(renewedEnd, saved.NewEndDate);
        Assert.Equal(world.OldPlanId, saved.OldPlanId);
        Assert.Equal(world.NewPlanId, saved.NewPlanId);
        Assert.Equal(world.Username, saved.Username);
        Assert.Equal("Applied", saved.Status);
        Assert.Null(saved.UndoneAt);

        var preview = await UndoService(proof).PreviewAsync(renewalId);
        Assert.True(preview.CanUndo, string.Join("؛ ", preview.Blockers));
        Assert.Equal(previousEnd, preview.RestoredEndDate);
        Assert.Equal(renewedEnd, preview.CurrentEndDate);
        Assert.Equal(world.NewPlanId, preview.CurrentPlanId);
        Assert.Equal(world.OldPlanId, preview.RestoredPlanId);
        Assert.Equal(30, preview.DaysAdded);
    }

    // ==================== الرجوعُ الكاملُ ====================

    /// <summary>
    /// رجوعٌ واحدٌ يجبُ أن يلمسَ كلَّ ما لمسَهُ التجديدُ: التاريخُ والباقةُ والحصةُ
    /// والحالةُ ووقتُ التجديدِ، ثم الفاتورةُ والدفعَةِ والقبضُ، وأخيراً سطرُ الشبكةِ.
    /// القياسُ على القاعدةِ لا على رسالةِ النجاحِ — بطاقةٌ رجعتْ وبابٌ في RADIUS على
    /// تاريخِ الخطأِ تعني مشترَكاً مقطوعاً يقولُ لهُ الجهازُ «انتهى» واللوحةُ تقولُ غيرَها.
    /// </summary>
    [MySqlFact]
    public async Task OneUndoReturnsTheCardTheMoneyAndTheNetwork()
    {
        var world = await SeedAsync("full");
        int renewalId;
        await using (var setup = Context())
        {
            // البابُ مغلقٌ قبلَ التجديدِ: رفضٌ في radcheck هو ما يترُكُهُ انقطاعُ الدورةِ.
            await SeedRadcheckAsync(world.Username, "Auth-Type", ":=", "Reject");
            var (snap, _) = await RenewAsync(setup, world, world.NewPlanId, RenewalAmount);
            Assert.Equal("Applied", snap.Status);
            renewalId = snap.Id;
        }

        await using (var live = Context())
        {
            var row = await UndoService(live).UndoAsync(renewalId, 7, "مراجعٌ", "خطأُ نقرٍ على الزرِّ");
            Assert.True(row.Applied);
            Assert.Equal(world.PreviousEnd, row.RestoredEndDate);
        }

        await using var proof = Context();
        var sub = await proof.Subscriptions.AsNoTracking().SingleAsync(s => s.ClientId == world.ClientId);
        Assert.Equal(world.PreviousEnd, sub.EndDate);
        Assert.Equal(world.OldPlanId, sub.PlanId);
        Assert.Equal(world.OldPaidAmount, sub.PaidAmount);
        Assert.Equal(world.PreviousRenewedAt, sub.RenewedAt);
        Assert.Equal(12345L, sub.QuotaUsedBytes);
        Assert.Equal(world.PreviousQuotaCutAt, sub.QuotaCutAt);
        Assert.Equal(world.PreviousQuotaCheckedAt, sub.QuotaCheckedAt);

        var snapshot = await proof.SubscriptionRenewals.AsNoTracking().SingleAsync(r => r.ClientId == world.ClientId);
        Assert.Equal("Undone", snapshot.Status);
        Assert.NotNull(snapshot.UndoneAt);
        Assert.Equal("مراجعٌ", snapshot.UndoneBy);
        OrdinalText.Has("خطأُ نقرٍ على الزرِّ", snapshot.UndoNotes);

        // المالُ رجعَ مرّةً واحدةً: سندٌ معكوسٌ واحدٌ ورصيدٌ كما كانَ قبلَ القبضِ.
        var box = await proof.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == world.BoxId);
        Assert.Equal(OpeningBalance, box.Balance);
        Assert.Equal(1, await proof.CashBoxTransactions.CountAsync(t =>
            t.ReversesTransactionId == snapshot.CashTransactionId));
        Assert.False(await proof.Invoices.AnyAsync(i => i.Id == snapshot.InvoiceId));
        Assert.False(await proof.Payments.AnyAsync(p => p.Id == snapshot.PaymentId));

        // الشبكةُ: تاريخُ البطاقةِ في radcheck هو رجوعُ الدورةِ، والرفضُ رُفعَ لأنَّ
        // الدورةَ المرجوعةَ حيّةٌ.
        Assert.Equal(RadiusService.FormatExpiration(world.PreviousEnd),
            await ReadRadcheckAsync(world.Username, "Expiration"));
        Assert.Null(await ReadRadcheckAsync(world.Username, "Auth-Type"));

        Assert.Equal(1, await proof.AuditLogs.CountAsync(a => a.Action == "UndoRenewal"));
    }

    /// <summary>
    /// رجوعٌ إلى دورةٍ مضى وقتُها لا يفتحُ البابَ: اللوحةُ تُظهرُ تاريخاً في الماضي،
    /// والبطاقةُ في RADIUS يجبُ أن تُغلَقَ وتُقطَعَ جلستُها، وإلا بقيَ المشتركُ على الشبكةِ
    /// بغيرِ اشتراكٍ وهو يرى في الشاشةِ أنَّ الرجوعَ «تمّ».
    /// </summary>
    [MySqlFact]
    public async Task UndoIntoAPastCycleClosesTheDoorInsteadOfOpeningIt()
    {
        var world = await SeedAsync("past", endedInDays: -40);
        await using (var setup = Context())
            await RenewAsync(setup, world, world.NewPlanId, RenewalAmount);

        await using (var live = Context())
        {
            var renewalId = (await live.SubscriptionRenewals.AsNoTracking()
                .Where(r => r.ClientId == world.ClientId).OrderByDescending(r => r.Id)
                .Select(r => r.Id).FirstAsync());
            var row = await UndoService(live).UndoAsync(renewalId, null, "موظفٌ", "تجديدٌ قبلَ الأوانِ");
            Assert.False(row.RestoredEndDate > DateTime.Now);
        }

        await using var proof = Context();
        Assert.Equal("Reject", await ReadRadcheckAsync(world.Username, "Auth-Type"));
    }

    // ==================== الحواجزُ ====================

    /// <summary>
    /// الأحدثُ يملكُ البطاقةَ وحدَهُ: الرجوعُ عن الأسبقِ يمحو ما بنَاهُ اللاحقُ ويتركُ
    /// صفَّهُ شاهدًا على حالةٍ لم تعدْ موجودةً. وحين يرجعَ الأحدثُ بحقٍّ يعودُ الأسبقُ
    /// رأسَ السلسلةِ فيرجعُ هو الآخرُ — سلسلةٌ تُفَكُّ من طرفِها لا من وسطِها.
    /// </summary>
    [MySqlFact]
    public async Task OnlyTheNewestRenewalHoldsTheCard()
    {
        var world = await SeedAsync("chain");
        DateTime firstEnd;
        await using (var setup = Context())
        {
            var (older, _) = await RenewAsync(setup, world, world.NewPlanId, RenewalAmount);
            firstEnd = older.NewEndDate;
        }

        int olderId, newerId;
        await using (var second = Context())
        {
            var (newer, _) = await RenewAsync(second, world, world.NewPlanId, RenewalAmount);
            olderId = (await second.SubscriptionRenewals.AsNoTracking()
                .Where(r => r.ClientId == world.ClientId).OrderBy(r => r.Id)
                .Select(r => r.Id).FirstAsync());
            newerId = newer.Id;
        }

        await using (var live = Context())
        {
            var refused = await Assert.ThrowsAsync<RenewalUndoException>(
                () => UndoService(live).UndoAsync(olderId, null, "موظفٌ"));
            OrdinalText.Has("ارجعِ الأحدثَ أولاً", refused.Message);
        }

        await using (var live = Context())
            await UndoService(live).UndoAsync(newerId, null, "موظفٌ", "رجوعٌ عن الثاني");

        await using (var proof = Context())
        {
            var between = await proof.Subscriptions.AsNoTracking().SingleAsync(s => s.ClientId == world.ClientId);
            Assert.Equal(firstEnd, between.EndDate);
        }

        await using (var live = Context())
            await UndoService(live).UndoAsync(olderId, null, "موظفٌ", "رجوعٌ عن الأولِ");

        await using var proof2 = Context();
        var oldest = await proof2.Subscriptions.AsNoTracking().SingleAsync(s => s.ClientId == world.ClientId);
        Assert.Equal(world.PreviousEnd, oldest.EndDate);
        Assert.Equal(2, await proof2.CashBoxTransactions.CountAsync(t => t.ReversesTransactionId != null));
    }

    /// <summary>
    /// كلُّ قبوضِ الاشتراكِ تُوسَمُ «Renewal» ومرجعُها رقمُ الاشتراكِ نفسِهِ. عكسٌ بالمرجعِ
    /// يردَّ سنةً من التحصيلِ الصحيحِ وهو يظنُّ أنَّه يردُّ نقرةً خاطئةً، فللقياسِ وجهانِ
    /// هنا: رصيدٌ نزلَ بمقدارِ تجديدٍ واحدٍ، وسطرٌ معكوسٌ واحدٌ لا كلُّ ما حملَ الاسمَ.
    /// </summary>
    [MySqlFact]
    public async Task TheCashBackIsOneTransactionNotEveryReceiptOfThatName()
    {
        var world = await SeedAsync("byid");
        await using (var setup = Context())
            await RenewAsync(setup, world, world.NewPlanId, RenewalAmount);

        int newerId, olderTrxId, newerTrxId;
        await using (var second = Context())
        {
            var (newer, _) = await RenewAsync(second, world, world.NewPlanId, RenewalAmount);
            newerId = newer.Id;
            var ids = await second.CashBoxTransactions.AsNoTracking()
                .Where(t => t.ReferenceType == "Renewal" && t.ReferenceId == newer.SubscriptionId)
                .OrderBy(t => t.Id).Select(t => t.Id).ToListAsync();
            Assert.Equal(2, ids.Count);
            olderTrxId = ids[0];
            newerTrxId = ids[1];
        }

        await using (var live = Context())
            await UndoService(live).UndoAsync(newerId, null, "موظفٌ", "نقرةٌ خاطئةٌ");

        await using var proof = Context();
        var box = await proof.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == world.BoxId);
        Assert.Equal(OpeningBalance + RenewalAmount, box.Balance);
        Assert.False(await proof.CashBoxTransactions.AnyAsync(t => t.ReversesTransactionId == olderTrxId));
        Assert.Equal(1, await proof.CashBoxTransactions.CountAsync(t => t.ReversesTransactionId == newerTrxId));
    }

    /// <summary>
    /// نقرةٌ ثانيةٌ على الزرِّ لا تردُّ المالَ مرتين: اللقطةُ صارتِ «تراجعتْ» والرفضُ
    /// مسبَّبٌ باسمِ من رجعَ ومتى، لا رسالةٌ عامةٌ تُغري بإعادةِ المحاولةِ.
    /// </summary>
    [MySqlFact]
    public async Task ASecondUndoReversesNothingAndSaysWhoWasFirst()
    {
        var world = await SeedAsync("twice");
        int renewalId;
        await using (var setup = Context())
        {
            var (snap, _) = await RenewAsync(setup, world, world.NewPlanId, RenewalAmount);
            renewalId = snap.Id;
        }

        await using (var live = Context())
            await UndoService(live).UndoAsync(renewalId, null, "سالمٌ", "تجديدٌ بالخطأِ");

        await using (var again = Context())
        {
            var refused = await Assert.ThrowsAsync<RenewalUndoException>(
                () => UndoService(again).UndoAsync(renewalId, null, "نازلٌ", "نفسُ السببِ"));
            OrdinalText.Has("تراجِعَ هذا التجديدُ سابقاً", refused.Message);
            OrdinalText.Has("سالمٌ", refused.Message);
        }

        await using var proof = Context();
        var snapshot = await proof.SubscriptionRenewals.AsNoTracking().SingleAsync(r => r.Id == renewalId);
        Assert.Equal("Undone", snapshot.Status);
        Assert.Equal(1, await proof.CashBoxTransactions.CountAsync(
            t => t.ReversesTransactionId == snapshot.CashTransactionId));
        Assert.Equal(OpeningBalance, (await proof.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == world.BoxId)).Balance);
    }

    /// <summary>
    /// اللقطةُ وصفٌ للحظةٍ لا حكمٌ أبديٍّ: تحرّكَ التاريخُ أو الباقةُ بعدَ التجديدِ — بيدٍ
    /// في شاشةِ التواريخِ أو بتجديدٍ آخرَ — فالحارسُ يصمتُ عن الكتابةِ لأنَّ الرجوعَ على
    /// وصفٍ قديمٍ كذبٌ في الدفاترِ لا تصحيحُ خطأٍ. والرفضُ يجبُ أن يتركَ كلَّ شيءٍ مكانَهُ.
    /// </summary>
    [MySqlFact]
    public async Task AHandThatMovedTheCardAfterwardsStopsTheUndo()
    {
        var world = await SeedAsync("moved");
        int renewalId, invoiceId;
        await using (var setup = Context())
        {
            var (snap, _) = await RenewAsync(setup, world, world.NewPlanId, RenewalAmount);
            renewalId = snap.Id;
            invoiceId = snap.InvoiceId!.Value;
        }

        var moved = DateTime.Now.Date.AddDays(99).AddHours(12);
        await using (var hand = Context())
        {
            var sub = await hand.Subscriptions.SingleAsync(s => s.ClientId == world.ClientId);
            sub.EndDate = moved;
            await hand.SaveChangesAsync();
        }

        await using (var live = Context())
        {
            var preview = await UndoService(live).PreviewAsync(renewalId);
            Assert.False(preview.CanUndo);
            Assert.Contains(preview.Blockers, b => OrdinalText.In("تحرّكَ تاريخُ البطاقةِ", b));

            var refused = await Assert.ThrowsAsync<RenewalUndoException>(
                () => UndoService(live).UndoAsync(renewalId, null, "موظفٌ", "لن يمرَّ"));
            OrdinalText.Has("تحرّكَ تاريخُ البطاقةِ", refused.Message);
        }

        await using var proof = Context();
        var snapshot = await proof.SubscriptionRenewals.AsNoTracking().SingleAsync(r => r.Id == renewalId);
        Assert.Equal("Applied", snapshot.Status);
        Assert.True(await proof.Invoices.AnyAsync(i => i.Id == invoiceId));
        Assert.Equal(OpeningBalance + RenewalAmount,
            (await proof.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == world.BoxId)).Balance);
        Assert.False(await proof.CashBoxTransactions.AnyAsync(t => t.ReversesTransactionId != null));
    }

    /// <summary>
    /// المعاينةُ قراءةٌ لا كتابةٌ: الشاشةُ تعرضُها لكلِّ من يفتحُ الحوارَ، فلو لمستْ سطرًا
    /// لصارَ فضولُ الموظفِ محوَ فواتيرَ. الميزانُ بعدَها كما قبلَها حرفياً.
    /// </summary>
    [MySqlFact]
    public async Task PreviewIsAReadNotAWrite()
    {
        var world = await SeedAsync("preview");
        int renewalId, invoiceId, paymentId;
        await using (var setup = Context())
        {
            var (snap, _) = await RenewAsync(setup, world, world.NewPlanId, RenewalAmount);
            renewalId = snap.Id;
            invoiceId = snap.InvoiceId!.Value;
            paymentId = snap.PaymentId!.Value;
        }

        await using (var live = Context())
        {
            var preview = await UndoService(live).PreviewAsync(renewalId);
            Assert.True(preview.CanUndo, string.Join("؛ ", preview.Blockers));
            Assert.False(preview.Applied);
            Assert.Contains(preview.Notes, n => OrdinalText.In("تُمحى فاتورةُ", n));
            Assert.Contains(preview.Notes, n => OrdinalText.In("يُردُّ", n));
        }

        await using var proof = Context();
        Assert.Equal("Applied", (await proof.SubscriptionRenewals.AsNoTracking().SingleAsync(r => r.Id == renewalId)).Status);
        Assert.True(await proof.Invoices.AnyAsync(i => i.Id == invoiceId));
        Assert.True(await proof.Payments.AnyAsync(p => p.Id == paymentId));
        Assert.Equal(OpeningBalance + RenewalAmount,
            (await proof.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == world.BoxId)).Balance);
        Assert.False(await proof.CashBoxTransactions.AnyAsync(t => t.ReversesTransactionId != null));
    }

    /// <summary>
    /// فاتورةٌ عليها دفعاتٌ غيرُ دفعَةِ هذا التجديدِ أو بنودُ بضاعةٍ ليستْ سندَ تجديدٍ
    /// صافيًا، ومحوُها يمحُو مالَ غيرِهِ. الحاجزُ يتركُ المستندَ كاملًا ويقولُ سببًا
    /// يُقرأُ في الشاشةِ بدلَ أن يُصلحَ نصفًا.
    /// </summary>
    [MySqlFact]
    public async Task ADocumentThatIsNotAPureRenewalReceiptSurvivesTheUndo()
    {
        var crowded = await SeedAsync("crowded");
        int crowdedId;
        await using (var setup = Context())
        {
            var (snap, _) = await RenewAsync(setup, crowded, crowded.NewPlanId, RenewalAmount);
            crowdedId = snap.Id;

            // الفهرسُ الفريدُ على InvoiceId يُبنى في الإنتاجِ فقط حين لا يحملُ الدفترُ
            // تكراراً قديماً (DatabaseUpgrader)؛ قاعدةٌ ورثت دفاترَ قديمةً تبقى بلا الفهرس،
            // وهذه الحالةُ بالضبطِ ما يحرسُهُ التراجع: فاتورةٌ عليها مالُ غيرِها. نُسقطُهُ
            // في قاعدةِ الاختبارِ لنحاكيها — بعد فهرسٍ بديلٍ لأنَّ المفتاحَ الأجنبيَّ
            // يحتاجُ عمودَه مفهرساً.
            await ExecuteAsync("ALTER TABLE `Payments` ADD INDEX `IX_Payments_InvoiceId_fk` (`InvoiceId`)");
            await ExecuteAsync("ALTER TABLE `Payments` DROP INDEX `IX_Payments_InvoiceId`");

            setup.Payments.Add(new Payment
            {
                ClientId = crowded.ClientId,
                InvoiceId = snap.InvoiceId,
                Amount = 1_000m,
                Date = DateTime.Now,
                PaymentMethod = "Cash",
                Status = "Completed",
                Notes = "دفعَةٌ من الحسابِ القديمِ"
            });
            await setup.SaveChangesAsync();
        }

        await using (var live = Context())
        {
            var refused = await Assert.ThrowsAsync<RenewalUndoException>(
                () => UndoService(live).UndoAsync(crowdedId, null, "موظفٌ", "لن يمرَّ"));
            OrdinalText.Has("دفعاتٌ غيرُ دفعَتِهِ", refused.Message);
        }

        await using (var crowdedProof = Context())
        {
            Assert.Equal("Applied",
                (await crowdedProof.SubscriptionRenewals.AsNoTracking().SingleAsync(r => r.Id == crowdedId)).Status);
            Assert.Equal(2, await crowdedProof.Payments.CountAsync(p => p.ClientId == crowded.ClientId));
        }

        var lined = await SeedAsync("lined");
        int linedId, linedInvoiceId;
        await using (var setup = Context())
        {
            var (snap, _) = await RenewAsync(setup, lined, lined.NewPlanId, RenewalAmount);
            linedId = snap.Id;
            linedInvoiceId = snap.InvoiceId!.Value;
            var product = new Product { Code = $"SKU-{Guid.NewGuid():N}"[..12], Name = "مادةٌ للامتحانِ", Quantity = 1 };
            setup.Products.Add(product);
            await setup.SaveChangesAsync();
            setup.InvoiceItems.Add(new InvoiceItem
            {
                InvoiceId = linedInvoiceId,
                ProductId = product.Id,
                Quantity = 1,
                Price = 1_000m
            });
            await setup.SaveChangesAsync();
        }

        await using (var live = Context())
        {
            var refused = await Assert.ThrowsAsync<RenewalUndoException>(
                () => UndoService(live).UndoAsync(linedId, null, "موظفٌ", "لن يمرَّ"));
            OrdinalText.Has("فيها بنودٌ", refused.Message);
        }

        await using var linedProof = Context();
        Assert.True(await linedProof.Invoices.AnyAsync(i => i.Id == linedInvoiceId));
        Assert.Equal(OpeningBalance + RenewalAmount,
            (await linedProof.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == lined.BoxId)).Balance);
    }

    /// <summary>
    /// رسالةُ التفعيلِ المعلّقةُ تحملُ التاريخَ الذي مُحِيَ: تركُها «Pending» يَعِدُ صاحبَ
    /// البيتِ بوقتٍ لم يعدْ موجودًا، وتجاوزُ رسالةِ انتهاءٍ لا علاقةَ لها بالتجديدِ حذفٌ
    /// لعملِ غيرِهِ. الحارسُ يتجاوزُ التفعيلَ المعلّقَ بعدَ لحظةِ التجديدِ وحدَهُ.
    /// </summary>
    [MySqlFact]
    public async Task ThePendingActivationMessageIsSkippedButItsNeighbourIsNot()
    {
        var world = await SeedAsync("outbox");
        int renewalId, subscriptionId;
        DateTime renewedAt;
        await using (var setup = Context())
        {
            var (snap, _) = await RenewAsync(setup, world, world.NewPlanId, RenewalAmount);
            renewalId = snap.Id;
            subscriptionId = snap.SubscriptionId;
            renewedAt = snap.CreatedAt;
            var older = new OutboxMessage
            {
                Kind = MessagingService.KindActivation,
                ClientId = world.ClientId,
                SubscriptionId = subscriptionId,
                Body = "تفعيلٌ سابقٌ أُرسلَ أو لم يُرسلْ",
                Status = "Pending",
                CreatedAt = renewedAt.AddHours(-3)
            };
            var expiry = new OutboxMessage
            {
                Kind = "Expiry",
                ClientId = world.ClientId,
                SubscriptionId = subscriptionId,
                Body = "تنبيهٌ بالانتهاءِ",
                Status = "Pending",
                CreatedAt = renewedAt.AddMinutes(1)
            };
            // رسالةُ هذا التجديدِ نفسِهِ تُصطفُّ في الصندوقِ بعدَ اللقطةِ، وهي التي
            // تعدُ بتاريخٍ محوِي — فيجبُ أن تُتجاوزَ وحدَها.
            var fromRenewal = new OutboxMessage
            {
                Kind = MessagingService.KindActivation,
                ClientId = world.ClientId,
                SubscriptionId = subscriptionId,
                Body = "تفعيلُ هذا التجديدِ",
                Status = "Pending",
                CreatedAt = renewedAt.AddMinutes(2)
            };
            setup.OutboxMessages.AddRange(older, expiry, fromRenewal);
            await setup.SaveChangesAsync();
        }

        await using (var live = Context())
            await UndoService(live).UndoAsync(renewalId, null, "موظفٌ", "تجاوزٌ في التاريخِ");

        await using var proof = Context();
        var activationNow = await proof.OutboxMessages.AsNoTracking()
            .Where(m => m.SubscriptionId == subscriptionId && m.Kind == MessagingService.KindActivation)
            .OrderBy(m => m.CreatedAt).ToListAsync();
        Assert.Equal(MessagingService.StatusSkipped, activationNow[^1].Status);
        OrdinalText.Has("تراجِعَ التجديدُ", activationNow[^1].Error);
        Assert.Equal("Pending", activationNow[0].Status);

        var expiryNow = await proof.OutboxMessages.AsNoTracking()
            .SingleAsync(m => m.SubscriptionId == subscriptionId && m.Kind == "Expiry");
        Assert.Equal("Pending", expiryNow.Status);
    }

    /// <summary>
    /// حالةُ العميلِ ترجعُ إن لم يلمسْها أحدٌ بعدَ التجديدِ: كتابةُ «الموقوفِ» على عميلٍ
    /// أوقفَهُ اليومَ سببٌ آخرُ تمحو اللوحةُ بها قرارَ صاحبِ القرارِ. الشرطُ في المقارنةِ
    /// لا في النيةِ، لأنَّ اللقطةَ لا تعرفُ ما جرى بعدَها.
    /// </summary>
    [MySqlFact]
    public async Task TheClientCardIsRestoredOnlyIfNobodyElseTouchedIt()
    {
        var world = await SeedAsync("card", clientStatus: "Suspended");
        await using (var setup = Context())
        {
            await RenewAsync(setup, world, world.NewPlanId, RenewalAmount);
            var client = await setup.Clients.SingleAsync(c => c.Id == world.ClientId);
            client.Status = "Active";
            await setup.SaveChangesAsync();
        }

        int firstRenewalId;
        await using (var scan = Context())
            firstRenewalId = (await scan.SubscriptionRenewals.AsNoTracking()
                .Where(r => r.ClientId == world.ClientId).OrderByDescending(r => r.Id)
                .Select(r => r.Id).FirstAsync());

        await using (var live = Context())
            await UndoService(live).UndoAsync(firstRenewalId, null, "موظفٌ", "رجوعٌ");

        await using (var proof = Context())
            Assert.Equal("Suspended", (await proof.Clients.AsNoTracking().SingleAsync(c => c.Id == world.ClientId)).Status);

        var other = await SeedAsync("cardheld", clientStatus: "Suspended");
        await using (var setup = Context())
        {
            await RenewAsync(setup, other, other.NewPlanId, RenewalAmount);
            var client = await setup.Clients.SingleAsync(c => c.Id == other.ClientId);
            client.Status = "Suspended";
            await setup.SaveChangesAsync();
        }

        int secondRenewalId;
        await using (var scan = Context())
            secondRenewalId = (await scan.SubscriptionRenewals.AsNoTracking()
                .Where(r => r.ClientId == other.ClientId).OrderByDescending(r => r.Id)
                .Select(r => r.Id).FirstAsync());

        await using (var hand = Context())
        {
            var client = await hand.Clients.SingleAsync(c => c.Id == other.ClientId);
            client.Status = "Blocked";
            await hand.SaveChangesAsync();
        }

        await using (var live = Context())
            await UndoService(live).UndoAsync(secondRenewalId, null, "موظفٌ", "رجوعٌ ثانٍ");

        await using var proof2 = Context();
        Assert.Equal("Blocked", (await proof2.Clients.AsNoTracking().SingleAsync(c => c.Id == other.ClientId)).Status);
    }

    /// <summary>
    /// من يراجعُ مالَ غيرِهِ؟ الحارسُ في المتحكمِ على صاحبِ اللقطةِ لا على رقمِها، والرقمُ
    /// وحدهُ بابٌ مُشرَعٌ: مجردُ معرفةِ معرّفِ التجديدِ لا تجعلُ المركزَ مسؤولًا عن فاتورتِهِ.
    /// </summary>
    [Fact]
    public void TheUndoIsGuardedByTheOwnerOfTheSnapshotNotItsNumber()
    {
        var controller = Path.Combine(RepositoryRoot(), "Controllers", "ClientsController.cs");
        var source = File.ReadAllText(controller);
        // النافذةُ مقيَسةٌ لا مُخمَّنةٌ: جسمُ المنفذِ 4057 حرفاً بعدَ أن حملَ حارسَ العهدةِ
        // وشاهدَ السعرِ (كانَ 3.9 ألفاً قبلَ الجولةِ الخامسةِ)، فثمانيةُ آلافٍ تُغطي Methodَ
        // كلَّهُ وتُبقي القفلَ على «\n        }» — أيُّ منفذٍ آخرَ بعدَهُ لا يدخلُ النطاقُ.
        var undo = Regex.Match(source,
            @"\[HttpPost\(""[^""]*undo""\)\][\s\S]{0,8000}?\n        \}");
        Assert.True(undo.Success, "لم يُعثرْ على نقطةِ الرجوعِ في متحكمِ العملاءِ.");
        Assert.Contains("ScopedClientAsync(preview.ClientId)", undo.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("ScopedClientAsync(renewalId", undo.Value, StringComparison.Ordinal);
    }

    // ==================== الحواجزُ من النصِّ المكتوبِ ====================

    /// <summary>
    /// عكسُ المالِ بالمعرّفِ لا بالمرجعِ، والقفلُ بالصفِّ لا بالقراءةِ: هاتانِ جملتانِ في
    /// الشيفرةِ لا في التعليقِ. استدعاءٌ واحدٌ لـ «ReverseSettlement» بالمرجعِ يحوّلُ
    /// الرجوعَ عن خطأٍ إلى محوِ سنةٍ من القبضِ، فلا يقيسُ ذلكَ اختبارٌ على قاعدةٍ واحدةٍ
    /// بقدرَ ما يمنعُهُ سؤالٌ عن النصِّ قبلَ أن يصلَ إلى الإنتاجِ.
    /// </summary>
    [Fact]
    public void TheCashReversalIsKeyedByTransactionIdAndTheRowIsLocked()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "Services", "SubscriptionRenewalService.cs"));

        Assert.DoesNotContain("ReverseSettlementAsync", source, StringComparison.Ordinal);
        Assert.Contains("ReverseTransactionAsync(", source, StringComparison.Ordinal);
        Assert.Contains("LIMIT 1 FOR UPDATE", source, StringComparison.Ordinal);
        Assert.Contains("ReversesTransactionId", source, StringComparison.Ordinal);

        // الرجوعُ لا يؤلّفُ لحظةَ قطعٍ جديدةٍ: ساعةُ الظهرِ لصاحبِها الواحدِ.
        Assert.True(Regex.IsMatch(source, @"sub\.EndDate\s*=\s*snap\.OldEndDate", RegexOptions.Multiline),
            "التاريخُ يرجعُ من اللقطةِ لا من الحسابِ، فأيُّ اشتقاقٍ جديدٍ يبدّلُ ساعةَ القطعِ.");
    }

    /// <summary>
    /// جدولُ اللقطةِ بطولٍ مكتوبٍ لكلِّ نصٍّ: الفهرسُ على عمودٍ كبيرٍ بلا طولٍ يُفشلُ
    /// الترقيةَ على قاعدةٍ حيّةٍ (#291)، والمفاتيحُ الأجنبيةُ غائبةٌ عمدًا حتى لا يمنعَ
    /// شاهدٌ قديمٌ حذفَ فاتورةٍ ولا يمحُوَ حذفُها الشاهدَ بصمتٍ.
    /// </summary>
    [Fact]
    public void TheSnapshotTableIsBoundedIndexedAndUnchained()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "Data", "DatabaseUpgrader.cs"));
        var table = Regex.Match(source,
            @"CREATE TABLE SubscriptionRenewals \([\s\S]*?\)\s*ENGINE=InnoDB");
        Assert.True(table.Success, "لم يُعثرْ على إنشاءِ جدولِ لقطاتِ التجديدِ في المرقّي.");
        var body = table.Value;

        Assert.False(Regex.IsMatch(body, @"\b(LONGTEXT|BLOB|TEXT)\b"),
            "عمودٌ كبيرٌ بلا طولٍ في جدولٍ مفهرسٍ يعني ترقيةً تفشلُ صامتةً.");
        foreach (Match column in Regex.Matches(body, @"(\w+)\s+VARCHAR(?!\()", RegexOptions.IgnoreCase))
            Assert.Fail($"العمودُ {column.Groups[1].Value} بلا طولٍ: الفهرسُ عليهِ يُرفضُ في MySQL.");

        foreach (var column in new[] { "SubscriptionId", "ClientId", "Status" })
            Assert.Contains($"KEY IX_SubscriptionRenewals_{column}", body, StringComparison.Ordinal);

        Assert.DoesNotContain("FOREIGN KEY", body, StringComparison.Ordinal);
        Assert.Contains("UndoNotes VARCHAR(600)", body, StringComparison.Ordinal);
        Assert.Contains("Status VARCHAR(16) NOT NULL", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// زرٌّ في الشاشةِ بلا صلاحيةٍ في الكتالوجِ يعني شاشةً تُعرضُ ولا تعملُ، وصلاحيةٌ
    /// مُمنوحةٌ لغيرِ Admin في قائمةِ الأدوارِ تعني أنَّ رجوعَ الفواتيرِ صارَ عادةً يوميةً.
    /// المسارانِ والكتالوجُ والواجهةُ طرفٌ واحدٌ: السؤالُ على النصِّ لا على الانطباعِ.
    /// </summary>
    [Fact]
    public void BothRoutesAndThePermissionExistAndTheUndoIsNotGrantedByDefault()
    {
        var root = RepositoryRoot();
        var controller = File.ReadAllText(Path.Combine(root, "Controllers", "ClientsController.cs"));
        Assert.Contains("[HttpGet(\"{id:int}/renewals\")]", controller, StringComparison.Ordinal);
        Assert.Contains("[HttpPost(\"renewals/{renewalId:int}/undo\")]", controller, StringComparison.Ordinal);
        Assert.Contains("[HasPermission(\"clients.renew.undo\")]", controller, StringComparison.Ordinal);

        var catalog = File.ReadAllText(Path.Combine(root, "PermissionSeed.cs"));
        Assert.Contains("P(\"clients.renew.undo\"", catalog, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(catalog, "clients\\.renew\\.undo"));

        Assert.Contains("services.AddScoped<SubscriptionRenewalService>();",
            File.ReadAllText(Path.Combine(root, "Startup.cs")), StringComparison.Ordinal);
    }

    /// <summary>
    /// حوارٌ لا يُسمِعُ فشلَهُ شاشةٌ تُغلقُ على لا شيءِ (#237)، وسببٌ غيرُ مطلوبٍ زرٌّ
    /// يمحو فاتورةً بلا شاهدٍ، ورقمٌ في الواجهةِ لا وجهةَ لهُ في الخادمِ طلبٌ ميتٌ.
    /// </summary>
    [Fact]
    public void TheUndoDialogIsWiredGuardedAndLoud()
    {
        var root = RepositoryRoot();
        var dialog = Path.Combine(root, "frontend", "src", "components", "UndoRenewalDialog.tsx");
        Assert.True(File.Exists(dialog), "لا حوارَ تراجعٍ في الشاشةِ: الزرُّ بلا وجهٍ يقرأُ اللقطاتَ.");
        var source = File.ReadAllText(dialog);

        Assert.Contains("/renewals", source, StringComparison.Ordinal);
        Assert.Contains("/undo", source, StringComparison.Ordinal);
        Assert.Contains("InlineError", source, StringComparison.Ordinal);
        Assert.Contains("apply: true", source, StringComparison.Ordinal);
        Assert.Contains("reason.trim()", source, StringComparison.Ordinal);

        foreach (var page in new[] { "Clients.tsx", "Subscriber360.tsx" })
        {
            var text = File.ReadAllText(Path.Combine(root, "frontend", "src", "pages", page));
            Assert.Contains("clients.renew.undo", text, StringComparison.Ordinal);
            Assert.Contains("UndoRenewalDialog", text, StringComparison.Ordinal);
        }
    }

    // ==================== الأدواتُ ====================

    private AppDbContext Context() => new(_options!, _secrets!);

    /// <summary>
    /// بلا هويّةِ موظفٍ في التوكنِ يبقى محورُ الفاعلِ واسعاً: المُختبَرُ هنا اللقطةُ
    /// والرجوعُ، لا مَن فعّلَ البطاقةَ.
    /// </summary>
    private SubscriptionService Subscriptions(AppDbContext context)
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var branches = new BranchScopeService(context, cache, new HttpContextAccessor());
        return new SubscriptionService(context, new ActorScopeService(branches, new PermissionService(context, cache)));
    }

    private SubscriptionRenewalService UndoService(AppDbContext context)
    {
        var accessor = new HttpContextAccessor();
        var caches = new MemoryCache(new MemoryCacheOptions());
        var branches = new BranchScopeService(context, caches, accessor);
        var audit = new AuditService(context, accessor, NullLogger<AuditService>.Instance);
        var cashBoxes = new CashBoxService(context, new AccountingService(context), branches,
            NullLogger<CashBoxService>.Instance, audit);
        var radius = new RadiusService(_configuration, NullLogger<RadiusService>.Instance);
        var mikroTik = new MikroTikService(_configuration, NullLogger<MikroTikService>.Instance, context,
            new MemoryCache(new MemoryCacheOptions()),
            new RouterCircuitBreaker(_configuration, NullLogger<RouterCircuitBreaker>.Instance));
        var provisioning = new SubscriptionProvisioningService(radius, mikroTik,
            NullLogger<SubscriptionProvisioningService>.Instance);
        return new SubscriptionRenewalService(context, cashBoxes, provisioning, audit,
            new ActorScopeService(branches, new PermissionService(context, caches)),
            NullLogger<SubscriptionRenewalService>.Instance);
    }

    private sealed class World
    {
        public int ClientId;
        public int OldPlanId;
        public int NewPlanId;
        public int BoxId;
        public int RevenueAccountId;
        public string Username = "";
        public DateTime PreviousEnd;
        public DateTime PreviousRenewedAt;
        public DateTime PreviousQuotaCutAt;
        public DateTime PreviousQuotaCheckedAt;
        public decimal OldPaidAmount;
    }

    /// <summary>
    /// حسابا النقدِ والإيرادِ ثوابتُ الدفترِ لا وقائعُ الاختبارِ: اختبارٌ يبني مشتركَيْنِ
    /// في قاعدةٍ واحدةٍ يصادمُ نفسَهُ على فهرسِ Code الفريدِ، فيقرأُ الموجودَ قبلَ أن يكتبَ.
    /// </summary>
    private async Task<Account> EnsureAccountAsync(string code, string name, string type)
    {
        await using var context = Context();
        var existing = await context.Accounts.FirstOrDefaultAsync(a => a.Code == code);
        if (existing != null) return existing;
        var account = new Account { Code = code, Name = name, Type = type, IsActive = true, IsPostable = true };
        context.Accounts.Add(account);
        await context.SaveChangesAsync();
        return account;
    }

    /// <summary>
    /// مشتركٌ بباقتينِ وصندوقٌ بحسابيهِ وبطاقةٌ بتاريخٍ سابقٍ ودورةِ حصةٍ نصفِ ممتلئةٍ:
    /// اللقطةُ تلتقطُ كلَّ ذلكَ، والرجوعُ يردُّهُ. «Suspended» حالةُ العميلِ الافتراضيةُ
    /// لتُرىَ يدُ التراجعِ على البطاقةِ لا على الاشتراكِ وحدَهُ.
    /// </summary>
    private async Task<World> SeedAsync(string tag, int endedInDays = 10, string clientStatus = "Active")
    {
        await using var context = Context();
        var username = $"{tag}-{Guid.NewGuid():N}"[..18] + "@sham.net";
        var previousEnd = DateTime.Now.Date.AddDays(endedInDays).AddHours(12);
        var previousRenewedAt = DateTime.Now.Date.AddDays(endedInDays - 30).AddHours(9);

        var oldPlan = new Plan
        {
            Name = "باقةُ ما قبلَ الخطأِ",
            Speed = "10M",
            Price = 100_000m,
            DurationDays = 30,
            IsActive = true
        };
        var newPlan = new Plan
        {
            Name = "باقةُ الخطأِ",
            Speed = "20M",
            Price = RenewalAmount,
            DurationDays = 30,
            IsActive = true
        };
        var cashAccount = await EnsureAccountAsync("1101", "الصندوقُ الرئيسي", "Asset");
        var revenueAccount = await EnsureAccountAsync("4103", "إيراداتُ اشتراكاتِ الإنترنتِ", "Revenue");
        context.Plans.AddRange(oldPlan, newPlan);
        await context.SaveChangesAsync();

        var box = new CashBox
        {
            Code = $"RC-{tag}",
            Name = "صندوقُ التحصيلِ",
            AccountId = cashAccount.Id,
            Currency = "SYP",
            Balance = OpeningBalance,
            IsActive = true
        };
        context.CashBoxes.Add(box);

        var client = new Client
        {
            Username = username,
            FullName = "مشترَكُ الرجوعِ",
            Phone = "0900000002",
            Status = clientStatus,
            PaymentStatus = "Pending"
        };
        context.Clients.Add(client);
        await context.SaveChangesAsync();

        var subscription = new Subscription
        {
            ClientId = client.Id,
            PlanId = oldPlan.Id,
            StartDate = previousRenewedAt,
            EndDate = previousEnd,
            IsActive = true,
            Status = "Active",
            PaidAmount = oldPlan.Price,
            RenewedAt = previousRenewedAt,
            QuotaUsedBytes = 12345L,
            QuotaCutAt = previousEnd.AddDays(-3),
            QuotaCheckedAt = previousEnd.AddDays(-1)
        };
        context.Subscriptions.Add(subscription);
        await context.SaveChangesAsync();

        return new World
        {
            ClientId = client.Id,
            OldPlanId = oldPlan.Id,
            NewPlanId = newPlan.Id,
            BoxId = box.Id,
            RevenueAccountId = revenueAccount.Id,
            Username = username,
            PreviousEnd = previousEnd,
            PreviousRenewedAt = previousRenewedAt,
            PreviousQuotaCutAt = subscription.QuotaCutAt!.Value,
            PreviousQuotaCheckedAt = subscription.QuotaCheckedAt!.Value,
            OldPaidAmount = subscription.PaidAmount
        };
    }

    /// <summary>
    /// التجديدُ كما يكتبُهُ المتحكمُ لا كما يختصرُهُ الاختبارُ: اللقطةُ ثم الفاتورةُ ثم
    /// القبضُ في الصندوقِ ثم الأرقامُ الثلاثةُ في اللقطةِ. بلا هذهِ الأرقامِ لا شيءَ
    /// يُمحى — الرجوعُ عن تجديدٍ لا لقطةَ لهُ تخمينٌ.
    /// </summary>
    private async Task<(SubscriptionRenewal Snapshot, Subscription Sub)> RenewAsync(
        AppDbContext context, World world, int planId, decimal amount)
    {
        var (sub, snap) = await Subscriptions(context).RenewWithSnapshotAsync(world.ClientId, planId);
        Assert.NotNull(snap);

        var invoice = new Invoice
        {
            InvoiceNumber = $"INV-RNW-{Guid.NewGuid():N}"[..20],
            ClientId = world.ClientId,
            SubscriptionId = sub.Id,
            SubTotal = amount,
            Total = amount,
            Date = DateTime.Now,
            DueDate = DateTime.Now,
            IsPaid = true,
            PaidAt = DateTime.Now,
            Status = "Paid",
            Notes = "سندُ تجديدِ اشتراكٍ"
        };
        context.Invoices.Add(invoice);
        await context.SaveChangesAsync();

        var cashBoxes = new CashBoxService(context, new AccountingService(context),
            new BranchScopeService(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor()),
            NullLogger<CashBoxService>.Instance,
            new AuditService(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance));
        var movement = await cashBoxes.PostReference(world.BoxId, "In", amount, world.RevenueAccountId,
            "Renewal", sub.Id, "قبضُ تجديدِ اشتراكٍ", null);

        var payment = new Payment
        {
            ClientId = world.ClientId,
            SubscriptionId = sub.Id,
            InvoiceId = invoice.Id,
            Amount = amount,
            Date = DateTime.Now,
            PaymentMethod = "Cash",
            Status = "Completed",
            CashBoxId = world.BoxId,
            Notes = "دفعَةُ تجديدٍ نقدًا"
        };
        context.Payments.Add(payment);
        await context.SaveChangesAsync();
        snap!.InvoiceId = invoice.Id;
        snap.PaymentId = payment.Id;
        snap.CashTransactionId = movement.Id;
        snap.CashBoxId = world.BoxId;
        snap.Amount = movement.Amount;
        snap.Currency = movement.Currency;
        snap.PerformedBy = "موظفُ التجديدِ";
        await context.SaveChangesAsync();

        return (snap, sub);
    }

    private async Task SeedRadcheckAsync(string username, string attribute, string op, string value)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using (var clear = new MySqlCommand(
            "DELETE FROM radcheck WHERE username=@u AND attribute=@a", connection))
        {
            clear.Parameters.AddWithValue("@u", username);
            clear.Parameters.AddWithValue("@a", attribute);
            await clear.ExecuteNonQueryAsync();
        }
        await using var insert = new MySqlCommand(
            "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,@a,@o,@v)", connection);
        insert.Parameters.AddWithValue("@u", username);
        insert.Parameters.AddWithValue("@a", attribute);
        insert.Parameters.AddWithValue("@o", op);
        insert.Parameters.AddWithValue("@v", value);
        await insert.ExecuteNonQueryAsync();
    }

    private async Task<string?> ReadRadcheckAsync(string username, string attribute)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "SELECT value FROM radcheck WHERE username=@u AND attribute=@a ORDER BY id DESC LIMIT 1", connection);
        command.Parameters.AddWithValue("@u", username);
        command.Parameters.AddWithValue("@a", attribute);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, sql);
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: الرجوعُ عن تجديدٍ قياسٌ على دفاترَ لا على ذاكرةٍ.";
        }
    }
}
