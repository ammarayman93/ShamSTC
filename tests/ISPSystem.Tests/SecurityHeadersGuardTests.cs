using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// عقدُ <c>frontend/security-headers.conf</c> و<c>frontend/index.html</c>.
    /// الوثيقةُ وصفتْ سياسةَ المحتوى زمناً أنَّ <c>script-src</c> يحملُ
    /// <c>'unsafe-inline'</c> لأنَّ في الصفحةِ معالِجَ onload مضمّناً — ثمَّ نُقلَ
    /// المعالِجُ إلى <c>font-loader.js</c> وحُذِفَ الاستثناءُ وبقيَ الكلامُ. الحواجزُ
    /// هنا تُقرأُ من الملفَينِ لا من السطرِ المرجعيِّ، لأنَّ الخطأَ الصامتَ في هذا
    /// الملفِ هو شاشةٌ بيضاءُ عندَ المشتركِ (style-src ضاقَتْ) أو بابُ XSSٍ مفتوحٌ
    /// (script-src اتَّسَعَتْ)، ولا واحدةَ منهما تُرى في اختبارِ وحدةٍ آخرَ.
    /// </summary>
    public class SecurityHeadersGuardTests
    {
        private static string RepoPath(params string[] parts)
        {
            var pieces = new List<string> { RepositoryRoot() };
            pieces.AddRange(parts);
            return Path.Combine(pieces.ToArray());
        }

        private static string HeadersFile()
        {
            var path = RepoPath("frontend", "security-headers.conf");
            Assert.True(File.Exists(path), "لم يُقرَأْ frontend/security-headers.conf — شرطُ الرؤوسِ بلا مرجعٍ.");
            return File.ReadAllText(path);
        }

        /// <summary>قيودُ السياسةِ كما تُقرأُ من سطرِ add_header: «اسمُ القيدِ → tokens».</summary>
        private static List<(string Name, string Value)> Directives()
        {
            var m = Regex.Match(HeadersFile(),
                "add_header\\s+Content-Security-Policy\\s+\"(?<csp>[^\"]+)\"");
            Assert.True(m.Success, "لا سطرَ add_header Content-Security-Policy — لا سياسةَ تُحمَلُ، والواجهةُ تركبُ بلا قيدٍ.");
            var list = new List<(string, string)>();
            foreach (var part in m.Groups["csp"].Value.Split(';'))
            {
                var directive = part.Trim();
                if (directive.Length == 0) continue;
                var space = directive.IndexOf(' ');
                list.Add(space < 0 ? (directive.ToLowerInvariant(), "")
                                   : (directive[..space].ToLowerInvariant(), directive[(space + 1)..].Trim()));
            }
            return list;
        }

        [Fact]
        public void ScriptSrcCarriesNoUnsafeInline()
        {
            var script = Directives().FirstOrDefault(d => d.Name == "script-src");
            Assert.NotNull(script.Name);
            Assert.False(script.Value.Contains("unsafe-inline", StringComparison.OrdinalIgnoreCase),
                "script-src استعادتْ 'unsafe-inline': أيُّ حقنٍ في حقلِ اسمٍ أو مذكّرةٍ يصيرُ " +
                "سكربتاً يقرأُ توكنَ الجلسةِ، والعزلُ الذي تبنيهِ HasPermission لا يحمي منهُ.");
            Assert.False(script.Value.Contains("unsafe-eval", StringComparison.OrdinalIgnoreCase),
                "script-src تحملُ 'unsafe-eval': محرّكُ قوالبَ يبنِي شيفرةً وقتَ التشغيلِ " +
                "ويُطفئُ بقيّةَ السياسةِ عمليّاً.");
            Assert.Equal("'self'", script.Value);
        }

        [Fact]
        public void UnsafeInlineIsConfinedToStyleSrc()
        {
            var leaking = Directives()
                .Where(d => d.Value.Contains("unsafe-inline", StringComparison.OrdinalIgnoreCase) && d.Name != "style-src")
                .Select(d => d.Name)
                .ToList();
            Assert.True(leaking.Count == 0,
                "'unsafe-inline' دخلتْ قيداً غيرُ style-src (" + string.Join("، ", leaking) +
                "): الاستثناءُ مسموحٌ لأنَّ MUI/Emotion تحقنُ وسومَ style وقتَ التشغيلِ، لا في غيرِهِ.");

            var style = Directives().FirstOrDefault(d => d.Name == "style-src");
            Assert.Contains("unsafe-inline", style.Value, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void EveryHeaderIsAddedAlways()
        {
            // بلا always تُرسَلُ الرؤوسُ مع 2xx/3xx فقط، فصفحةُ 404 أو 500 تصلُ عاريةً.
            var missing = Regex.Matches(HeadersFile(), @"^\s*add_header\s+(?<n>[\w-]+)\s+(?<v>.*?);\s*$",
                    RegexOptions.Multiline)
                .Cast<Match>()
                .Where(m => !m.Groups["v"].Value.TrimEnd().EndsWith("always", StringComparison.Ordinal))
                .Select(m => m.Groups["n"].Value)
                .ToList();
            Assert.True(missing.Count == 0,
                "بلا always: (" + string.Join("، ", missing) + ") — الترويسةُ تسقطُ عن الردودِ غيرِ الناجحةِ، " +
                "وشاشةُ الخطأِ هي ما يراهُ المهاجمُ لا الصفحةُ الرئيسيةُ.");
        }

        [Fact]
        public void IndexHtmlHasNoInlineScriptNorHandler()
        {
            // الشرطُ الذي يجعلُ script-src 'self' ممكناً: لا معالِجَ مضمّنَ ولا سكربتٍ بلا src.
            var path = RepoPath("frontend", "index.html");
            Assert.True(File.Exists(path), "لم يُقرَأْ frontend/index.html — لا مرجعَ لشرطِ script-src.");
            var html = File.ReadAllText(path);

            var handlers = Regex.Matches(html, @"\son[a-z]+\s*=")
                .Cast<Match>()
                .Select(m => m.Value.Trim())
                .ToList();
            Assert.True(handlers.Count == 0,
                "معالِجٌ مضمّنٌ في index.html (" + string.Join("، ", handlers) +
                ") معَ script-src 'self': المتصفحُ يتجاهلُهُ بصمتٍ فتعودَ الشاشةُ البيضاءُ للخطوطِ.");

            var inline = Regex.Matches(html, @"<script(?![^>]*\bsrc\s*=)[^>]*>", RegexOptions.IgnoreCase).Count;
            Assert.True(inline == 0,
                $"{inline} وسمُ script بلا src في index.html: لا يُنفَّذُ تحتَ script-src 'self'، " +
                "فإمّا أن يُنقَلَ إلى ملفٍ (كما فُعِلَ بـfont-loader.js) وإمّا أن تُوسَّعَ السياسةُ خسارةً.");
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
