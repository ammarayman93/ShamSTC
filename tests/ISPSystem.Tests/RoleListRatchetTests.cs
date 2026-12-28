using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using ISPSystem.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

// بلا هذا السطرِ يبقى اسمُ الصنفِ في الجامعةِ مجرَّدًا، بينما الجردُ الذي يبنى عليه
// فلترُ الطبقاتِ يسألُ عن «ISPSystem.Tests.» أمامَه: حارسٌ نصيٌّ لا يلمسُ القاعدةَ،
// فطبقته «unit» لا «db».
namespace ISPSystem.Tests;

/// <summary>
/// حارسُ العدّادِ (المرحلةُ 4أ-1 من #15): القوائمُ النصيةُ `[Authorize(Roles = "…")]`
/// كانت تُقارَنُ بسمةِ الدورِ في الطلبِ، والكتالوجُ يمنحُ بالرمزِ — فكلُّ قائمةٍ تُترَكُ
/// بلا سببٍ بابٌ لا يُغلَقُ من شاشةِ الصلاحياتِ، وكلُّ قائمةٍ تُزادُ اتساعٌ لا يراهُ أحدٌ.
/// الحارسُ لا يملكُ مستخدمًا ولا توكنًا ولا قاعدةً، فيقرَأُ النصَّ كما يفعلُ حارسُ
/// الصلاحياتِ في هذا المستودعِ: رقمٌ ساقطٌ في متحكِّمٍ يُكتشَفُ في البناءِ لا بعدَ شهرٍ.
///
/// ثلاثةُ أمورٍ تُثبَتُ هنا، لا الأمرُ الرابعُ (سريانُ الرمزِ حيًّا) فهو في طبقةِ القاعدةِ:
/// ١) العدُّ لكلُّ ملفٍ على حدةٍ، لا المجموعُ فقط: نزولُ قائمةٍ من ملفٍ وصعودُ أختِها في
///    آخرَ مجموعٌهُ صفرٌ، وهو أخطرُ ما يُسرَقُ في مراجعةٍ سريعةٍ.
/// ٢) الأشكالُ الأربعةَ عشرَ المعروفةُ مقفلةٌ: تغييرٌ «بريءٌ» من «Admin,Accountant» إلى
///    «Admin,Accountant,Employee» يبقي العدَّ كما هو ويمنحُ موظفًا لم يكن يقرَعُ البابَ.
/// ٣) مصفوفةُ التكافؤِ (دستورُ المالكِ): لكلِّ بابٍ في سجلِّ التحويلِ مجموعةُ الأدوارِ
///    القديمةُ مسجَّلةٌ، والمجموعةُ الفاعلةُ اليومَ — نصًّا إن بقيَ النصُّ، أو حملةُ رمزِ
///    الكتالوجِ إن تحوَّلَ — يجبُ أن تساويَها حرفيًّا. فالتوسيعُ والتضييقُ كلاهما فشلٌ،
///    والبابُ الذي تُنزَعُ حراستهُ بلا رمزٍ فشلٌ لأنَّهُ يبقى مفتوحًا لكلِّ موظفٍ.
///
/// حدودُ الأمانةِ: العدُّ يقرَأُ النصَّ لا السلوكَ، فلا يُثبِتُ أنَّ الرفضَ ٤٠٣ ولا أنَّ
/// الإدارةَ تعبرُ — إثباتُ هذينِ على بوابةٍ محوَّلةٍ يكون باختبارِ قاعدةٍ لكلِّ ملفٍ على
/// نمطِ BellPermissionTests، ويُرسَلُ مع تحويلِ البابِ لا قبلَهُ.
/// </summary>
public sealed class RoleListRatchetTests
{
    // ==================== ١) العدُّ ====================

    /// <summary>
    /// القياسُ يومَ ٢٠٢٦-١٢-٢٦ بعدَ تحويلِ أبوابِ 4أ-2: مئةٌ واثنانِ وعشرونَ قائمةً في
    /// أربعةٍ وأربعينَ ملفًا. كانت مئةٌ وخمسًا وثلاثينَ في خمسةٍ وأربعينَ، فنقصَت ثلاثَ
    /// عشرةَ قائمةً بابًا واحدًا لكلَّ تحويلٍ بلا زيادةٍ ولا نقصانٍ. الثابتُ نفسُهُ جزءٌ من
    /// الإثباتِ لأنَّ مجموعَ الجدولِ يُقاسُ عليهِ، فلا يُقلَبُ جدولٌ كاملٌ بخطإِ نسخةٍ ولصقٍ.
    ///
    /// والزيادةُ الوحيدةُ بعدَ ذلكَ القياسِ بابٌ جديدٌ لا تحويلٌ: «PUT roles/{role}» في الطورِ
    /// السابعِ — قالبُ الدورِ صارَ يُكتَبُ من الشاشةِ، فحُصِرَ بالإدارةِ بحاجزَينِ كما حُصِرَ
    /// منحُ الموظفِ، لأنَّ يدًا تحملُ «users.manage» كانتْ تكتبُ لنفسِها دورًا فيه كلُّ شيءٍ.
    /// </summary>
    private const int LiteralRoleListsTotal = 123;

    /// <summary>ملفٌّ → كمُّ قوائمهِ. التساويُ صارمٌ في الاتجاهينِ: كلُّ تحويلٍ تعديلٌ مرئيٌّ في هذا الجدولِ.</summary>
    private static readonly Dictionary<string, int> LiteralRoleListsPerFile = new(StringComparer.Ordinal)
    {
        ["ClientsController.cs"] = 13,
        ["MikroTikController.cs"] = 9,
        ["RadiusController.cs"] = 8,
        ["PlansController.cs"] = 1,
        ["CashBoxesController.cs"] = 6,
        ["MikroTikDevicesController.cs"] = 6,
        ["MikroTikDiscoveryController.cs"] = 6,
        ["BranchesController.cs"] = 5,
        ["MaterialsController.cs"] = 5,
        ["InvoicesController.cs"] = 4,
        ["QuotationsController.cs"] = 4,
        ["SettlementsController.cs"] = 4,
        ["StockController.cs"] = 2,
        ["SubscriptionsController.cs"] = 4,
        ["WarehousesController.cs"] = 2,
        ["AccountsController.cs"] = 3,
        ["ExpensesController.cs"] = 3,
        ["FinancialController.cs"] = 3,
        ["MikroTikProfilesController.cs"] = 3,
        ["ProductsController.cs"] = 3,
        ["ClientIdentityController.cs"] = 2,
        ["PaymentsController.cs"] = 2,
        ["PurchaseInvoicesController.cs"] = 2,
        ["PurchasesController.cs"] = 1,
        ["ReportsController.cs"] = 1,
        ["SalesInvoicesController.cs"] = 2,
        ["AccountingController.cs"] = 1,
        ["AnalyticsController.cs"] = 1,
        ["AuthController.cs"] = 1,
        ["DeviceControlController.cs"] = 1,
        ["LedgerImportController.cs"] = 1,
        ["NetworkInventoryController.cs"] = 1,
        ["PermissionsController.cs"] = 2,
        ["PtpLinksController.cs"] = 1,
        ["ResellersController.cs"] = 1,
        ["SalesController.cs"] = 1,
        ["SchemaStatusController.cs"] = 1,
        ["SecretsController.cs"] = 1,
        ["SubscriberImportController.cs"] = 1,
        ["SubscriberOverviewController.cs"] = 1,
        ["SystemSettingsController.cs"] = 1,
        ["TestController.cs"] = 1,
        ["TicketsController.cs"] = 1,
        ["UsersController.cs"] = 1,
    };

    /// <summary>
    /// الأشكالُ الأربعةَ عشرَ التي وجدها الجردُ. القائمةُ مغلقةٌ بالعضويةِ لا بالعدِّ:
    /// شكلٌ جديدٌ ولو كانَ أقصرَ يُسألُ عنهُ صاحبُهُ، لا عن عددِ الأسطرِ.
    /// </summary>
    private static readonly HashSet<string> KnownRoleListShapes = new(StringComparer.Ordinal)
    {
        "Admin",
        "Admin,Accountant",
        "Admin,Accountant,Employee",
        "Admin,Support",
        "Admin,Employee",
        "Admin,Technician",
        "Admin,Support,Employee",
        "Admin,Accountant,Support,Employee,Client",
        "Admin,Support,SalesPerson,Employee",
        "Admin,Support,Accountant",
        "Admin,Employee,Support,Technician",
        "Admin,Accountant,SalesPerson,Employee",
        "Admin,Accountant,Employee,Support",
        "Admin,Accountant,Employee,SalesPerson,Support",
    };

    [Fact]
    public void LiteralRoleLists_PerFileCount_IsTheMeasuredBaseline()
    {
        Assert.Equal(LiteralRoleListsTotal, LiteralRoleListsPerFile.Values.Sum());

        var live = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Controllers"), "*.cs"))
        {
            // التعليقاتُ خارجَ العدِّ: هذا المستودعُ يشرحُ نفسهُ بالعربيةِ، وشرحٌ يذكرُ
            // صيغةَ الحرسِ ليسَ بابًا في الشيفرةِ.
            var n = Regex.Matches(StripComments(File.ReadAllText(file)), @"\[Authorize\(\s*Roles\s*=\s*""").Count;
            if (n > 0) live[Path.GetFileName(file)] = n;
        }

        Assert.True(live.Count > 30, $"لم تُقرأِ المتحكِّماتُ كما يُفترضُ ({live.Count} ملفًا فيه قوائمَ).");

        var drift = live
            .Where(kv => LiteralRoleListsPerFile.GetValueOrDefault(kv.Key) != kv.Value)
            .Select(kv => $"{kv.Key}: الجدولُ {LiteralRoleListsPerFile.GetValueOrDefault(kv.Key)} والشجرةُ {kv.Value}")
            .Concat(LiteralRoleListsPerFile.Keys.Where(f => !live.ContainsKey(f))
                .Select(f => $"{f}: الجدولُ يقولُ {LiteralRoleListsPerFile[f]} والشجرةُ لا قائمةَ فيها"))
            .ToList();

        Assert.True(drift.Count == 0,
            "انحرافٌ بينَ خطِّ الأساسِ والشجرةِ. التحويلُ المسموحُ ينزِلُ بالعددِ فيُحدَّثُ الجدولُ مع دليلِ البابِ المحوَّلِ، " +
            "والزيادةُ اتساعُ صلاحياتٍ تُراجَعُ قبلَ أن تُلتزَم:" +
            Environment.NewLine + string.Join(Environment.NewLine, drift));
    }

    [Fact]
    public void LiteralRoleLists_NoShapeOutsideTheKnownFourteen()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Controllers"), "*.cs"))
        {
            var code = StripComments(File.ReadAllText(file));
            var where = Path.GetFileName(file);
            foreach (Match m in Regex.Matches(code, @"\[Authorize\(\s*Roles\s*=\s*""([^""]*)"""))
            {
                var line = code[..m.Index].Count(c => c == '\n') + 1;
                if (!KnownRoleListShapes.Contains(m.Groups[1].Value))
                    offenders.Add($"{where}:{line} → \"{m.Groups[1].Value}\"");
            }
        }

        Assert.True(offenders.Count == 0,
            "قائمةُ أدوارٍ لا عهدَ للجردِ بها: عدُّ الأسطرِ لا يُمسُّ، لكنَّ مجموعةَ من يقرَعُ البابَ تبدَّلت:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    // ==================== ٢) الأبوابُ المحميَّةُ ====================

    /// <summary>
    /// يدٌ يمنحُ الصلاحياتِ بيدٍ تحملُها: هذهِ الأبوابُ الثلاثةُ مزدوجةُ الحرسِ بالعمدِ (رمزُ
    /// «users.manage» + سمةُ الإدارةِ)، لأنَّ موظفًا بالرمزِ كانَ يستطيعُ أن يمنحَ نفسَهُ أيَّ
    /// كودٍ في الكتالوجِ — ومن يكتبُ قالبَ دورٍ يكتبُهُ لكلِّ حاملٍ لا لصاحبِهِ وحدَهُ.
    /// لا يمسُّها تحويلٌ ولا «تنظيفٌ».
    /// </summary>
    [Theory]
    [InlineData("UsersController.cs", "Create", "users.manage")]
    [InlineData("PermissionsController.cs", "SetUserPermissions", "users.manage")]
    [InlineData("PermissionsController.cs", "SetRolePermissions", "users.manage")]
    public void DoubleGuardedDoors_KeepBothTheCodeAndTheAdminClaim(string file, string action, string code)
    {
        var block = GuardBlock(file, MethodAnchor(action));

        OrdinalText.Has($"[HasPermission(\"{code}\")]", block, $"{file}.{action}");
        OrdinalText.Has("[Authorize(Roles = \"Admin\")]", block, $"{file}.{action}");
    }

    /// <summary>
    /// سعرُ الصرفِ بيدِ الإدارةِ وحدَها (ركيزةُ المالكِ ج): الكتابةُ لا تُحمى بحاجزِ
    /// المستوىِ وحدهُ إن صارَ أوسعَ، فيُقرَأُ الحاجزانِ معًا — سمةُ الإدارةِ على الصنفِ،
    /// ولا قائمةَ أدوارَ على فعلِ التسجيلِ تُرخيهِ.
    /// </summary>
    [Fact]
    public void ExchangeRateWrite_IsStillAdminOnly()
    {
        var block = GuardBlock("AccountingController.cs", ClassAnchor("AccountingController"));
        OrdinalText.Has("[Authorize(Roles = \"Admin\")]", block, "AccountingController (class)");

        var rate = GuardBlock("AccountingController.cs", MethodAnchor("PostExchangeRate"));
        OrdinalText.Lacks("Roles =", rate, "AccountingController.PostExchangeRate");
        OrdinalText.Lacks("AllowAnonymous", rate, "AccountingController.PostExchangeRate");
        OrdinalText.Lacks("HasPermission", rate, "AccountingController.PostExchangeRate");
    }

    /// <summary>
    /// عقدُ بوابةِ العميلِ: قائمتانِ فقط في الخلفيةِ تسمّيانِ «Client»، وهما فاتورةٌ
    /// بصيغةٍ وبِ PDF. تحويلُ أيِّ بابٍ لا يمسُّهُما، ولو مسَّهُما فعدُّ الملفينِ في
    /// جدولِ الخطِّ الأساسِ يصرخُ — وهذا يُثبِتُهُ صراحةً لأنَّ المالكِ شرطهُ «عدمُ
    /// تغييرِ عقودِ العميلِ».
    /// </summary>
    [Fact]
    public void ClientBearingRoleLists_AreExactlyTheTwoInvoiceDoors()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Controllers"), "*.cs"))
        {
            var code = StripComments(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(code, @"\[Authorize\(\s*Roles\s*=\s*""([^""]*)"""))
            {
                if (!Roles(m.Groups[1].Value).Contains("Client", StringComparer.Ordinal)) continue;
                found.Add($"{Path.GetFileName(file)}:{code[..m.Index].Count(c => c == '\n') + 1}");
            }
        }

        // المقارنةُ مجموعةٌ لا متتاليةٌ: «:102» يسبقُ «:65» ترتيبيةً، والفرقُ بينَ البابَينِ
        // سطرُ كتابةٍ لا رقمٌ — الترتيبُ هنا يُفشِلُ اختبارًا صحيحًا.
        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            "InvoicesController.cs:65",
            "InvoicesController.cs:102",
        };

        Assert.True(expected.SetEquals(found),
            "بابُ العميلِ تحرَّكَ أو تكاثَرَ. المتوقعُ [" + string.Join(", ", expected) + "] والواقعُ [" +
            string.Join(", ", found) + "]");

        Assert.DoesNotContain(LedgerDoors, d => Roles(d.RecordedRoles).Contains("Client", StringComparer.Ordinal));
    }

    // ==================== ٣) منحُ الكتالوجِ ====================

    /// <summary>خمسةُ قوالبَ لا سادسَ: الإدارةُ تتجاوزُ فلا قالبَ لها، والعميلُ لا دورَ لهُ هنا.</summary>
    private static readonly string[] ApprovedTemplates = { "Employee", "Support", "Accountant", "Technician", "SalesPerson" };

    /// <summary>حجمُ كلِّ قالبٍ يومَ القياسِ (المجموعُ ١١٧ منحًا). الزيادةُ اتساعٌ، والنزولُ قرارٌ يُذكَرُ سببُهُ.</summary>
    private static readonly Dictionary<string, int> GrantCountBaseline = new(StringComparer.Ordinal)
    {
        ["Employee"] = 30,
        ["Support"] = 29,
        ["Accountant"] = 50,
        ["Technician"] = 7,
        ["SalesPerson"] = 1,
    };

    [Fact]
    public void CatalogGrants_AreExactlyTheFiveApprovedTemplates()
    {
        var grants = SeedGrants();

        Assert.Equal(ApprovedTemplates.OrderBy(r => r, StringComparer.Ordinal),
            grants.Keys.OrderBy(r => r, StringComparer.Ordinal));

        Assert.DoesNotContain("Admin", grants.Keys, StringComparer.Ordinal);
        Assert.DoesNotContain("Client", grants.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void CatalogGrants_PerTemplateSize_IsTheMeasuredBaseline()
    {
        var grants = SeedGrants();
        Assert.Equal(GrantCountBaseline.Values.Sum(), grants.Values.Sum(c => c.Count));

        // التساويُ لا «الأكبرُ من»: قالبٌ زادَ سطرُهُ ونقصَ آخرَ عددُهُ ثابتٌ، فلا يُطالَبُ
        // الحارسُ بعدِّ الأكوادِ حرفًا حرفًا — الشجرةُ الملتزَمةُ تُراجَعُ سطرًا سطرًا.
        var changed = new List<string>();
        foreach (var kv in grants)
        {
            var baseline = GrantCountBaseline.GetValueOrDefault(kv.Key);
            if (kv.Value.Count == baseline) continue;
            changed.Add($"{kv.Key}: كانَ {baseline} منحًا وصارَ {kv.Value.Count}");
        }

        Assert.True(changed.Count == 0,
            "تغيَّرَ منحُ قالبٍ في الكتالوجِ، وكلُّ زيادةٍ فيهِ صلاحياتٌ جديدةٌ لم تكن بيدِ أحدٍ:" +
            Environment.NewLine + string.Join(Environment.NewLine, changed));
    }

    // ==================== ٤) مصفوفةُ التكافؤِ ====================

    /// <summary>
    /// بابٌ مُصرَّحٌ بتحويلِهِ: «RecordedRoles» هي ما كانَ يقرَعُهُ يومَ قُرِّرَتِ المرحلةُ،
    /// و«Code» رمزُ الكتالوجِ الذي سيحلُّ محلَّها. السجلُّ هو أثرُ القرارِ، فبابٌ خارجَهُ
    /// لا يُحوَّلُ، ودخولُ بابٍ جديدٍ إليهِ قرارُ المالكِ لا اجتهادُ الحارسِ. وهي داخليةٌ
    /// لأنَّ مصفوفةَ التكافؤِ الحيَّةَ (ConvertedDoorParityTests) تُعيدُ استعمالَ السجلِّ
    /// نفسِهِ على القاعدةِ الرميةِ: جدولٌ واحدٌ للقرارِ، طبقتانِ تقرأانِهِ.
    /// </summary>
    internal sealed record Door(string File, string Anchor, string RecordedRoles, string Code);

    internal static readonly Door[] LedgerDoors =
    {
        // Admin وحدَهُ → رمزٌ لا يمنحُ أحدًا فيُغلَقُ البابُ بيدِ الإدارةِ وحدها.
        new("BackupController.cs", "class:BackupController", "Admin", "backup.manage"),

        // Admin وحدَهُ في المخزونِ: مطابقةُ الجردِ لا ينقلُها إلا يدٌ تعرفُ ما تفعلُ.
        new("StockController.cs", "method:Reconcile", "Admin", "stock.reconcile"),

        // Admin,Accountant,Employee = حملةُ «stock.transfer» + الإدارةُ المتجاوزةُ.
        new("StockController.cs", "method:Transfer", "Admin,Accountant,Employee", "stock.transfer"),

        // الباقاتُ ستةُ أبوابَ للإدارةِ: رمزٌ واحدٌ يجمعُها ولا يوسِّعُها.
        new("PlansController.cs", "method:Create", "Admin", "plans.manage"),
        new("PlansController.cs", "method:Update", "Admin", "plans.manage"),
        new("PlansController.cs", "method:Move", "Admin", "plans.manage"),
        new("PlansController.cs", "method:SetActive", "Admin", "plans.manage"),
        new("PlansController.cs", "method:Delete", "Admin", "plans.manage"),
        new("PlansController.cs", "method:UnifyClients", "Admin", "plans.manage"),

        // المستودعاتُ والمشترياتُ والتقريرُ العامُ: المحاسبُ كانَ يقرَعُ، ويقرَعُ.
        new("WarehousesController.cs", "method:Create", "Admin,Accountant", "warehouses.manage"),
        new("WarehousesController.cs", "method:Update", "Admin,Accountant", "warehouses.manage"),
        new("PurchasesController.cs", "method:Delete", "Admin,Accountant", "purchases.manage"),
        new("ReportsController.cs", "class:ReportsController", "Admin,Accountant", "reports.view"),
    };

    [Fact]
    public void ConversionLedger_IsTheThirteenApprovedDoors()
    {
        Assert.Equal(13, LedgerDoors.Length);
        Assert.Equal(
            new[] { "backup.manage", "plans.manage", "purchases.manage", "reports.view", "stock.reconcile", "stock.transfer", "warehouses.manage" },
            LedgerDoors.Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToArray());

        var catalog = CatalogCodes();
        var missing = LedgerDoors.Where(d => !catalog.Contains(d.Code))
            .Select(d => $"{d.File}.{d.Anchor} → {d.Code}")
            .ToList();

        // رمزٌ ليسَ في الكتالوجِ لا يمنحُهُ دورٌ أبدًا: البابُ ينغلِقُ على الإدارةِ وحدَها،
        // فيُغلَقُ على محاسبٍ كانَ يقرَعُهُ — اتساعٌ عكسيٌّ لا يراهُ أحدٌ.
        Assert.True(missing.Count == 0,
            "أكوادٌ في سجلِّ التحويلِ لا وجودَ لها في الكتالوجِ:" +
            Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    /// <summary>
    /// التكافؤُ في الاتجاهينِ: من يقرَعُ البابَ اليومَ (نصًّا أو رمزًا) هو من كانَ يقرَعُهُ
    /// بالأمسِ حرفيًّا. لا موظفٌ يدخلُ لم يكن داخلًا، ولا موظفٌ يُخرَجُ وهو يعملُ.
    /// </summary>
    [Fact]
    public void ConversionLedger_EveryDoor_StillGuardsTheRolesItGuardedBefore()
    {
        var grants = SeedGrants();
        var failures = new List<string>();

        foreach (var door in LedgerDoors)
        {
            var expected = Roles(door.RecordedRoles);
            var block = GuardBlock(door.File, door.Anchor);

            var literal = Regex.Matches(block, @"\[Authorize\(\s*Roles\s*=\s*""([^""]*)""")
                .Select(m => m.Groups[1].Value).ToList();
            var codes = Regex.Matches(block, @"\[HasPermission\(\s*""([^""]+)""\s*\)\]")
                .Select(m => m.Groups[1].Value).ToList();

            if (literal.Count == 0 && codes.Count == 0)
            {
                failures.Add($"{door.File}:{door.Anchor} لا قائمةَ ولا رمزَ — البابُ بلا حارسٍ، لكلِّ موظفٍ يعبرُ.");
                continue;
            }

            // لم يتحوَّلْ بعدَ: القائمةُ نفسُها هي العقدُ، وأيُّ تغييرٍ فيها توسيعٌ أو تضييقٌ.
            foreach (var list in literal)
            {
                if (!SetsEqual(Roles(list), expected))
                    failures.Add($"{door.File}:{door.Anchor} القائمةُ \"{list}\" ≠ ما كانَ \"{door.RecordedRoles}\".");
            }

            // تحوَّلَ (أو يُحوَّلُ): حملةُ الرمزِ + الإدارةُ المتجاوزةُ = نفسُ الأيدي.
            foreach (var code in codes)
            {
                // حملةُ الرمزِ هم الأدوارُ التي يذكرُها قالبُ المنحِ لا مفتاحٌ في القاموسِ:
                // «grants» دورٌ ← أكوادُهُ، فالاتجاهُ معكوسٌ، ومن يقرؤهُ كما يُقرأُ المفتاحُ
                // يرى بابًا لا يفتحُ لأحدٍ مهما كانَ منحُهُ واسعًا.
                var holders = grants.Where(kv => kv.Value.Contains(code, StringComparer.Ordinal))
                    .Select(kv => kv.Key)
                    .ToHashSet(StringComparer.Ordinal);
                holders.Add("Admin");
                if (!SetsEqual(holders, expected))
                {
                    var extra = holders.Where(r => !expected.Contains(r, StringComparer.Ordinal)).OrderBy(r => r, StringComparer.Ordinal);
                    var lost = expected.Where(r => !holders.Contains(r, StringComparer.Ordinal)).OrderBy(r => r, StringComparer.Ordinal);
                    failures.Add($"{door.File}:{door.Anchor} رمزُ \"{code}\" يعطي [{string.Join(",", holders)}] بدلَ " +
                                 $"[{door.RecordedRoles}] — زيادةٌ [{string.Join(",", extra)}] ونقصٌ [{string.Join(",", lost)}].");
                }

                // البابُ المُغلَقُ برمزٍ يجبُ أن يبقى بيدِ الإدارةِ: لا بوابةٌ تُغلَقُ على مالكِ النظامِ.
                if (!holders.Contains("Admin", StringComparer.Ordinal))
                    failures.Add($"{door.File}:{door.Anchor} الإدارةُ لا تعبرُ رمزَ \"{code}\".");
            }
        }

        Assert.True(failures.Count == 0,
            "خرقُ مبدأِ التكافؤِ الأمنيِّ:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// السجلُّ قرارٌ لا وعدٌ: لكلِّ بابٍ فيه رمزُ الكتالوجِ على حارسِهِ، ولا قائمةَ أدوارٍ
    /// نصيَّةً على ذلكَ البابِ. بلا هذا الشرطِ يبقى الحارسُ أخضرَ على بابٍ لم يُحوَّلْ بعدُ
    /// لأنَّ قائمتَهُ النصيَّةَ تساوي نفسَها، فيُقرَأُ السجلُّ نجاحًا وهو انتظارٌ.
    /// </summary>
    [Fact]
    public void ConversionLedger_EveryDoor_IsGuardedByItsCodeAlone()
    {
        foreach (var door in LedgerDoors)
        {
            var block = GuardBlock(door.File, door.Anchor);
            var where = $"{door.File}:{door.Anchor}";

            OrdinalText.Has($"[HasPermission(\"{door.Code}\")]", block, where);
            OrdinalText.Lacks("[Authorize(Roles =", block, where);
        }
    }

    /// <summary>
    /// الشجرةُ تُقرَأُ نصًّا، والبناءُ يخرِجُ ما فُسِّرَ: وسمٌ على فعلٍ لا يُبنى عليهِ، أو
    /// رمزٌ كُتِبَ في شرحٍ لا في سطرٍ، يبقيانِ أخضرَ في الحارسِ النصيِّ ومفتوحَ السلوكِ.
    /// فالتكرارُ هنا على الصنفِ المحوَّلِ لا على ملفِهِ، بقراءةِ «CustomAttributeData»:
    /// حقولُ الحاجزِ خاصَّةٌ فلا تُقرَأُ من نسخةٍ محقَّنةٍ، والقراءةُ بلا تخصيصٍ لا تُوقِعُ
    /// أثرًا جانبيًّا ولا تُحمِّلُ صنفًا لا يحتاجُهُ الاختبارُ.
    /// </summary>
    [Fact]
    public void ConversionLedger_EveryDoor_IsCompiledWithItsCode()
    {
        var assembly = typeof(HasPermissionAttribute).Assembly;
        var failures = new List<string>();

        // مفتاحُ اليقظةِ: العينُ التي لا تُبصرُ قائمةً نصيَّةً في بابٍ لم يُحوَّلْ لا تشهدُ
        // بغيابِها في بابٍ حُوِّلَ — فذاكَ شهادةٌ عمياءُ لا براءةٌ. والمحاسبةُ خارجَ السجلِّ
        // بقائمتِها كما هي، فهي الشاهدُ الحيُّ على أنَّ القراءةَ تقرأُ.
        var unconverted = CompiledType(assembly, "AccountingController.cs");
        if (unconverted is null)
            failures.Add("مفتاحُ اليقظةِ: الصنفُ AccountingController غيرُ مقروءٍ في جامعةِ البناءِ.");
        else if (!CustomAttributeData.GetCustomAttributes(unconverted)
                     .SelectMany(AuthorizeRoles).Any(r => !string.IsNullOrEmpty(r)))
            failures.Add("مفتاحُ اليقظةِ: قائمةُ أدوارِ AccountingController لم تُقرَأْ، " +
                         "فكلُّ «لا أدوارَ» في السجلِّ مبنيةٌ على عينٍ عمياءَ.");

        foreach (var door in LedgerDoors)
        {
            var where = $"{door.File}:{door.Anchor}";
            var type = CompiledType(assembly, door.File);
            if (type is null)
            {
                failures.Add($"{where} الصنفُ المحوَّلُ غيرُ موجودٍ في جامعةِ البناءِ.");
                continue;
            }

            var memberAttributes = new List<CustomAttributeData>();
            memberAttributes.AddRange(CustomAttributeData.GetCustomAttributes(type));

            if (door.Anchor.StartsWith("method:", StringComparison.Ordinal))
            {
                var actions = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Where(m => string.Equals(m.Name, door.Anchor[7..], StringComparison.Ordinal))
                    .ToList();
                if (actions.Count != 1)
                {
                    failures.Add($"{where} الأفعالُ المحقَّنةُ بهذا الاسمِ {actions.Count} لا واحدًا، فبابُ السجلِّ مبهمٌ.");
                    continue;
                }

                memberAttributes = CustomAttributeData.GetCustomAttributes(actions[0]).ToList();
            }

            var codes = memberAttributes.SelectMany(PermissionCodes).ToList();
            if (!codes.Contains(door.Code, StringComparer.Ordinal))
                failures.Add($"{where} الرمزُ «{door.Code}» ليس في الحاجزِ المحوَّلِ، والواقعُ [{string.Join(",", codes)}].");

            // على البابِ نفسِهِ لا يجوزُ أن يبقى نصُّ أدوارٍ: الازدواجُ يعني أنَّ الرمزَ
            // زينةٌ وأنَّ القائمةَ هي الحاكمةُ، فتعودُ الشاشةُ عمياءَ عن قرارِ المنحِ.
            var roles = memberAttributes.SelectMany(AuthorizeRoles).ToList();
            if (roles.Any(r => !string.IsNullOrEmpty(r)))
                failures.Add($"{where} قائمةُ أدوارٍ نصيَّةٌ باقيةٌ على البابِ المحوَّلِ: [{string.Join(",", roles)}].");

            // الحارسُ الأولُ (سياسةٌ أو قائمةٌ على الصنفِ) يمنعُ توكنَ بوابةِ العميلِ قبلَ
            // أن يُسألَ الكتالوجُ، وهو شرطُ بقاءِ عقدِ «Client» كما كانَ في #368.
            var typeGuards = CustomAttributeData.GetCustomAttributes(type)
                .SelectMany(a => PermissionCodes(a).Concat(AuthorizeRoles(a).Select(r => r ?? ""))).ToList();
            var staffPolicy = CustomAttributeData.GetCustomAttributes(type)
                .Any(a => a.AttributeType == typeof(AuthorizeAttribute) &&
                          a.NamedArguments.Any(n => n.MemberName == nameof(AuthorizeAttribute.Policy) &&
                                                   string.Equals(n.TypedValue.Value as string, "Staff", StringComparison.Ordinal)));
            if (!staffPolicy && !typeGuards.Any(g => !string.IsNullOrEmpty(g)))
                failures.Add($"{where} الصنفُ {type.Name} بلا سياسةِ «Staff» ولا حارسٍ: بابُ العميلِ يسبقُ الكتالوجَ.");
        }

        Assert.True(failures.Count == 0,
            "البابُ المحوَّلُ لم يُبنَ كما يقرؤُهُ الحارسُ النصيُّ:" + Environment.NewLine +
            string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// كلُّ بابٍ في السجلِّ يقفُ خلفَ سياسةِ «Staff» أو خلفِ حاجزِ الأدوارِ النصيِّ: رمزٌ
    /// وحدهُ لا يمنعُ توكنَ بوابةِ العميلِ إن نُسِيَ الحاجزُ الأصليُّ، والجرسُ في #368
    /// أُغلِقَ على هذا الترتيبِ نفسِهِ (سياسةٌ ثم رمزٌ).
    /// </summary>
    [Fact]
    public void ConversionLedger_EveryFile_StillRefusesTheClientPortal()
    {
        foreach (var file in LedgerDoors.Select(d => d.File).Distinct(StringComparer.Ordinal))
        {
            var block = GuardBlock(file, ClassAnchor(Path.GetFileNameWithoutExtension(file)));
            var hasStaffPolicy = block.Contains("[Authorize(Policy = \"Staff\")]", StringComparison.Ordinal);
            var hasRoleList = Regex.IsMatch(block, @"\[Authorize\(\s*Roles\s*=\s*""");

            Assert.True(hasStaffPolicy || hasRoleList,
                $"{file} لا سياسةَ «Staff» على الصنفِ ولا قائمةَ أدوارٍ: بابُ العميلِ مفتوحٌ قبلَ أن يُسألَ الكتالوجُ.");
        }
    }

    // ==================== الأداةُ ====================

    /// <summary>
    /// الصنفُ المحوَّلُ كما بناهُ الإطارُ: اسمُ الملفِ لا يُغني عن مساحةِ الأسماءِ، فبابانِ
    /// في «ISPSystem.Controllers» و«ISPSystem.backend.Controllers» قد يتشابهانِ اسمًا.
    /// </summary>
    private static Type? CompiledType(Assembly assembly, string file)
    {
        var source = File.ReadAllText(RepoFile("Controllers", file));
        var ns = Regex.Match(source, @"^[ \t]*namespace\s+([A-Za-z0-9_.]+)", RegexOptions.Multiline).Groups[1].Value;
        return assembly.GetType($"{ns}.{Path.GetFileNameWithoutExtension(file)}", throwOnError: false);
    }

    /// <summary>«params string[]» في الحاجزِ: وسيطُ التخصيصِ يلفُّها قائمةً أو يُبقيها حرفًا واحدًا.</summary>
    private static IEnumerable<string> PermissionCodes(CustomAttributeData attribute)
    {
        if (attribute.AttributeType != typeof(HasPermissionAttribute)) return Array.Empty<string>();
        return attribute.ConstructorArguments.SelectMany(Flat);

        static IEnumerable<string> Flat(CustomAttributeTypedArgument arg) =>
            arg.Value switch
            {
                ReadOnlyCollection<CustomAttributeTypedArgument> list => list.Select(i => (string) i.Value!),
                string s => new[] { s },
                _ => Array.Empty<string>(),
            };
    }

    /// <summary>قوائمُ الأدوارِ النصيَّةُ على وسمِ «Authorize»: الحجةُ المسماةُ لا الموضعِيَّةُ.</summary>
    private static IEnumerable<string?> AuthorizeRoles(CustomAttributeData attribute)
    {
        if (attribute.AttributeType != typeof(AuthorizeAttribute)) return Array.Empty<string?>();
        return attribute.NamedArguments
            .Where(n => n.MemberName == nameof(AuthorizeAttribute.Roles))
            .Select(n => (string?) n.TypedValue.Value);
    }

    private static string MethodAnchor(string action) => "method:" + action;

    private static string ClassAnchor(string className) => "class:" + className;

    /// <summary>أسطرُ الوسومِ التي تسبقُ إعلانَ الصنفِ أو الطريقةِ، بعدَ حذفِ التعليقاتِ.</summary>
    private static string GuardBlock(string file, string anchor)
    {
        var source = StripComments(File.ReadAllText(RepoFile("Controllers", file)));
        var lines = source.Split('\n');

        int DeclIndex(string pattern) =>
            Array.FindIndex(lines, l => Regex.IsMatch(l, pattern));

        var index = anchor.StartsWith("method:", StringComparison.Ordinal)
            ? DeclIndex($@"public\s+(?:async\s+)?(?:Task<[^()]*>|IActionResult)\s+{Regex.Escape(anchor[7..])}\s*\(")
            : DeclIndex($@"class\s+{Regex.Escape(anchor[6..])}\b");

        Assert.True(index >= 0, $"لم يُعثر على \"{anchor}\" في {file}: تغيَّرَ اسمُ الفعلِ أو الصنفِ، فسِجلُّ التحويلِ يسمّي بابًا لا وجودَ له.");

        var collected = new List<string>();
        for (var i = index - 1; i >= 0; i--)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0) continue;
            if (!trimmed.StartsWith("[", StringComparison.Ordinal)) break;
            collected.Insert(0, trimmed);
        }

        Assert.True(collected.Count > 0, $"لا وسومَ قبلَ \"{anchor}\" في {file}: انقلبَ ترتيبُ الإعلانِ أو سُرِقَ الحارسُ.");
        return string.Join("\n", collected);
    }

    private static HashSet<string> Roles(string commaSeparated) =>
        new(commaSeparated.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.Ordinal);

    private static bool SetsEqual(HashSet<string> a, HashSet<string> b) => a.SetEquals(b);

    /// <summary>«[\"Role\"] = new[] { \"code\", … }» في قالبِ المنحِ، بلا وسومِ الصنفِ ولا شروحٍ.</summary>
    private static Dictionary<string, HashSet<string>> SeedGrants()
    {
        var source = StripComments(File.ReadAllText(RepoFile("PermissionSeed.cs")));
        var block = Regex.Match(source, @"DesiredRoleGrants\(\)\s*=>\s*new[^{]*\{(?<body>.*)", RegexOptions.Singleline);
        Assert.True(block.Success, "لم تُقرأْ قالبُ المنحِ من الكتالوجِ.");

        var found = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (Match role in Regex.Matches(block.Groups["body"].Value,
                     @"\[""(?<role>[A-Za-z]+)""\]\s*=\s*new[^{]*\{(?<codes>[^}]*)\}"))
        {
            var codes = Regex.Matches(role.Groups["codes"].Value, @"""(?<c>[a-z_][a-z0-9_]*(?:\.[a-z0-9_]+)+)""")
                .Select(m => m.Groups["c"].Value);
            found[role.Groups["role"].Value] = new HashSet<string>(codes, StringComparer.Ordinal);
        }

        Assert.Equal(5, found.Count);
        Assert.Contains("SalesPerson", found.Keys, StringComparer.Ordinal);
        return found;
    }

    private static HashSet<string> CatalogCodes()
    {
        var source = StripComments(File.ReadAllText(RepoFile("PermissionSeed.cs")));
        return Regex.Matches(source, @"\bP\(\s*""([^""]+)""")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        if (!File.Exists(candidate)) throw new FileNotFoundException($"لم يُعثر على {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }

    /// <summary>
    /// التعليقاتُ خارجَ النصِّ: الشرحُ بالعربيةِ يذكرُ صيغَ الحرسِ كثيرًا، ولو عدَّها
    /// الماسحُ لأصبحَ كلُّ تعديلٍ في شرحٍ انحرافًا في العدُّ. الأسطرُ تبقى فيبقى رقمُ
    /// السطرِ في رسالةِ الفشلِ دالًاّ.
    /// </summary>
    private static string StripComments(string source)
    {
        var kept = new StringBuilder(source.Length);
        var i = 0;
        var quote = '\0';
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';

            if (quote != '\0')
            {
                kept.Append(c);
                if (c == '\\' && next != '\0')
                {
                    kept.Append(next);
                    i += 2;
                    continue;
                }

                if (c == quote) quote = '\0';
                i++;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                quote = c;
                kept.Append(c);
                i++;
                continue;
            }

            if (c == '/' && next == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
            }
            else if (c == '/' && next == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n') kept.Append('\n');
                    i++;
                }

                i += 2;
            }
            else
            {
                kept.Append(c);
                i++;
            }
        }

        return kept.ToString();
    }
}
