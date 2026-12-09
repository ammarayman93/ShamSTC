using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Services;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// زرُّ «نزّل نسخةً الآن» كان يكتب نسخةٍ كاملةً في مجلد النسخ نفسها بلا تشفيرٍ ولا
/// حذف، فتبقى كلماتُ سرِّ المشتركين نصّاً صريحاً على القرص رغم BACKUP_ENCRYPT. هذه
/// الإثباتاتُ تراقبُ العقدَ لا الاسم: أن يُولَّد الملفُ خارجَ مجلد النسخ وأن يُمسح
/// بأوّل إغلاق، فمسارُ الحفظِ الحقيقيِّ الوحيد هو «run» المشفَّر المتحقَّق منه.
/// </summary>
public sealed class BackupPlainLeakTests
{
    private static string ControllerSource() =>
        StripComments(File.ReadAllText(RepoFile("Controllers", "BackupController.cs")));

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

    [Fact]
    public void DownloadEndpoint_WritesOutsideTheArchiveDirectory()
    {
        var body = MethodBody(ControllerSource(), "create", "CreateBackup");

        // ملفٌ في مجلد النسخ = ملفٌ يبقى. الوجهةُ يجب أن تكون مجلداً مؤقتاً لا BackupDirectory.
        Assert.Contains("CreateBackupAsync(", body, StringComparison.Ordinal);
        var argument = Regex.Match(body, @"CreateBackupAsync\((?<arg>[^)]*)\)");
        Assert.True(argument.Success, "نداءُ CreateBackupAsync بلا وسيطٍ يكتب في مجلد النسخ نفسه.");
        Assert.NotEqual("", argument.Groups["arg"].Value.Trim());
        Assert.DoesNotContain("_backupService.BackupDirectory", body, StringComparison.Ordinal);
        // الوجهةُ وسيطٌ خاصٌّ لا مجلدُ الأرشفة، وإلا دخلت النسخةُ في قائمة النسخ وبقيت.
        Assert.Contains("BackupTempFiles.Directory", body, StringComparison.Ordinal);
    }

    [Fact]
    public void DownloadEndpoint_DeletesTheDumpWhenTheStreamCloses()
    {
        var body = MethodBody(ControllerSource(), "create", "CreateBackup");

        // بلا DeleteOnClose يبقى الأثرُ حتى بعد تنزيلٍ ناجح — وهو ما وُجد على الإنتاج.
        Assert.Contains("FileOptions.DeleteOnClose", body, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkerPath_StillOwnsTheRetainedCopy()
    {
        var encrypted = StripComments(File.ReadAllText(RepoFile("Services", "EncryptedBackupService.cs")));

        // التراجعُ عن هذا يعني نسخةً بلا تشفيرٍ تُضاف إلى السجلّ: مسارُ الحفظِ يعملُ وحده.
        Assert.Contains("CreateBackupAsync()", encrypted, StringComparison.Ordinal);
        Assert.Contains("EncryptFileAsync", encrypted, StringComparison.Ordinal);
    }

    [MySqlFact]
    public async Task DumpDirectoryArgument_RoutesTheFileAwayFromTheArchive()
    {
        var server = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")!;
        var database = $"shamstc_dump_{Guid.NewGuid():N}";
        var archive = Path.Combine(Path.GetTempPath(), $"shamstc_archive_{Guid.NewGuid():N}");
        var download = Path.Combine(Path.GetTempPath(), $"shamstc_download_{Guid.NewGuid():N}");
        Directory.CreateDirectory(archive);

        try
        {
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection, $"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = database }.ToString();
            await using (var connection = new MySqlConnection(connectionString))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection, "CREATE TABLE probe (id INT PRIMARY KEY, note VARCHAR(32))");
            }

            // الوسيطُ الجديدُ هو كلُّ الإصلاح: مجلدُ الأرشفةِ باقٍ للمبرمجِ وحده،
            // فلو تُركَ اسمٌ بلا وجهٍ لعادت النسخةُ المكشوفةُ إلى مكانها القديم.
            var service = new BackupService(
                new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(server) { Database = database }.ToString(),
                archive);
            var path = await service.CreateBackupAsync(download);

            Assert.Equal(Path.GetFullPath(download), Path.GetFullPath(Path.GetDirectoryName(path)!));
            Assert.StartsWith("backup_", Path.GetFileName(path), StringComparison.Ordinal);
            Assert.True(new FileInfo(path).Length > 0, "ملفُ النسخةِ المؤقتةِ فارغٌ — الوسيطُ لم يصلْ إلى mysqldump.");
            Assert.Empty(Directory.GetFiles(archive));
        }
        finally
        {
            try
            {
                var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
                await using var connection = new MySqlConnection(admin.ToString());
                await connection.OpenAsync();
                await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{database}`");
            }
            catch { /* قاعدةٌ رمية */ }

            foreach (var directory in new[] { archive, download })
            {
                try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
                catch { /* مجلدٌ مؤقت */ }
            }
        }
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL dump-routing test.";
        }
    }

    // التلميعُ خطوتان: بلوكٌ بنقطٍ تلدعُ الأسطر، وسطرٌ يتوقفُ عند نهايته. الجمعُ
    // بينهما في نمطٍ واحدٍ يجعلُ `$` نهايةَ الملفِ كلِّه، فيُبتلعُ المصدرُ كلُّه.
    // «/*.nft» داخلَ نصٍّ مقصوصٍ ليست بدايةَ تعليقٍ: بلا شرطِ السابقِ تُقرأُ الحواجزُ
    // خضراءَ على محارفَ لا على شيفرةٍ.
    private static string StripComments(string source) => Regex.Replace(
        Regex.Replace(source, @"(?<![\w/])/\*.*?\*/", string.Empty, RegexOptions.Singleline),
        @"^\s*//.*$", string.Empty, RegexOptions.Multiline);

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
        Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانب الاختبار.");
        return directory.FullName;
    }
}
