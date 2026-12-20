using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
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
/// الشقُّ الثاني عقدُ الفاعلِ في «فواتير الاشتراك»: الحقلُ والشرطُ لا يُستنتَجانِ من
///سلوكٍ بلا قاعدةٍ، بل يُمنَعُ أن يختفيا لأنَّ أحداً أعادَ كتابةَ الاستعلامِ براحةٍ.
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
    /// بوابةُ الجرسِ قائمةُ أدوارٍ لا صلاحيةٌ، فتسبقُ «dashboard.view»: من لا يفتحُ
    /// الصفحةَ يقرَعُ لهُ الجرسُ في الشريطِ. هذا حارسُ واقعٍ لا قرارِ تصميمٍ — يُذكِّرُ
    /// بقائهما معاً، فلا تُقلَبُ الواحدةُ على الأخرى بغيرِ علمِ المالكِ (الجرسُ يبقى
    /// لغيرِ الموظفينَ في الشاشةِ نفسِها).
    /// </summary>
    [Fact]
    public void Bell_GateAndPageGate_AreKnownToDiffer()
    {
        var code = Read("Controllers/DashboardController.cs");
        Assert.Contains("[Authorize(Roles = \"Admin,Accountant,Support,Employee,Technician,SalesPerson\")]",
            code, StringComparison.Ordinal);
        Assert.Contains("[HasPermission(\"dashboard.view\")]", code, StringComparison.Ordinal);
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

        // الشرطُ نفسُهُ: يدُ الطالبِ أو سطرٌ بلا صاحبٍ.
        var rule = MethodBody(service, "NarrowByActorAsync");
        Assert.Contains("CreatedByUserId == null", rule, StringComparison.Ordinal);
        Assert.Contains("CreatedByUserId == me", rule, StringComparison.Ordinal);
    }

    [Fact]
    public void ActorRule_IsGatedByCatalogPermissionNotByUiFlag()
    {
        var service = StripComments(Read("Services/InvoiceService.cs"));
        var gate = MethodBody(service, "SeesAllInvoicesAsync");
        // الدورُ المشرفُ أولاً، ثمَ القدحُ الصريحُ من الكتالوجِ — لا واسمٌ في الواجهةِ.
        Assert.Contains("BranchScopeService.IsSupervisorRole(scope.Role)", gate, StringComparison.Ordinal);
        Assert.Contains("\"invoices.view.all\"", gate, StringComparison.Ordinal);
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
        var root = RepositoryRoot();
        var skipped = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BillingAutomationJob.cs"] = "تُترَكُ NULL عمداً",
        };

        var sites = 0;
        var missing = new List<string>();
        foreach (var folder in new[] { "Controllers", "Services" })
        {
            foreach (var file in Directory.GetFiles(Path.Combine(root, folder), "*.cs"))
            {
                var name = Path.GetFileName(file);
                var raw = File.ReadAllText(file);
                var code = StripComments(raw);
                var at = 0;
                while ((at = code.IndexOf("new Invoice", at, StringComparison.Ordinal)) >= 0)
                {
                    var start = at;
                    at += "new Invoice".Length;
                    // «new InvoiceItem» و«new InvoicePage» ليسا فاتورةً — الحرفُ التالي
                    // يفصلُ، وإلا عدَّ الماسحُ سطراً لا يوسمُ شيئاً ونقَصَ عددُ المواقع.
                    if (at < code.Length && (char.IsLetterOrDigit(code[at]) || code[at] == '_')) continue;
                    var open = code.IndexOf('{', at);
                    if (open < 0) break;
                    var block = code[open..BlockEnd(code, open)];
                    sites++;
                    if (block.Contains("CreatedByUserId", StringComparison.Ordinal)) continue;
                    if (skipped.TryGetValue(name, out var reason)
                        && raw.Contains(reason, StringComparison.Ordinal)) continue;
                    missing.Add($"{name}:{LineOf(code, start)}");
                }
            }
        }

        Assert.True(sites >= 7, $"الماسحُ لم يجدْ مساراتِ الإنشاءِ المعروفةَ ({sites})");
        Assert.Empty(missing);
    }

    // ==================== أدواتُ القراءةِ ====================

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
        var at = code.IndexOf($" {method}(", StringComparison.Ordinal);
        Assert.True(at >= 0, $"لم يُعثَر على {method} — تغيَّرَ الاسمُ أم حُذفَ المسارُ؟");
        var open = code.IndexOf('{', at);
        Assert.True(open > at, $"لا جسمَ للمنفذِ {method}");
        return code[open..BlockEnd(code, open)];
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
