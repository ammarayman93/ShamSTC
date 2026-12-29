using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

// بلا هذا السطرِ يبقى اسمُ الصنفِ في الجامعةِ مجرَّدًا، بينما الجردُ الذي يبنى عليهِ
// فلترُ الطبقاتِ يسألُ عن «ISPSystem.Tests.» أمامَهُ: ستُّ حواجزَ تُنجَزُ في التشغيلِ
// الكاملِ وحدهُ ولا تمسُّها «quick» ولا «db»، والبناءُ أخضرُ والحارسُ نائمٌ.
namespace ISPSystem.Tests;

/// <summary>
/// الصفحةُ الرئيسيةُ في هذا النظامِ مركزٌ لا نافذةٌ على الشركةِ كلِّها: المالكُ طلبَ
/// صراحةً ألّا يُجمَعَ للموظفِ المقيَّدِ رقمٌ على مستوى النظامِ كلِّه. الحارسُ لا يملكُ
/// مستخدماً ولا توكنًا ولا قاعدةً، فيقرَأُ النصَّ — وهي نفسُ طريقةِ حارسِ الصلاحياتِ
/// في هذا المستودعِ: رقمٌ ساقطٌ في شاشةٍ يُكتشَفُ في البناءِ لا عندِ المحاسبِ بعدَ شهرٍ.
///
/// الشقُّ الثاني عقدُ الفاعلِ في الدفاترِ الثلاثةِ (الفواتيرُ والاشتراكاتُ والدفعاتُ):
/// الحقلُ والشرطُ لا يُستنتَجانِ من سلوكٍ بلا قاعدةٍ، بل يُمنَعُ أن يختفيا لأنَّ أحداً
/// أعادَ كتابةَ الاستعلامِ براحةٍ، ولا يسقطانِ لأنَّ مسارَ إنشاءٍ جديداً نسيَ اليدَ.
/// </summary>
public sealed class DashboardScopeGuardTests
{
    /// <summary>
    /// الأرقامُ التي تُقرأُ من جدولٍ بلا واسطةِ نطاقٍ مسموحٌ بها هنا بشرطٍ واحدٍ:
    /// أن يبقى سببُها مكتوباً. قائمةٌ مفتوحةٌ بلا سببٍ = ثغرةٌ مُصرَّحٌ لها بالتراجع.
    /// </summary>
    private static readonly Dictionary<string, string> NamedExceptions = new(StringComparer.Ordinal)
    {
        ["Products"] = "رفٌّ واحدٌ في القاعدةِ بلا مركزٍ",
        // جدولُ الأسماءِ لا دفترُ مالٍ ولا رفٌّ: القراءةُ الوحيدةُ في اللوحةِ ربطٌ داخلَ
        // استعلامٍ محصورٍ سلفاً، وصورتُها مرصودةٌ بالحارسِ الذي بعدَها لا هنا.
        ["Users"] = "اسمُ الفاعلِ يُقرَأُ من صفٍّ",
    };

    private static readonly string[] ScopeMarkers =
    {
        ".Filter(", ".FilterByClient(", ".FilterOptionalClient(",
        ".FilterLoaded(", ".ScopedClientIds(", "ids.Contains(",
    };

    [Fact]
    public void DashboardSections_EveryTableRead_IsScopedOrNamed()
    {
        var code = StripComments(Read("Controllers/DashboardController.cs"));

        // الماسحُ الذي لا يجدُ شيئاً أخضرُ من ماسحٍ يُصلِحُ ولا يُثبِتُ.
        Assert.Contains("_context.", code, StringComparison.Ordinal);

        // الماسحُ الذي لا يجدُ شيئاً أخضرُ من ماسحٍ يُصلِحُ ولا يُثبِتُ: القراءاتُ
        // المعروفةُ في الأقسامِ الثلاثةِ عشرةٌ، فنزولُها يعني أنَّ الواسطةَ نفسها تبدّلت.
        var seen = 0;
        foreach (var method in new[] { "GetDashboard", "GetStats", "GetNotifications" })
        {
            var body = MethodBody(code, method);
            var unscoped = new List<string>();
            foreach (var (set, statement) in TableReads(body))
            {
                seen++;
                if (ContainsMarker(statement)) continue;
                if (NamedExceptions.TryGetValue(set, out var reason))
                {
                    // الاستثناءُ لا يكفي مذكوراً في القائمةِ: يجبُ أن يبقى سببُهُ في
                    // الملفِ، وإلا صارَتِ القائمةُ رخصةً للنسيانِ.
                    Assert.Contains(reason, ReadRaw("Controllers/DashboardController.cs"), StringComparison.Ordinal);
                    continue;
                }
                unscoped.Add($"{method}: _context.{set} ← {Collapse(statement)}");
            }
            Assert.Empty(unscoped);
        }
        Assert.True(seen >= 10, $"الماسحُ وجدَ {seen} قراءةً فقط — واسطةُ النطاقِ نفسُها تبدّلت؟");
    }

    /// <summary>
    /// الاستثناءُ المسمّى وحدهُ لا يمنعُ الانزلاقَ: لو أُزيلَ الحاجزُ من فوقِ عدّادِ
    /// المخزونِ بقيَ في القائمةِ مبرَّرٌ كاذبٌ. هذا السطرُ يُطالبُ بأن يبقى الحارسُ
    /// موجوداً في النصِّ — فالمُقيَّدُ غيرُ المشرفِ لا يقرَأُ رقمَ الشركةِ في جرسِهِ.
    /// </summary>
    [Fact]
    public void Bell_LowStockCount_IsGatedToUnrestrictedOrSupervisor()
    {
        var code = StripComments(Read("Controllers/DashboardController.cs"));
        Assert.Contains("scope.Unrestricted || BranchScopeService.IsSupervisorRole(scope.Role)", code,
            StringComparison.Ordinal);
        Assert.Contains("showLowStock", code, StringComparison.Ordinal);
    }

    /// <summary>
    /// الجرسُ صارَ رمزاً في الكتالوجِ لا سمةَ دورٍ تُقارَنُ نصّاً (#15 المرحلة ٣):
    /// الحاجزُ القديمُ كانَ يُقرِعُ لمن لا يملكُ البابَ نفسَهُ، والكتالوجُ لا يراهُ.
    /// هذا الحارسُ يُثبِتُ ثلاثةَ أشياءَ معاً — الرمزُ على البابِ، الرمزُ مسمًّى في
    /// الكتالوجِ (وإلا أسقطَهُ توحيدُ المنحِ بصمتٍ)، والبابُ لم يستقرَّ في مكانٍ آخرَ
    /// من الملفِ. السلوكُ الحيُّ للرفضِ والقبولِ مقيسٌ على قاعدةٍ رميةٍ في
    /// BellPermissionTests، فلا يكتفي هذا الحارسُ بوعدِ النصِّ.
    /// </summary>
    [Fact]
    public void Bell_Door_IsGuardedByACatalogCode_NotARoleList()
    {
        var file = ReadRaw("Controllers/DashboardController.cs");
        var code = StripComments(file);
        var seed = ReadRaw("PermissionSeed.cs");

        // الرمزُ على البابِ، والبابُ خلفَ الرمزِ مباشرةً: صفةٌ تنزِلُ إلى دالةٍ أخرى
        // تُغلِقُ جرساً وتفتحُ غيرَهُ، فيبقى الحارسُ أخضرَ والشاشةُ مكسورةً.
        var attr = code.IndexOf("[HasPermission(\"dashboard.notifications\")]", StringComparison.Ordinal);
        var door = code.IndexOf("GetNotifications()", StringComparison.Ordinal);
        Assert.True(attr >= 0, "بوابَةُ الجرسِ لم تعدْ برمزِ صلاحيةٍ.");
        Assert.True(door > attr, "الرمزُ بعدَ البابِ لا قبلَهُ — لا حاجزَ على المنفذِ.");
        Assert.True(door - attr < 400,
            "بينَ الرمزِ والبابِ فاصلٌ أكبرُ من تعليقٍ: الرمزُ لغيرِ GetNotifications.");

        // القائمةُ النصّيةُ القديمةُ لا تعيشُ في اللوحةِ: بقاءُها هناك حاجزٌ ثانٍ لا
        // يراهُ الكتالوجُ ولا تُبطِلُهُ شاشةُ الصلاحياتِ.
        Assert.DoesNotContain("[Authorize(Roles = \"Admin,Accountant,Support,Employee,Technician,SalesPerson\")]",
            code, StringComparison.Ordinal);

        // الرمزُ مُسمّىً في الكتالوجِ، وإلا مرَّ الحاجزُ على قاعدةٍ لا سطرَ لها فيهِ.
        Assert.Contains("P(\"dashboard.notifications\"", seed, StringComparison.Ordinal);

        // سياسةُ «Staff» باقيةٌ فوقَ الصنفِ: توكنُ بوابةِ العميلِ يسقطُ قبلَ هذا البابِ،
        // فالحارسُ لا يُثبِتُ رفضَ العميلِ من نصِّ الصلاحيةِ وحدَهُ.
        Assert.Contains("[Authorize(Policy = \"Staff\")]", code, StringComparison.Ordinal);

        // واللوحةُ بابٌ آخرُ برمزٍ آخرَ: الجرسُ لم يصرَ مرادفاً للوحةِ ولا ظلّاً لها.
        Assert.Contains("[HasPermission(\"dashboard.view\")]", code, StringComparison.Ordinal);
    }

    /// <summary>
    /// SignalR لا تعرفُ وسيطَ MVC، فحاجزُ الصلاحياتِ لا يعملُ داخلَ الجرسِ الفوريِّ:
    /// بقيَ هناك قائمةُ أدوارٍ نصّيةً. الخطرُ أن تتوسّعَ إحداهما دونَ الأخرى — فيقرَعُ
    /// الاتصالُ الفوريُّ لمن رُفِعَ عنهُ رمزُ اللوحةِ. اللائحةُ هنا تُستخرَجُ من
    /// الكتالوجِ نفسِهِ: الإدارةُ تتجاوزُ المنحَ، ومن عداها يدخُلُ بقالبِهِ.
    /// </summary>
    [Fact]
    public void Bell_HubRoleList_EqualsTheRolesHoldingTheCode()
    {
        var hub = ReadRaw("Hubs/NotificationHub.cs");
        var hubMatch = Regex.Match(hub, "\\[Authorize\\(Roles = \"([^\"]+)\"\\)\\]");
        Assert.True(hubMatch.Success, "فقدَ الجرسُ الفوريُّ قائمةَ أدوارِهِ؟");
        var hubRoles = hubMatch.Groups[1].Value
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.True(hubRoles.Count >= 6, $"لائحةُ الجرسِ الفوريِّ تقلّصَتْ إلى {hubRoles.Count} دوراً.");

        // الأدوارُ الممنوحةُ فعلياً: كلُّ قالبٍ يحملُ الرمزَ في الكتالوجِ، زائدَ الإدارةِ
        // التي لا قالبَ لها لأنَّ PermissionService يمرّ Always.
        var grants = ReadRaw("PermissionSeed.cs");
        var from = grants.IndexOf("DesiredRoleGrants()", StringComparison.Ordinal);
        Assert.True(from >= 0, "لا قالبَ أدوارٍ في الكتالوجِ؟");
        var seeded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Admin" };
        foreach (Match block in Regex.Matches(grants[from..],
                     "\\[\"(?<role>[A-Za-z]+)\"\\]\\s*=\\s*new[^{]*\\{(?<body>[^}]*)\\}", RegexOptions.Singleline))
        {
            if (block.Groups["body"].Value.Contains("\"dashboard.notifications\"", StringComparison.Ordinal))
                seeded.Add(block.Groups["role"].Value);
        }
        Assert.True(seeded.Count >= 6, $"الكتالوجُ يمنحُ الجرسَ لـ{seeded.Count - 1} دوراً فقط — أينَ القوالبُ؟");

        var extra = hubRoles.Except(seeded, StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.Ordinal);
        var missing = seeded.Except(hubRoles, StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.Ordinal);
        Assert.True(hubRoles.SetEquals(seeded),
            "لائحتا الجرسِ افترقتا: فوريٌّ بلا رمزٍ = " + string.Join(", ", extra) +
            " | رمزٌ بلا فوريٍّ = " + string.Join(", ", missing));
    }

    // ==================== عقدُ الفاعلِ في الفواتيرِ ====================

    [Fact]
    public void InvoiceListAndDoors_ShareTheActorRule()
    {
        var service = StripComments(Read("Services/InvoiceService.cs"));

        // القائمةُ: الشرطُ على الاستعلامِ الواحدِ، فتخرجَ الخلاصةُ العدديةُ على ما يُعرَضُ.
        Assert.Contains("NarrowByActorAsync(query, scope)", MethodBody(service, "GetPagedDetailed"),
            StringComparison.Ordinal);
        // المنفذُ بمعرٍّفٍ مباشرٍ لا يفتحُ ما حجبتهُ القائمةُ.
        Assert.Contains("EnsureActorVisible(scope, invoice)", MethodBody(service, "GetById"),
            StringComparison.Ordinal);
        // والسدادُ بابٌ بمعرّفٍ كذلك: مالٌ يدخلُ صندوقَهُ على سطرٍ لا يراهُ دافعُهُ.
        Assert.Contains("EnsureActorVisible(scope, invoice)", MethodBody(service, "MarkAsPaid"),
            StringComparison.Ordinal);
        // والمستخرَجُ الورقيُّ بنفسِ الشرطِ، فهو أخطرُ من الشاشةِ: يحملُ الاسمَ والهاتفَ.
        var controller = StripComments(Read("Controllers/InvoicesController.cs"));
        Assert.Contains("_invoiceService.EnsureVisibleAsync(invoice)", MethodBody(controller, "GetInvoicePdf"),
            StringComparison.Ordinal);

        // الشرطُ نفسُهُ، لكنهُ لم يعدْ في خدمةِ الفواتيرِ: واسطةٌ واحدةٌ تملكُ العبارةَ
        // كيلا تُنقَشَ ثلاثَ مرّاتٍ وتنفصلَ. يدُ الطالبِ أو سطرٌ بلا صاحبٍ — لا ثالثَ.
        var axis = StripComments(Read("Services/ActorScopeService.cs"));
        Assert.Contains("Expression.Constant((int?)null, typeof(int?))", axis, StringComparison.Ordinal);
        Assert.Contains("Expression.Constant(me, typeof(int?))", axis, StringComparison.Ordinal);
        Assert.Contains("Expression.OrElse(ownerless, mine)", axis, StringComparison.Ordinal);
        // والفواتيرُ تُقرِنُ الواسطةَ بعمودِها نصّاً: إعادةُ تسميةٍ في الخدمةِ تُبطِلُ
        // الحاجزَ لا الاستعلامَ، فتبقى الشاشةُ واسعةً والرقمُ مكتوماً.
        Assert.Contains("_actors.NarrowByActorAsync(query, scope, ActorScopeService.InvoicesAll,", service, StringComparison.Ordinal);
        Assert.Contains("i => i.CreatedByUserId", service, StringComparison.Ordinal);
    }

    [Fact]
    public void ActorRule_IsGatedByCatalogPermissionNotByUiFlag()
    {
        var service = StripComments(Read("Services/InvoiceService.cs"));
        // البوابةُ في الواسطةِ لا في الخدمةِ: قدحٌ من الكتالوجِ بعدَ الدورِ المشرفِ،
        // لا واسمٌ في الواجهةِ يقرّرُ.
        var gate = MethodBody(StripComments(Read("Services/ActorScopeService.cs")), "SeesAllAsync");
        Assert.Contains("BranchScopeService.IsSupervisorRole(scope.Role)", gate, StringComparison.Ordinal);
        // والهُويّةُ تُسألُ قبلَ الدورِ: توكنُ عميلٍ يحملُ دوراً مشرفاً لو سُئِلَ الدورُ
        // أولاً لدخلَ الدفترَ باسمِ جارِهِ. والشرطُ يُثبَتُ وجودُهُ أولاً، فـ«سابقٌ على»
        // بلا وجودٍ يُخضرُّ على نصٍّ حُذِفَ لا على نصٍّ تُرِّبَ.
        Assert.Contains("scope.UserId == null", gate, StringComparison.Ordinal);
        Assert.Contains("IsSupervisorRole", gate, StringComparison.Ordinal);
        Assert.True(gate.IndexOf("scope.UserId == null", StringComparison.Ordinal) <
                    gate.IndexOf("IsSupervisorRole", StringComparison.Ordinal),
            "معرّفُ الطلبِ يجبُ أن يُسألَ قبلَ اسمِ الدورِ، وإلا مرَّ توكنٌ بلا موظفٍ");
        // ومَن لا هويّةَ لهُ في الطلبِ لا يُفسَّرُ فراغُهُ «سياقاً نظاميّاً»: القرارُ في
        // وسمِ المصدرِ وحدهُ، والرفضُ صريحٌ لا قائمةٌ فارغةٌ توهمُ أنَّ الدفترَ خلا.
        Assert.Contains("scope.StaffAxisAllowed", gate, StringComparison.Ordinal);
        Assert.Contains("throw new BranchScopeException(scope.Origin == ScopeOrigin.Portal", gate,
            StringComparison.Ordinal);
        // والوسمُ يُقرَأُ من تعريفِهِ لا من نسخةٍ ثانيةٍ في الواسطةِ: حالةٌ خامسةٌ
        // لاحقاً تُضافُ في مكانٍ واحدٍ فتُطاعُ حيثَ تُطلب.
        Assert.Contains("Origin == ScopeOrigin.System || Origin == ScopeOrigin.Staff",
            StripComments(Read("Services/BranchScopeService.cs")), StringComparison.Ordinal);
        // والقرارُ من الكتالوجِ لا من الشاشةِ: مجموعةُ رموزِ الموظفِ الفعّالةِ تُجلبُ
        // مرّةً واحدةً للطلبِ ثم يُختبرُ انتماءُ الرمزِ إليها، فالواسطةُ قرأتْ صلاحياتِ
        // صاحبِ الجلسةِ لا اسمَ دورٍ في الواجهةِ. الحارسُ يسمّي الطرفينِ معاً: لو عادَ
        // أحدهما شرطاً اسميّاً (دورٌ أو علمٌ) لبقيَ البابُ مفتوحاً ونجا الكودُ من الحارسِ.
        Assert.Contains("_permissions.GetEffectivePermissionsAsync(scope.UserId.Value)", gate, StringComparison.Ordinal);
        Assert.Contains("codes.Contains(code)", gate, StringComparison.Ordinal);
        Assert.Contains("\"invoices.view.all\"", StripComments(Read("Services/ActorScopeService.cs")), StringComparison.Ordinal);
        // والخدمةُ تسألُ باسمِ الرمزِ لا بسطرٍ منطقيٍّ خاصٍّ بها.
        Assert.Contains("_actors.SeesAllAsync(scope, ActorScopeService.InvoicesAll)", service, StringComparison.Ordinal);
        Assert.Contains("P(\"invoices.view.all\",", Read("PermissionSeed.cs"), StringComparison.Ordinal);
        // والواجهةُ لا تحملُ القرارَ: بوابةُ القائمةِ تبقى invoices.view كما هي.
        Assert.Contains("[HasPermission(\"invoices.view\")]",
            StripComments(Read("Controllers/InvoicesController.cs")), StringComparison.Ordinal);
    }

    /// <summary>
    /// كلُّ فاتورةٍ تصدرُ بيدِ إنسانٍ تُسمِّي صاحبَها، وإلا عادَ الحصرُ بالمفعِّلِ أعرجَ:
    /// مسارٌ لا يوسمُ لا يملِكُ صاحبُهُ أن يراهُ. المؤقّتُ الاستثناءُ الوحيدُ المكتوبُ
    /// سببُهُ — لا إصبعَ لهُ، فتبقى NULL وتُعرَضُ لأهلِ المركزِ كلِّهم.
    /// </summary>
    [Fact]
    public void HumanInvoiceCreationSites_StampTheActor()
    {
        var (sites, missing) = ActorCreationSites("Invoice", "CreatedByUserId",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["BillingAutomationJob.cs"] = "تُترَكُ NULL عمداً",
            });

        Assert.True(sites >= 7, $"الماسحُ لم يجدْ مساراتِ الإنشاءِ المعروفةَ ({sites})");
        Assert.Empty(missing);
    }

    /// <summary>
    /// الدفعةُ مالٌ في يدٍ لا رقمٌ في جدولٍ: كلُّ سطرِ قبضٍ يُسمِّي قابِضَهُ، وإلا ضاعَ
    /// مَن يُسألُ عندَ فرقِ الصندوقِ وضاعَ معهُ أساسُ «payments.view.all» — فمنحُ اتساعٍ
    /// بلا يدٍ على السطرِ منحةٌ على فراغٍ. المسارُ الوحيدُ الذي يخلو منهُ السطرُ عمداً هو
    /// ما كتبَ سببَهُ، والماسحُ يطلبُ السبَّ لا يكتفي بغيابِ التهمةِ.
    /// </summary>
    [Fact]
    public void HumanPaymentCreationSites_StampTheCustodianHand()
    {
        var (sites, missing) = ActorCreationSites("Payment", "CreatedByUserId",
            new Dictionary<string, string>(StringComparer.Ordinal));

        Assert.True(sites >= 6, $"الماسحُ لم يجدْ مساراتِ القبضِ المعروفةَ ({sites})");
        Assert.Empty(missing);
    }

    /// <summary>
    /// البطاقةُ تُنسَبُ لمَن فعّلَها عندَ الإنشاءِ لا عندَ التجديدِ: التاريخُ يُعرَفُ من
    /// اللقطةِ والفاتورةِ، واليدُ إن لم تُكتَبْ لحظةَ الميلادِ لم تُعرَفْ بعدها أبداً.
    /// استيرادُ المشتركين آلافُ سطورٍ بيدٍ واحدةٍ، فهيَ أوجَهُ الحاجةِ للوسمِ لا أقلَّها.
    /// </summary>
    [Fact]
    public void HumanSubscriptionCreationSites_StampTheActivator()
    {
        var (sites, missing) = ActorCreationSites("Subscription", "ActivatedByUserId",
            new Dictionary<string, string>(StringComparer.Ordinal));

        Assert.True(sites >= 3, $"الماسحُ لم يجدْ مساراتِ التفعيلِ المعروفةَ ({sites})");
        Assert.Empty(missing);
    }

    /// <summary>
    /// كنسُ مواقعِ «new {typeName}» في طبقتَيِ الدخولِ والخدماتِ: العددُ والسطورُ التي
    /// لا تسمي يدَها. الاستثناءاتُ يُطلَبُ سببُها مكتوباً في الملفِ نفسِهِ.
    /// </summary>
    private static (int Sites, List<string> Unstamped) ActorCreationSites(
        string typeName, string column, Dictionary<string, string> skipped)
    {
        var root = RepositoryRoot();
        var needle = $"new {typeName}";
        var sites = 0;
        var unstamped = new List<string>();
        foreach (var folder in new[] { "Controllers", "Services" })
        {
            foreach (var file in Directory.GetFiles(Path.Combine(root, folder), "*.cs"))
            {
                var name = Path.GetFileName(file);
                var raw = File.ReadAllText(file);
                var code = StripComments(raw);
                var at = 0;
                while ((at = code.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
                {
                    var start = at;
                    at += needle.Length;
                    // الحرفُ التالي يفصلُ الصنفَ عن اسمٍ يبدأُ بمِثْلِهِ: «new PaymentService»
                    // ليست دفعةً، و«new SubscriptionRenewal» ليست بطاقةً — وإلا عدَّ الماسحُ
                    // سطراً لا يوسمُ شيئاً ونقَصَ عددُ المواقعِ الحقيقيةِ.
                    if (at < code.Length && (char.IsLetterOrDigit(code[at]) || code[at] == '_')) continue;
                    var open = code.IndexOf('{', at);
                    if (open < 0) break;
                    var block = code[open..BlockEnd(code, open)];
                    sites++;
                    if (block.Contains(column, StringComparison.Ordinal)) continue;
                    if (skipped.TryGetValue(name, out var reason)
                        && raw.Contains(reason, StringComparison.Ordinal)) continue;
                    unstamped.Add($"{name}:{LineOf(code, start)}");
                }
            }
        }

        return (sites, unstamped);
    }

    /// <summary>
    /// الدفاترُ الثلاثةُ تسألُ محوراً واحداً: لو كتَبَتْ كلُّ خدمةٍ شرطَها لنفسِها
    /// لَتبايَنَ «ما يراهُ الموظفُ في القائمةِ» و«ما يفتحُهُ بالمعرّفِ المباشرِ»، وهوَ
    /// الفارقُ بينَ سطرٍ محجوبٍ في الجدولِ وبابٍ مشرَّعٍ في الـAPI. الحارسُ يقرَأُ اسمَ
    /// الوسيلةِ وقدحَها، فيسقطُ إذا استُبدِلَ المحورُ بشرطٍ يدويٍّ في أيِّ دفترٍ.
    /// </summary>
    [Fact]
    public void ActorAxis_IsSharedByTheThreeRegisters_NotCopiedPerService()
    {
        Assert.Contains("services.AddScoped<ActorScopeService>();",
            ReadRaw("Startup.cs"), StringComparison.Ordinal);

        var subscriptions = Read("Services/SubscriptionService.cs");
        Assert.Contains("NarrowByActorAsync", MethodBody(subscriptions, "GetAll"), StringComparison.Ordinal);
        Assert.Contains("SubscriptionsAll", MethodBody(subscriptions, "GetAll"), StringComparison.Ordinal);
        Assert.Contains("EnsureActorVisibleAsync", MethodBody(subscriptions, "EnsureVisibleAsync"),
            StringComparison.Ordinal);

        var payments = Read("Services/PaymentService.cs");
        Assert.Contains("NarrowByActorAsync", MethodBody(payments, "GetAll"), StringComparison.Ordinal);
        Assert.Contains("PaymentsAll", MethodBody(payments, "GetAll"), StringComparison.Ordinal);

        // والقدحانِ في الكتالوجِ لا في النصِّ وحدَهُ: رمزٌ لا يزرَعُهُ Seedُ لا يُمنَحُ.
        var catalog = Read("PermissionSeed.cs");
        Assert.Contains("P(\"subscriptions.view.all\"", catalog, StringComparison.Ordinal);
        Assert.Contains("P(\"payments.view.all\"", catalog, StringComparison.Ordinal);
    }

    // ==================== أبوابُ الكتابةِ على البطاقةِ والدفترِ ====================

    /// <summary>
    /// القائمةُ المحصورةُ بابٌ واحدٌ من سبعةٍ: التجديدُ، وإعادةُ كتابةِ الدورةِ، واليومُ
    /// المجانيُّ، ورفعُ السقفِ، ودفترُ اللقطاتِ، ومعاينتُها، والتراجعُ عن المالِ — كلُّها
    /// تلمسُ صفاً يملِكُهُ غيرُهُ برقمٍ يصلُ من الواجهةِ. الحارسُ لا يكتفي برؤيةِ اسمِ
    /// الوسيلةِ في الملفِ، بل يطلبُها قبلَ أولِ كتابةٍ في الجسمِ: حاجزٌ بعدَ السطرِ
    /// يرفضُ المعاملةَ ويخلّفُ نصفَها في القاعدةِ، وهو بالضبطِ ما منعَهُ صاحبُ البطاقةِ.
    /// </summary>
    [Fact]
    public void EveryWriteDoorOnACardOrALedger_IsGuardedBeforeItsFirstWrite()
    {
        var subs = Read("Services/SubscriptionService.cs");
        // بطاقةُ الزميلِ لا تُمَدُّ ولا تُعادُ كتابتُها برقمِ عميلٍ في الـAPI.
        AssertGateBeforeWrite(subs, "RenewWithSnapshotAsync", "EnsureVisibleAsync(sub)", "new SubscriptionRenewal");
        AssertGateBeforeWrite(subs, "Update", "EnsureVisibleAsync(sub)", "sub.PlanId =");
        AssertGateBeforeWrite(subs, "GetById", "EnsureVisibleAsync(sub)", null);
        // والوسيلةُ تُسألُ بقدحِ الكتالوجِ لا بدورِ الطالبِ.
        Assert.Contains("ActorScopeService.SubscriptionsAll", MethodBody(subs, "EnsureVisibleAsync"),
            StringComparison.Ordinal);

        var ledger = Read("Services/SubscriptionRenewalService.cs");
        // الدفترُ يحذفُ سطرَ غيرِهِ، والمعاينةُ ترفضُ، والتراجعُ يبدأُ من المعاينةِ فلا
        // تُفتَحُ قفلٌ ولا معاملةٌ على لقطةٍ لا يراها صاحبُ الطلبِ.
        Assert.Contains("HiddenByActorAsync(snaps)", MethodBody(ledger, "ListForClientAsync"),
            StringComparison.Ordinal);
        Assert.Contains("SeesAllAsync(scope, ActorScopeService.SubscriptionsAll)",
            MethodBody(ledger, "HiddenByActorAsync"), StringComparison.Ordinal);
        AssertGateBeforeWrite(ledger, "PreviewAsync", "EnsureVisibleForCurrentAsync(owner", "DescribeManyAsync");
        AssertGateBeforeWrite(ledger, "UndoAsync", "PreviewAsync(renewalId)", "BeginTransactionAsync");
        // والمالُ يُحجَبُ سطراً سطراً قبلَ ردِّ القبضِ: دفعةٌ ثم فاتورةٌ ثم حركةُ الصندوقِ.
        var drop = MethodBody(ledger, "DropDocumentsAsync");
        AssertGateBeforeWrite(ledger, "DropDocumentsAsync", "EnsureVisibleForCurrentAsync(payment.CreatedByUserId",
            "ReverseTransactionAsync");
        Assert.True(
            drop.IndexOf("EnsureVisibleForCurrentAsync(invoice.CreatedByUserId", StringComparison.Ordinal)
            < drop.IndexOf("ReverseTransactionAsync", StringComparison.Ordinal),
            "الفاتورةُ تُمحى قبلَ حارسِها — الرجوعُ يتركُ سنداً بلا مالٍ أو بالعكسِ.");
        Assert.Contains("ActorScopeService.PaymentsAll", drop, StringComparison.Ordinal);
        Assert.Contains("ActorScopeService.InvoicesAll", drop, StringComparison.Ordinal);

        // سقفُ البطاقةِ يُرفعُ كما تُمدُّ: الحارسُ على يدِ المُفعِّلِ قبلَ أيِّ سطرِ رفعٍ.
        AssertGateBeforeWrite(Read("Services/SpeedBoostService.cs"), "CreateAsync",
            "EnsureVisibleForCurrentAsync(cardOwner", "_db.SpeedBoosts.Add(boost)");

        // ومن الشاشةِ إلى الخدمةِ: لا بابٌ يكتبُ على البطاقةِ من فوقِ رأسِ الواسطةِ.
        var clients = Read("Controllers/ClientsController.cs");
        Assert.Contains("RenewWithSnapshotAsync", MethodBody(clients, "Renew"), StringComparison.Ordinal);
        AssertGateBeforeWrite(clients, "Activate24h", "EnsureVisibleAsync(sub)", "sub.EndDate =");
        AssertGateBeforeWrite(clients, "UpdateSubscriptionDates", "EnsureVisibleAsync(sub)", null);
        Assert.Contains("_renewals.ListForClientAsync", MethodBody(clients, "RenewalSnapshots"),
            StringComparison.Ordinal);
        Assert.Contains("_renewals.UndoAsync", MethodBody(clients, "UndoRenewal"), StringComparison.Ordinal);
    }

    /// <summary>
    /// الاستثناءُ الذي لا سببَ مكتوباً لهُ ليس استثناءً بل ثغرةٌ أُذِنَ لها بالتراجعِ:
    /// مسارُ القبضِ يمدُّ البطاقةِ بلا حاجزِ المُفعِّلِ قرارٌ معروفٌ — لا قطعَ لخدمةِ
    /// مشتركٍ ولا إعادةَ دورةٍ ولا تبديلَ باقةٍ — فبقيَ سببُهُ مطلوباً في الملفِ نفسِهِ.
    /// زوالُ الشرحِ يُسقِطُ الحارسَ لا الشيفرةَ، فيُعادُ السؤالُ بدلَ أن يُغلَقَ البابُ
    /// بصمتٍ أو يُفتَحَ من جديدٍ بغيرِ علمِ صاحبِ القرارِ.
    /// </summary>
    [Fact]
    public void PaymentPath_CardExtensionExemption_IsStillNamedInCode()
    {
        var payments = ReadRaw("Services/PaymentService.cs");
        Assert.Contains("استثناءٌ مسمّى سببُهُ", payments, StringComparison.Ordinal);
    }

    /// <summary>
    /// القراءةُ لا تُترَكُ واسعةً وراءَ أبوابِ الكتابةِ: دفترُ الدفعاتِ نفسُهُ يُقرَأُ من
    /// ثلاثةِ أبوابٍ — قائمةُ الدفعاتِ، وكشفُ الماليةِ للطباعةِ، ولوحةُ المالِ — فحصرُ
    /// واحدٍ منها يتركُ رقمَ زميلٍ يخرجُ في ملفٍ مطبوعٍ يحملُ اسمَ العميلِ وهاتِفَهُ.
    /// </summary>
    [Fact]
    public void PaymentReadPaths_AreAllNarrowedByTheAxis_NotJustTheList()
    {
        var list = MethodBody(Read("Services/PaymentService.cs"), "GetAll");
        Assert.Contains("NarrowByActorAsync", list, StringComparison.Ordinal);
        Assert.Contains("ActorScopeService.PaymentsAll", list, StringComparison.Ordinal);

        var report = MethodBody(Read("Controllers/FinancialController.cs"), "GetFinancialReport");
        Assert.Contains("ActorScopeService.PaymentsAll", report, StringComparison.Ordinal);
        Assert.Contains("ActorScopeService.InvoicesAll", report, StringComparison.Ordinal);

        // والبابُ لا يبني استعلامَهُ الخاصَّ بجنبِ الخدمةِ، وإلا عادَ الحصرُ منسيّاً.
        Assert.Contains("_service.GetAll", MethodBody(Read("Controllers/PaymentsController.cs"), "GetAll"),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// المجاميعُ الماليةُ تُبنى من الدفاترِ المحصورةِ لا من الجداولِ الخامِ: اللوحةُ
    /// الماليّةُ والصفحةُ الرئيسيّةُ والجرسُ وإحصاءُ التقاريرِ أربعةُ أبوابٍ تُعرِضُ مالاً،
    /// وكانَ كلُّها يجمعُ «كلَّ ما في مركزِي» فلا يطابقُ رقمَها سطرٌ في قائمةٍ تحتَها.
    /// الحارسُ يطلبُ الرمزَينِ في جسمِ البابِ، ويطلبُ معهما القرارَ المعاكسَ مكتوباً:
    /// عدّاداتُ الاشتراكاتِ والمصروفاتُ تبقى على المركزِ عمداً — الأوّلُ حالةُ خدمةٍ لا
    /// سطرُ دفترٍ، والثانيُ يملِكُ عمودَ اليدِ لكن لا رمزَ اتساعٍ في الكتالوجِ، فحصرُهُ
    /// يخلِّفُ سطراً لا يملِكُ المالكُ إظهارَهُ.
    /// </summary>
    [Fact]
    public void MoneyBoards_AggregateFromTheNarrowedLedger_NotTheRawTable()
    {
        var financial = MethodBody(Read("Controllers/FinancialController.cs"), "GetFinancialDashboard");
        Assert.Contains("ActorScopeService.PaymentsAll", financial, StringComparison.Ordinal);
        Assert.Contains("ActorScopeService.InvoicesAll", financial, StringComparison.Ordinal);
        // والمصروفاتُ لا تُحصَرُ بيدٍ مع أنَّ العمودَ موجودٌ: لا واسطةَ اتساعٍ لهُ،
        // والقرارُ يبقى مكتوباً في الملفِ لا في بالِ مَن كتبَهُ، وإلا قرأَهُ لاحقٌ
        // ثغرةً فنسبَهُ إلى النسيانِ لا إلى الاختيارِ.
        Assert.Contains(".Filter(_context.Expenses", financial, StringComparison.Ordinal);
        Assert.Contains("«expenses.view.all» في الكتالوجِ يوسّعُ الدفترَ",
            ReadRaw("Controllers/FinancialController.cs"),
            StringComparison.Ordinal);

        var dash = MethodBody(Read("Controllers/DashboardController.cs"), "GetDashboard");
        Assert.Contains("ActorScopeService.PaymentsAll", dash, StringComparison.Ordinal);
        Assert.Contains("ActorScopeService.InvoicesAll", dash, StringComparison.Ordinal);

        var stats = MethodBody(Read("Controllers/DashboardController.cs"), "GetStats");
        Assert.Contains("ActorScopeService.PaymentsAll", stats, StringComparison.Ordinal);

        var bell = MethodBody(Read("Controllers/DashboardController.cs"), "GetNotifications");
        Assert.Contains("ActorScopeService.InvoicesAll", bell, StringComparison.Ordinal);

        // الشقُّ المعاكسُ من بندِ المالكِ «لا تجعل كلَّ قراءةٍ require actor axis»:
        // اشتراكاتُ اللوحةِ والجرسِ تُعَدُّ من المركزِ، فظهورُ رمزِ الاشتراكاتِ هنا يعني
        // أنَّ أحداً وسّعَ الحصارَ إلى حالةِ الخدمةِ فحجبَ عن الموظفِ مَن ينتهي غداً.
        var dashboardFile = Read("Controllers/DashboardController.cs");
        Assert.DoesNotContain("ActorScopeService.SubscriptionsAll", dashboardFile, StringComparison.Ordinal);
        Assert.Contains(".FilterByClient(_context.Subscriptions", bell, StringComparison.Ordinal);
        Assert.Contains("حالةُ خدمةٍ لا دفترُ مالٍ", ReadRaw("Controllers/DashboardController.cs"),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// محوَرُ «عملي أنا» (بندُ المالكِ ٦): شرطٌ على ثلاثةِ دفاترَ لها يدٌ معلَنةٌ، لا على
    /// اللوحةِ كلِّها. المعيارُ الذي يُقيَسُ هنا ليس الرقمَ بل ثباتُهُ: قسمٌ لا فاعلَ لهُ
    /// يتبدّلُ مع المفتاحِ يعني رقمٌ بلا سببٍ، وهذا بعينِهِ ما نهى عنهُ أمرُ العملِ.
    /// والشقُّ الثاني من الإثباتِ أنَّ المحورَ عرضٌ لا صلاحيةٌ: لا قدحَ رمزٍ في تعريفِهِ
    /// ولا واسطةَ اتساعٍ تُستأذَنُ، لأنَّهُ يشتدُّ فوقَ ما يملِكُهُ صاحبُ الجلسةِ أصلاً —
    /// فلو قرأَ رمزاً لكانَ منحٌ جديدٌ في الكتالوجِ يوسّعُ «يدِي»، وهو سؤالٌ لا يُجابُ.
    /// </summary>
    [Fact]
    public void PersonalAxis_NarrowsExactlyTheRegistersHavingAHand()
    {
        var raw = ReadRaw("Controllers/DashboardController.cs");
        var dash = MethodBody(Read("Controllers/DashboardController.cs"), "GetDashboard");

        // المفتاحُ واحدٌ، ولكلِّ دفترٍ عمودُهُ لا اسمٌ عامٌّ — ولا رابعَ لهُ.
        Assert.Contains("NarrowToHands(subs, scope.UserId, s => s.ActivatedByUserId)", dash,
            StringComparison.Ordinal);
        Assert.Contains("NarrowToHands(pays, scope.UserId, p => p.CreatedByUserId)", dash,
            StringComparison.Ordinal);
        Assert.Contains("NarrowToHands(invoices, scope.UserId, i => i.CreatedByUserId)", dash,
            StringComparison.Ordinal);
        Assert.Equal(3, Occurrences(dash, "NarrowToHands("));

        // والأقسامُ التي لا يدَ لسطرِها لا تُذكَرُ مع المحورِ: العملاءُ (لا مسارَ إنشاءٍ
        // يوسمُ Client.CreatedBy) والمتصلونَ (العلبةُ تُوقّعُ جلستَها) والمصروفاتُ
        // (العمودُ موجودٌ لكن لا رمزَ اتساعٍ لهُ) — مسُّها رقمٌ يتقلّبُ بلا صاحبٍ.
        foreach (var (set, statement) in TableReads(dash))
        {
            if (set is not ("Clients" or "Expenses")) continue;
            Assert.DoesNotContain("NarrowToHands", statement, StringComparison.Ordinal);
        }

        // بلا هويّةِ موظفٍ لا «يدِي» فارغةٌ تُعرَضُ: رفضٌ صريحٌ، والجوابُ يسمّي محوَرَهُ.
        Assert.Contains("if (mine && scope.UserId == null)", raw, StringComparison.Ordinal);
        Assert.Contains("axis = mine ? \"mine\" : \"branch\"", raw, StringComparison.Ordinal);
        Assert.Contains("محوَرُ «عملي أنا» يطلبُ هويّةَ موظفٍ", raw, StringComparison.Ordinal);

        // والواسطةُ نفسُها لا تسألُ الكتالوجَ: لا رمزَ ولا دورَ في جسمِها.
        var hands = MethodBody(StripComments(Read("Services/ActorScopeService.cs")), "NarrowToHands<T>");
        Assert.DoesNotContain("SeesAllAsync", hands, StringComparison.Ordinal);
        Assert.DoesNotContain("view.all", hands, StringComparison.Ordinal);
        Assert.Contains("Expression.Constant(me, typeof(int?))", hands, StringComparison.Ordinal);
    }

    /// <summary>
    /// «مَن فعَّلَ» بندٌ في البطاقةِ لا سؤالٌ بعدَها: قراءتانِ فقط على جدولِ الأسماءِ في
    /// اللوحةِ، كلتاهُما ربطٌ داخلَ استعلامٍ خرجَ من واسطةِ المركزِ، ولا رحلةٌ ثالثةٌ
    /// تُحمِلُ الأسماءَ إلى الذاكرةِ — فالسقفُ المقيسُ أحدَ عشرَ جولةً ينكسرُ برحلةٍ واحدةٍ.
    /// الحارسُ يُثبِتُ الإسقاطاتِ حرفيّاً لا اسمَ الجدولِ وحدَهُ: الاستثناءُ في
    /// NamedExceptions يسمَحُ بقراءةٍ على Users، فلا بدَّ من قيدٍ على ما تُقرِئُهُ.
    /// </summary>
    [Fact]
    public void ActivatorName_IsProjectedInsideTheScopedQuery_NotAReload()
    {
        var raw = ReadRaw("Controllers/DashboardController.cs");
        var dash = MethodBody(Read("Controllers/DashboardController.cs"), "GetDashboard");

        Assert.Equal(2, Occurrences(dash, "_context.Users"));
        Assert.Equal(2, Occurrences(dash,
            "u.FullName != \"\" && u.FullName != null ? u.FullName : u.Username"));
        // لا قائمةَ مستخدمينَ تُحمَلُ دفعةً واحدةً بعدَ اللائحةِ كما في شاشةِ السنداتِ.
        Assert.DoesNotContain("_context.Users.AsNoTracking()", dash, StringComparison.Ordinal);

        // والاسمُ يصلُ إلى اللائحتينِ معاً: الأولى من الاستعلامِ، والثانيةُ محمولةٌ من
        // صفِّها، والعمودُ معلَنٌ في عقديِ النقلِ لا في بالِ الكاتبِ.
        Assert.Contains("ActivatedBy = s.ActivatedBy", dash, StringComparison.Ordinal);
        Assert.Equal(2, Occurrences(raw, "public string ActivatedBy { get; set; }"));

        // والسببُ المكتوبُ باقٍ في الملفِ: زوالُهُ يُسقِطُ الاستثناءَ لا الشيفرةَ.
        // القطعةُ من سطرٍ واحدٍ عمدًا: التعليقُ ملفوفٌ على أسطرٍ في الملفِ، فمقطعٌ
        // يمتدُّ فوقَ لفَّةِ السطرِ لا يجدُهُ الماسحُ وإن بقيَ السببُ مكتوباً.
        Assert.Contains("اسمُ الفاعلِ يُقرَأُ من صفٍّ", raw, StringComparison.Ordinal);
    }

    /// <summary>
    /// نافذةُ «ينتهي خلال» رقمٌ في الإعداداتِ لا في الشاشةِ: كانت اللوحةُ تسمّي ثلاثةً
    /// ثابتةً بينما العدُّ في الخادمِ من `expiry_days`، فتُعرَضُ نافذةُ سبعةٍ بثلاثةٍ —
    /// رقمٌ على الشاشةِ لا مصدرَ لهُ، وهو ما منعَهُ أمرُ العملِ في المحورِ.
    ///
    /// الطرفانِ يُثبَتانِ معاً: الجوابُ يسمّي النافذةَ بصيغةِ Days() التي يلفظُ بها
    /// الجرسُ (لا صيغةً ثانيةً تختصُّ بالشاشةِ)، والشاشةُ تقرأُ الحقلَ ولا تكتبُ رقماً
    /// في تسميةِ العدّادِ. وحينَ لا يُسمّي الجوابُ شيئاً تسمّيهِ الشاشةُ «قريباً» —
    /// فالغيامُ أصدقُ من عددٍ مختلَقٍ.
    /// </summary>
    [Fact]
    public void ExpiringSoonWindow_IsNamedByThePayload_NotInventedOnScreen()
    {
        var controller = ReadRaw("Controllers/DashboardController.cs");
        var screen = ReadRaw("frontend/src/pages/Dashboard.tsx");

        // المصدرُ: الإعدادُ لا الحرفُ، والصيغةُ واحدةٌ للجرسِ واللوحةِ.
        Assert.Contains("var expiryDays = await _settings.ExpiryWarningDaysAsync();", controller,
            StringComparison.Ordinal);
        Assert.Contains("expiringSoonWindow = Days(expiryDays)", controller, StringComparison.Ordinal);
        Assert.Equal(2, Occurrences(controller, "Days(expiryDays)"));

        // الشاشةُ: الحقلُ مسمًّى في العقدِ ومقروءٌ في التسميةِ.
        Assert.Contains("expiringSoonWindow?: string;", screen, StringComparison.Ordinal);
        Assert.Contains("c.expiringSoonWindow", screen, StringComparison.Ordinal);
        Assert.Contains("ينتهي قريباً", screen, StringComparison.Ordinal);

        // ولا نافذةَ مكتوبةَ اليدِ في نصِّ الصفحةِ: ثلاثةٌ كانت الرقمَ، وصفرُها شاهدٌ.
        Assert.DoesNotContain("خلال 3", screen, StringComparison.Ordinal);
        Assert.DoesNotContain("خلال ٣", screen, StringComparison.Ordinal);
    }

    /// <summary>
    /// الحاجزُ يسبقُ الكتابةَ أو لا يسبقُها: وجودُهُ في الجسمِ وحدَهُ لا يعني أنَّ الرفضَ
    /// يقعُ قبلَ الأثرِ، فمَن يقرَأُهُ بعدَ الحفظِ يظنُّ البابَ مغلقاً وهو مخلِّفٌ نصفَ
    /// معاملةٍ في دفترٍ لا يملِكُهُ.
    /// </summary>
    private static void AssertGateBeforeWrite(string source, string method, string gate, string firstWrite)
    {
        var body = MethodBody(source, method);
        var at = body.IndexOf(gate, StringComparison.Ordinal);
        Assert.True(at >= 0, $"{method}: لا حاجزَ في الجسمِ — عادَ البابُ مفتوحاً برقمٍ يصلُ من الواجهةِ.");
        if (firstWrite == null) return;
        var write = body.IndexOf(firstWrite, StringComparison.Ordinal);
        Assert.True(write >= 0,
            $"{method}: تغيّرتْ أولُ كتابةٍ في الجسمِ ({firstWrite}) — حدّثِ الحارسَ معها ولا تُسقِطْهُ.");
        Assert.True(at < write,
            $"{method}: الحاجزُ بعدَ الكتابةِ — الرفضُ يخلّفُ أثراً في صفٍّ لا يملِكُهُ رافضُهُ.");
    }

    // ==================== أدواتُ القراءةِ ====================

    /// <summary>العدُّ لا الوجودُ: «يُذكرُ مرّةً» و«يُذكرُ مرّتينِ» قرارانِ مختلفانِ،
    /// والسقفُ المقيسُ ينكسرُ بالزائدِ لا بالموجودِ.</summary>
    private static int Occurrences(string text, string needle)
    {
        var count = 0;
        var at = 0;
        while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }
        return count;
    }

    private static List<(string Set, string Statement)> TableReads(string body)
    {
        var found = new List<(string, string)>();
        var at = 0;
        while ((at = body.IndexOf("_context.", at, StringComparison.Ordinal)) >= 0)
        {
            at += "_context.".Length;
            var end = at;
            while (end < body.Length && (char.IsLetterOrDigit(body[end]) || body[end] == '_')) end++;
            if (end == at) continue;
            found.Add((body[at..end], Statement(body, at)));
        }
        return found;
    }

    /// <summary>العبارةُ كاملةً: من فاصلةِ ما قبلَها إلى آخرِ نقطةِ فاصلةٍ — ليُرى عليها
    /// واسطةُ النطاقِ لا على سطرٍ مقطوعٍ منها.</summary>
    private static string Statement(string text, int at)
    {
        var from = at;
        while (from > 0 && text[from - 1] is not (';' or '{' or '}')) from--;
        var to = at;
        while (to < text.Length && text[to] != ';') to++;
        return text[from..Math.Min(text.Length, to + 1)];
    }

    private static bool ContainsMarker(string statement)
    {
        foreach (var marker in ScopeMarkers)
        {
            if (statement.Contains(marker, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static string MethodBody(string code, string method)
    {
        // الإعلانُ هو الجسم، والنداءُ مجرّدُ ذكرٍ في سطرٍ قبلَهُ: لو أُخذَ أولُ «اسمٍ
        // ومتّصلِهِ» لكانَ جرمُ «await UndoAsync(...)» هو الجسمَ، فيمرُّ الحارسُ على
        // فراغٍ ويظنُّ صاحبُهُ أنَّ البابَ محروسٌ. الفاصلةُ المنقوطةُ هي الفرقُ.
        var at = -1;
        while (true)
        {
            at = code.IndexOf($" {method}(", at + 1, StringComparison.Ordinal);
            Assert.True(at >= 0, $"لم يُعثَر على {method} — تغيَّرَ الاسمُ أم حُذفَ المسارُ؟");
            var open = code.IndexOf('{', at);
            Assert.True(open > at, $"لا جسمَ للمنفذِ {method}");
            if (!code.AsSpan(at, open - at).Contains(';')) return code[open..BlockEnd(code, open)];
        }
    }

    private static int BlockEnd(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return i + 1;
        }
        return text.Length;
    }

    private static int LineOf(string text, int at)
    {
        var line = 1;
        for (var i = 0; i < Math.Min(at, text.Length); i++)
        {
            if (text[i] == '\n') line++;
        }
        return line;
    }

    private static string Collapse(string text)
    {
        var sb = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (c is '\r' or '\n' or '\t' or ' ') { space = sb.Length > 0; continue; }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        var one = sb.ToString();
        return one.Length > 120 ? one[..120] + "…" : one;
    }

    /// <summary>
    /// التعليقاتُ خارجَ الحسابِ: المستودعُ يشرحُ نفسَهُ بالعربيةِ، ولو عدَّ كلُّ
    /// «_context.Invoices» في شرحٍ قراءةً لانكسرَ الحاجزُ بالنصِّ لا بالشيفرةِ.
    /// الأسطرُ محفوظةٌ فيبقى رقمُ السطرِ في رسالةِ الفشلِ دالاًّ.
    /// </summary>
    private static string StripComments(string source)
    {
        var kept = new StringBuilder(source.Length);
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';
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
                i = Math.Min(source.Length, i + 2);
            }
            else if (c is '"' or '\'' or '`')
            {
                var open = i;
                i = SkipLiteral(source, i);
                kept.Append(source[open..i]);
            }
            else
            {
                kept.Append(c);
                i++;
            }
        }
        return kept.ToString();
    }

    private static int SkipLiteral(string source, int open)
    {
        var quote = source[open];
        var i = open + 1;
        while (i < source.Length)
        {
            if (source[i] == '\\' && quote != '`') { i += 2; continue; }
            if (source[i] == quote) return i + 1;
            if (source[i] == '\n' && quote != '`') return i;
            i++;
        }
        return source.Length;
    }

    private static string ReadRaw(string relative) => File.ReadAllText(Path.Combine(RepositoryRoot(), relative));

    private static string Read(string relative) => StripComments(ReadRaw(relative));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
