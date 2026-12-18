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
/// حذفُ «تصفيةُ العهدةِ تُفرِّغُ في الرئيسيِّ بزوجٍ متوازنٍ» من ملفِ السلوكِ لم يكن
/// إسقاطَ حارسٍ بل استبدالَ عقدٍ: السطرُ ٣٣٧ من SettlementService يرفضُ اليومَ التصفيةَ
/// المباشرةَ لعهدةِ موظفٍ على الحاملِ والمشرفِ معاً. القياسُ هنا على قاعدةٍ حقيقيةٍ،
/// لا على نصٍّ في ملفٍ. ثغرتانِ تُغلَقانِ هنا: أن ينفذَ أحدهم تصفيةً تتجاوزُ السندَ،
/// أو أن تتحرَّكَ قرشٌ واحدٌ قبلَ الرفضِ.
/// </summary>
public sealed class CustodySettlementSupersessionTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public CustodySettlementSupersessionTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_settle_{Guid.NewGuid():N}";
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
    [Trait("Layer", "db")]
    public async Task CustodyBox_DirectSettle_IsRefusedAndMovesNoMoney()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 40m, holder, branch);

        var refused = await Assert.ThrowsAsync<Exception>(() => Settle().SettleAsync(
            new SettleDto { FromCashBoxId = custody, Full = true, Method = "Cash" },
            holder, actorIsSupervisor: false));

        OrdinalText.Has("سندٍ من مرحلتين", refused.Message);
        Assert.Equal(40m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));

        await using var db = NewContext();
        Assert.Equal(0, await db.CashBoxTransactions.CountAsync());
        Assert.Equal(0, await db.BranchSettlements.CountAsync());
    }

    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task CustodyBox_SupervisorFlagDoesNotBypassTheVoucher()
    {
        var branch = await SeedBranchAsync();
        var holder = await SeedUserAsync("holder2", branch);
        var accountant = await SeedUserAsync("accountant2", branch, role: "Accountant");
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER2-SYP", "SYP", 25m, holder, branch);

        // رفْعُ الرايةِ لم يعدْ طريقاً مختصراً: الحاملُ وغيرُ الحاملِ والمشرفُ كلُّهُمْ
        // إلى السندِ ذي المرحلتينِ، وإلا بقيَتْ في البابِ ثغرةُ «مشرفٌ يفرِّغُ عهدةَ جارِه».
        var asHolder = await Assert.ThrowsAsync<Exception>(() => Settle().SettleAsync(
            new SettleDto { FromCashBoxId = custody, Full = true, Method = "Cash" },
            holder, actorIsSupervisor: true));
        OrdinalText.Has("سندٍ من مرحلتين", asHolder.Message);

        var asOther = await Assert.ThrowsAsync<Exception>(() => Settle().SettleAsync(
            new SettleDto { FromCashBoxId = custody, Full = true, Method = "Cash" },
            accountant, actorIsSupervisor: true));
        OrdinalText.Has("سندٍ من مرحلتين", asOther.Message);

        Assert.Equal(25m, await BalanceAsync(custody));
        Assert.Equal(100m, await BalanceAsync(main));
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

    private async Task<int> SeedBranchAsync()
    {
        await using var db = NewContext();
        var branch = new Branch { Code = "BR-1", Name = "المركز الأول", IsActive = true, CreatedAt = DateTime.Now };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();
        return branch.Id;
    }

    private async Task<int> SeedUserAsync(string username, int branchId, string role = "Employee", string status = "Active")
    {
        await using var db = NewContext();
        var user = new User
        {
            Username = username,
            Password = "x",
            FullName = username,
            Role = role,
            Status = status,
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

    private async Task<decimal> BalanceAsync(int boxId)
    {
        await using var db = NewContext();
        return await db.CashBoxes.AsNoTracking().Where(b => b.Id == boxId)
            .Select(b => b.Balance).SingleAsync();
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
