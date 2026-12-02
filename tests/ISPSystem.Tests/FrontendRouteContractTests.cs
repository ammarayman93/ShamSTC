using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// عقدٌ لا يراه أحدٌ: كلُّ نداءٍ في الواجهةِ إلى مسارٍ لا متحكِّمَ لهُ جوابُهُ 404،
/// والـ404 لا يبدو خطأً في الشاشةِ بل «لا بيانات» — فيطمئنُّ الموظفُ إلى أنَّ الصندوقَ
/// فارغٌ والحقُّ أنَّ الطلبَ لم يصلْ أصلاً. الاسمُ الذي تكتبُهُ `api.get('/x')` ليسَ
/// من نوعِ ما يمسكُهُ المُصرِّفُ: لا وجودَ لربطٍ بينَ سطرٍ في `.tsx` ودالّةٍ في `.cs`،
/// فإعادةُ تسميةِ متحكَّمٍ أو تغييرُ بادئةِ مسارٍ تُسقطُ شاشةً كاملةً في صمتٍ.
/// الحاجزُ يقرأُ الطرفينِ: طاولةُ المساراتِ من أعلامِ `[Route]`/`[Http*]` في
/// `Controllers/`، وقائمةُ النداءاتِ من `frontend/src/`، ويطلبُ أن يجدَ كلُّ نداءٍ
/// وجهاً مطابقاً. `{}` في نصِّ الواجهةِ رمزٌ (من `\`${'{'}id{'}'}\``) لا حرفٌ.
/// الحدُّ المعروفُ: شكلٌ بلا عمقٍ — خطأٌ في قطعةٍ أخيرةٍ يقابلُها في الخلفيةِ
/// `{id}` لا يُرى، لأنَّ Shape وحدها تُقارَنُ لا الدوالُّ؛ أمَّا مسارٌ محذوفٌ أو بادئةٌ
/// مُبدَّلةٌ فأسرُهُما واجبٌ، وعليهما تُبنىَ قيمةُ الحاجزِ.
/// </summary>
public sealed class FrontendRouteContractTests
{
    /// <summary>دوالٌ تأخذُ المسارَ وسيطاً: الوجهةُ في موضعِ النداءِ لا في نفسِ السطرِ.</summary>
    private static readonly string[] PathArgumentHelpers = { "signInAt", "download", "useCashBoxes" };

    [Fact]
    public void Frontend_NeverCallsARouteTheBackendDoesNotHave()
    {
        var routes = BackendRoutes();
        var calls = FrontendCalls();

        // حاجزٌ لا يفحصُ شيئاً أخطرُ من عدمِهِ: إنْ تغيَّرَ نمطُ الكتابةِ في الطرفينِ
        // وجُمِعتْ صفرُ ندائةٍ لصارَ الأخضرُ كذباً. الأعدادُ أدناهَ شهودٌ على أنَّ
        // الجردَ جرى فعلاً، وهيَ حدٌّ أدنى لا مساويةٌ — زيادةُ نداءٍ لا تُسقطُ شيئاً.
        Assert.True(routes.Count > 400,
            $"لم تُقرأْ طاولةُ المساراتِ كما يُفترضُ ({routes.Count} وجهاً فقط).");
        Assert.True(calls.Count > 350,
            $"لم تُقرأْ نداءاتُ الواجهةِ كما يُفترضُ ({calls.Count} نداءً فقط).");

        var offenders = calls
            .Where(c => !routes.Any(r => VerbOk(c.Verb, r.Verb) && Matches(r.Template, c.Path)))
            .ToList();

        Assert.True(offenders.Count == 0,
            "نداءاتٌ لا وجهَ لها في الخلفيةِ — تردُّ 404 فتقرأُهُ الشاشةُ «لا بيانات»:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders.Select(o => $"{o.Where}  {o.Verb} {o.Path}")));
    }

    /// <summary>
    /// فعلُ النداءِ المارِّ عبرَ وسيطٍ مجهولٌ، فيكفيَ أن يوجدَ الوجهُ بفعلٍ أيٍّ كانَ؛
    /// أمَّا فعلٌ معروفٌ فمطابقٌ أو لا.
    /// </summary>
    private static bool VerbOk(string callVerb, string routeVerb) =>
        callVerb == "*" || callVerb == routeVerb;

    private readonly record struct Route(string Verb, string Template);
    private readonly record struct Call(string Verb, string Path, string Where);

    private static List<Route> BackendRoutes()
    {
        var found = new List<Route>();
        var root = RepositoryRoot();
        foreach (var file in Directory.GetFiles(Path.Combine(root, "Controllers"), "*.cs"))
        {
            // الشرحُ العربيُّ يسبقُ الدالةَ بعدَ الأعلامِ، فمن أبقيَهُ في النصِّ فشلَ
            // في وصلِ كلِّ علمٍ بدالتِهِ وسقطتْ وجوهٌ كلُّها من الطاولةِ.
            var code = StripComments(File.ReadAllText(file));
            var controller = Path.GetFileNameWithoutExtension(file);
            if (controller.EndsWith("Controller", StringComparison.Ordinal))
                controller = controller[..^"Controller".Length];

            var baseMatch = System.Text.RegularExpressions.Regex.Match(
                code, @"\[Route\(\s*""([^""]+)""");
            if (!baseMatch.Success) continue;
            var baseRoute = baseMatch.Groups[1].Value.Replace("[controller]", controller);

            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                code, @"\[Http(?<verb>Get|Post|Put|Delete|Patch)\b(?:\s*\((?<args>[^)]*)\))?"))
            {
                var args = m.Groups["args"].Value;
                var sub = System.Text.RegularExpressions.Regex.Match(args, @"""([^""]*)""");
                var path = Combine(baseRoute, sub.Success ? sub.Groups[1].Value : "");
                found.Add(new Route(m.Groups["verb"].Value.ToUpperInvariant(), path));
            }
        }
        return found;
    }

    private static List<Call> FrontendCalls()
    {
        var found = new List<Call>();
        var src = Path.Combine(RepositoryRoot(), "frontend", "src");
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                                  f.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase)) &&
                                 !f.EndsWith(".test.ts", StringComparison.OrdinalIgnoreCase) &&
                                 !f.EndsWith(".test.tsx", StringComparison.OrdinalIgnoreCase)))
        {
            var text = File.ReadAllText(file);
            var where = Path.GetRelativePath(RepositoryRoot(), file).Replace('\\', '/');

            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                text, @"\bapi\s*\.\s*(?<verb>get|post|put|delete|patch)\s*\(\s*[`'""](?<path>[^`'""]*)[`'""]"))
            {
                var line = text[..m.Index].Count(c => c == '\n') + 1;
                var path = Normalize(m.Groups["path"].Value);
                if (path is null) continue;                       // عنوانٌ خارجيٌّ: لا متحكِّمَ لهُ عندنا
                found.Add(new Call(m.Groups["verb"].Value.ToUpperInvariant(), path, $"{where}:{line}"));
            }

            // وسيطٌ باسمِ المسارِ: تُقرأُ الوجوهُ من مواضعِ النداءِ، والفعلُ مجهولٌ
            // فيُقبلُ أيُّ فعلٍ على الوجهِ نفسِهِ.
            foreach (var helper in PathArgumentHelpers)
            {
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                    text, $@"\b{helper}\s*\(\s*[`'""](?<path>[^`'""]*)[`'""]"))
                {
                    var line = text[..m.Index].Count(c => c == '\n') + 1;
                    var path = Normalize(m.Groups["path"].Value);
                    if (path is null) continue;
                    found.Add(new Call("*", path, $"{where}:{line}"));
                }
            }

            // مسارٌ في متغيّرٍ ثمَّ نداءٌ بالمتغيّرِ: الشرطُ أن يوجدَ النداءُ باسمِهِ في
            // الملفِّ نفسِهِ، وإلا صارَ كلُّ «url» في شاشةٍ وجهاً مطلوباً وأخضرَ الحاجزُ
            // كذباً. هكذا يُقرأُ `const url = a ? '/backup/restore' : '…'` ووسيطٌ
            // `function x(path = '/cash-boxes')` — وهما موضعانِ حقيقيانِ في هذا المستودعِ.
            if (System.Text.RegularExpressions.Regex.IsMatch(
                    text, @"\bapi\s*\.\s*(?:get|post|put|delete|patch)\s*\(\s*(?:url|path)\b"))
            {
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                    text, @"\b(?:url|path)\s*=\s*[^;\n]*"))
                {
                    var line = text[..m.Index].Count(c => c == '\n') + 1;
                    foreach (System.Text.RegularExpressions.Match lit in System.Text.RegularExpressions.Regex.Matches(
                        m.Value, @"[`'""]\s*(/(?<p>[^`'""\s]*))\s*[`'""]"))
                    {
                        var path = Normalize(lit.Groups["p"].Value);
                        if (path is null) continue;
                        found.Add(new Call("*", path, $"{where}:{line}"));
                    }
                }
            }
        }
        return found;
    }

    /// <summary>`/x/${id}?a=1` → `/api/x/{}`؛ والعنوانُ الكاملُ لا وجهَ لهُ عندنا.</summary>
    private static string? Normalize(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
        var cut = trimmed.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) trimmed = trimmed[..cut];
        trimmed = System.Text.RegularExpressions.Regex.Replace(trimmed, @"\$\{[^}]*\}", "{}");
        trimmed = trimmed.TrimEnd('/');
        if (trimmed.Length == 0) return null;
        if (!trimmed.StartsWith('/')) trimmed = "/" + trimmed;
        return trimmed.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ? trimmed : "/api" + trimmed;
    }

    private static string Combine(string route, string sub)
    {
        // `[Route("api/x")]` بلا شرطةٍ أولى في أغلبِ المتحكِّماتِ: إنْ لم تُضفْ هنا
        // صارَ الوجهُ `/apiapi/x` فلا يطابقُ نداءً ولا يُسجَّلُ كخرقٍ — طاولةٌ ملأى
        // وأخضرُ كذبٍ.
        if (!route.StartsWith('/')) route = "/" + route;
        var full = (route.TrimEnd('/') + "/" + sub.TrimStart('/')).TrimEnd('/');
        if (!full.StartsWith("/api", StringComparison.OrdinalIgnoreCase)) full = "/api" + full;
        return full;
    }

    /// <summary>قطعةُ `{...}` من أيِّ طرفٍ رمزٌ؛ الحروفُ تُقارنُ بلا حساسيةِ حالةٍ.</summary>
    private static bool Matches(string template, string path)
    {
        var a = template.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var b = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i].Length > 0 && a[i][0] == '{') continue;
            if (b[i].Length > 0 && b[i][0] == '{') continue;
            if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static string StripComments(string source)
    {
        var kept = new System.Text.StringBuilder(source.Length);
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            var n = i + 1 < source.Length ? source[i + 1] : '\0';
            if (c == '/' && n == '/')
            {
                // السطرُ كلُّهُ تعليقٌ؛ يُترَكُ فاصلُ الأسطرِ للفرعِ الافتراضيِّ وإلا
                // تُعدَّ السطورُ مرَّتينِ ويتزيَّحُ رقمُ السطرِ في رسالةِ الفشلِ.
                while (i < source.Length && source[i] != '\n') i++;
            }
            else if (c == '/' && n == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n') kept.Append('\n');
                    i++;
                }
                i = Math.Min(source.Length, i + 2);
            }
            else if (c is '"' or '@' or '\'')
            {
                // نصٌّ حرفيٌّ: لا يُشرحُ داخلَهُ شيءٌ، فيُحفَظُ كما هوَ حتى لا يُقرأَ
                // «//» في عنوانٍ مسارٍ تعليقاً.
                var quote = c == '@' ? (i + 1 < source.Length ? source[i + 1] : '"') : c;
                var verbatim = c == '@';
                kept.Append(c);
                i++;
                if (verbatim) { kept.Append(quote); i++; }
                while (i < source.Length)
                {
                    kept.Append(source[i]);
                    if (source[i] == quote)
                    {
                        if (verbatim && i + 1 < source.Length && source[i + 1] == quote) { i += 2; kept.Append(quote); continue; }
                        i++;
                        break;
                    }
                    if (!verbatim && source[i] == '\\') { i++; if (i < source.Length) { kept.Append(source[i]); i++; } continue; }
                    i++;
                }
            }
            else
            {
                kept.Append(c);
                i++;
            }
        }
        return kept.ToString();
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
