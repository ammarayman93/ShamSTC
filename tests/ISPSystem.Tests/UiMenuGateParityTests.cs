using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

// قائمةُ القائمةِ لا قائمةُ المالكِ: كلُّ سطرٍ هنا يقرأُ نصَّ الواجهةِ والمتحكِّمِ والقالبِ
// من الشجرةِ، فلا قاعدةَ بياناتٍ ولا متصفّحَ — طبقته «unit» لا «db».
namespace ISPSystem.Tests;

/// <summary>
/// الميزانُ بينَ ما تُريهِ القائمةُ الجانبيةُ وما يفتحُهُ البابُ: شاشةٌ تظهرُ ليـدٍ
/// لا تملِكُ رمزَ قراءتِها رحلةٌ تبدأُ في الظلِّ وتنتهي برقمٍ أحمرَ، وبابٌ يقرؤُهُ رمزٌ
/// لا تسمّيهِ القائمةُ شاشةٌ مخفيّةٌ عن صاحبِ الحقِّ. حملتُ الموجاتِ م١–م٨ الأبوابَ إلى
/// الرموزِ، وهذا الحارسُ يربطُ الضفةَ الأخرى بستّةِ صفوفَ مجمّدةٍ: المسارُ ← رموزُ
/// بوّابتِهِ ← ملفُّ المتحكِّمِ ← رمزُ القراءةِ فيهِ ← الأيدي في القوالبِ التي تملِكُ
/// الطرفينِ. لا يُخمَّنُ هنا رقمٌ: كلُّ عدٍّ يُقرأُ من النصِّ، والفراغُ فشلٌ لا نجاحٌ.
/// </summary>
public sealed class UiMenuGateParityTests
{
    /// <summary>
    /// صفٌّ واحدٌ لكلِّ شاشةٍ كانت بوّابتُها تُسمّي رمزاً غيرَ رمزِ بابِ القراءةِ، أو
    /// صارت بالرمزِ بعدَ أن كانت «مقصورَةً على الإدارةِ». الرُّتبةُ لا تتزايدُ: من وسّعَ
    /// باباً أو ضيّقَ بوّابةً يمشي معهُ في الصفِّ، ومن أرادَ صفّاً جديداً فليأتِ بدليلِهِ.
    /// </summary>
    private static readonly (string Path, string[] Menu, string Controller, string[] ReadDoor)[] ParityRows =
    {
        // جردُ الشبكةِ بأربعِ شاشاتٍ يقرؤُهُ من جدولِ اللوحةِ لا من الراوترِ: رمزُ
        // المايكروتيك كانَ يُري الأبراجَ للدعمِ ويطردُهُ عندَ أوَّلِ طلبٍ.
        ("/topology", new[] { "network.inventory.manage" }, "NetworkInventoryController.cs", new[] { "network.inventory.manage" }),
        ("/towers", new[] { "network.inventory.manage" }, "NetworkInventoryController.cs", new[] { "network.inventory.manage" }),
        ("/distribution-points", new[] { "network.inventory.manage" }, "NetworkInventoryController.cs", new[] { "network.inventory.manage" }),
        ("/ptp-links", new[] { "ptp.view" }, "PtpLinksController.cs", new[] { "ptp.view" }),
        // استيرادانِ كانا «Admin» نصّاً فصارا رمزاً لا يملِكُهُ قالبٌ: البوّابةُ تُغلَقُ
        // بنفسِ اليدِ التي أُغلقَ بها البابُ، لا بسطرٍ يسمّي الإدارةَ في الواجهةِ.
        ("/subscriber-import", new[] { "clients.import" }, "SubscriberImportController.cs", new[] { "clients.import" }),
        ("/ledger-import", new[] { "ledger.import" }, "LedgerImportController.cs", new[] { "ledger.import" }),
    };

    /// <summary>
    /// البوابةُ التي تُسمّيها القائمةُ هي المجمّدةُ حرفيّاً، لا أوسعُ منها ولا أضيقَ:
    /// زيادةُ رمزٍ تُري الشاشةَ ليدٍ لا تقرأُ بابَها، ونقصانُهُ يخفيها عمّن يملكُ الحقَّ.
    /// </summary>
    [Fact]
    public void MenuGates_FrozenRows_MatchLayoutLiterally()
    {
        var layout = MenuBlock();
        Assert.True(ParityRows.Length >= 6, "صفوفُ الميزانِ المجمّدةُ يجبُ ألا تتناقصَ تحتَ الستةِ.");

        foreach (var (path, menu, _, _) in ParityRows)
        {
            var window = MenuEntryWindow(layout, path);
            var gate = Regex.Match(window, @"permissions:\s*\[(?<list>[^\]]*)\]");
            Assert.True(gate.Success, $"بوّابةُ «{path}» لم تُسمَّ بصفةِ «permissions»: البوابةُ النصيّةُ لا تُحرسُ.");

            var codes = Codes(gate.Groups["list"].Value);
            Assert.Equal(menu, codes.ToArray());
        }
    }

    /// <summary>
    /// رمزُ القراءةِ المجمّدُ ما زالَ حاجزاً لكلِّ فعلِ قراءةٍ في المتحكِّمِ: بابٌ يُسمّى
    /// باسمٍ جديدٍ في موجةٍ تاليةٍ دونَ أن تلحقَهُ القائمةُ يتركُ الشاشةَ كاذبةً، وبابٌ
    /// بلا رمزٍ يفتحُ ما تُظهرُهُ البوّابةُ لكلِّ موظفٍ.
    /// </summary>
    [Fact]
    public void MenuReadDoors_StillGuardEveryGetInTheController()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, _, controller, readDoor) in ParityRows)
        {
            var source = StripLineComments(File.ReadAllText(RepoFile("Controllers", controller)));
            var classSplit = source.IndexOf("public class", StringComparison.Ordinal);
            Assert.True(classSplit > 0, $"لم يُعثر على تعريفِ الصنفِ في {controller}.");

            var classGate = GateCodes(source.Substring(0, classSplit));
            var declared = new HashSet<string>(classGate.Concat(AllGateCodes(source)), StringComparer.Ordinal);
            Assert.True(declared.IsSupersetOf(readDoor),
                $"رمزُ بوّابةِ «{path}» غيرُ مكتوبٍ على بابٍ في {controller}: القائمةُ تُجمِّدُ رمزاً لا يحمي شيئاً.");

            var gets = Regex.Matches(source, @"\[Http");
            var checkedGets = 0;
            for (var i = 0; i < gets.Count; i++)
            {
                if (!source.AsSpan(gets[i].Index).StartsWith("[HttpGet".AsSpan(), StringComparison.Ordinal)) continue;
                var end = i + 1 < gets.Count ? gets[i + 1].Index : source.Length;
                var window = source.Substring(gets[i].Index, end - gets[i].Index);
                var effective = new HashSet<string>(classGate.Concat(GateCodes(window)), StringComparer.Ordinal);
                Assert.True(effective.Overlaps(readDoor),
                    $"قراءةٌ في {controller} لا يحميها رمزُ بوّابةِ «{path}»: القائمةُ تعرضُ ما يُطرَدُ عليهِ.");
                checkedGets++;
            }

            Assert.True(checkedGets > 0, $"لا فعلَ قراءةٍ في {controller}: تغيّرَ اسمُ المتحكِّمِ أم صارت الشاشةُ بلا مصدرٍ؟");
            seen.Add(controller);
        }

        Assert.True(seen.Count >= 4, "الملفاتُ المحروسةُ أقلُّ من أربعةٍ: صفوفُ الميزانِ لا تُقرأُ كلُّها.");
    }

    /// <summary>
    /// اليدُ التي ترى الشاشةَ تملِكُ رمزَ بابِها، والتي لا تملِكُهُ لا تراها: القياسُ من
    /// قوالبِ البذرِ لا من الإنتاجِ، فقرارُ المنحِ كتابٌ لا قاعدةٌ، ومن زادَ قالباً رمزاً
    /// للسببِ نفسِهِ الذي كانَ للبوّابةِ وجبَ أن يقرَأَ السببينِ معاً لا واحدًا.
    /// </summary>
    [Fact]
    public void MenuVisibility_HoldersEqualReadDoorHolders()
    {
        var grants = RoleListRatchetTests.SeedGrants();
        Assert.Equal(5, grants.Count);

        foreach (var (path, menu, controller, readDoor) in ParityRows)
        {
            var menuHolders = Holders(grants, menu);
            var doorHolders = Holders(grants, readDoor);
            Assert.True(menuHolders.SetEquals(doorHolders),
                $"بوّابةُ «{path}» تُري الشاشةَ ليدٍ لا تملِكُ قراءةَ {controller}: " +
                $"[{string.Join(", ", menuHolders.Order(StringComparer.Ordinal))}] مقابلَ " +
                $"[{string.Join(", ", doorHolders.Order(StringComparer.Ordinal))}].");
        }
    }

    /// <summary>
    /// «مقصورٌ على الإدارةِ» استثناءٌ مُعلَنٌ لا عادةٌ: شاشةٌ واحدةٌ تخرجُ على قاعدةِ
    /// الرمزِ المسمّى لأنَّ بابَها متغيّرُ بيئةِ الخادمِ لا قرارُ صلاحيةٍ. القائمةُ
    /// المجمّدةُ تتناقصُ ولا تتزايدُ، فكلُّ بوّابةٍ جديدةٍ بصفةِ الإدارةِ تمرُّ من هنا.
    /// </summary>
    [Fact]
    public void AdminOnlyMenuEntries_AreTheFrozenWhitelist()
    {
        var layout = MenuBlock();
        var adminOnly = MenuPaths(layout)
            .Where(p => Regex.IsMatch(MenuEntryWindow(layout, p), @"adminOnly:\s*true"))
            .ToArray();

        Assert.Equal(new[] { "/secrets" }, adminOnly);
    }

    /// <summary>
    /// اثنتا عشرةَ مجموعةً في الكتالوجِ، فاثنتا عشرةَ تسميةً في شاشةِ منحِ الصلاحياتِ:
    /// الساقطُ يظهرُ مفتاحاً أجنبيّاً بينَ عربيةٍ، فيقرأُهُ المالكُ بقايا تجربةٍ لا
    /// حقولَ رواتبَ وجلساتٍ. التساويُ مجموعتينِ لا قائمةً، والرتبةُ مجموعةُ الحارسِ.
    /// </summary>
    [Fact]
    public void PermissionGroups_AllTwelveHaveArabicLabelsInUsersPage()
    {
        var seed = StripLineComments(File.ReadAllText(RepoFile("PermissionSeed.cs")));
        var catalogGroups = Regex.Matches(seed, @"\bP\(\s*""[^""]+"",\s*""[^""]*"",\s*""(?<g>[^""]+)""\s*\)")
            .Select(m => m.Groups["g"].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(g => g, StringComparer.Ordinal)
            .ToArray();
        Assert.True(catalogGroups.Length >= 12, $"مجموعاتُ الكتالوجِ أقلُّ من اثنتي عشرةَ: قُرِئَ {catalogGroups.Length}.");

        var users = File.ReadAllText(RepoFile("frontend", "src", "pages", "Users.tsx"));
        var labels = Regex.Match(users, @"GROUP_LABELS:\s*Record<string,\s*string>\s*=\s*\{(?<body>.*?)\};", RegexOptions.Singleline);
        Assert.True(labels.Success, "لم تُقرأْ GROUP_LABELS من شاشةِ المستخدمينَ.");
        var keyed = Regex.Matches(labels.Groups["body"].Value, @"(?<k>[A-Za-z]+)\s*:").Select(m => m.Groups["k"].Value).ToArray();

        var order = Regex.Match(users, @"GROUP_ORDER\s*=\s*\[(?<body>[^\]]*)\]");
        Assert.True(order.Success, "لم تُقرأْ GROUP_ORDER من شاشةِ المستخدمينَ.");
        var ordered = Regex.Matches(order.Groups["body"].Value, "'(?<g>[^']+)'").Select(m => m.Groups["g"].Value).ToArray();

        Assert.Equal(catalogGroups, keyed.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal(catalogGroups.Length, ordered.Length);
        Assert.Equal(ordered.Length, ordered.Distinct(StringComparer.Ordinal).Count());
        Assert.True(new HashSet<string>(keyed, StringComparer.Ordinal).IsSupersetOf(ordered),
            "ترتيبُ المجموعاتِ يذكرُ مفتاحاً لا ترجمةَ لهُ في لوحةِ منحِ الصلاحياتِ.");
    }

    /// <summary>
    /// رتبةُ العضويةِ (خ١٠): ثمانيةٌ وخمسونَ ملفّاً في «frontend/src» تسمّي بوّابتُهُ العضويةَ
    /// بدلَ رمزِ البابِ — أربعةٌ وثلاثونَ ملفَّ شيفرةٍ وأربعةٌ وعشرونَ ملفَّ اختبارٍ، بخمسةِ
    /// أنماطٍ (<c>isAdmin</c>، <c>isAdminRole</c>، <c>role ===</c>، <c>roles.includes</c>،
    /// <c>hasRole</c>). السقفانِ معاً لأنَّ كلَّ ملفٍّ في القائمةِ بوابةٌ تُفرَدُ بيدِ المديرِ
    /// لا برمزٍ، وقرارُ المالكِ أنَّ القائمةَ المجمّدةَ لا تتزايدُ وهدفَها التناقصُ.
    /// انفصالُ السقفينِ يمنعُ أن يُحاسَبَ اختبارٌ يحرسُ عضويةً قائمةً كأنَّهُ بوّابةٌ جديدةٌ.
    ///
    /// السقفانِ مقيسانِ هنا على شجرةِ دمجِ 2027-01-02، وكانا (٣٢ ثمَّ ٥١) مقيسَيْنِ على شجرةِ
    /// #422 وحدَها. الزيادةُ أربعةُ ملفَّاتٍ، ملفَّانِ من كلِّ طرفٍ، وهي unionٌ لا إهمالٌ:
    /// «components/AuthAuditPanel.tsx» (ثلاثةُ مواضعِ عضويةٍ في شجرةِ الموادِ، صفرٌ في #422)
    /// و«pages/StockReconciliation.tsx» (ملفٌّ لا وجودَ لهُ في #422) من طرفِ الموادِ؛
    /// و«pages/Dashboard.tsx» و«pages/Settings.tsx» (موضعانِ لكلٍّ) من موجةِ اللوحةِ.
    /// لا ملفَّ عضويةٍ ضاعَ: قائمةُ كلِّ طرفٍ فرْعٌ من هذهِ القائمةِ (فُحِصَ بالقياسِ لا بالثقةِ).
    /// الرتبةُ تُستأنَفُ من المقيسِ المجموعِ، والتناقصُ مطلوبٌ من هنا في #424؛ ولا بوّابةٍ
    /// قُطِعَتْ عضويتُها في هذا الدمجِ، لأنَّ ذلكَ تغييرُ سلوكٍ لا تسويةُ تعارضٍ.
    /// </summary>
    [Fact]
    public void MembershipGates_AreFrozenAtTheMeasuredCeiling()
    {
        const int codeCeiling = 34;
        const int totalCeiling = 58;

        var root = Path.Combine(RepositoryRoot(), "frontend", "src");
        var code = new List<string>();
        var all = new List<string>();
        foreach (var file in Directory.GetFiles(root, "*.tsx", SearchOption.AllDirectories)
                     .Concat(Directory.GetFiles(root, "*.ts", SearchOption.AllDirectories)))
        {
            var hits = MembershipPattern.Matches(File.ReadAllText(file)).Count;
            if (hits == 0) continue;
            all.Add(Path.GetRelativePath(root, file));
            if (!Path.GetFileName(file).Contains(".test.", StringComparison.Ordinal)) code.Add(Path.GetRelativePath(root, file));
        }

        Assert.True(all.Count > 0, "الماسحُ لم يرَ عضويةً في الواجهةِ كلِّها: تغيّرَ النمطُ أم انقلبتِ الشجرةُ؟");
        Assert.True(code.Count <= codeCeiling,
            $"بوّاباتُ عضويةٍ في الشيفرةِ زادتْ عن {codeCeiling}: القائمةُ تتزايدُ لا تتناقصُ — " +
            string.Join(", ", code.Order(StringComparer.Ordinal)));
        Assert.True(all.Count <= totalCeiling,
            $"ملفاتُ العضويةِ (شيفرةً واختباراتٍ) زادتْ عن {totalCeiling}: " +
            string.Join(", ", all.Except(code).Order(StringComparer.Ordinal)));
    }

    private static readonly Regex MembershipPattern = new(
        @"\bisAdmin\b|\bisAdminRole\b|role\s*===|\broles\.includes\b|\bhasRole\b", RegexOptions.Compiled);

    /// <summary>
    /// مصدرُ القائمةِ وحدَهُ: «menuStructure» من فاتحتِهِ إلى أولِ «];» عندَ أولِ
    /// العمودِ، فلا خريطةُ توجيهٍ ولا جدولُ روابطَ يدخلُ العدَّ. والفراغُ فشلٌ لا نجاحٌ:
    /// مصفوفةٌ لا بوّابةَ فيها تجعلُ كلَّ ما فوقَ حارسًا لا يحرسُ شيئًا.
    /// </summary>
    private static string MenuBlock()
    {
        const string anchor = "export const menuStructure";
        var source = StripLineComments(File.ReadAllText(RepoFile("frontend", "src", "components", "Layout.tsx")));
        var start = source.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(start >= 0, "لم تُقرأْ «menuStructure» مصدَّرةً من مكوّنِ القائمةِ.");

        var rest = source.Substring(start);
        var end = rest.IndexOf("\n];", StringComparison.Ordinal);
        Assert.True(end > 0, "لم تُغلقْ قائمةُ الجانبِ مصفوفتَها.");

        var block = rest.Substring(0, end);
        Assert.True(MenuPaths(block).Count() >= 40,
            $"أقلُّ من أربعينَ مساراً في القائمةِ: قُرِئَ {MenuPaths(block).Count()}.");
        return block;
    }

    private static HashSet<string> Holders(Dictionary<string, HashSet<string>> grants, string[] codes)
    {
        var set = new HashSet<string>(codes, StringComparer.Ordinal);
        return grants.Where(kv => kv.Value.Overlaps(set)).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>كلُّ الرموزِ في وسومِ HasPermissionِ ضمنَ النصِّ.</summary>
    private static HashSet<string> AllGateCodes(string source)
    {
        var all = new HashSet<string>(StringComparer.Ordinal);
        all.UnionWith(GateCodes(source));
        return all;
    }

    private static IEnumerable<string> GateCodes(string source) =>
        Regex.Matches(source, @"\[HasPermission\((?<args>[^)]*)\)\]")
            .SelectMany(m => Regex.Matches(m.Groups["args"].Value, @"""(?<c>[^""]+)"""))
            .Select(m => m.Groups["c"].Value);

    /// <summary>
    /// مدخلُ القائمةِ من «path:» إلى الذي قبلَهُ: سطرٌ واحدٌ عندَ أبناءِ المجموعاتِ
    /// وأسطرٌ أربعةٌ عندَ المدخلِ المستقلِّ، فالنافذةُ لا السطرُ هي وحدةُ القراءةِ.
    /// </summary>
    private static string MenuEntryWindow(string source, string path)
    {
        var marker = $"path: '{path}'";
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"«{path}» ليسَ في قائمةِ الجانبِ.");
        Assert.True(source.IndexOf(marker, start + marker.Length, StringComparison.Ordinal) < 0,
            $"«{path}» مذكورٌ مرّتينِ في القائمةِ: البوّابةُ تُقرأُ من أولِهِما لا من كلتِهِما.");

        var next = source.IndexOf("path: '", start + marker.Length, StringComparison.Ordinal);
        return source.Substring(start, (next < 0 ? source.Length : next) - start);
    }

    private static IEnumerable<string> MenuPaths(string source) =>
        Regex.Matches(source, @"path:\s*'(?<p>/[^']*)'").Select(m => m.Groups["p"].Value);

    /// <summary>
    /// قائمةُ الرموزِ بينَ قوسينِ: الواجهةُ تُكتبُ بعلامةِ الاقتراحِ المفردةِ والبابُ
    /// المسمّى بعلامةِ النصِّ المزدوجةِ، فمُعرِّفٌ واحدٌ يحملُ الصيغتِينِ وإلا صارَ
    /// الفراغُ نجاحاً — والماسحُ الذي لا يقرأُ شيئاً يعدُّ صفرَ بوّابةٍ على صفرٍ.
    /// </summary>
    private static List<string> Codes(string commaSeparated) =>
        Regex.Matches(commaSeparated, @"'(?<c>[^']+)'|""(?<c>[^""]+)""").Select(m => m.Groups["c"].Value).ToList();

    /// <summary>
    /// الشروحُ خارجَ النصِّ: العربيةُ تذكرُ «permissions» و«adminOnly» في الشرحِ كما في
    /// الكودِ، ولو عدَّها الماسحُ لأصبحَ كلُّ سطرِ توضيحٍ بوّابةً. الأسطرُ تبقى فيبقى
    /// رقمُ السطرِ في رسالةِ الفشلِ دالًّا.
    /// </summary>
    private static string StripLineComments(string source) =>
        string.Join("\n", source.Split('\n').Select(l =>
        {
            var cut = l.IndexOf("//", StringComparison.Ordinal);
            return cut < 0 ? l : l.Substring(0, cut);
        }));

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
