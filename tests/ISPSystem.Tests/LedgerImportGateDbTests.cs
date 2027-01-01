using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// بابُ استيرادِ الدفاترِ بعدَ أن صارَ رمزاً: أربعةُ أسئلةٍ لا يُجيبُ عنها عدُّ النصوصِ في
/// «RoleListRatchetTests».
/// • البابُ محميٌّ: كلُّ يدٍ في الكتالوجِ تُرَدُّ ٤٠٣ تسمّي رمزَ بابِها، والمجهولُ وتوكنُ
///   البوابةِ لا يبلغانِ الكتالوجَ أصلاً.
/// • الشاشةُ تملِكُ القرارَ: منحٌ فرديٌّ يفتحُ «apply» ولا يفتحُ «undo»، ونزعٌ يُغلِقُهُما —
///   فالاستيرادُ والتراجعُ رمزانِ، لأنَّ محوَ دفعةٍ من دفترٍ حيٍّ أوسعُ من إضافةِ سطرٍ.
/// • الاستخدامُ الإداريُّ المشروعُ لم ينكسرْ: معاينةٌ ثمَّ تطبيقٌ ثمَّ تراجعٌ بيدِ الإدارةِ،
///   واليدُ الممنوحةُ تمشي في بابِها.
/// • المالُ والأثرُ: ما دخلَ الدفترَ خرجَ كلُّهُ إلى صورةِ ما قبلَهُ، والدفعةُ لا تلمسُ
///   غيرَها، وإعادةُ الإرسالِ لا تكرّرُ قيداً، والرفضُ لا يكتبُ سطراً.
///
/// القياسُ على قرصٍ رَمِيٍّ بمخطّطٍ كاملٍ مرّةً واحدةً للصنفِ: «xUnit» يبني نسخةً جديدةً من
/// الفصلِ لكلِّ اختبارٍ، ولو بقيَ نحتُ المخطّطِ على كاهلِهِ لتكرّرَ ستَّ مرّاتٍ دقيقةً لا
/// تُخبِرُ شيئاً عنِ الاستيرادِ. وكلُّ اختبارٍ بدفعةٍ اسمُها فريدٌ، فلا تداخلَ بينَ القياساتِ.
/// </summary>
public sealed class LedgerImportGateDbTests : IClassFixture<LedgerImportGateDbTests.Harness>
{
    private const string ImportCode = "ledger.import";
    private const string UndoCode = "ledger.import.undo";
    private const string ChartCash = "1101";
    private const string ChartImport = "4103";
    private const string ChartManual = "4101";

    /// <summary>قيدٌ يدويٌّ لا بادئةَ لهُ في الدفترِ: ما يجبُ أن يبقى بعدَ كلِّ تراجعٍ.</summary>
    private const string ManualRef = "MANUAL-KEEP-1";

    private const decimal ManualDebit = 7500m;
    private const decimal ImportedEntry = 25000m;

    private readonly Harness _plate;

    public LedgerImportGateDbTests(Harness plate) => _plate = plate;

    // ==================== ١) شكلُ البابِ ====================

    /// <summary>
    /// الرمزُ قبلَ السلوكِ: أربعةُ أبوابٍ تسمّي رمزَيْنِ، ولا اسمَ وظيفةٍ في أيٍّ منها. والحارسُ
    /// سياسةُ «Staff» لأنَّ توكنَ بوابةِ العميلِ يحملُ «Type=client» — فمن نزَعَ السياسةَ صارَ
    /// البابُ يستقبلُ عملاءَ، ومن كتَبَ سياسةً لا وجودَ لها صارَ كلُّ طلبٍ ٥٠٠ عندَ أولِ قرعٍ؛
    /// فلا يُقرَأُ الحرفانِ من تعليقٍ بل من «Startup» نفسِهِ.
    /// </summary>
    [Fact]
    public void ImportDoors_NameCatalogCodes_LeaveRoleTextAndRelyOnTheStaffPolicy()
    {
        Assert.Equal(new[] { ImportCode }, CodesOf(nameof(LedgerImportController.Preview)));
        Assert.Equal(new[] { ImportCode }, CodesOf(nameof(LedgerImportController.Apply)));
        Assert.Equal(new[] { ImportCode }, CodesOf(nameof(LedgerImportController.Template)));
        Assert.Equal(new[] { UndoCode }, CodesOf(nameof(LedgerImportController.Undo)));

        var policy = Assert.IsType<AuthorizeAttribute>(
            typeof(LedgerImportController).GetCustomAttributes(typeof(AuthorizeAttribute), inherit: false).Single());
        Assert.Equal("Staff", policy.Policy);
        Assert.Null(policy.Roles);

        foreach (var action in new[]
                 {
                     nameof(LedgerImportController.Preview), nameof(LedgerImportController.Apply),
                     nameof(LedgerImportController.Template), nameof(LedgerImportController.Undo)
                 })
        {
            var method = typeof(LedgerImportController).GetMethod(action);
            Assert.NotNull(method);
            var strays = method!.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: false)
                .Cast<AuthorizeAttribute>().Where(a => !string.IsNullOrEmpty(a.Roles)).ToList();
            Assert.True(strays.Count == 0,
                $"{action} ما زالتْ تسمّي أدواراً: {string.Join("، ", strays.Select(s => s.Roles))}");
        }

        var startup = StripComments(File.ReadAllText(RepoFile("Startup.cs")));
        Assert.Contains("AddPolicy(\"Staff\"", startup, StringComparison.Ordinal);
        Assert.Contains("RequireClaim(\"Type\", \"employee\")", startup, StringComparison.Ordinal);
    }

    /// <summary>
    /// لا بابَ خلفيَّاً للكتابةِ ذاتِها: «LedgerImportService» لا يُبنى إلا في هذا المتحكِّمِ
    /// وتسجيلِ الحقنِ، فمَن رُدَّ عندَ البابِ لا يجدُ مساراً آخرَ إلى «IMP-». والشاهدُ نصيٌّ
    /// لأنَّ البابَ الثاني لو فُتِحَ في ملفٍّ آخرَ لظهرَ هنا سطرٌ جديدٌ — أَرخصُ من اختبارٍ
    /// لكلِّ تحويلةٍ مستقبليّةٍ.
    /// </summary>
    [Fact]
    public void ImportService_IsReachableOnlyThroughThisController()
    {
        var readers = new List<string>();
        foreach (var file in Directory.GetFiles(RepoDir("Controllers"), "*.cs")
                     .Concat(Directory.GetFiles(RepoDir("Services"), "*.cs")))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(name, "LedgerImportService.cs", StringComparison.Ordinal)) continue;
            if (StripComments(File.ReadAllText(file)).Contains("LedgerImportService", StringComparison.Ordinal))
                readers.Add(name);
        }

        Assert.Equal("LedgerImportController.cs", string.Join(",", readers.OrderBy(f => f, StringComparer.Ordinal)));

        // بادئةُ الدفعةِ تُصاغُ في مكانٍ واحدٍ: خارجَ «PrefixFor» لا يحقُّ لأحدٍ أن يكتبَ
        // «IMP-» حرفيّاً، وداخلَهُ صياغةٌ واحدةٌ — فمن يسمُّ الحدَّ مرَّتينِ يفرِّقُ
        // حدودَ التراجعِ بينَ مكانَيْنِ، وهوَ الخطأُ الذي لا يراهُ أحدٌ حتى يحذفَ قيوداً.
        var handWritten = Directory.GetFiles(RepoDir("Services"), "*.cs")
            .Where(f => !string.Equals(Path.GetFileName(f), "LedgerImportService.cs", StringComparison.Ordinal))
            .Where(f => StripComments(File.ReadAllText(f)).Contains("\"IMP-", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToList();
        Assert.True(handWritten.Count == 0,
            "بادئةُ الدفعةِ كُتِبَت حرفيّاً خارجَ مصنعِها في " + string.Join("، ", handWritten)
            + " — فتتفرَّقُ حدودُ التراجعِ بينَ مكانَيْنِ.");

        var coined = StripComments(File.ReadAllText(RepoFile("Services", "LedgerImportService.cs")))
            .Split("\"IMP-").Length - 1;
        Assert.Equal(1, coined);
    }

    /// <summary>
    /// الشاشةُ تسمّي بابَها: قائمةُ التنقّلِ تقرأُ «ledger.import» لا «accounts.manage»، وإلا
    /// ظهرَ البابُ لمَن يُرَدُّ ٤٠٣. وهُما قياسانِ مختلفانِ: أولُهما «من يراهُ» وثانيهما
    /// «من يعبُرُهُ»، وأحدُهما بلا الآخرِ شاشةٌ ميتةٌ أو زرٌّ لا تفسيرَ لرفضِهِ.
    /// </summary>
    [Fact]
    public void LedgerImportNavItem_IsGatedByItsOwnDoorCode()
    {
        var layout = StripComments(File.ReadAllText(RepoFile("frontend", "src", "components", "Layout.tsx")));
        var lines = layout.Split('\n').Where(l => l.Contains("/ledger-import", StringComparison.Ordinal)).ToList();
        var nav = lines.Single(l => l.Contains("permissions", StringComparison.Ordinal));
        Assert.Contains("'ledger.import'", nav, StringComparison.Ordinal);
        Assert.DoesNotContain("accounts.manage", nav, StringComparison.Ordinal);
    }

    // ==================== ٢) الكتالوجُ والقوالبُ ====================

    /// <summary>
    /// الرمزَانِ في القرصِ ولا قالبَ يحملُهما: التكافؤُ معَ «Admin» النصيَّةِ حرفيٌّ — لا
    /// اتساعٌ لدورٍ ولا تضييقٌ للإدارةِ (تتجاوزُ الفحصَ على الطرفينِ). لو أضافَ قالبٌ رمزَ
    /// الاستيرادِ لاحقاً فهذا السطرُ أولُ من يسألُهُ: بابُ محوِ الدفاترِ لا يُفتَحُ بالتبعةِ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task BothImportCodes_AreCatalogRows_NoTemplateHoldsEither()
    {
        await using var db = NewContext();
        var declared = await db.Permissions.Where(p => p.Code == ImportCode || p.Code == UndoCode)
            .Select(p => p.Group).ToListAsync();
        Assert.Equal(2, declared.Count);
        Assert.All(declared, group => Assert.Equal("accounting", group, StringComparer.Ordinal));

        Assert.Equal(0, await db.RolePermissions.CountAsync(rp => rp.Permission.Code == ImportCode));
        Assert.Equal(0, await db.RolePermissions.CountAsync(rp => rp.Permission.Code == UndoCode));
    }

    // ==================== ٣) البابُ لكلِّ يدٍ ====================

    /// <summary>
    /// لا أحدَ من الكتالوجِ يعبرُ: خمسةُ قوالبَ ودورٌ خارجَها يُرَدُّ باباهُما ٤٠٣ تسمّي رمزَها،
    /// والإدارةُ تعبرُهما — وهو معنى «البابُ للإدارةِ كما كانَ» مقصوصاً على القرصِ لا في
    /// تعليقٍ. والرمزُ مسمّىً في الردِّ لأنَّ الشاشةَ بلا اسمِ الرمزِ لا تعرفُ أيَّ تفويضٍ
    /// يُطلَبُ منها.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task EveryStaffRole_IsRefusedBothDoors_NamingItsCode_AdminCrosses()
    {
        foreach (var role in new[] { "Employee", "Support", "Accountant", "Technician", "SalesPerson", "Supervisor" })
        {
            var hand = await StaffAsync(role);

            var import = await DoorAsync(new[] { ImportCode }, hand, role);
            Assert.Equal(403, import.Status);
            Assert.Contains(ImportCode, import.Required, StringComparer.Ordinal);

            var undo = await DoorAsync(new[] { UndoCode }, hand, role);
            Assert.Equal(403, undo.Status);
            Assert.Contains(UndoCode, undo.Required, StringComparer.Ordinal);
        }

        var admin = await StaffAsync("Admin");
        Assert.Equal(200, (await DoorAsync(new[] { ImportCode }, admin, "Admin")).Status);
        Assert.Equal(200, (await DoorAsync(new[] { UndoCode }, admin, "Admin")).Status);
    }

    /// <summary>
    /// عقدُ بوابةِ العميلِ لم يمسَّهُ التحويلُ: بلا هويّةٍ ٤٠١، وبطاقةُ إدارةٍ بنوعِ «client»
    /// تُرَدُّ قبلَ الكتالوجِ — فلو بقيَ الحاجزُ نصَّ الدورِ لَعَبَرَ توكنُ عميلٍ يحملُ لقبَ
    /// «Admin»، وهذا ما تمنعُهُ «Policy=Staff» لا الرمزُ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task AnonymousAndPortalToken_StopBeforeTheCatalog()
    {
        var anonymous = await DoorAsync(new[] { ImportCode }, userId: null, role: null);
        Assert.Equal(401, anonymous.Status);
        Assert.True(anonymous.Unauthorized);

        var admin = await StaffAsync("Admin");
        foreach (var codes in new[] { new[] { ImportCode }, new[] { UndoCode } })
        {
            var portal = await DoorAsync(codes, admin, "Admin", type: "client");
            Assert.True(portal.Forbidden,
                $"توكنُ بوابةِ العميلِ عبرَ إلى [{string.Join("|", codes)}] — عقدُ «Client» انخرَقَ.");
        }
    }

    // ==================== ٤) الشاشةُ تفتحُ وتُغلِقُ ====================

    /// <summary>
    /// البابانِ بابانِ: منحٌ فرديٌّ واحدٌ يفتحُ التطبيقَ ويُبقي التراجعَ مقفولاً برمزِهِ، فاليدُ
    /// التي تُدخِلُ دفعةً لا تملِكُ محوَها — وهذا فصلُ القرارِ الذي لا يُرى في عدِّ النصوصِ.
    /// ثمَّ منحُ التراجعِ، ثمَّ نزعُهُ من شاشةِ الأدوارِ يعيدُ البابَ مُغلَقاً: القرارُ سطرٌ
    /// في القرصِ لا لقبٌ في ملفٍ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task ImportGrant_OpensApplyOnly_TheScreenCanCloseBoth()
    {
        var hand = await StaffAsync("Technician");
        Assert.Equal(403, (await DoorAsync(new[] { ImportCode }, hand, "Technician")).Status);

        await SetAsync(hand, ImportCode, granted: true);
        Assert.Equal(200, (await DoorAsync(new[] { ImportCode }, hand, "Technician")).Status);

        var shut = await DoorAsync(new[] { UndoCode }, hand, "Technician");
        Assert.Equal(403, shut.Status);
        Assert.Contains(UndoCode, shut.Required, StringComparer.Ordinal);

        await SetAsync(hand, UndoCode, granted: true);
        Assert.Equal(200, (await DoorAsync(new[] { UndoCode }, hand, "Technician")).Status);

        await SetAsync(hand, ImportCode, granted: false);
        await SetAsync(hand, UndoCode, granted: false);
        Assert.Equal(403, (await DoorAsync(new[] { ImportCode }, hand, "Technician")).Status);
        Assert.Equal(403, (await DoorAsync(new[] { UndoCode }, hand, "Technician")).Status);
    }

    // ==================== ٥) المسارُ الحيُّ: تطبيقٌ ثمَّ تراجعٌ ====================

    /// <summary>
    /// الاستخدامُ الإداريُّ المشروعُ كما كانَ قبلَ الرمزِ: يدُ الإدارةِ تُعاينُ وتُطبِّقُ
    /// وتتراجعُ، والصفُّ الذي لا بادئةَ لهُ يبقى في مكانِهِ. القياسُ عدديٌّ: ما دخلَ خرجَ
    /// كلُّهُ، والرصيدُ المخزّنُ يعودُ إلى صورةِ ما قبلَ الدفعةِ لا إلى رقمٍ قريبٍ — لأنَّ
    /// الفرقَ الصغيرَ هنا ميزانٌ باطلٌ في تقريرٍ. والسجلُّ يسمّي العددَ الذي تحرَّكَ فعلاً.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task AdminBatch_ApplyThenUndo_RestoresTheLedgerRowForRow()
    {
        var admin = await StaffAsync("Admin");
        var batch = NewBatch("ap");
        var before = await SnapshotAsync();
        var upload = Upload(("OPEN-1", ImportedEntry), ("INV-2", ImportedEntry * 2));

        // البابُ الرابعُ لا يُختبَرُ بالمالِ بل بالصيغةِ: الباءُ الأولى هي ما يفتحُ
        // Excel العربيَّ على utf-8، ومن نزَعَها رجعَ النموذجُ محروفاً للشاشةِ.
        using (var scope = _plate.Provider.CreateScope())
        {
            var model = Assert.IsType<FileContentResult>(
                Gate(scope.ServiceProvider, admin, "Admin").Template());
            Assert.Equal("text/csv; charset=utf-8", model.ContentType);
            Assert.Equal(0xEF, model.FileContents[0]);
            Assert.Contains("ref,date,description,account,debit,credit",
                Encoding.UTF8.GetString(model.FileContents, 3, model.FileContents.Length - 3),
                StringComparison.Ordinal);
        }

        var preview = await ScopedAsync(s => Gate(s, admin, "Admin").Preview(upload, null, batch, false));
        Assert.Equal(200, preview.Status);
        Assert.NotNull(preview.Plan);
        Assert.Equal(2, preview.Plan!.WillCreate);
        Assert.True(preview.Plan.CanApply, "المعاينةُ وجدتْ مانعاً في ملفٍ سليمٍ: " +
            string.Join(" | ", preview.Plan.Issues.Select(i => i.Message)));
        Assert.Equal(before, await SnapshotAsync());

        var applied = await ScopedAsync(s =>
            Gate(s, admin, "Admin").Apply(upload, null, batch, createMissingAccounts: false, confirm: true));
        Assert.Equal(200, applied.Status);
        Assert.Equal(2, applied.Result!.CreatedEntries);
        Assert.Equal(4, applied.Result.CreatedLines);

        await using (var db = NewContext())
        {
            var prefix = LedgerImportService.PrefixFor(batch);
            Assert.Equal(2, await db.JournalEntries.CountAsync(
                e => e.ReferenceNumber != null && e.ReferenceNumber.StartsWith(prefix)));
            Assert.Equal(4, await db.JournalEntryLines.CountAsync(
                l => l.JournalEntry.ReferenceNumber!.StartsWith(prefix)));
            Assert.True(await IsBalancedAsync(db), "دفعةٌ دخلَت فاختلَّ الميزانُ.");
        }

        var moved = await SnapshotAsync();
        // القياسُ فروقٌ لا أرقامٌ مطلقةٌ: الصحنُ واحدٌ لكلِّ أصنافِ الاختبارِ، ورصيدٌ
        // مطلقٌ يجعلُ الأخضرَ معلَّقاً بترتيبِ التشغيلِ — والفرقُ هنا هو المالُ الذي تحرَّكَ.
        Assert.Equal(before.Balances[ChartCash] + ImportedEntry * 3, moved.Balances[ChartCash]);
        Assert.Equal(before.Balances[ChartImport] + ImportedEntry * 3, moved.Balances[ChartImport]);

        var undone = await ScopedAsync(s => Gate(s, admin, "Admin").Undo(batch, confirm: true));
        Assert.Equal(200, undone.Status);
        Assert.Equal(2, undone.Result!.DeletedEntries);

        await using (var db = NewContext())
        {
            Assert.Equal(0, await db.JournalEntries.CountAsync(e =>
                e.ReferenceNumber != null && e.ReferenceNumber.StartsWith(LedgerImportService.PrefixFor(batch))));
            Assert.Single(await db.JournalEntries.Where(e => e.ReferenceNumber == ManualRef).ToListAsync());
            Assert.Equal(2, await db.JournalEntryLines.CountAsync(
                l => l.JournalEntry.ReferenceNumber == ManualRef));
            Assert.True(await IsBalancedAsync(db));
        }

        var restored = await SnapshotAsync();
        Assert.Equal(before.Entries, restored.Entries);
        Assert.Equal(before.Lines, restored.Lines);
        Assert.Equal(before.Balances, restored.Balances);

        await using (var db = NewContext())
        {
            // الصحنُ واحدٌ لكلِّ أصنافِ الاختبارِ، فسطرُ السجلِّ يُسمَّى بدفعتِهِ: «Single»
            // على «Import» وحدَها يقفزُ فوقَ صفٍّ كُتِبَ لدفعةٍ أخرى في الصنفِ نفسِهِ.
            var needle = $"batch={batch} ";
            var import = await db.AuditLogs
                .Where(a => a.Action == "Import" && a.Details.Contains(needle))
                .Select(a => a.Details).SingleAsync();
            Assert.Contains(needle, import, StringComparison.Ordinal);
            Assert.Contains("entries=2", import, StringComparison.Ordinal);

            var undo = await db.AuditLogs
                .Where(a => a.Action == "ImportUndo" && a.Details.Contains(needle))
                .Select(a => a.Details).SingleAsync();
            Assert.Contains(needle, undo, StringComparison.Ordinal);
            Assert.Contains("entries=2", undo, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// إعادةُ الإرسالِ لا تكرّرُ الأثرَ ولا تُمحوهُ: الملفُ نفسُهُ مرّةً ثانيةً يُتخطّى كلُّ
    /// قيدٍ فيهِ والدفترُ على صورتِهِ؛ ثمَّ تراجعٌ ثانٍ لا يحذفُ شيئاً ولا يمسُّ رصيداً.
    /// هذانِ القِياسانِ هما ما يُبقي «undo» نقاءً: محوٌ مرّةً واحدةً لا محوٌ متكرّرٌ يقضمُ
    /// ما لا يملِكُهُ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task SameDocumentTwice_SkipsEverything_TheSecondUndoDeletesNothing()
    {
        var admin = await StaffAsync("Admin");
        var batch = NewBatch("tw");
        var upload = Upload(("DUP-1", ImportedEntry));

        var first = await ScopedAsync(s => Gate(s, admin, "Admin").Apply(upload, null, batch, false, confirm: true));
        Assert.Equal(200, first.Status);
        var afterFirst = await SnapshotAsync();

        var second = await ScopedAsync(s => Gate(s, admin, "Admin").Apply(upload, null, batch, false, confirm: true));
        Assert.Equal(200, second.Status);
        Assert.Equal(0, second.Result!.CreatedEntries);
        Assert.Equal(1, second.Result.SkippedExisting);
        Assert.Equal(afterFirst, await SnapshotAsync());

        var undone = await ScopedAsync(s => Gate(s, admin, "Admin").Undo(batch, confirm: true));
        Assert.Equal(200, undone.Status);
        Assert.Equal(1, undone.Result!.DeletedEntries);
        var afterUndo = await SnapshotAsync();

        var again = await ScopedAsync(s => Gate(s, admin, "Admin").Undo(batch, confirm: true));
        Assert.Equal(200, again.Status);
        Assert.Equal(0, again.Result!.DeletedEntries);
        Assert.Contains("لم يُحذف شيء", again.Message, StringComparison.Ordinal);
        Assert.Equal(afterUndo, await SnapshotAsync());
    }

    /// <summary>
    /// التراجعُ لا يمسُّ غيرَ دفعتِهِ: دفعتانِ في الدفترِ، فمحوُ إحداهُما يترُكُ الأخرى سطرًا
    /// سطرًا ورصيدُها في مكانِهِ — لأنَّ الحذفَ الحتميَّ هو الخطرُ الوحيدُ في الاستيرادِ،
    /// وحدودُهُ هي ما يُثبَتُ لا ما يُفترَضُ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task UndoOfOneBatch_LeavesTheOtherEntirelyIntact()
    {
        var admin = await StaffAsync("Admin");
        var first = NewBatch("b1");
        var second = NewBatch("b2");
        var baseline = await SnapshotAsync();

        await ScopedAsync(s => Gate(s, admin, "Admin")
            .Apply(Upload(("K-1", ImportedEntry)), null, first, false, confirm: true));
        await ScopedAsync(s => Gate(s, admin, "Admin")
            .Apply(Upload(("K-2", ImportedEntry * 4)), null, second, false, confirm: true));

        var beforeUndo = await SnapshotAsync();
        Assert.Equal(baseline.Balances[ChartCash] + ImportedEntry * 5, beforeUndo.Balances[ChartCash]);

        var undone = await ScopedAsync(s => Gate(s, admin, "Admin").Undo(first, confirm: true));
        Assert.Equal(200, undone.Status);
        Assert.Equal(1, undone.Result!.DeletedEntries);

        await using var db = NewContext();
        Assert.Equal(0, await db.JournalEntries.CountAsync(e =>
            e.ReferenceNumber != null && e.ReferenceNumber.StartsWith(LedgerImportService.PrefixFor(first))));

        var survivors = await db.JournalEntries
            .Where(e => e.ReferenceNumber != null && e.ReferenceNumber.StartsWith(LedgerImportService.PrefixFor(second)))
            .Select(e => e.ReferenceNumber).ToListAsync();
        Assert.Single(survivors);
        Assert.Equal(2, await db.JournalEntryLines.CountAsync(l => survivors.Contains(l.JournalEntry.ReferenceNumber)));
        Assert.Equal(baseline.Balances[ChartCash] + ImportedEntry * 4, (await BalancesAsync(db))[ChartCash]);
    }

    // ==================== ٦) الرفضُ لا يكتبُ ====================

    /// <summary>
    /// من رُدَّ عندَ البابِ لم يدخلِ الدفترَ: الطلبُ كلُّهُ — الحارسُ ثمَّ الفعلُ كما يركّبُهُما
    /// وسيطُ MVC — لا يتركُ قيداً ولا سطراً ولا سجلاً، والرصيدُ على صورتِهِ. واليدُ الممنوحةُ
    /// بعدَئذٍ تمرُّ بالملفِ نفسِهِ، فالحاجزُ ليسَ على الريحِ والبابُ ليسَ مُغلَقاً على عملٍ
    /// مشروعٍ. و«confirm» شرطٌ لا زينةٌ: بلاهُ ٤٠٠ قبلَ أيِّ كتابةٍ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task RefusedHand_WritesNotASingleRow_GrantedHandPassesTheSameFile()
    {
        var clerk = await StaffAsync("Employee");
        var batch = NewBatch("rf");
        var upload = Upload(("NO-1", ImportedEntry));
        var before = await SnapshotAsync();

        Assert.Equal(403, (await RunAsync(new[] { ImportCode }, clerk, "Employee",
            s => Gate(s, clerk, "Employee").Apply(upload, null, batch, false, confirm: true))).Status);
        Assert.Equal(before, await SnapshotAsync());

        Assert.Equal(403, (await RunAsync(new[] { UndoCode }, clerk, "Employee",
            s => Gate(s, clerk, "Employee").Undo(batch, confirm: true))).Status);
        Assert.Equal(before, await SnapshotAsync());

        // الحارسُ يسبقُ جسدَ البابِ: بلا يدٍ ممنوحةٍ لا يبلغُ طلبٌ فحصَ «confirm» أصلاً.
        Assert.Equal(403, (await RunAsync(new[] { ImportCode }, clerk, "Employee",
            s => Gate(s, clerk, "Employee").Apply(upload, null, batch, false, confirm: false))).Status);
        Assert.Equal(before, await SnapshotAsync());

        await SetAsync(clerk, ImportCode, granted: true);

        // «confirm» شرطٌ لا زينةٌ: من عُبِرَ بهِ البابُ لا يُكتبُ شيءٌ حتى يقولَ نعم.
        var unconfirmed = await RunAsync(new[] { ImportCode }, clerk, "Employee",
            s => Gate(s, clerk, "Employee").Apply(upload, null, batch, false, confirm: false));
        Assert.Equal(400, unconfirmed.Status);
        Assert.Equal(before, await SnapshotAsync());

        var passed = await RunAsync(new[] { ImportCode }, clerk, "Employee",
            s => Gate(s, clerk, "Employee").Apply(upload, null, batch, false, confirm: true));
        Assert.Equal(200, passed.Status);

        await using var db = NewContext();
        Assert.Equal(1, await db.JournalEntries.CountAsync(e =>
            e.ReferenceNumber != null && e.ReferenceNumber.StartsWith(LedgerImportService.PrefixFor(batch))));
        Assert.NotEqual(before, await SnapshotAsync());
    }

    // ==================== الأداةُ ====================

    private AppDbContext NewContext() => _plate.NewContext();

    private static string NewBatch(string tag) => (tag + Guid.NewGuid().ToString("N")).Substring(0, 12);

    /// <summary>
    /// ملفٌ بمقدارٍ متوازنٍ لكلِّ قيدٍ: سطرٌ في الصندوقِ مدينٌ وسطرٌ في الإيرادِ دائنٌ — أدنى
    /// شكلٍ قانونيٍّ يقبلُهُ المحرِّكُ، بلا صفيحةِ Excel ولا ورقةِ حساباتٍ تُعيدُ التوجيهَ.
    /// الرفعُ «IFormFile» لأنَّ البابَ هو المقيسَ: التحليلُ والملفُّ داخلانِ معاً كما في الطلبِ.
    /// </summary>
    private static FakeFormFile Upload(params (string Ref, decimal Amount)[] entries)
    {
        var csv = new StringBuilder();
        csv.AppendLine("ref,date,description,account,debit,credit");
        foreach (var (reference, amount) in entries)
        {
            var value = amount.ToString("0.##", CultureInfo.InvariantCulture);
            csv.AppendLine($"{reference},2026-02-03,دفعةُ قياسٍ,{ChartCash},{value},0");
            csv.AppendLine($"{reference},2026-02-03,دفعةُ قياسٍ,{ChartImport},0,{value}");
        }
        return new FakeFormFile("ledger.csv", "text/csv", Encoding.UTF8.GetBytes(csv.ToString()));
    }

    private static string[] CodesOf(string action)
    {
        var method = typeof(LedgerImportController).GetMethod(action);
        Assert.NotNull(method);
        var attribute = method!.GetCustomAttribute<HasPermissionAttribute>();
        Assert.NotNull(attribute);
        return (string[])typeof(HasPermissionAttribute)
            .GetField("_codes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(attribute)!;
    }

    private sealed record DoorOutcome(int Status, string[] Required, bool Forbidden, bool Unauthorized);

    /// <summary>الحارسُ كما يقرؤُهُ الطلبُ الداخلُ: عبورٌ بلا نتيجةٍ، أو ردٌّ برمزِهِ وسامِهِ.</summary>
    private async Task<DoorOutcome> DoorAsync(string[] codes, int? userId, string? role, string type = "employee")
    {
        using var scope = _plate.Provider.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.User = userId == null || role == null
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : Principal(userId.Value, role, type);

        var context = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var filter = new AuthorizationFilterContext(context, new List<IFilterMetadata>());
        await new HasPermissionAttribute(codes).OnAuthorizationAsync(filter);

        if (filter.Result == null) return new DoorOutcome(200, Array.Empty<string>(), false, false);
        if (filter.Result is UnauthorizedResult) return new DoorOutcome(401, Array.Empty<string>(), false, true);
        if (filter.Result is ForbidResult) return new DoorOutcome(403, Array.Empty<string>(), true, false);

        var refusal = Assert.IsType<ObjectResult>(filter.Result);
        var required = refusal.Value!.GetType().GetProperty("required")?.GetValue(refusal.Value)
            as string[] ?? Array.Empty<string>();
        return new DoorOutcome(refusal.StatusCode ?? 0, required, false, false);
    }

    /// <summary>
    /// الطلبُ كلُّهُ لا الحارسُ وحدَهُ: ما دامَ القرارُ «امنَعْ» فلا جسَدَ للفعلِ، وهو ترتيبُ
    /// وسيطِ MVC في كلِّ بابٍ محوَّلٍ — ومن هنا يأتي إثباتُ أنَّ للرفضِ صفرَ أثرٍ.
    /// </summary>
    private async Task<Response> RunAsync(string[] codes, int userId, string role,
        Func<IServiceProvider, Task<IActionResult>> body)
    {
        var gate = await DoorAsync(codes, userId, role);
        if (gate.Status != 200) return new Response(gate.Status);

        using var scope = _plate.Provider.CreateScope();
        return Read(await body(scope.ServiceProvider));
    }

    /// <summary>بابٌ يعبرُ يقيناً (يدُ الإدارةِ أو الممنوحةُ) ثمَّ جسَدُ الفعلِ.</summary>
    private async Task<Response> ScopedAsync(Func<IServiceProvider, Task<IActionResult>> body)
    {
        using var scope = _plate.Provider.CreateScope();
        return Read(await body(scope.ServiceProvider));
    }

    private sealed record Response(int Status, string Message = "",
        LedgerImportResult? Result = null, LedgerImportPlan? Plan = null);

    private static Response Read(IActionResult result) => result switch
    {
        OkObjectResult ok => Envelope(200, ok.Value),
        ObjectResult obj => Envelope(obj.StatusCode ?? 0, obj.Value),
        OkResult => new Response(200),
        ForbidResult => new Response(403),
        UnauthorizedResult => new Response(401),
        _ => throw new InvalidOperationException("نتيجةٌ غيرُ متوقعةٍ من البابِ: " + result.GetType().Name)
    };

    private static Response Envelope(int status, object? payload) => payload switch
    {
        ApiResponse<LedgerImportResult> typed => new Response(status, typed.Message, typed.Data),
        ApiResponse<LedgerImportPlan> planned => new Response(status, planned.Message, Plan: planned.Data),
        ApiResponse<string> text => new Response(status, text.Message),
        _ => new Response(status)
    };

    /// <summary>بوابةُ الشاشةِ على وسائطِ الطلبِ نفسِهِ: المستخدمُ في السياقِ ليسمِّيَ السجلُّ يدَهُ.</summary>
    private static LedgerImportController Gate(IServiceProvider services, int userId, string role)
    {
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Method = "POST";
        http.Request.Path = "/api/ledger-import";
        http.User = Principal(userId, role, "employee");

        var db = services.GetRequiredService<AppDbContext>();
        var audit = new AuditService(db, new HttpContextAccessor { HttpContext = http },
            NullLogger<AuditService>.Instance);
        var import = new LedgerImportService(db, new AccountingService(db), audit);
        return new LedgerImportController(import)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static ClaimsPrincipal Principal(int userId, string role, string type) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
        new Claim(ClaimTypes.Name, $"staff-{userId}"),
        new Claim(ClaimTypes.Role, role),
        new Claim("Type", type)
    }, "TestAuth"));

    /// <summary>
    /// صورةُ الدفترِ عندَ لحظةٍ: عددُ القيودِ والأسطرِ ورصيدُ كلِّ حسابٍ. المقارنةُ بالقيمةِ
    /// لا بالمرجعِ — «Dictionary» مرجعٌ، والمقارنةُ الافتراضيّةُ تظنُّ الصحنَ ثابتاً بعدَ
    /// أن تبدّلتْ أرصدتُهُ، وهو كذبٌ أخضرُ لا يُرى.
    /// </summary>
    private sealed class Snapshot
    {
        public Snapshot(int entries, int lines, Dictionary<string, decimal> balances)
        {
            Entries = entries;
            Lines = lines;
            Balances = balances;
        }

        public int Entries { get; }
        public int Lines { get; }
        public Dictionary<string, decimal> Balances { get; }

        public override bool Equals(object? other) => other is Snapshot rest
            && Entries == rest.Entries && Lines == rest.Lines
            && Balances.Count == rest.Balances.Count
            && Balances.All(kv => rest.Balances.TryGetValue(kv.Key, out var value) && value == kv.Value);

        public override int GetHashCode() => HashCode.Combine(Entries, Lines, Balances.Count,
            Balances.Sum(kv => kv.Value.GetHashCode()));

        public override string ToString() =>
            $"قيودٌ={Entries} أسطرٌ={Lines} " + string.Join("، ", Balances
                .Where(kv => kv.Value != 0m)
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{kv.Key}={kv.Value:0.##}"));
    }

    private async Task<Snapshot> SnapshotAsync()
    {
        await using var db = NewContext();
        return new Snapshot(
            await db.JournalEntries.CountAsync(),
            await db.JournalEntryLines.CountAsync(),
            await BalancesAsync(db));
    }

    private static async Task<Dictionary<string, decimal>> BalancesAsync(AppDbContext db) =>
        (await db.Accounts.Select(a => new { a.Code, a.CurrentBalance }).ToListAsync())
            .ToDictionary(a => a.Code!, a => a.CurrentBalance, StringComparer.Ordinal);

    private async Task<int> StaffAsync(string role)
    {
        await using var db = NewContext();
        var user = new User
        {
            Username = $"imp{Guid.NewGuid():N}".Substring(0, 24),
            Password = "not-a-real-hash",
            FullName = $"يدُ استيرادٍ من {role}",
            Role = role,
            Status = "Active",
            BranchScope = "All",
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>منحٌ أو نزعٌ من طريقِ الشاشةِ نفسِها، لا بسطرٍ يصنعُهُ الاختبارُ بيدِهِ.</summary>
    private async Task SetAsync(int userId, string code, bool granted)
    {
        using var scope = _plate.Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PermissionService>().SetUserPermissionsAsync(userId,
            new[] { new UserPermissionItem { Code = code, IsGranted = granted } });
    }

    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        Assert.True(File.Exists(candidate), $"ملفٌّ مفقودٌ: {candidate}");
        return candidate;
    }

    /// <summary>مجلَّدٌ لا ملفٌّ: «File.Exists» على مجلدٍ كذبٌ يُحمِرُ الحارسَ بلا سبب.</summary>
    private static string RepoDir(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        Assert.True(Directory.Exists(candidate), $"مجلَّدٌ مفقودٌ: {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }

    private static string StripComments(string source)
    {
        var withoutBlocks = System.Text.RegularExpressions.Regex.Replace(source, @"/\*.*?\*/", "",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(withoutBlocks, @"//[^\n]*", "");
    }

    private static async Task<bool> IsBalancedAsync(AppDbContext db)
    {
        var debit = await db.JournalEntryLines.SumAsync(l => (decimal?)l.Debit) ?? 0m;
        var credit = await db.JournalEntryLines.SumAsync(l => (decimal?)l.Credit) ?? 0m;
        return Math.Round(debit, 2) == Math.Round(credit, 2);
    }

    private sealed class FakeFormFile : IFormFile
    {
        private readonly byte[] _bytes;

        public FakeFormFile(string fileName, string contentType, byte[] bytes)
        {
            FileName = fileName;
            ContentType = contentType;
            _bytes = bytes;
        }

        public string ContentType { get; }
        public string ContentDisposition => "form-data; name=\"file\"; filename=\"" + FileName + "\"";
        public IHeaderDictionary Headers { get; } = new HeaderDictionary();
        public long Length => _bytes.LongLength;
        public string Name => "file";
        public string FileName { get; }

        public void CopyTo(Stream target) => target.Write(_bytes, 0, _bytes.Length);

        public Task CopyToAsync(Stream target, CancellationToken cancellation = default) =>
            target.WriteAsync(_bytes, 0, _bytes.Length, cancellation);

        public Stream OpenReadStream() => new MemoryStream(_bytes);
    }

    /// <summary>
    /// صحنٌ واحدٌ للصنفِ: مخطّطٌ كاملٌ + دليلُ الحساباتِ + الكتالوجُ، وقيدٌ يدويٌّ لا بادئةَ
    /// لهُ ليكونَ شاهداً على أنَّ التراجعَ محليٌّ لا شاملٌ.
    /// </summary>
    public sealed class Harness : IAsyncLifetime
    {
        private readonly string _serverConnectionString;
        private readonly string _databaseName;
        private string _connectionString = "";
        private ServerVersion? _serverVersion;
        private DbContextOptions<AppDbContext>? _options;
        private SecretProtector? _secrets;

        public ServiceProvider Provider { get; private set; } = null!;

        public Harness()
        {
            _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
            _databaseName = $"shamstc_imp_{Guid.NewGuid():N}";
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

            _serverVersion = ServerVersion.AutoDetect(_connectionString);
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(_connectionString, _serverVersion).Options;
            _secrets = new SecretProtector(
                new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

            await using (var context = NewContext())
            {
                await context.Database.EnsureCreatedAsync();
                await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();
                PermissionSeed.Seed(context);

                var cash = await context.Accounts.SingleAsync(a => a.Code == ChartCash);
                var sales = await context.Accounts.SingleAsync(a => a.Code == ChartManual);
                context.JournalEntries.Add(new JournalEntry
                {
                    ReferenceNumber = ManualRef,
                    Date = new DateTime(2026, 2, 1),
                    Description = "قيدٌ يدويٌّ لا يستوردُهُ أحدٌ",
                    CreatedBy = "manual",
                    Lines =
                    {
                        new JournalEntryLine { AccountId = cash.Id, Debit = ManualDebit, Credit = 0 },
                        new JournalEntryLine { AccountId = sales.Id, Debit = 0, Credit = ManualDebit }
                    }
                });
                await context.SaveChangesAsync();
                await new AccountingService(context).RecalculateAccountBalancesAsync();
            }

            var services = new ServiceCollection();
            services.AddMemoryCache();
            services.AddSingleton(_secrets);
            services.AddDbContext<AppDbContext>(o => o.UseMySql(_connectionString, _serverVersion!));
            services.AddScoped<PermissionService>();
            Provider = services.BuildServiceProvider();
        }

        public async Task DisposeAsync()
        {
            Provider?.Dispose();
            if (string.IsNullOrEmpty(_connectionString)) return;
            var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
            await using var connection = new MySqlConnection(admin.ToString());
            await connection.OpenAsync();
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }

        public AppDbContext NewContext() => new(_options!, _secrets!);

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: أثرُ الاستيرادِ يُقاسُ على دفترٍ حيٍّ لا على ذاكرةٍ.";
        }
    }
}
