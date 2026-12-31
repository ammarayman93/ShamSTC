using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Middleware;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// ذممُ الاشتراكاتِ: سلالٌ تُحسَبُ من الاستحقاقِ لا من حالةِ السطرِ، وليرةٌ واحدةٌ بلا
/// جمعٍ عبرَ عملتَينِ. التلخيصُ خالصٌ (Compose) يُسألُ أولاً بلا قاعدةٍ، ثمَّ يُسألُ على
/// قاعدةٍ رميةٍ حيثُ النطاقُ ملءُ الجلسةِ: بلا حقنِ هويّةٍ يرجعُ النطاقُ مفتوحاً فيخضرُ
/// العزلُ كاذباً.
/// </summary>
public class ReceivablesAgingTests
{
    private static readonly DateTime AsOf = new(2026, 12, 30, 12, 0, 0);

    /// <summary>سطرٌ «تأخَّرَ N يوماً» يجعلُ الاستحقاقَ قبلَ المرجعِ، والسالبُ أجلٌ مقبلٌ.</summary>
    private static ReceivablesService.OpenInvoice Inv(int id, int clientId, decimal total, decimal paid,
        int daysOverdue, bool isPaid = false, string status = "Pending", bool hasClient = true)
    {
        var due = AsOf.AddDays(-daysOverdue);
        return new(id, $"INV-{id:D4}", clientId, $"مشترِكٌ {clientId}", $"c{clientId}", "0900000000",
            due.AddDays(-30), due, status, isPaid, total, paid, hasClient);
    }

    /// <summary>دينٌ بقيَ بعدَ أن مُسِحَت بطاقةُ صاحبِهِ: لا اسمَ ولا هاتفَ، والرقمُ وحدَهُ.</summary>
    private static ReceivablesService.OpenInvoice Ghost(int id, int clientId, decimal total, int daysOverdue) =>
        new(id, $"INV-{id:D4}", clientId, null, null, null,
            AsOf.AddDays(-daysOverdue - 30), AsOf.AddDays(-daysOverdue), "Pending", false, total, 0m, false);

    [Theory]
    [InlineData(-40, ReceivablesService.BucketNotDue)]
    [InlineData(0, ReceivablesService.BucketNotDue)]
    [InlineData(1, ReceivablesService.Bucket1To30)]
    [InlineData(30, ReceivablesService.Bucket1To30)]
    [InlineData(31, ReceivablesService.Bucket31To60)]
    [InlineData(60, ReceivablesService.Bucket31To60)]
    [InlineData(61, ReceivablesService.Bucket61To90)]
    [InlineData(90, ReceivablesService.Bucket61To90)]
    [InlineData(91, ReceivablesService.BucketOver90)]
    public void BucketEdges_IncludeTheirUpperBound_AndTheDueDayItselfIsNotLate(int days, int expected) =>
        Assert.Equal(expected, ReceivablesService.BucketOf(days));

    [Fact]
    public void PartialPayment_NetsTheDebt_AndTheInvoiceStaysInItsDueBasket()
    {
        var aging = ReceivablesService.Compose(new[]
        {
            Inv(1, 7, 300_000m, 100_000m, daysOverdue: 40),
        }, AsOf);

        var row = Assert.Single(aging.Rows);
        Assert.Equal(7, row.ClientId);
        var line = Assert.Single(row.Invoices);
        Assert.Equal(200_000m, line.Outstanding);
        Assert.Equal(40, line.DaysOverdue);
        Assert.Equal(ReceivablesService.Bucket31To60, line.Bucket);
        Assert.Equal(200_000m, row.D31To60);
        Assert.Equal(200_000m, aging.D31To60);
        Assert.Equal(200_000m, aging.Total);
    }

    [Fact]
    public void SettledAndVoidDocuments_NeverBecomeDebt()
    {
        var aging = ReceivablesService.Compose(new[]
        {
            Inv(1, 7, 300_000m, 0m, daysOverdue: 10, isPaid: true),
            Inv(2, 7, 250_000m, 0m, daysOverdue: 10, status: "Cancelled"),
            Inv(3, 7, 250_000m, 0m, daysOverdue: 10, status: "Draft"),
            Inv(4, 7, 120_000m, 120_000m, daysOverdue: 10),
        }, AsOf);

        Assert.Empty(aging.Rows);
        Assert.Equal(0m, aging.Total);
        Assert.Equal(0, aging.InvoiceCount);
        Assert.Equal(0, aging.HomelessInvoices);
        Assert.Equal(0m, aging.HomelessAmount);
        // الرابعةُ قُبِضَت كلُّها ولم تُعلَّمْ مدفوعةً: تُعلَنُ ولا تُختزَلُ إلى صفرٍ صامتٍ.
        Assert.Equal(1, aging.CoveredButUnmarked);
        Assert.Equal(120_000m, aging.CoveredButUnmarkedAmount);
    }

    /// <summary>
    /// «قُبِضَ لها كاملُها» قولٌ عن مالٍ دخلَ، لا عن رصيدٍ انطبقَ: فاتورةٌ صفريةُ القيمةِ
    /// لا قبضَ خلفَها، فعدُّها في هذا البابِ يُقرِئُ الموظفَ فواتيرَ وأموالاً لم تقعْ،
    /// ويُدخِلُ في «المبلغِ» قيمةَ سطرٍ لا يساوي شيئاً.
    /// </summary>
    [Fact]
    public void NothingCollected_IsNeverReportedAsCoveredByACollection()
    {
        var aging = ReceivablesService.Compose(new[]
        {
            Inv(1, 7, 0m, 0m, daysOverdue: 10),
            Inv(2, 8, 150_000m, 150_000m, daysOverdue: 10),
        }, AsOf);

        Assert.Empty(aging.Rows);
        Assert.Equal(0m, aging.Total);
        Assert.Equal(1, aging.CoveredButUnmarked);
        Assert.Equal(150_000m, aging.CoveredButUnmarkedAmount);
    }

    /// <summary>
    /// البطاقةُ ذاهبةٌ والدينُ باقٍ: السطرُ يبقى في المجموعِ (لا يطيرُ مالٌ لأنَّ الاسمَ
    /// مُحِيَ) وتُعلَنُ فجوتُهُ بعددِهِ وقيمتِهِ، لأنَّ «عشرونَ فاتورةً بلا صاحبٍ» رقمٌ
    /// مختلفٌ كلَّ الاختلافِ عن «عشرونَ ألفَ ليرةٍ» حين يقرِّرُ الموظفُ مَن يُتابَعُ.
    /// </summary>
    [Fact]
    public void OwnerlessDebt_StaysInsideTheTotal_AndIsNamedByCountAndAmount()
    {
        var aging = ReceivablesService.Compose(new[]
        {
            Inv(1, 7, 300_000m, 0m, daysOverdue: 10),
            Ghost(2, 91, 90_000m, daysOverdue: 20),
            Ghost(3, 92, 40_000m, daysOverdue: 70),
        }, AsOf);

        Assert.Equal(430_000m, aging.Total);
        Assert.Equal(3, aging.InvoiceCount);
        Assert.Equal(2, aging.HomelessInvoices);
        Assert.Equal(130_000m, aging.HomelessAmount);
        Assert.Equal(aging.Rows.Sum(r => r.Total), aging.Total);

        // والفرزُ للشاشةِ: صفٌّ بلا بطاقةٍ لا يُرسَلُ الرابطُ إلى صفحةِ مشتركٍ لا وجودَ لها.
        Assert.False(aging.Rows.Single(r => r.ClientId == 91).HasClient);
        Assert.True(aging.Rows.Single(r => r.ClientId == 7).HasClient);
    }

    /// <summary>
    /// الفجوةُ تُقاسُ على ما في الجوابِ لا على ما في الجدولِ: حين ضيَّقَ البحثُ السطورَ
    /// ضاقتْ معهُ، فإعلانُ «بلا صاحبٍ» عن سطرٍ لا يراهُ الباحثُ رقمٌ من شاشةٍ أُخرى.
    /// </summary>
    [Fact]
    public void OwnerlessGap_NarrowsWithTheRowsItDescribes()
    {
        var whole = ReceivablesService.Compose(new[]
        {
            Inv(1, 7, 300_000m, 0m, daysOverdue: 10),
            Ghost(2, 91, 90_000m, daysOverdue: 20),
        }, AsOf);
        var searched = ReceivablesService.Compose(new[]
        {
            Inv(1, 7, 300_000m, 0m, daysOverdue: 10),
        }, AsOf);

        Assert.Equal(1, whole.HomelessInvoices);
        Assert.Equal(90_000m, whole.HomelessAmount);

        Assert.Equal(0, searched.HomelessInvoices);
        Assert.Equal(0m, searched.HomelessAmount);
        Assert.Equal(300_000m, searched.Total);
    }

    /// <summary>
    /// التلخيصُ لا يجمَعُ ليرةً من سطرٍ لا دينَ فيهِ: فاتورةٌ صفريةُ القيمةِ تخرجُ من
    /// الصفوفِ ومن الفجواتِ معاً، فـ«لا مطالبةَ» و«لا شيئاً» جوابانِ لا يُخلَطُ بينهما.
    /// </summary>
    [Fact]
    public void ZeroValueDocument_IsNeitherDebtNorGap()
    {
        var aging = ReceivablesService.Compose(new[]
        {
            Inv(1, 7, 0m, 0m, daysOverdue: 10),
            Ghost(2, 91, 0m, daysOverdue: 10),
        }, AsOf);

        Assert.Empty(aging.Rows);
        Assert.Equal(0m, aging.Total);
        Assert.Equal(0, aging.InvoiceCount);
        Assert.Equal(0, aging.HomelessInvoices);
        Assert.Equal(0m, aging.HomelessAmount);
        Assert.Equal(0, aging.CoveredButUnmarked);
    }

    [Fact]
    public void AgingNamesLira_AndEveryBasketAddsUpToTheTotal()
    {
        var aging = ReceivablesService.Compose(new[]
        {
            Inv(1, 1, 100_000m, 0m, daysOverdue: -12),
            Inv(2, 1, 200_000m, 50_000m, daysOverdue: 12),
            Inv(3, 2, 90_000m, 0m, daysOverdue: 45),
            Inv(4, 2, 70_000m, 0m, daysOverdue: 70),
            Inv(5, 2, 40_000m, 0m, daysOverdue: 400),
        }, AsOf);

        Assert.Equal(InvoiceCurrency.Base, aging.Currency);
        Assert.Equal(2, aging.ClientCount);
        Assert.Equal(5, aging.InvoiceCount);
        Assert.Equal(100_000m, aging.NotDue);
        Assert.Equal(150_000m, aging.D1To30);
        Assert.Equal(90_000m, aging.D31To60);
        Assert.Equal(70_000m, aging.D61To90);
        Assert.Equal(40_000m, aging.Over90);
        Assert.Equal(450_000m, aging.Total);
        Assert.Equal(aging.Rows.Sum(r => r.Total), aging.Total);
        Assert.Equal("subscriptions", aging.Scope);
    }

    [Fact]
    public void RowsAreOrderedByDebtDescending_WhenTheScreenHasNoSorterYet()
    {
        var aging = ReceivablesService.Compose(new[]
        {
            Inv(1, 1, 100_000m, 0m, daysOverdue: 12),
            Inv(2, 2, 900_000m, 0m, daysOverdue: 12),
            Inv(3, 3, 300_000m, 0m, daysOverdue: 12),
        }, AsOf);

        Assert.Equal(new[] { 2, 3, 1 }, aging.Rows.Select(r => r.ClientId).ToArray());
    }

    [MySqlFact]
    public async Task CancelledCollection_LeavesTheDebtWhole_AndCompletedOneNetsIt()
    {
        await using var plate = await AgingPlate.CreateAsync();

        plate.ActAs(plate.OwnerId, "Admin");
        await using (var context = plate.CreateContext())
        {
            var aging = await plate.CreateReceivables(context).AgingAsync();

            // فاتورةُ حمصَ: 300 ألفٍ عليها قبضانِ — ملغىً لا ينزِلُ، ومُكمِلٌ 100 ألفٍ ينزِلُ.
            var homs = Assert.Single(aging.Rows, r => r.ClientId == plate.HomsClientId);
            Assert.Equal(200_000m, homs.Total);
            Assert.Equal(200_000m, homs.D31To60);
            Assert.Equal(40, homs.OldestDaysOverdue);

            // بطاقةُ طرطوسَ مستقبلةُ الأجلِ، والسطرُ الملغى لا يُنزِلُ دينَها: بقيَ كاملاً.
            var tartus = Assert.Single(aging.Rows, r => r.ClientId == plate.TartusClientId);
            Assert.Equal(250_000m, tartus.Total);
            Assert.Equal(250_000m, tartus.NotDue);
            Assert.Equal(0, tartus.OldestDaysOverdue);

            Assert.Equal(450_000m, aging.Total);
            Assert.Equal(InvoiceCurrency.Base, aging.Currency);
        }
    }

    [MySqlFact]
    public async Task RestrictedStaff_SeesHisBranchDebt_WhileOwnerSeesEveryBranch()
    {
        await using var plate = await AgingPlate.CreateAsync();

        plate.ActAs(plate.HomsStaffId, "Employee");
        await using (var context = plate.CreateContext())
        {
            var mine = await plate.CreateReceivables(context).AgingAsync();

            // لا دينَ لطرفٍ آخرَ في الشاشةِ، ولا رقمٌ في الخلاصةِ يوازيه سطرٌ لا يرى صاحبُهُ
            // صاحبَهُ: المجموعُ من الصفوفِ المعروضةِ لا من الجدولِ كلِّهِ.
            var row = Assert.Single(mine.Rows);
            Assert.Equal(plate.HomsClientId, row.ClientId);
            Assert.Equal(200_000m, mine.Total);
            Assert.Equal(0m, mine.NotDue);
        }

        await using (var context = plate.CreateContext())
        {
            plate.ActAs(plate.OwnerId, "Admin");
            var all = await plate.CreateReceivables(context).AgingAsync();
            Assert.Equal(2, all.ClientCount);
            Assert.Equal(450_000m, all.Total);
        }
    }

    /// <summary>
    /// «مركزُ كذا» في بوابةِ الذممِ تضييقٌ لا أمرُ توسيعٍ: المُقيَّدُ بحمصَ لو طلبَ طرطوسَ
    /// يُجابُ بالحاجزِ لا بقائمةٍ فارغةٍ (الفراغُ يوهمُ القارئَ بأنَّ لا ذممَ هناك).
    /// والفاتورةُ التي لا مُفعِّلَ لها كانت تدخلُ من هذا البابِ وحدَهُ، لأنَّ محورَ
    /// الشخصِ يُبقي «ما لا صاحبَ لهُ» — فلا يكفي إثباتُ الدينِ المُسنَدِ، بل السطرُ
    /// اليتيمُ نفسُهُ يجبُ أن يبقى خلفَ القفلِ.
    /// </summary>
    [MySqlFact]
    public async Task ForeignBranchFilter_IsRefused_AndTheOwnerlessRowStaysHidden()
    {
        await using var plate = await AgingPlate.CreateAsync();
        var (ghostClient, _) = await plate.AddDebtAsync("c-ghost", "مشترِكٌ بلا مُفعِّلٍ",
            plate.TartusBranchId, 175_000m, daysLate: 40, createdByUserId: null);

        // الضابطُ لا الفرضيُّ: من يملكُ كلَّ مركزٍ يقرَأُ هذا الدينَ عبرَ المعطى نفسِهِ،
        // فالفاتورةُ في الجدولِ حقّاً والممرُّ مفتوحٌ لولا الحاجزُ.
        plate.ActAs(plate.OwnerId, "Admin");
        await using (var context = plate.CreateContext())
        {
            var owner = await plate.CreateReceivables(context).AgingAsync(branchId: plate.TartusBranchId);
            Assert.Contains(ghostClient, owner.Rows.Select(r => r.ClientId).ToArray());
            Assert.Equal(425_000m, owner.Total);
        }

        plate.ActAs(plate.HomsStaffId, "Employee");
        await using (var context = plate.CreateContext())
        {
            var service = plate.CreateReceivables(context);

            var refusal = await Assert.ThrowsAsync<BranchScopeException>(
                () => service.AgingAsync(branchId: plate.TartusBranchId));
            Assert.Contains("خارج مراكزك", refusal.Message, StringComparison.Ordinal);

            // وبلا معطى يحترمُ نطاقَ الجلسةِ: لا سطرٌ ولا ليرةٌ من المركزِ الآخرِ.
            var mine = await service.AgingAsync();
            Assert.Equal(200_000m, mine.Total);
            Assert.DoesNotContain(ghostClient, mine.Rows.Select(r => r.ClientId).ToArray());
        }
    }

    /// <summary>
    /// الحاجزُ في الخدمةِ يرمي، والمنفذُ هو ما تراهُ الشاشةُ: الرفضُ 403ٌ بلا جسدٍ
    /// ماليٍّ. لو خرجَ الردُّ 200َ بجسمٍ نصفِهِ أرقامٌ لانقلبَ الحجبُ قناةَ قراءةٍ.
    /// </summary>
    [MySqlFact]
    public async Task ForeignBranchFilter_AtTheDoor_AnswersForbiddenWithNoNumberInItsBody()
    {
        await using var plate = await AgingPlate.CreateAsync();
        await plate.AddDebtAsync("c-ghost", "مشترِكٌ بلا مُفعِّلٍ", plate.TartusBranchId,
            175_000m, daysLate: 40, createdByUserId: null);
        await plate.AddDebtAsync("c-tartus-2", "مشترِكُ طرطوسَ الآخرُ", plate.TartusBranchId,
            90_000m, daysLate: 10, createdByUserId: plate.TartusStaffId);

        plate.ActAs(plate.HomsStaffId, "Employee");
        await using var context = plate.CreateContext();
        var door = new ReceivablesController(plate.CreateReceivables(context));

        var (status, body) = await Refusal(() => door.Aging(branchId: plate.TartusBranchId));

        Assert.Equal(403, status);

        // النصُّ العربيُّ يخرجُ على السلكِ هروباً إلى رموزٍ فيها خاناتٌ عشريةٌ، فالبحثُ
        // على الجسمِ الخامِ يُخضِرُ الحارسَ على حرفٍ لا يراهُ أحدٌ — تُفرَكُ JSON أولاً.
        var json = JsonDocument.Parse(body).RootElement;
        Assert.False(json.GetProperty("success").GetBoolean());
        var words = string.Join("|", json.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.String)
            .Select(p => p.Value.GetString()));

        Assert.Contains("خارج مراكزك", words, StringComparison.Ordinal);
        // ولا رقمَ دينٍ في أيِّ حقلٍ نصِّيٍّ: لا 175ُ ألفٍ ولا 200ُ ألفٍ ولا أيُّ خانةٍ.
        Assert.False(words.Any(c => c >= '0' && c <= '9'), $"جسمُ الرفضِ سرَّبَ رقماً: {words}");
    }

    /// <summary>
    /// المركزُ المصرَّحُ لهُ يقرَأُ ما تقرَأُهُ الشاشةُ بلا فلترٍ: لا فرقَ في سطرٍ ولا
    /// في ليرةٍ، فالحاجزُ لا يقطعُ الطريقَ على صاحبِهِ وهو طريقُهُ.
    /// </summary>
    [MySqlFact]
    public async Task AllowedBranchFilter_EqualsTheDefaultScopeRead()
    {
        await using var plate = await AgingPlate.CreateAsync();

        plate.ActAs(plate.HomsStaffId, "Employee");
        await using (var context = plate.CreateContext())
        {
            var service = plate.CreateReceivables(context);
            var named = await service.AgingAsync(branchId: plate.HomsBranchId);
            var defaulted = await service.AgingAsync();

            var row = Assert.Single(named.Rows);
            Assert.Equal(plate.HomsClientId, row.ClientId);
            Assert.Equal(200_000m, named.Total);
            Assert.False(named.Truncated);

            Assert.Equal(defaulted.Total, named.Total);
            Assert.Equal(defaulted.Rows.Select(r => r.ClientId).ToArray(),
                named.Rows.Select(r => r.ClientId).ToArray());
        }

        // والمرآةُ: موظفُ طرطوسَ لا يدخلُ حمصَ، فالقفلُ على الاثنينِ لا على طرفٍ واحدٍ.
        await using (var context = plate.CreateContext())
        {
            plate.ActAs(plate.TartusStaffId, "Employee");
            await Assert.ThrowsAsync<BranchScopeException>(() =>
                plate.CreateReceivables(context).AgingAsync(branchId: plate.HomsBranchId));
        }
    }

    /// <summary>
    /// «بلا مركز» خيارُ شاشةِ المالكِ لا مفتاحُ المُقيَّدِ: السندُ الذي لا مالكَ لهُ يتبعُ
    /// مُسجِّلَهُ، والمُقيَّدُ يُجابُ بالرفضِ لا بصفحةٍ فارغةٍ تروي «لا وجودَ» كذباً.
    /// </summary>
    [MySqlFact]
    public async Task HomelessBranchFilter_IsForTheOwnerOnly()
    {
        await using var plate = await AgingPlate.CreateAsync();
        var (orphanClient, _) = await plate.AddDebtAsync("c-orphan", "مشترِكٌ بلا مركزٍ",
            branchId: null, 60_000m, daysLate: 5, createdByUserId: plate.OwnerId);

        plate.ActAs(plate.OwnerId, "Admin");
        await using (var context = plate.CreateContext())
        {
            var uncentered = await plate.CreateReceivables(context).AgingAsync(branchId: 0);
            var row = Assert.Single(uncentered.Rows);
            Assert.Equal(orphanClient, row.ClientId);
            Assert.Equal(60_000m, uncentered.Total);
        }

        await using (var context = plate.CreateContext())
        {
            plate.ActAs(plate.HomsStaffId, "Employee");
            await Assert.ThrowsAsync<BranchScopeException>(() =>
                plate.CreateReceivables(context).AgingAsync(branchId: 0));
        }
    }

    /// <summary>
    /// محورانِ لا يفتحُ أحدُهما الآخرَ: «invoices.view.all» تُوسّعُ اليدَ على مَن فعَّلَ
    /// داخلَ مركزِهِ، فلا يجوزُ أن تُوسّعَ المركزَ — لأنَّ الاتساعَ منحَةٌ في عرضِ الكتابةِ
    /// لا في طولِ الجغرافيا. والدليلُ أنَّ السطرَ كان سيلجُ لو اتّسعَ المركزُ: نفسُ
    /// المعطى بيدِ المالكِ يُرجِعُهُ.
    /// </summary>
    [MySqlFact]
    public async Task ViewAllGrant_WidensTheActorAxis_KeepsTheBranchAxisShut()
    {
        await using var plate = await AgingPlate.CreateAsync();
        var (foreignClient, _) = await plate.AddDebtAsync("c-tartus-2", "مشترِكُ طرطوسَ الآخرُ",
            plate.TartusBranchId, 175_000m, daysLate: 40, createdByUserId: plate.TartusStaffId);

        plate.ActAs(plate.OwnerId, "Admin");
        await using (var context = plate.CreateContext())
        {
            await plate.CreatePermissions(context).SetUserPermissionsAsync(plate.HomsStaffId,
                new[] { new UserPermissionItem { Code = "invoices.view.all", IsGranted = true } });
        }

        plate.ActAs(plate.HomsStaffId, "Employee");
        await using (var context = plate.CreateContext())
        {
            var service = plate.CreateReceivables(context);

            await Assert.ThrowsAsync<BranchScopeException>(() =>
                service.AgingAsync(branchId: plate.TartusBranchId));

            var mine = await service.AgingAsync();
            Assert.Equal(200_000m, mine.Total);
            Assert.DoesNotContain(foreignClient, mine.Rows.Select(r => r.ClientId).ToArray());
        }

        await using (var context = plate.CreateContext())
        {
            plate.ActAs(plate.OwnerId, "Admin");
            var tartus = await plate.CreateReceivables(context).AgingAsync(branchId: plate.TartusBranchId);
            Assert.Contains(foreignClient, tartus.Rows.Select(r => r.ClientId).ToArray());
            Assert.Equal(425_000m, tartus.Total);
        }
    }

    /// <summary>
    /// قبضٌ لم يكتملْ ليسَ مالاً نزلَ: السطرُ بحالةٍ غيرِ «Completed» — مرتجعٌ أو معلَّقٌ أو
    /// ما يستجدُّ — لا ينزِلُ عن الذممِ شيئاً. القائمةُ السوداءُ («ليسَ Cancelled») تُمرِّرُ كلَّ
    /// حالةٍ جديدةٍ لا يعرفُها كاتبُها، فينقصُ الدَّينُ قبضٌ لم يثبتْ وتُغلَقُ مطالبةٌ سليمةٌ
    /// بلا سببٍ. والشاهدُ في نفسِ الصفيحةِ سطرٌ بـ«Completed» ينزِلُ، فالقابليةُ حيّةٌ لا معطَّلةٌ.
    /// </summary>
    [MySqlFact]
    public async Task PaymentNotCompleted_LeavesTheDebtWhole_CompletedOneNetsIt()
    {
        await using var plate = await AgingPlate.CreateAsync();
        await plate.AddDebtAsync("c-refunded", "مشترِكٌ رُجِعَ لهُ قبضٌ", plate.HomsBranchId,
            400_000m, daysLate: 5, createdByUserId: null, collected: 250_000m, paymentStatus: "Refunded");
        await plate.AddDebtAsync("c-collected", "مشترِكٌ قُبِضَ منهُ", plate.HomsBranchId,
            400_000m, daysLate: 5, createdByUserId: null, collected: 250_000m);

        plate.ActAs(plate.OwnerId, "Admin");
        await using var context = plate.CreateContext();
        var aging = await plate.CreateReceivables(context).AgingAsync();

        var refunded = Assert.Single(aging.Rows, r => r.Username == "c-refunded");
        Assert.Equal(400_000m, refunded.Total);
        Assert.Equal(400_000m, refunded.D1To30);

        // الشاهدُ: نفسُ الرقمِ بحالةٍ مُكمِلةٍ ينزِلُ، فالحارسُ على الحالةِ لا على المجموعِ.
        var collected = Assert.Single(aging.Rows, r => r.Username == "c-collected");
        Assert.Equal(150_000m, collected.Total);
        Assert.Equal(150_000m, collected.D1To30);
    }

    /// <summary>
    /// بطاقةٌ مُحِيَت ودينُها باقٍ: السطرُ يبقى في المجموعِ وتُعلَنُ فجوتُهُ بقيمتِهِ لا
    /// بعددِهِ وحدَهُ، والعدُّ يُقاسُ على ما في الجوابِ — فباحثٍ عن اسمٍ لا يجبُ أن يُخبَرَ
    /// بفجوةٍ عن سطرٍ ليسَ في شاشَتِهِ. والمُقيَّدُ لا يرى السطرَ ولا رقمَهُ: الحذفُ لا
    /// يفتحُ بابَ القراءةِ الخلفيَّ.
    /// </summary>
    [MySqlFact]
    public async Task OwnerlessInvoice_StaysInTheSum_AndItsGapTracksTheSearch()
    {
        await using var plate = await AgingPlate.CreateAsync();
        var (cardlessClient, _) = await plate.AddDebtAsync("c-erased", "مشترِكٌ تُمحى بطاقتُهُ",
            plate.HomsBranchId, 120_000m, daysLate: 15, createdByUserId: null);
        await plate.OrphanClientAsync(cardlessClient);

        // الفصلُ قبلَ الحكمِ: السطرُ باقٍ في جدولِ الفواتيرِ، فأيُّ عمًى في الذممِ عمىُ
        // سؤالٍ لا محوُ مالٍ. بلا هذا الفصلِ يبقى «الفاتورةُ حُذِفَتْ معَ صاحبِها»
        // تفسيراً مُمكنًا للفشلِ، ولا يُغلَقُ البابُ الذي يفتحُهُ الحذفُ المتدرِّجُ.
        await using (var probe = plate.CreateContext())
            Assert.Equal(1, await probe.Invoices.CountAsync(i => i.ClientId == cardlessClient));

        plate.ActAs(plate.OwnerId, "Admin");
        await using (var context = plate.CreateContext())
        {
            var service = plate.CreateReceivables(context);

            var whole = await service.AgingAsync();
            Assert.Equal(570_000m, whole.Total);
            Assert.Equal(1, whole.HomelessInvoices);
            Assert.Equal(120_000m, whole.HomelessAmount);
            Assert.False(Assert.Single(whole.Rows, r => r.ClientId == cardlessClient).HasClient);

            // البحثُ عن اسمٍ لا يُرجِعُ السطرَ اليتيمَ، فلا يُعلَنُ معهُ.
            var searched = await service.AgingAsync(search: "مشترِكُ حمص");
            var row = Assert.Single(searched.Rows);
            Assert.Equal(plate.HomsClientId, row.ClientId);
            Assert.Equal(200_000m, searched.Total);
            Assert.Equal(0, searched.HomelessInvoices);
            Assert.Equal(0m, searched.HomelessAmount);
        }

        await using (var context = plate.CreateContext())
        {
            plate.ActAs(plate.HomsStaffId, "Employee");
            var mine = await plate.CreateReceivables(context).AgingAsync();
            Assert.DoesNotContain(cardlessClient, mine.Rows.Select(r => r.ClientId).ToArray());
            Assert.Equal(0, mine.HomelessInvoices);
            Assert.Equal(200_000m, mine.Total);
        }
    }

    /// <summary>
    /// السقفُ ما استعملَهُ الخادمُ لا ما توهَّمَتْهُ الشاشةُ: «top=0» كان يُبطِلُ القطعَ كلَّهُ
    /// فتُخبِرُ الشاشةُ عن مقتطعةٍ وهي كاملةٌ، و«top» الكبيرُ يفتحُ الردَّ بلا حدٍّ. الرقمُ
    /// المستعملُ يخرجُ في «Limit»، والإجمالياتُ تبقى قبلَ القطعِ لأنَّها جوابٌ عن الذممِ لا عنِ
    /// المعروضِ.
    /// </summary>
    [MySqlFact]
    public async Task RowCeiling_IsEchoed_NotAssumedByTheScreen()
    {
        await using var plate = await AgingPlate.CreateAsync();

        plate.ActAs(plate.OwnerId, "Admin");
        await using var context = plate.CreateContext();
        var service = plate.CreateReceivables(context);

        var one = await service.AgingAsync(top: 1);
        Assert.Single(one.Rows);
        Assert.True(one.Truncated);
        Assert.Equal(1, one.Limit);
        // والمجموعُ لكلِّ الذممِ لا لسطرٍ واحدٍ: القطعُ عرضٌ لا إعادةُ حسابٍ.
        Assert.Equal(450_000m, one.Total);
        Assert.Equal(2, one.ClientCount);

        var unbounded = await service.AgingAsync(top: 0);
        Assert.Equal(ReceivablesService.DefaultTop, unbounded.Limit);
        Assert.False(unbounded.Truncated);

        var greedy = await service.AgingAsync(top: 999_999);
        Assert.Equal(ReceivablesService.MaxTop, greedy.Limit);
        Assert.False(greedy.Truncated);

        // والشكلُ السليمُ عندَ الحافَّةِ يمرُّ: البابُ لا يُغلِقُ على من طلبَ أقصى ما يُسمحُ به.
        var door = new ReceivablesController(service);
        var ok = Assert.IsType<OkObjectResult>(await door.Aging(
            bucket: ReceivablesService.Bucket31To60, top: ReceivablesService.MaxTop));
        var envelope = Assert.IsType<ApiResponse<ReceivablesAging>>(ok.Value);
        Assert.True(envelope.Success);
        Assert.Equal(200_000m, envelope.Data.Total);
        Assert.Equal(ReceivablesService.MaxTop, envelope.Data.Limit);
    }

    /// <summary>
    /// سؤالٌ برقمٍ لا سُلَّةَ لهُ خطأُ مُدخَلٍ لا عطلُ سيرفرٍ: يُرَدُّ عندَ البابِ برمزٍ يقولُ
    /// المدى، لا يسقطُ في 500ٍ يعيدُ الموظفُ معهُ الطلبَ الفاسدَ، ولا يُجابُ بقائمةٍ كاملةٍ
    /// تظنُّ أنَّ السائلَ أرادَ كلَّ السلالِ. والأرقامُ الصحيحةُ عندَ الحوافِ لا تُرَدُّ.
    /// </summary>
    [Fact]
    public async Task BasketNumberAndSizeOutsideTheirRanges_AnswerBadRequest()
    {
        var door = new ReceivablesController(null!);

        foreach (var bucket in new[] { ReceivablesService.BucketCount, -1, 99 })
        {
            var refused = Assert.IsType<BadRequestObjectResult>(await door.Aging(bucket: bucket));
            var body = Assert.IsType<ApiResponse<string>>(refused.Value);
            Assert.False(body.Success);
            Assert.Contains("رقمُ السُّلَّةِ", body.Message, StringComparison.Ordinal);
            // والرسالةُ تسمِّي المدىَ، فـ«خطأٌ في المُدخَلِ» وحدهُ لا يُصلِحُ شيئاً.
            Assert.Contains($"{ReceivablesService.BucketNotDue} و{ReceivablesService.BucketCount - 1}",
                body.Message, StringComparison.Ordinal);
        }

        foreach (var top in new[] { 0, -5, ReceivablesService.MaxTop + 1 })
        {
            var refused = Assert.IsType<BadRequestObjectResult>(await door.Aging(top: top));
            var body = Assert.IsType<ApiResponse<string>>(refused.Value);
            Assert.Contains("حجمُ القائمةِ", body.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>البابُ الحقيقيُّ داخلَ الحارسِ: ما تخرجُ به الشاشةُ لا ما ترميهِ الخدمةُ.</summary>
    private static async Task<(int Status, string Body)> Refusal(Func<Task> door)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWebHostEnvironment>(new Production());
        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        context.Response.Body = new MemoryStream();

        await new ExceptionMiddleware(_ => door(), NullLogger<ExceptionMiddleware>.Instance)
            .InvokeAsync(context);

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    /// <summary>البيئةُ التي يُغلِقُ فيها الحارسُ التفصيلَ: لا تشخيصَ على السلكِ للإنتاجِ.</summary>
    private sealed class Production : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "ISPSystem";
        public string EnvironmentName { get; set; } = "Production";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = null!;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>
    /// التضييقُ سُؤالُ عرضٍ، لا إعادةُ قراءةٍ لأرقامٍ قديمةٍ: ما يُعرَضُ يساوي ما يُجمَعُ،
    /// وسُلَّةٌ لم يبقَ فيها سطرٌ لا يُقرَأُ فيها دينٌ.
    /// </summary>
    [MySqlFact]
    public async Task BucketFilter_KeepsRowsAndTheirTotalsConsistent()
    {
        await using var plate = await AgingPlate.CreateAsync();

        plate.ActAs(plate.OwnerId, "Admin");
        await using var context = plate.CreateContext();
        var service = plate.CreateReceivables(context);

        var whole = await service.AgingAsync();
        Assert.Equal(2, whole.ClientCount);
        Assert.Equal(450_000m, whole.Total);
        Assert.Equal(250_000m, whole.NotDue);
        Assert.Equal(200_000m, whole.D31To60);

        var aging = await service.AgingAsync(bucket: ReceivablesService.BucketNotDue);

        var row = Assert.Single(aging.Rows);
        Assert.Equal(250_000m, row.Total);
        Assert.Equal(250_000m, row.NotDue);
        Assert.Equal(0m, row.D31To60);
        Assert.Equal(0, row.OldestDaysOverdue);
        Assert.Equal(250_000m, aging.Total);
        Assert.Equal(0m, aging.D31To60);
        Assert.Equal(1, aging.InvoiceCount);
        Assert.Equal(aging.Rows.Sum(r => r.Total), aging.Total);

        // السُلَّةُ الأُخرى تُخرِجُ صاحبَ السطرِ المستقبِلِ لا الشاشةَ كلَّها: بقيَ متأخِّرٌ واحدٌ.
        var late = await service.AgingAsync(bucket: ReceivablesService.Bucket31To60);
        var lateRow = Assert.Single(late.Rows);
        Assert.Equal(plate.HomsClientId, lateRow.ClientId);
        Assert.Equal(200_000m, late.Total);
        Assert.Equal(0m, late.NotDue);
    }

    /// <summary>بلا قاعدةٍ معزولةٍ يُعلَنُ السطرُ تخطّياً لا نجاحاً: لا تُخضَرُ بوابةٌ بلا مُجرَّبٍ.</summary>
    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL receivables tests.";
        }
    }

    /// <summary>
    /// صفيحةٌ رميةٌ بمركزينِ: متأخّرةٌ عليها قبضٌ صحيحٌ، ومستقبلةُ الأجلِ عليها قبضٌ ملغى.
    /// الرقمُ في السطورِ مقصودٌ: كلُّ سطرٍ يُرجِعُ سببَ ظهورِهِ في سُلَّتِهِ أو غيابِهِ منها.
    /// </summary>
    private sealed class AgingPlate : IAsyncDisposable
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
        public int HomsClientId { get; private set; }
        public int TartusClientId { get; private set; }

        private AgingPlate(string adminConnectionString, string databaseName,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            _options = options;
            _secrets = secrets;
        }

        public static async Task<AgingPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var databaseName = IsolatedMySqlGuard.RequireDatabase($"shamstc_ar_test_{Guid.NewGuid():N}");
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

            var plate = new AgingPlate(adminBuilder.ToString(), databaseName, options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
                PermissionSeed.Seed(context);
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

        public PermissionService CreatePermissions(AppDbContext context) => new(context, _cache);

        public ReceivablesService CreateReceivables(AppDbContext context) =>
            new(context, CreateBranches(context),
                new ActorScopeService(CreateBranches(context), CreatePermissions(context)));

        /// <summary>
        /// دَينٌ زائدٌ يزرعُهُ اختبارٌ يحتاجُهُ وحدَهُ: لا يمسُّ أرقامَ مَن سبقَهُ، لأنَّ
        /// كلَّ سطرٍ في هذهِ الصفيحةِ يحملُ رقمَ قولِهِ في الخلاصةِ.
        /// </summary>
        public async Task<(int ClientId, int InvoiceId)> AddDebtAsync(string username, string fullName,
            int? branchId, decimal total, int daysLate, int? createdByUserId,
            decimal collected = 0m, string paymentStatus = "Completed")
        {
            await using var context = CreateContext();
            var client = await AddClientAsync(context, username, fullName, branchId);
            var invoice = await AddInvoiceAsync(context, client.Id, total,
                DateTime.Today.AddDays(-daysLate), createdByUserId);
            if (collected > 0m)
                await AddPaymentAsync(context, invoice, collected, paymentStatus);
            return (client.Id, invoice.Id);
        }

        /// <summary>
        /// بطاقةٌ تُمحى ودينُها يبقى — الحالةُ التي يُعلَنُ لها «بلا صاحبٍ». الحذفُ يجري خارجَ
        /// فحصِ المفاتيحِ لأنَّ القاعدةَ رميةٌ تحتَ اسمٍ عشوائيٍّ لا يُعادُ: في الإنتاجِ لا يُمسُّ
        /// شيءٌ، والمقصودُ هنا شكلُ السطرِ في الجدولِ لا طريقُ وصولِهِ إليهِ.
        /// </summary>
        public async Task OrphanClientAsync(int clientId)
        {
            await using var context = CreateContext();
            await context.Database.OpenConnectionAsync();
            try
            {
                await context.Database.ExecuteSqlRawAsync("SET FOREIGN_KEY_CHECKS = 0");
                await context.Database.ExecuteSqlRawAsync("DELETE FROM `Clients` WHERE Id = {0}", clientId);
                await context.Database.ExecuteSqlRawAsync("SET FOREIGN_KEY_CHECKS = 1");
            }
            finally
            {
                await context.Database.CloseConnectionAsync();
            }
        }

        private async Task SeedAsync(AppDbContext context)
        {
            HomsBranchId = (await AddBranchAsync(context, "HMS", "حمص")).Id;
            TartusBranchId = (await AddBranchAsync(context, "TRS", "طرطوس")).Id;
            OwnerId = (await AddUserAsync(context, "owner@test", "Admin", "All", null)).Id;
            HomsStaffId = (await AddUserAsync(context, "homs@test", "Employee", "Assigned", HomsBranchId)).Id;
            TartusStaffId = (await AddUserAsync(context, "tartus@test", "Employee", "Assigned", TartusBranchId)).Id;
            HomsClientId = (await AddClientAsync(context, "c-homs", "مشترِكُ حمص", HomsBranchId)).Id;
            TartusClientId = (await AddClientAsync(context, "c-tartus", "مشترِكُ طرطوس", TartusBranchId)).Id;

            // متأخّرةٌ أربعينَ يوماً عليها قبضٌ واحدٌ صحيحٌ: الفاتورةُ لا تحملُ قسطينِ،
            // ففهرسُ Payment.InvoiceId فريدٌ (Data/AppDbContext.cs:624) — والإثباتُ هنا على
            // رقمِ الفرقِ لا على تعدّدِ السطورِ.
            var late = await AddInvoiceAsync(context, HomsClientId, 300_000m, DateTime.Today.AddDays(-40), HomsStaffId);
            await AddPaymentAsync(context, late, 100_000m, "Completed");

            // مستقبلةُ الأجلِ: قبضٌ ملغى وحدَهُ، فلا يصيرَ الدَّينُ نصفينِ لأنَّ سطراً رُجِعَ.
            var ahead = await AddInvoiceAsync(context, TartusClientId, 250_000m, DateTime.Today.AddDays(12), TartusStaffId);
            await AddPaymentAsync(context, ahead, 90_000m, "Cancelled");

            await context.SaveChangesAsync();
        }

        private static async Task<Invoice> AddInvoiceAsync(AppDbContext context, int clientId, decimal total,
            DateTime dueDate, int? createdBy)
        {
            var invoice = new Invoice
            {
                InvoiceNumber = $"INV-{Guid.NewGuid():N}".Substring(0, 12),
                ClientId = clientId,
                SubTotal = total,
                Tax = 0m,
                Discount = 0m,
                Total = total,
                Date = dueDate.AddDays(-30),
                DueDate = dueDate,
                IsPaid = false,
                Status = "Pending",
                CreatedByUserId = createdBy,
            };
            context.Invoices.Add(invoice);
            await context.SaveChangesAsync();
            return invoice;
        }

        private static async Task AddPaymentAsync(AppDbContext context, Invoice invoice, decimal amount,
            string status)
        {
            context.Payments.Add(new Payment
            {
                ClientId = invoice.ClientId,
                InvoiceId = invoice.Id,
                Amount = amount,
                Date = AsOf,
                PaymentMethod = "Cash",
                Status = status,
            });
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
                CreatedAt = DateTime.Now,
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
                CreatedAt = DateTime.Now,
            };
            context.Clients.Add(client);
            await context.SaveChangesAsync();
            return client;
        }

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                await using var admin = new MySqlConnection(_adminConnectionString);
                await admin.OpenAsync();
                await ExecuteAsync(admin, $"DROP DATABASE `{_databaseName}`");
            }
            catch
            {
                // قاعدةٌ رميةٌ لم تُمسَحْ لا تُبطِلُ الإثباتَ؛ تبقى تحتَ اسمٍ عشوائيٍّ لا يُعادُ.
            }
            _cache.Dispose();
        }
    }
}
