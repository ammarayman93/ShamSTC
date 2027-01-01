using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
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
/// «تعذّرت التصفية» ليست سبباً، والزرُّ المعطَّلُ بلا عبارةٍ يجعلُ الموظفَ يظنُّ نظامَهُ
/// معطوباً وهو ينتظرُ سلفةً. القياسُ هنا على قاعدةٍ حقيقيةٍ ومن بوابةِ الشاشةِ نفسها
/// (Controller مباشرةً): كلُّ رفضٍ يصلُ برمزِه — 403 لغيرِ الحاملِ و409 لحالةِ السندِ
/// و400 لخطأِ الطلبِ — وبسطرٍ في سجلِّ التدقيقِ، ولا يتحرَّكُ مالٌ قبلَ الحواجزِ.
/// </summary>
public sealed class CustodySettlementGateTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public CustodySettlementGateTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_gate_{Guid.NewGuid():N}";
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

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .Options;
        _secrets = new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

        await using var context = new AppDbContext(_options!, _secrets!);
        await context.Database.EnsureCreatedAsync();
        await SeedLedgerAccountsAsync();
        // الكتالوجُ حاضرٌ كما في الإنتاجِ: المحاسبُ يعتمدُ السندَ لأنَّ قالبَ دورِهِ يمنحُ
        // «cashboxes.custody.override»، لا لأنَّ اسمَهُ مكتوبٌ في عمودِ الدورِ. بلا هذهِ
        // السطورِ يقيسُ القسمُ قاعدةً بلا صلاحياتٍ، لا قرارَ شاشةِ الأدوارِ.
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

    // ==================== الرمزُ يصلُ كما قرَّرتُهُ الخدمةُ ====================

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task ForeignCustody_RequestHandover_IsForbiddenAndMovesNoMoney()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder-a", branch);
        var nosy = await SeedUserAsync("nosy-a", branch);
        await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-A-SYP", "SYP", 40m, holder, branch);

        var (status, body) = Await(await Gate(nosy, "Employee").RequestHandover(
            new HandoverRequestDto { CashBoxId = custody }));

        Assert.Equal(403, status);
        Assert.False(body.Success);
        OrdinalText.Has("عهدَةُ موظّفٍ آخر", body.Message);
        Assert.Equal(40m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync("ACT"));
        Assert.Equal(0, await SettlementsAsync());
        await using var db = NewContext();
        Assert.Equal("Denied", await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "RequestHandover/Refused")
            .Select(a => a.Outcome).SingleAsync());
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task PendingDuplicate_SecondRequest_IsConflictNamingTheVoucher()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder-b", branch);
        await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-B-SYP", "SYP", 30m, holder, branch);

        var first = await Gate(holder, "Employee").RequestHandover(
            new HandoverRequestDto { CashBoxId = custody });
        var number = ((OkObjectResult)first).Value is ApiResponse<SettlementDto> ok
            ? ok.Data!.Number : "";
        OrdinalText.Has("STL-", number);

        var (status, body) = Await(await Gate(holder, "Employee").RequestHandover(
            new HandoverRequestDto { CashBoxId = custody }));

        Assert.Equal(409, status);
        OrdinalText.Has("طلبُ تفريغٍ معلّقٌ بالفعل", body.Message);
        OrdinalText.Has(number, body.Message);
        Assert.Equal(30m, await BalanceAsync(custody));
        Assert.Equal(1, await SettlementsAsync());
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task UsdCustodyIntoSypMain_IsConflictAndNoSilentRate()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder-cur", branch);
        await SeedBoxAsync("ACT", "SYP", 500m, null, branch, isMain: true);
        var usd = await SeedBoxAsync("CUST-HOLDER-CUR-USD", "USD", 20m, holder, branch);

        var (status, body) = Await(await Gate(holder, "Employee").RequestHandover(
            new HandoverRequestDto { CashBoxId = usd }));

        Assert.Equal(409, status);
        OrdinalText.Has("USD", body.Message);
        OrdinalText.Has("SYP", body.Message);
        Assert.Equal(20m, await BalanceAsync(usd));
        Assert.Equal(500m, await BalanceAsync("ACT"));
        Assert.Equal(0, await SettlementsAsync());
        Assert.Equal(0, await TransactionsAsync());
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task EmptyCustody_RequestIsConflict_BecauseThereIsNothingToCount()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder-zero", branch);
        await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-ZERO-SYP", "SYP", 0m, holder, branch);

        var (status, body) = Await(await Gate(holder, "Employee").RequestHandover(
            new HandoverRequestDto { CashBoxId = custody }));

        Assert.Equal(409, status);
        OrdinalText.Has("لا شيء في", body.Message);
        Assert.Equal(0, await SettlementsAsync());
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task ApproveByHolder_IsForbidden_SurrendersNothing()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder-own", branch);
        await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-OWN-SYP", "SYP", 60m, holder, branch);
        var id = await RequestPendingAsync(custody, holder);

        var (status, body) = Await(await Gate(holder, "Employee").ApproveHandover(id,
            new ApproveHandoverDto { CountedAmount = 60m, Method = "Cash" }));

        Assert.Equal(403, status);
        OrdinalText.Has("قرار المحاسب أو الإدارة", body.Message);
        Assert.Equal(60m, await BalanceAsync(custody));
        Assert.Equal("Pending", await StatusAsync(id));
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task ApprovedTwice_IsConflict_JournalPostedOnce()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder-twice", branch);
        var accountant = await SeedUserAsync("accountant-twice", branch, role: "Accountant");
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-TWICE-SYP", "SYP", 40m, holder, branch);
        var id = await RequestPendingAsync(custody, holder);

        var first = await Gate(accountant, "Accountant").ApproveHandover(id,
            new ApproveHandoverDto { CountedAmount = 40m, Method = "Cash" });
        Assert.IsType<OkObjectResult>(first);

        var (status, body) = Await(await Gate(accountant, "Accountant").ApproveHandover(id,
            new ApproveHandoverDto { CountedAmount = 40m, Method = "Cash" }));

        Assert.Equal(409, status);
        OrdinalText.Has("معتمدٌ سابقاً", body.Message);
        Assert.Equal(140m, await BalanceAsync(main));
        Assert.Equal(0m, await BalanceAsync(custody));
        await using var db = NewContext();
        Assert.Equal(1, await db.JournalEntries.AsNoTracking()
            .CountAsync(e => e.ReferenceNumber == $"AUTO-STL-{id}"));
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task CountedShort_MovesCountedMoneyOnly_AndShortageIsReceivable()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder-short", branch);
        var accountant = await SeedUserAsync("accountant-short", branch, role: "Accountant");
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-SHORT-SYP", "SYP", 40m, holder, branch);
        var id = await RequestPendingAsync(custody, holder);

        // الطلبُ وحدَهُ لا يُحرِّكُ ليرةً: الرصيدُ الكتابيُّ ما زالَ في العهدةِ قبلَ العدِّ.
        Assert.Equal(40m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));

        var result = await Gate(accountant, "Accountant").ApproveHandover(id,
            new ApproveHandoverDto { CountedAmount = 35m, Method = "Cash", Notes = "عدٌّ ناقصٌ بخمس" });
        Assert.IsType<OkObjectResult>(result);

        Assert.Equal(0m, await BalanceAsync(custody));
        Assert.Equal(135m, await BalanceAsync(main));

        await using var db = NewContext();
        var s = await db.BranchSettlements.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal("Settled", s.Status);
        Assert.Equal(35m, s.Amount);
        Assert.Equal(40m, s.BalanceBefore);
        Assert.Equal(0m, s.BalanceAfter);
        Assert.Equal(5m, s.ShortageAmount);
        Assert.Equal(0m, s.SurplusAmount);
        Assert.Equal(accountant, s.ApprovedByUserId);

        var entry = await db.JournalEntries.AsNoTracking()
            .Include(e => e.Lines).ThenInclude(l => l.Account)
            .SingleAsync(e => e.ReferenceNumber == $"AUTO-STL-{id}");
        Assert.Equal(5m, entry.Lines.Where(l => l.Account.Code == "1402").Sum(l => l.Debit));
        Assert.Equal(5m, await db.Accounts.AsNoTracking()
            .Where(a => a.Code == "1402").Select(a => a.CurrentBalance).SingleAsync());

        // الذرّيةُ: حركتانِ لا واحدةٌ —Out من العهدةِ بالكتابيِّ وIn للرئيسيِّ بالمعدودِ.
        var trx = await db.CashBoxTransactions.AsNoTracking()
            .Where(t => t.ReferenceType == "Settlement" && t.ReferenceId == id)
            .Select(t => new { t.CashBoxId, t.Direction, t.Amount }).ToListAsync();
        Assert.Equal(2, trx.Count);
        Assert.Equal(40m, trx.Single(t => t.CashBoxId == custody && t.Direction == "Out").Amount);
        Assert.Equal(35m, trx.Single(t => t.CashBoxId == main && t.Direction == "In").Amount);

        Assert.Equal("Success", await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "ApproveHandover").Select(a => a.Outcome).SingleAsync());
        OrdinalText.Has("عجز", (await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "ApproveHandover").Select(a => a.Details).SingleAsync())!);
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task NegativeCountedAmount_IsBadRequest_NotATrippledVoucher()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder-neg", branch);
        var accountant = await SeedUserAsync("accountant-neg", branch, role: "Accountant");
        await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-NEG-SYP", "SYP", 25m, holder, branch);
        var id = await RequestPendingAsync(custody, holder);

        var (status, body) = Await(await Gate(accountant, "Accountant").ApproveHandover(id,
            new ApproveHandoverDto { CountedAmount = -5m, Method = "Cash" }));

        Assert.Equal(400, status);
        OrdinalText.Has("لا يكون سالباً", body.Message);
        Assert.Equal(25m, await BalanceAsync(custody));
        Assert.Equal("Pending", await StatusAsync(id));
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task AdvanceByEmployee_IsForbidden_AndBoxKeepsItsBalance()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder-adv", branch);
        await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-ADV-SYP", "SYP", 10m, holder, branch);

        var (status, body) = Await(await Gate(holder, "Employee").CustodyAdvance(
            new CustodyAdvanceDto { CashBoxId = custody, Amount = 50m, Notes = "سلفة" }));

        Assert.Equal(403, status);
        OrdinalText.Has("قرار المحاسب أو الإدارة", body.Message);
        Assert.Equal(10m, await BalanceAsync(custody));
        Assert.Equal(0, await TransactionsAsync());
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task SettleBranchBoxAboveBalance_IsConflict_AndTheLedgerStaysClosed()
    {        var branch = await SeedBranchAsync();
        await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var boxB = await SeedBoxAsync("BR-B", "SYP", 20m, null, branch);

        // صندوقُ مركزٍ بلا حاملٍ يبقى في مسارِ التصفيةِ المباشرةِ: السندُ ذو المرحلتينِ للعهدةِ.
        var accountant = await SeedUserAsync("accountant-settle", branch, role: "Accountant");
        var (status, body) = Await(await Gate(accountant, "Accountant").Settle(
            new SettleDto { FromCashBoxId = boxB, Full = false, Amount = 50m, Method = "Cash" }));

        Assert.Equal(409, status);
        OrdinalText.Has("أعلى من رصيد", body.Message);
        Assert.Equal(20m, await BalanceAsync(boxB));
        Assert.Equal(0, await SettlementsAsync());
        Assert.Equal(0, await TransactionsAsync());
    }

    // ==================== الشاشةُ لا تُعطَّلُ بلا سببٍ ====================

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task Options_NamesTheCauseOfEveryBlockedCustody()
    {
        var branch = await SeedBranchAsync();
        var a = await SeedUserAsync("opt-a", branch);
        var b = await SeedUserAsync("opt-b", branch);
        var c = await SeedUserAsync("opt-c", branch);
        var d = await SeedUserAsync("opt-d", branch);
        await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var idle = await SeedBoxAsync("CUST-OPT-A-SYP", "SYP", 25m, a, branch);
        var zero = await SeedBoxAsync("CUST-OPT-B-SYP", "SYP", 0m, b, branch);
        var usd = await SeedBoxAsync("CUST-OPT-C-USD", "USD", 15m, c, branch);
        var open = await SeedBoxAsync("CUST-OPT-D-SYP", "SYP", 12m, d, branch);
        await RequestPendingAsync(idle, a);

        var options = await Settlements(null).Options();
        var root = ((OkObjectResult)options).Value is ApiResponse<object> ok
            ? Json(ok.Data!) : throw new Exception("لا غلافَ للخياراتِ");

        var boxes = root.GetProperty("boxes").EnumerateArray().ToList();
        Assert.True(root.GetProperty("canSettle").GetBoolean());

        var byId = boxes.ToDictionary(x => x.GetProperty("Id").GetInt32());
        Assert.False(byId[zero].GetProperty("Settlable").GetBoolean());
        OrdinalText.Has("رصيدُ الصندوق صفرٌ", Str(byId[zero], "SettlableReason"));
        Assert.False(byId[usd].GetProperty("Settlable").GetBoolean());
        OrdinalText.Has("USD", Str(byId[usd], "SettlableReason"));
        OrdinalText.Has("SYP", Str(byId[usd], "SettlableReason"));
        Assert.False(byId[idle].GetProperty("Settlable").GetBoolean());
        OrdinalText.Has("سندُ تفريغٍ معلَّقٌ", Str(byId[idle], "SettlableReason"));

        // والصندوقُ المستوفي يبقى مفتوحاً بلا سببٍ ملصَقٍ به، وإلا صارَ «السببُ» ضجيجاً.
        Assert.True(byId[open].GetProperty("Settlable").GetBoolean());
        Assert.Equal("", Str(byId[open], "SettlableReason"));
        Assert.Equal("", Str(root, "reason"));
    }

    // ==================== أدوات ====================

    private AppDbContext NewContext() => new(_options!, _secrets!);

    private static (int Status, ApiResponse<string> Body) Await(IActionResult result)
    {
        var obj = Assert.IsType<ObjectResult>(result);
        return (obj.StatusCode!.Value, Assert.IsType<ApiResponse<string>>(obj.Value));
    }

    private SettlementService Service(AppDbContext db) => new(
        db,
        CashBoxServiceFor(db),
        new BranchScopeService(db, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor()),
        NullLogger<SettlementService>.Instance);

    private CashBoxService CashBoxServiceFor(AppDbContext db) => new(
        db,
        new AccountingService(db),
        new BranchScopeService(db, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor()),
        NullLogger<CashBoxService>.Instance,
        new AuditService(db, new HttpContextAccessor(), NullLogger<AuditService>.Instance));

    /// <summary>
    /// بوابةُ الشاشةِ بحاملِ هويةٍ: الصلاحياتُ في المتوسِطةِ لا هنا، فما يُقاسُ هو ما
    /// تخرِجُهُ الخدمةُ من رمزٍ وسطرُ السجلِّ الذي يُشهَدُ عليهِ.
    /// </summary>
    private SettlementsController Gate(int userId, string role)
    {
        var db = NewContext();
        var http = new DefaultHttpContext { User = Staff(userId, role) };
        var controller = new SettlementsController(
            Service(db),
            new AuditService(db, new HttpContextAccessor { HttpContext = http }, NullLogger<AuditService>.Instance),
            NullLogger<SettlementsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        return controller;
    }

    private SettlementsController Settlements(int? userId)
    {
        var db = NewContext();
        var http = userId == null
            ? new DefaultHttpContext()
            : new DefaultHttpContext { User = Staff(userId.Value, "Accountant") };
        return new SettlementsController(
            Service(db),
            new AuditService(db, new HttpContextAccessor { HttpContext = http }, NullLogger<AuditService>.Instance),
            NullLogger<SettlementsController>.Instance)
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

    private async Task<int> RequestPendingAsync(int custodyBoxId, int holderId)
    {
        var result = await Gate(holderId, "Employee").RequestHandover(
            new HandoverRequestDto { CashBoxId = custodyBoxId });
        var ok = Assert.IsType<OkObjectResult>(result);
        return Assert.IsType<ApiResponse<SettlementDto>>(ok.Value).Data!.Id;
    }

    private async Task<int> SettlementsAsync()
    {
        await using var db = NewContext();
        return await db.BranchSettlements.CountAsync();
    }

    private async Task<int> TransactionsAsync()
    {
        await using var db = NewContext();
        return await db.CashBoxTransactions.CountAsync();
    }

    private async Task<string> StatusAsync(int id)
    {
        await using var db = NewContext();
        return await db.BranchSettlements.AsNoTracking()
            .Where(x => x.Id == id).Select(x => x.Status).SingleAsync();
    }

    private async Task<decimal> BalanceAsync(int boxId)
    {
        await using var db = NewContext();
        return await db.CashBoxes.AsNoTracking().Where(b => b.Id == boxId)
            .Select(b => b.Balance).SingleAsync();
    }

    private async Task<decimal> BalanceAsync(string code)
    {
        await using var db = NewContext();
        return await db.CashBoxes.AsNoTracking().Where(b => b.Code == code)
            .Select(b => b.Balance).SingleAsync();
    }

    private async Task<int> SeedBranchAsync()
    {
        await using var db = NewContext();
        var branch = new Branch { Code = $"BR-{Guid.NewGuid():N}".Substring(0, 12), Name = "مركزٌ للبوابةِ", IsActive = true, CreatedAt = DateTime.Now };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();
        return branch.Id;
    }

    private async Task<int> SeedUserAsync(string username, int branchId, string role = "Employee")
    {
        await using var db = NewContext();
        var user = new User
        {
            Username = username,
            Password = "x",
            FullName = username,
            Role = role,
            Status = "Active",
            BranchId = branchId,
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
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

    private static JsonElement Json(object value) =>
        JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement;

    private static string Str(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var v) &&
            !element.TryGetProperty(char.ToLowerInvariant(name[0]) + name.Substring(1), out v))
            throw new InvalidOperationException($"حقلٌ مفقودٌ في الخياراتِ: {name}");
        return v.ValueKind == JsonValueKind.Null ? "" : v.GetString() ?? "";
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
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: السلوكُ يُقاسُ على قاعدةٍ رميةٍ لا على ذاكرةٍ.";
        }
    }
}
