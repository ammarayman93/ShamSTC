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
using ISPSystem.backend.Controllers;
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

            // أربعةُ بطاقاتٍ في القاعدة، والمُقيَّدُ لا يرى إلا بطاقةَ مركزِهِ:
            // بلا مركزٍ ليس ملكَهُ، وصفٌ بلا فرعٍ مسؤوليّةُ المالكِ لا أولِ موظّف.
            // وعميلُ الزميلِ في حمصَ معهُما: محورُ قائمةِ العملاءِ المركزُ وحدَهُ،
            // واليدُ تُفرَزُ في دفترِ الاشتراكاتِ لا في الدليلِ — فلا يُحجَبُ عميلٌ ساكنُ مركزِهِ.
            var visibleClients = await branches
                .Filter(context.Clients.AsNoTracking(), scope, c => c.BranchId)
                .Select(c => c.Id).ToListAsync();
            Assert.Equal(new[] { db.HomsClientId, db.MateClientId }, visibleClients.OrderBy(id => id).ToArray());

            Assert.Equal(new[] { db.HomsClientId, db.MateClientId },
                (await branches.ScopedClientIds(scope).ToListAsync()).OrderBy(id => id).ToArray());

            // الاشتراكُ لا يملك فرعاً بل فرعَ عميلِه: التصفيةُ هنا EXISTS لا عمودٌ في الجدول.
            // واثنتانِ لا أربعٌ في حمصَ: بطاقةُ الزميلِ خارجَ يدِه بعقدِ الفاعلِ.
            var subs = await db.CreateSubscriptions(context).GetAll(scope);
            Assert.All(subs, s => Assert.Equal(db.HomsClientId, s.ClientId));
            Assert.Equal(new[] { db.HomsSubscriptionId, db.HomsUnownedSubscriptionId }, SubIds(subs));

            // صفحةُ الفواتيرِ محروسةٌ من نفسِ النطاق، لا من فلترٍ ترسلُهُ الواجهة.
            // اثنانِ لا ثلاثة: فاتورةُ الزميلِ في المركزِ نفسِهِ خارجُ يدِهِ (عقدُ الفاعلِ).
            var page = await db.CreateInvoices(context).GetPagedDetailed(1, 50);
            Assert.Equal(2, page.Total);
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
            Assert.Equal(4, allClients.Count);
            Assert.Contains(db.HomelessClientId, allClients);

            // ستُّ بطاقاتٍ كلُّ الدفترِ: المالكُ لا يُحجَبُ عنهُ سطرٌ لأنَّهُ لم يفعّلْهُ.
            Assert.Equal(6, (await db.CreateSubscriptions(context).GetAll(scope)).Count);
            // أربعٌ كلُّ الدفترِ: المالكُ لا يُحجَبُ عنهُ سطرٌ لأنَّهُ لم يفعّلْهُ.
            Assert.Equal(4, (await db.CreateInvoices(context).GetPagedDetailed(1, 50)).Total);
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

    // ==================== عقدُ الفاعلِ في «فواتيرِ الاشتراكِ» ====================

    /// <summary>
    /// في المركزِ الواحدِ مَن فعّلَ ومَن لم يفعّل، والحصرُ المطلوبُ بيدِ المُفعِّلِ لا
    /// بمركزِهِ وحدَهُ؛ والحقلُ الذي يحملُ تلكَ اليدَ هو Invoice.CreatedByUserId.
    /// السطورُ الثلاثةُ في حمصَ جميعاً لنفسِ العميل: لو كانَ المركزُ هو الشرطَ لبدَت
    /// ثلاثتُها، وهي لهُ اثنتانِ — فاتورةُ يدِهِ وسطرٌ لا صاحبَ لهُ.
    /// </summary>
    [MySqlFact]
    public async Task InvoiceRegister_ShowsHisOwnActivationsAndUnownedRows_NotAColleagues()
    {
        await using var db = await ScopePlate.CreateAsync();

        // السطرُ المحجوبٌ كائنٌ في القاعدةِ لا مفقودٌ: الحجبُ قرارٌ، ومن أينَ جاءَ القرارُ
        // يُعرَفُ بمَن كتبَ الحقلَ لا بغيابِ الصفِّ.
        await using (var probe = db.CreateContext())
        {
            var mate = await probe.Invoices.AsNoTracking().SingleAsync(i => i.Id == db.HomsMateInvoiceId);
            Assert.Equal(db.HomsMateId, mate.CreatedByUserId);
            var unowned = await probe.Invoices.AsNoTracking().SingleAsync(i => i.Id == db.HomsUnownedInvoiceId);
            Assert.Null(unowned.CreatedByUserId);
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var page = await db.CreateInvoices(context).GetPagedDetailed(1, 50);

            Assert.Equal(new[] { db.HomsInvoiceId, db.HomsUnownedInvoiceId }, Ids(page));
            // الخلاصةُ العدديةُ على ما يُعرَضُ لا على الجدولِ: ترويسةٌ تجمعُ مالَ سطرٍ
            // لا تراهُ العينُ خطأٌ في المالِ قبلَ أن تكونَ تسرّباً.
            Assert.Equal(2, page.Total);
            Assert.Equal(500_000m, page.UnpaidAmount);
            Assert.Equal(0m, page.PaidAmount);
            Assert.Equal(0, page.OverdueCount);
        }

        // والزميلُ في المركزِ نفسِهِ يرى عكسَها: الشرطُ واحدٌ للطرفينِ لا محاباةَ فيه.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsMateId, "Employee");
            Assert.Equal(new[] { db.HomsMateInvoiceId, db.HomsUnownedInvoiceId },
                Ids(await db.CreateInvoices(context).GetPagedDetailed(1, 50)));
        }

        // وموظفُ المركزِ الآخرِ لا يزدادُ سطراً واحداً: الحصرُ بالفاعلِ داخلَ النطاقِ لا بدلَ منه.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.TartusStaffId, "Employee");
            Assert.Equal(new[] { db.TartusInvoiceId },
                Ids(await db.CreateInvoices(context).GetPagedDetailed(1, 50)));
        }
    }

    /// <summary>
    /// البابُ الأوسعُ لا يُفتَحُ إلا بمصدرينِ مكتوبينِ في النظامِ لا بترتيبِ الشاشةِ:
    /// دورُ الإشرافِ (المديرُ والمحاسبُ — مَن يُسألُ عن مالِ الشركةِ كلِّهِ) وقدحٌ صريحٌ
    /// من الكتالوجِ «invoices.view.all» لمن وسّعَ المالكُ نظرَهُ بلا رفعٍ إلى دورٍ كامل.
    /// الاتساعُ في اليدِ لا يمدُّ النطاقَ: المحاسبُ المُسنَدُ لحمصَ لا يرى فواتيرَ طرطوس.
    /// </summary>
    [MySqlFact]
    public async Task WiderView_ComesFromSupervisorRoleOrCatalogPermission_NotFromTheBranch()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.AccountantId, "Accountant");
            var books = await db.CreateInvoices(context).GetPagedDetailed(1, 50);
            Assert.Equal(new[] { db.HomsInvoiceId, db.HomsMateInvoiceId, db.HomsUnownedInvoiceId }, Ids(books));
            Assert.DoesNotContain(db.TartusInvoiceId, Ids(books));
            Assert.Equal(750_000m, books.UnpaidAmount);
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.OwnerId, "Admin");
            Assert.Equal(4, (await db.CreateInvoices(context).GetPagedDetailed(1, 50)).Total);
        }

        // الكتالوجُ المزروعُ في القاعدةِ يعرفُ القدحَ الجديدَ — لا في النصِّ وحدَهُ.
        await using (var context = db.CreateContext())
        {
            Assert.Contains("invoices.view.all", await context.Permissions.Select(p => p.Code).ToListAsync());
            await db.CreatePermissions(context).SetUserPermissionsAsync(db.HomsLeadId,
                new[] { new UserPermissionItem { Code = "invoices.view.all", IsGranted = true } });
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsLeadId, "Employee");
            var granted = await db.CreateInvoices(context).GetPagedDetailed(1, 50);
            Assert.Equal(new[] { db.HomsInvoiceId, db.HomsMateInvoiceId, db.HomsUnownedInvoiceId }, Ids(granted));
            // والبابُ بمعرّفٍ مباشرٍ يفتحُ على ما فتحتَهُ القائمةُ لا أكثرَ ولا أقلَّ.
            Assert.NotNull(await db.CreateInvoices(context).GetById(db.HomsMateInvoiceId));
        }

        // والنزعُ من الشاشةِ نفسِها يعيدُ الحصرَ من فوره: لا ظلَّ لمنحٍ سحَبَهُ مَن منَحَهُ.
        await using (var context = db.CreateContext())
        {
            await db.CreatePermissions(context).SetUserPermissionsAsync(db.HomsLeadId,
                new[] { new UserPermissionItem { Code = "invoices.view.all", IsGranted = false } });
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsLeadId, "Employee");
            // ولم يكن لهُ تفعيلٌ في هذا الدفترِ أصلاً، فلمّا رُفِعَ المنحُ لم يبقَ لهُ إلا
            // سطرٌ لا صاحبَ لهُ: الاتساعُ كان منحةً لا ملكاً، والعقدُ بيدِ المُفعِّلِ وحدها.
            Assert.Equal(new[] { db.HomsUnownedInvoiceId },
                Ids(await db.CreateInvoices(context).GetPagedDetailed(1, 50)));
            await Assert.ThrowsAsync<BranchScopeException>(() =>
                db.CreateInvoices(context).GetById(db.HomsMateInvoiceId));
        }
    }

    /// <summary>
    /// أثرُ الكاشِ مقيسٌ لا موعودٌ: ذاكرةُ الصلاحياتِ محلّيةٌ بخمسِ دقائقَ («perm:user:{id}»)،
    /// فالكتابةُ في الجدولِ مباشرةً — لا من شاشةِ الموظفينِ التي تُبطِلُ سطرَ صاحبِها —
    /// تتركُ الشاشةَ على الجوابِ القديمِ حتى تنقضيَ المدّةُ أو يُبطَلَ المخزَّنُ صراحةً.
    /// ذاكرةُ النطاقِ («branch:user:{id}») لا تتغيّرُ هنا: المنحُ يُوسّعُ اليدَ لا المركزَ.
    /// </summary>
    [MySqlFact]
    public async Task RawGrantInTable_StaysInvisibleUntilTheCacheDies_TheServicePathInvalidatesIt()
    {
        await using var db = await ScopePlate.CreateAsync();

        // القراءةُ الأولى تُثبِتُ الجوابَ في الذاكرةِ، وهي التي تُبطِئُ كلَّ يدٍ تكتبُ بعدها:
        // بلا منحٍ لا يرى هذا الموظفُ إلا سطراً لا صاحبَ لهُ.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsLeadId, "Employee");
            Assert.Equal(1, (await db.CreateInvoices(context).GetPagedDetailed(1, 50)).Total);
        }

        await using (var context = db.CreateContext())
        {
            var permissionId = await context.Permissions
                .Where(p => p.Code == "invoices.view.all").Select(p => p.Id).SingleAsync();
            context.UserPermissions.Add(new UserPermission
            {
                UserId = db.HomsLeadId,
                PermissionId = permissionId,
                IsGranted = true
            });
            await context.SaveChangesAsync();
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsLeadId, "Employee");
            // المنحُ في القاعدةِ حاضرٌ، والشاشةُ على جوابِ ما قبلَهُ: خمسُ دقائقَ لا أكثر.
            Assert.Equal(1, await context.UserPermissions.CountAsync(u => u.UserId == db.HomsLeadId));
            Assert.Equal(1, (await db.CreateInvoices(context).GetPagedDetailed(1, 50)).Total);
        }

        // والإبطالُ الصريحُ — وهو ما تفعلُهُ خدمةُ منحِ الصلاحياتِ — ينقلُ الأثرَ فوراً.
        await using (var context = db.CreateContext())
        {
            db.CreatePermissions(context).InvalidateUser(db.HomsLeadId);
            db.ActAs(db.HomsLeadId, "Employee");
            Assert.Equal(3, (await db.CreateInvoices(context).GetPagedDetailed(1, 50)).Total);
        }
    }

    /// <summary>
    /// القائمةُ المحجوبةُ والسطرُ الوحيدُ عقدٌ واحدٌ: لو بقِيَ منفذُ المعرّفِ المباشرِ
    /// مفتوحاً لصارَ رقمُ الفاتورةِ في شريطِ العنوانِ تذكرةَ مرورٍ للدفترِ كلِّهِ، ولو بقِيَ
    /// السدادُ مفتوحاً لأدخلَ موظّفٌ مالاً في صندوقِهِ على سطرٍ لا يراهُ في قائمتِه.
    /// </summary>
    [MySqlFact]
    public async Task HiddenInvoice_IsUnreachableById_AndUnpayable_EvenInsideHisOwnBranch()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var invoices = db.CreateInvoices(context);

            // العميلُ في نطاقِهِ والمركزُ مركزُهُ: الرافضُ هنا عقدُ الفاعلِ وحدَهُ.
            var byId = await Assert.ThrowsAsync<BranchScopeException>(() => invoices.GetById(db.HomsMateInvoiceId));
            OrdinalText.Has("موظف آخر", byId.Message);

            // والمستخرَجُ الورقيُّ يحملُ الاسمَ والهاتفَ والمبلغَ في صفحةٍ واحدة، فبابُهُ محروسٌ.
            var foreign = await context.Invoices.AsNoTracking().SingleAsync(i => i.Id == db.HomsMateInvoiceId);
            var door = await Assert.ThrowsAsync<BranchScopeException>(() => invoices.EnsureVisibleAsync(foreign));
            OrdinalText.Has("موظف آخر", door.Message);

            await Assert.ThrowsAsync<BranchScopeException>(() =>
                invoices.MarkAsPaid(db.HomsMateInvoiceId, db.HomsStaffId, db.HomsBoxId));

            // وسطرُ يدِهِ وسطرٌ لا صاحبَ لهُ يمرّانِ من الأبوابِ نفسِها بلا استثناء.
            Assert.NotNull(await invoices.GetById(db.HomsInvoiceId));
            Assert.NotNull(await invoices.GetById(db.HomsUnownedInvoiceId));
        }

        await using (var after = db.CreateContext())
        {
            Assert.False((await after.Invoices.SingleAsync(i => i.Id == db.HomsMateInvoiceId)).IsPaid);
            Assert.Equal(0, await after.Payments.CountAsync(p => p.InvoiceId == db.HomsMateInvoiceId));
            Assert.Equal(1_000_000m, (await after.CashBoxes.SingleAsync(b => b.Id == db.HomsBoxId)).Balance);
        }
    }

    /// <summary>
    /// الحقلُ لا يُملأُ بما ترسلُهُ الواجهةُ عن مستخدمِها بل بهويّةِ الجلسةِ في الباكندِ:
    /// مَن يصدرُ فاتورةً يوسَمُ سطرُهُ في لحظةِ إصدارِها، فيراهُ في قائمتِهِ ويختفي عن
    /// قائمَةِ زميلِهِ في المركزِ نفسِه — وهذا هوَ الإثباتُ أنَّ الحقلَ هو «مَن فعّلَ».
    /// </summary>
    [MySqlFact]
    public async Task InvoiceCreatedByService_IsStampedFromTheSession_NotFromWebInput()
    {
        await using var db = await ScopePlate.CreateAsync();

        int createdId;
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var created = await db.CreateInvoices(context).Create(new CreateInvoiceDto
            {
                ClientId = db.HomsClientId,
                Total = 60_000m,
                DueDate = DateTime.Now.AddDays(3)
            });
            createdId = created.Id;
            Assert.Equal(db.HomsStaffId, created.CreatedByUserId);
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            Assert.Contains(createdId, Ids(await db.CreateInvoices(context).GetPagedDetailed(1, 50)));
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsMateId, "Employee");
            Assert.DoesNotContain(createdId, Ids(await db.CreateInvoices(context).GetPagedDetailed(1, 50)));
            await Assert.ThrowsAsync<BranchScopeException>(() =>
                db.CreateInvoices(context).GetById(createdId));
        }
    }

    /// <summary>
    /// البطاقةُ تُنسَبُ لمَن فعّلَها كما تُنسَبُ الفاتورةُ لمَن أصدرَها: زميلانِ في حمصَ
    /// لهما العميلُ نفسُهُ والمركزُ نفسُهُ، والفاصلُ بين دفتريهما يدُ التفعيلِ لا الفرعُ.
    /// السطرُ بلا يدٍ — موروثٌ أو مؤقَّتٌ — يبقى ظاهراً، فحصرُ الغدِ لا يمسحُ تاريخَ المركزِ.
    /// </summary>
    [MySqlFact]
    public async Task SubscriptionRegister_ShowsHisOwnActivationsAndUnownedRows_NotAColleagues()
    {
        await using var db = await ScopePlate.CreateAsync();

        // المحجوبُ كائنٌ في القاعدةِ لا مفقودٌ: الحجبُ قرارٌ على يدٍ معروفةٍ لا غيابُ صفٍّ.
        await using (var probe = db.CreateContext())
        {
            var mate = await probe.Subscriptions.AsNoTracking()
                .SingleAsync(s => s.Id == db.HomsMateSubscriptionId);
            Assert.Equal(db.HomsMateId, mate.ActivatedByUserId);
            var unowned = await probe.Subscriptions.AsNoTracking()
                .SingleAsync(s => s.Id == db.HomsUnownedSubscriptionId);
            Assert.Null(unowned.ActivatedByUserId);
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            Assert.Equal(new[] { db.HomsSubscriptionId, db.HomsUnownedSubscriptionId },
                SubIds(await db.CreateSubscriptions(context).GetAll()));
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsMateId, "Employee");
            // ثلاثٌ لهُ لا اثنتانِ: بطاقتُهُ في عميلِ المركزِ، والسطرُ الموروثُ بلا يدٍ،
            // وبطاقَتُهُ في عميلٍ لا يشاركُهُ فيهِ أحدٌ — المحورُ يدُ التفعيلِ لا العميلُ،
            // فمن فعّلَ بطاقةٍ في دفترٍ آخرَ من مركزِهِ يقرَأُها في دفترِهِ.
            Assert.Equal(new[] { db.HomsMateSubscriptionId, db.HomsUnownedSubscriptionId, db.MateOwnedSubscriptionId },
                SubIds(await db.CreateSubscriptions(context).GetAll()));
        }

        // وفي المركزِ الآخرِ لا بطاقةَ زائدةً: المحورُ شخصيٌّ داخلَ النطاقِ لا بدلَ منه.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.TartusStaffId, "Employee");
            Assert.Equal(new[] { db.TartusSubscriptionId },
                SubIds(await db.CreateSubscriptions(context).GetAll()));
        }
    }

    /// <summary>
    /// القائمةُ والسطرُ والتعديلُ عقدٌ واحدٌ: لو بقِيَ منفذُ المعرّفِ المباشرِ مفتوحاً
    /// لكانَ رقمُ البطاقةِ في شريطِ العنوانِ تذكرةَ مرورٍ لدفترِ الاشتراكاتِ كلِّهِ —
    /// قراءةً من بابٍ وكتابةً من آخرَ هو وجهُ الفجوةِ الذي لا تُرينَهُ الشاشةُ.
    /// </summary>
    [MySqlFact]
    public async Task HiddenSubscription_IsUnreachableById_EvenInsideHisOwnBranch()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using var context = db.CreateContext();
        db.ActAs(db.HomsStaffId, "Employee");
        var subs = db.CreateSubscriptions(context);

        // العميلُ في نطاقِهِ والمركزُ مركزُهُ: الرافضُ هنا عقدُ الفاعلِ وحدَهُ.
        var byId = await Assert.ThrowsAsync<BranchScopeException>(() => subs.GetById(db.HomsMateSubscriptionId));
        OrdinalText.Has("موظف آخر", byId.Message);

        Assert.NotNull(await subs.GetById(db.HomsSubscriptionId));
        Assert.NotNull(await subs.GetById(db.HomsUnownedSubscriptionId));

        // والثالثُ أخطرُ من البابَينِ: التعديلُ يعيدُ دورةَ البطاقةِ ويصفرُ حصتَها،
        // فمن لا يراها في دفترِهِ لا يملكُ أن يهندسَها برقمِها في مسارِ الـAPI.
        int matePlanId, mateClientId;
        await using (var probe = db.CreateContext())
        {
            var row = await probe.Subscriptions.AsNoTracking()
                .SingleAsync(s => s.Id == db.HomsMateSubscriptionId);
            matePlanId = row.PlanId;
            mateClientId = row.ClientId;
        }

        await using (var writer = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var refused = await Assert.ThrowsAsync<BranchScopeException>(() =>
                db.CreateSubscriptions(writer).Update(db.HomsMateSubscriptionId,
                    new UpdateSubscriptionDto { UserId = mateClientId, PlanId = matePlanId, Days = 30 }));
            OrdinalText.Has("موظف آخر", refused.Message);

            // والرفضُ لا يتركُ أثراً: يدٌ لا ترى لا تُبدِّلُ تاريخَ غيرها.
            await using (var check = db.CreateContext())
            {
                var still = await check.Subscriptions.AsNoTracking()
                    .SingleAsync(s => s.Id == db.HomsMateSubscriptionId);
                Assert.Equal(mateClientId, still.ClientId);
                Assert.Equal(db.HomsMateId, still.ActivatedByUserId);
            }
        }
    }

    /// <summary>
    /// الدفترُ الماليُّ يعرفُ يدَ مَن قبضَ، والبابُ الأوسعُ لا يُفتَحُ إلا بمصدرينِ مكتوبينِ:
    /// دورُ الإشرافِ (المحاسبُ — مَن يُسألُ عن مالِ الشركةِ) أو قدحٌ صريحٌ من الكتالوجِ.
    /// الاتساعُ في اليدِ لا يمدُّ النطاقَ، والنزعُ من شاشةِ الصلاحياتِ يعيدُ الحصرَ فورَهُ.
    /// </summary>
    [MySqlFact]
    public async Task WiderMoneyAndCardViews_ComeFromTheCatalog_NotFromTheBranch()
    {
        await using var db = await ScopePlate.CreateAsync();

        // الكتالوجُ المزروعُ في القاعدةِ يعرفُ القدحينِ الجديدينِ: لا في النصِّ وحدَهُ.
        await using (var probe = db.CreateContext())
        {
            var granted = await (from rp in probe.RolePermissions
                                 join p in probe.Permissions on rp.PermissionId equals p.Id
                                 where rp.Role == "Accountant"
                                 select p.Code).ToListAsync();
            Assert.Contains("payments.view.all", granted);
            Assert.Contains("subscriptions.view.all", granted);
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            Assert.Equal(new[] { db.HomsPaymentId, db.HomsUnownedPaymentId },
                RowIds(await db.CreatePayments(context).GetAll()));
        }

        // المحاسبُ مُسنَدٌ لحمصَ: يرى قبوضَ مركزِهِ كلَّها ولا يزدادُ قبضَةً من طرطوسَ.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.AccountantId, "Accountant");
            var books = RowIds(await db.CreatePayments(context).GetAll());
            Assert.Equal(new[] { db.HomsPaymentId, db.HomsMatePaymentId, db.HomsUnownedPaymentId }, books);
            Assert.DoesNotContain(db.TartusPaymentId, books);
        }

        await using (var context = db.CreateContext())
        {
            await db.CreatePermissions(context).SetUserPermissionsAsync(db.HomsLeadId, new[]
            {
                new UserPermissionItem { Code = "payments.view.all", IsGranted = true },
                new UserPermissionItem { Code = "subscriptions.view.all", IsGranted = true },
            });
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsLeadId, "Employee");
            Assert.Equal(new[] { db.HomsPaymentId, db.HomsMatePaymentId, db.HomsUnownedPaymentId },
                RowIds(await db.CreatePayments(context).GetAll()));
            Assert.Equal(new[] { db.HomsSubscriptionId, db.HomsMateSubscriptionId,
                db.HomsUnownedSubscriptionId, db.MateOwnedSubscriptionId },
                SubIds(await db.CreateSubscriptions(context).GetAll()));
            // والبابُ بمعرّفٍ مباشرٍ يفتحُ على ما فتحتَهُ القائمةُ لا أكثرَ ولا أقلَّ.
            Assert.NotNull(await db.CreateSubscriptions(context).GetById(db.HomsMateSubscriptionId));
        }

        await using (var context = db.CreateContext())
        {
            await db.CreatePermissions(context).SetUserPermissionsAsync(db.HomsLeadId, new[]
            {
                new UserPermissionItem { Code = "payments.view.all", IsGranted = false },
                new UserPermissionItem { Code = "subscriptions.view.all", IsGranted = false },
            });

            db.ActAs(db.HomsLeadId, "Employee");
            // لا قبضَ لهُ ولا تفعيلٌ في هذا الدفترِ: الاتساعُ كانَ منحةً لا ملكاً.
            Assert.Equal(new[] { db.HomsUnownedPaymentId },
                RowIds(await db.CreatePayments(context).GetAll()));
            Assert.Equal(new[] { db.HomsUnownedSubscriptionId },
                SubIds(await db.CreateSubscriptions(context).GetAll()));
            await Assert.ThrowsAsync<BranchScopeException>(() =>
                db.CreateSubscriptions(context).GetById(db.HomsMateSubscriptionId));
        }
    }

    /// <summary>
    /// التجديدُ لمسةٌ على تاريخِ البطاقةِ لا قراءةٌ لها: من حُجِبَتْ عنهُ البطاقةُ في
    /// دفترِهِ لا يمدُّ يدَهُ إلى دورتِها برقمِ العميلِ في مسارِ الـAPI — الفجوةُ التي
    /// بقيتْ مفتوحةً بعدَ إغلاقِ «GetById». والحاجزُ يسبقُ اللقطةَ، فالرفضُ لا يخلّفُ
    /// صفَّ رجوعٍ في دفترٍ لا يملِكُهُ رافضُهُ ولا تاريخاً محرّفاً على بطاقةِ غيرِهِ.
    /// </summary>
    [MySqlFact]
    public async Task RenewalOfAColleagueCardIsRefusedAndLeavesNoSnapshotBehind()
    {
        await using var db = await ScopePlate.CreateAsync();

        DateTime endBefore;
        long quotaBefore;
        await using (var setup = db.CreateContext())
        {
            // حصةٌ مقطوعةٌ ويدٌ معلّقةٌ: التجديدُ يصفّرُ الثلاثةَ، فمن لا يراهُ في
            // دفترِهِ لا يُعيدُ عدَّ حصّتِهِ ولا يُهدي أيامَهُ المجانيةَ لغيرِهِ.
            var card = await setup.Subscriptions.SingleAsync(s => s.Id == db.MateOwnedSubscriptionId);
            card.QuotaUsedBytes = 42L * 1024 * 1024 * 1024;
            card.QuotaCutAt = DateTime.Now.AddDays(-2);
            card.TempDaysGranted = 3;
            await setup.SaveChangesAsync();
            endBefore = card.EndDate;
            quotaBefore = card.QuotaUsedBytes.Value;
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var refused = await Assert.ThrowsAsync<BranchScopeException>(() =>
                db.CreateSubscriptions(context).Renew(db.MateClientId));
            OrdinalText.Has("موظف آخر", refused.Message);
        }

        await using (var check = db.CreateContext())
        {
            Assert.Equal(0, await check.SubscriptionRenewals
                .CountAsync(r => r.ClientId == db.MateClientId));
            var still = await check.Subscriptions.AsNoTracking()
                .SingleAsync(s => s.Id == db.MateOwnedSubscriptionId);
            Assert.Equal(db.HomsMateId, still.ActivatedByUserId);
            Assert.Equal(endBefore, still.EndDate);
            Assert.Equal(quotaBefore, still.QuotaUsedBytes);
            Assert.NotNull(still.QuotaCutAt);
            Assert.Equal(3, still.TempDaysGranted);
        }

        // والبطاقةُ تُفتَحُ لصاحبِها: المانعُ يدٌ لا بابٌ.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsMateId, "Employee");
            var (sub, snap) = await db.CreateSubscriptions(context).RenewWithSnapshotAsync(db.MateClientId);
            Assert.NotNull(snap);
            Assert.Equal(sub.EndDate, snap.NewEndDate);
        }
    }

    /// <summary>
    /// دفترُ لقطاتِ التجديدِ دفترٌ ماليٌّ: سطرٌ يسمّي فاتورةً وقبضاً واسمَ جيبٍ. القائمةُ
    /// تحذفُ سطرَ غيرِهِ (صفحةُ العميلِ تظلُّ تفتحُ لصاحبِها)، والمعاينةُ ترفضُ باللقبِ
    /// لأنَّ فيها مالاً، والتراجعُ أخطرُهما كلِّها. والمانعُ عقدُ الفاعلِ لا رقمُ اللقطةِ:
    /// منحُ «subscriptions.view.all» يفتحُ الثلاثةَ بلا تعديلِ شيفرةٍ.
    /// </summary>
    [MySqlFact]
    public async Task RenewalLedger_HidesAColleagueReceipt_AndRefusesPreviewAndUndo()
    {
        await using var db = await ScopePlate.CreateAsync();

        int snapshotId, invoiceId, paymentId, movementId;
        await using (var context = db.CreateContext())
        {
            var receipt = await ScopePlate.AddRenewalReceiptAsync(context, db.MateOwnedSubscriptionId,
                db.HomsBoxId, 300_000m, db.HomsMateId);
            snapshotId = receipt.Snapshot.Id;
            invoiceId = receipt.Invoice.Id;
            paymentId = receipt.Payment.Id;
            movementId = receipt.Movement.Id;
        }

        // صاحبُ البطاقةِ يقرأُ سندَهُ بكاملِ أرقامِهِ: الحجبُ إذنْ قرارٌ على يدٍ معروفةٍ
        // لا غيابُ صفٍّ، والشهادةُ رجوعُها ممكنٌ لو كانتِ اليدُ يدَها.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsMateId, "Employee");
            var ledger = db.CreateRenewals(context);
            var own = Assert.Single(await ledger.ListForClientAsync(db.MateClientId));
            Assert.Equal(snapshotId, own.RenewalId);
            Assert.Equal(invoiceId, own.InvoiceId);
            Assert.Equal(300_000m, own.Amount);
            Assert.False(string.IsNullOrWhiteSpace(own.InvoiceNumber));
            Assert.True((await ledger.PreviewAsync(snapshotId)).CanUndo);
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var ledger = db.CreateRenewals(context);
            Assert.Empty(await ledger.ListForClientAsync(db.MateClientId));

            // وفشلُ التحققِ لا يُكشفُ فيهِ مالٌ: الرفضُ جوابٌ بلا سطرٍ، لا سطرٌ ناقصٌ.
            var preview = await Assert.ThrowsAsync<BranchScopeException>(() => ledger.PreviewAsync(snapshotId));
            OrdinalText.Has("موظف آخر", preview.Message);
            var undo = await Assert.ThrowsAsync<BranchScopeException>(() =>
                ledger.UndoAsync(snapshotId, db.HomsStaffId, "زميلٌ", "خطأٌ في القبضِ"));
            OrdinalText.Has("موظف آخر", undo.Message);
        }

        await using (var check = db.CreateContext())
        {
            var still = await check.SubscriptionRenewals.AsNoTracking().SingleAsync(r => r.Id == snapshotId);
            Assert.Equal("Applied", still.Status);
            Assert.Null(still.UndoneBy);
            Assert.Null(still.UndoneAt);
            Assert.NotNull(await check.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == invoiceId));
            Assert.NotNull(await check.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == paymentId));
            Assert.Equal(0, await check.CashBoxTransactions
                .CountAsync(t => t.ReversesTransactionId == movementId));
            Assert.Equal(1_300_000m, (await check.CashBoxes.AsNoTracking()
                .SingleAsync(b => b.Id == db.HomsBoxId)).Balance);
            var card = await check.Subscriptions.AsNoTracking()
                .SingleAsync(s => s.Id == db.MateOwnedSubscriptionId);
            Assert.Equal(still.NewEndDate, card.EndDate);
        }

        // والبابُ يُفتَحُ بمصدرٍ مكتوبٍ في الكتالوجِ لا بقرابةٍ في المركزِ.
        await using (var context = db.CreateContext())
        {
            await db.CreatePermissions(context).SetUserPermissionsAsync(db.HomsStaffId, new[]
            {
                new UserPermissionItem { Code = "subscriptions.view.all", IsGranted = true },
            });
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var ledger = db.CreateRenewals(context);
            Assert.Equal(new[] { snapshotId },
                (await ledger.ListForClientAsync(db.MateClientId)).Select(r => r.RenewalId).ToArray());
            Assert.Equal(invoiceId, (await ledger.PreviewAsync(snapshotId)).InvoiceId);
        }
    }

    /// <summary>
    /// أخطرُ أبوابِ الرجوعِ: بطاقةٌ مشاعَةٌ بلا يدٍ (موروثٌ من قبلِ العمودِ) مالُها بيدِ
    /// زميلٍ معروفٍ. لو حُرِسَ الرجوعُ بالبطاقةِ وحدَها لانمحَتْ فاتورةُ غيرِهِ وقبضتُهُ
    /// لأنَّ صفَّ الاشتراكِ لا يسمّي أحداً، فالحارسُ ثانٍ على السندِ نفسِهِ. والرفضُ يقعُ
    /// داخلَ المعاملةِ، فالإثباتُ أنَّ البطاقةَ لم تتحرّكَ إثباتُ إلغاءِ الحفظَةِ لا حسنِ نيّةٍ.
    /// </summary>
    [MySqlFact]
    public async Task UndoOfAColleagueReceipt_IsRefusedAtTheMoneyGate_WithNothingHalfWritten()
    {
        await using var db = await ScopePlate.CreateAsync();

        int snapshotId, invoiceId, paymentId, movementId;
        await using (var context = db.CreateContext())
        {
            var receipt = await ScopePlate.AddRenewalReceiptAsync(context, db.HomsUnownedSubscriptionId,
                db.HomsBoxId, 120_000m, db.HomsMateId);
            snapshotId = receipt.Snapshot.Id;
            invoiceId = receipt.Invoice.Id;
            paymentId = receipt.Payment.Id;
            movementId = receipt.Movement.Id;
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var ledger = db.CreateRenewals(context);
            // البطاقةُ بلا يدٍ تُرىَ، والمعاينةُ تفتحُ: المانعُ تحتُ هو المالُ لا السطرُ.
            Assert.True((await ledger.PreviewAsync(snapshotId)).CanUndo);

            var refused = await Assert.ThrowsAsync<BranchScopeException>(() =>
                ledger.UndoAsync(snapshotId, db.HomsStaffId, "زميلٌ", "خطأٌ في القبضِ"));
            OrdinalText.Has("موظف آخر", refused.Message);
        }

        await using (var check = db.CreateContext())
        {
            Assert.NotNull(await check.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == invoiceId));
            Assert.NotNull(await check.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == paymentId));
            Assert.Equal(0, await check.CashBoxTransactions
                .CountAsync(t => t.ReversesTransactionId == movementId));
            Assert.Equal(1_120_000m, (await check.CashBoxes.AsNoTracking()
                .SingleAsync(b => b.Id == db.HomsBoxId)).Balance);
            var snap = await check.SubscriptionRenewals.AsNoTracking().SingleAsync(r => r.Id == snapshotId);
            Assert.Equal("Applied", snap.Status);
            Assert.Null(snap.UndoneBy);
            // التاريخُ لم يرجعْ رغم أنَّ البطاقةَ كانتْ محمّلةً في المعاملةِ الملغاةِ.
            var card = await check.Subscriptions.AsNoTracking()
                .SingleAsync(s => s.Id == db.HomsUnownedSubscriptionId);
            Assert.Equal(snap.NewEndDate, card.EndDate);
            Assert.Equal("Active", card.Status);
        }
    }

    /// <summary>
    /// اليدُ التي لا صاحبَ لها: العاملُ الخلفيُّ والسياقُ النظاميُّ لا يخترعانِ موظفاً
    /// ليكونَ السطرُ «منسوباً» إلى أحدٍ. كذبٌ في العمودِ أخطرُ من غيابِهِ: صفٌّ بيدٍ
    /// وهميةٍ يُحجَبُ عن صاحبِ البطاقةِ نفسِهِ، وصفٌّ بلا يدٍ يبقى ظاهراً لكلِّ يدٍ في
    /// المركزِ كما قرّرَ عقدُ العمودِ القابلِ للتفريغِ.
    /// </summary>
    [MySqlFact]
    public async Task SessionlessWrite_StampsNoGhostHand_AndStaysVisibleToEveryHandInBranch()
    {
        await using var db = await ScopePlate.CreateAsync();

        int subscriptionId, invoiceId;
        await using (var context = db.CreateContext())
        {
            db.ClearSession();
            subscriptionId = (await db.CreateSubscriptions(context)
                .Subscribe(db.HomsClientId, db.PlanId)).Id;
            invoiceId = (await db.CreateInvoices(context).Create(new CreateInvoiceDto
            {
                ClientId = db.HomsClientId,
                Total = 90_000m,
                DueDate = DateTime.Now.AddDays(3)
            })).Id;
        }

        await using (var check = db.CreateContext())
        {
            Assert.Null((await check.Subscriptions.AsNoTracking()
                .SingleAsync(s => s.Id == subscriptionId)).ActivatedByUserId);
            Assert.Null((await check.Invoices.AsNoTracking()
                .SingleAsync(i => i.Id == invoiceId)).CreatedByUserId);
        }

        // ولا يُعاقَبُ صاحبُ البطاقةِ على غيابِ الجلسةِ: السطرُ النظاميُّ في دفتريهما معاً.
        foreach (var (userId, role) in new[] { (db.HomsStaffId, "Employee"), (db.HomsMateId, "Employee") })
        {
            await using var context = db.CreateContext();
            db.ActAs(userId, role);
            Assert.Contains(subscriptionId, SubIds(await db.CreateSubscriptions(context).GetAll()));
            Assert.Contains(invoiceId, Ids(await db.CreateInvoices(context).GetPagedDetailed(1, 50)));
        }
    }

    /// <summary>معرفاتُ صفوفِ الصفحةِ لا عددُها: عددٌ مطابقٌ قد يخفي سطراً مكانَهُ سطرٌ.</summary>
    private static int[] Ids(InvoicePage page) =>
        page.Rows.Select(r => (int)r.GetType().GetProperty("Id").GetValue(r)).OrderBy(id => id).ToArray();

    /// <summary>معرفاتُ البطاقاتِ مرتَّبةً: المطابقةُ على السطورِ لا على عددِها وحدَهُ.</summary>
    private static int[] SubIds(IEnumerable<Subscription> subs) =>
        subs.Select(s => s.Id).OrderBy(id => id).ToArray();

    /// <summary>معرفاتُ سطورٍ تُرجِعُها الخدمةُ مشيَّدةً بنوعٍ مجهولٍ (مشروعُ الاستعلامِ).</summary>
    private static int[] RowIds(IEnumerable<object> rows) =>
        rows.Select(r => (int)r.GetType().GetProperty("Id").GetValue(r)).OrderBy(id => id).ToArray();

    /// <summary>
    /// رقمُ البطاقةِ العليا كما يقرَأُهُ المتصفّحُ: المنفذُ يردُّ الغلافَ المعتادَ،
    /// والردُّ بغيرِ «Ok» خطأٌ في الحسابِ لا قرارُ حجبٍ — الحجبُ هنا في الجمعِ لا في البابِ.
    /// </summary>
    private static async Task<FinancialDashboardDto> BoardAsync(Task<IActionResult> call)
    {
        var ok = Assert.IsType<OkObjectResult>(await call);
        return Assert.IsType<ApiResponse<FinancialDashboardDto>>(ok.Value).Data;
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

    // ==================== البطاقاتُ العليا ====================

    /// <summary>
    /// البطاقةُ العليا تُلخّصُ ما تُظهرهُ القائمةُ لا ما في الجدولِ: مجموعٌ يلمُّ قبضَ
    /// الزميلِ في الأعلى بينما سطرَهُ محجوبٌ في الأسفلِ تسريبٌ بأثرٍ رجعيٍّ لما أغلقتهُ
    /// السلسلةُ، وعدٌّ على سندٍ لا يراهُ الموظفُ يدعُوهُ إلى صفحةٍ لا تُعطِيهِ سطرَها.
    /// القياسُ من الطريقينِ معاً — منفذُ اللوحةِ ومنفذُ القائمةِ في الجلسةِ ذاتِها —
    /// لأنَّ تطابقَ اللوحةِ مع نفسِها يُثبِتُ الحسابَ ولا يُثبِتُ الحجبَ.
    /// </summary>
    [MySqlFact]
    public async Task MoneyBoard_SumsTheRowsThisHandSees_AndMatchesItsOwnLedger()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var board = await BoardAsync(db.CreateBoard(context).GetFinancialDashboard());

            // مئتانِ وخمسونَ ألفٌ يدُهُ، ومئةٌ وخمسونَ ألفٌ بلا يدٍ؛ وأربعمِئةِ
            // الزميلِ غائبةٌ عن الجمعِ لأنَّ محاورَها بيدِ غيرِهِ، وثلاثمِئةِ طرطوسَ
            // غائبةٌ عن النطاقِ — وجهانِ للحجبِ لا وجهٌ واحدٌ.
            Assert.Equal(400_000m, board.TotalRevenue);
            Assert.Equal(2, board.TotalPayments);
            Assert.Equal(200_000m, board.AveragePayment);
            // والنافذةُ الزمنيةُ كلُّها على السطورِ المرئيّةِ، لا السطورُ المرئيّةُ فيها
            // وحدَها: «اليومَ» و«السنةُ» يُجمَعانِ من الدفترِ المُحجَّبِ نفسِهِ.
            Assert.Equal(400_000m, board.TodayRevenue);
            Assert.Equal(400_000m, board.MonthRevenue);
            Assert.Equal(400_000m, board.YearRevenue);
            Assert.Equal(2, board.TotalInvoices);
            Assert.Equal(2, board.UnpaidInvoices);
            Assert.Equal(0, board.PaidInvoices);
            Assert.Equal(0, board.OverdueInvoices);
            // والمخططُ الشهريُّ لا ينطقُ بما كتمَهُ الدفترُ: أعمدةُ السنةِ كلِّها تُبلِغُ
            // المجموعَ نفسَهُ، فلا ظلَّ لقبضةٍ محجوبةٍ في العمودِ.
            Assert.Equal(400_000m, board.MonthlyRevenue.Sum(m => m.Revenue));
            Assert.Equal(0m, board.TotalExpenses);
            // والاسمُ الجديدُ يسمّي المصدرَ: تحصيلُ الدفعاتِ ناقصَ مصروفاتٍ مسجَّلةٍ، لا
            // هامشُ بضاعةٍ. لو بقِيَ «ربحاً» لقرأَهُ التاجرُ ثمنَ ما خرجَ من رفوفِهِ،
            // وهذا الرقمُ لا يسألُ الرفَّ سؤالاً واحدًا.
            Assert.Equal(400_000m, board.TotalSurplus);
            // ولا هامشَ مُعلَنَ بلا أسطُرٍ: لا فاتورةَ بضاعةٍ هنا، فاليقينُ «غيرُ نهائيٍّ»
            // ولا بطاقةَ تُزكّي رقماً لم يُبنَ.
            Assert.False(board.GoodsMarginIsFinal);
            Assert.Equal(0m, board.MonthMarginConfirmedSyp);

            // والمطابقةُ مع القائمةِ في الجلسةِ ذاتِها: لا رقمٌ يلمُّ ما لا يُعرَضُ.
            Assert.Equal(new[] { db.HomsPaymentId, db.HomsUnownedPaymentId },
                RowIds(await db.CreatePayments(context).GetAll()));
            Assert.Equal(2, (await db.CreateInvoices(context).GetPagedDetailed(1, 50)).Total);
        }

        // والمحاسبُ المُسنَدُ لحمصَ: سطورُ المركزِ الثلاثةُ في دفترِهِ، ولا قبضةٍ من
        // جارِهِ — الاتساعُ في اليدِ لا يمدُّ النطاقَ.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.AccountantId, "Accountant");
            var books = await BoardAsync(db.CreateBoard(context).GetFinancialDashboard());
            Assert.Equal(800_000m, books.TotalRevenue);
            Assert.Equal(3, books.TotalPayments);
            Assert.Equal(3, books.TotalInvoices);
        }

        // وموظفُ المركزِ الآخرِ لا يقرَأُ مالَ جارِهِ ولا عددَهُ.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.TartusStaffId, "Employee");
            var far = await BoardAsync(db.CreateBoard(context).GetFinancialDashboard());
            Assert.Equal(300_000m, far.TotalRevenue);
            Assert.Equal(1, far.TotalPayments);
            Assert.Equal(1, far.TotalInvoices);
        }

        // والمالكُ على الشركةِ كلِّها: الرقمُ نفسُهُ الذي تُرجِعُهُ قائمةٌ بلا حصرٍ.
        await using (var context = db.CreateContext())
        {
            db.ActAs(db.OwnerId, "Admin");
            var all = await BoardAsync(db.CreateBoard(context).GetFinancialDashboard());
            Assert.Equal(1_100_000m, all.TotalRevenue);
            Assert.Equal(4, all.TotalPayments);
            Assert.Equal(4, all.TotalInvoices);
        }
    }

    /// <summary>
    /// كلُّ دفترٍ بمحورِهِ: قدحُ «payments.view.all» يوسّعُ الإيرادَ ولا يمسُّ عددَ
    /// الفواتيرِ، وقدحُ «invoices.view.all» يعكسُها. لو كانَ القدحُ مفتاحاً عاماً لصارَ
    /// اتساعُ المالِ اتساعاً في البطاقةِ كلِّها، وهو أخطرُ ما في لوحةٍ تجمعُ أرقاماً
    /// من جدولينِ مختلفينِ. والنزعُ (منعٌ صريحٌ) يعيدُ الرقمَ لا يُبقيهِ معلَّقاً.
    /// </summary>
    [MySqlFact]
    public async Task MoneyBoard_EachGrantOpensItsOwnBookOnly_AndDenyClosesItAgain()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsLeadId, "Employee");
            var before = await BoardAsync(db.CreateBoard(context).GetFinancialDashboard());
            // لا قبضَ لهُ ولا سندَ: سطرٌ بلا صاحبٍ من كلِّ دفترٍ، وهو حدُّ ما صدرَ عنهُ.
            Assert.Equal(150_000m, before.TotalRevenue);
            Assert.Equal(1, before.TotalPayments);
            Assert.Equal(1, before.TotalInvoices);
        }

        await using (var context = db.CreateContext())
        {
            await db.CreatePermissions(context).SetUserPermissionsAsync(db.HomsLeadId, new[]
            {
                new UserPermissionItem { Code = "payments.view.all", IsGranted = true }
            });
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsLeadId, "Employee");
            var widened = await BoardAsync(db.CreateBoard(context).GetFinancialDashboard());
            Assert.Equal(800_000m, widened.TotalRevenue);
            Assert.Equal(3, widened.TotalPayments);
            // وعددُ الفواتيرِ على حالِهِ: القدحُ في دفترٍ لا يفتحُ دفترَ سواهُ.
            Assert.Equal(1, widened.TotalInvoices);
            await Assert.ThrowsAsync<BranchScopeException>(() =>
                db.CreateInvoices(context).GetById(db.HomsInvoiceId));
        }

        await using (var context = db.CreateContext())
        {
            await db.CreatePermissions(context).SetUserPermissionsAsync(db.HomsLeadId, new[]
            {
                new UserPermissionItem { Code = "payments.view.all", IsGranted = false }
            });

            db.ActAs(db.HomsLeadId, "Employee");
            var denied = await BoardAsync(db.CreateBoard(context).GetFinancialDashboard());
            Assert.Equal(150_000m, denied.TotalRevenue);
            Assert.Equal(1, denied.TotalPayments);
        }
    }

    /// <summary>
    /// السطرُ بلا يدٍ باقٍ في دفترِ كلِّ مَن في المركزِ — قرارٌ لا سهوٌ، ويجبُ أن يظهرَ
    /// في اللوحةِ كما يظهرُ في القائمةِ لا في واحدةٍ دونَ الأخرى: لو استثنَتِ البطاقةُ
    /// سطورَ الماضي وحصرَتِ القائمةُ نفسَها فيها، صارَ الفرقُ بينَ الرقمينِ هو حجمَ ما
    /// لا يراهُ أحدٌ، والموظفُ الذي يقرَأُ «لا شيءَ في الصندوقِ» يُحصّلُ ولا يُحصَّلُ لهُ.
    /// </summary>
    [MySqlFact]
    public async Task MoneyBoard_AndRegister_AgreeOnEveryLegacyOwnerlessRow()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var board = await BoardAsync(db.CreateBoard(context).GetFinancialDashboard());
            var money = await db.CreatePayments(context).GetAll();
            var cards = await db.CreateInvoices(context).GetPagedDetailed(1, 50);

            Assert.Contains(db.HomsUnownedPaymentId, RowIds(money));
            Assert.Contains(db.HomsUnownedInvoiceId, Ids(cards));
            // والمجموعُ في البطاقةِ يساوي مجموعَ السطورِ المعروضةِ حرفيّاً، عدّاً ومالاً.
            Assert.Equal(cards.Total, board.TotalInvoices);
            Assert.Equal(500_000m, cards.UnpaidAmount);
            Assert.Equal(money.Count(), board.TotalPayments);
        }
    }

    // ==================== مصدرُ الطلبِ لا غيابُهُ ====================

    /// <summary>
    /// «لا معرّفَ في الطلبِ» كانَ يُقرأُ «سياقٌ نظاميٌّ» فتُنزَعُ الحواجزُ كلُّها. الصيغةُ
    /// الآنَ أربعةُ وجوهٍ تُسمَّى قبلَ أن تُجاب: نظامٌ بلا طلبٍ، وموظفٌ، وبوابةُ عميلٍ،
    /// وطلبٌ لا هويّةَ فيهِ. المقياسُ من الخدمةِ لا من الشاشةِ، لأنَّ الشاشةَ تُخفي
    /// والخدمةَ هي التي تقرّرُ مَن يقرَأُ مالَ الشركةِ كلِّه.
    /// </summary>
    [MySqlFact]
    public async Task StaffAxis_IsOpenToSystemContextOnly_PortalAndAnonymousAreRefused()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            var branches = db.CreateBranches(context);
            var actors = db.CreateActors(context);

            // (١) بلا طلبٍ أصلاً: المؤقّتُ وترقيةُ القاعدةِ والسكريبتُ. هنا يبقى المفتوحُ
            // صواباً وإلا ماتَ الجامعُ الخلفيُّ وهو يسألُ عن كلِّ المراكز.
            db.ClearSession();
            var system = await branches.CurrentAsync();
            Assert.Equal(ScopeOrigin.System, system.Origin);
            Assert.True(system.StaffAxisAllowed);
            Assert.True(await actors.SeesAllAsync(system, ActorScopeService.InvoicesAll));
            Assert.Null(actors.ActorId);

            // (٢) موظفٌ: الصفةُ مقروءةٌ، فمحورُ الفاعلِ يعملُ عليهِ كما كانَ قبلَ التقسيمِ.
            db.ActAs(db.HomsStaffId, "Employee");
            var staff = await branches.CurrentAsync();
            Assert.Equal(ScopeOrigin.Staff, staff.Origin);
            Assert.True(staff.StaffAxisAllowed);
            Assert.Equal(new[] { db.HomsBranchId }, staff.BranchIds);
            Assert.False(await actors.SeesAllAsync(staff, ActorScopeService.InvoicesAll));

            // (٣) طلبٌ حيٌّ لا هويّةَ لموظفٍ فيهِ: يُرفَضُ رفضاً. القائمةُ الفارغةُ كانت
            // توهمُ الناظرَ أنَّ الدفترَ خلا، والرفضُ يقولُ الحقيقةَ: لا إذنْ لا وجودْ.
            db.ActAnonymously();
            var anon = await branches.CurrentAsync();
            Assert.Equal(ScopeOrigin.Anonymous, anon.Origin);
            Assert.False(anon.StaffAxisAllowed);
            // ومحورُ المركزِ لم يمسّهُ التقسيمُ: كلُّ مَن يقرَأُ «Unrestricted» بقِيَ على
            // قاعدتِهِ، وإلا كانت الترقيةُ عطّلتِ المنصّةَ كلَّها لتسدَّ باباً واحداً.
            Assert.True(anon.Unrestricted);
            var refusal = await Assert.ThrowsAsync<BranchScopeException>(() =>
                actors.SeesAllAsync(anon, ActorScopeService.InvoicesAll));
            Assert.Contains("لا يحملُ هويّةَ موظفٍ", refusal.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// توكنُ البوابةِ لا يقفُ في صفِّ الموظفين: محاورُهم تُغلَقُ عندَهُ، ومالُ صاحبِ
    /// الحسابِ يبقَى لهُ من بابِهِ. الوجهانِ في اختبارٍ واحدٍ لأنَّ الإصلاحَ الناقصَ كانَ
    /// سيُغلقُ البوابةَ على صاحبِها قبلَ أن يمنعَها عن جارِهِ.
    /// </summary>
    [MySqlFact]
    public async Task PortalToken_ReadsItsOwnInvoiceAndNeverTheStaffBooks()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            var branches = db.CreateBranches(context);
            var invoices = db.CreateInvoices(context);

            db.ActAsClient(db.HomsClientId);
            var scope = await branches.CurrentAsync();
            Assert.Equal(ScopeOrigin.Portal, scope.Origin);
            Assert.False(scope.StaffAxisAllowed);
            Assert.True(BranchScopeService.IsClientToken(db.CurrentPrincipal));

            // ملكيَّتُهُ تُفتَّشُ في الاستعلامِ لا بعدَهُ: لا صفٌّ يُحمَلُ ثم يُدفَن.
            var own = await invoices.GetOwnedById(db.HomsInvoiceId, db.HomsClientId);
            Assert.NotNull(own);
            Assert.Equal(db.HomsClientId, own.ClientId);
            Assert.Null(await invoices.GetOwnedById(db.TartusInvoiceId, db.HomsClientId));
            // وسطرٌ في مركزِهِ لكنهُ لعميلٍ غيرِهِ: لا يُرجَعُ به أصلاً.
            Assert.Null(await invoices.GetOwnedById(db.HomsMateInvoiceId, db.TartusClientId));

            // ودفترُ الموظفينَ بمحورِهِ لا يُفتَحُ لها: القائمةُ والسطرُ سؤالٌ واحد.
            await Assert.ThrowsAsync<BranchScopeException>(() => invoices.GetById(db.HomsInvoiceId));
            await Assert.ThrowsAsync<BranchScopeException>(() => invoices.GetPagedDetailed(1, 50));
            await Assert.ThrowsAsync<BranchScopeException>(() =>
                db.CreateActors(context).EnsureActorVisibleAsync(scope, null,
                    ActorScopeService.InvoicesAll, "الفاتورة"));
            // وسطرٌ بلا صاحبٍ لا يفتحُ الدفترَ لبوابةٍ: السؤالُ عن الطلبِ قبلَ السؤالِ عن الصفِّ.
            await Assert.ThrowsAsync<BranchScopeException>(() => invoices.GetById(db.HomsUnownedInvoiceId));
        }
    }

    /// <summary>
    /// البابانِ اللذانِ يقرؤُهُما العميلُ نفسُهُ بعدَ التقسيمِ: فاتورتُهُ تصلُهُ، ورقمٌ في
    /// شريطِ العنوانِ لا يصلُ إلى فاتورةِ جارِهِ، والموظفُ يبقى على حارسِهِ. المقياسُ من
    /// المتحكّمِ لأنَّ الحارسَ القديمَ كانَ يقرّرُ بعدَ أن يُخرَجَ الصفُّ.
    /// </summary>
    [MySqlFact]
    public async Task InvoiceDoors_PortalKeepsItsOwnRows_StaffKeepsTheirGuards()
    {
        await using var db = await ScopePlate.CreateAsync();

        await using (var context = db.CreateContext())
        {
            db.ActAsClient(db.HomsClientId);
            var portalDoor = db.CreateInvoiceDoor(context);
            Assert.IsType<OkObjectResult>(await portalDoor.GetInvoiceById(db.HomsInvoiceId));
            Assert.IsType<NotFoundObjectResult>(await portalDoor.GetInvoiceById(db.TartusInvoiceId));
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.HomsStaffId, "Employee");
            var staffDoor = db.CreateInvoiceDoor(context);
            Assert.IsType<OkObjectResult>(await staffDoor.GetInvoiceById(db.HomsInvoiceId));
            await Assert.ThrowsAsync<BranchScopeException>(() =>
                staffDoor.GetInvoiceById(db.HomsMateInvoiceId));
        }

        await using (var context = db.CreateContext())
        {
            db.ActAs(db.OwnerId, "Admin");
            var ownerDoor = db.CreateInvoiceDoor(context);
            Assert.IsType<OkObjectResult>(await ownerDoor.GetInvoiceById(db.TartusInvoiceId));
        }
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
        public int HomsMateId { get; private set; }
        public int HomsLeadId { get; private set; }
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
        public int HomsMateInvoiceId { get; private set; }
        public int HomsUnownedInvoiceId { get; private set; }
        public int HomsSubscriptionId { get; private set; }
        public int HomsMateSubscriptionId { get; private set; }
        public int HomsUnownedSubscriptionId { get; private set; }
        public int TartusSubscriptionId { get; private set; }
        public int HomsPaymentId { get; private set; }
        public int HomsMatePaymentId { get; private set; }
        public int HomsUnownedPaymentId { get; private set; }
        public int TartusPaymentId { get; private set; }

        // بطاقةٌ وحيدةٌ لعميلٍ وحيدٍ بيدِ الزميلِ: التجديدُ يُفتَحُ برقمِ العميلِ لا
        // برقمِ البطاقةِ، فلو شاركهُ زميلٌ بطاقةً أخرى لانتقى «الأحدثُ انتهاءً» باباً
        // غيرَ الذي يُرادُ سدُّهُ، فصارَ الإثباتُ على تاريخٍ لا على يدٍ.
        public int MateClientId { get; private set; }
        public int MateOwnedSubscriptionId { get; private set; }
        public int PlanId { get; private set; }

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
                // الكتالوجُ الحقيقيُّ بأدوارِهِ، لا قائمةٌ يكتبُها الاختبارُ: المنحُ المُثبَتُ
                // هنا هو المنحُ الذي يُقرأُ عندِ الإقلاع، فأكوادُ الصلاحياتِ الجديدةُ
                // تُختبَرُ وهي تُزرَعُ لا وهي مُفترضة.
                PermissionSeed.Seed(context);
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

        /// <summary>
        /// بلا جلسةٍ: هذا هو سياقُ العاملِ الخلفيِّ لا إهمالُ الاختبارِ. اليَدُ التي لا
        /// صاحبَ لها يجبُ أن تُرىَ في العمودِ لا أن تُنسَبَ لموظفٍ وهميٍّ يريحُ السجلَ
        /// ويكذبُ على من يقرأُهُ بعدَ شهرٍ.
        /// </summary>
        public void ClearSession() => _http.HttpContext = null;

        /// <summary>
        /// توكنُ بوابةِ العميلِ كما يخرِجُهُ «JwtService.GenerateToken(client)»: الدورُ
        /// «Client» و«Type=client» و«NameIdentifier» معرّفُ العميلِ لا الموظفِ. هذا هو
        /// الوجهُ الذي كانَ يُحسَبُ «سياقاً نظامياً» فتُنزَعُ عندَهُ الحواجزُ كلُّها.
        /// </summary>
        public void ActAsClient(int clientId)
        {
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, clientId.ToString()),
                new Claim(ClaimTypes.Name, "portal"),
                new Claim(ClaimTypes.Role, "Client"),
                new Claim("Type", "client"),
            }, "TestAuth");
            _http.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        }

        /// <summary>طلبٌ وصلَ بلا هويّةٍ مقروءةٍ: منفذٌ مجهولٌ لا عاملٌ خلفيٌّ.</summary>
        public void ActAnonymously() => _http.HttpContext = new DefaultHttpContext();

        public ClaimsPrincipal CurrentPrincipal => _http.HttpContext?.User;

        /// <summary>
        /// بابُ الفاتورةِ كما يقرَأُهُ المتصفّحُ: الجلسةُ المحقونةُ هي نفسُها التي تسمعُ
        /// منها الخدمةُ نطاقَها، فلا يُثبَتُ قرارٌ على نسخةٍ من البابِ لا يفتَحُها أحدٌ.
        /// ما بعدَ الحاجزِ (تصديرُ الورقةِ) لا يُستدعى في هذا المسارِ، فلا علبةَ pdf تُبنى.
        /// </summary>
        public InvoicesController CreateInvoiceDoor(AppDbContext context) =>
            new(CreateInvoices(context), null!, context, CreateBranches(context), null!, null!)
            {
                ControllerContext = new ControllerContext { HttpContext = _http.HttpContext! }
            };

        public BranchScopeService CreateBranches(AppDbContext context) => new(context, _cache, _http);

        public AccountingService CreateAccounting(AppDbContext context) => new(context);

        public AuditService CreateAudit(AppDbContext context) => new(context, _http, NullLogger<AuditService>.Instance);

        public CashBoxService CreateCashBoxes(AppDbContext context) =>
            new(context, CreateAccounting(context), CreateBranches(context),
                NullLogger<CashBoxService>.Instance, CreateAudit(context));

        public PermissionService CreatePermissions(AppDbContext context) => new(context, _cache);

        public ActorScopeService CreateActors(AppDbContext context) =>
            new(CreateBranches(context), CreatePermissions(context));

        public InvoiceService CreateInvoices(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateBranches(context), CreateActors(context));

        public ExpenseService CreateExpenses(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateAudit(context), CreateBranches(context));

        public SubscriptionService CreateSubscriptions(AppDbContext context) =>
            new(context, CreateActors(context));

        /// <summary>
        /// الدفترُ يُقرَأُ هنا لا يُكتَبُ فيهِ، فلا حاجةَ برسائلَ ولا بتجهيزٍ: ما تُثبِتُهُ
        /// الصفيحةُ يدُ القَيِّدِ لا مسارُ القبضِ نفسِه.
        /// </summary>
        public PaymentService CreatePayments(AppDbContext context) =>
            new(context, CreateCashBoxes(context), CreateBranches(context), CreateActors(context), null!, null!);

        /// <summary>
        /// الدفترُ يُقرَأُ والرجوعُ يُرفَضُ هنا، فلا شبكةَ تُلمَسُ ولا جلسةَ RADIUS تُقطَعُ:
        /// الحواجزُ كلُّها تُقرأُ قبلَ القفلِ وقبلَ المالِ، فخدمةُ التجهيزِ لا تُستدعى في
        /// أيِّ مسارٍ مختبَرٍ. ما بعدَ الحاجزِ تقيسُهُ «RenewalUndoTests» بتجهيزٍ حيٍّ.
        /// </summary>
        public SubscriptionRenewalService CreateRenewals(AppDbContext context) =>
            new(context, CreateCashBoxes(context), null!, CreateAudit(context), CreateActors(context),
                NullLogger<SubscriptionRenewalService>.Instance);

        /// <summary>
        /// بطاقةُ المالِ العليا تُبنى من اليدِ التي تقرأُ الدفترَ لا من يدٍ ثانيةٍ: لو
        /// اختلفَ حقنُ النطاقِ عن حقنِ الخدمةِ لكانَ الإثباتُ على لوحةٍ غيرِ اللوحةِ التي
        /// تُفتَحُ للموظفِ. لا كتابةَ في هذا المسارِ، فلا تجهيزَ ولا صندوقَ يُلمَسُ.
        /// </summary>
        public FinancialController CreateBoard(AppDbContext context)
        {
            // يدٌ واحدةٌ تفتحُ الدفترَ وتقسِمُ الهامشَ: نسختانِ من النطاقِ في البطاقةِ
            // نفسِها تعنيانِ أنَّ نصفَ الرقمِ قُرِئَ بيدٍ لم تختبرُها.
            var branches = CreateBranches(context);
            return new FinancialController(context, CreateExpenses(context), branches, CreateActors(context),
                new GoodsMarginService(context, branches))
            {
                ControllerContext = new ControllerContext { HttpContext = _http.HttpContext! }
            };
        }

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
            // زميلانِ في المركزِ نفسِه: عقدُ الفاعلِ لا محورُ المركزِ هو الذي يفصلُ بينهما،
            // فبلا هذينِ السطرينِ يظلُّ «ما فعّلَهُ غيري» فرضيةً لا مقيساً.
            HomsMateId = (await AddUserAsync(context, "homs-mate@test", "Employee", "Assigned", HomsBranchId)).Id;
            HomsLeadId = (await AddUserAsync(context, "homs-lead@test", "Employee", "Assigned", HomsBranchId)).Id;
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
            PlanId = plan.Id;

            HomsClientId = (await AddClientAsync(context, "c-homs", "مشترِكُ حمص", HomsBranchId)).Id;
            TartusClientId = (await AddClientAsync(context, "c-tartus", "مشترِكُ طرطوس", TartusBranchId)).Id;
            HomelessClientId = (await AddClientAsync(context, "c-homeless", "مشترِكٌ بلا مركز", null)).Id;

            // البطاقاتُ بيدِ مَن فعّلَها، سوى واحدةٍ بلا يدٍ: هيَ وجهٌ آخرُ للماضي، ولا
            // يملِكُ الحاضرُ أن يُخلي قائمةَ الموظفِ من تاريخِ مركزِهِ كلِّهِ.
            HomsSubscriptionId = (await AddSubscriptionAsync(context, HomsClientId, plan, HomsStaffId)).Id;
            HomsMateSubscriptionId = (await AddSubscriptionAsync(context, HomsClientId, plan, HomsMateId)).Id;
            HomsUnownedSubscriptionId = (await AddSubscriptionAsync(context, HomsClientId, plan)).Id;
            TartusSubscriptionId = (await AddSubscriptionAsync(context, TartusClientId, plan, TartusStaffId)).Id;
            await AddSubscriptionAsync(context, HomelessClientId, plan);

            MateClientId = (await AddClientAsync(context, "c-mate-only", "مشترِكُ الزميلِ وحدَهُ", HomsBranchId)).Id;
            MateOwnedSubscriptionId = (await AddSubscriptionAsync(context, MateClientId, plan, HomsMateId)).Id;
            await context.SaveChangesAsync();

            // صندوقُ كلِّ مركزٍ في يدِ موظّفِه، وصندوقٌ عامٌّ لا يملكه أحد.
            HomsBoxId = (await AddBoxAsync(context, "BOX-HMS", HomsBranchId, HomsStaffId, 1_000_000m)).Id;
            TartusBoxId = (await AddBoxAsync(context, "BOX-TRS", TartusBranchId, TartusStaffId, 800_000m)).Id;
            SharedBoxId = (await AddBoxAsync(context, "BOX-GEN", null, null, 500_000m)).Id;

            HomsShelfId = (await AddWarehouseAsync(context, "WH-HMS", "رفُّ حمص", HomsBranchId)).Id;
            TartusShelfId = (await AddWarehouseAsync(context, "WH-TRS", "رفُّ طرطوس", TartusBranchId)).Id;
            SharedShelfId = (await AddWarehouseAsync(context, "WH-GEN", "الرفُّ المشترك", null)).Id;

            // كلُّ فاتورةٍ بيدِ مَن أصدرَها، سوى واحدةٍ بلا صاحبٍ: سطراً قديماً أو سطرَ
            // مؤقّتٍ — وشرطُ القراءةِ يُبقي «بلا صاحبٍ» ظاهرةً وإلا خلت قائمةُ الموظفِ
            // من تاريخِ مركزِهِ كلِّهِ.
            HomsInvoiceId = (await AddInvoiceAsync(context, HomsClientId, plan, HomsStaffId)).Id;
            HomsMateInvoiceId = (await AddInvoiceAsync(context, HomsClientId, plan, HomsMateId)).Id;
            HomsUnownedInvoiceId = (await AddInvoiceAsync(context, HomsClientId, plan)).Id;
            TartusInvoiceId = (await AddInvoiceAsync(context, TartusClientId, plan, TartusStaffId)).Id;

            // سطورُ القبضِ بلا سندٍ: الدفترُ هو المُختبَرُ لا حسابُ الفاتورةِ، والربطُ
            // بسطرٍ موجودٍ كانَ ليُنقِلَ أرقامَ صفحةِ الفواتيرِ فيُختبَرُ شيءٌ ويُثبَتُ آخرُ.
            HomsPaymentId = (await AddPaymentAsync(context, HomsClientId, HomsBoxId, 250_000m, HomsStaffId)).Id;
            HomsMatePaymentId = (await AddPaymentAsync(context, HomsClientId, HomsBoxId, 400_000m, HomsMateId)).Id;
            HomsUnownedPaymentId = (await AddPaymentAsync(context, HomsClientId, HomsBoxId, 150_000m)).Id;
            TartusPaymentId = (await AddPaymentAsync(context, TartusClientId, TartusBoxId, 300_000m, TartusStaffId)).Id;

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

        public static async Task<Invoice> AddInvoiceAsync(AppDbContext context, int clientId, Plan plan,
            int? actorId = null)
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
                Status = "Pending",
                CreatedByUserId = actorId
            };
            context.Invoices.Add(invoice);
            await context.SaveChangesAsync();
            return invoice;
        }

        private static async Task<Subscription> AddSubscriptionAsync(AppDbContext context, int clientId,
            Plan plan, int? actorId = null)
        {
            var sub = new Subscription
            {
                ClientId = clientId,
                PlanId = plan.Id,
                StartDate = DateTime.Now.AddDays(-10),
                EndDate = DateTime.Now.AddDays(20),
                IsActive = true,
                Status = "Active",
                PaidAmount = plan.Price,
                ActivatedByUserId = actorId
            };
            context.Subscriptions.Add(sub);
            await context.SaveChangesAsync();
            return sub;
        }

        private static async Task<Payment> AddPaymentAsync(AppDbContext context, int clientId, int boxId,
            decimal amount, int? actorId = null)
        {
            var payment = new Payment
            {
                ClientId = clientId,
                Amount = amount,
                Date = DateTime.Now,
                PaymentMethod = "Cash",
                Status = "Completed",
                Notes = "قبضٌ في صفيحةِ العزلِ",
                CashBoxId = boxId,
                CreatedByUserId = actorId
            };
            context.Payments.Add(payment);
            await context.SaveChangesAsync();
            return payment;
        }

        /// <summary>
        /// سندُ تجديدٍ كاملُ الشهادةِ: لقطةٌ بصمةُها مطابقةٌ للبطاقةِ، وفاتورةٌ بلا بنودٍ
        /// عليها قبضةٌ واحدةٌ، وحركةُ صندوقٍ تُعرَفُ بالرقمِ لا بالمرجعِ. اليَدانِ تُمرَّرَانِ
        /// منفصلتَينِ — «moneyOwner» لليدِ التي قبضتْ — لأنَّ موضعَ الاختبارِ اختلافُ يدِ
        /// البطاقةِ عن يدِ المالِ، ولأنَّ الحارسَ الذي لا يُثبَّتُ على شهادةٍ كاملةٍ لا يُثبَتُ.
        /// </summary>
        public static async Task<(SubscriptionRenewal Snapshot, Invoice Invoice, Payment Payment,
            CashBoxTransaction Movement)> AddRenewalReceiptAsync(AppDbContext context, int subscriptionId,
            int boxId, decimal amount, int? moneyOwner)
        {
            var sub = await context.Subscriptions.AsNoTracking().SingleAsync(s => s.Id == subscriptionId);
            var plan = await context.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == sub.PlanId);

            var invoice = new Invoice
            {
                InvoiceNumber = $"INV-RNW-{Guid.NewGuid():N}"[..20],
                ClientId = sub.ClientId,
                SubscriptionId = sub.Id,
                SubTotal = amount,
                Total = amount,
                Date = DateTime.Now,
                DueDate = DateTime.Now,
                IsPaid = true,
                PaidAt = DateTime.Now,
                Status = "Paid",
                Notes = "سندُ تجديدٍ في صفيحةِ العزلِ",
                CreatedByUserId = moneyOwner
            };
            context.Invoices.Add(invoice);

            var box = await context.CashBoxes.SingleAsync(b => b.Id == boxId);
            var movement = new CashBoxTransaction
            {
                CashBoxId = box.Id,
                Direction = "In",
                Amount = amount,
                Currency = "SYP",
                BaseAmount = amount,
                BalanceAfter = box.Balance + amount,
                ReferenceType = "Renewal",
                ReferenceId = sub.Id,
                Notes = "قبضُ تجديدٍ في صفيحةِ العزلِ",
                CreatedBy = moneyOwner
            };
            box.Balance = movement.BalanceAfter;
            context.CashBoxTransactions.Add(movement);
            await context.SaveChangesAsync();

            var payment = new Payment
            {
                ClientId = sub.ClientId,
                SubscriptionId = sub.Id,
                InvoiceId = invoice.Id,
                Amount = amount,
                Date = DateTime.Now,
                PaymentMethod = "Cash",
                Status = "Completed",
                CashBoxId = box.Id,
                Notes = "دفعَةُ تجديدٍ نقدًا",
                CreatedByUserId = moneyOwner
            };
            context.Payments.Add(payment);

            var snapshot = new SubscriptionRenewal
            {
                SubscriptionId = sub.Id,
                ClientId = sub.ClientId,
                OldEndDate = sub.EndDate.AddDays(-30),
                OldPlanId = sub.PlanId,
                OldPaidAmount = sub.PaidAmount,
                // البطاقةُ قبلَ هذا التجديدِ منتهيةٌ — وهو سببُهُ الواقعيُّ، والفرقُ بينَ
                // «Expired» و«Active» هو ما يُرىَ عليهِ أثرُ الرجوعِ أو عدمُهُ.
                OldIsActive = false,
                OldStatus = "Expired",
                NewEndDate = sub.EndDate,
                NewPlanId = sub.PlanId,
                NewPaidAmount = sub.PaidAmount,
                NewIsActive = sub.IsActive,
                NewStatus = sub.Status,
                NewPlanName = plan?.Name,
                CashBoxId = box.Id,
                Amount = amount,
                Currency = "SYP",
                PerformedBy = "يدُ الزميلِ",
                Status = "Applied",
                CreatedAt = sub.RenewedAt ?? DateTime.Now
            };
            context.SubscriptionRenewals.Add(snapshot);
            await context.SaveChangesAsync();

            snapshot.InvoiceId = invoice.Id;
            snapshot.PaymentId = payment.Id;
            snapshot.CashTransactionId = movement.Id;
            await context.SaveChangesAsync();

            return (snapshot, invoice, payment, movement);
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
