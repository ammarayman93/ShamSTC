using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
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
/// عزلُ البيانات على قاعدةٍ رميةٍ بمركزينِ اصطناعيينِ: حمصٌ وطرطوس. المحورُ هنا ليس
/// «شركةً ثانيةً» — فلا يوجد في المخططِ عمودُ شركةٍ واحدٌ (يُقيسُ ذلك الاختبارُ الأخيرُ
/// لا يُفترض) — بل المحاورُ الأربعةُ الموجودة فعلاً: المركزُ والعهدَةُ والموزعُ والدور.
/// كلُّ إثباتٍ يقرأُ من القاعدةِ بعدَ تبديلِ الهويّةِ، لأنّ الخدماتَ تسمعُ النطاقَ من
/// HttpContext لا من وسيطٍ في التوقيع: بلا حقنِ جلسةٍ حقيقيةٍ يرجعُ النطاقُ مفتوحاً
/// («سياقٌ نظاميٌّ للمهامِّ الخلفية») فيخضرُ الاختبارُ كاذباً.
/// الوجهانِ اللذانِ يجبُ أن يُرى الفرقُ بينهما: القائمةُ المرشَّحةُ تعطي نظرة، والمنفذُ
/// بمعرّفٍ مباشرٍ كان يعطي تعديلاً وسداداً — فالحارسُ يُختَبَرُ من الطريقينِ معاً.
/// </summary>
public class BranchIsolationTests
{
    // ==================== القراءة ====================

    [MySqlFact]
    public async Task RestrictedStaff_SeesHisBranchRows_WhileOwnerSeesEveryBranch()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var branches = db.CreateBranches(context);
            var scope = await branches.CurrentAsync();

            Assert.False(scope.Unrestricted);
            Assert.Equal(new[] { db.HomsBranchId }, scope.BranchIds);
            Assert.Equal(db.HomsBranchId, scope.HomeBranchId);
            Assert.False(scope.Empty);

            // البطاقاتُ ثلاثتُها في القاعدة، والمُقيَّدُ لا يرى إلا بطاقةَ مركزِهِ:
            // بلا مركزٍ ليس ملكَهُ، وصفٌ بلا فرعٍ مسؤوليّةُ المالكِ لا أولِ موظّف.
            var visibleClients = await branches
                .Filter(context.Clients.AsNoTracking(), scope, c => c.BranchId)
                .Select(c => c.Id).ToListAsync();
            Assert.Equal(new[] { db.HomsClientId }, visibleClients);

            Assert.Equal(new[] { db.HomsClientId }, await branches.ScopedClientIds(scope).ToListAsync());

            // الاشتراكُ لا يملك فرعاً بل فرعَ عميلِه: التصفيةُ هنا EXISTS لا عمودٌ في الجدول.
            var subs = await db.CreateSubscriptions(context).GetAll(scope);
            Assert.All(subs, s => Assert.Equal(db.HomsClientId, s.ClientId));
            Assert.Single(subs);

            // صفحةُ الفواتيرِ محروسةٌ من نفسِ النطاق، لا من فلترٍ ترسلُهُ الواجهة.
            var page = await db.CreateInvoices(context).GetPagedDetailed(1, 50);
            Assert.Equal(1, page.Total);
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.OwnerId, "Admin");
            var branches = db.CreateBranches(context);
            var scope = await branches.CurrentAsync();

            Assert.True(scope.Unrestricted);
            Assert.Empty(scope.BranchIds);

            var allClients = await branches
                .Filter(context.Clients.AsNoTracking(), scope, c => c.BranchId)
                .Select(c => c.Id).ToListAsync();
            Assert.Equal(3, allClients.Count);
            Assert.Contains(db.HomelessClientId, allClients);

            Assert.Equal(3, (await db.CreateSubscriptions(context).GetAll(scope)).Count);
            Assert.Equal(2, (await db.CreateInvoices(context).GetPagedDetailed(1, 50)).Total);
        }
    }

    // ==================== الفلترُ المطلوبُ خارجَ النطاق ====================

    [MySqlFact]
    public async Task ForeignBranchFilter_IsRefusedOutright_NotAnsweredWithAnEmptyPage()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using var context = db.CreateContext();
        db.ActAs(db.HomsStaffId, "Employee");
        var branches = db.CreateBranches(context);
        var scope = await branches.CurrentAsync();

        // «لا وجود» و«لا إذن» جوابانِ مختلفان: القائمةُ الفارغةُ تُطفيءُ شكَّ الموظّفِ
        // في سجلٍّ موجود، والرفضُ يقولُ لهُ إنَّ السجلَّ هناك لكن لا يدَ له فيه.
        var refused = Assert.Throws<BranchScopeException>(
            () => branches.EnsureFilter(scope, db.TartusBranchId, "الفرع المطلوب"));
        OrdinalText.Has("خارج مراكزك", refused.Message);

        // بلا طلبِ فرعٍ لا تضييق: الرفضُ يكونُ على فرعٍ مسمّى خارجَ النطاق لا على فراغِ المنتقي.
        branches.EnsureFilter(scope, null, "الفرع المطلوب");
        Assert.Null(branches.Deny(scope, db.HomsBranchId));
        var denied = Assert.IsType<ObjectResult>(branches.Deny(scope, db.TartusBranchId, "المركز"));
        Assert.Equal(403, denied.StatusCode);
        Assert.Contains(db.HomsBranchId,
            Assert.IsType<List<int>>(denied.Value.GetType().GetProperty("allowed").GetValue(denied.Value)));

        // المنفذُ المسمّىُ بالفرعِ يمرُّ بنفسِ الحارس: لا يفتحُ باباً خلفَ القائمة.
        await Assert.ThrowsAsync<BranchScopeException>(() =>
            db.CreateInvoices(context).GetPagedDetailed(1, 50, db.TartusBranchId));
    }

    // ==================== الوسمُ عندَ الكتابة ====================

    [MySqlFact]
    public async Task NewDocument_IsStampedToItsOwnBranch_AndRefusedBeforeMoneyMovesOtherwise()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var branches = db.CreateBranches(context);
            var scope = await branches.CurrentAsync();

            Assert.Equal(db.HomsBranchId, await branches.StampAsync(scope));
            Assert.Equal(db.HomsBranchId, await branches.StampAsync(scope, db.HomsBranchId));
            await Assert.ThrowsAsync<BranchScopeException>(
                () => branches.StampAsync(scope, db.TartusBranchId));
            await Assert.ThrowsAsync<BranchScopeException>(
                () => branches.StampAsync(scope, clientId: db.TartusClientId));
            await Assert.ThrowsAsync<BranchScopeException>(
                () => branches.StampAsync(scope, cashBoxId: db.TartusBoxId));
        }

        // السندُ الذي يُقبلُ يُختمُ بمركزِهِ: بلا ختمٍ يخرجُ من قائمةِ صاحبه فيبدو ضائعاً.
        int expenseId;
        decimal homsBefore;
        await using (var context = db.CreateContext())
        {
            homsBefore = (await context.CashBoxes.SingleAsync(b => b.Id == db.HomsBoxId)).Balance;
            db.ActAs(db.HomsStaffId, "Employee");
            var created = await db.CreateExpenses(context).Create(new CreateExpenseDto
            {
                Amount = 120_000m,
                Reason = "صيانةُ مقسمٍ في حمص",
                Category = "Maintenance",
                CashBoxId = db.HomsBoxId
            }, userId: db.HomsStaffId);
            expenseId = created.Id;
            Assert.Equal(db.HomsBranchId, created.BranchId);
        }

        // ورفضُ السندِ الأجنبيِ سابقٌ على أيِّ أثرٍ ماليّ: لا سطرُ مصروف، لا حركةُ صندوق.
        decimal tartusBefore;
        await using (var probe = db.CreateContext())
            tartusBefore = (await probe.CashBoxes.SingleAsync(b => b.Id == db.TartusBoxId)).Balance;

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var refused = await Assert.ThrowsAsync<BranchScopeException>(() =>
                db.CreateExpenses(context).Create(new CreateExpenseDto
                {
                    Amount = 90_000m,
                    Reason = "مصروفٌ لمركزِ غيري",
                    Category = "Maintenance",
                    CashBoxId = db.TartusBoxId
                }, userId: db.HomsStaffId));
            // الرفضُ جاءَ من صندوقِ المركزِ لا من مبلغٍ لاحق: «هذا الصندوقُ ليس ضمنَ مراكزك»،
            // وهو قولٌ يفصمُ أيَّ احتمالٍ أن يكونَ المبلغُ قد تحركَ ثم أُرجع.
            OrdinalText.Has("ليس ضمن مراكزك", refused.Message);
        }

        await using (var after = db.CreateContext())
        {
            Assert.Equal(1, await after.Expenses.CountAsync());
            Assert.Equal(120_000m, homsBefore - (await after.CashBoxes.SingleAsync(b => b.Id == db.HomsBoxId)).Balance);
            Assert.Equal(tartusBefore, (await after.CashBoxes.SingleAsync(b => b.Id == db.TartusBoxId)).Balance);
            Assert.NotNull(await after.Expenses.SingleAsync(e => e.Id == expenseId));
        }
    }

    // ==================== الوصولُ بمعرّفٍ مباشر ====================

    [MySqlFact]
    public async Task ForeignRecordById_IsUnreadableAndUntouchable_WhileOwnRecordPasses()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var branches = db.CreateBranches(context);
            var scope = await branches.CurrentAsync();

            // الصفُّ موجودٌ قطعاً، والمعرّفُ معروفٌ من صفحةِ المالك: الحارسُ وحده يمنع.
            Assert.NotNull(await context.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == db.TartusInvoiceId));

            await Assert.ThrowsAsync<BranchScopeException>(
                () => db.CreateInvoices(context).GetById(db.TartusInvoiceId));
            await Assert.ThrowsAsync<BranchScopeException>(() =>
                db.CreateInvoices(context).MarkAsPaid(db.TartusInvoiceId, db.HomsStaffId, db.HomsBoxId));
            Assert.Throws<BranchScopeException>(() =>
                branches.EnsureVisible(scope, db.TartusBranchId, "سند المصروف"));
            await Assert.ThrowsAsync<BranchScopeException>(() =>
                branches.EnsureClientVisible(scope, db.TartusClientId, "الفاتورة"));
        }

        await using (var after = db.CreateContext())
        {
            // الرفضُ لم يترك أثراً: الفاتورةُ الأجنبيةُ ما زالت غيرَ مقبوضة، والصندوقُ لم يتنفّس.
            var foreign = await after.Invoices.SingleAsync(i => i.Id == db.TartusInvoiceId);
            Assert.False(foreign.IsPaid);
            Assert.Empty(await after.Payments.Where(p => p.InvoiceId == db.TartusInvoiceId).ToListAsync());
            Assert.Equal(1_000_000m, (await after.CashBoxes.SingleAsync(b => b.Id == db.HomsBoxId)).Balance);
        }

        // ملكُ المركزِ يمرُّ من نفسِ المنافذِ بلا استثناء: الحارسُ بابٌ لا جدار.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var mine = await db.CreateInvoices(context).GetById(db.HomsInvoiceId);
            Assert.NotNull(mine);
            await db.CreateInvoices(context).MarkAsPaid(db.HomsInvoiceId, db.HomsStaffId, db.HomsBoxId);
        }

        await using (var after = db.CreateContext())
        {
            Assert.True((await after.Invoices.SingleAsync(i => i.Id == db.HomsInvoiceId)).IsPaid);
            Assert.Equal(1, await after.Payments.CountAsync(p => p.InvoiceId == db.HomsInvoiceId));
            Assert.Equal(1_000_000m + 250_000m,
                (await after.CashBoxes.SingleAsync(b => b.Id == db.HomsBoxId)).Balance);
        }
    }

    // ==================== العهدَةُ والمراكزُ في الصناديق ====================

    [MySqlFact]
    public async Task CashBox_IsHiddenByBranchAndByCustodian_BothInListAndById()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var branches = db.CreateBranches(context);
            var scope = await branches.CurrentAsync();
            var visible = await branches.VisibleCashBoxIdsAsync(scope);

            // صندوقُ مركزِهِ مرئيّ، وصندوقُ جارِهِ في المركزِ الآخرِ لا يُرى ولا يُلمَس.
            Assert.Contains(db.HomsBoxId, visible);
            Assert.DoesNotContain(db.TartusBoxId, visible);
            // الصندوقُ العامُّ (بلا فرعٍ ولا حاملٍ) مشاعٌ: حجبُهُ يُعطّلُ التحصيلَ ولا يحمي.
            Assert.Contains(db.SharedBoxId, visible);

            await Assert.ThrowsAsync<BranchScopeException>(
                () => db.CreateCashBoxes(context).GetById(db.TartusBoxId));
            Assert.NotNull(await db.CreateCashBoxes(context).GetById(db.HomsBoxId));

            var listed = await db.CreateCashBoxes(context).GetAll();
            Assert.DoesNotContain(listed.Select(b => b.Id).ToList(), id => id == db.TartusBoxId);
            Assert.Contains(listed.Select(b => b.Id).ToList(), id => id == db.HomsBoxId);
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.TartusStaffId, "Employee");
            var branches = db.CreateBranches(context);
            var scope = await branches.CurrentAsync();

            // محورُ العهدَةِ مستقلٌّ عن محورِ المركز: صندوقُ زميلِهِ في مركزِهِ ليس لهُ.
            var visible = await branches.VisibleCashBoxIdsAsync(scope);
            Assert.Contains(db.TartusBoxId, visible);
            Assert.DoesNotContain(db.HomsBoxId, visible);
            Assert.True(BranchScopeService.SeesAsset(scope, db.TartusBranchId, db.TartusStaffId));
            Assert.False(BranchScopeService.SeesAsset(scope, db.HomsBranchId, db.HomsStaffId));
        }

        await using (var context = db.CreateContext())
        {
            // المحاسبُ مشرفٌ ماليّ: يرى كلَّ عهدةٍ في الشركة وإن كان مُسنداً لمركزٍ واحد،
            // لأنَّ تسويةَ الدفترِ تُطلبُ من كلِ الجيوبِ لا من جيبِ مركزِهِ وحده.
            db.ActAs(db.AccountantId, "Accountant");
            var branches = db.CreateBranches(context);
            var scope = await branches.CurrentAsync();
            Assert.False(scope.Unrestricted);
            Assert.Equal(new[] { db.HomsBranchId }, scope.BranchIds);

            Assert.True(BranchScopeService.IsSupervisorRole("Accountant"));
            var supervised = await branches.VisibleCashBoxIdsAsync(scope);
            Assert.Contains(db.HomsBoxId, supervised);
            Assert.Contains(db.TartusBoxId, supervised);
            Assert.Contains(db.SharedBoxId, supervised);
            Assert.NotNull(await db.CreateCashBoxes(context).GetById(db.TartusBoxId));

            // غيرُهُ من الموظفينَ لا يرى عهدةَ زميلِه ولو اجتمعا في مركزٍ واحد.
            var peer = await ScopePlate.AddBoxAsync(context, "BOX-HMS2", db.HomsBranchId, db.HomsStaffId, 40_000m);
            db.ActAs(db.UnassignedStaffId, "Employee");
            var peerScope = await branches.CurrentAsync();
            Assert.False(BranchScopeService.SeesAsset(peerScope, db.HomsBranchId, peer.CustodianUserId));
            Assert.True(BranchScopeService.SeesAsset(peerScope, db.HomsBranchId, db.UnassignedStaffId));
        }
    }

    // ==================== محورُ الرفِّ ====================

    [MySqlFact]
    public async Task ForeignShelf_IsNotAChoice_AndSharedShelfStillIs()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using var context = db.CreateContext();
        db.ActAs(db.HomsStaffId, "Employee");
        var branches = db.CreateBranches(context);
        var scope = await branches.CurrentAsync();

        var shelves = await branches.VisibleWarehouseIdsAsync(scope);
        Assert.Contains(db.HomsShelfId, shelves);
        Assert.DoesNotContain(db.TartusShelfId, shelves);
        Assert.Contains(db.SharedShelfId, shelves);

        Assert.Equal(db.HomsShelfId, await branches.PickWarehouseAsync(scope, db.HomsShelfId, db.HomsBranchId));
        var refused = await Assert.ThrowsAsync<BranchScopeException>(
            () => branches.PickWarehouseAsync(scope, db.TartusShelfId, db.HomsBranchId));
        OrdinalText.Has("ليس ضمن مراكزك", refused.Message);

        // بلا طلبٍ صريحٍ يُختارُ رفُّ المركزِ نفسِه، فلا يُصرفُ لمركزٍ من رفِّ جارِه.
        Assert.Equal(db.HomsShelfId, await branches.PickWarehouseAsync(scope, null, db.HomsBranchId));
    }

    // ==================== المُسندُ بلا مركز ====================

    [MySqlFact]
    public async Task StaffWithoutABranch_SeesNoRowsAndIsRefusedBeforeAnyStamp()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using var context = db.CreateContext();
        db.ActAs(db.UnassignedStaffId, "Employee");
        var branches = db.CreateBranches(context);
        var scope = await branches.CurrentAsync();

        // الفراغُ ليس «كلَّ المراكز»: هذا يرى صفراً، والخطأُ الشائعُ أن يُقرأَ كأنهُ All.
        Assert.False(scope.Unrestricted);
        Assert.Empty(scope.BranchIds);
        Assert.True(scope.Empty);
        Assert.Null(scope.DefaultBranchId);

        Assert.Empty(await branches.Filter(context.Clients.AsNoTracking(), scope, c => c.BranchId)
            .Select(c => c.Id).ToListAsync());
        Assert.Empty(await branches.ScopedClientIds(scope).ToListAsync());
        Assert.Equal(0, (await db.CreateSubscriptions(context).GetAll(scope)).Count);
        Assert.Equal(0, (await db.CreateInvoices(context).GetPagedDetailed(1, 50)).Total);
        Assert.Empty(await branches.OptionsAsync(scope));

        // الكتابةُ مرفوضةٌ قبلَ أن تتحرّكَ ليرة، لا بعدها: من أُسندَ إليهِ مستندٌ بلا
        // مركزٍ لا يجدهُ في قائمتِه بعدَ لحظاتٍ فيظنّهُ ضاع.
        var refused = await Assert.ThrowsAsync<BranchScopeException>(() => branches.StampAsync(scope));
        OrdinalText.Has("لا مركز مُسند", refused.Message);
        await Assert.ThrowsAsync<BranchScopeException>(
            () => branches.StampAsync(scope, db.TartusBranchId));
    }

    // ==================== ما هو موجودٌ فعلاً في المخطط ====================

    [MySqlFact]
    public async Task Schema_HasNoTenantAxis_BranchCustodyAndResellerAreTheRealOnes()
    {
        await using var db = await ScopePlate.CreateAsync();

        // لا عمودَ شركةٍ في المخططِ كلِّه: العزلُ إذن بين مراكزِ شركةٍ واحدة، والعزلُ
        // بين شركتينِ في SaaS قرارُ منتجٍ لا سطرُ ترشيحٍ يُضافُ بصمت. لو ظهرَ أحدُ هذه
        // الأسماءِ يوماً فكلُّ إثباتاتِ هذا الملفِّ يجبُ أن تُعادَ بمحورِ الشركةِ معه.
        var tenantColumns = await db.ColumnsAsync("TenantId", "CompanyId", "OrganizationId", "OrgId", "RealmId");
        Assert.Empty(tenantColumns);

        // المحاورُ الأربعةُ الموجودةُ قياساً، لا افتراضاً.
        var branchAxis = await db.ColumnsAsync("BranchId");
        Assert.Contains("clients.BranchId", branchAxis);
        Assert.Contains("cashboxes.BranchId", branchAxis);
        Assert.Contains("warehouses.BranchId", branchAxis);
        Assert.Contains("users.BranchId", branchAxis);
        Assert.Contains("cashboxes.CustodianUserId", await db.ColumnsAsync("CustodianUserId"));
        Assert.Contains("clients.ResellerId", await db.ColumnsAsync("ResellerId"));
        Assert.Contains("users.BranchScope", await db.ColumnsAsync("BranchScope"));
    }

    // ==================== القاعدةُ الرمية ====================

    private sealed class ScopePlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly SecretProtector _secrets;
        private readonly HttpContextAccessor _http = new();
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private bool _disposed;

        public int HomsBranchId { get; private set; }
        public int TartusBranchId { get; private set; }
        public int OwnerId { get; private set; }
        public int HomsStaffId { get; private set; }
        public int TartusStaffId { get; private set; }
        public int AccountantId { get; private set; }
        public int UnassignedStaffId { get; private set; }
        public int HomsClientId { get; private set; }
        public int TartusClientId { get; private set; }
        public int HomelessClientId { get; private set; }
        public int HomsBoxId { get; private set; }
        public int TartusBoxId { get; private set; }
        public int SharedBoxId { get; private set; }
        public int HomsShelfId { get; private set; }
        public int TartusShelfId { get; private set; }
        public int SharedShelfId { get; private set; }
        public int HomsInvoiceId { get; private set; }
        public int TartusInvoiceId { get; private set; }

        private ScopePlate(string adminConnectionString, string databaseName,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            _options = options;
            _secrets = secrets;
        }

        public static async Task<ScopePlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var databaseName = IsolatedMySqlGuard.RequireDatabase($"shamstc_scope_test_{Guid.NewGuid():N}");
            var adminBuilder = new MySqlConnectionStringBuilder(server) { Database = "" };

            await using (var admin = new MySqlConnection(adminBuilder.ToString()))
            {
                await admin.OpenAsync();
                await ExecuteAsync(admin,
                    $"CREATE DATABASE `{databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = databaseName }.ToString();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString))
                .Options;

            var plate = new ScopePlate(adminBuilder.ToString(), databaseName, options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
                await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();
                await plate.SeedAsync(context);
                return plate;
            }
            catch
            {
                await plate.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateContext() => new(_options, _secrets);

        /// <summary>
        /// الجلسةُ الجاريةُ تُحقنُ قبلَ كلِّ قراءةٍ أو كتابةٍ: النطاقُ يُسمعُ من
        /// HttpContext، وبلا محقونٍ يرجعُ مفتوحاً فيُخضرُّ الإثباتُ بلا سبب.
        /// </summary>
        public void ActAs(int userId, string role)
        {
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Name, $"staff-{userId}"),
                new Claim(ClaimTypes.Role, role),
            }, "TestAuth");
            _http.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        }

        public BranchScopeService CreateBranches(AppDbContext context) => new(context, _cache, _http);

        public AccountingService CreateAccounting(AppDbContext context) => new(context);

        public AuditService CreateAudit(AppDbContext context) => new(context, _http, NullLogger<AuditService>.Instance);

        public CashBoxService CreateCashBoxes(AppDbContext context) =>
            new(context, CreateAccounting(context), CreateBranches(context),
                NullLogger<CashBoxService>.Instance, CreateAudit(context));

        public InvoiceService CreateInvoices(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateBranches(context));

        public ExpenseService CreateExpenses(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateAudit(context), CreateBranches(context));

        public SubscriptionService CreateSubscriptions(AppDbContext context) => new(context);

        public async Task<List<string>> ColumnsAsync(params string[] columnNames)
        {
            var inList = string.Join(",", columnNames.Select((_, i) => $"@p{i}"));
            var rows = new List<string>();
            await using var connection = new MySqlConnection(
                new MySqlConnectionStringBuilder(_adminConnectionString) { Database = _databaseName }.ToString());
            await connection.OpenAsync();
            await using var command = new MySqlCommand($@"SELECT CONCAT(LOWER(TABLE_NAME), '.', COLUMN_NAME)
                FROM information_schema.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE() AND COLUMN_NAME IN ({inList})
                ORDER BY TABLE_NAME, COLUMN_NAME", connection);
            for (var i = 0; i < columnNames.Length; i++)
                command.Parameters.AddWithValue($"@p{i}", columnNames[i]);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
            return rows;
        }

        private async Task SeedAsync(AppDbContext context)
        {
            HomsBranchId = (await AddBranchAsync(context, "HMS", "حمص")).Id;
            TartusBranchId = (await AddBranchAsync(context, "TRS", "طرطوس")).Id;

            OwnerId = (await AddUserAsync(context, "owner@test", "Admin", "All", null)).Id;
            HomsStaffId = (await AddUserAsync(context, "homs@test", "Employee", "Assigned", HomsBranchId)).Id;
            TartusStaffId = (await AddUserAsync(context, "tartus@test", "Employee", "Assigned", TartusBranchId)).Id;
            AccountantId = (await AddUserAsync(context, "acc@test", "Accountant", "Assigned", HomsBranchId)).Id;
            UnassignedStaffId = (await AddUserAsync(context, "orphan@test", "Employee", "Assigned", null)).Id;

            var plan = new Plan
            {
                Name = "باقةُ العزلِ",
                Speed = "20",
                Price = 250_000m,
                DurationDays = 30,
                IsActive = true
            };
            context.Plans.Add(plan);
            await context.SaveChangesAsync();

            HomsClientId = (await AddClientAsync(context, "c-homs", "مشترِكُ حمص", HomsBranchId)).Id;
            TartusClientId = (await AddClientAsync(context, "c-tartus", "مشترِكُ طرطوس", TartusBranchId)).Id;
            HomelessClientId = (await AddClientAsync(context, "c-homeless", "مشترِكٌ بلا مركز", null)).Id;

            foreach (var clientId in new[] { HomsClientId, TartusClientId, HomelessClientId })
            {
                context.Subscriptions.Add(new Subscription
                {
                    ClientId = clientId,
                    PlanId = plan.Id,
                    StartDate = DateTime.Now.AddDays(-10),
                    EndDate = DateTime.Now.AddDays(20),
                    IsActive = true,
                    Status = "Active",
                    PaidAmount = plan.Price
                });
            }
            await context.SaveChangesAsync();

            // صندوقُ كلِّ مركزٍ في يدِ موظّفِه، وصندوقٌ عامٌّ لا يملكه أحد.
            HomsBoxId = (await AddBoxAsync(context, "BOX-HMS", HomsBranchId, HomsStaffId, 1_000_000m)).Id;
            TartusBoxId = (await AddBoxAsync(context, "BOX-TRS", TartusBranchId, TartusStaffId, 800_000m)).Id;
            SharedBoxId = (await AddBoxAsync(context, "BOX-GEN", null, null, 500_000m)).Id;

            HomsShelfId = (await AddWarehouseAsync(context, "WH-HMS", "رفُّ حمص", HomsBranchId)).Id;
            TartusShelfId = (await AddWarehouseAsync(context, "WH-TRS", "رفُّ طرطوس", TartusBranchId)).Id;
            SharedShelfId = (await AddWarehouseAsync(context, "WH-GEN", "الرفُّ المشترك", null)).Id;

            HomsInvoiceId = (await AddInvoiceAsync(context, HomsClientId, plan)).Id;
            TartusInvoiceId = (await AddInvoiceAsync(context, TartusClientId, plan)).Id;

            await context.SaveChangesAsync();
        }

        private static async Task<Branch> AddBranchAsync(AppDbContext context, string code, string name)
        {
            var branch = new Branch { Code = code, Name = name, IsActive = true, CreatedAt = DateTime.Now };
            context.Branches.Add(branch);
            await context.SaveChangesAsync();
            return branch;
        }

        private static async Task<User> AddUserAsync(AppDbContext context, string username, string role,
            string scope, int? branchId)
        {
            var user = new User
            {
                Username = username,
                Password = "not-a-real-hash",
                FullName = username,
                Role = role,
                Status = "Active",
                BranchScope = scope,
                BranchId = branchId,
                CreatedAt = DateTime.Now
            };
            context.Users.Add(user);
            await context.SaveChangesAsync();
            return user;
        }

        private static async Task<Client> AddClientAsync(AppDbContext context, string username, string name,
            int? branchId)
        {
            var client = new Client
            {
                Username = username,
                Password = "not-a-real-hash",
                FullName = name,
                Phone = "0900000000",
                Status = "Active",
                PaymentStatus = "Pending",
                BranchId = branchId,
                CreatedAt = DateTime.Now
            };
            context.Clients.Add(client);
            await context.SaveChangesAsync();
            return client;
        }

        public static async Task<CashBox> AddBoxAsync(AppDbContext context, string code, int? branchId,
            int? custodianId, decimal balance)
        {
            var box = await context.CashBoxes.FirstOrDefaultAsync(b => b.Code == code);
            if (box == null)
            {
                box = new CashBox { Code = code, Name = code, CreatedAt = DateTime.Now };
                context.CashBoxes.Add(box);
            }
            box.Currency = "SYP";
            box.BranchId = branchId;
            box.CustodianUserId = custodianId;
            box.Balance = balance;
            box.IsActive = true;
            await context.SaveChangesAsync();
            return box;
        }

        private static async Task<Warehouse> AddWarehouseAsync(AppDbContext context, string code, string name,
            int? branchId)
        {
            var warehouse = new Warehouse
            {
                Code = code,
                Name = name,
                BranchId = branchId,
                IsMain = false,
                IsActive = true,
                CreatedAt = DateTime.Now
            };
            context.Warehouses.Add(warehouse);
            await context.SaveChangesAsync();
            return warehouse;
        }

        private static async Task<Invoice> AddInvoiceAsync(AppDbContext context, int clientId, Plan plan)
        {
            var invoice = new Invoice
            {
                InvoiceNumber = $"INV-ISO-{Guid.NewGuid():N}"[..20],
                ClientId = clientId,
                SubTotal = plan.Price,
                Total = plan.Price,
                Date = DateTime.Now,
                DueDate = DateTime.Now.AddDays(7),
                IsPaid = false,
                Status = "Pending"
            };
            context.Invoices.Add(invoice);
            await context.SaveChangesAsync();
            return invoice;
        }

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            _cache.Dispose();

            await using var admin = new MySqlConnection(_adminConnectionString);
            await admin.OpenAsync();
            await ExecuteAsync(admin, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL branch-isolation tests.";
        }
    }
}
