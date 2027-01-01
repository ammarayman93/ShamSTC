using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// عقدُ العهدة: قاعدةٌ واحدةٌ في الخادمِ تحرسُ صندوقَ كلِّ حامل — لا يُقيَّد فيه ولا
/// منه إلا حاملُه أو مشرفٌ صريح. الاختبارُ هنا يقرأُ المصدرَ لا يشغّلُه، لأنَّ ما
/// يُسقِطُ العقدَ صامتاً هو نسيانُ البوّابةِ في مسارٍ واحد: التصفيةُ تبقى محميّةً
/// والتحويلُ يُصبحُ باباً خلفيّاً يُفرِغُ عهدةَ الزميل. فيُطلَبُ الاسمُ نفسُه في
/// المواضعِ كلِّها، والفهرسانِ الفريدانِ يُطلَبانِ في الترقية، والصلاحيةُ الجديدةُ
/// تُطلَبُ في البذرةِ والشاشةِ معاً.
/// </summary>
public sealed class CustodyContractTests
{
    [Fact]
    public void CashBoxService_HasOneCustodyGateAndTheLedgerPathsCallIt()
    {
        var service = Code("Services", "CashBoxService.cs");

        Assert.Contains("private static void EnsureCustodyAllowed(", service, StringComparison.Ordinal);
        Assert.Contains("عهدَةُ موظّفٍ آخر", service, StringComparison.Ordinal);

        // مسارُ المالِ الواحد — التسوية — يقفلُ الصندوقَ ثمّ يفحصُ العهدةَ في الجلسة.
        Assert.Contains("EnsureCustodyAllowed(box, userId, actorIsSupervisor)", service,
            StringComparison.Ordinal);
        // التحويلُ يفحصُ طرفيه: العهدةُ تُمنَعُ دخولاً وخروجاً لا خروجاً وحده.
        Assert.Contains("EnsureCustodyAllowed(from, userId, actorIsSupervisor)", service,
            StringComparison.Ordinal);
        Assert.Contains("EnsureCustodyAllowed(to, userId, actorIsSupervisor)", service,
            StringComparison.Ordinal);
        // من يختارُ الصندوقَ بنفسه خارج مسارِ التسوية (المحفظة) يمرّ من البوّابةِ نفسِها.
        Assert.Contains("public void EnsureCustody(CashBox box, int? actorUserId, bool actorIsSupervisor = false)",
            service, StringComparison.Ordinal);
        Assert.Contains("EnsureCustodyAllowed(chosen, actorUserId, actorIsSupervisor)", service,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ManualMovementAndTransfer_AcceptAnExplicitSupervisorFlag()
    {
        var service = Code("Services", "CashBoxService.cs");
        Assert.Contains("public async Task<CashBoxTransaction> ManualMovement(", service,
            StringComparison.Ordinal);
        Assert.Contains("ManualCashMovementDto dto, int? userId, bool actorIsSupervisor = false", service,
            StringComparison.Ordinal);
        Assert.Contains("public async Task Transfer(CashBoxTransferDto dto, int? userId, bool actorIsSupervisor = false)",
            service, StringComparison.Ordinal);
        Assert.Contains("actorIsSupervisor: actorIsSupervisor);", service, StringComparison.Ordinal);
    }

    [Fact]
    public void Settlement_GuardsBothEndsAndReservesUndoToTheCustodyCode()
    {
        var service = Code("Services", "SettlementService.cs");

        Assert.Contains("public async Task<SettlementDto> SettleAsync(SettleDto dto, int? userId, bool actorIsSupervisor = false)",
            service, StringComparison.Ordinal);
        // الرفضُ على الطرفين: صندوقُ العهدةِ لا يُفرَّغُ ولا يُملأُ بيدِ غيرِ حامله.
        Assert.Contains("from.CustodianUserId != null && !actorIsSupervisor && from.CustodianUserId != userId",
            service, StringComparison.Ordinal);
        Assert.Contains("to.CustodianUserId != null && !actorIsSupervisor && to.CustodianUserId != userId",
            service, StringComparison.Ordinal);

        // التراجعُ يحرّكُ عكسَ التصفيةِ بيدِ الرمزِ لا بصفةِ «مشرفٍ» ثابتةٍ في الشيفرةِ:
        // فلا يعودُ بيدِ الموظّفِ مسارٌ يمحو سندَه، ولا يملكُ مالَ العهدةِ كلُّ من حملَ
        // «settlements.manage» — الوكالةُ رمزٌ تسمّيهِ شاشةُ الأدوارِ وتُسحَبُ منها.
        var undoAt = service.IndexOf("TransferPairAsync(to.Id, from.Id", StringComparison.Ordinal);
        Assert.True(undoAt > 0, "لم يُعثر على تحويلِ التراجعِ في خدمة التصفية.");
        Assert.Contains("actorIsSupervisor: await MayOverrideCustodyAsync(userId)",
            service[undoAt..(undoAt + 360)], StringComparison.Ordinal);
    }

    [Fact]
    public void SettlementEndpoints_RequireSettlePermissionAndGuardUndoWithTheCode()
    {
        var controller = Code("Controllers", "SettlementsController.cs");

        Assert.Contains("[HasPermission(\"cashboxes.settle\", \"cashboxes.manage\")]", controller,
            StringComparison.Ordinal);
        Assert.Contains("SettleAsync(dto, CurrentUserId, await MayOverrideCustodyAsync())", controller,
            StringComparison.Ordinal);

        // البابُ لا يسألُ عمودَ الدورِ: لا «IsSupervisor» في الملفِ كلِّهِ، وخمسةُ أبوابِ
        // مالٍ تسألُ الرمزَ — تصفيةٌ وطلبٌ واعتمادٌ ورفضٌ وسلفةٌ.
        Assert.DoesNotContain("IsSupervisor", controller, StringComparison.Ordinal);
        Assert.Contains(
            "private Task<bool> MayOverrideCustodyAsync() => _service.MayOverrideCustodyAsync(CurrentUserId);",
            controller, StringComparison.Ordinal);
        Assert.Equal(5, Occurrences(controller, "await MayOverrideCustodyAsync()"));

        var undoAt = controller.IndexOf("[HttpPost(\"{id}/undo\")]", StringComparison.Ordinal);
        Assert.True(undoAt > 0, "لم يُعثر على منفذِ التراجع.");
        var undo = controller[undoAt..(undoAt + 280)];
        // الدفعَةُ 4ب من #15 نقلتِ الحاكمَ من نصِّ الأدوارِ إلى الرمزِ: «settlements.manage»
        // يحملُهُ Admin وAccountant، وهو نفسُ من كانَ في القائمةِ المحذوفةِ. القرينُ مقيسٌ
        // حيًّا في «ConvertedDoorParityTests»، والبابُ مسجَّلٌ في «RoleListRatchetTests».
        Assert.Contains("[HasPermission(\"settlements.manage\")]", undo, StringComparison.Ordinal);
        Assert.DoesNotContain("[Authorize(Roles = \"Admin,Accountant\")]", undo, StringComparison.Ordinal);
    }

    [Fact]
    public void PermissionSeed_DeclaresSettleAndGrantsItToTheHolders()
    {
        var seed = Code("PermissionSeed.cs");

        Assert.Contains("P(\"cashboxes.settle\"", seed, StringComparison.Ordinal);
        // الموظفُ والدعمُ يردّان عهدتَهما بنفسيهما، والمحاسبُ يملكها مع الإدارة.
        Assert.Contains("\"cashboxes.settle\",", seed, StringComparison.Ordinal);
        Assert.Contains("\"cashboxes.view\", \"cashboxes.manage\", \"cashboxes.settle\"", seed,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Upgrader_EnforcesOneActiveMainAndOneCustodyPerCurrency()
    {
        var upgrader = Code("Data", "DatabaseUpgrader.cs");

        Assert.Contains("UQ_CashBoxes_OneMain", upgrader, StringComparison.Ordinal);
        Assert.Contains("UQ_CashBoxes_CustodianCurrency", upgrader, StringComparison.Ordinal);
        Assert.Contains("ADD COLUMN MainFlag TINYINT", upgrader, StringComparison.Ordinal);
        Assert.Contains("IF(IsMain = 1 AND IsActive = 1, 1, NULL)", upgrader, StringComparison.Ordinal);

        // قرارُ المالك: ACT وحدَه الرئيسيُّ النشطُ، ويُرفَعُ العلمُ عن غيره.
        Assert.Contains("SET IsMain = 0", upgrader, StringComparison.Ordinal);
        Assert.Contains("Code <> 'ACT'", upgrader, StringComparison.Ordinal);
        Assert.Contains("SET IsMain = 1", upgrader, StringComparison.Ordinal);
        Assert.Contains("Code = 'ACT' AND IsActive = 1", upgrader, StringComparison.Ordinal);

        // لكلِّ نشطٍ جيبانِ يبدآنِ فارغين — المديرُ أيضاً لا استثناء.
        Assert.Contains("CONCAT('CUST-', u.Id, '-SYP')", upgrader, StringComparison.Ordinal);
        Assert.Contains("CONCAT('CUST-', u.Id, '-USD')", upgrader, StringComparison.Ordinal);
        Assert.Contains("WHERE u.Status = 'Active' AND b.Id IS NULL", upgrader, StringComparison.Ordinal);
    }

    [Fact]
    public void PaymentWallet_GoesThroughTheSameGateInsteadOfPickingABoxFreely()
    {
        var payment = Code("Services", "PaymentService.cs");
        Assert.Contains("_cashBoxes.EnsureCustody(box, userId, actorIsSupervisor)", payment,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Frontend_ShowsSettleWithoutUndoAndNamesTheActivationCutover()
    {
        var layout = Code("frontend", "src", "components", "Layout.tsx");
        var settlementsLine = layout.Split('\n')
            .Single(l => l.Contains("path: '/settlements'", StringComparison.Ordinal));
        Assert.Contains("cashboxes.settle", settlementsLine, StringComparison.Ordinal);

        var page = Code("frontend", "src", "pages", "Settlements.tsx");
        Assert.Contains("hasPermission('cashboxes.settle')", page, StringComparison.Ordinal);
        Assert.Contains("const canUndo = isAdmin || hasPermission('cashboxes.manage');", page,
            StringComparison.Ordinal);

        var boxes = Code("frontend", "src", "pages", "CashBoxes.tsx");
        Assert.Contains("createdAt?: string;", boxes, StringComparison.Ordinal);
        Assert.Contains("ما قبل التفعيل", boxes, StringComparison.Ordinal);
        Assert.Contains("بلا حامل عهدة", boxes, StringComparison.Ordinal);
    }

    /// <summary>المصدرُ بلا أسطرِ الشرح، كي لا يُشهَدَ على العقدِ بكلامٍ عنهُ لا بكود.</summary>
    [Fact]
    public void TwoStageHandover_IsSupervisorApprovedAndKeepsRequestsQuiet()
    {
        var service = Code("Services", "SettlementService.cs");

        Assert.Contains("public async Task<SettlementDto> RequestHandoverAsync(HandoverRequestDto dto, int? userId, bool actorIsSupervisor = false)",
            service, StringComparison.Ordinal);
        Assert.Contains("public async Task<SettlementDto> ApproveHandoverAsync(int id, ApproveHandoverDto dto, int? userId, bool actorIsSupervisor)",
            service, StringComparison.Ordinal);
        Assert.Contains("public async Task<SettlementDto> RejectHandoverAsync(int id, string reason, int? userId, string username, bool actorIsSupervisor = false)",
            service, StringComparison.Ordinal);
        Assert.Contains("public async Task<CustodyAdvanceResultDto> RecordCustodyAdvanceAsync(CustodyAdvanceDto dto, int? userId, bool actorIsSupervisor)",
            service, StringComparison.Ordinal);

        // الاعتمادُ والرفضُ والسلفةُ لا تُقبل إلا بعلم المشرف الصريح.
        Assert.Contains("if (!actorIsSupervisor)", service, StringComparison.Ordinal);
        Assert.Contains("اعتماد استلام العهدة قرار المحاسب أو الإدارة", service, StringComparison.Ordinal);
        Assert.Contains("رفض طلب تفريغ العهدة قرار المحاسب أو الإدارة", service, StringComparison.Ordinal);
        Assert.Contains("تسجيل السلفة/العهدة الإضافية قرار المحاسب أو الإدارة", service, StringComparison.Ordinal);

        // السندُ يولد معلّقاً بلا حركة، والاعتمادُ يختم المعدودَ والفرقَ ومَن اعتمد.
        Assert.Contains("Status = \"Pending\"", service, StringComparison.Ordinal);
        Assert.Contains("s.CountedAmount = counted;", service, StringComparison.Ordinal);
        Assert.Contains("s.ShortageAmount = shortage;", service, StringComparison.Ordinal);
        Assert.Contains("s.SurplusAmount = surplus;", service, StringComparison.Ordinal);
        Assert.Contains("s.ApprovedByUserId = userId;", service, StringComparison.Ordinal);
        Assert.Contains("_cash.HandoverPairAsync(from.Id, to.Id, counted, s.Id,", service, StringComparison.Ordinal);

        // الجزئيُّ يُخزَنُ لحظةَ الطلبِ ويُنفَّذُ لحظةَ الاعتمادِ، والفرقُ يُقاسُ على المُخرَجِ.
        Assert.Contains("var requested = dto.Amount.HasValue ? Math.Round(dto.Amount.Value, 2) : 0m;",
            service, StringComparison.Ordinal);
        Assert.Contains("Amount = requested,", service, StringComparison.Ordinal);
        Assert.Contains("handoverAmount: s.Amount > 0m ? s.Amount : (decimal?)null", service,
            StringComparison.Ordinal);
        Assert.Contains("var outAmount = result.OutTrx.Amount;", service, StringComparison.Ordinal);
        Assert.Contains("s.BalanceAfter = Math.Round(book - outAmount, 2);", service, StringComparison.Ordinal);
        Assert.Contains("var handed = Math.Round(s.BalanceBefore - s.BalanceAfter, 2);", service,
            StringComparison.Ordinal);
        Assert.Contains("await _cash.ReverseHandoverAsync(from.Id, to.Id, handed, counted,", service,
            StringComparison.Ordinal);

        // عهدةُ الموظف لا تُفرَّغ بتصفيةٍ مباشرةٍ تتجاوز المرحلتين.
        Assert.Contains("تفريغ عهدة الموظف يمرّ بسندٍ من مرحلتين", service, StringComparison.Ordinal);

        // السلفةُ حركةٌ واردةٌ إلى العهدة مقابل حساب ذمم الموظفين.
        Assert.Contains("\"CustodyAdvance\"", service, StringComparison.Ordinal);
        Assert.Contains("a.Code == \"1402\"", service, StringComparison.Ordinal);
    }

    [Fact]
    public void HandoverPair_WritesTheLedgerEntryInsideTheSameAtomicPair()
    {
        var cash = Code("Services", "CashBoxService.cs");

        Assert.Contains("public async Task<(CashBox From, CashBox To, decimal BookAmount, CashBoxTransaction OutTrx, CashBoxTransaction InTrx)> HandoverPairAsync(",
            cash, StringComparison.Ordinal);
        // الافتراضُ «كاذبٌ» لا «صادقٌ»: من نسِيَ Argumentَ الوكالةِ عندَ النداءِ يبقى
        // محصوراً في عهدتِهِ، فلا يُفتَحُ جيبُ زميلٍ بنسيانٍ في سطرٍ.
        Assert.Contains("bool actorIsSupervisor = false, decimal? handoverAmount = null)", cash,
            StringComparison.Ordinal);
        Assert.Contains("var reference = $\"AUTO-STL-{referenceId}\";", cash, StringComparison.Ordinal);
        Assert.Contains("debits[\"1402\"] = Math.Round(bookBase - countedBase, 2);", cash, StringComparison.Ordinal);
        Assert.Contains("credits[\"4202\"] = Math.Round(countedBase - bookBase, 2);", cash, StringComparison.Ordinal);

        // سقفُ الجزئيِّ بعدَ قفلِ الصفِّ: ما قرأَهُ الطالبُ عندَ الطلبِ رقمٌ قد يكونُ عفا عليهِ.
        Assert.Contains("var outAmount = bookAmount;", cash, StringComparison.Ordinal);
        Assert.Contains("if (outAmount > bookAmount)", cash, StringComparison.Ordinal);
        Assert.Contains("أعلى من رصيدِ", cash, StringComparison.Ordinal);

        var handoverAt = cash.IndexOf("public async Task<(CashBox From, CashBox To, decimal BookAmount", StringComparison.Ordinal);
        Assert.True(handoverAt > 0);
        var reverseAt = cash.IndexOf("public async Task ReverseHandoverAsync(", StringComparison.Ordinal);
        Assert.True(reverseAt > handoverAt, "تراجعُ التفريغ يجب أن يلي مسارَ التفريغ في الخدمة.");
        var handover = cash[handoverAt..reverseAt];
        Assert.Contains("PostJournalEntryAsync(", handover, StringComparison.Ordinal);
        Assert.Contains("AddTransactionInternal(from, \"Out\", outAmount", handover, StringComparison.Ordinal);
        Assert.Contains("AddTransactionInternal(to, \"In\", countedAmount", handover, StringComparison.Ordinal);
        Assert.Contains("if (outAmount > countedAmount)", handover, StringComparison.Ordinal);
        Assert.Contains("else if (countedAmount > outAmount)", handover, StringComparison.Ordinal);

        Assert.Contains("var reference = $\"AUTO-STL-REV-{referenceId}\";", cash, StringComparison.Ordinal);
        var undoAt = cash.IndexOf("var reference = $\"AUTO-STL-REV-{referenceId}\";", StringComparison.Ordinal);
        var reverse = cash[undoAt..(undoAt + 4500)];
        Assert.Contains("PostJournalEntryAsync(", reverse, StringComparison.Ordinal);
        Assert.Contains("credits[\"1402\"] = Math.Round(bookBase - countedBase, 2);", reverse, StringComparison.Ordinal);
        Assert.Contains("debits[\"4202\"] = Math.Round(countedBase - bookBase, 2);", reverse, StringComparison.Ordinal);
    }

    [Fact]
    public void HandoverEndpoints_GuardApprovalRejectionAndAdvanceWithTheCode()
    {
        var controller = Code("Controllers", "SettlementsController.cs");

        var requestAt = controller.IndexOf("[HttpPost(\"request\")]", StringComparison.Ordinal);
        Assert.True(requestAt > 0, "لم يُعثر على منفذ طلب التفريغ.");
        var request = controller[requestAt..(requestAt + 600)];
        Assert.Contains("[HasPermission(\"cashboxes.settle\", \"cashboxes.manage\")]", request, StringComparison.Ordinal);
        Assert.Contains("RequestHandoverAsync(dto, CurrentUserId, await MayOverrideCustodyAsync())", request,
            StringComparison.Ordinal);

        // الثلاثةُ أبوابُ في سجلِّ التحويلِ: الرمزُ صارَ الحاكمَ بعدَ 4ب، ومن يحملُهُ
        // هو Admin وAccountant — نفسُ القائمةِ النصيَّةِ التي حُذِفَتْ، لا توسيعَ.
        foreach (var route in new[] { "\"{id}/approve\"", "\"{id}/reject\"", "\"advance\"" })
        {
            var at = controller.IndexOf($"[HttpPost({route})]", StringComparison.Ordinal);
            Assert.True(at > 0, $"لم يُعثر على منفذ {route}.");
            var slice = controller[at..(at + 260)];
            Assert.Contains("[HasPermission(\"settlements.manage\")]", slice, StringComparison.Ordinal);
            Assert.DoesNotContain("[Authorize(Roles", slice, StringComparison.Ordinal);
        }

        Assert.Contains("ApproveHandoverAsync(id, dto, CurrentUserId, await MayOverrideCustodyAsync())", controller, StringComparison.Ordinal);
        Assert.Contains("RejectHandoverAsync(id, dto?.Reason, CurrentUserId, CurrentUserName,", controller, StringComparison.Ordinal);
        Assert.Contains("RecordCustodyAdvanceAsync(dto, CurrentUserId, await MayOverrideCustodyAsync())", controller, StringComparison.Ordinal);

        // الرفضُ يُقرأُ من نفسِ البابِ: السطرُ طالَ فخرجَ إلى سطرٍ ثانٍ، والحاكمُ فيهِ
        // رمزُ العهدةِ لا اسمٌ في عمودِ الدورِ.
        var rejectAt = controller.IndexOf(
            "RejectHandoverAsync(id, dto?.Reason, CurrentUserId, CurrentUserName,", StringComparison.Ordinal);
        Assert.True(rejectAt > 0, "لم يُعثر على منفذِ رفضِ طلبِ التفريغِ.");
        Assert.Contains("await MayOverrideCustodyAsync())", controller[rejectAt..(rejectAt + 220)],
            StringComparison.Ordinal);

        // الطلبُ يحملُ مبلغاً اختيارياً: بلا عمودٍ جديدٍ، وبلا تغييرِ شكلِ العقدِ القديمِ.
        var dtos = Code("DTOs", "SettlementDtos.cs");
        var requestAt2 = dtos.IndexOf("public class HandoverRequestDto", StringComparison.Ordinal);
        Assert.True(requestAt2 > 0, "لم يُعثر على عقدِ طلبِ التفريغ.");
        Assert.Contains("public decimal? Amount { get; set; }", dtos[requestAt2..(requestAt2 + 900)],
            StringComparison.Ordinal);
        Assert.Contains("— المطلوب {s.Amount:N2}", controller, StringComparison.Ordinal);
    }

    [Fact]
    public void Upgrader_AddsHandoverColumnsAdditively()
    {
        var upgrader = Code("Data", "DatabaseUpgrader.cs");

        Assert.Contains("if (TableExists(\"BranchSettlements\"))", upgrader, StringComparison.Ordinal);
        Assert.Contains("if (!ColumnExists(\"BranchSettlements\", \"CountedAmount\"))", upgrader, StringComparison.Ordinal);
        Assert.Contains("ADD COLUMN CountedAmount DECIMAL(18,2) NULL", upgrader, StringComparison.Ordinal);
        Assert.Contains("if (!ColumnExists(\"BranchSettlements\", \"ShortageAmount\"))", upgrader, StringComparison.Ordinal);
        Assert.Contains("ADD COLUMN ShortageAmount DECIMAL(18,2) NOT NULL DEFAULT 0", upgrader, StringComparison.Ordinal);
        Assert.Contains("if (!ColumnExists(\"BranchSettlements\", \"SurplusAmount\"))", upgrader, StringComparison.Ordinal);
        Assert.Contains("ADD COLUMN SurplusAmount DECIMAL(18,2) NOT NULL DEFAULT 0", upgrader, StringComparison.Ordinal);
        Assert.Contains("if (!ColumnExists(\"BranchSettlements\", \"ApprovedByUserId\"))", upgrader, StringComparison.Ordinal);
        Assert.Contains("ADD COLUMN ApprovedByUserId INT NULL", upgrader, StringComparison.Ordinal);
        Assert.Contains("if (!ColumnExists(\"BranchSettlements\", \"ApprovedAt\"))", upgrader, StringComparison.Ordinal);
        Assert.Contains("ADD COLUMN ApprovedAt datetime(6) NULL", upgrader, StringComparison.Ordinal);
    }

    [Fact]
    public void Frontend_ExposesHandoverRequestApprovalRejectionAndAdvance()
    {
        var page = Code("frontend", "src", "pages", "Settlements.tsx");

        Assert.Contains("api.post('/settlements/request'", page, StringComparison.Ordinal);
        Assert.Contains("api.post(`/settlements/${approveRow.id}/approve`", page, StringComparison.Ordinal);
        Assert.Contains("api.post(`/settlements/${rejectRow.id}/reject`", page, StringComparison.Ordinal);
        Assert.Contains("api.post('/settlements/advance'", page, StringComparison.Ordinal);
        Assert.Contains("const canApprove = isAdmin || hasPermission('cashboxes.manage');", page, StringComparison.Ordinal);
        Assert.Contains("سلفة/عهدة إضافية", page, StringComparison.Ordinal);
        Assert.Contains("المبلغ المعدود فعلياً", page, StringComparison.Ordinal);
        Assert.Contains("عجزٌ في العهدة", page, StringComparison.Ordinal);
        Assert.Contains("زيادةٌ في العهدة", page, StringComparison.Ordinal);

        // الجزئيُّ من الشاشةِ إلى الطلبِ: خانةُ المبلغِ، وقياسُ الفرقِ على المُخرَجِ لا على الكتابيِّ.
        Assert.Contains("amount: requestAmountRaw === '' ? null : requestAmount,", page,
            StringComparison.Ordinal);
        Assert.Contains("مبلغ التصفية", page, StringComparison.Ordinal);
        // كلُ مرةٍ يُعادُ فيها ضبطُ نموذجِ الطلبِ يجبُ أن تحملَ حقلَ المبلغِ: حينَ نسيناهُ
        // في فاتِحِ الحوارِ صارَ «undefined»، فأحسَبَت الشاشةُ المبلغَ غيرَ صالحٍ وبقيَ
        // زرُّ الإرسالِ رماديّاً بعدَ أن يختارَ الموظفُ صندوقَهُ.
        var resets = page.Split('\n')
            .Where(l => l.Contains("setRequestForm({ cashBoxId: ''", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(resets);
        Assert.All(resets, l => Assert.Contains("amount: ''", l, StringComparison.Ordinal));
        Assert.Contains("const approveOut = approveRequested > 0 ? Math.min(approveRequested, approveBook) : approveBook;",
            page, StringComparison.Ordinal);
        Assert.Contains("const approveShortage = approveOut > approveCounted ? approveOut - approveCounted : 0;",
            page, StringComparison.Ordinal);
    }

    [Fact]
    public void CustodyVisibility_IsBoundToHolderAndSupervisorsInTheServer()
    {
        var scope = Code("Services", "BranchScopeService.cs");

        Assert.Contains("public static bool IsSupervisorRole(string role) =>", scope, StringComparison.Ordinal);
        Assert.Contains("if (scope.UserId == null) return true;", scope, StringComparison.Ordinal);
        Assert.Contains("if (scope.Unrestricted && IsSupervisorRole(scope.Role)) return null;", scope,
            StringComparison.Ordinal);
        Assert.Contains("return rows.Where(b => SeesAsset(scope, b.BranchId, b.CustodianUserId)).Select(b => b.Id).ToList();",
            scope, StringComparison.Ordinal);

        var cash = Code("Services", "CashBoxService.cs");
        var ensureAt = cash.IndexOf("private async Task EnsureBoxVisibleAsync(int cashBoxId)", StringComparison.Ordinal);
        Assert.True(ensureAt > 0, "لم يُعثر على حارسِ رؤيةِ الصندوق.");
        var ensure = cash[ensureAt..(ensureAt + 620)];
        Assert.Contains("if (scope == null) return;", ensure, StringComparison.Ordinal);
        Assert.DoesNotContain("scope.Unrestricted", ensure, StringComparison.Ordinal);
        Assert.Contains("c.IsActive && c.Currency == cur && c.CustodianUserId == null", cash,
            StringComparison.Ordinal);
        Assert.Contains("c.Code == fallbackCode && c.IsActive && c.CustodianUserId == null", cash,
            StringComparison.Ordinal);

        var settlement = Code("Services", "SettlementService.cs");
        Assert.Contains("private static bool IsSupervisorScope(BranchScope scope) =>", settlement,
            StringComparison.Ordinal);
        Assert.Contains("عهدةُ هذا الموظّف خارج نطاقك — يرى الموظف صندوقه وحده", settlement,
            StringComparison.Ordinal);
        Assert.Contains("BranchScopeService.SeesAsset(scope, b.BranchId, b.CustodianUserId)", settlement,
            StringComparison.Ordinal);

        var payroll = Code("Controllers", "HrPayrollController.cs");
        Assert.Contains("var visible = await _branches.VisibleCashBoxIdsAsync(await _branches.CurrentAsync());",
            payroll, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultCustody_IsWiredInExpenseAndPurchaseAndShowsTheExecutor()
    {
        var expense = Code("Services", "ExpenseService.cs");
        Assert.Contains("public async Task<Expense> Create(CreateExpenseDto dto, int? userId, bool actorIsSupervisor = false)",
            expense, StringComparison.Ordinal);
        Assert.Contains(".Where(c => c.IsActive && c.CustodianUserId == userId.Value)", expense,
            StringComparison.Ordinal);
        Assert.Contains(".OrderByDescending(c => c.Currency == \"SYP\")", expense, StringComparison.Ordinal);
        Assert.Contains("c.Code == DefaultCashBoxCode && c.IsActive && c.CustodianUserId == null", expense,
            StringComparison.Ordinal);
        Assert.Contains("CreatedBy = userId,", expense, StringComparison.Ordinal);

        var purchase = Code("Services", "PurchaseInvoiceService.cs");
        Assert.Contains("preferCustody: true)", purchase, StringComparison.Ordinal);
        Assert.Contains("CreatedBy = userId,", purchase, StringComparison.Ordinal);
        Assert.Contains("row.CreatedByName = names.GetValueOrDefault(row.CreatedBy.Value);", purchase,
            StringComparison.Ordinal);
        Assert.Contains("detail.CreatedByName = await _context.Users.AsNoTracking()", purchase,
            StringComparison.Ordinal);

        var expensesController = Code("Controllers", "ExpensesController.cs");
        Assert.Contains("CreatedByName = e.CreatedBy != null ? creators.GetValueOrDefault(e.CreatedBy.Value) : null,",
            expensesController, StringComparison.Ordinal);
        // أبوابُ المالِ في هذهِ الكنترولراتِ لا تسألُ اسمَ الوظيفةِ: اليدُ التي تملكُ
        // جيبَ غيرِها رمزٌ («cashboxes.custody.override») تسألُهُ الخدمةُ عندَ التنفيذِ،
        // فلو أبقينَا «Admin||Accountant» هنا لانفصلَ «ما يسمحُ بهِ البابُ» عن «ما تسمحُ
        // بهِ اليدُ» — وهوَ أصلُ العيبِ في الجولةِ الرابعةِ.
        foreach (var door in new[]
                 {
                     "ExpensesController.cs", "PurchaseInvoicesController.cs", "FinancialController.cs",
                     "PaymentsController.cs", "SalesInvoicesController.cs", "QuotationsController.cs",
                     "ClientRequestsController.cs", "SubscriptionsController.cs", "ClientsController.cs",
                     "CashBoxesController.cs", "InvoicesController.cs", "HrPayrollController.cs",
                     "SettlementsController.cs"
                 })
        {
            var source = Code("Controllers", door);
            Assert.DoesNotContain("User.IsInRole(\"Accountant\")", source, StringComparison.Ordinal);
            Assert.DoesNotContain("actorIsSupervisor: true", source, StringComparison.Ordinal);
            Assert.Contains("MayOverrideCustodyAsync", source, StringComparison.Ordinal);
        }

        var purchaseDtos = Code("DTOs", "PurchaseInvoiceDtos.cs");
        Assert.Contains("public int? CreatedBy { get; set; }", purchaseDtos, StringComparison.Ordinal);
        Assert.Contains("public string CreatedByName { get; set; }", purchaseDtos, StringComparison.Ordinal);
    }

    [Fact]
    public void Frontend_DefaultsExpensesAndPurchasesToTheActorsCustodyAndNamesTheExecutor()
    {
        var money = Code("frontend", "src", "services", "money.ts");
        Assert.Contains("custodianUserId?: number | null;", money, StringComparison.Ordinal);

        var financial = Code("frontend", "src", "pages", "Financial.tsx");
        Assert.Contains("const { user } = useAuth();", financial, StringComparison.Ordinal);
        Assert.Contains("b.custodianUserId === user.id", financial, StringComparison.Ordinal);
        Assert.Contains("يُخصم من عهدتك الافتراضية ويُسجَّل المنفّذ على السند", financial,
            StringComparison.Ordinal);

        var purchases = Code("frontend", "src", "pages", "PurchaseInvoices.tsx");
        Assert.Contains("const { user } = useAuth();", purchases, StringComparison.Ordinal);
        Assert.Contains("x.custodianUserId === user.id", purchases, StringComparison.Ordinal);
        Assert.Contains("<TableCell>المنفّذ</TableCell>", purchases, StringComparison.Ordinal);
        Assert.Contains("{r.createdByName || '—'}", purchases, StringComparison.Ordinal);
        Assert.Contains("<Typography>المنفّذ: {detail.createdByName || '—'}</Typography>", purchases,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// حاجزُ منعِ العودةِ: الشيفرةُ كلُّها تُسألُ، لا الملفاتُ التي عُرفتْ مرّةً.
    /// «actorIsSupervisor: true» كلمةٌ واحدةٌ تُبطِلُ طوراً كلَّهُ، ومن أضافَ بابَ مالٍ
    /// جديداً وغداً لا يُشهَدُ عليهِ إلا بهذا المسحِ الشاملِ.
    /// </summary>
    [Fact]
    public void NoMoneyPath_HardcodesSupervisionOrAsksTheRoleColumn()
    {
        var offenders = new List<string>();
        foreach (var dir in new[] { "Controllers", "Services" })
        {
            foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), dir), "*.cs"))
            {
                var source = Code(dir, Path.GetFileName(file));
                foreach (var banned in new[]
                         {
                             "actorIsSupervisor: true", "actorIsSupervisor:true",
                             "actorIsSupervisor = true", "User.IsInRole(\"Accountant\")"
                         })
                {
                    if (source.Contains(banned, StringComparison.Ordinal))
                        offenders.Add($"{dir}/{Path.GetFileName(file)} → {banned}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "يدٌ تتجاوزُ العهدةَ باسمِ الوظيفةِ أو بثابتٍ في الشيفرةِ: " + string.Join(" | ", offenders));
    }

    /// <summary>
    /// ثلاثةُ أبوابٍ صريحةٍ، مكتوبةٌ في الكتالوجِ ومنحُها في قالبِ المحاسبِ: تُرى في
    /// شاشةِ الأدوارِ وتُسحَبُ منها، فلا يكونَ تجاوزُ المالِ تفسيراُ لاسمٍ في العمودِ.
    /// </summary>
    [Fact]
    public void MoneyAuthority_DeclaresThreeDoorsAndTheSeedGrantsThemToTheAccountant()
    {
        var authority = Code("Services", "MoneyAuthority.cs");
        Assert.Contains("public const string CustodyOverride = \"cashboxes.custody.override\";", authority,
            StringComparison.Ordinal);
        Assert.Contains("public const string RateOverride = \"cashboxes.rate.override\";", authority,
            StringComparison.Ordinal);
        Assert.Contains("public const string WideScopeWrite = \"cashboxes.scope.wide\";", authority,
            StringComparison.Ordinal);
        // الحسابُ الموقوفُ لا يدَ لهُ: الفراغُ في الحالةِ رفضٌ لا ترخيصٌ.
        Assert.Contains("if (user == null || !StaffAccounts.IsActive(user.Status)) return None;", authority,
            StringComparison.Ordinal);

        var seed = Code("PermissionSeed.cs");
        foreach (var code in new[]
                 { "cashboxes.custody.override", "cashboxes.rate.override", "cashboxes.scope.wide" })
        {
            Assert.Contains($"P(\"{code}\"", seed, StringComparison.Ordinal);
        }

        // القالبُ الذي يملكُ الصناديقَ كلَّها يملكُ الأبوابَ الثلاثةَ — لا قالبٌ آخرُ.
        var accountantAt = seed.IndexOf("[\"Accountant\"] =", StringComparison.Ordinal);
        Assert.True(accountantAt > 0, "لم يُعثر على قالبِ المحاسبِ في البذرةِ.");
        var accountant = seed[accountantAt..(accountantAt + 1_600)];
        Assert.Contains("\"cashboxes.custody.override\"", accountant, StringComparison.Ordinal);
        Assert.Contains("\"cashboxes.rate.override\"", accountant, StringComparison.Ordinal);
        Assert.Contains("\"cashboxes.scope.wide\"", accountant, StringComparison.Ordinal);
    }

    /// <summary>
    /// سعرُ الصرفِ يُقرأُ من دفترِ الأسعارِ، والطلبُ لا يفرضُهُ: الجولةُ الرابعةُ (T6)
    /// قاستْهُ حيّاً — «settlementRate» في الجسمِ كانَ يُقبَلُ كما هو. الموضعُ الذي كانَ
    /// يأخذُ سعرَ العميلِ بلا سؤالٍ صارَ يسألُ «cashboxes.rate.override»، والقبضُ في
    /// المعاملاتِ يمرُّ من «BookedRateAsync» لا من «LatestRateAsync» مباشرةً.
    /// </summary>
    [Fact]
    public void RateIsBookedByTheLedgerAndOnlyTheCodeMovesIt()
    {
        var cash = Code("Services", "CashBoxService.cs");
        Assert.Contains("private async Task<(decimal Rate, bool Overrode)> ResolveRateAsync(", cash,
            StringComparison.Ordinal);
        Assert.Contains("if (await MayQuoteRateAsync(userId)) return (quoted, true);", cash,
            StringComparison.Ordinal);
        Assert.Contains("var booked = await _accounting.LatestRateAsync(cur, moment);", cash,
            StringComparison.Ordinal);
        // السعرُ المرسَلُ مطابقٌ للمسجَّلِ يُقبَلُ كما هو، ومخالفٌ بلا رمزٍ 403، وبلا
        // سعرٍ في الدفترِ 409 لا اختراعٌ من الطلبِ.
        Assert.Contains("if (Math.Round(quoted, 4) == Math.Round(booked, 4)) return (booked, false);", cash,
            StringComparison.Ordinal);
        Assert.Contains("throw Rejection.Forbidden(", cash, StringComparison.Ordinal);
        var noRateAt = cash.IndexOf("if (booked <= 0m)", StringComparison.Ordinal);
        Assert.True(noRateAt > 0, "لم يُعثر على فرعِ الدفترِ الخاليِ من السعرِ في حارسِ التسعيرِ.");
        Assert.Contains("لا سعرَ صرفٍ مسجَّلٌ", cash[noRateAt..(noRateAt + 480)], StringComparison.Ordinal);
        Assert.Contains("throw Rejection.Conflict(", cash[noRateAt..(noRateAt + 480)],
            StringComparison.Ordinal);
        // ومن يحملُ الرمزَ يمرُّ بسعرِهِ حيثُ لا سعرَ في الدفترِ — وإلا كانَ غيابُ سطرٍ
        // في دفترِ الأسعارِ عقوبةً على كلِّ بيعٍ، والرمزُ هو المخرجُ لا العطلُ.
        Assert.Contains("if (quoted > 0m && await MayQuoteRateAsync(userId))",
            cash[noRateAt..(noRateAt + 480)], StringComparison.Ordinal);
        // والتجاوزُ في السعرِ المسجَّلِ لا يُمرُّ إلا بالرمزِ، وإلا كانَ الطلبُ يسمُّ سعرَهُ.
        Assert.Contains("if (await MayQuoteRateAsync(userId)) return (quoted, true);", cash,
            StringComparison.Ordinal);
        // والتجاوزُ المقبولُ يُشهَدُ عليهِ بحركةِ المالِ نفسِها، لا بجملةٍ عامةٍ.
        Assert.Contains("\"SettlementRateOverride\"", cash, StringComparison.Ordinal);
        Assert.Contains("public async Task<decimal> BookedRateAsync(", cash, StringComparison.Ordinal);
        Assert.Contains("MoneyAuthority.RateOverride", cash, StringComparison.Ordinal);

        // وباباُ الفاتورتينِ يسألانِ الدفترَ عبرَ الحارسِ لا الدفترَ مباشرةً: لا سعرَ في
        // الخدمةِ يُقرأُ ثمَّ يُستبدَلُ برقمٍ من الطلبِ.
        foreach (var doc in new[] { "SalesInvoiceService.cs", "PurchaseInvoiceService.cs" })
        {
            var source = Code("Services", doc);
            Assert.Contains("await _cashBoxes.BookedRateAsync(currency, moment,", source,
                StringComparison.Ordinal);
            Assert.Contains("dto.ExchangeRate > 0 ? dto.ExchangeRate : (decimal?)null, userId);", source,
                StringComparison.Ordinal);
            Assert.Contains("await _cashBoxes.BookedRateAsync(settleCurrency, moment,", source,
                StringComparison.Ordinal);
            Assert.DoesNotContain("_accounting.LatestRateAsync(", source, StringComparison.Ordinal);
        }
    }

    /// <summary>بابُ الطلبِ يقرأُ الرمزَ من نفسِ الدالةِ التي تقرأُها الخدمةُ، مرّةً واحدةً.</summary>
    [Fact]
    public void CustodyDoor_AsksTheSameCodeOncePerRequest()
    {
        var door = Code("Helpers", "CustodyDoor.cs");
        Assert.Contains("public static async Task<bool> MayOverrideCustodyAsync(this HttpContext context, int? userId)",
            door, StringComparison.Ordinal);
        Assert.Contains("if (context == null || userId == null) return false;", door, StringComparison.Ordinal);
        Assert.Contains("await MoneyAuthority.HasAsync(db, userId, MoneyAuthority.CustodyOverride)", door,
            StringComparison.Ordinal);
        Assert.Contains("context.Items[ItemKey] = allowed;", door, StringComparison.Ordinal);
        // لا اسمَ وظيفةٍ في البابِ: لا «IsInRole» ولا «Accountant» في الملفِ كلِّهِ.
        Assert.DoesNotContain("IsInRole", door, StringComparison.Ordinal);
        Assert.DoesNotContain("Accountant", door, StringComparison.Ordinal);
    }

    private static int Occurrences(string haystack, string needle)
    {
        var count = 0;
        var at = haystack.IndexOf(needle, StringComparison.Ordinal);
        while (at >= 0)
        {
            count++;
            at = haystack.IndexOf(needle, at + needle.Length, StringComparison.Ordinal);
        }
        return count;
    }

    private static string Code(params string[] parts)
    {
        var text = File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray()));
        return string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new FileNotFoundException("لم يُعثر على جذر المستودع بجانب اختبارات ISPSystem.Tests.");
    }
}
