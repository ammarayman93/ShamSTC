using System;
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
    public void Settlement_GuardsBothEndsAndReservesUndoToSupervisors()
    {
        var service = Code("Services", "SettlementService.cs");

        Assert.Contains("public async Task<SettlementDto> SettleAsync(SettleDto dto, int? userId, bool actorIsSupervisor = false)",
            service, StringComparison.Ordinal);
        // الرفضُ على الطرفين: صندوقُ العهدةِ لا يُفرَّغُ ولا يُملأُ بيدِ غيرِ حامله.
        Assert.Contains("from.CustodianUserId != null && !actorIsSupervisor && from.CustodianUserId != userId",
            service, StringComparison.Ordinal);
        Assert.Contains("to.CustodianUserId != null && !actorIsSupervisor && to.CustodianUserId != userId",
            service, StringComparison.Ordinal);

        // التراجعُ يحرّكُ عكسَ التصفيةِ بصفةِ مشرف، فلا يعودُ بيدِ الموظّفِ مسارٌ يمحو سندَه.
        var undoAt = service.IndexOf("TransferPairAsync(to.Id, from.Id", StringComparison.Ordinal);
        Assert.True(undoAt > 0, "لم يُعثر على تحويلِ التراجعِ في خدمة التصفية.");
        Assert.Contains("actorIsSupervisor: true", service[undoAt..(undoAt + 360)],
            StringComparison.Ordinal);
    }

    [Fact]
    public void SettlementEndpoints_RequireSettlePermissionAndKeepUndoAdminAccountant()
    {
        var controller = Code("Controllers", "SettlementsController.cs");

        Assert.Contains("[HasPermission(\"cashboxes.settle\", \"cashboxes.manage\")]", controller,
            StringComparison.Ordinal);
        Assert.Contains("SettleAsync(dto, CurrentUserId, IsSupervisor)", controller, StringComparison.Ordinal);

        var undoAt = controller.IndexOf("[HttpPost(\"{id}/undo\")]", StringComparison.Ordinal);
        Assert.True(undoAt > 0, "لم يُعثر على منفذِ التراجع.");
        var undo = controller[undoAt..(undoAt + 240)];
        Assert.Contains("[Authorize(Roles = \"Admin,Accountant\")]", undo, StringComparison.Ordinal);
        Assert.DoesNotContain("HasPermission", undo, StringComparison.Ordinal);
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
