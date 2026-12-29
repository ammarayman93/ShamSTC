using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.DTOs;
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
/// حصرُ رؤيةِ العهدةِ وعهدةُ المنفّذِ الافتراضيةُ على قاعدةٍ حقيقية: الموظفُ لا يرى
/// عهدةَ زميله ولو كان معه في المركز، والمشرفُ يرى كلَّ العهد، والخادمُ يردُّ القيدَ
/// في عهدةِ الغير، والمصروفُ والمشترى يخرجان من عهدةِ منفّذهما بلا رصيدٍ سالب.
/// </summary>
public sealed class CustodyVisibilityBehaviorTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public CustodyVisibilityBehaviorTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_visibility_{Guid.NewGuid():N}";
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
        await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();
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
    public async Task CustodyVisibility_HidesTheColleaguesBoxAndKeepsSupervisorsWhole()
    {
        var branch1 = await SeedBranchAsync("BR-1", "المركز الأول");
        var branch2 = await SeedBranchAsync("BR-2", "المركز الثاني");
        var owner = await SeedUserAsync("owner", "حامل العهدة", branch1);
        var colleague = await SeedUserAsync("colleague", "زميل المركز", branch1);
        var openEmployee = await SeedUserAsync("open", "موظف بنطاق مفتوح", branch1, branchScope: "All");
        var accountant = await SeedUserAsync("accountant", "المحاسب", branch1, role: "Accountant");
        var admin = await SeedUserAsync("admin", "المدير", branch1, role: "Admin", branchScope: "All");
        var far = await SeedUserAsync("far", "حامل المركز الثاني", branch2);

        var main = await SeedBoxAsync("ACT", "الصندوق الرئيسي", "SYP", 500m, null, branch1, isMain: true);
        var exp = await SeedBoxAsync("EXP", "صندوق المصروفات", "SYP", 100m, null, branch1);
        var ownerBox = await SeedBoxAsync("CUST-OWNER-SYP", "عهدة حاملها", "SYP", 40m, owner, branch1);
        var colleagueBox = await SeedBoxAsync("CUST-COLLEAGUE-SYP", "عهدة الزميل", "SYP", 30m, colleague, branch1);
        var farBox = await SeedBoxAsync("CUST-FAR-SYP", "عهدة المركز الثاني", "SYP", 20m, far, branch2);

        // الموظفُ المقيدُ بمركزه: عهدتُه وصناديقُ شركةِ مركزه، ولا عهدةَ زميلٍ في المركز نفسه.
        await using (var db = NewContext())
        {
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);

            var mine = await cash.GetAll();
            Assert.Contains(mine, b => b.Id == ownerBox);
            Assert.Contains(mine, b => b.Id == main);
            Assert.Contains(mine, b => b.Id == exp);
            Assert.DoesNotContain(mine, b => b.Id == colleagueBox);
            Assert.DoesNotContain(mine, b => b.Id == farBox);

            Assert.Equal(ownerBox, (await cash.GetById(ownerBox)).Id);
            await Assert.ThrowsAsync<BranchScopeException>(() => cash.GetById(colleagueBox));
            await Assert.ThrowsAsync<BranchScopeException>(() => cash.GetById(farBox));
            await Assert.ThrowsAsync<BranchScopeException>(() => cash.GetTransactions(colleagueBox));
            Assert.NotNull(await cash.GetTransactions(ownerBox));

            var visible = await branches.VisibleCashBoxIdsAsync(await branches.CurrentAsync());
            Assert.NotNull(visible);
            Assert.Contains(ownerBox, visible);
            Assert.DoesNotContain(colleagueBox, visible);
            Assert.DoesNotContain(farBox, visible);
        }

        // الموظفُ ذو النطاق المفتوح يرى صناديقَ الشركة، ولا يرى عهدةَ غيره ولو كانت في مركزه.
        await using (var db = NewContext())
        {
            var http = HttpFor(openEmployee, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);

            var visibleBoxes = await cash.GetAll();
            Assert.Contains(visibleBoxes, b => b.Id == main);
            Assert.DoesNotContain(visibleBoxes, b => b.Id == ownerBox);
            Assert.DoesNotContain(visibleBoxes, b => b.Id == colleagueBox);
            await Assert.ThrowsAsync<BranchScopeException>(() => cash.GetById(colleagueBox));
        }

        // المحاسبُ المقيدُ بمركزٍ أول يرى عهدةَ موظفٍ في المركز الثاني: العرض الإشرافي كامل.
        await using (var db = NewContext())
        {
            var http = HttpFor(accountant, "Accountant");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);

            var all = await cash.GetAll();
            Assert.Contains(all, b => b.Id == ownerBox);
            Assert.Contains(all, b => b.Id == colleagueBox);
            Assert.Contains(all, b => b.Id == farBox);
            Assert.Equal(colleagueBox, (await cash.GetById(colleagueBox)).Id);
            Assert.NotNull(await cash.GetTransactions(farBox));

            var visible = await branches.VisibleCashBoxIdsAsync(await branches.CurrentAsync());
            Assert.NotNull(visible);
            Assert.Contains(colleagueBox, visible);
            Assert.Contains(farBox, visible);
        }

        // المديرُ يرى الكل بلا تضييق، والنظامُ بلا هويةٍ موظفٍ يبقى مفتوحاً للمهام الخلفية.
        await using (var db = NewContext())
        {
            var http = HttpFor(admin, "Admin");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            Assert.Null(await branches.VisibleCashBoxIdsAsync(await branches.CurrentAsync()));
            Assert.Contains(await cash.GetAll(), b => b.Id == colleagueBox);
            Assert.Contains(await cash.GetAll(), b => b.Id == farBox);
        }

        await using (var db = NewContext())
        {
            var branches = Branches(db, new HttpContextAccessor());
            Assert.Contains(await Cash(db, branches).GetAll(), b => b.Id == colleagueBox);
        }
    }

    [MySqlFact]
    public async Task SettlementListsAndStatements_DoNotExposeAColleaguesCustodyToEmployees()
    {
        var branch1 = await SeedBranchAsync("BR-1", "المركز الأول");
        var branch2 = await SeedBranchAsync("BR-2", "المركز الثاني");
        var owner = await SeedUserAsync("owner", "حامل العهدة", branch1);
        var colleague = await SeedUserAsync("colleague", "زميل المركز", branch1);
        var openEmployee = await SeedUserAsync("open", "موظف بنطاق مفتوح", branch1, branchScope: "All");
        var accountant = await SeedUserAsync("accountant", "المحاسب", branch1, role: "Accountant");
        var far = await SeedUserAsync("far", "حامل المركز الثاني", branch2);

        var main = await SeedBoxAsync("ACT", "الصندوق الرئيسي", "SYP", 500m, null, branch1, isMain: true);
        var branchBox = await SeedBoxAsync("BR1", "صندوق المركز", "SYP", 50m, null, branch1);
        var ownerBox = await SeedBoxAsync("CUST-OWNER-SYP", "عهدة حاملها", "SYP", 40m, owner, branch1);
        var colleagueBox = await SeedBoxAsync("CUST-COLLEAGUE-SYP", "عهدة الزميل", "SYP", 30m, colleague, branch1);
        var farBox = await SeedBoxAsync("CUST-FAR-SYP", "عهدة المركز الثاني", "SYP", 20m, far, branch2);

        var ownerRow = await SeedSettlementAsync("STL-OWN", "Custodian", branch1, owner, ownerBox, main, 10m);
        var colleagueRow = await SeedSettlementAsync("STL-COL", "Custodian", branch1, colleague, colleagueBox, main, 10m);
        var branchRow = await SeedSettlementAsync("STL-BR", "Branch", branch1, null, branchBox, main, 5m);
        var farRow = await SeedSettlementAsync("STL-FAR", "Custodian", branch2, far, farBox, main, 5m);

        await using (var db = NewContext())
        {
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var settle = Settlements(db, branches, Cash(db, branches));

            var listed = await settle.ListAsync(null, null, null, null, null);
            var ids = Ids(listed, "items");
            Assert.Contains(ownerRow, ids);
            Assert.Contains(branchRow, ids);
            Assert.DoesNotContain(colleagueRow, ids);
            Assert.DoesNotContain(farRow, ids);

            var foreignFilter = await Assert.ThrowsAsync<BranchScopeException>(() =>
                settle.ListAsync(null, colleague, null, null, null));
            Assert.Contains("خارج نطاقك", foreignFilter.Message);

            var own = await settle.ListAsync(null, owner, null, null, null);
            Assert.Equal(new[] { ownerRow }, Ids(own, "items").ToArray());

            var statement = JsonSerializer.SerializeToElement(await settle.StatementAsync(branch1, null, null));
            var boxIds = statement.GetProperty("boxes").EnumerateArray()
                .Select(x => x.GetProperty("Id").GetInt32()).ToList();
            Assert.Contains(ownerBox, boxIds);
            Assert.DoesNotContain(colleagueBox, boxIds);
            var settlementIds = statement.GetProperty("settlements").EnumerateArray()
                .Select(x => x.GetProperty("Id").GetInt32()).ToList();
            Assert.Contains(ownerRow, settlementIds);
            Assert.Contains(branchRow, settlementIds);
            Assert.DoesNotContain(colleagueRow, settlementIds);
        }

        // الموظفُ المفتوحُ النطاق يقرأ تصفياتِ الشركة، لا سنداتِ عهدةٍ ليست له.
        await using (var db = NewContext())
        {
            var http = HttpFor(openEmployee, "Employee");
            var branches = Branches(db, http);
            var settle = Settlements(db, branches, Cash(db, branches));

            var listed = Ids(await settle.ListAsync(null, null, null, null, null), "items");
            Assert.Contains(branchRow, listed);
            Assert.DoesNotContain(ownerRow, listed);
            Assert.DoesNotContain(colleagueRow, listed);

            var statement = JsonSerializer.SerializeToElement(await settle.StatementAsync(branch1, null, null));
            var boxIds = statement.GetProperty("boxes").EnumerateArray()
                .Select(x => x.GetProperty("Id").GetInt32()).ToList();
            Assert.DoesNotContain(ownerBox, boxIds);
            Assert.DoesNotContain(colleagueBox, boxIds);
            var settlementIds = statement.GetProperty("settlements").EnumerateArray()
                .Select(x => x.GetProperty("Id").GetInt32()).ToList();
            Assert.DoesNotContain(ownerRow, settlementIds);
            Assert.DoesNotContain(colleagueRow, settlementIds);
        }

        // المحاسبُ يرى السندات كلها، ويقرأ كشف المركز الثاني ولو كان مقيّداً بمركزه الأول.
        await using (var db = NewContext())
        {
            var http = HttpFor(accountant, "Accountant");
            var branches = Branches(db, http);
            var settle = Settlements(db, branches, Cash(db, branches));

            var listed = Ids(await settle.ListAsync(null, null, null, null, null), "items");
            Assert.Contains(ownerRow, listed);
            Assert.Contains(colleagueRow, listed);
            Assert.Contains(branchRow, listed);
            Assert.Contains(farRow, listed);

            var statement = JsonSerializer.SerializeToElement(await settle.StatementAsync(branch1, null, null));
            var boxIds = statement.GetProperty("boxes").EnumerateArray()
                .Select(x => x.GetProperty("Id").GetInt32()).ToList();
            Assert.Contains(ownerBox, boxIds);
            Assert.Contains(colleagueBox, boxIds);
            Assert.DoesNotContain(farBox, boxIds);

            var farStatement = JsonSerializer.SerializeToElement(await settle.StatementAsync(branch2, null, null));
            var farBoxIds = farStatement.GetProperty("boxes").EnumerateArray()
                .Select(x => x.GetProperty("Id").GetInt32()).ToList();
            Assert.Contains(farBox, farBoxIds);
            var farSettlementIds = farStatement.GetProperty("settlements").EnumerateArray()
                .Select(x => x.GetProperty("Id").GetInt32()).ToList();
            Assert.Contains(farRow, farSettlementIds);
        }
    }

    [MySqlFact]
    public async Task Expense_DefaultsToTheActorsCustodyRecordsTheExecutorAndNeverGoesNegative()
    {
        var branch = await SeedBranchAsync("BR-1", "المركز الأول");
        var owner = await SeedUserAsync("owner", "حامل العهدة", branch);
        var colleague = await SeedUserAsync("colleague", "زميل المركز", branch);
        var noCustody = await SeedUserAsync("nocustody", "موظف بلا عهدة", branch);
        var accountant = await SeedUserAsync("accountant", "المحاسب", branch, role: "Accountant");

        await SeedBoxAsync("ACT", "الصندوق الرئيسي", "SYP", 1000m, null, branch, isMain: true);
        var expBox = await SeedBoxAsync("EXP", "صندوق المصروفات", "SYP", 1000m, null, branch);
        var ownerUsd = await SeedBoxAsync("CUST-OWNER-USD", "عهدة حاملها بالدولار", "USD", 100m, owner, branch);
        var ownerSyp = await SeedBoxAsync("CUST-OWNER-SYP", "عهدة حاملها", "SYP", 300m, owner, branch);
        var colleagueSyp = await SeedBoxAsync("CUST-COLLEAGUE-SYP", "عهدة الزميل", "SYP", 500m, colleague, branch);

        int firstExpenseId;
        await using (var db = NewContext())
        {
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var expenses = Expenses(db, branches, cash);

            var created = await expenses.Create(new CreateExpenseDto
            {
                Amount = 50m,
                Reason = "وقود المولدة",
                Category = "Utilities"
            }, owner);

            firstExpenseId = created.Id;
            Assert.Equal(ownerSyp, created.CashBoxId);
            Assert.Equal(owner, created.CreatedBy);
            Assert.Equal("SYP", created.Currency);
            Assert.Equal(1m, created.ExchangeRate);
            Assert.Equal(50m, created.BaseAmount);
        }

        await using (var db = NewContext())
        {
            Assert.Equal(250m, await BalanceAsync(db, ownerSyp));
            Assert.Equal(100m, await BalanceAsync(db, ownerUsd));
            Assert.Equal(1000m, await BalanceAsync(db, expBox));

            var movement = await db.CashBoxTransactions.AsNoTracking()
                .SingleAsync(t => t.ReferenceType == "Expense" && t.ReferenceId == firstExpenseId);
            Assert.Equal(ownerSyp, movement.CashBoxId);
            Assert.Equal("Out", movement.Direction);
            Assert.Equal(50m, movement.Amount);
            Assert.Equal(owner, movement.CreatedBy);
        }

        // قائمةُ المصروفات تُظهر اسمَ المنفّذ لا رقمَه وحده.
        await using (var db = NewContext())
        {
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var controller = new ExpensesController(db, Expenses(db, branches, cash), branches)
            {
                ControllerContext = new ControllerContext { HttpContext = http.HttpContext }
            };
            var rows = ControllerData(await controller.GetAll()).GetProperty("data").EnumerateArray().ToList();
            var row = rows.Single(r => r.GetProperty("Id").GetInt32() == firstExpenseId);
            Assert.Equal("حامل العهدة", row.GetProperty("CreatedByName").GetString());
        }

        // من لا عهدةَ له يرتدّ إلى صندوق المصروفات العام، لا إلى عهدةِ زميل.
        int fallbackId;
        await using (var db = NewContext())
        {
            var http = HttpFor(noCustody, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var created = await Expenses(db, branches, cash).Create(new CreateExpenseDto
            {
                Amount = 20m,
                Reason = "قرطاسية",
                Category = "Office"
            }, noCustody);
            fallbackId = created.Id;
            Assert.Equal(expBox, created.CashBoxId);
            Assert.Equal(noCustody, created.CreatedBy);
        }

        await using (var db = NewContext())
        {
            Assert.Equal(980m, await BalanceAsync(db, expBox));
        }

        // القيدُ في عهدةِ زميلٍ مرفوضٌ من الخادم ولو أرسل الموظفُ رقمَ الصندوق صريحاً.
        int expenseCountBefore;
        await using (var db = NewContext())
        {
            expenseCountBefore = await db.Expenses.CountAsync();
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var foreign = await Assert.ThrowsAsync<Exception>(() => Expenses(db, branches, cash)
                .Create(new CreateExpenseDto
                {
                    Amount = 10m,
                    Reason = "محاولة على عهدة الزميل",
                    Category = "Other",
                    CashBoxId = colleagueSyp
                }, owner));
            Assert.Contains("عهدَةُ موظّفٍ آخر", foreign.Message);
        }

        await using (var db = NewContext())
        {
            Assert.Equal(expenseCountBefore, await db.Expenses.CountAsync());
            Assert.Equal(500m, await BalanceAsync(db, colleagueSyp));
        }

        // الرصيدُ السالبُ العامُّ ممنوع، والرفضُ لا يخلّف صفَّ مصروفٍ ولا حركة.
        await using (var db = NewContext())
        {
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var insufficient = await Assert.ThrowsAsync<Exception>(() => Expenses(db, branches, cash)
                .Create(new CreateExpenseDto
                {
                    Amount = 10000m,
                    Reason = "مبلغ يتجاوز العهدة",
                    Category = "Other"
                }, owner));
            Assert.Contains("غير كافٍ", insufficient.Message);
        }

        await using (var db = NewContext())
        {
            Assert.Equal(expenseCountBefore, await db.Expenses.CountAsync());
            Assert.Equal(250m, await BalanceAsync(db, ownerSyp));
            Assert.Equal(1, await db.CashBoxTransactions.CountAsync(t => t.CashBoxId == ownerSyp));
        }

        // المشرفُ وحدَه يقيد من عهدة الغير بعلمِه الصريح، ويُسجَّل منفّذَه هو.
        await using (var db = NewContext())
        {
            var http = HttpFor(accountant, "Accountant");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var created = await Expenses(db, branches, cash).Create(new CreateExpenseDto
            {
                Amount = 10m,
                Reason = "عهدة الزميل بإذن المحاسب",
                Category = "Other",
                CashBoxId = colleagueSyp
            }, accountant, actorIsSupervisor: true);
            Assert.Equal(colleagueSyp, created.CashBoxId);
            Assert.Equal(accountant, created.CreatedBy);
        }

        await using (var db = NewContext())
        {
            Assert.Equal(490m, await BalanceAsync(db, colleagueSyp));
        }
    }

    [MySqlFact]
    public async Task PurchaseInvoice_DefaultsToTheActorsCustodyRecordsTheExecutorAndRollsBackOnRefusal()
    {
        var branch = await SeedBranchAsync("BR-1", "المركز الأول");
        var owner = await SeedUserAsync("owner", "حامل العهدة", branch);
        var colleague = await SeedUserAsync("colleague", "زميل المركز", branch);
        var accountant = await SeedUserAsync("accountant", "المحاسب", branch, role: "Accountant");

        await SeedBoxAsync("ACT", "الصندوق الرئيسي", "SYP", 2000m, null, branch, isMain: true);
        var purBox = await SeedBoxAsync("PUR", "صندوق المشتريات", "SYP", 1000m, null, branch);
        var ownerSyp = await SeedBoxAsync("CUST-OWNER-SYP", "عهدة حاملها", "SYP", 500m, owner, branch);
        await SeedBoxAsync("CUST-OWNER-USD", "عهدة حاملها بالدولار", "USD", 100m, owner, branch);
        var colleagueSyp = await SeedBoxAsync("CUST-COLLEAGUE-SYP", "عهدة الزميل", "SYP", 500m, colleague, branch);
        var product = await SeedProductAsync("مادة للشراء", 100m, 150m, 10);

        int firstInvoiceId;
        await using (var db = NewContext())
        {
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var invoices = Purchases(db, branches, cash);

            var created = await invoices.Create(new CreatePurchaseInvoiceDto
            {
                SupplierName = "مورّد الأجهزة",
                PaymentStatus = "Paid",
                Items = new List<PurchaseInvoiceItemDto>
                {
                    new() { ProductId = product, Quantity = 1m, UnitCost = 100m }
                }
            }, owner, actorIsSupervisor: false);

            firstInvoiceId = created.Id;
            Assert.Equal(ownerSyp, created.CashBoxId);
            Assert.Equal(owner, created.CreatedBy);
            Assert.Equal("حامل العهدة", created.CreatedByName);
            Assert.Equal("SYP", created.Currency);
            Assert.Equal(100m, created.Total);
            Assert.Equal(100m, created.SettlementAmount!.Value);
        }

        await using (var db = NewContext())
        {
            Assert.Equal(400m, await BalanceAsync(db, ownerSyp));
            Assert.Equal(1000m, await BalanceAsync(db, purBox));
            Assert.Equal(11, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == product)).Quantity);

            var movement = await db.CashBoxTransactions.AsNoTracking()
                .SingleAsync(t => t.ReferenceType == "PurchaseInvoice" && t.ReferenceId == firstInvoiceId);
            Assert.Equal(ownerSyp, movement.CashBoxId);
            Assert.Equal("Out", movement.Direction);
            Assert.Equal(100m, movement.Amount);
            Assert.Equal(owner, movement.CreatedBy);
        }

        // قائمةُ المشتريات تحمل اسمَ المنفّذ إلى جانب رقمه.
        await using (var db = NewContext())
        {
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var listed = JsonSerializer.SerializeToElement(
                await Purchases(db, branches, cash).GetAll());
            var row = listed.GetProperty("data").EnumerateArray()
                .Single(r => r.GetProperty("Id").GetInt32() == firstInvoiceId);
            Assert.Equal(owner, row.GetProperty("CreatedBy").GetInt32());
            Assert.Equal("حامل العهدة", row.GetProperty("CreatedByName").GetString());
        }

        // القيدُ في عهدةِ زميلٍ مرفوضٌ من الخادم، ولا يُخلّف فاتورةً ولا حركةَ مخزون.
        int invoiceCount;
        await using (var db = NewContext())
        {
            invoiceCount = await db.PurchaseInvoices.CountAsync();
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var foreign = await Assert.ThrowsAsync<Exception>(() => Purchases(db, branches, cash)
                .Create(new CreatePurchaseInvoiceDto
                {
                    SupplierName = "محاولة على عهدة الزميل",
                    PaymentStatus = "Paid",
                    CashBoxId = colleagueSyp,
                    Items = new List<PurchaseInvoiceItemDto>
                    {
                        new() { ProductId = product, Quantity = 1m, UnitCost = 100m }
                    }
                }, owner, actorIsSupervisor: false));
            Assert.Contains("عهدَةُ موظّفٍ آخر", foreign.Message);
        }

        await using (var db = NewContext())
        {
            Assert.Equal(invoiceCount, await db.PurchaseInvoices.CountAsync());
            Assert.Equal(11, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == product)).Quantity);
            Assert.Equal(500m, await BalanceAsync(db, colleagueSyp));
        }

        // رصيدُ العهدة لا يصير سالباً: الفاتورةُ والمخزونُ والحركةُ تُرَدُّ كلها معاً.
        int movementCount;
        await using (var db = NewContext())
        {
            movementCount = await db.CashBoxTransactions.CountAsync(t => t.ReferenceType == "PurchaseInvoice");
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var insufficient = await Assert.ThrowsAsync<Exception>(() => Purchases(db, branches, cash)
                .Create(new CreatePurchaseInvoiceDto
                {
                    SupplierName = "فاتورة تتجاوز العهدة",
                    PaymentStatus = "Paid",
                    Items = new List<PurchaseInvoiceItemDto>
                    {
                        new() { ProductId = product, Quantity = 10m, UnitCost = 100m }
                    }
                }, owner, actorIsSupervisor: false));
            Assert.Contains("غير كافٍ", insufficient.Message);
        }

        await using (var db = NewContext())
        {
            Assert.Equal(invoiceCount, await db.PurchaseInvoices.CountAsync());
            Assert.Equal(movementCount, await db.CashBoxTransactions.CountAsync(t => t.ReferenceType == "PurchaseInvoice"));
            Assert.Equal(400m, await BalanceAsync(db, ownerSyp));
            Assert.Equal(11, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == product)).Quantity);
        }

        // المشرفُ وحدَه يقيد من عهدةِ غيره بعلمٍ صريح.
        await using (var db = NewContext())
        {
            var http = HttpFor(accountant, "Accountant");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);
            var created = await Purchases(db, branches, cash).Create(new CreatePurchaseInvoiceDto
            {
                SupplierName = "مورّد بإذن المحاسب",
                PaymentStatus = "Paid",
                CashBoxId = colleagueSyp,
                Items = new List<PurchaseInvoiceItemDto>
                {
                    new() { ProductId = product, Quantity = 1m, UnitCost = 100m }
                }
            }, accountant, actorIsSupervisor: true);
            Assert.Equal(colleagueSyp, created.CashBoxId);
            Assert.Equal(accountant, created.CreatedBy);
            Assert.Equal("المحاسب", created.CreatedByName);
        }

        await using (var db = NewContext())
        {
            Assert.Equal(400m, await BalanceAsync(db, colleagueSyp));
        }
    }

    [MySqlFact]
    public async Task BoxPickers_PreferTheActorsCustodyAndNeverFallBackToAnotherHoldersBox()
    {
        var branch = await SeedBranchAsync("BR-1", "المركز الأول");
        var owner = await SeedUserAsync("owner", "حامل العهدة", branch);
        var colleague = await SeedUserAsync("colleague", "زميل المركز", branch);
        var noCustody = await SeedUserAsync("nocustody", "موظف بلا عهدة", branch);

        var main = await SeedBoxAsync("ACT", "الصندوق الرئيسي", "SYP", 1000m, null, branch, isMain: true);
        var pur = await SeedBoxAsync("PUR", "صندوق المشتريات", "SYP", 500m, null, branch);
        var ownerSyp = await SeedBoxAsync("CUST-OWNER-SYP", "عهدة حاملها", "SYP", 10m, owner, branch);
        var colleagueSyp = await SeedBoxAsync("CUST-COLLEAGUE-SYP", "عهدة الزميل", "SYP", 20m, colleague, branch);
        var colleagueUsd = await SeedBoxAsync("CUST-COLLEAGUE-USD", "عهدة الزميل بالدولار", "USD", 30m, colleague, branch);

        await using (var db = NewContext())
        {
            var http = HttpFor(owner, "Employee");
            var branches = Branches(db, http);
            var cash = Cash(db, branches);

            var company = await cash.PickSettlementBoxAsync(
                null, branch, "SYP", "Cash", "PUR", owner, actorIsSupervisor: false, preferCustody: false);
            Assert.NotNull(company);
            Assert.Equal(pur, company!.Id);

            var preferred = await cash.PickSettlementBoxAsync(
                null, branch, "SYP", "Cash", "PUR", owner, actorIsSupervisor: false, preferCustody: true);
            Assert.NotNull(preferred);
            Assert.Equal(ownerSyp, preferred!.Id);

            // لا عهدةَ للموظف بالدولار: المرشَّحُ صندوقُ شركةٍ بعملة الدولار أو لا شيء، لا جيبُ الزميل.
            var foreignCurrency = await cash.PickSettlementBoxAsync(
                null, branch, "USD", "Cash", "USD", owner, actorIsSupervisor: false, preferCustody: true);
            Assert.True(foreignCurrency == null || foreignCurrency.Id != colleagueUsd);

            var receipt = await cash.PickReceiptBoxAsync(
                null, branch, "SYP", "ACT", "ACT", actorUserId: owner);
            Assert.Equal(ownerSyp, receipt.Id);

            var noCustodyReceipt = await cash.PickReceiptBoxAsync(
                null, branch, null, "ACT", "ACT", actorUserId: noCustody);
            Assert.Equal(main, noCustodyReceipt.Id);

            var forged = await Assert.ThrowsAsync<Exception>(() => cash.PickReceiptBoxAsync(
                colleagueSyp, branch, "SYP", "ACT", "ACT", actorUserId: owner));
            Assert.Contains("عهدَةُ موظّفٍ آخر", forged.Message);

            var forgedSettlement = await Assert.ThrowsAsync<Exception>(() => cash.PickSettlementBoxAsync(
                colleagueSyp, branch, "SYP", "Cash", "PUR", owner, actorIsSupervisor: false));
            Assert.Contains("عهدَةُ موظّفٍ آخر", forgedSettlement.Message);

            Assert.NotNull(pur);
            Assert.NotNull(colleagueSyp);
        }
    }

    [MySqlFact]
    public async Task PayrollBoxPicker_ReturnsOnlyTheActorsVisibleBoxes()
    {
        var branch = await SeedBranchAsync("BR-1", "المركز الأول");
        var owner = await SeedUserAsync("owner", "حامل العهدة", branch);
        var colleague = await SeedUserAsync("colleague", "زميل المركز", branch);
        var accountant = await SeedUserAsync("accountant", "المحاسب", branch, role: "Accountant");

        var main = await SeedBoxAsync("ACT", "الصندوق الرئيسي", "SYP", 1000m, null, branch, isMain: true);
        var ownerBox = await SeedBoxAsync("CUST-OWNER-SYP", "عهدة حاملها", "SYP", 10m, owner, branch);
        var colleagueBox = await SeedBoxAsync("CUST-COLLEAGUE-SYP", "عهدة الزميل", "SYP", 20m, colleague, branch);

        await using (var db = NewContext())
        {
            var http = HttpFor(owner, "Employee");
            var ids = await PayrollBoxIdsAsync(db, http);
            Assert.Contains(ownerBox, ids);
            Assert.Contains(main, ids);
            Assert.DoesNotContain(colleagueBox, ids);
        }

        await using (var db = NewContext())
        {
            var http = HttpFor(accountant, "Accountant");
            var ids = await PayrollBoxIdsAsync(db, http);
            Assert.Contains(ownerBox, ids);
            Assert.Contains(colleagueBox, ids);
            Assert.Contains(main, ids);
        }
    }

    // ==================== أدوات ====================

    private AppDbContext NewContext() => new(_options!, _secrets!);

    private static BranchScopeService Branches(AppDbContext db, IHttpContextAccessor http)
        => new(db, new MemoryCache(new MemoryCacheOptions()), http);

    private static CashBoxService Cash(AppDbContext db, BranchScopeService branches)
        => new(db, new AccountingService(db), branches, NullLogger<CashBoxService>.Instance,
            new AuditService(db, new HttpContextAccessor(), NullLogger<AuditService>.Instance));

    private static ExpenseService Expenses(AppDbContext db, BranchScopeService branches, CashBoxService cash)
        => new(db, cash, new AuditService(db, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
            branches);

    private static PurchaseInvoiceService Purchases(AppDbContext db, BranchScopeService branches,
        CashBoxService cash)
        => new(db, cash, new StockService(db, branches), new AccountingService(db),
            NullLogger<PurchaseInvoiceService>.Instance, branches,
            new AuditService(db, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
            CostWitnessKit.For(db));

    private static SettlementService Settlements(AppDbContext db, BranchScopeService branches,
        CashBoxService cash)
        => new(db, cash, branches, NullLogger<SettlementService>.Instance);

    private static HttpContextAccessor HttpFor(int userId, string role)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Role, role),
            new(ClaimTypes.Name, "user-" + userId),
            new("Type", "employee")
        };
        var identity = new ClaimsIdentity(claims, "TestAuth");
        return new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
    }

    private static JsonElement ControllerData(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        var value = ok.Value!;
        var data = value.GetType().GetProperty("Data")!.GetValue(value);
        return JsonSerializer.SerializeToElement(data);
    }

    private static List<int> Ids(object payload, string property)
    {
        var root = JsonSerializer.SerializeToElement(payload);
        return root.GetProperty(property).EnumerateArray()
            .Select(x => x.GetProperty("Id").GetInt32()).ToList();
    }

    private async Task<List<int>> PayrollBoxIdsAsync(AppDbContext db, HttpContextAccessor http)
    {
        var branches = Branches(db, http);
        var cash = Cash(db, branches);
        var audit = new AuditService(db, new HttpContextAccessor(), NullLogger<AuditService>.Instance);
        var hr = new HrService(db, audit, cash);
        var controller = new HrPayrollController(db, audit, hr, branches)
        {
            ControllerContext = new ControllerContext { HttpContext = http.HttpContext }
        };
        var data = ControllerData(await controller.CashBoxes());
        return data.EnumerateArray().Select(x => x.GetProperty("Id").GetInt32()).ToList();
    }

    private static async Task<decimal> BalanceAsync(AppDbContext db, int boxId)
        => await db.CashBoxes.AsNoTracking().Where(b => b.Id == boxId)
            .Select(b => b.Balance).SingleAsync();

    private async Task<int> SeedBranchAsync(string code, string name)
    {
        await using var db = NewContext();
        var branch = new Branch { Code = code, Name = name, IsActive = true, CreatedAt = DateTime.Now };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();
        return branch.Id;
    }

    private async Task<int> SeedUserAsync(string username, string fullName, int branchId,
        string role = "Employee", string branchScope = "Assigned", string status = "Active")
    {
        await using var db = NewContext();
        var user = new User
        {
            Username = username,
            Password = "x",
            FullName = fullName,
            Role = role,
            Status = status,
            BranchId = branchId,
            BranchScope = branchScope,
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task<int> SeedBoxAsync(string code, string name, string currency, decimal balance,
        int? custodianId, int? branchId, bool isMain = false)
    {
        await using var db = NewContext();
        var box = new CashBox
        {
            Code = code,
            Name = name,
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

    private async Task<int> SeedProductAsync(string name, decimal cost, decimal sell, int quantity)
    {
        await using var db = NewContext();
        var product = new Product
        {
            Code = "P-" + Guid.NewGuid().ToString("N")[..8],
            Name = name,
            Unit = "قطعة",
            CostPrice = cost,
            SellPrice = sell,
            PriceCurrency = "SYP",
            Quantity = quantity,
            IsActive = true,
            CreatedAt = DateTime.Now
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product.Id;
    }

    private async Task<int> SeedSettlementAsync(string number, string kind, int branchId,
        int? custodianId, int fromBoxId, int toBoxId, decimal amount)
    {
        await using var db = NewContext();
        var row = new BranchSettlement
        {
            Number = number,
            Kind = kind,
            BranchId = branchId,
            CustodianUserId = custodianId,
            FromCashBoxId = fromBoxId,
            ToCashBoxId = toBoxId,
            Amount = amount,
            BalanceBefore = amount,
            BalanceAfter = 0m,
            Status = "Settled",
            Method = "Cash",
            Date = DateTime.Now,
            CreatedAt = DateTime.Now
        };
        db.BranchSettlements.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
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
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: سلوكُ رؤيةِ العهدةِ يُقاسُ على قاعدةٍ حقيقيةٍ لا على ذاكرة.";
        }
    }
}
