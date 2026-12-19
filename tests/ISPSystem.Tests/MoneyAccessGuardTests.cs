using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// شاشةٌ محجوبةٌ عن موظفٍ ليست حمايةً ما دامَ نفسُ الرقمِ يُقرأُ بالمعرّفِ مباشرة: هذا
/// الحاجزُ يعدُّ كلَّ فعلٍ في المتحكِّماتِ يقرأُ جداولَ المالِ عبرَ «_context» ويسألُ هل
/// أغلقَهُ أحدٌ — بحارسِ كتالوجٍ أو بحصرِ أدوارٍ — على الفعلِ أو على الصنفِ. ما يبقى مفتوحاً
/// يجبُ أن يكونَ اسماً مكتوباً هنا بسببِهِ، لا عدداً لم ينظرْ إليهِ أحدٌ: فعلٌ ماليٌّ جديدٌ
/// بلا بوابةٍ يُفشلُ البوابةَ بدلَ أن يمرَّ في صمتِ الماسح.
/// </summary>
public sealed class MoneyAccessGuardTests
{
    /// <summary>
    /// الاستثناءُ الوحيدُ المقَرُّ: فواتيرُ بوابةِ العميلِ تقرأُ من معرّفِ صاحبِها في التوكنِ،
    /// فصلاحيةُ موظفٍ لا معنى لها على بياناتِ نفسِهِ المحصورَةِ أصلاً.
    /// </summary>
    private static readonly Dictionary<string, string> NamedExceptions = new(StringComparer.Ordinal)
    {
        ["InvoicesController.GetClientInvoices"] =
            "بوابةُ العميلِ تقرأُ فاتورتَها من معرّفِ صاحبِها في التوكنِ لا من صلاحيةِ موظفٍ",
    };

    private static readonly string[] MoneyTables =
    {
        "Payments", "Expenses", "Invoices", "InvoiceItems", "CashBoxes", "CashTransactions",
        "PayrollRuns", "PayrollItems", "Accounts", "JournalEntries", "Sales", "Purchases",
    };

    private static readonly Regex Catalog = new(@"\[HasPermission\(", RegexOptions.Compiled);
    private static readonly Regex Roles = new(@"\[Authorize\(\s*Roles", RegexOptions.Compiled);

    [Fact]
    public void EveryMoneyReadingAction_EitherCarriesAGateOrIsNamedHere()
    {
        var (unguarded, gated) = Scan();

        // ماسحٌ لا يجدُ شيئاً أخضرُ من ماسحٍ يعمل: عددُ المحروسينَ إثباتٌ أنَّ العقدَ قُرِئَ
        // وأنَّ حذفَ البوّاباتِ جملةً لا يمرُّ كفرصةٍ ضائعة.
        Assert.True(gated >= 20,
            $"لم يُعثر إلا على {gated} فعلٍ ماليٍّ محروسٍ — انكسرَ الماسحُ أم أُزيلتِ البوّاباتُ؟");

        var unexpected = unguarded.Where(kv => !NamedExceptions.ContainsKey(kv.Key))
            .Select(kv => $"{kv.Key} ← {kv.Value}")
            .ToList();

        Assert.True(unexpected.Count == 0,
            "أفعالٌ تقرأُ المالَ بلا بوابةٍ مسمّاةٍ:" + Environment.NewLine +
            string.Join(Environment.NewLine, unexpected));

        // كلُّ استثناءٍ مسمّىً يجبُ أن يكونَ باقياً: قائمةُ عفوٍ عن أفعالٍ زالتْ تُخفي
        // حاجزاً أُزيلَ ويُظنُّ أنها لا تزالُ تُجرَّب.
        var alive = new HashSet<string>(unguarded.Keys, StringComparer.Ordinal);
        var stale = NamedExceptions.Keys.Where(k => !alive.Contains(k)).ToList();
        Assert.True(stale.Count == 0,
            "استثناءاتٌ مسمّاةٌ لم تعدْ موجودةً — زالتِ النقطةُ أم صارتْ محروسةً فليُمحَ الاسمُ: " +
            string.Join(", ", stale));
    }

    /// <summary>
    /// البوّابةُ الخلفيةُ تُطابقُ ما تسميهِ الواجهةُ نفسُها: من لا تُعرَضُ لهُ القائمةُ لا
    /// يقرأُ مسارَها، ومن تُعرَضُ لهُ لا يُطرَدُ في منتصفِ الشاشةِ برقمٍ أحمر.
    /// </summary>
    [Fact]
    public void MoneyEndpoints_GateOnTheSameCodesTheUiMenuNames()
    {
        var root = RepositoryRoot();
        var dashboard = File.ReadAllText(Path.Combine(root, "Controllers", "DashboardController.cs"));
        var users = File.ReadAllText(Path.Combine(root, "Controllers", "UsersController.cs"));
        var cashFlow = File.ReadAllText(Path.Combine(root, "Controllers", "CashFlowController.cs"));
        var financial = File.ReadAllText(Path.Combine(root, "Controllers", "FinancialController.cs"));
        var expenses = File.ReadAllText(Path.Combine(root, "Controllers", "ExpensesController.cs"));
        var invoices = File.ReadAllText(Path.Combine(root, "Controllers", "InvoicesController.cs"));
        var nav = File.ReadAllText(Path.Combine(root, "frontend", "src", "components", "Layout.tsx"));

        // إجمالياتُ العمرِ تقريرٌ ماليٌّ لا مؤشّرُ يومٍ، واللوحةُ تراها النافذةُ والدعمُ.
        Assert.True(GuardCodes(dashboard, "[HttpGet(\"stats\")]", out var stats));
        OrdinalText.Has("reports.financial", stats, "إحصاءاتُ اللوحةِ العامةِ تتبعُ التقاريرَ الماليةَ");
        Assert.True(GuardCodes(dashboard, "[HttpGet]", out var board));
        OrdinalText.Has("dashboard.view", board, "بوابةُ اللوحةِ هي كودُ قائمتِها");

        Assert.True(GuardCodes(users, "[HttpGet(\"{id}\")]", out var card));
        OrdinalText.Has("users.view", card, "بطاقةُ الموظفِ تتبعُ قائمةَ الموظفينِ");

        Assert.True(GuardCodes(expenses, "[HttpGet]", out var expense));
        OrdinalText.Has("expenses.view", expense, "قائمةُ المصروفاتِ قراءةٌ محسوبةٌ");

        // قائمةُ الفواتيرِ كانت أدواراً لا صلاحيةً: من مُنحَ «فواتير الاشتراك» فرديّاً
        // رأى القائمةَ في الواجهةِ ثم طُرِدَ برقمٍ أحمرَ أولَ ضغطةٍ.
        Assert.True(GuardCodes(invoices, "[HttpGet]", out var invoiceList));
        OrdinalText.Has("invoices.view", invoiceList, "بوابةُ قائمةِ الفواتيرِ هي كودُ قائمتِها");
        OrdinalText.Has("'invoices.view'", nav, "شرطُ قائمةِ فواتيرِ الاشتراكِ في الواجهةِ");

        // صنفٌ كلُّهُ بحارسٍ واحدٍ: كلُّ ما يُضافُ إلى الماليةِ أو الصناديقِ يولَدُ محروساً.
        OrdinalText.Has("[HasPermission(\"reports.view\", \"reports.financial\")]",
            financial[..financial.IndexOf("class FinancialController", StringComparison.Ordinal)],
            "بوابةٌ صنفيةٌ على الماليةِ تطابقُ شرطَ القائمةِ");
        OrdinalText.Has("[HasPermission(\"cashboxes.view\")]",
            cashFlow[..cashFlow.IndexOf("class CashFlowController", StringComparison.Ordinal)],
            "حركةُ الصناديقِ بقدرِ صلاحيةِ الصناديقِ");

        OrdinalText.Has("'cashboxes.view'", nav, "شرطُ قائمةِ حركةِ الصناديقِ في الواجهةِ");
        OrdinalText.Has("'reports.financial', 'reports.view'", nav, "شرطُ قائمةِ الماليةِ في الواجهةِ");
    }

    /// <summary>`(فعلٌ بلا بوابةٍ، عددُ الأفعالِ المحروسةِ)` — المفتاحُ «الملف.الدالة».</summary>
    private static (Dictionary<string, string> Unguarded, int Gated) Scan()
    {
        var money = new Regex(@"_context\.(" + string.Join("|", MoneyTables) + @")\b");
        var unguarded = new Dictionary<string, string>(StringComparer.Ordinal);
        var gated = 0;

        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Controllers"), "*.cs"))
        {
            var code = StripComments(File.ReadAllText(file));
            var cut = code.IndexOf("class ", StringComparison.Ordinal);
            var classGate = cut > 0 && (Catalog.IsMatch(code[..cut]) || Roles.IsMatch(code[..cut]));
            var className = Path.GetFileNameWithoutExtension(file);

            foreach (Match action in Regex.Matches(code, @"\[Http(?:Get|Post|Put|Delete)[^\]]*\]"))
            {
                var after = code[(action.Index + action.Length)..];
                var open = after.IndexOf('{');
                if (open < 0) continue;

                var signature = after[..open];
                if (!signature.Contains('(')) continue;
                var name = Regex.Match(signature, @"Task<IActionResult>\s+(?<n>[A-Za-z_][A-Za-z0-9_]*)").Groups["n"].Value;
                if (name.Length == 0) continue;

                var body = after[..BlockEnd(after, open)];
                if (!money.IsMatch(body)) continue;

                // الكتلةُ السابقةُ تحملُ ما كُتبَ قبلَ خاصيةِ المسارِ من حرسٍ.
                var window = PrecedingAttributes(code, action.Index) + action.Value + signature;
                if (classGate || Catalog.IsMatch(window) || Roles.IsMatch(window))
                {
                    gated++;
                    continue;
                }

                var line = code[..action.Index].Count(c => c == '\n') + 1;
                unguarded.TryAdd($"{className}.{name}", $"{className}.cs:{line}");
            }
        }

        return (unguarded, gated);
    }

    /// <summary>سطورُ الخصائصِ المتّصلةُ السابقةُ لخاصيةِ المسارِ، بلا تعليقاتٍ ولا شواغر.</summary>
    private static string PrecedingAttributes(string code, int at)
    {
        var lines = code[..at].Split('\n');
        var kept = new Stack<string>();
        for (var i = lines.Length - 2; i >= 0; i--)
        {
            var line = lines[i];
            if (Regex.IsMatch(line, @"^\s*\["))
            {
                kept.Push(line);
                continue;
            }
            if (line.Trim().Length == 0) continue;
            break;
        }
        return string.Join("\n", kept);
    }

    /// <summary>هل حملَ الفعلُ حارسَ كتالوجٍ، وما الأكوادُ التي سمّاها؟</summary>
    private static bool GuardCodes(string code, string attribute, out string codes)
    {
        codes = "";
        var at = code.IndexOf(attribute, StringComparison.Ordinal);
        if (at < 0) return false;

        // نطاقُ الفعلِ ينتهي عندَ القوسِ المُغلقِ لخاصيةِ المسارِ لا لأوّلِ قوسٍ في السطر:
        // «[HttpGet("{id}")]» يحملُ أقواسَ المعرّفِ، فالبحثُ عن «{» قبلَها كان يُوقفُ القراءةَ
        // داخلَ النصِّ الصامتِ فلا يرى الحارسَ المكتوبَ تحتَها ويظنُّ الفعلَ مكشوفاً.
        var tail = code[at..];
        var close = tail.IndexOf(")]", StringComparison.Ordinal);
        var open = close < 0 ? -1 : tail.IndexOf('{', close);
        if (open < 0) return false;

        var hits = Regex.Matches(tail[..open], @"\[HasPermission\((?<c>[^)]*)\)\]");
        if (hits.Count == 0) return false;

        var all = new StringBuilder();
        foreach (Match h in hits) all.Append(h.Groups["c"].Value).Append(' ');
        codes = all.ToString();
        return true;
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

    /// <summary>
    /// التعليقاتُ خارجُ الحسابِ: هذا المستودعُ يشرحُ نفسَهُ بالعربيةِ، ولو عدَّ كلُّ
    /// «HasPermission» في شرحٍ بوّابةً لانكسرَ الحاجزُ بالنصِّ لا بالشيفرةِ.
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

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
