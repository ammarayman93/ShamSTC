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
/// سندُ تفريغ العهدة من مرحلتين على قاعدةٍ حقيقية: الطلبُ لا يحرّك ليرة، والاعتمادُ
/// يفرّغ الكتابيَّ ويستلم المعدودَ ويقيّد العجزَ ذمةً أو الزيادةَ إيراداً بقيدٍ داخل
/// المعاملة نفسها، والسلفةُ حركةٌ واردةٌ صريحةٌ مقابل حساب ذمم الموظفين.
/// </summary>
public sealed class CustodyHandoverTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public CustodyHandoverTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_handover_{Guid.NewGuid():N}";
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

        await using var context = new AppDbContext(_options!, _secrets!);
        await context.Database.EnsureCreatedAsync();
        // التراجعُ عن سندٍ يسألُ القرصَ لا العلمَ الناقِلَ، فهو يحتاجُ الكتالوجَ: الوكالةُ
        // رمزٌ «cashboxes.custody.override» تسمّيهِ شاشةُ الأدوارِ، ومن لا سطرَ لهُ يُردُّ.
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

    [MySqlFact]
    public async Task Handover_TwoStages_RequestThenApproveMovesBookAmountAndPostsOneBalancedEntry()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var accountant = await SeedUserAsync("accountant", branch);
        var other = await SeedUserAsync("colleague", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 40m, owner, branch);
        await SeedLedgerAccountsAsync();

        var pending = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody, Notes = "تفريغ نهاية اليوم" },
            owner, actorIsSupervisor: false);

        Assert.Equal("Pending", pending.Status);
        Assert.Equal("Custodian", pending.Kind);
        Assert.Equal(0m, pending.Amount);
        Assert.Equal(40m, pending.BalanceBefore);
        Assert.Null(pending.CountedAmount);
        Assert.Null(pending.ApprovedByUserId);
        Assert.Equal(40m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));

        // الحاملُ نفسُه لا يعتمد استلامَ عهدته: الاعتمادُ قرارُ المحاسب أو الإدارة.
        var refused = await Assert.ThrowsAsync<Exception>(() => Settle().ApproveHandoverAsync(
            pending.Id, new ApproveHandoverDto { CountedAmount = 40m }, owner, actorIsSupervisor: false));
        Assert.Contains("المحاسب أو الإدارة", refused.Message);
        Assert.Equal(40m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));

        var approved = await Settle().ApproveHandoverAsync(
            pending.Id, new ApproveHandoverDto { CountedAmount = 40m, Method = "Cash", Notes = "عُدّت كاملة" },
            accountant, actorIsSupervisor: true);

        Assert.Equal("Settled", approved.Status);
        Assert.Equal("Custodian", approved.Kind);
        Assert.Equal(40m, approved.Amount);
        Assert.Equal(40m, approved.CountedAmount);
        Assert.Equal(0m, approved.ShortageAmount);
        Assert.Equal(0m, approved.SurplusAmount);
        Assert.Equal(40m, approved.BalanceBefore);
        Assert.Equal(0m, approved.BalanceAfter);
        Assert.Equal(accountant, approved.ApprovedByUserId);
        Assert.NotNull(approved.ApprovedAt);
        Assert.Equal("accountant", approved.ApprovedByName);
        Assert.Equal(0m, await BalanceAsync(custody));
        Assert.Equal(140m, await BalanceAsync(main));

        await using var db = NewContext();
        var pair = await db.CashBoxTransactions.AsNoTracking()
            .Where(t => t.ReferenceType == "Settlement" && t.ReferenceId == approved.Id)
            .ToListAsync();
        Assert.Equal(2, pair.Count);
        Assert.Contains(pair, t => t.CashBoxId == custody && t.Direction == "Out" && t.Amount == 40m);
        Assert.Contains(pair, t => t.CashBoxId == main && t.Direction == "In" && t.Amount == 40m);

        var entry = await JournalAsync($"AUTO-STL-{approved.Id}");
        Assert.Equal(40m, Debit(entry, "1101"));
        Assert.Equal(40m, Credit(entry, "1101"));
        Assert.Equal(0m, Debit(entry, "1402"));
        Assert.Equal(0m, Credit(entry, "4202"));

        // التصفيةُ المباشرةُ لا تزالُ ترفضُ عهدةَ الزميل، ومشرفاً كان أو لم يكن لا تتجاوز المرحلتين.
        var foreign = await SeedBoxAsync("CUST-OTHER-SYP", "SYP", 10m, other, branch);
        var notOwn = await Assert.ThrowsAsync<Exception>(() => Settle().SettleAsync(
            new SettleDto { FromCashBoxId = foreign, Full = true, Method = "Cash" },
            owner, actorIsSupervisor: false));
        Assert.Contains("عهدَةُ موظّفٍ آخر", notOwn.Message);

        var twoStagesOnly = await Assert.ThrowsAsync<Exception>(() => Settle().SettleAsync(
            new SettleDto { FromCashBoxId = foreign, Full = true, Method = "Cash" },
            accountant, actorIsSupervisor: true));
        Assert.Contains("مرحلتين", twoStagesOnly.Message);
        Assert.Equal(10m, await BalanceAsync(foreign));
    }

    [MySqlFact]
    public async Task Handover_Shortage_RecordsReceivableOnEmployeeAndClearsCustody()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var accountant = await SeedUserAsync("accountant", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 100m, owner, branch);
        await SeedLedgerAccountsAsync();

        var pending = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody }, owner, actorIsSupervisor: false);
        var approved = await Settle().ApproveHandoverAsync(
            pending.Id, new ApproveHandoverDto { CountedAmount = 90m, Method = "Cash", Notes = "نقص عشرة" },
            accountant, actorIsSupervisor: true);

        Assert.Equal("Settled", approved.Status);
        Assert.Equal(90m, approved.Amount);
        Assert.Equal(90m, approved.CountedAmount);
        Assert.Equal(10m, approved.ShortageAmount);
        Assert.Equal(0m, approved.SurplusAmount);
        Assert.Equal(0m, await BalanceAsync(custody));
        Assert.Equal(190m, await BalanceAsync(main));

        var entry = await JournalAsync($"AUTO-STL-{approved.Id}");
        Assert.Equal(90m, Debit(entry, "1101"));
        Assert.Equal(10m, Debit(entry, "1402"));
        Assert.Equal(100m, Credit(entry, "1101"));
        Assert.Equal(0m, Credit(entry, "4202"));
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
        Assert.Equal(10m, await AccountBalanceAsync("1402"));
    }

    [MySqlFact]
    public async Task Handover_Surplus_RecordsSurplusRevenueAndAddsCountedToMain()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var accountant = await SeedUserAsync("accountant", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 100m, owner, branch);
        await SeedLedgerAccountsAsync();

        var pending = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody }, owner, actorIsSupervisor: false);
        var approved = await Settle().ApproveHandoverAsync(
            pending.Id, new ApproveHandoverDto { CountedAmount = 110m, Method = "Cash", Notes = "زيادة عشرة" },
            accountant, actorIsSupervisor: true);

        Assert.Equal("Settled", approved.Status);
        Assert.Equal(110m, approved.Amount);
        Assert.Equal(110m, approved.CountedAmount);
        Assert.Equal(0m, approved.ShortageAmount);
        Assert.Equal(10m, approved.SurplusAmount);
        Assert.Equal(0m, await BalanceAsync(custody));
        Assert.Equal(210m, await BalanceAsync(main));

        var entry = await JournalAsync($"AUTO-STL-{approved.Id}");
        Assert.Equal(110m, Debit(entry, "1101"));
        Assert.Equal(100m, Credit(entry, "1101"));
        Assert.Equal(10m, Credit(entry, "4202"));
        Assert.Equal(0m, Debit(entry, "1402"));
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
        Assert.Equal(10m, await AccountBalanceAsync("4202"));
    }

    [MySqlFact]
    public async Task Handover_RejectDuplicateAndNonSupervisorAreRefusedWithoutMovingMoney()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var accountant = await SeedUserAsync("accountant", branch);
        var other = await SeedUserAsync("colleague", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 40m, owner, branch);
        await SeedLedgerAccountsAsync();

        // طلبُ تفريغٍ لعهدة زميلٍ يُرفض قبل أن يُنشَأ السند.
        var stranger = await Assert.ThrowsAsync<Exception>(() => Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody }, other, actorIsSupervisor: false));
        Assert.Contains("عهدَةُ موظّفٍ آخر", stranger.Message);

        var pending = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody, Notes = "الطلب الأول" },
            owner, actorIsSupervisor: false);

        var duplicate = await Assert.ThrowsAsync<Exception>(() => Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody }, owner, actorIsSupervisor: false));
        Assert.Contains("معلّقٌ بالفعل", duplicate.Message);

        var notUndoable = await Assert.ThrowsAsync<Exception>(() => Settle().UndoAsync(
            pending.Id, "محاولة تراجع", accountant, "accountant"));
        Assert.Contains("المعلّق", notUndoable.Message);

        var notRejectable = await Assert.ThrowsAsync<Exception>(() => Settle().RejectHandoverAsync(
            pending.Id, "غير مصرّح", owner, "holder", actorIsSupervisor: false));
        Assert.Contains("المحاسب أو الإدارة", notRejectable.Message);

        var rejected = await Settle().RejectHandoverAsync(
            pending.Id, "الفرق غير مفسّر", accountant, "accountant", actorIsSupervisor: true);
        Assert.Equal("Rejected", rejected.Status);
        Assert.Null(rejected.ApprovedByUserId);
        Assert.Contains("الفرق غير مفسّر", rejected.Notes);
        Assert.Equal(40m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));

        var approveRejected = await Assert.ThrowsAsync<Exception>(() => Settle().ApproveHandoverAsync(
            pending.Id, new ApproveHandoverDto { CountedAmount = 40m }, accountant, actorIsSupervisor: true));
        Assert.Contains("مرفوض", approveRejected.Message);

        var rejectAgain = await Assert.ThrowsAsync<Exception>(() => Settle().RejectHandoverAsync(
            pending.Id, "رفض ثانٍ", accountant, "accountant", actorIsSupervisor: true));
        Assert.Contains("معلّق", rejectAgain.Message);

        // بعد الرفض يجوز للحمّال أن يطلب سنداً جديداً، ويبقى السند المرفوض شاهداً.
        var fresh = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody, Notes = "الطلب الثاني" },
            owner, actorIsSupervisor: false);
        Assert.Equal("Pending", fresh.Status);
        Assert.NotEqual(pending.Id, fresh.Id);
    }

    [MySqlFact]
    public async Task CustodyAdvance_IsSupervisorOnlyInboundAgainstEmployeeAccount()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var accountant = await SeedUserAsync("accountant", branch);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 40m, owner, branch);
        await SeedLedgerAccountsAsync();

        var refused = await Assert.ThrowsAsync<Exception>(() => Settle().RecordCustodyAdvanceAsync(
            new CustodyAdvanceDto { CashBoxId = custody, Amount = 25m, Notes = "سلفة تحصيل" },
            owner, actorIsSupervisor: false));
        Assert.Contains("المحاسب أو الإدارة", refused.Message);
        Assert.Equal(40m, await BalanceAsync(custody));

        await Assert.ThrowsAsync<Exception>(() => Settle().RecordCustodyAdvanceAsync(
            new CustodyAdvanceDto { CashBoxId = custody, Amount = 0m, Notes = "سلفة" },
            accountant, actorIsSupervisor: true));
        await Assert.ThrowsAsync<Exception>(() => Settle().RecordCustodyAdvanceAsync(
            new CustodyAdvanceDto { CashBoxId = custody, Amount = 25m, Notes = " " },
            accountant, actorIsSupervisor: true));
        Assert.Equal(40m, await BalanceAsync(custody));

        var result = await Settle().RecordCustodyAdvanceAsync(
            new CustodyAdvanceDto { CashBoxId = custody, Amount = 25m, Notes = "سلفة تحصيل" },
            accountant, actorIsSupervisor: true);

        Assert.Equal(25m, result.Amount);
        Assert.Equal(65m, result.BalanceAfter);
        Assert.Equal("SYP", result.Currency);
        Assert.Equal(65m, await BalanceAsync(custody));

        await using var db = NewContext();
        var trx = await db.CashBoxTransactions.AsNoTracking().SingleAsync(t => t.Id == result.TransactionId);
        Assert.Equal("In", trx.Direction);
        Assert.Equal("CustodyAdvance", trx.ReferenceType);
        Assert.Equal(25m, trx.Amount);
        var receivableId = await db.Accounts.AsNoTracking().Where(a => a.Code == "1402").Select(a => a.Id).SingleAsync();
        Assert.Equal(receivableId, trx.AccountId);

        var entry = await JournalAsync($"AUTO-CBT-{trx.Id}");
        Assert.Equal(25m, Debit(entry, "1101"));
        Assert.Equal(25m, Credit(entry, "1402"));
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
        Assert.Equal(-25m, await AccountBalanceAsync("1402"));
    }

    [MySqlFact]
    public async Task Handover_Undo_RestoresBookAndReversesShortageEntry()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var accountant = await SeedUserAsync("accountant", branch);
        var colleague = await SeedUserAsync("colleague", branch);
        await GrantCustodyAsync(accountant);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 100m, owner, branch);
        await SeedLedgerAccountsAsync();

        var pending = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody }, owner, actorIsSupervisor: false);
        var approved = await Settle().ApproveHandoverAsync(
            pending.Id, new ApproveHandoverDto { CountedAmount = 90m }, accountant, actorIsSupervisor: true);
        Assert.Equal(0m, await BalanceAsync(custody));
        Assert.Equal(190m, await BalanceAsync(main));

        // لا رمزَ ولا عهدةَ: يدٌ ثالثةٌ لا تنقضُ سنداً في جيبِ زميلٍ — والرقمُ نفسُهُ في
        // الطلبِ كانَ يكفيها قبلَ أن تُقرَأَ الوكالةُ من القرصِ. الأثرُ صفرٌ: لا سطرَ ولا قيدَ.
        var intruder = await Assert.ThrowsAsync<Exception>(() => Settle().UndoAsync(
            approved.Id, "محاولةٌ بغيرِ رمزٍ", colleague, "colleague"));
        Assert.Contains("عهدَةُ موظّفٍ آخر", intruder.Message);
        Assert.Equal(0m, await BalanceAsync(custody));
        Assert.Equal(190m, await BalanceAsync(main));
        await using (var untouched = NewContext())
        {
            Assert.Equal("Settled", (await untouched.BranchSettlements.SingleAsync(x => x.Id == approved.Id)).Status);
            Assert.Equal(0, await untouched.JournalEntries.CountAsync(e => e.ReferenceNumber == $"AUTO-STL-REV-{approved.Id}"));
        }

        var undone = await Settle().UndoAsync(approved.Id, "خطأ في العد", accountant, "accountant");

        Assert.Equal("Reverted", undone.Status);
        Assert.Equal("accountant", undone.UndoneBy);
        Assert.Equal(100m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));

        var reversal = await JournalAsync($"AUTO-STL-REV-{approved.Id}");
        Assert.Equal(100m, Debit(reversal, "1101"));
        Assert.Equal(90m, Credit(reversal, "1101"));
        Assert.Equal(10m, Credit(reversal, "1402"));
        Assert.Equal(reversal.Lines.Sum(l => l.Debit), reversal.Lines.Sum(l => l.Credit));
        Assert.Equal(0m, await AccountBalanceAsync("1402"));

        var again = await Assert.ThrowsAsync<Exception>(() => Settle().UndoAsync(
            approved.Id, "تراجع ثانٍ", accountant, "accountant"));
        Assert.Contains("مُتراجع عنها سابقاً", again.Message);
        Assert.Equal(100m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));
    }

    [MySqlFact]
    public async Task Handover_Partial_MovesOnlyTheRequestedPartAndLeavesRestInCustody()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var accountant = await SeedUserAsync("accountant", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 100m, owner, branch);
        await SeedLedgerAccountsAsync();

        var pending = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody, Amount = 60m, Notes = "توريد جزئي" },
            owner, actorIsSupervisor: false);

        Assert.Equal("Pending", pending.Status);
        Assert.Equal(60m, pending.Amount);
        Assert.Equal(100m, pending.BalanceBefore);
        // الطلبُ لا يحرّك ليرةً ولا يُنقصُ شيئاً: الرقمُ وعدٌ لا حركة.
        Assert.Equal(100m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));

        var approved = await Settle().ApproveHandoverAsync(
            pending.Id, new ApproveHandoverDto { CountedAmount = 60m, Method = "Cash" },
            accountant, actorIsSupervisor: true);

        Assert.Equal("Settled", approved.Status);
        Assert.Equal(60m, approved.Amount);
        Assert.Equal(60m, approved.CountedAmount);
        Assert.Equal(0m, approved.ShortageAmount);
        Assert.Equal(0m, approved.SurplusAmount);
        Assert.Equal(100m, approved.BalanceBefore);
        Assert.Equal(40m, approved.BalanceAfter);
        Assert.Equal(40m, await BalanceAsync(custody));
        Assert.Equal(160m, await BalanceAsync(main));

        await using var db = NewContext();
        var pair = await db.CashBoxTransactions.AsNoTracking()
            .Where(t => t.ReferenceType == "Settlement" && t.ReferenceId == approved.Id)
            .ToListAsync();
        Assert.Equal(2, pair.Count);
        Assert.Contains(pair, t => t.CashBoxId == custody && t.Direction == "Out" && t.Amount == 60m);
        Assert.Contains(pair, t => t.CashBoxId == main && t.Direction == "In" && t.Amount == 60m);

        var entry = await JournalAsync($"AUTO-STL-{approved.Id}");
        Assert.Equal(60m, Debit(entry, "1101"));
        Assert.Equal(60m, Credit(entry, "1101"));
        Assert.Equal(0m, Debit(entry, "1402"));
        Assert.Equal(0m, Credit(entry, "4202"));

        // السندُ الجزئيُّ المعتمدُ لا يمنعُ طلباً جديداً على ما بقيَ في العهدةِ.
        var second = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody }, owner, actorIsSupervisor: false);
        Assert.Equal("Pending", second.Status);
        Assert.Equal(0m, second.Amount);
        Assert.Equal(40m, second.BalanceBefore);
    }

    [MySqlFact]
    public async Task Handover_PartialShortage_BooksReceivableOnTheHandedPartOnly()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var accountant = await SeedUserAsync("accountant", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 100m, owner, branch);
        await SeedLedgerAccountsAsync();

        var pending = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody, Amount = 60m }, owner, actorIsSupervisor: false);
        var approved = await Settle().ApproveHandoverAsync(
            pending.Id, new ApproveHandoverDto { CountedAmount = 55m, Method = "Cash" },
            accountant, actorIsSupervisor: true);

        // الباقي في العهدةِ مالٌ لم يُنقَد بعدُ، فلا يُحمَلُ على المحاسبِ عجزٌ بمقدارِهِ.
        Assert.Equal(5m, approved.ShortageAmount);
        Assert.Equal(0m, approved.SurplusAmount);
        Assert.Equal(55m, approved.Amount);
        Assert.Equal(40m, approved.BalanceAfter);
        Assert.Equal(40m, await BalanceAsync(custody));
        Assert.Equal(155m, await BalanceAsync(main));

        var entry = await JournalAsync($"AUTO-STL-{approved.Id}");
        Assert.Equal(55m, Debit(entry, "1101"));
        Assert.Equal(5m, Debit(entry, "1402"));
        Assert.Equal(60m, Credit(entry, "1101"));
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
        Assert.Equal(5m, await AccountBalanceAsync("1402"));
    }

    [MySqlFact]
    public async Task Handover_Partial_IsValidatedAtRequestAndRecheckedAgainstTheLiveBalance()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var accountant = await SeedUserAsync("accountant", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 100m, owner, branch);
        await SeedLedgerAccountsAsync();

        var over = await Assert.ThrowsAsync<Exception>(() => Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody, Amount = 150m }, owner, actorIsSupervisor: false));
        Assert.Contains("أعلى من رصيدِ", over.Message);
        Assert.Equal(100m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));
        await using (var db = NewContext())
            Assert.Equal(0, await db.BranchSettlements.CountAsync(s => s.Status == "Pending"));

        // رقمٌ يساوي الرصيدَ كلَّهُ تفريغٌ كاملٌ لا جزئيٌّ: السندُ يبقى كما قبلَ البندِ 13.
        var whole = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody, Amount = 100m }, owner, actorIsSupervisor: false);
        Assert.Equal(0m, whole.Amount);
        await Settle().RejectHandoverAsync(whole.Id, "تجربةٌ", accountant, "accountant", actorIsSupervisor: true);

        var part = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody, Amount = 60m }, owner, actorIsSupervisor: false);
        Assert.Equal(60m, part.Amount);

        // في أثناءِ الانتظارِ صُرفَ من العهدةِ: اليدُ التي تخصمُ لا تُخصمُ من رقمٍ عفا عليهِ.
        await ExecuteRawAsync($"UPDATE CashBoxes SET Balance = 40 WHERE Id = {custody}");
        var stale = await Assert.ThrowsAsync<Exception>(() => Settle().ApproveHandoverAsync(
            part.Id, new ApproveHandoverDto { CountedAmount = 60m }, accountant, actorIsSupervisor: true));
        Assert.Contains("أعلى من رصيدِ", stale.Message);
        Assert.Equal(40m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));
        await using (var db = NewContext())
        {
            var status = await db.BranchSettlements.AsNoTracking()
                .Where(s => s.Id == part.Id).Select(s => s.Status).SingleAsync();
            Assert.Equal("Pending", status);
        }

        // بعدَ الرفضِ يطلبُ الحاملُ سنداً بالرقمِ الحاضرِ، فيُستلمُ كاملاً ويُفرَّغُ الصندوقُ.
        await Settle().RejectHandoverAsync(part.Id, "الرصيدُ انخفضَ", accountant, "accountant",
            actorIsSupervisor: true);
        var fresh = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody }, owner, actorIsSupervisor: false);
        var approved = await Settle().ApproveHandoverAsync(
            fresh.Id, new ApproveHandoverDto { CountedAmount = 40m }, accountant, actorIsSupervisor: true);
        Assert.Equal(0m, approved.BalanceAfter);
        Assert.Equal(0m, await BalanceAsync(custody));
        Assert.Equal(140m, await BalanceAsync(main));
    }

    [MySqlFact]
    public async Task Handover_PartialUndo_ReturnsOnlyTheHandedPart()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var accountant = await SeedUserAsync("accountant", branch);
        await GrantCustodyAsync(accountant);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 100m, owner, branch);
        await SeedLedgerAccountsAsync();

        var pending = await Settle().RequestHandoverAsync(
            new HandoverRequestDto { CashBoxId = custody, Amount = 60m }, owner, actorIsSupervisor: false);
        var approved = await Settle().ApproveHandoverAsync(
            pending.Id, new ApproveHandoverDto { CountedAmount = 55m }, accountant, actorIsSupervisor: true);
        Assert.Equal(40m, await BalanceAsync(custody));
        Assert.Equal(155m, await BalanceAsync(main));
        Assert.Equal(5m, await AccountBalanceAsync("1402"));

        var undone = await Settle().UndoAsync(approved.Id, "خطأٌ في العدّ", accountant, "accountant");

        Assert.Equal("Reverted", undone.Status);
        // ما بقيَ في العهدةِ لم يبرحْها، فلا يعودُ في التراجعِ ضعفُ ما خرجَ.
        Assert.Equal(100m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));
        Assert.Equal(0m, await AccountBalanceAsync("1402"));

        var reversal = await JournalAsync($"AUTO-STL-REV-{approved.Id}");
        Assert.Equal(60m, Debit(reversal, "1101"));
        Assert.Equal(55m, Credit(reversal, "1101"));
        Assert.Equal(5m, Credit(reversal, "1402"));
        Assert.Equal(reversal.Lines.Sum(l => l.Debit), reversal.Lines.Sum(l => l.Credit));
    }

    [MySqlFact]
    public async Task Settle_BranchBox_StillSettlesDirectly()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var branchBox = await SeedBoxAsync("BR-1-SYP", "SYP", 30m, null, branch);
        await SeedLedgerAccountsAsync();

        var settled = await Settle().SettleAsync(
            new SettleDto { FromCashBoxId = branchBox, Full = true, Method = "Cash" },
            owner, actorIsSupervisor: false);

        Assert.Equal("Settled", settled.Status);
        Assert.Equal("Branch", settled.Kind);
        Assert.Equal(30m, settled.Amount);
        Assert.Null(settled.CountedAmount);
        Assert.Equal(0m, await BalanceAsync(branchBox));
        Assert.Equal(130m, await BalanceAsync(main));
    }

    [MySqlFact]
    public async Task Upgrade_AddsHandoverColumnsWithoutTouchingLegacyRows()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 0m, owner, branch);

        // نُعيد الجدول إلى شكله القديم: بلا أعمدة المرحلتين، ثم نزرع سنداً تاريخياً.
        await ExecuteRawAsync("ALTER TABLE BranchSettlements " +
            "DROP COLUMN CountedAmount, DROP COLUMN ShortageAmount, DROP COLUMN SurplusAmount, " +
            "DROP COLUMN ApprovedByUserId, DROP COLUMN ApprovedAt");
        foreach (var col in new[] { "CountedAmount", "ShortageAmount", "SurplusAmount", "ApprovedByUserId", "ApprovedAt" })
            Assert.False(await ColumnExistsAsync("BranchSettlements", col));

        await ExecuteRawAsync(
            "INSERT INTO BranchSettlements " +
            "(Number, Kind, BranchId, CustodianUserId, FromCashBoxId, ToCashBoxId, Amount, BalanceBefore, BalanceAfter, " +
            "Status, Date, Method, Notes, CreatedBy, CreatedAt, UndoneAt, UndoneBy) VALUES " +
            $"('STL-LEGACY-1', 'Custodian', {branch}, {owner}, {custody}, {main}, 40, 40, 0, " +
            $"'Settled', NOW(6), 'Cash', 'سند قديم', {owner}, NOW(6), NULL, NULL)");

        await RunUpgradeAsync();

        foreach (var col in new[] { "CountedAmount", "ShortageAmount", "SurplusAmount", "ApprovedByUserId", "ApprovedAt" })
            Assert.True(await ColumnExistsAsync("BranchSettlements", col));

        await using (var db = NewContext())
        {
            var legacy = await db.BranchSettlements.AsNoTracking().SingleAsync(s => s.Number == "STL-LEGACY-1");
            Assert.Equal("Settled", legacy.Status);
            Assert.Equal(40m, legacy.Amount);
            Assert.Equal(40m, legacy.BalanceBefore);
            Assert.Equal(0m, legacy.BalanceAfter);
            Assert.Null(legacy.CountedAmount);
            Assert.Equal(0m, legacy.ShortageAmount);
            Assert.Equal(0m, legacy.SurplusAmount);
            Assert.Null(legacy.ApprovedByUserId);
            Assert.Null(legacy.ApprovedAt);
            Assert.Equal("سند قديم", legacy.Notes);
        }

        // إعادةُ الترقية لا تغيّر شيئاً: لا عمودٌ يُضاف ثانيةً ولا صفٌّ يُمسّ.
        await RunUpgradeAsync();
        await using var again = NewContext();
        var same = await again.BranchSettlements.AsNoTracking().SingleAsync(s => s.Number == "STL-LEGACY-1");
        Assert.Null(same.CountedAmount);
        Assert.Equal("Settled", same.Status);
        Assert.Equal(40m, same.Amount);
        Assert.Equal(1, await again.BranchSettlements.CountAsync(s => s.Number == "STL-LEGACY-1"));
    }

    // ==================== أدوات ====================

    private AppDbContext NewContext() => new(_options!, _secrets!);

    private SettlementService Settle()
    {
        var db = NewContext();
        var branches = new BranchScopeService(
            db, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor());
        var cash = new CashBoxService(db, new AccountingService(db), branches,
            NullLogger<CashBoxService>.Instance,
            new AuditService(db, new HttpContextAccessor(), NullLogger<AuditService>.Instance));
        return new SettlementService(db, cash, branches, NullLogger<SettlementService>.Instance);
    }

    private async Task RunUpgradeAsync()
    {
        await using var db = NewContext();
        DatabaseUpgrader.Upgrade(db, null);
    }

    private async Task<int> SeedBranchAsync()
    {
        await using var db = NewContext();
        var branch = new Branch { Code = "BR-1", Name = "المركز الأول", IsActive = true, CreatedAt = DateTime.Now };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();
        return branch.Id;
    }

    private async Task<int> SeedUserAsync(string username, int branchId)
    {
        await using var db = NewContext();
        var user = new User
        {
            Username = username,
            Password = "x",
            FullName = username,
            Role = "Employee",
            Status = "Active",
            BranchId = branchId,
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>
    /// الوكالةُ كما تكتبُها الشاشةُ: سطرُ منحٍ واحدٌ للرمزِ، واليدُ تبقى «Employee» في
    /// العمودِ — فالدليلُ على أنَّ الرمزَ هو البابُ لا اللقبُ أن يمرَّ منهُ من لا لقبَ لهُ،
    /// ويُردَّ من يحملُ اللقبَ بلا سطرٍ.
    /// </summary>
    private async Task GrantCustodyAsync(int userId)
    {
        await using var db = NewContext();
        var permissionId = await db.Permissions
            .Where(p => p.Code == MoneyAuthority.CustodyOverride).Select(p => p.Id).SingleAsync();
        db.UserPermissions.Add(new UserPermission
        {
            UserId = userId,
            PermissionId = permissionId,
            IsGranted = true
        });
        await db.SaveChangesAsync();
    }

    private async Task<int> SeedBoxAsync(string code, string currency, decimal balance,
        int? custodianId, int branchId, bool isMain = false)
    {
        await using var db = NewContext();
        var box = new CashBox
        {
            Code = code,
            Name = code,
            Currency = currency,
            Balance = balance,
            IsActive = true,
            IsMain = isMain,
            BranchId = branchId,
            CustodianUserId = custodianId,
            CreatedAt = DateTime.Now
        };
        db.CashBoxes.Add(box);
        await db.SaveChangesAsync();
        return box.Id;
    }

    private async Task SeedLedgerAccountsAsync()
    {
        await SeedAccountAsync("1101", "Asset");
        await SeedAccountAsync("1402", "Asset");
        await SeedAccountAsync("4202", "Revenue");
    }

    private async Task SeedAccountAsync(string code, string type)
    {
        await using var db = NewContext();
        if (await db.Accounts.AnyAsync(a => a.Code == code)) return;
        db.Accounts.Add(new Account
        {
            Code = code,
            Name = code,
            Type = type,
            IsPostable = true,
            IsActive = true,
            CreatedAt = DateTime.Now
        });
        await db.SaveChangesAsync();
    }

    private async Task<decimal> BalanceAsync(int boxId)
    {
        await using var db = NewContext();
        return await db.CashBoxes.AsNoTracking().Where(b => b.Id == boxId)
            .Select(b => b.Balance).SingleAsync();
    }

    private async Task<decimal> AccountBalanceAsync(string code)
    {
        await using var db = NewContext();
        return await db.Accounts.AsNoTracking().Where(a => a.Code == code)
            .Select(a => a.CurrentBalance).SingleAsync();
    }

    private async Task<JournalEntry> JournalAsync(string reference)
    {
        await using var db = NewContext();
        return await db.JournalEntries.AsNoTracking()
            .Include(e => e.Lines).ThenInclude(l => l.Account)
            .SingleAsync(e => e.ReferenceNumber == reference);
    }

    private static decimal Debit(JournalEntry entry, string code) =>
        entry.Lines.Where(l => l.Account.Code == code).Sum(l => l.Debit);

    private static decimal Credit(JournalEntry entry, string code) =>
        entry.Lines.Where(l => l.Account.Code == code).Sum(l => l.Credit);

    private async Task<bool> ColumnExistsAsync(string table, string column)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM information_schema.columns " +
                              "WHERE table_schema = DATABASE() AND table_name = @t AND column_name = @c";
        command.Parameters.AddWithValue("@t", table);
        command.Parameters.AddWithValue("@c", column);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
    }

    private async Task ExecuteRawAsync(string sql)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, sql);
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: سلوكُ العهدةِ يُقاسُ على قاعدةٍ حقيقيةٍ لا على ذاكرة.";
        }
    }
}
