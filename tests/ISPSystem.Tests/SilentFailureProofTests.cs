using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ISPSystem.Controllers;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// كلُّ ما يُكتبُ إلى standard output في أثناءِ خدمةِ طلبٍ يُمحى: لا يصلُ إلى ملفِ سجلٍّ
/// ولا إلى اللوحةِ ولا إلى عاملِ الصيانةِ الذي يقلّبُ الحاوياتِ — فكانَ الفشلُ يحدثُ
/// والرسولُ أصمَّ، وتقولُ الشاشةُ «تمَّ» أو «غيرُ متصلٍ» بلا شاهدٍ ولا دليلٍ. القاعدةُ
/// أنَّ مسارَ الطلبِ يتكلّمُ عبرَ <c>ILogger</c> حصراً، والاستثناءُ ملفُّ إقلاعٍ واحدٌ
/// (<c>Services/DataProtectionSetup.cs</c>) يُنادى قبلَ أن توجدَ سلسلةُ الحقنِ؛ وكتبُ
/// الإقلاعِ في Program.cs وStartup.cs وData/DatabaseUpgrader.cs خارجُ الحسابِ لأنَّ لا
/// طلبَ يُخدَمُ بعدُ. النصفُ الثاني أمانةٌ لا سجلٌّ: «غيرُ متصلٍ» نتيجةُ سؤالٍ، فإذا
/// لم تُقرَأْ قائمةُ الجلساتِ ولم يُقرَأْ radacctُ فليسَ عندنا إلا «لم تُقرَأْ».
/// </summary>
public sealed class SilentFailureProofTests
{
    /// <summary>ملفاتٌ تُطبعُ فيها الطباعةُ معقولةً، لسببٍ يُذكرُ لا بتهذيبٍ.</summary>
    private static readonly string[] SilentSinkAllowList =
    {
        // توسيعُ حلقةِ مفاتيح Data Protection يُنادى داخل ConfigureServices، حينَ لا
        // وجودَ بعدُ لأيِّ ILogger. الطباعةُ احتياطٌ حينَ لا تُمرَّرُ قائمةُ تحذيراتِ
        // الإقلاعِ؛ وفي التشغيلِ الحقيقي تُحمَلُ الرسالةُ إلى _startupWarnings فتُقالُ
        // عبرَ السجلِّ في Configure.
        "Services/DataProtectionSetup.cs",
    };

    /// <summary>تنظيفُ أفضلِ ما يُتاحةٌ لا قرارٌ يُبنى عليهِ ردٌّ.</summary>
    private static readonly string[] CleanupOnlyFiles =
    {
        // حذفُ ملفٍ مؤقَّتٍ بعدَ استيرادٍ: فشلَهُ يُسرِّبُ مساحةً على القرصِ لا معلومةً،
        // ومسارُ الاختباراتِ التشخيصيةِ معطَّلٌ في الإنتاجِ من #133.
        "Services/PosImportService.cs",
        "Controllers/TestController.cs",
    };

    private static readonly Regex SilentSink =
        new(@"Console\s*\.\s*(Write|Out|Error|In)\b", RegexOptions.Compiled);

    private static readonly Regex CatchBodies =
        new(@"catch\s*(\([^)]*\))?\s*\{([^{}]*)\}", RegexOptions.Compiled);

    private static readonly Regex AsyncVoid =
        new(@"\basync\s+void\b", RegexOptions.Compiled);

    // سطرٌ يبدأُ بـ Task ولا awaitَ أمامَهُ: الندائةُ تُسلَّمُ ولا أحدَ ينتظرُها.
    private static readonly Regex OrphanTask =
        new(@"^[ \t]*Task\s*\.\s*(?:Run|Start|Factory)\b", RegexOptions.Compiled | RegexOptions.Multiline);

    // `_ = Foo(...)`: كلُّ نتيجةٍ تُرمى، فإن كانتْ مهمةً لم يبقَ لخطئِها سامعٌ.
    // awaitedُ مستثنًى: الخطأُ وصلَ إلى caller وإنْ طُرحتِ القيمةُ.
    private static readonly Regex DiscardedCall =
        new(@"^[ \t]*_[ \t]*=[ \t]*(?!await\b)[\w.]+\s*\(", RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void RequestPath_NeverPrintsToStdout_OnlyTheLoggerIsSeen()
    {
        var offenders = new List<string>();
        foreach (var file in SourcesIn("Controllers", "Services"))
        {
            if (SilentSinkAllowList.Contains(RelativeToRoot(file), StringComparer.OrdinalIgnoreCase))
                continue;

            var code = CodeOnly(File.ReadAllText(file));
            foreach (Match match in SilentSink.Matches(code))
            {
                var line = code[..match.Index].Count(c => c == '\n') + 1;
                offenders.Add($"{RelativeToRoot(file)}:{line} {match.Value}");
            }
        }

        Assert.True(offenders.Count == 0,
            "مسارُ الطلبِ يطبعُ في stdout حيثَ لا يسمعُ أحدٌ — حوّلْها إلى ILogger." +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void CatchBlocks_NeverEmptyOnTheRequestPath()
    {
        // الطباعةُ في stdout صمتٌ بصوتٍ، وcatchٌ فارغٌ صمتٌ مطبَقٌ: القرارُ المبنيُّ
        // على «لم يُقرأْ شيءٌ» لا يفرّقُ بينَ لا شيءٍ وشيءٍ لم نرَهُ. تعليقٌ في الجسمِ
        // يكفي شاهدًا: المطلوبُ أنْ يُقالَ ماذا خسرنا، لا أنْ يُقالَ شيءٌ.
        var offenders = new List<string>();
        foreach (var file in SourcesIn("Controllers", "Services"))
        {
            if (CleanupOnlyFiles.Contains(RelativeToRoot(file), StringComparer.OrdinalIgnoreCase))
                continue;

            var source = File.ReadAllText(file);
            foreach (Match match in CatchBodies.Matches(source))
            {
                // استثناءُ الإلغاءِ قرارٌ لا حادثٌ: الحلقةُ أُغلِبتْ ولا شيءَ فشلَ.
                if (match.Groups[1].Value.Contains("Canceled", StringComparison.OrdinalIgnoreCase))
                    continue;

                var body = match.Groups[2].Value;
                if (CodeOnly(body).Trim().Length > 0) continue;                 // يفعلُ شيئًا
                if (body.Contains("//", StringComparison.Ordinal) ||
                    body.Contains("/*", StringComparison.Ordinal)) continue;      // يشرحُ نفسَهُ

                var line = source[..match.Index].Count(c => c == '\n') + 1;
                offenders.Add($"{RelativeToRoot(file)}:{line}");
            }
        }

        Assert.True(offenders.Count == 0,
            "catchٌ بلا سجلٍّ ولا إعادةِ طرحٍ يُمحى أثرُهُ." +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void OrphanTasks_NeverRunOnTheRequestPath()
    {
        // مهمةٌ لا ينتظرُها أحدٌ ولا يسمعُ سقوطَها: الاستثناءُ فيها يذهبُ إلى حارسِ
        // المهامِ غيرِ المرقَّبةِ أو يُنهي العمليةَ، والطلبُ يكونُ قد قال «تمَّ» وهو
        // لم ينفّذْ. ثلاثةُ أشكالٍ تُمنعُ لأنَّ كلَّها يُنتجُ عملاً بلا شاهدٍ:
        // `async void` (لا يُنتظَرُ ولا يُلتقَطُ خطأهُ)، و`Task.Run`/`Start` واقفةً
        // وحدَها في سطرٍ (لا await أمامَها)، وإسقاطُ نتيجةِ ندائةٍ في `_ =`.
        var offenders = new List<string>();
        foreach (var file in SourcesIn("Controllers", "Services"))
        {
            var code = CodeOnly(File.ReadAllText(file));
            foreach (Match match in AsyncVoid.Matches(code))
            {
                var line = code[..match.Index].Count(c => c == '\n') + 1;
                offenders.Add($"{RelativeToRoot(file)}:{line} async void");
            }
            foreach (Match match in OrphanTask.Matches(code))
            {
                var line = code[..match.Index].Count(c => c == '\n') + 1;
                offenders.Add($"{RelativeToRoot(file)}:{line} مهمةٌ بلا انتظارٍ: {match.Value.Trim()}");
            }
            foreach (Match match in DiscardedCall.Matches(code))
            {
                var line = code[..match.Index].Count(c => c == '\n') + 1;
                offenders.Add($"{RelativeToRoot(file)}:{line} نتيجةٌ تُرمى في _ : {match.Value.Trim()}");
            }
        }

        Assert.True(offenders.Count == 0,
            "عملٌ يُدارُ ولا أحدَ يسمعُ فشلَهُ — انتظرْهُ أو سجّلْهُ." +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void OnlineSentence_KeepsTheFourStatesApart()
    {
        // شاشةُ المشتركِ ٣٦٠ وشاشةُ Clients تقرأانِ هذهِ الجملةَ كما هي: أربعُ حالاتٍ
        // لا حالتانِ، وواحدٌ منها تقولُ «لم نقرأْ» فلا تملكُ حقَّ القولِ بخروجٍ.
        var live = ClientsController.OnlineSentence(isOnline: true, routerChecked: false, accountingChecked: false);
        var routerSaidEmpty = ClientsController.OnlineSentence(isOnline: false, routerChecked: true, accountingChecked: false);
        var radacctSaidEmpty = ClientsController.OnlineSentence(isOnline: false, routerChecked: false, accountingChecked: true);
        var nothingRead = ClientsController.OnlineSentence(isOnline: false, routerChecked: false, accountingChecked: false);

        Has("جلسة حية", live);
        Has("الراوتر", live);

        Has("لا جلسة", routerSaidEmpty);
        Has("قائمة فارغة", routerSaidEmpty);
        Has("لا جلسة", radacctSaidEmpty);
        Has("radacct", radacctSaidEmpty);
        Hasnt("قائمة فارغة", radacctSaidEmpty);

        Has("لم تقرأ", nothingRead);
        Hasnt("لا جلسة", nothingRead);

        Assert.Equal(4, new[] { live, routerSaidEmpty, radacctSaidEmpty, nothingRead }.Distinct().Count());
    }

    [Fact]
    public void OnlineSentence_UnreadNamesItsOwnIgnorance()
    {
        // الكذبةُ التي تمشي بالموظفِ إلى البرجِ بلا سببٍ: راوترٌ لم يُجبْ وradacctٌ
        // لم يُستشرْ، فالشاشةُ تسمّي ذلكَ «خارجٌ». الجملةُ تلزمُ نفسَها بوصفِ القناةِ.
        var unread = ClientsController.OnlineSentence(isOnline: false, routerChecked: false, accountingChecked: false);

        Has("قول بلا دليل", unread);
        Has("لم تقرأ", unread);
        // القناةُ المجهولةُ مسمّاةٌ كلتاهُما: لا قائمةَ جلساتٍ ولا radacct — حتى لا
        // يقرأَ الموظفُ «الراوترُ سليمٌ» فيطمئنَّ إلى أنَّ المشتركِ خارجٌ.
        Has("قائمة جلسات", unread);
        Has("radacct", unread);
    }

    [Fact]
    public void LiveStateContract_BackendAndFrontendNameTheThirdToneAlike()
    {
        // الحقلُ الثنائيُّ هو ما يجعلُ الواجهةَ تكذبُ: إنْ اختفى من الردِّ صارَ
        // «لم تُقرَأْ» «غيرُ متصلٍ» في الشاشةِ ولو بقيَ اسمُهُ مختلفاً في الطرفينِ.
        var backend = File.ReadAllText(RepoFile("Controllers", "ClientsController.cs"));
        var frontend = File.ReadAllText(RepoFile("frontend", "src", "services", "liveState.ts"));

        OrdinalText.Has("onlineUnknown =", backend);
        OrdinalText.Has("onlineNote =", backend);
        OrdinalText.Has("onlineUnknown", frontend);
        OrdinalText.Has("onlineNote", frontend);

        // النغمةُ الثالثةُ تسري على قياسِ الرابطِ وعدِّ الأجهزةِ كما سرتْ على حالةِ
        // الاتصالِ: صفرٌ من راوترٍ صامتٍ كانَ يظهرُ «رابطًا ساكنًا» فيُخطِّطُ زيارةً
        // لتصليحِ ما لا عطلَ فيهِ، فلا يُقبَلُ حقلٌ من غيرِ شاهدِهِ في الطرفين.
        OrdinalText.Has("trafficRead,", backend);
        OrdinalText.Has("devicesEstimateRead =", backend);
        var subscriber = File.ReadAllText(RepoFile("frontend", "src", "pages", "Subscriber360.tsx"));
        OrdinalText.Has("trafficRead", subscriber);
        OrdinalText.Has("devicesEstimateRead", subscriber);

        var authBackend = File.ReadAllText(RepoFile("Controllers", "AuthController.cs"));
        var authContext = File.ReadAllText(RepoFile("frontend", "src", "context", "AuthContext.tsx"));
        OrdinalText.Has("permissionsRead = permissionsRead", authBackend);
        OrdinalText.Has("permissionsRead", authContext);
    }

    private static IEnumerable<string> SourcesIn(params string[] directories)
    {
        var root = RepositoryRoot();
        return directories
            .SelectMany(d => Directory.GetFiles(Path.Combine(root, d), "*.cs", SearchOption.AllDirectories))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
    }

    private static string RelativeToRoot(string file)
    {
        var root = RepositoryRoot();
        return file.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(root, file).Replace('\\', '/')
            : file;
    }

    /// <summary>
    /// يُبقي الشيفرةَ وحدَها: هذا المستودعُ يشرحُ نفسَهُ بالعربيةِ في التعليقاتِ، ولو عُدَّ
    /// كلُّ «Console» فيها إثباتاً لكانَ الحاجزُ يُكسَرُ بنصٍّ لا بسلوكٍ. الأسطرُ تُحفَظُ
    /// كي يبقىَ رقمُ السطرِ في رسالةِ الفشلِ دالاًّ.
    /// </summary>
    private static string CodeOnly(string source)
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
            else if (c is '"' or '\'')
            {
                var before = i;
                i = SkipLiteral(source, i);
                for (var k = before; k < i; k++)
                    if (source[k] == '\n') kept.Append('\n');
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
        var verbatim = quote == '"' && open > 0 && source[..open].TrimEnd().EndsWith("@", StringComparison.Ordinal);
        var i = open + 1;
        while (i < source.Length)
        {
            var c = source[i];
            if (verbatim)
            {
                if (c == '"' && i + 1 < source.Length && source[i + 1] == '"')
                {
                    i += 2;
                    continue;
                }
                if (c == '"') return i + 1;
                i++;
                continue;
            }
            if (c == '\\')
            {
                i += 2;
                continue;
            }
            if (c == quote) return i + 1;
            if (c == '\n' && quote == '\'') return i;   // فاصلةٌ غيرُ مكتملةٍ: نتوقَّفُ بأمانٍ.
            i++;
        }
        return source.Length;
    }

    /// <summary>
    /// مقارنةٌ بلا حركاتٍ وبلغةِ القرصِ: الجملةُ منسوبةٌ إلى الذاكرةِ العربيةِ لا إلى
    /// تشكيلِها، فإعادةُ تشكيلِ كلمةٍ في الشرحِ لا تُسقطُ الدليلَ ولا تُمرِّرُ كذباً.
    /// وإزالتُها التشكيلَ لا تكفي وحدها: «Assert.Contains» يقارنُ بثقافةِ الخيطِ، وقد
    /// تُجيبُ المقارنةُ الثقافيةُ بغيرِ ما يقولُهُ القرصُ، فالمطلوبُ وجهانِ معاً.
    /// </summary>
    private static string Bare(string text) =>
        new(text.Where(ch => ch < '\u064B' || ch > '\u0652').ToArray());

    private static void Has(string needle, string actual) =>
        OrdinalText.Has(Bare(needle), Bare(actual));

    private static void Hasnt(string needle, string actual) =>
        OrdinalText.Lacks(Bare(needle), Bare(actual));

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
