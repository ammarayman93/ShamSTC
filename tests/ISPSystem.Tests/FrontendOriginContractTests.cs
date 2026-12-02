using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الشاشةُ الحيّةُ لا تعرفُ عنوانَ خلفيّتِها: الـAPI يُنادى نسبيّاً (`/api/...`) لأنَّ
/// nginx يحوّلُ البادئةَ إلى الحاويةِ، فالأصلُ كلُّهُ بابٌ في ملفِ نشرٍ لا حرفٌ في سطرٍ.
/// لكنْ لا مُصرِّفَ يمسكُ بينَ الطرفينِ صلةً: سطرٌ كُتبَ فيهِ `axios.get("https://localhost:5001/api/x")`
/// يبدوَ صحيحاً في الحاسوبِ كلِّهِ، وفي متصفّحِ الموظّفِ يذهبُ إلى آلتهِ لا إلى جهازِ الخادمِ،
/// فلا يظهرُ خطأٌ بل «لا بيانات» — وهو وجهُ العائلةِ نفسها التي سبقَتْهُ (#240 المساراتُ،
/// #242 الأبوابُ). ثلاثُ حقائقَ تقرأُ أضلاعَها من نصِّها وحدَهُ: إغلاقُ الاستيرادِ من
/// مدخلِ الواجهةِ فأسفلُ، والأصلُ المسمَّرُ فيهِ، وأبوابُ التحويلِ في nginx مقابلَ ما
/// يعلَنُ في الخلفيةِ والنشرِ.
/// الحدُّ المعروفُ: الإغلاقُ نصيٌّ لا تنفيذٌ — `import()` في سلسلةٍ مشيّدةٍ لا تُرى،
/// فكلُّ معيارٍ لا يُحلُّ يُبلَّغُ ولا يُتجاهَلُ، وإلا صارَ الأخضرُ كذباً على ملفٍ لم يقرأْهُ الماسحُ.
/// </summary>
public sealed class FrontendOriginContractTests
{
    /// <summary>
    /// ملفاتُ الواجهةِ التي لا يصل إليها المُوجِّهُ ولا إعدادُ البناءِ: انتظارٌ لكلمتِهِ (#32)،
    /// لا إهمالٌ منسيٌّ. دخولُ ملفٍ هذهِ القائمةَ يوجبُ سبباً، وخروجُ حيٌّ منها يوجبُ تصحيحَ
    /// ما فيهِ قبلَ أن يُعدَّ شاشةً عاملةً.
    /// </summary>
    private static readonly string[] DeadFileAllowList =
    {
        "frontend/src/api/axios.ts",                                  // نسخةٌ ثانيةٌ من العميلِ لا يستوردُها أحدٌ (services/api.ts هو الحيُّ)
        "frontend/src/components/common/PaymentComponent.tsx",        // مكوّنٌ تركَهُ الاستبدالُ القديمُ في مكانِهِ
        "frontend/src/pages/CreateInvoice.tsx",
        "frontend/src/pages/CreateSubscription.tsx",
        "frontend/src/pages/CreateUser.tsx",
        "frontend/src/pages/EditSubscription.tsx",
        "frontend/src/pages/EditUser.tsx",
        "frontend/src/pages/ExportInvoices.tsx",
        "frontend/src/pages/Navbar.tsx",
        "frontend/src/pages/Payments.tsx",
        "frontend/src/pages/Register.tsx",
        "frontend/src/pages/RevenueChart.tsx",
        "frontend/src/pages/RevenueReport.tsx",
        "frontend/src/pages/Sidebar.tsx",
        "frontend/src/pages/SubscriptionDetail.tsx",
        "frontend/src/pages/Subscriptions.tsx",
        "frontend/src/pages/UserDetail.tsx",
        "frontend/src/services/signalRService.ts",                    // عميلُ الجرسِ الحيِّ: لا شاشةَ تستوردُهُ (الجرسُ يستفتي /api/dashboard/notifications)
    };

    /// <summary>الملفانِ اللذانِ يملكُ كلٌّ منهُما تعريفَ العميلِ نفسِهِ، فاستيرادُ axios فيهما ليسَ التفافاً.</summary>
    private static readonly string[] ClientDefinitionFiles =
    {
        "frontend/src/services/api.ts",
        "frontend/src/api/axios.ts",
    };

    [Fact]
    public void ReachableCode_NeverBakesAnOrigin()
    {
        var closure = ImportClosure();
        Assert.True(closure.Roots.Count >= 2,
            $"لم تُقرأْ مداخلُ الواجهةِ كما يُفترضُ ({closure.Roots.Count}).");
        Assert.True(closure.Unresolved.Count == 0,
            "معيارُ استيرادٍ لا يُحلُّ إلى ملفٍ — الإغلاقُ إذنْ أنقَصُ من الحقيقةِ، فلا معنى لأيِّ أخضرَ بعدَهُ:" +
            Environment.NewLine + string.Join(Environment.NewLine, closure.Unresolved));
        Assert.True(closure.Reachable.Count > 80,
            $"لم يقطعِ الإغلاقُ شجرةَ الاستيرادِ كما يُفترضُ ({closure.Reachable.Count} ملفاً فقط).");

        var offenders = new List<string>();
        var devGuarded = 0;
        foreach (var file in closure.Reachable.OrderBy(f => f, StringComparer.Ordinal))
        {
            foreach (var hit in OriginHits(Path.Combine(RepositoryRoot(), file.Replace('/', Path.DirectorySeparatorChar))))
            {
                if (hit.DevGuarded) { devGuarded++; continue; }
                offenders.Add($"{hit.Where}  أصلٌ مسمَّرٌ في ملفٍ يصلُ إليهِ المُوجِّهُ: {hit.Text}");
            }

            if (!ClientDefinitionFiles.Contains(file, StringComparer.Ordinal))
            {
                var code = StripComments(File.ReadAllText(Path.Combine(RepositoryRoot(), file.Replace('/', Path.DirectorySeparatorChar))));
                foreach (Match m in Regex.Matches(
                    code, @"\bfrom\s*[""']axios[""']"))
                {
                    var line = code[..m.Index].Count(c => c == '\n') + 1;
                    offenders.Add(
                        $"{file}:{line}  axios مُستوردٌ مباشرةً — النداءُ يتجاوزُ العميلَ المشتركِ " +
                        "فتضيعُ بادئةُ المسارِ وتذكرةُ الموظفِ وإعادةُ الدخولِ عندَ انتهائِها.");
                }
            }
        }

        // إنْ لم يرَ الماسحُ سطرَ الحارسِ الواحدَ المعروفَ فالملفاتُ الحيّةُ لم تُقرأْ أصلاً.
        Assert.True(devGuarded > 0,
            "لا سطرَ محروساً بـimport.meta.env.DEV في الشجرةِ الحيّةِ — الماسحُ لم يقرأْ ملفَ العميلِ.");
        Assert.True(offenders.Count == 0,
            "أصلٌ يُكتبُ في شيفرةٍ تصلُ إليها الشاشةُ، فَيُطلَبُ من متصفّحِ الموظّفِ عنوانٌ على آلتهِ:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void UnreachableFiles_AreTheNamedInventory()
    {
        var closure = ImportClosure();
        var all = SourceFiles();
        var unreachable = all.Except(closure.Reachable, StringComparer.Ordinal).ToList();

        Assert.True(all.Count > 90, $"لم تُجردْ ملفاتُ الواجهةِ كما يُفترضُ ({all.Count}).");
        Assert.True(unreachable.Count > 5,
            $"صيغتُ الإغلاقِ تغيّرتْ أو تعطّلَ الماسحُ: لا يتيماً واحداً ({unreachable.Count}).");

        var newlyDead = unreachable
            .Where(f => !DeadFileAllowList.Contains(f, StringComparer.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => f + "  لا يستوردُهُ أحدٌ ولا هوَ في الجردِ المسمّى")
            .ToList();
        var resurrected = DeadFileAllowList
            .Where(f => closure.Reachable.Contains(f))
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => f + "  أُعيدَ وصلُهُ بالمُوجِّهِ فلم يبقَ يتيماً — أُخرجْهُ من الجردِ بعدَ أن تُصحَّحَ ما فيهِ")
            .ToList();

        Assert.True(newlyDead.Count == 0 && resurrected.Count == 0,
            "جردُ الملفاتِ اليتيمةِ (#32) لم يعدْ مطابقاً للواقعِ:" + Environment.NewLine +
            string.Join(Environment.NewLine, newlyDead.Concat(resurrected)));
    }

    [Fact]
    public void ProxyDoors_MatchWhatTheBackendAndDevServerDeclare()
    {
        var root = RepositoryRoot();
        var doors = NginxDoors(Path.Combine(root, "frontend", "nginx.conf"));
        Assert.True(doors.Count(d => d.Proxies) >= 2,
            $"لم تُقرَأْ كتلُ التحويلِ من nginx كما يُفترضُ ({doors.Count(d => d.Proxies)} باباً يحوّلُ).");
        var hubs = HubPaths(Path.Combine(root, "Startup.cs"));
        var upstream = NginxUpstream(Path.Combine(root, "frontend", "nginx.conf"));
        var devProxies = ViteProxyPrefixes(Path.Combine(root, "frontend", "vite.config.ts"));

        Assert.True(doors.Count > 4, $"لم تُقرأْ كتلُ location من nginx كما يُفترضُ ({doors.Count}).");
        Assert.True(hubs.Count >= 1, "لا خريطةَ Hubَ أُقرِئتْ من Startup.cs — الماسحُ أعمى.");
        Assert.NotNull(upstream);

        var offenders = new List<string>();

        foreach (var hub in hubs)
            if (!Covered(doors, hub))
                offenders.Add($"{hub}  يخدمُهُ Backendُ ولا يحوّلُهُ nginx — اتصالُ الجرسِ يسقطُ في الإنتاجِ لا في التطويرِ.");

        foreach (var prefix in devProxies)
            if (!Covered(doors, prefix))
                offenders.Add($"{prefix}  يحوّلُهُ خادمُ التطويرِ في vite.config.ts ولا بابَ لهُ في nginx.conf — يعملُ على آلةِ المطوّرِ ويردُّ 404 بعدَ النشرِ.");

        if (!Covered(doors, "/api"))
            offenders.Add("/api  لا كتلةَ location تُحوّلُ النداءاتِ النسبيّةَ التي يبنيها services/api.ts.");

        var containers = ComposeContainerNames(Path.Combine(root, "docker-compose.yml"));
        Assert.True(containers.Count > 5, $"لم تُقرأْ أسماءُ الحاوياتِ من النشرِ كما يُفترضُ ({containers.Count}).");
        if (!containers.Contains(upstream!.Value.Host, StringComparer.Ordinal))
            offenders.Add($"nginx  يُحيلُ على {upstream.Value.Host} ولا حاويةَ بهذا الاسمِ في docker-compose.yml — كلُّ نداءٍ يردُّ 502.");

        var listen = ComposeBackendListenPort(Path.Combine(root, "docker-compose.yml"));
        // بلا رقمٍ مقروءٍ يصيرُ الشرطُ التالي زينةً، فيُطلبُ وجودُهُ لا احتمالَ غيبَتِهِ.
        Assert.True(listen is not null, "لم يُقرَأْ منفذُ إصغاءِ الـAPI من docker-compose.yml — شرطُ المنفذِ لا يُطبَّقُ.");
        if (listen is not null && listen != upstream.Value.Port)
            offenders.Add($"nginx  يتطلّعُ إلى المنفذِ {upstream.Value.Port} بينما يخدمُ Backendُ في النشرِ على {listen}.");

        Assert.True(offenders.Count == 0,
            "بابٌ في طبقةِ التقديمِ لا يفتحُ على غُرفةٍ، أو غُرفةٌ بلا بابٍ:" + Environment.NewLine +
            string.Join(Environment.NewLine, offenders));
    }

    private readonly record struct Closure(HashSet<string> Reachable, List<string> Unresolved, List<string> Roots);
    private readonly record struct OriginHit(string Where, bool DevGuarded, string Text);
    private readonly record struct Upstream(string Host, string Port);

    private Closure ImportClosure()
    {
        var root = RepositoryRoot();
        var frontend = Path.Combine(root, "frontend");
        var roots = new List<string>();
        var unresolved = new List<string>();

        foreach (var configFile in new[] { "index.html", "vite.config.ts", "vitest.config.ts" })
        {
            var full = Path.Combine(frontend, configFile);
            if (!File.Exists(full)) continue;
            foreach (Match m in Regex.Matches(
                StripComments(File.ReadAllText(full)), @"[""'](?<p>\.{0,2}/?src/[A-Za-z0-9_./-]+\.(?:tsx|ts|jsx|js))[""']"))
            {
                // المسارُ مطلقٌ من جذرِ الواجهةِ (`/src/main.tsx` في index.html) أو
                // نسبيٌّ (`./src/setupTests.ts` في vitest)، فالكلا يُقرَأُ من `frontend/`.
                var spec = m.Groups["p"].Value.TrimStart('.', '/').Replace('/', Path.DirectorySeparatorChar);
                var target = Path.GetFullPath(Path.Combine(frontend, spec));
                if (File.Exists(target)) AddRoot(Rel(root, target), roots);
                else unresolved.Add($"{configFile}  ->  {m.Groups["p"].Value}");
            }
        }
        Assert.True(roots.Count > 0, "لا مدخلَ للواجهةِ أُقرِئَ من index.html ولا من إعدادِ البناءِ.");

        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(roots);
        while (queue.Count > 0)
        {
            var rel = queue.Dequeue();
            if (!reachable.Add(rel)) continue;
            var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) { unresolved.Add(rel + "  ملفُ المدخلِ نفسِهِ مفقودٌ"); continue; }
            var code = StripComments(File.ReadAllText(full));
            foreach (var spec in Specifiers(code))
            {
                if (!spec.StartsWith(".", StringComparison.Ordinal) && !spec.StartsWith("@/", StringComparison.Ordinal))
                    continue;                                   // حزمةٌ خارجُ المستودعِ: لا شجرةَ لنا فيها
                var baseDir = spec.StartsWith("@/", StringComparison.Ordinal)
                    ? Path.Combine(root, "frontend", "src")
                    : Path.GetDirectoryName(full)!;
                var probe = spec.StartsWith("@/", StringComparison.Ordinal)
                    ? Path.Combine(baseDir, spec[2..])
                    : Path.GetFullPath(Path.Combine(baseDir, spec));

                var hit = Candidates(probe).FirstOrDefault(File.Exists);
                if (hit is null)
                {
                    // معيارٌ نسبيٌّ لا ملفَ خلفَهُ: إمّا سطرٌ مكسورٌ وإمّا صيغةٌ لا يعرفُها
                    // الماسحُ — والحالتانِ تُبطلانِ ادّعاءَ الإغلاقِ، فيُبلَّغُ ولا يُسكَتُ.
                    if (probe.Replace('\\', '/').Contains("/src/") || spec.StartsWith('@'))
                        unresolved.Add($"{rel}  ->  {spec}");
                    continue;
                }
                var asRel = Rel(root, hit);
                if (!reachable.Contains(asRel) && !queue.Contains(asRel)) queue.Enqueue(asRel);
            }
        }
        return new Closure(reachable, unresolved, roots);
    }

    private static void AddRoot(string rel, List<string> roots)
    {
        if (!roots.Contains(rel, StringComparer.Ordinal)) roots.Add(rel);
    }

    private static IEnumerable<string> Candidates(string probe)
    {
        if (Path.HasExtension(probe)) { yield return probe; yield break; }
        foreach (var ext in new[] { ".ts", ".tsx", ".js", ".jsx" })
        {
            yield return probe + ext;
            yield return Path.Combine(probe, "index" + ext);
        }
    }

    private static List<string> Specifiers(string code)
    {
        var found = new List<string>();
        const string pattern =
            @"(?:\bfrom\s*|\bimport\s*\(\s*|\brequire\s*\(\s*|^\s*import\s+)[""'](?<spec>[^""'\r\n]+)[""']";
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            code, pattern, System.Text.RegularExpressions.RegexOptions.Multiline))
            found.Add(m.Groups["spec"].Value);
        return found;
    }

    private static IEnumerable<OriginHit> OriginHits(string file)
    {
        var text = File.ReadAllText(file);
        var where = Rel(RepositoryRoot(), file).Replace('\\', '/');
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var code = StripComments(lines[i].TrimEnd('\r'));
            if (!System.Text.RegularExpressions.Regex.IsMatch(
                    code, @"\b(?:https?|wss?)://(?:localhost|127\.0\.0\.1|0\.0\.0\.0|\[::1\]|(?:\d{1,3}\.){3}\d{1,3})\b"))
                continue;
            yield return new OriginHit($"{where}:{i + 1}",
                code.Contains("import.meta.env.DEV", StringComparison.Ordinal),
                code.Trim());
        }
    }

    private static List<string> SourceFiles()
    {
        var root = RepositoryRoot();
        var src = Path.Combine(root, "frontend", "src");
        return Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                         f.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase)) &&
                        !f.EndsWith(".test.ts", StringComparison.OrdinalIgnoreCase) &&
                        !f.EndsWith(".test.tsx", StringComparison.OrdinalIgnoreCase) &&
                        !f.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
            .Select(f => Rel(root, f))
            .ToList();
    }

    private static List<(string Prefix, bool Proxies)> NginxDoors(string file)
    {
        var text = StripComments(File.ReadAllText(file));
        var found = new List<(string Prefix, bool Proxies)>();
        foreach (Match m in Regex.Matches(text, @"\blocation\s+(?:=\s*)?(?<p>/[^\s{]*)\s*\{"))
        {
            // كتلةٌ لا proxy_pass فيها تُعيدُ ملفاً ثابتاً أو try_files إلى index.html،
            // فعدُّها باباً على الخلفيةِ يعني أنَّ كلَّ مسارٍ «مغطّى» لأنَّ `/` تلتقطُ
            // البواقي — والنتيجةُ شاشةٌ تقرأُ HTMLَ الواجهةِ فتظنُّهُ جواباً فارغاً.
            var body = Block(text, m.Index + m.Length - 1);
            var p = m.Groups["p"].Value;
            if (!p.EndsWith('/') && p != "/") p += "/";
            found.Add((p, body.Contains("proxy_pass", StringComparison.Ordinal)));
        }
        return found;
    }

    /// <summary>متنُ الكتلةِ من القوسِ المفتاحِ إلى مغلقِهِ، بحسابِ تداخلٍ واحدٍ.</summary>
    private static string Block(string text, int openBrace)
    {
        var depth = 0;
        for (var i = openBrace; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0) return text[(openBrace + 1)..i];
            }
        }
        return text[(openBrace + 1)..];
    }

    private static Upstream? NginxUpstream(string file)
    {
        var m = System.Text.RegularExpressions.Regex.Match(
            File.ReadAllText(file), @"set\s+\$[A-Za-z0-9_]+\s+https?://(?<host>[A-Za-z0-9_.-]+):(?<port>\d+)");
        return m.Success ? new Upstream(m.Groups["host"].Value, m.Groups["port"].Value) : null;
    }

    private static List<string> ViteProxyPrefixes(string file)
    {
        var text = StripComments(File.ReadAllText(file));
        var block = System.Text.RegularExpressions.Regex.Match(text, @"proxy\s*:\s*\{");
        var found = new List<string>();
        if (!block.Success) return found;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            text[block.Index..], @"[""'](?<p>/[A-Za-z0-9_-]+)[""']\s*:\s*\{"))
        {
            var p = m.Groups["p"].Value;
            if (!found.Contains(p, StringComparer.Ordinal)) found.Add(p);
        }
        return found;
    }

    private static List<string> HubPaths(string startup)
    {
        var found = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            File.ReadAllText(startup), @"MapHub\s*<[^>]+>\s*\(\s*""(?<p>[^""]+)"""))
            if (!found.Contains(m.Groups["p"].Value, StringComparer.Ordinal))
                found.Add(m.Groups["p"].Value);
        return found;
    }

    private static List<string> ComposeContainerNames(string file)
    {
        var found = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            File.ReadAllText(file), @"^\s*container_name:\s*(?<n>[A-Za-z0-9_-]+)\s*$",
            System.Text.RegularExpressions.RegexOptions.Multiline))
            found.Add(m.Groups["n"].Value);
        return found;
    }

    private static string? ComposeBackendListenPort(string file)
    {
        var text = File.ReadAllText(file);
        var slice = Regex.Match(text, @"\n {2}backend:\s*\r?\n(?:(?: {4}|\t).*(?:\r?\n|$))*");
        if (!slice.Success) return null;
        var url = Regex.Match(slice.Value, @"ASPNETCORE_URLS:\s*(?<u>https?://[^\s""']+)");
        if (!url.Success) return null;
        var port = Regex.Match(url.Groups["u"].Value, ":(?<p>\\d+)$");
        return port.Success ? port.Groups["p"].Value : null;
    }

    /// <summary>بابٌ يحوّلُ فعليّاً: يُغطّي المسارَ بشرطِ البادئةِ؛ والشرطُ أن يكونَ الكتلةُ وكيلاً.</summary>
    private static bool Covered(List<(string Prefix, bool Proxies)> doors, string path)
    {
        if (!path.StartsWith('/')) path = "/" + path;
        if (!path.EndsWith('/')) path += "/";
        return doors.Any(d => d.Proxies && path.StartsWith(d.Prefix, StringComparison.Ordinal));
    }

    private static string Rel(string root, string full) =>
        Path.GetRelativePath(root, full).Replace('\\', '/');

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
                // السطرُ كلُّهُ تعليقٌ؛ فاصلُ الأسطرِ يُترَكُ للفرعِ الافتراضيِّ وإلا
                // زاحَ رقمُ السطرِ في رسالةِ الفشلِ عن سطرِ الشيفرةِ.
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
            else if (c == '\\' && n == '\n')
            {
                kept.Append(c);
                i += 2;
                if (i < source.Length && source[i] == '\n') { kept.Append('\n'); i++; }
            }
            else if (c is '"' or '\'' or '`')
            {
                // النصُّ الحرفيُّ يُحفَظُ كلُّهُ: لا تعليقَ داخلَ عنوانٍ ولا معيارِ استيرادٍ.
                kept.Append(c);
                i++;
                while (i < source.Length)
                {
                    kept.Append(source[i]);
                    if (source[i] == '\\')
                    {
                        i++;
                        if (i < source.Length) { kept.Append(source[i]); i++; }
                        continue;
                    }
                    if (source[i] == c) { i++; break; }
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
