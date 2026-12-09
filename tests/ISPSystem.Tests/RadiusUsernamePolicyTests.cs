using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace ISPSystem.Tests;

// اختبارات ملفات اصطناعية عبر الصدفة، وليست اختبارات بروتوكول أو خادم حي.
public class RadiusUsernamePolicyTests
{
    private const string OldCondition = @"if ((&User-Name =~ /@/) && (&User-Name !~ /@(.+)\.(.+)$/))  {";
    private const string NewCondition = "if (&User-Name =~ /@$/) {";
    private const string OldMessage = "&Module-Failure-Message += 'Rejected: Realm does not have at least one dot separator'";
    private const string NewMessage = "&Module-Failure-Message += 'مرفوض: لاحقة النطاق فارغة'";
    private const string RealmBranch = "        " + OldCondition + "\n"
        + "            update request {\n"
        + "                " + OldMessage + "\n"
        + "            }\n"
        + "            reject\n"
        + "        }\n";

    private static string Fixture => "filter_username {\n    if (&User-Name) {\n"
        + Guard(@"/ /", "مسافات")
        + Guard(@"/@.*@/", "فواصل نطاق متعددة")
        + Guard(@"/\.\./", "نقطتان متتاليتان")
        + Guard(@"/^\./", "نقطة في البداية")
        + RealmBranch
        + Guard(@"/\.$/", "نقطة في النهاية")
        + Guard(@"/@\./", "نقطة في بداية النطاق")
        + "    }\n}\n\nfilter_other {\n    noop\n}\n";

    private static string Guard(string pattern, string reason) =>
        "        if (&User-Name =~ " + pattern + ") {\n"
        + "            update request {\n"
        + "                &Module-Failure-Message += 'مرفوض: " + reason + "'\n"
        + "            }\n            reject\n        }\n";

    [Fact]
    public void Helper_ChangesOnlyTheRealmConditionAndItsMessage()
    {
        WithFixture(Fixture, path =>
        {
            var result = RunHelper(path);
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal(Fixture.Replace(OldCondition, NewCondition).Replace(OldMessage, NewMessage),
                File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Helper_CorrectedPolicyIsAnUnchangedSuccess(bool finalNewline)
    {
        var patched = Fixture.Replace(OldCondition, NewCondition).Replace(OldMessage, NewMessage);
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
        ConditionOnlyPatched, MessageOnlyPatched, MessageOutsideBranch,
        WrongUpdateList, MissingReject, WrongPolicy, CorrectedWithoutReject,
        DuplicateCorrectedBranch, DifferentSpacing, CorrectedWrongMessage,
        DuplicatePolicy, CrLf
    }

    [Theory]
    [InlineData(InvalidSignature.MissingCondition)]
    [InlineData(InvalidSignature.MissingMessage)]
    [InlineData(InvalidSignature.DuplicateBranch)]
    [InlineData(InvalidSignature.DuplicateMessage)]
    [InlineData(InvalidSignature.ConditionOnlyPatched)]
    [InlineData(InvalidSignature.MessageOnlyPatched)]
    [InlineData(InvalidSignature.MessageOutsideBranch)]
    [InlineData(InvalidSignature.WrongUpdateList)]
    [InlineData(InvalidSignature.MissingReject)]
    [InlineData(InvalidSignature.WrongPolicy)]
    [InlineData(InvalidSignature.CorrectedWithoutReject)]
    [InlineData(InvalidSignature.DuplicateCorrectedBranch)]
    [InlineData(InvalidSignature.DifferentSpacing)]
    [InlineData(InvalidSignature.CorrectedWrongMessage)]
    [InlineData(InvalidSignature.DuplicatePolicy)]
    [InlineData(InvalidSignature.CrLf)]
    public void Helper_UnexpectedSignatureFailsWithoutChangingOriginal(InvalidSignature signature)
    {
        var patchedBranch = RealmBranch.Replace(OldCondition, NewCondition).Replace(OldMessage, NewMessage);
        var invalid = signature switch
        {
            InvalidSignature.MissingCondition => Fixture.Replace(OldCondition, "if (&User-Name) {"),
            InvalidSignature.MissingMessage => Fixture.Replace(OldMessage, "&Module-Failure-Message += 'مرفوض'"),
            InvalidSignature.DuplicateBranch => Fixture.Replace(RealmBranch, RealmBranch + RealmBranch),
            InvalidSignature.DuplicateMessage => Fixture.Replace(OldMessage, OldMessage + "\n                " + OldMessage),
            InvalidSignature.ConditionOnlyPatched => Fixture.Replace(OldCondition, NewCondition),
            InvalidSignature.MessageOnlyPatched => Fixture.Replace(OldMessage, NewMessage),
            InvalidSignature.MessageOutsideBranch => Fixture.Replace(OldMessage, "&Module-Failure-Message += 'مرفوض'")
                .Replace("    noop", "    update request {\n        " + OldMessage + "\n    }"),
            InvalidSignature.WrongUpdateList => Fixture.Replace(RealmBranch, RealmBranch.Replace("update request", "update reply")),
            InvalidSignature.MissingReject => Fixture.Replace(RealmBranch, RealmBranch.Replace("reject", "noop")),
            InvalidSignature.WrongPolicy => Fixture.Replace("filter_username {", "filter_other_username {"),
            InvalidSignature.CorrectedWithoutReject => Fixture.Replace(RealmBranch, patchedBranch.Replace("reject", "noop")),
            InvalidSignature.DuplicateCorrectedBranch => Fixture.Replace(RealmBranch, patchedBranch + patchedBranch),
            InvalidSignature.DifferentSpacing => Fixture.Replace(OldCondition, OldCondition.Replace("  {", " {")),
            InvalidSignature.CorrectedWrongMessage => Fixture.Replace(OldCondition, NewCondition)
                .Replace(OldMessage, "&Module-Failure-Message += 'مرفوض'"),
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
