using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الصلاحيةُ التي تُسمَّى في شاشةٍ ولا توجدُ في الكتالوجِ لا يمنحُها دورٌ أبداً: يرى الموظفُ
/// زراً أو قائمةً لا تُفتحُ لهُ ولا لغيرِهِ، ويسقطُ كلُّ من عداه في «لا صلاحيةٍ» لا تفسيرَ
/// لها. الكتالوجُ في `PermissionSeed.cs` هو مصدرُ الأسماءِ، والواجهةُ تسمّيها في نصوصٍ
/// حرّةٍ (`hasPermission('x')` و`permissions: ['x']` في قائمةِ التنقّلِ)، والخلفيةُ تسمّيها
/// في `[HasPermission("x")]` — ولا مُصرِّفَ يمسكُ أيَّ صلةٍ بينَ الثلاثةِ.
/// الجزءُ الثاني ليسَ تفصيلياً: كلا الطرفينِ يتجاوزُ الفحصَ لدورِ الإدارةِ، وهذا ما يجعلُ
/// «كودٌ لا يمنحُ أيَّ دورٍ» تصميماً مشروعاً (قدحٌ مقصورٌ على الإدارةِ كدمجِ العملاءِ) بدلَ
/// أن يكونَ شاشةً ميتةً؛ فإن زالَ التجاوزُ من طرفٍ واحدٍ صارَتِ الشاشةُ لا تفتحُ لأحدٍ.
/// </summary>
public sealed class PermissionContractTests
{
    [Fact]
    public void PermissionCodes_NamedAnywhere_AreDeclaredInTheCatalog()
    {
        var catalog = CatalogCodes();
        var enforced = BackendCodes();
        var gated = FrontendCodes();

        // عدّادٌ لا يفرغُ: ماسحٌ لا يجدُ شيئاً أخضرُ من ماسحٍ يُصلِحُ ولا يُثبِتُ.
        Assert.True(catalog.Count > 70, $"لم تُقرأْ قائمةُ الكتالوجِ كما يُفترضُ ({catalog.Count} كوداً).");
        Assert.True(enforced.Count > 30, $"لم تُقرأْ أعلامُ المتحكِّماتِ كما يُفترضُ ({enforced.Count} كوداً).");
        Assert.True(gated.Count > 50, $"لم تُقرأْ أسماءُ الواجهةِ كما يُفترضُ ({gated.Count} كوداً).");

        var offenders = enforced.Where(kv => !catalog.Contains(kv.Key))
            .Select(kv => $"خلفيةٌ: {kv.Key} في {kv.Value}")
            .Concat(gated.Where(kv => !catalog.Contains(kv.Key))
                .Select(kv => $"واجهةٌ: {kv.Key} في {kv.Value}"))
            .ToList();

        Assert.True(offenders.Count == 0,
            "أكوادُ صلاحياتٍ لا وجودَ لها في الكتالوجِ — لا يمنحُها دورٌ فتُقرأُ «لا صلاحية» بلا سببٍ:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void AdminBypass_ExistsOnBothSidesOfTheGate()
    {
        // بدونِ هذا التجاوزِ على الطرفينِ يفقدُ «كودٌ لا يمنحُ أيَّ دورٍ» معناهُ: شاشةٌ
        // مقصورةٌ بالإدارةِ تصيرُ مقصورةً بلا أحدٍ. يُقرَأُ النصُّ لا السلوكُ لأنَّ
        // الاختبارَ لايملكُ مستخدماً ولا توكنًا.
        var attribute = File.ReadAllText(RepoFile("Helpers", "HasPermissionAttribute.cs"));
        Assert.Contains("IsAdminRole", attribute);

        var context = File.ReadAllText(RepoFile("frontend", "src", "context", "AuthContext.tsx"));
        Assert.Matches(@"if\s*\(isAdmin\)\s*return\s+true", context);
    }

    /// <summary>`P("code", "وصفٌ", "مجموعةٌ")` في الكتالوجِ.</summary>
    private static HashSet<string> CatalogCodes()
    {
        var code = StripComments(File.ReadAllText(RepoFile("PermissionSeed.cs")));
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(code, @"\bP\(\s*""([^""]+)""")) found.Add(m.Groups[1].Value);
        return found;
    }

    private static Dictionary<string, string> BackendCodes()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Controllers"), "*.cs"))
        {
            var code = StripComments(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(code, @"\[HasPermission\(\s*""([^""]+)""\s*\)\]"))
            {
                var line = code[..m.Index].Count(c => c == '\n') + 1;
                found.TryAdd(m.Groups[1].Value, $"{Path.GetFileName(file)}:{line}");
            }
        }
        return found;
    }

    private static Dictionary<string, string> FrontendCodes()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var src = Path.Combine(RepositoryRoot(), "frontend", "src");
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                                  f.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase)) &&
                                 !f.EndsWith(".test.ts", StringComparison.OrdinalIgnoreCase) &&
                                 !f.EndsWith(".test.tsx", StringComparison.OrdinalIgnoreCase)))
        {
            var code = StripComments(File.ReadAllText(file));
            var where = Path.GetRelativePath(RepositoryRoot(), file).Replace('\\', '/');

            // بابانِ في الواجهةِ: الزرُّ داخلَ شاشةٍ، وصفحةٌ في قائمةِ التنقّلِ.
            foreach (var pattern in new[]
                     {
                         @"\bhas(?:Any|All)?Permission\s*\(([^)]*)\)",
                         @"\bpermissions\s*:\s*\[([^\]]*)\]",
                     })
            {
                foreach (Match m in Regex.Matches(code, pattern))
                {
                    var line = code[..m.Index].Count(c => c == '\n') + 1;
                    foreach (Match lit in Regex.Matches(m.Groups[1].Value, "['\"`](?<c>[a-z_][a-z0-9_]*(?:\\.[a-z0-9_]+)+)['\"`]"))
                        found.TryAdd(lit.Groups["c"].Value, $"{where}:{line}");
                }
            }
        }
        return found;
    }

    /// <summary>
    /// التعليقاتُ خارجُ الحسابِ: هذا المستودعُ يشرحُ نفسَهُ بالعربيةِ، ولو عدَّ كلُّ
    /// `hasPermission('…')` في شرحٍ عقداً لكانَ الحاجزُ يُكسَرُ بالنصِّ لا بالشيفرةِ.
    /// الأسطرُ تُحفَظُ فيبقىَ رقمُ السطرِ في رسالةِ الفشلِ دالاًّ.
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
                // السطرُ كلُّهُ تعليقٌ؛ فاصلُ الأسطرِ يضيفهُ الفرعُ الافتراضيُّ، ولو أُضيفَ
                // هنا لعدَّتِ السطورُ مرَّتينِ ولكانَ رقمُ السطرِ في رسالةِ الفشلِ كاذباً.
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
                kept.Append(source[open..i]);   // النصُّ كما هوَ: محتفظٌ بأسطرِهِ فلا يتزيحُ رقمُ السطرِ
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
}
