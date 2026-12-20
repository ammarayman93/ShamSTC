using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// عقدُ <c>/.well-known/security.txt</c> (#241/4.12). الملفُ لا يُقرَأُ من أهلِ الدارِ
    /// بل من باحثٍ لا يعرفُ اسمَ راوٍ ولا بريدَنا: إنْ لم يجدْهُ، أو وجدَهُ منتهياً، أو وجدَ
    /// رقماً يحوّلُهُ إلى واجهةِ برمجةٍ، فطريقُ الإبلاغِ المغلقُ لا يُعلَنُ عن نفسِهِ —
    /// يذهبُ الباحثُ إلى النشرِ العلنيِّ. لذلكَ تُقرأُ العقدُ الأربعةُ من نصِّ الملفِ
    /// ومن طبقتَيِ التقديمِ حوله (توزيعُ الواجهةِ وكتلُ nginx)، لا من حسنِ الظنِّ.
    /// </summary>
    public class SecurityTxtGuardTests
    {
        private const string WebPath = "/.well-known/security.txt";

        private static string RepoPath(params string[] parts)
        {
            var pieces = new List<string> { RepositoryRoot() };
            pieces.AddRange(parts);
            return Path.Combine(pieces.ToArray());
        }

        private static string ServedFile()
        {
            var path = RepoPath("frontend", "public", ".well-known", "security.txt");
            Assert.True(File.Exists(path),
                "الملفُ مفقودٌ: باحثٌ خارجيٌّ يسألُ عن بابِ الإعلامِ فلا يجدُ شيئاً، والخطأُ لا يظهرُ أحمرَ في أيِّ شاشةٍ.");
            return File.ReadAllText(path);
        }

        [Fact]
        public void ContactIsAMailboxAndCanonicalIsHttps()
        {
            var fields = Fields(ServedFile());

            var contacts = fields.Where(f => f.Name == "contact").Select(f => f.Value).ToList();
            Assert.True(contacts.Count > 0, "لا حقلَ Contact: الملفُ بلا معنى عندَ RFC 9116.");
            Assert.True(contacts.All(c => c is not null && c.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)),
                "Contact ليسَ بريداً: نصُّ الملفِ كلُّهُ يُرسَلُ لا اتصالٌ واحدٌ.");

            // النطاقُ ليسَ بالضرورةِ نطاقَ المنصّةِ: القناةُ الحاليةُ بريدٌ خارجيٌّ مؤقتٌ
            // (قرارُ المالكِ 2026-12-21) حتى يُنشَأَ تحويلُ security@shamstc.tech، فالحارسُ
            // يسمّي عنواناً سليمَ الصيغةِ لا عنواناً على نطاقٍ بعينِهِ. ما لا يقدِرُ عليهِ
            // اختبارٌ بلا شبكةٍ — هل للنطاقِ سجلُّ MX؟ — مقيسٌ عندَ النشرِ في DEPLOY-AR.md.
            foreach (var contact in contacts)
            {
                var addr = contact!["mailto:".Length..].Split('?')[0].Trim();
                Assert.True(Regex.IsMatch(addr, @"^[A-Za-z0-9!#$%&'*+/=?^_`{|}~.-]+@[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\.[A-Za-z]([A-Za-z0-9-]*[A-Za-z0-9])?)+$"),
                    $"عنوانُ الاتصالِ «{addr}» ليسَ بريداً صالحاً (RFC 5322): الباحثُ يرسلُ فلا يصلُ.");
                Assert.False(addr.EndsWith("@example.com", StringComparison.OrdinalIgnoreCase) ||
                             addr.Contains("example.", StringComparison.OrdinalIgnoreCase) ||
                             addr.Contains("your-", StringComparison.OrdinalIgnoreCase) ||
                             addr.Split('@')[0].Length == 0,
                    $"عنوانُ الاتصالِ «{addr}» قالبٌ أو اسمُ مثالٍ لم يُبدَّلْ — البابُ موجودٌ وصاحبُهُ لا أحدَ.");
            }

            var canonical = fields.FirstOrDefault(f => f.Name == "canonical").Value;
            Assert.NotNull(canonical);
            Assert.True(Uri.TryCreate(canonical!, UriKind.Absolute, out var parsed) &&
                        parsed!.Scheme == Uri.UriSchemeHttps && parsed.Host.Length > 0,
                "Canonical ليسَ https باسمِ مضيفٍ: العنوانُ المرجعيُّ يُقرَأُ على قناةٍ مكشوفةٍ أو لا يُقرَأُ.");
        }

        [Fact]
        public void ExpiresIsInTheFutureWithRenewalLeadTime()
        {
            var raw = Fields(ServedFile()).FirstOrDefault(f => f.Name == "expires").Value;
            Assert.NotNull(raw);
            Assert.True(DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var expires),
                "قيمةُ Expires لا تُقرَأُ تاريخاً: ملفٌ لا منتهٍ ولا صحيحٍ — والأخطرُ أنَّ الحارسَ لا يراهُ.");
            Assert.True(expires > DateTimeOffset.UtcNow.AddDays(30),
                $"انتهتْ صلاحيةُ الإعلانِ أو دنا موعدُها ({expires:yyyy-MM-dd}): أَعِدِ التاريخَ أو غيّرِ البريدَ، " +
                "فسجلٌّ قديمٌ يُقرأُ اليومَ يُعلِنُ نظاماً مهجوراً لا باباً مفتوحاً.");
        }

        [Fact]
        public void FileIsByteCleanForMachinesThatParseIt()
        {
            var bytes = File.ReadAllBytes(RepoPath("frontend", "public", ".well-known", "security.txt"));
            Assert.True(bytes.Length > 0, "الملفُ فارغٌ: الخادمُ يردُّ 200 بجوابٍ لا حقلَ فيهِ.");
            Assert.DoesNotContain((byte)'\r', bytes);
            Assert.True(bytes[^1] == (byte)'\n', "الملفُ لا ينتهي بفاصلِ سطرٍ: آخرُ حقلٍ قد لا تُقرَأُ قيمتُهُ عندَ بعضِ المحلِّلاتِ.");

            // الاسمُ في المسودّاتِ كانَ Expiration؛ RFC 9116 النهائيُّ يسمّيه Expires.
            // باحثٌ يعتمدُ الاسمَ القديمَ لا يجدُ موعدَ الانتهاءِ فيظنُّ الإعلانَ دائماً.
            var text = ServedFile();
            Assert.DoesNotContain("Expiration:", text, StringComparison.OrdinalIgnoreCase);
            Assert.True(Regex.IsMatch(text, @"(?m)^Expires:\s*\d{4}-\d{2}-\d{2}T", RegexOptions.None),
                "Expires غيرُ مكتوبٍ بصيغةِ التاريخِ والوقتِ: الحقلُ موجودٌ لكنَّ المحلِّلاتِ ترفضُهُ.");
        }

        [Fact]
        public void WellKnownPathIsServedFromDiskNotProxiedToTheApi()
        {
            var nginx = RepoPath("frontend", "nginx.conf");
            Assert.True(File.Exists(nginx), "لم يُقرَأْ frontend/nginx.conf — شرطُ التقديمِ بلا مرجعٍ.");
            var text = File.ReadAllText(nginx);

            var proxied = new List<string>();
            foreach (Match m in Regex.Matches(text, @"\blocation\s+(?:=\s*|~\*?\s*)?(?<p>/[^\s{]*)\s*\{"))
            {
                var prefix = m.Groups["p"].Value;
                if (!prefix.EndsWith('/') && prefix != "/") prefix += "/";
                if (!Block(text, m.Index + m.Length - 1).Contains("proxy_pass", StringComparison.Ordinal)) continue;
                if (WebPath.StartsWith(prefix, StringComparison.Ordinal)) proxied.Add(prefix);
            }
            Assert.True(proxied.Count == 0,
                "المسارُ يقعُ خلفَ بابٍ يحوّلُ إلى الخلفيةِ (" + string.Join("، ", proxied) +
                "): الباحثُ يلقَى صفحةَ خطأِ واجهةِ برمجةٍ بدلَ بريدِ الإعلامِ.");

            var root = Regex.Match(text, @"\blocation\s+/\s*\{");
            Assert.True(root.Success, "لا كتلةَ location / — لا شيءَ يخدمُ الملفاتَ الثابتةَ أصلاً.");
            Assert.Contains("try_files $uri", Block(text, root.Index + root.Length - 1), StringComparison.Ordinal);
        }

        [Fact]
        public void FileSurvivesTheImageBuildContext()
        {
            var ignore = RepoPath("frontend", ".dockerignore");
            if (!File.Exists(ignore)) return;      // لا استبعادٍ ⇒ يصلُ الملفُ حتماً
            var contextPath = "public/.well-known/security.txt";
            var killers = File.ReadAllLines(ignore)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal))
                .Where(l => l is "*" or "*.txt" || l.Contains("well-known", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("security.txt", StringComparison.OrdinalIgnoreCase)
                            || contextPath.StartsWith(l.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(l.TrimEnd('/'), "public", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.True(killers.Count == 0,
                "سطرُ استبعادٍ في frontend/.dockerignore يمنعُ الملفَ من الوصولِ إلى صورةِ التقديمِ (" +
                string.Join("، ", killers) + $") — البناءُ ينجحُ والرابطُ العامُّ يردُّ صفحةَ الواجهةِ على {WebPath}.");
        }

        /// <summary>حُقولُ RFC 9116: «اسم: قيمة»، مع تخطّي أسطرِ التعليقاتِ والفارغةِ.</summary>
        private static List<(string Name, string? Value)> Fields(string text)
        {
            var found = new List<(string, string?)>();
            foreach (var line in text.Split('\n'))
            {
                var l = line.TrimEnd('\r').Trim();
                if (l.Length == 0 || l.StartsWith("#", StringComparison.Ordinal)) continue;
                var colon = l.IndexOf(':');
                if (colon <= 0) { found.Add((l, null)); continue; }
                found.Add((l[..colon].Trim().ToLowerInvariant(), l[(colon + 1)..].Trim()));
            }
            return found;
        }

        /// <summary>متنُ الكتلةِ من القوسِ المفتاحِ إلى مغلقِهِ.</summary>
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

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
                directory = directory.Parent;
            Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبار.");
            return directory!.FullName;
        }
    }
}
