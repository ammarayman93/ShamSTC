using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace ISPSystem.Tests;

// اختبارات ملفات اصطناعية عبر الصدفة، وليست اختبارات بروتوكول أو خادم حي.
// السياسةُ تعدلُ قاعدتينِ معاً: لاحقةُ النطاقِ، والمسافةُ في اسمِ المستخدمِ.
public class RadiusUsernamePolicyTests
{
    // النصُّ كما في الأصلِ وحدَهُ ما يثبُتُ في السكربتِ؛ أمّا السطرُ كاملًا فيجمعُهُ من أجزاءٍ حولَ الاقتباس.
    private const string Prefix = "&Module-Failure-Message += '";
    private const string Suffix = "'";

    private const string RealmOldCondition = @"if ((&User-Name =~ /@/) && (&User-Name !~ /@(.+)\.(.+)$/))  {";
    private const string RealmNewCondition = "if (&User-Name =~ /@$/) {";
    private const string RealmOldBody = "Rejected: Realm does not have at least one dot separator";
    private const string RealmNewBody = "مرفوض: لاحقة النطاق فارغة";
    private const string RealmOldMessage = Prefix + RealmOldBody + Suffix;
    private const string RealmNewMessage = Prefix + RealmNewBody + Suffix;

    private const string SpaceOldCondition = @"if (&User-Name =~ / /) {";
    private const string SpaceNewCondition = @"if (&User-Name =~ /^[ ]|[ ]$/) {";
    private const string SpaceOldBody = "Rejected: User-Name contains whitespace";
    private const string SpaceNewBody = "مرفوض: اسم المستخدم يبدأ أو ينتهي بمسافة";
    private const string SpaceOldMessage = Prefix + SpaceOldBody + Suffix;
    private const string SpaceNewMessage = Prefix + SpaceNewBody + Suffix;

    public enum Rule { Realm, Whitespace }

    private static string Branch(string condition, string message) =>
        "        " + condition + "\n"
        + "            update request {\n"
        + "                " + message + "\n"
        + "            }\n"
        + "            reject\n"
        + "        }\n";

    private static (string OldCondition, string NewCondition, string OldMessage, string NewMessage, string Branch)
        Of(Rule rule) => rule switch
        {
            Rule.Realm => (RealmOldCondition, RealmNewCondition, RealmOldMessage, RealmNewMessage,
                Branch(RealmOldCondition, RealmOldMessage)),
            Rule.Whitespace => (SpaceOldCondition, SpaceNewCondition, SpaceOldMessage, SpaceNewMessage,
                Branch(SpaceOldCondition, SpaceOldMessage)),
            _ => throw new ArgumentOutOfRangeException(nameof(rule))
        };

    private static string Guard(string pattern, string reason) =>
        "        if (&User-Name =~ " + pattern + ") {\n"
        + "            update request {\n"
        + "                &Module-Failure-Message += 'مرفوض: " + reason + "'\n"
        + "            }\n            reject\n        }\n";

    private static string Fixture => "filter_username {\n    if (&User-Name) {\n"
        + Guard(@"/%%\{/", "تسلسل تفسيرٍ في الاسم")
        + Branch(SpaceOldCondition, SpaceOldMessage)
        + Guard(@"/@[^@]*@/", "فواصل نطاق متعددة")
        + Guard(@"/\.\./", "نقطتان متتاليتان")
        + Branch(RealmOldCondition, RealmOldMessage)
        + Guard(@"/\.$/", "نقطة في النهاية")
        + Guard(@"/@\./", "نقطة في بداية النطاق")
        + "    }\n}\n\nfilter_other {\n    noop\n}\n";

    private static string Patched(string fixture) =>
        fixture.Replace(RealmOldCondition, RealmNewCondition).Replace(RealmOldMessage, RealmNewMessage)
               .Replace(SpaceOldCondition, SpaceNewCondition).Replace(SpaceOldMessage, SpaceNewMessage);

    [Fact]
    public void Helper_ChangesBothConditionsAndTheirMessagesOnly()
    {
        WithFixture(Fixture, path =>
        {
            var result = RunHelper(path);
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal(Patched(Fixture), File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        });
    }

    // صورةٌ بُنيتْ بالمساعدِ القديمِ تحملُ قاعدةً مصححةً وأخرى أصليةً: الترقيةُ تُتممُ الناقصةَ.
    [Fact]
    public void Helper_CompletesAPolicyThatHasOnlyOneRulePatched()
    {
        var half = Fixture.Replace(RealmOldCondition, RealmNewCondition).Replace(RealmOldMessage, RealmNewMessage);
        WithFixture(half, path =>
        {
            var result = RunHelper(path);
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal(Patched(Fixture), File.ReadAllText(path));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Helper_CorrectedPolicyIsAnUnchangedSuccess(bool finalNewline)
    {
        var patched = Patched(Fixture);
        if (!finalNewline) patched = patched.TrimEnd('\n');
        WithFixture(patched, path =>
        {
            File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var timestamp = File.GetLastWriteTimeUtc(path);
            var before = File.ReadAllBytes(path);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var result = RunHelper(path);
                Assert.True(result.ExitCode == 0, result.Error);
                Assert.Equal(before, File.ReadAllBytes(path));
                Assert.Equal(timestamp, File.GetLastWriteTimeUtc(path));
            }
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        });
    }

    public enum InvalidSignature
    {
        MissingCondition, MissingMessage, DuplicateBranch, DuplicateMessage,
        MessageOnlyPatched, MessageOutsideBranch,
        WrongUpdateList, MissingReject, WrongPolicy, CorrectedWithoutReject,
        DuplicateCorrectedBranch, DifferentSpacing,
        DuplicatePolicy, CrLf
    }

    [Theory]
    [InlineData(Rule.Realm, InvalidSignature.MissingCondition)]
    [InlineData(Rule.Realm, InvalidSignature.MissingMessage)]
    [InlineData(Rule.Realm, InvalidSignature.DuplicateBranch)]
    [InlineData(Rule.Realm, InvalidSignature.DuplicateMessage)]
    [InlineData(Rule.Realm, InvalidSignature.MessageOnlyPatched)]
    [InlineData(Rule.Realm, InvalidSignature.MessageOutsideBranch)]
    [InlineData(Rule.Realm, InvalidSignature.WrongUpdateList)]
    [InlineData(Rule.Realm, InvalidSignature.MissingReject)]
    [InlineData(Rule.Realm, InvalidSignature.WrongPolicy)]
    [InlineData(Rule.Realm, InvalidSignature.CorrectedWithoutReject)]
    [InlineData(Rule.Realm, InvalidSignature.DuplicateCorrectedBranch)]
    [InlineData(Rule.Realm, InvalidSignature.DifferentSpacing)]
    [InlineData(Rule.Realm, InvalidSignature.DuplicatePolicy)]
    [InlineData(Rule.Realm, InvalidSignature.CrLf)]
    [InlineData(Rule.Whitespace, InvalidSignature.MissingCondition)]
    [InlineData(Rule.Whitespace, InvalidSignature.MissingMessage)]
    [InlineData(Rule.Whitespace, InvalidSignature.DuplicateBranch)]
    [InlineData(Rule.Whitespace, InvalidSignature.DuplicateMessage)]
    [InlineData(Rule.Whitespace, InvalidSignature.MessageOnlyPatched)]
    [InlineData(Rule.Whitespace, InvalidSignature.MessageOutsideBranch)]
    [InlineData(Rule.Whitespace, InvalidSignature.WrongUpdateList)]
    [InlineData(Rule.Whitespace, InvalidSignature.MissingReject)]
    [InlineData(Rule.Whitespace, InvalidSignature.CorrectedWithoutReject)]
    [InlineData(Rule.Whitespace, InvalidSignature.DuplicateCorrectedBranch)]
    [InlineData(Rule.Whitespace, InvalidSignature.CrLf)]
    public void Helper_UnexpectedSignatureFailsWithoutChangingOriginal(Rule rule, InvalidSignature signature)
    {
        var (oldCondition, newCondition, oldMessage, newMessage, branch) = Of(rule);
        var correctedBranch = branch.Replace(oldCondition, newCondition).Replace(oldMessage, newMessage);
        var invalid = signature switch
        {
            InvalidSignature.MissingCondition => Fixture.Replace(oldCondition, "if (&User-Name) {"),
            InvalidSignature.MissingMessage => Fixture.Replace(oldMessage, "&Module-Failure-Message += 'مرفوض'"),
            InvalidSignature.DuplicateBranch => Fixture.Replace(branch, branch + branch),
            InvalidSignature.DuplicateMessage => Fixture.Replace(oldMessage, oldMessage + "\n                " + oldMessage),
            InvalidSignature.MessageOnlyPatched => Fixture.Replace(oldMessage, newMessage),
            InvalidSignature.MessageOutsideBranch => Fixture.Replace(oldMessage, "&Module-Failure-Message += 'مرفوض'")
                .Replace("    noop", "    update request {\n        " + oldMessage + "\n    }"),
            InvalidSignature.WrongUpdateList => Fixture.Replace(branch, branch.Replace("update request", "update reply")),
            InvalidSignature.MissingReject => Fixture.Replace(branch, branch.Replace("reject", "noop")),
            InvalidSignature.WrongPolicy => Fixture.Replace("filter_username {", "filter_other_username {"),
            InvalidSignature.CorrectedWithoutReject => Fixture.Replace(branch, correctedBranch.Replace("reject", "noop")),
            InvalidSignature.DuplicateCorrectedBranch => Fixture.Replace(branch, correctedBranch + correctedBranch),
            InvalidSignature.DifferentSpacing => Fixture.Replace(oldCondition, oldCondition.Replace("  {", " {")),
            InvalidSignature.DuplicatePolicy => Fixture + "filter_username {\n}\n",
            InvalidSignature.CrLf => Fixture.Replace("\n", "\r\n"),
            _ => throw new ArgumentOutOfRangeException(nameof(signature))
        };
        WithFixture(invalid, path =>
        {
            var before = File.ReadAllBytes(path);
            var result = RunHelper(path);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("لم يُعدّل الأصل", result.Error);
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        });
    }

    [Fact]
    public void Dockerfile_RunsHelperAfterSqlAndBeforeExpose()
    {
        // عقد مصدر فقط؛ لا يثبت نجاح بناء الصورة.
        var dockerfile = File.ReadAllText(RepoPath("radius", "Dockerfile")).ReplaceLineEndings("\n");
        const string copy = "COPY patch-username-policy.sh /usr/local/bin/shamstc-patch-username-policy.sh";
        const string run = "RUN sh /usr/local/bin/shamstc-patch-username-policy.sh /etc/freeradius/policy.d/filter\n";
        Assert.Contains(copy, dockerfile);
        Assert.Contains(run, dockerfile);
        var sql = dockerfile.LastIndexOf("SQL-Removed", StringComparison.Ordinal);
        var copyIndex = dockerfile.IndexOf(copy, StringComparison.Ordinal);
        var runIndex = dockerfile.IndexOf(run, StringComparison.Ordinal);
        Assert.True(sql >= 0 && sql < copyIndex && copyIndex < runIndex);
        Assert.True(runIndex < dockerfile.IndexOf("EXPOSE ", StringComparison.Ordinal));
    }

    [Fact]
    public void Helper_KnowsTheStockTextOfBothRules()
    {
        // العقدُ أن يبقى نصُّ الأصلِ الذي تبحثُ فيهِ السياسةُ هو ما في الحزمةِ.
        var helper = File.ReadAllText(RepoPath("radius", "patch-username-policy.sh")).ReplaceLineEndings("\n");
        Assert.Contains(RealmOldCondition.Replace("\\", "\\\\"), helper);
        Assert.Contains(RealmOldBody, helper);
        Assert.Contains(SpaceOldCondition, helper);
        Assert.Contains(SpaceOldBody, helper);
        Assert.Contains(RealmNewCondition, helper);
        Assert.Contains(RealmNewBody, helper);
        Assert.Contains(SpaceNewCondition, helper);
        Assert.Contains(SpaceNewBody, helper);
    }

    private static void WithFixture(string contents, Action<string> assertion)
    {
        var directory = Path.Combine(Path.GetTempPath(), "shamstc-radius-policy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "filter with spaces");
            File.WriteAllText(path, contents);
            assertion(path);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int ExitCode, string Error) RunHelper(string filter)
    {
        var start = new ProcessStartInfo
        {
            FileName = ShellPath(),
            UseShellExecute = false,
            RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(RepoPath("radius", "patch-username-policy.sh").Replace('\\', '/'));
        start.ArgumentList.Add(filter.Replace('\\', '/'));
        using var process = Process.Start(start);
        Assert.NotNull(process);
        var error = process.StandardError.ReadToEndAsync();
        var exited = process.WaitForExit(15000);
        if (!exited) process.Kill(entireProcessTree: true);
        Assert.True(exited, "تجاوز تنفيذ المساعد مهلة الاختبار.");
        return (process.ExitCode, error.GetAwaiter().GetResult());
    }

    private static string ShellPath()
    {
        if (!OperatingSystem.IsWindows()) return "/bin/sh";
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "sh.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "bin", "sh.exe")
        };
        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("اختبارات المساعد تحتاج Git Bash على ويندوز.");
    }

    private static string RepoPath(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"لم يُعثر على {Path.Combine(parts)}");
    }
}
