using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// النسخُ المشفّرةُ تُفتَحُ لتُتحقَّقَ قبلَ أن تُقبَل، والاستعادةُ ترفعُ دفقاً إلى القرصِ
/// قبلَ أن يمرَّ إلى mysql. كلُّ أولئك وسائطُ نصٍّ صريحٍ فيه كلماتُ سرِّ المشتركين كلُّها،
/// فكانت تُكتبُ في مجلدِ الأرشيفِ باسمٍ لا تلتقطُهُ كنسةٌ ولا تُظهرُهُ القائمة، أو تبقى بعدَ
/// فشلٍ لا يُعادُ النظرُ فيه، أو تدعُ ملفّاً فارغاً في /tmp عندَ كلِّ نداء. العقدُ هنا أن
/// وسيطَ النسخِ كلَّه في مجلدٍ واحدٍ خاصٍّ يُمسحُ ما أقدمَ على ستِّ ساعات.
/// </summary>
public sealed class BackupTempResidueTests
{
    [Fact]
    public void VerifyEndpoint_KeepsThePlaintextProbeOutOfTheArchiveDirectory()
    {
        var controller = StripComments(File.ReadAllText(RepoFile("Controllers", "BackupController.cs")));
        var body = MethodBody(controller, "verify/{fileName}", "Verify");

        // المفتَّحُ للتحقّقِ نسخةٌ مكشوفةٌ كلُّها؛ مكانُها الوسيطُ الخاصُّ لا جوارَ الأرشيف.
        Assert.Contains("BackupTempFiles.Create", body, StringComparison.Ordinal);
        Assert.DoesNotContain(".verify_", controller, StringComparison.Ordinal);
        Assert.DoesNotContain("Path.GetDirectoryName(filePath)", body, StringComparison.Ordinal);
    }

    [Fact]
    public void NightlyVerify_KeepsItsProbeOutOfTheArchiveDirectory()
    {
        var encrypted = StripComments(File.ReadAllText(RepoFile("Services", "EncryptedBackupService.cs")));

        // هذا هو المسارُ الليليُّ: تحقُّقٌ كلَّ يومٍ في مجلدِ الأرشيفِ نفسِه كانَ يُخليه
        // بالقوّةِ عندَ أوّلِ إعادةِ تشغيلٍ في منتصفِه.
        Assert.Contains("BackupTempFiles.Create", encrypted, StringComparison.Ordinal);
        Assert.DoesNotContain(".verify_", encrypted, StringComparison.Ordinal);
    }

    [Fact]
    public void Pipeline_SweepsResidueLeftByAKilledRun()
    {
        var encrypted = StripComments(File.ReadAllText(RepoFile("Services", "EncryptedBackupService.cs")));

        // بدونِ كنسٍ عندَ الرأسِ يبقى أثرُ الليلةِ السابقةِ إلى أن يُمسحَ الوسيطُ يدويّاً.
        Assert.Contains("BackupTempFiles.SweepStale()", encrypted, StringComparison.Ordinal);
    }

    [Fact]
    public void RestoreEndpoint_DeletesTheUploadEvenWhenRestoreThrows()
    {
        var controller = StripComments(File.ReadAllText(RepoFile("Controllers", "BackupController.cs")));
        var body = MethodBody(controller, "restore", "RestoreBackup");

        // الاستعادةُ الفاشلةُ هي الغالبُ مع دفقٍ تالف، فالحذفُ في finally لا بعدَ النجاح.
        Assert.Contains("finally", body, StringComparison.Ordinal);
        Assert.Contains("BackupTempFiles.Create", body, StringComparison.Ordinal);
        Assert.Contains("System.IO.File.Delete(tempPath)", body, StringComparison.Ordinal);
        Assert.True(body.LastIndexOf("System.IO.File.Delete(tempPath)", StringComparison.Ordinal)
                    > body.LastIndexOf("finally", StringComparison.Ordinal),
            "الحذفُ ليسَ داخلَ finally، فمسارُ الفشلِ يُبقي الدفقَ المرفوعَ على القرصِ أبداً.");
    }

    [Fact]
    public void NoSiteCallsGetTempFileNameAndThenRenamesIt()
    {
        // Path.GetTempFileName ينشئ tmpXXXX.tmp حقّاً؛ إضافةُ امتدادٍ أو تغييرُه يجعلُ
        // العملَ على اسمٍ آخرَ ويتركُ ذلكَ الملفَّ الفارغَ بلا حاذفٍ عندَ كلِّ نسخة.
        foreach (var file in new[] { RepoFile("Controllers", "BackupController.cs"), RepoFile("Services", "BackupService.cs"), RepoFile("Services", "BackupCrypto.cs"), RepoFile("Services", "PosImportService.cs") })
            Assert.DoesNotContain("Path.GetTempFileName", StripComments(File.ReadAllText(file)), StringComparison.Ordinal);
    }

    [Fact]
    public void TempDirectory_IsAPrivateFolderUnderSystemTemp()
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var directory = Path.GetFullPath(BackupTempFiles.Directory);

        Assert.NotEqual(root, directory);
        Assert.StartsWith(root + Path.DirectorySeparatorChar, directory, StringComparison.Ordinal);
        Assert.Equal("shamstc-backup", Path.GetFileName(directory), StringComparer.Ordinal);
    }

    [Fact]
    public void Create_GivesUniqueFilesInOneFolder_AndSweepTakesOnlyStaleOnes()
    {
        var first = BackupTempFiles.Create("probe", ".sql");
        var second = BackupTempFiles.Create("probe", ".sql");
        Assert.NotEqual(first, second);
        Assert.Equal(Path.GetFullPath(BackupTempFiles.Directory), Path.GetFullPath(Path.GetDirectoryName(first)!));
        Assert.True(File.Exists(first), "Createُ لا يتركُ ملفّاً، فلا يكتبُ فيه مشغّلُ التشفيرِ شيئاً.");

        var fresh = second;
        var stale = Path.Combine(BackupTempFiles.Directory, $"stale_{Guid.NewGuid():N}.sql");
        File.WriteAllText(stale, "أثرٌ من تشغيلٍ ميت");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.Subtract(BackupTempFiles.StaleAfter + TimeSpan.FromHours(1)));

        BackupTempFiles.SweepStale();

        Assert.False(File.Exists(stale), "البقايا الأقدمُ من المهلةِ بقيت بعدَ الكنسِ فتتراكمُ مع كلِّ إعادةِ إقلاع.");
        Assert.True(File.Exists(fresh), "الكنسُ مسحَ ملفّاً حيّاً — الطلبُ الجاريِ يفقدُ وسِطَه.");

        foreach (var path in new[] { first, fresh })
            try { if (File.Exists(path)) File.Delete(path); } catch { /* ملفٌ مؤقت */ }
    }

    [Fact]
    public void PosImport_StagesTheUploadedDatabaseInThePrivateFolder()
    {
        var pos = StripComments(File.ReadAllText(RepoFile("Services", "PosImportService.cs")));

        // قاعدةُ ShamTechPOS المرفوعةُ تحملُ الأسعارَ والعملاءَ كلَّهم: كانَ نسخُها إلى
        // /tmp العامّةِ باسمٍ لا تعرفُهُ كنسةٌ يجعلُ قتلَ الاستيرادِ في منتصفِهِ يُخليه
        // للقارئِ العابرِ إلى أن يُمسحَ الوسيطُ يدويّاً.
        Assert.Contains("BackupTempFiles.Create(\"pos\"", pos, StringComparison.Ordinal);
        Assert.Contains("BackupTempFiles.SweepStale()", pos, StringComparison.Ordinal);
        Assert.DoesNotContain("Path.GetTempPath", pos, StringComparison.Ordinal);
        Assert.DoesNotContain("FileMode.CreateNew", pos, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_HandsBackAnEmptyFileSoWritersMustNotAskForCreateNew()
    {
        var path = BackupTempFiles.Create("writer", ".db");
        Assert.True(File.Exists(path), "الوسيطُ لا يوجدُ على القرصِ — فلا يكتبُ فيه أحدٌ.");
        Assert.Equal(0, new FileInfo(path).Length);

        // الفخُّ الذي لا يراهُ إلا من جرّبَ المسارَ كلَّهُ: الملفُّ أُنشِئَ عندَ النداءِ،
        // فFileMode.CreateNew فوقَهُ استثناءٌ في أوّلِ استيرادٍ حيٍّ لا في بناءِ الاختبارِ.
        Assert.Throws<IOException>(() =>
        {
            using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        });

        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            fs.Write("SQLite format 3"u8);
        Assert.StartsWith("SQLite format 3", File.ReadAllText(path), StringComparison.Ordinal);

        File.Delete(path);
    }

    [Fact]
    public async Task PosImport_UploadReachesTheStagingFolder_AndVanishesWithTheRequest()
    {
        // لا قاعدةَ هنا ولا جدولَ: الدفنَ يُرفَضُ عندَ فحصِ الترويسةِ قبلَ أيِّ لمسٍ
        // للاستيرادِ نفسِه، فالدلالةُ على الرسالةِ لا على الأصفارِ — «ليس SQLiteً» تثبتُ
        // أنَّ الكتابةَ على الوسيطِ نجحت، و«تعذّرَ حفظُ الملفِ المؤقتِ» تثبتُ أنَّ FileModeَ
        // خانَ العقدَ وأنَّ مستخدماً حقيقيّاً ضاعَ استيرادُهُ في متجرٍ لا في اختبارٍ.
        var service = new PosImportService(null!, null!, null!, null!);
        var upload = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("ليس قاعدةَ SQLite"));

        var result = await service.ImportAsync(upload, "local_pos.db", apply: false, updateMatched: false);

        Assert.False(result.Ok);
        Assert.Contains("SQLite", result.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(BackupTempFiles.Directory, "pos_*"));
    }

    private static string MethodBody(string source, string attributeName, string methodName)
    {
        var start = source.IndexOf($"[HttpPost(\"{attributeName}\")]", StringComparison.Ordinal);
        Assert.True(start >= 0, $"لا نقطةَ {attributeName} في المتحكّم — اختُبرَ العقدُ على ملفٍ لم يعد فيه.");
        var signature = source.IndexOf($"{methodName}(", start, StringComparison.Ordinal);
        Assert.True(signature >= 0, $"الدالةُ {methodName} مفقودةٌ بعد {attributeName}.");

        var open = source.IndexOf('{', signature);
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source.Substring(open, i - open + 1);
        }
        throw new InvalidOperationException("جسمُ الدالةِ غيرُ مغلقٍ في المصدر — لا يُقرأ عقدٌ من ملفٍ مبتور.");
    }

    // بلوكٌ بنقطٍ يلدعُ الأسطرَ ثمَّ سطرٌ يتوقفُ عندَ نهايتِه: الجمعُ في نمطٍ واحدٍ
    // يجعلُ `$` نهايةَ الملفِ كلِّه، فيُمحى المصدرُ كلُّه ويبدو العقدُ صحيحاً بالباطل.
    // «/*.nft» داخلَ نصٍّ مقصوصٍ ليست بدايةَ تعليقٍ: بلا شرطِ السابقِ تُقرأُ الحواجزُ
    // خضراءَ على محارفَ لا على شيفرةٍ.
    private static string StripComments(string source) => System.Text.RegularExpressions.Regex.Replace(
        System.Text.RegularExpressions.Regex.Replace(source, @"(?<![\w/])/\*.*?\*/", string.Empty,
            System.Text.RegularExpressions.RegexOptions.Singleline),
        @"^\s*//.*$", string.Empty, System.Text.RegularExpressions.RegexOptions.Multiline);

    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        Assert.True(File.Exists(candidate), $"ملفٌّ مفقود: {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبار.");
        return directory.FullName;
    }
}
