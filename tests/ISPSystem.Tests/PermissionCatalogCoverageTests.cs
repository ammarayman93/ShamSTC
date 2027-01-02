using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

// الحارسُ نصيٌّ يقرَأُ الشجرةَ: لا مستخدمَ ولا توكنَ ولا قاعدةَ، فطبقتهُ «unit».
namespace ISPSystem.Tests;

/// <summary>
/// حارسُ الغطاءِ (المرحلةُ ٥ من #15): الكتالوجُ وعدٌ، والبابُ هو الوفاءُ. رمزٌ معلَنٌ لا
/// يقرؤُهُ حاجزٌ خانةٌ في شاشةِ الصلاحياتِ تظنُّ يدُها أنها تُغيّرُ شيئاً، والمالكُ شرطُهُ
/// «لا تكتفِ بإخفاءِ الإشعاراتِ في الواجهةِ، فلتُفرضْ الصلاحياتُ في الخلفيةِ».
///
/// ثلاثةُ أرقامٍ تُثبَتُ هنا:
/// ١) كلُّ رمزٍ معلَنٍ إمّا قرأَهُ حاجزٌ — سمةُ «HasPermission» في Controllers/، أو ثابتٌ في
///    Services/ يُمرَّرُ ندبةً لطريقةٍ تسألُ المنحَ في «PermissionService» أو «ActorScopeService»،
///    أو ثابتٌ يُسألُ عن عضويتِهِ في المجموعةِ التي أخرجَتْ لهُ تلكَ الطرقُ نفسُها
///    («codes.Contains(X)» بعدَ «…CodesAsync») — أو هو مسجَّلٌ في «سجلٍّ مغلقٍ» يسمّي السببَ والدليلَ.
/// ٢) السجلُّ مغلقٌ بالعضويةِ لا بالعدِّ: بابٌ يُفتَحُ فيُخرِجُ رمزَهُ من السجلِّ يُلزَمُ
///    بتحديثِ السطرِ، فلا يتكاثرُ «استثناءٌ مؤقتٌ».
/// ٣) لا رمزٌ يقرؤُهُ حاجزٌ وهو خارجُ الكتالوجِ: حرفٌ زائدٌ في سمةٍ يفتحُ باباً لا تُغلِقُهُ
///    الشاشةُ، لأنَّ الحاجزَ يسألُ عن منحٍ لا يملكُهُ أحدٌ فيردُّ ٤٠٣ لكلِّ أحدٍ.
///
/// حدودُ الأمانةِ: الحارسُ يُثبِتُ القراءةَ النصيةَ لا الأثرَ السلوكيَّ — تكافؤُ البابِ حيّاً
/// في «ConvertedDoorParityTests» (طبقةُ القاعدةِ)، وعدَدُ القوائمِ النصيةِ في
/// «RoleListRatchetTests». الماسحُ يرى Services/ قصداً: ثلاثةُ رموزِ اتساعٍ
/// («…view.all») تُقرَأُ في «ActorScopeService» لا في سمةِ بابٍ، فلو قصرَ الماسحُ على
/// Controllers/ لبدَتْ يتيمةً وهي تحكمُ نطاقَ الدفترِ.
/// </summary>
public sealed class PermissionCatalogCoverageTests
{
    /// <summary>
    /// رمزٌ بلا سمةِ بابٍ ولا ثابتِ خدمةٍ، مسجَّلٌ بسببِهِ لا بسكوتِهِ:
    /// • «branches.view»: قائمةُ الفروعِ تُطلَبُ من صفحةِ الفروعِ ومن «HrDepartments.tsx:81»
    ///   معاً، ومفتاحُ القائمةِ في شاشةِ الأدوارِ لا يسمّي هذا الرمزَ (يسمّي «clients.view»)،
    ///   فربطُهُ يغلقُ صفحةَ الهيكلِ التنظيميِّ على من يملكُها اليومَ.
    /// • «warehouses.view»: «GET /warehouses» مصدرُ القائمةِ المنسدلةِ في «Materials.tsx:192»
    ///   (صفحةٌ بلا مفتاحٍ في قائمةِ التنقّلِ = لكلِّ موظفٍ) وفي «StockMovements.tsx:95»،
    ///   وحاملو الرمزِ ثلاثةٌ فقط، فربطُهُ يسدُّ بابَ مادةٍ يعملُ عليهُ Supportُ وموظفُ المبيعاتِ.
    /// القرارُ المنتظرُ في الحالتينِ بيدِ المالكِ لا الحارسِ: إمّا منحُ الرمزِ للأدوارِ
    /// المستعملةِ فعليّاً ثم ربطُ البابِ، أو تحويلُ الصفحةِ إلى مصدرٍ آخرَ مفتوحٍ مسمّى.
    /// </summary>
    private static readonly HashSet<string> CatalogOnlyRegister = new(StringComparer.Ordinal)
    {
        "branches.view",
        "warehouses.view",
    };

    /// <summary>
    /// أبوابُ المرحلةِ ٥ التي قرأَت رمزَها هنا أولَ مرةٍ: الرمزُ كانَ في الكتالوجِ لا يقرؤُهُ
    /// أحدٌ، فصارَ حاجزاً. القوائمُ النصيةُ التي حُذِفَتْ مع تحوّلِ بابٍ (اثنا عشرَ بابًا)
    /// ليستْ هنا كلها لأنها في سجلِّ التحويلِ عندَ «RoleListRatchetTests»، والبابُ الذي بقيتْ
    /// قائمتُهُ مع رمزِهِ (سمةٌ مضافةٌ على بابٍ له قائمةٌ) مذكورٌ هنا لأنَّ رمزَهُ لم يكنْ
    /// يُقرَأُ قبلَ اليومِ.
    /// </summary>
    private static readonly (string File, string Anchor, string Codes)[] PhaseFiveDoors =
    {
        ("ClientsController.cs", "GetAll", "clients.view"),
        ("ClientsController.cs", "GetLiveStats", "clients.status\", \"clients.view\", \"network.monitor"),
        ("ClientsController.cs", "GetPassword", "clients.password.view"),
        ("ClientsController.cs", "Suspend", "clients.suspend\", \"clients.activate"),
        ("ClientsController.cs", "Activate", "clients.activate"),
        ("ClientsController.cs", "DeletePermanent", "clients.delete.permanent"),
        ("AccountsController.cs", "Create", "accounts.manage"),
        ("AccountsController.cs", "Update", "accounts.manage"),
        ("BranchesController.cs", "CreateBranch", "branches.manage"),
        ("BranchesController.cs", "UpdateBranch", "branches.manage"),
        ("BranchesController.cs", "DeleteBranch", "branches.manage"),
        ("BranchesController.cs", "LinkClients", "branches.manage"),
        ("BranchesController.cs", "LinkTowers", "branches.manage"),
        ("ExpensesController.cs", "Add", "expenses.create"),
        ("FinancialController.cs", "AddExpense", "expenses.create"),
        ("PaymentsController.cs", "GetAll", "payments.view"),
        ("PlansController.cs", "Get", "plans.view\", \"plans.manage"),
        ("PlansController.cs", "GetById", "plans.view\", \"plans.manage"),
        ("PurchasesController.cs", "GetAll", "purchases.view\", \"purchases.manage"),
        ("SalesController.cs", "GetAll", "sales.view\", \"sales.manage"),
        ("StockController.cs", "GetStock", "stock.view"),
        ("StockController.cs", "GetLowStock", "stock.view"),
        ("StockController.cs", "GetMovements", "stock.movements\", \"stock.transfer"),
        ("TicketsController.cs", "GetAll", "tickets.view\", \"tickets.manage"),
        ("TicketsController.cs", "UpdateStatus", "tickets.manage"),
    };

    // ==================== ١) الكتالوجُ ====================

    [Fact]
    public void Catalog_HasNoDuplicateCode()
    {
        var source = StripComments(File.ReadAllText(RepoFile("PermissionSeed.cs")));
        var declared = Regex.Matches(source, @"\bP\(\s*""([^""]+)""").Select(m => m.Groups[1].Value).ToList();

        var dupes = declared.GroupBy(c => c, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(dupes.Count == 0, "رمزٌ مُعلَنٌ مرّتينِ في الكتالوجِ: " + string.Join(", ", dupes));
        Assert.True(declared.Count >= 90, $"الكتالوجُ قرأَ {declared.Count} رمزًا فقط — الماسحُ انكسرَ لا الكتالوجُ.");
    }

    // ==================== ٢) الغطاءُ ====================

    [Fact]
    public void EveryCatalogCode_IsReadByAGuardOrNamedInTheRegister()
    {
        var read = CodesReadByGuards();
        var orphans = CatalogCodes().Where(c => !read.Contains(c) && !CatalogOnlyRegister.Contains(c)).OrderBy(c => c, StringComparer.Ordinal).ToList();

        Assert.True(orphans.Count == 0,
            "رموزٌ في الكتالوجِ لا يقرؤُها حاجزٌ ولا هي في السجلِّ — خانةٌ في الشاشةِ لا تُغيّرُ شيئًا:" +
            Environment.NewLine + string.Join(Environment.NewLine, orphans));
    }

    /// <summary>
    /// السجلُّ مغلقٌ: رمزٌ خرجَ من اليتامى بدخولِهِ «سمةَ بابٍ» يجبُ أن يُحذَفَ من هنا،
    /// ورمزٌ دخلَ إليهِ يسألُ عن سطرٍ وسببٍ ودليلِ ملفٍ لا عن صمتٍ.
    /// </summary>
    [Fact]
    public void CatalogOnlyRegister_IsExactlyTheMeasuredOrphans()
    {
        var read = CodesReadByGuards();
        var orphans = CatalogCodes().Where(c => !read.Contains(c)).ToHashSet(StringComparer.Ordinal);

        Assert.True(CatalogOnlyRegister.SetEquals(orphans),
            "انزاحَ السجلُّ عن القياسِ. اليتيمةُ اليومَ [" + string.Join(", ", orphans.OrderBy(c => c, StringComparer.Ordinal)) +
            "] والسجلُّ [" + string.Join(", ", CatalogOnlyRegister.OrderBy(c => c, StringComparer.Ordinal)) + "]");
    }

    /// <summary>حارسٌ لا يلمسُ Services/ يُحصي «…view.all» يتيمةً وهي تحكمُ نطاقَ الدفترِ.</summary>
    [Fact]
    public void Scanner_SeesTheServiceReads_NotOnlyControllers()
    {
        foreach (var code in new[] { "invoices.view.all", "payments.view.all", "subscriptions.view.all" })
        {
            Assert.Contains(code, ServiceConstCodes().Keys, StringComparer.Ordinal);
            Assert.True(ServiceConstUsages(code) > 0, $"الثابتُ «{code}» معلنٌ في الخدمةِ ولا يطلبُهُ أحدٌ: الرمزُ ميتٌ.");

            // القارئُ الصارمُ لا يُسقطُ قارئاً حيّاً: الثلاثةُ تُمرَّرُ إلى «SeesAllAsync» و
            // «NarrowByActorAsync» و«IsVisibleAsync»، فوجودُها هنا هو الدليلُ على أنَّ
            // التضييقَ أصابَ النصوصَ التي لا تسألُ منحاً ولم يُصبِ البوابَ العاملةَ.
            Assert.Contains(code, CodesReadByGuards(), StringComparer.Ordinal);
        }

        Assert.DoesNotContain("clients.view", ServiceConstCodes().Keys, StringComparer.Ordinal);
    }

    /// <summary>
    /// استنباطُ قائمةِ القرّاءِ قد ينكسرُ بصمتٍ فيبدو كلُّ رمزٍ يتيماً. الواقعةُ تسمّي
    /// الطريقةِ المستنبطةَ وتُثبِتُ عدَّها، فتُفرَّقُ «تغيَّرَ التوقيعُ» عن «انكسرَ الماسحُ».
    /// </summary>
    [Fact]
    public void GrantConsultingApis_AreDerivedFromSignatures_NotFromHunches()
    {
        var apis = GrantConsultingApis();
        Assert.True(apis.Count >= 5,
            $"لم تُستنبَطْ إلا {apis.Count} طريقةٍ تسألُ المنحَ: تغيَّرَ توقيعُ الخِدماتِ فلا يُثبَتُ قارئٌ بصلاحيةٍ.");
        foreach (var name in new[] { "HasAsync", "HasAnyAsync", "SeesAllAsync", "IsVisibleAsync", "NarrowByActorAsync" })
            Assert.Contains(name, apis, StringComparer.Ordinal);

        // ما يأخذُ نصّاً ولا يسألُ منحاً يبقى خارجَ القائمةِ، وإلا عادَ الثقبُ من بابٍ آخرَ.
        Assert.DoesNotContain("AddWithValue", apis, StringComparer.Ordinal);
        Assert.DoesNotContain("GetRolePermissionCodesAsync", apis, StringComparer.Ordinal);
    }

    /// <summary>
    /// الثقبُ الذي كانَ: «Services/SubscriberImportService.cs:112» يُعرِّفُ اسمَ قفلِ MySQL
    /// ثابتاً منقّطاً، فكانَ يُحسَبُ قارِئَ صلاحيةٍ ويُغلِفُ يتيماً لو اتّفقَ أن يحملَ اسمَ رمزٍ
    /// في الكتالوجِ. اليومَ الماسحُ يراهُ ثابتاً ولا يحسبُهُ قارئاً، لأنَّهُ يُمرَّرُ إلى
    /// «AddWithValue» لا إلى طريقةٍ تسألُ المنحَ.
    /// </summary>
    [Fact]
    public void NonPermissionConst_IsNotCountedAsAGuardReader()
    {
        const string lockCode = "shamstc.subscriber_import";

        Assert.True(ServiceConstCodes().TryGetValue(lockCode, out var constName),
            "لم يرَ الماسحُ ثابتَ القفلِ: تغيَّرَ شكلُ التعريفِ فليتأكّدِ الحارسُ قبلَ الحكمِ.");
        Assert.Equal("ImportLockName", constName);
        Assert.True(ServiceConstUsages(lockCode) > 0, "ثابتُ القفلِ مُستعمَلٌ فعلاً — والفرقُ بينَهُ وبينَ القارئِ سؤالُ المنحِ لا الذكرُ في سطرٍ.");
        Assert.False(UsedAsGrantArgument(constName!, GrantConsultingApis()));
        Assert.DoesNotContain(lockCode, CodesReadByGuards(), StringComparer.Ordinal);
    }

    /// <summary>
    /// ما انزاحَ عندَ دمجِ 2027-01-02: أبوابُ يدِ المالِ تُسألُ بأسلوبِ المجموعةِ لا بأسلوبِ
    /// الندبةِ («Services/CashBoxService.cs»: «codes.Contains(MoneyAuthority.RateOverride)» و
    /// «…WideScopeWrite»)، وحارسُ «#426» لم يكنْ يرى إلّا الندبةَ. القاعدةُ تُوسَّعُ هنا لا
    /// السجلُّ: الرمزَانِ مقروءانِ فعلاً، فلا يُكتَبانِ في «CatalogOnlyRegister» كذِباً،
    /// ويبقى السجلُّ مغلقاً على اليتيمتَيْنِ (branches.view وwarehouses.view).
    /// السالبُ مُثبَتٌ معَ الموجبِ: متغيّرٌ لا مصدرَ لهُ من بابِ المنحِ لا يُحصي قارِئاً.
    /// </summary>
    [Fact]
    public void MembershipQueryOnAGrantSet_IsCountedAsARead()
    {
        var providers = GrantSetProviders();
        foreach (var name in new[] { "EffectiveCodesAsync", "CodesAsync" })
            Assert.Contains(name, providers, StringComparer.Ordinal);

        Assert.Equal("CashBoxService.cs", UsedAsCodeQuery("RateOverride", providers));
        Assert.Equal("CashBoxService.cs", UsedAsCodeQuery("WideScopeWrite", providers));
        foreach (var code in new[] { "cashboxes.rate.override", "cashboxes.scope.wide" })
            Assert.Contains(code, CodesReadByGuards(), StringComparer.Ordinal);

        var carried = GrantSetVariables("var codes = await MoneyAuthority.CodesAsync(_context, userId);\n", providers);
        Assert.Equal(new[] { "codes" }, carried.Order(StringComparer.Ordinal).ToArray());

        Assert.Empty(GrantSetVariables("var other = new HashSet<int>();\n if (other.Contains(RateOverride)) return 1;\n", providers));
    }

    // ==================== ٣) لا رمزٌ خارجَ الكتالوجِ ====================

    [Fact]
    public void NoGuardReadsACode_ThatTheCatalogDoesNotKnow()
    {
        var catalog = CatalogCodes();
        var strays = AttributeCodes().Where(c => !catalog.Contains(c)).OrderBy(c => c, StringComparer.Ordinal).ToList();

        Assert.True(strays.Count == 0,
            "سمةُ بابٍ تسمّي رمزًا ليسَ في الكتالوجِ، فلا منحَ لهُ ولا شاشةُ تُعطيهِ — البابُ يُغلَقُ على كلِّ أحدٍ:" +
            Environment.NewLine + string.Join(Environment.NewLine, strays));
    }

    // ==================== ٤) الجدولُ في «API.md» ====================

    /// <summary>
    /// كتالوجٌ لا تُقرَأُ صفحاتُهُ وعدٌّ لا مراجعةَ فيه: §١٦ من «API.md» جدولٌ يولّدُهُ
    /// سكربتٌ من «PermissionSeed.cs»، والحارسُ يمنَعُ أن ينجوَ سطرٌ بعدَ حذفِ رمزٍ أو أن
    /// يُولَدَ رمزٌ بلا ذكرٍ. العضويةُ تُقاسُ بالمحاطِ بالظفرَينِ لا بالاسمِ العاري، لأنَّ
    /// «clients.view» نصٌّ داخلَ «clients.view.all» فالبحثُ العاري يمرُّ السطرَ الناقصَ.
    /// </summary>
    [Fact]
    public void EveryCatalogCode_IsNamedInThisTable()
    {
        var doc = File.ReadAllText(RepoFile("API.md"));
        var catalog = CatalogCodes();
        var missing = catalog.Where(c => !doc.Contains("`" + c + "`", StringComparison.Ordinal))
            .OrderBy(c => c, StringComparer.Ordinal).ToList();

        Assert.True(missing.Count == 0,
            "رموزٌ في الكتالوجِ لا ذكرَ لها في جدولِ «API.md» §١٦ — لا يُراجَعُ ما لا يُقرَأُ:" +
            Environment.NewLine + string.Join(Environment.NewLine, missing));

        var ghost = TableCodes(doc).Where(c => !catalog.Contains(c)).OrderBy(c => c, StringComparer.Ordinal).ToList();

        Assert.True(ghost.Count == 0,
            "رموزٌ في جدولِ «API.md» ليستْ في الكتالوجِ — رمزٌ ماتَ وبقيَ وعدُهُ مقروءًا في الشاشةِ:" +
            Environment.NewLine + string.Join(Environment.NewLine, ghost));
    }

    /// <summary>العمودُ الثاني من جدولِ §١٦ («| المجموعةُ | الرمزُ | …»): الرمزُ بين ظفرَينِ.</summary>
    private static HashSet<string> TableCodes(string doc)
    {
        var lines = doc.Split('\n');
        var start = Array.FindIndex(lines, l => l.StartsWith("| المجموعةُ | الرمزُ |", StringComparison.Ordinal));
        Assert.True(start >= 0, "لا جدولَ صلاحياتٍ في «API.md» — حُذِفَ §١٦ أم تغيَّرَ صدرُهُ؟");

        var found = new HashSet<string>(StringComparer.Ordinal);
        for (var i = start + 2; i < lines.Length && lines[i].StartsWith("|", StringComparison.Ordinal); i++)
        {
            var cells = lines[i].Split('|');
            if (cells.Length < 3) continue;
            var cell = cells[2].Trim();
            if (cell.StartsWith("`", StringComparison.Ordinal) && cell.EndsWith("`", StringComparison.Ordinal) && cell.Length > 2)
                found.Add(cell[1..^1]);
        }

        return found;
    }

    // ==================== ٥) أبوابُ المرحلةِ ٥ ====================

    [Theory]
    [MemberData(nameof(PhaseFiveDoorRows))]
    public void PhaseFiveDoor_GuardsItsRecordedCodes(string file, string anchor, string codes)
    {
        var block = GuardBlock(file, "method:" + anchor);
        OrdinalText.Has($"[HasPermission(\"{codes}\")]", block, $"{file}.{anchor}");
    }

    public static TheoryData<string, string, string> PhaseFiveDoorRows()
    {
        var rows = new TheoryData<string, string, string>();
        foreach (var (file, anchor, codes) in PhaseFiveDoors) rows.Add(file, anchor, codes);
        return rows;
    }

    // ==================== القرّاءُ ====================

    private static HashSet<string> CatalogCodes()
    {
        var source = StripComments(File.ReadAllText(RepoFile("PermissionSeed.cs")));
        return Regex.Matches(source, @"\bP\(\s*""([^""]+)""")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// كلُّ رمزٍ يقرؤُهُ حاجزٌ: سمةُ بابٍ في Controllers/، أو ثابتُ خدمةٍ يُمرَّرُ ندبةً
    /// (argument) لطريقةٍ تسألُ المنحَ، أو ثابتٌ يُسألُ عن عضويتِهِ في مجموعةٍ حُمِلَتْ من
    /// مصدرِ الرموزِ الفعليةِ. لا يكفي أن يُذكَرَ الثابتُ ولا أن يُستعمَلَ:
    /// «استُعمِلَ» غيرُ «سُئِلَ عنهُ»، واسمُ قفلِ MySQL ثابتٌ منقّطٌ في Services/ كما
    /// يُرى أدناه في «NonPermissionConst_IsNotCountedAsAGuardReader».
    /// </summary>
    private static HashSet<string> CodesReadByGuards()
    {
        var read = new HashSet<string>(AttributeCodes(), StringComparer.Ordinal);
        var apis = GrantConsultingApis();
        var providers = GrantSetProviders();
        foreach (var (code, name, _) in ServiceConsts())
        {
            if (UsedAsGrantArgument(name, apis) || UsedAsCodeQuery(name, providers) != null) read.Add(code);
        }

        return read;
    }

    /// <summary>«[HasPermission("a", "b")]» — الحجةُ الموضعِيَّةُ «params string[]» كلها، بلا شروحٍ.</summary>
    private static HashSet<string> AttributeCodes()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Controllers"), "*.cs"))
        {
            var code = StripComments(File.ReadAllText(file));
            foreach (Match attr in Regex.Matches(code, @"\[HasPermission\((?<args>[^)]*)\)", RegexOptions.Singleline))
            {
                foreach (Match s in Regex.Matches(attr.Groups["args"].Value, @"""([^""]+)"""))
                    found.Add(s.Groups[1].Value);
            }
        }

        return found;
    }

    /// <summary>رمزٌ → اسمُ ثابتِهِ، في «Services/» فقط: «public const string X = "a.b";».</summary>
    private static Dictionary<string, string> ServiceConstCodes()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (code, name, _) in ServiceConsts()) map[code] = name;
        return map;
    }

    /// <summary>ثوابتُ «Services/» المنقّطةُ: (الرمزُ، اسمُ الثابتِ، ملفُّهُ). «PermissionService» مستثناةٌ: هي الحاجزُ لا القارئُ.</summary>
    private static List<(string Code, string Name, string File)> ServiceConsts()
    {
        var found = new List<(string, string, string)>();
        var dir = Path.Combine(RepositoryRoot(), "Services");
        if (!Directory.Exists(dir)) return found;

        foreach (var file in Directory.GetFiles(dir, "*.cs"))
        {
            if (string.Equals(Path.GetFileName(file), "PermissionService.cs", StringComparison.Ordinal)) continue;
            var code = StripComments(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(code,
                         @"\bconst\s+string\s+(?<name>\w+)\s*=\s*""(?<c>[a-z_][a-z0-9_]*(?:\.[a-z0-9_]+)+)"""))
            {
                found.Add((m.Groups["c"].Value, m.Groups["name"].Value, Path.GetFileName(file)));
            }
        }

        return found;
    }

    /// <summary>
    /// البوابةُ التي تسألُ المنحَ فعلاً، مستنبطةٌ من التواقيعِ لا مكتوبةٌ يدّاً: كلُّ طريقةٍ
    /// عامةٍ في «PermissionService» أو «ActorScopeService» تأخذُ معاملَ نصٍّ اسمه «code» أو
    /// «codes» أو «permissionCode» أو «permissionCodes». طريقةٌ جديدةٌ تسألُ المنحَ تدخلُ
    /// القائمةَ بكتابةِ نفسِها، و«AddWithValue» لا تدخلُها مهما تلقّتْ نصّاً — فاسمُ قفلٍ أو
    /// مفتاحُ إعدادٍ لا يفتحُ باباً. أمّا «SetRoleTemplateAsync» فتكتبُ المنحَ ولا تسألُها،
    /// ومعاملُها «IReadOnlyCollection&lt;string&gt; codes» خارجَ القاعدةِ عمداً.
    /// </summary>
    private static HashSet<string> GrantConsultingApis()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in new[] { "PermissionService.cs", "ActorScopeService.cs" })
        {
            var path = Path.Combine(RepositoryRoot(), "Services", file);
            if (!File.Exists(path)) continue;

            var source = StripComments(File.ReadAllText(path));
            foreach (Match m in Regex.Matches(source,
                         @"\bpublic\b[^(;{=]*?\b(?<name>\w+)\s*(?:<[^<>]*>)?\s*\((?<params>[^)]*)\)", RegexOptions.Singleline))
            {
                if (Regex.IsMatch(m.Groups["params"].Value, @"\bstring(?:\[\])?\s+(?:code|codes|permissionCode|permissionCodes)\b"))
                    names.Add(m.Groups["name"].Value);
            }
        }

        return names;
    }

    /// <summary>
    /// مصادرُ مجموعةِ الرموزِ الفعليةِ، مستنبطةٌ من التواقيعِ لا مكتوبةٌ يدّاً: كلُّ طريقةٍ عامةٍ
    /// في «PermissionService» أو «ActorScopeService» أو «MoneyAuthority» تُرجِعُ
    /// «HashSet&lt;string&gt;». هذهِ هي الأبوابُ التي يقرأُ منها حارسُ البابِ منحَ الموظفِ،
    /// فسؤالُ عضويةٍ في ناتجِها سؤالٌ للمنحِ لا ذكرٌ في سطرٍ.
    /// </summary>
    private static HashSet<string> GrantSetProviders()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in new[] { "PermissionService.cs", "ActorScopeService.cs", "MoneyAuthority.cs" })
        {
            var path = Path.Combine(RepositoryRoot(), "Services", file);
            if (!File.Exists(path)) continue;

            var source = StripComments(File.ReadAllText(path));
            foreach (Match m in Regex.Matches(source,
                         @"\bpublic\b[^;{=]*?\b(?:Task<\s*)?HashSet<string>\s*>?\s*(?<name>\w+)\s*\(", RegexOptions.Singleline))
                names.Add(m.Groups["name"].Value);
        }

        return names;
    }

    /// <summary>أسماءُ ما حُمِلَ في هذا الملفِّ من مصدرِ الرموزِ الفعليةِ («var codes = await MoneyAuthority.CodesAsync(…)»).</summary>
    private static HashSet<string> GrantSetVariables(string source, HashSet<string> providers)
    {
        var vars = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(source, @"\b(?<v>\w+)\s*=\s*(?:await\s+)?(?:\w+\.)?(?<m>\w+)\s*\("))
        {
            if (providers.Contains(m.Groups["m"].Value)) vars.Add(m.Groups["v"].Value);
        }

        return vars;
    }

    /// <summary>
    /// أسلوبُ السؤالِ الواحدِ: «codes.Contains(MoneyAuthority.RateOverride)» — المجموعةُ تُحمَلُ
    /// مرةً في الرحلةِ ثم تُسألُ أبوابُها، فلا تُعادُ قراءةُ صفِّ الموظفِ وقالبِهِ لكلِّ صندوقٍ.
    /// الماسحُ قبلَ الدمجِ كانَ يرى الندبةَ وحدَها، فبدَت ثلاثةُ أبوابِ يدِ المالِ يتيمةً وهي حيّةٌ.
    /// الضيقُ باقٍ: «Contains» على مجموعةٍ لا مصدرَ لهُ من بابِ المنحِ لا يُحسَبُ قراءةً، و«Contains»
    /// على اسمِ قفلِ MySQL كذلكَ («NonPermissionConst_IsNotCountedAsAGuardReader»).
    /// </summary>
    private static string? UsedAsCodeQuery(string constName, HashSet<string> providers)
    {
        var root = RepositoryRoot();
        var pattern = new Regex(@"\b(?<v>\w+)\s*\.\s*Contains\s*\(\s*(?:\w+\.)?" + Regex.Escape(constName) + @"\s*\)");
        foreach (var search in new[] { "Services", "Controllers", "Helpers", "Middleware" })
        {
            var dir = Path.Combine(root, search);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.GetFiles(dir, "*.cs"))
            {
                var source = StripComments(File.ReadAllText(file));
                var vars = GrantSetVariables(source, providers);
                foreach (Match m in pattern.Matches(source))
                {
                    if (vars.Contains(m.Groups["v"].Value)) return Path.GetFileName(file);
                }
            }
        }

        return null;
    }

    /// <summary>هل نُديَ الثابتُ إلى طريقةٍ تسألُ المنحَ في موضعٍ واحدٍ على الأقلِّ؟</summary>
    private static bool UsedAsGrantArgument(string constName, HashSet<string> apis)
    {
        var root = RepositoryRoot();
        var pattern = new Regex(@"\b" + Regex.Escape(constName) + @"\b");
        foreach (var search in new[] { "Services", "Controllers", "Helpers", "Middleware" })
        {
            var dir = Path.Combine(root, search);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.GetFiles(dir, "*.cs"))
            {
                var source = StripComments(File.ReadAllText(file));
                foreach (Match occ in pattern.Matches(source))
                {
                    var lineStart = source.LastIndexOf('\n', occ.Index) + 1;
                    var lineEnd = source.IndexOf('\n', occ.Index);
                    if (lineEnd < 0) lineEnd = source.Length;
                    var line = source.Substring(lineStart, lineEnd - lineStart);
                    if (line.Contains("const string", StringComparison.Ordinal)) continue;
                    var callee = EnclosingCallName(source, occ.Index);
                    if (callee != null && apis.Contains(callee)) return true;
                }
            }
        }

        return false;
    }

    /// <summary>اسمُ الطريقةِ التي تُغلقُ القوسَ الذي يسبحُ فيهِ المؤشَّرُ — بالعدِّ الخلفيِّ للأقواسِ.</summary>
    private static string? EnclosingCallName(string source, int index)
    {
        var depth = 0;
        for (var i = index - 1; i >= 0; i--)
        {
            var c = source[i];
            if (c == ')') depth++;
            else if (c != '(') continue;
            else if (depth > 0) depth--;
            else
            {
                var end = i - 1;
                while (end >= 0 && char.IsWhiteSpace(source[end])) end--;
                var start = end;
                while (start >= 0 && (char.IsLetterOrDigit(source[start]) || source[start] == '_')) start--;
                var name = source.Substring(start + 1, end - start);
                return name.Length == 0 ? null : name;
            }
        }

        return null;
    }

    /// <summary>كمُّ مواضعِ استعمالِ اسمِ الثابتِ خارجَ سطرِ تعريفِهِ — «معلَنٌ ولا يُطلَبُ» ميتٌ.</summary>
    private static int ServiceConstUsages(string code)
    {
        if (!ServiceConstCodes().TryGetValue(code, out var name)) return 0;

        var uses = 0;
        var root = RepositoryRoot();
        var pattern = new Regex(@"\b" + Regex.Escape(name) + @"\b");
        foreach (var search in new[] { "Services", "Controllers", "Helpers", "Middleware" })
        {
            var dir = Path.Combine(root, search);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.GetFiles(dir, "*.cs"))
            {
                var lines = StripComments(File.ReadAllText(file)).Split('\n');
                foreach (var line in lines)
                {
                    if (!pattern.IsMatch(line)) continue;
                    if (line.Contains("const string", StringComparison.Ordinal)) continue;
                    uses++;
                }
            }
        }

        return uses;
    }

    /// <summary>أسطرُ الوسومِ السابقةُ لإعلانِ الصنفِ أو الطريقةِ، بعدَ حذفِ التعليقاتِ.</summary>
    private static string GuardBlock(string file, string anchor)
    {
        var source = StripComments(File.ReadAllText(RepoFile("Controllers", file)));
        var lines = source.Split('\n');

        var index = anchor.StartsWith("method:", StringComparison.Ordinal)
            ? Array.FindIndex(lines, l => Regex.IsMatch(l,
                $@"public\s+(?:async\s+)?(?:Task<[^()]*>|IActionResult)\s+{Regex.Escape(anchor[7..])}\s*\("))
            : Array.FindIndex(lines, l => Regex.IsMatch(l, $@"class\s+{Regex.Escape(anchor[6..])}\b"));

        Assert.True(index >= 0, $"لم يُعثر على \"{anchor}\" في {file}: تغيَّرَ اسمُ البابِ فلا يُثبَتُ غطاؤُهُ.");

        var collected = new List<string>();
        for (var i = index - 1; i >= 0; i--)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0) continue;
            if (!trimmed.StartsWith("[", StringComparison.Ordinal)) break;
            collected.Insert(0, trimmed);
        }

        Assert.True(collected.Count > 0, $"لا وسومَ قبلَ \"{anchor}\" في {file}.");
        return string.Join("\n", collected);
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
    /// التعليقاتُ خارجَ النصِّ: الشرحُ بالعربيةِ يذكرُ الأكوادَ كثيرًا، ولو عدَّها الماسحُ
    /// قراءةً لانقلبَ كلُّ سطرِ شرحٍ بابًا. الأسطرُ تُحفَظُ فيبقى رقمُها دالًاّ.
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
                if (c == '\\' && i + 1 < source.Length)
                {
                    kept.Append(source[i + 1]);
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
                continue;
            }

            if (c == '/' && next == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n') kept.Append('\n');
                    i++;
                }

                i += 2;
                continue;
            }

            kept.Append(c);
            i++;
        }

        return kept.ToString();
    }
}
