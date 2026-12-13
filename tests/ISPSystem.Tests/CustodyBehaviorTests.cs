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
/// قياسُ العهدةِ على قاعدةٍ حقيقية: البوّابةُ تُجرَّبُ حيث ترمي، لا حيث تُقرأ. لكلِّ
/// اختبارٍ هنا قاعدةٌ عازلةٌ تُبنى من نموذجِ التطبيقِ ثم تُهمَل، فيبقى المالُ خارجَ
/// أيِّ بياناتِ عميل، وكلُّ فحصٍ يشهدُ على سلوكِ الخادمِ لا على نصٍّ في ملف.
/// </summary>
public sealed class CustodyBehaviorTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public CustodyBehaviorTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_custody_{Guid.NewGuid():N}";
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
    public async Task ManualMovement_RefusesACustodyBoxThatIsNotTheCallers()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var other = await SeedUserAsync("colleague", branch);
        var box = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 10m, owner, branch);

        var ex = await Assert.ThrowsAsync<Exception>(() => Cash().ManualMovement(
            new ManualCashMovementDto { CashBoxId = box, Direction = "In", Amount = 5m },
            other, actorIsSupervisor: false));

        Assert.Contains("عهدَةُ موظّفٍ آخر", ex.Message);
        Assert.Equal(10m, await BalanceAsync(box));
    }

    [MySqlFact]
    public async Task ManualMovement_AllowsTheHolderAndASupervisorButNotABackgroundCaller()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var supervisor = await SeedUserAsync("accountant", branch);
        var box = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 10m, owner, branch);
        await SeedAccountAsync("1101");
        await SeedAccountAsync("4201");

        await Cash().ManualMovement(
            new ManualCashMovementDto { CashBoxId = box, Direction = "In", Amount = 5m },
            owner, actorIsSupervisor: false);
        Assert.Equal(15m, await BalanceAsync(box));

        // مشرفٌ يمرّ صريحاً — التصفيةُ الاستثنائيةُ مشروطةٌ بعلمِه لا بتخمينِ الدور.
        await Cash().ManualMovement(
            new ManualCashMovementDto { CashBoxId = box, Direction = "In", Amount = 5m },
            supervisor, actorIsSupervisor: true);
        Assert.Equal(20m, await BalanceAsync(box));

        // تدفّقٌ خلفيٌّ بلا مستخدمٍ لا يملك عهدةَ أحد: صندوقُ الشركةِ وحدَه يلمسه.
        var ex = await Assert.ThrowsAsync<Exception>(() => Cash().ManualMovement(
            new ManualCashMovementDto { CashBoxId = box, Direction = "In", Amount = 1m },
            userId: null, actorIsSupervisor: false));
        Assert.Contains("عهدَةُ موظّفٍ آخر", ex.Message);
        Assert.Equal(20m, await BalanceAsync(box));
    }

    [MySqlFact]
    public async Task Transfer_RefusesBothLeavingAndEnteringAnotherHoldersCustody()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var other = await SeedUserAsync("colleague", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 50m, owner, branch);

        var leaving = await Assert.ThrowsAsync<Exception>(() => Cash().Transfer(
            new CashBoxTransferDto { FromCashBoxId = custody, ToCashBoxId = main, Amount = 10m },
            other, actorIsSupervisor: false));
        Assert.Contains("عهدَةُ موظّفٍ آخر", leaving.Message);

        var entering = await Assert.ThrowsAsync<Exception>(() => Cash().Transfer(
            new CashBoxTransferDto { FromCashBoxId = main, ToCashBoxId = custody, Amount = 10m },
            other, actorIsSupervisor: false));
        Assert.Contains("عهدَةُ موظّفٍ آخر", entering.Message);

        Assert.Equal(100m, await BalanceAsync(main));
        Assert.Equal(50m, await BalanceAsync(custody));

        // المشرفُ ينقلُ بين اليدِ والخزينة كما في التصفيةِ المسجَّلة، ويبقى المالُ متوازناً.
        await Cash().Transfer(
            new CashBoxTransferDto { FromCashBoxId = main, ToCashBoxId = custody, Amount = 10m },
            other, actorIsSupervisor: true);
        Assert.Equal(90m, await BalanceAsync(main));
        Assert.Equal(60m, await BalanceAsync(custody));
    }

    [MySqlFact]
    public async Task Settle_MovesTheHoldersCustodyIntoTheMainBoxAsOneBalancedPair()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var other = await SeedUserAsync("colleague", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 40m, owner, branch);

        var settled = await Settle().SettleAsync(
            new SettleDto { FromCashBoxId = custody, Full = true, Method = "Cash" },
            owner, actorIsSupervisor: false);

        Assert.Equal("Settled", settled.Status);
        Assert.Equal("Custodian", settled.Kind);
        Assert.Equal(40m, settled.Amount);
        Assert.Equal(0m, await BalanceAsync(custody));
        Assert.Equal(140m, await BalanceAsync(main));

        await using var db = NewContext();
        var pair = await db.CashBoxTransactions.AsNoTracking()
            .Where(t => t.ReferenceType == "Settlement" && t.ReferenceId == settled.Id)
            .ToListAsync();
        Assert.Equal(2, pair.Count);
        Assert.Contains(pair, t => t.CashBoxId == custody && t.Direction == "Out" && t.Amount == 40m);
        Assert.Contains(pair, t => t.CashBoxId == main && t.Direction == "In" && t.Amount == 40m);

        // عهدةُ زميلٍ لا يصفّيها الموظّفُ ولو فرغت؛ والمشرفُ وحدَه يملكها.
        var second = await SeedBoxAsync("CUST-HOLDER2-SYP", "SYP", 10m, owner, branch);
        var refused = await Assert.ThrowsAsync<Exception>(() => Settle().SettleAsync(
            new SettleDto { FromCashBoxId = second, Full = true, Method = "Cash" },
            other, actorIsSupervisor: false));
        Assert.Contains("عهدَةُ موظّفٍ آخر", refused.Message);

        await Settle().SettleAsync(
            new SettleDto { FromCashBoxId = second, Full = true, Method = "Cash" },
            other, actorIsSupervisor: true);
        Assert.Equal(150m, await BalanceAsync(main));
    }

    [MySqlFact]
    public async Task Pickers_PreferTheActorsCustodyForReceiptsButNeverForgeAnothers()
    {
        var branch = await SeedBranchAsync();
        var owner = await SeedUserAsync("holder", branch);
        var other = await SeedUserAsync("colleague", branch);
        var main = await SeedBoxAsync("ACT", "SYP", 100m, null, branch, isMain: true);
        var custody = await SeedBoxAsync("CUST-HOLDER-SYP", "SYP", 0m, owner, branch);
        var foreign = await SeedBoxAsync("CUST-COLLEAGUE-SYP", "SYP", 0m, other, branch);

        var receipt = await Cash().PickReceiptBoxAsync(
            null, branch, "SYP", "ACT", "ACT", actorUserId: owner);
        Assert.Equal(custody, receipt.Id);

        var company = await Cash().PickSettlementBoxAsync(
            null, branch, "SYP", "Cash", "ACT", owner, actorIsSupervisor: false, preferCustody: false);
        Assert.Equal(main, company!.Id);

        var preferred = await Cash().PickSettlementBoxAsync(
            null, branch, "SYP", "Cash", "ACT", owner, actorIsSupervisor: false, preferCustody: true);
        Assert.Equal(custody, preferred!.Id);

        var forged = await Assert.ThrowsAsync<Exception>(() => Cash().PickSettlementBoxAsync(
            foreign, branch, "SYP", "Cash", "ACT", owner, actorIsSupervisor: false));
        Assert.Contains("عهدَةُ موظّفٍ آخر", forged.Message);
    }

    /// <summary>
    /// الترقيةُ الحقيقية على قاعدةٍ عازلة: ACT وحدَه رئيسيٌّ نشط، ولكلِّ نشطٍ جيبانِ
    /// فارغانِ لا ثالث، والمعطَّلُ بلا جيب، والشركاتُ لم تُمسَّ أرصدتُها. تُعاد الترقيةُ
    /// فلا يُضاف صفٌّ ثانٍ، والفهرسانِ الفريدانِ يرفضان ما يُهدَّدُ بهما.
    /// </summary>
    [MySqlFact]
    public async Task Upgrade_SeedsTwoEmptyCustodyBoxesPerActiveUserAndStaysIdempotent()
    {
        var branch = await SeedBranchAsync();
        var active1 = await SeedUserAsync("active1", branch);
        var active2 = await SeedUserAsync("active2", branch);
        var inactive = await SeedUserAsync("gone", branch, status: "Inactive");
        var act = await SeedBoxAsync("ACT", "SYP", 77m, null, branch);
        var oldMain = await SeedBoxAsync("XMAIN", "SYP", 5m, null, branch, isMain: true);

        await RunUpgradeAsync();
        AssertNoCustodyFailures();

        await using (var db = NewContext())
        {
            var mains = await db.CashBoxes.AsNoTracking()
                .Where(b => b.IsMain && b.IsActive).ToListAsync();
            Assert.Single(mains);
            Assert.Equal("ACT", mains[0].Code);

            var custody = await db.CashBoxes.AsNoTracking()
                .Where(b => b.CustodianUserId != null).ToListAsync();
            Assert.Equal(4, custody.Count);
            Assert.Equal(2, custody.Count(b => b.CustodianUserId == active1));
            Assert.Equal(2, custody.Count(b => b.CustodianUserId == active2));
            Assert.DoesNotContain(custody, b => b.CustodianUserId == inactive);
            Assert.Equal(new[] { "SYP", "USD" },
                custody.Where(b => b.CustodianUserId == active1).Select(b => b.Currency).OrderBy(c => c).ToArray());
            Assert.All(custody, b =>
            {
                Assert.Equal(0m, b.Balance);
                Assert.True(b.IsActive);
                Assert.False(b.IsMain);
                Assert.Equal(branch, b.BranchId ?? -1);
                Assert.Contains("عهدة آلية", b.Notes);
                Assert.True(b.CreatedAt > DateTime.Now.AddMinutes(-5));
            });

            // المالُ القديمُ لا يتحرّك بترقيةٍ تُنشئ جيوباً: أرصدةُ الشركةِ كما كانت.
            Assert.Equal(77m, (await db.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == act)).Balance);
            Assert.Equal(5m, (await db.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == oldMain)).Balance);
        }

        Assert.True(await IndexExistsAsync("UQ_CashBoxes_OneMain"));
        Assert.True(await IndexExistsAsync("UQ_CashBoxes_CustodianCurrency"));

        // عهدةٌ ثانيةٌ بالعملةِ نفسِها لصاحبٍ واحدٍ تُرفَضُ من القاعدةِ لا من الخادمِ.
        var duplicateCustody = await Assert.ThrowsAsync<MySqlException>(() => ExecuteRawAsync(
            "INSERT INTO CashBoxes (Code, Name, Currency, Balance, IsActive, IsMain, CustodianUserId, CreatedAt) " +
            $"VALUES ('DUP-CUST', 'مكرر', 'SYP', 0, 1, 0, {active1}, NOW())"));
        Assert.Equal(1062, duplicateCustody.Number);

        // رئيسيٌّ نشطٌ ثانٍ يُرفَضُ بالفهرسِ المولَّدِ نفسه.
        var duplicateMain = await Assert.ThrowsAsync<MySqlException>(() => ExecuteRawAsync(
            "UPDATE CashBoxes SET IsMain = 1 WHERE Code = 'XMAIN'"));
        Assert.Equal(1062, duplicateMain.Number);

        await RunUpgradeAsync();
        AssertNoCustodyFailures();
        await using var again = NewContext();
        Assert.Equal(4, await again.CashBoxes.CountAsync(b => b.CustodianUserId != null));
        Assert.Equal(1, await again.CashBoxes.CountAsync(b => b.IsMain && b.IsActive));
    }

    // ==================== أدوات ====================

    private AppDbContext NewContext() => new(_options!, _secrets!);

    private CashBoxService Cash()
    {
        var db = NewContext();
        var branches = new BranchScopeService(
            db, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor());
        return new CashBoxService(db, new AccountingService(db), branches,
            NullLogger<CashBoxService>.Instance,
            new AuditService(db, new HttpContextAccessor(), NullLogger<AuditService>.Instance));
    }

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

    private static void AssertNoCustodyFailures()
    {
        var ours = DatabaseUpgrader.Failures
            .Where(f => f.Contains("UQ_CashBoxes", StringComparison.Ordinal)
                        || f.Contains("MainFlag", StringComparison.Ordinal)
                        || f.Contains("CUST-", StringComparison.Ordinal))
            .ToList();
        Assert.True(ours.Count == 0,
            "فشلت عبارةٌ من عباراتِ العهدةِ في الترقية:" + Environment.NewLine + string.Join(Environment.NewLine, ours));
    }

    private async Task<int> SeedBranchAsync()
    {
        await using var db = NewContext();
        var branch = new Branch { Code = "BR-1", Name = "المركز الأول", IsActive = true, CreatedAt = DateTime.Now };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();
        return branch.Id;
    }

    private async Task<int> SeedUserAsync(string username, int branchId, string status = "Active")
    {
        await using var db = NewContext();
        var user = new User
        {
            Username = username,
            Password = "x",
            FullName = username,
            Role = "Employee",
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

    private async Task SeedAccountAsync(string code)
    {
        await using var db = NewContext();
        if (await db.Accounts.AnyAsync(a => a.Code == code)) return;
        db.Accounts.Add(new Account
        {
            Code = code,
            Name = code,
            Type = code.StartsWith("4") ? "Revenue" : "Asset",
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

    private async Task<bool> IndexExistsAsync(string indexName)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM information_schema.statistics " +
                              "WHERE table_schema = DATABASE() AND table_name = 'CashBoxes' AND index_name = @n";
        command.Parameters.AddWithValue("@n", indexName);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
    }

    private async Task ExecuteRawAsync(string sql)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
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
