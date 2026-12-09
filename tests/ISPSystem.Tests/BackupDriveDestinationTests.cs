using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// وجهةُ النسخِ الخارجيةِ كانت تُقرأُ من متغيّرِ بيئةٍ عندَ الإقلاعِ وحدَه: من أرادَ تبديلَ
/// المجلدِ في Drive فتَحَ طرفيّاً على السيرفرِ وعبثَ في ملفٍ، ومن أخطأَ في اسمِ الاتصالِ لم
/// يعلمْ إلا بعدَ ليلةٍ لم تُرفعْ فيها نسخة. الآنَ تُكتبُ الوجهةُ في تبويبِ النسخِ الاحتياطيِّ
/// نفسِه — والحاجزُ هنا يحرسُ الشرطَ الذي يجعلُ ذلك آمناً: اللوحةُ إن تُرِكَتْ فارغةً فلا رأيَ
/// لها، ومتى كُتِبَت سبقَتِ البيئةَ هي ومفتاحَها. الخطأُ في هذا الترتيبِ لا يُعطّلُ ميزةً،
/// بل يُطفئُ رفعاً حيّاً في سيرفرٍ ضبطَ صاحبُه الدفعَ من الملفِ ولم يفتحِ اللوحةَ يوماً —
/// فيضيعُ النسخُ الخارجيُّ كلُّه في صمتٍ أخضر.
/// </summary>
public sealed class BackupDriveDestinationTests
{
    // ============================ قاعدةُ التفضيلِ ============================

    [Fact]
    public void PanelDestination_WinsOverTheEnvironment_WhenWritten()
    {
        var drive = EncryptedBackupService.DecideDrive(
            panelRemote: "drive:ShamSTC Live", panelEnabled: true,
            envEnabled: true, envRemote: "offsite:old-folder",
            encryptionEnabled: true, tool: "rclone", toolFound: true, keepCount: 30);

        Assert.Equal("drive:ShamSTC Live", drive.Remote);
        Assert.Equal("panel", drive.Source);
        Assert.True(drive.Requested);
        Assert.True(drive.CanPush);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void BlankPanel_LeavesTheEnvironmentInCharge(string? panelRemote)
    {
        // هذا هو سيرفرُ اليوم: الدفعُ مضبوطٌ من ملفِ البيئةِ ولم يفتحْ أحدٌ اللوحةَ بعد.
        // لو حكمَ الافتراضيُّ في الكتالوجِ لانطفأَ الرفعُ الحيُّ بمجرّدِ النشرِ وقبلَ أن
        // يكتبَ المديرُ حرفاً — وهو أسوأُ انحدارٍ ممكنٍ في ميزةٍ «إضافية».
        var drive = EncryptedBackupService.DecideDrive(
            panelRemote, panelEnabled: false,
            envEnabled: true, envRemote: "offsite:shamstc",
            encryptionEnabled: true, tool: "rclone", toolFound: true, keepCount: 30);

        Assert.Equal("offsite:shamstc", drive.Remote);
        Assert.Equal("env", drive.Source);
        Assert.True(drive.Requested);
        Assert.True(drive.CanPush);
    }

    [Fact]
    public void PanelSwitch_StopsThePush_WithoutDeletingTheDestination()
    {
        var drive = EncryptedBackupService.DecideDrive(
            "drive:shamstc-backups", panelEnabled: false,
            envEnabled: true, envRemote: "offsite:ignored",
            encryptionEnabled: true, tool: "rclone", toolFound: true, keepCount: 30);

        // إيقافٌ لا حذفٌ: الوجهةُ باقيةٌ كما كُتِبَت والقرارُ وحدَهُ انقلب، فلا يحتاجُ
        // الاستئنافُ توثيقاً جديداً ولا إعادةَ كتابةِ مسار.
        Assert.Equal("drive:shamstc-backups", drive.Remote);
        Assert.False(drive.Requested);
        Assert.False(drive.CanPush);
    }

    [Fact]
    public void PanelDestination_WithEncryptionOff_IsRequestedButCannotPush()
    {
        var drive = EncryptedBackupService.DecideDrive(
            "drive:shamstc-backups", panelEnabled: true,
            envEnabled: false, envRemote: "",
            encryptionEnabled: false, tool: "rclone", toolFound: true, keepCount: 30);

        Assert.True(drive.Requested);
        Assert.False(drive.CanPush);
    }

    [Fact]
    public void Destination_IsTrimmedOfTrailingSlash_AndToolAndRetentionHaveDefaults()
    {
        var drive = EncryptedBackupService.DecideDrive(
            "drive:shamstc/", panelEnabled: true,
            envEnabled: false, envRemote: "",
            encryptionEnabled: true, tool: "  ", toolFound: false, keepCount: 0);

        // شرطةٌ زائدةٌ في آخرِ الوجهةِ تصنعُ «//اسم.sql» فيرى rclone مساراً لا ملفّاً.
        Assert.Equal("drive:shamstc", drive.Remote);
        Assert.Equal("rclone", drive.Tool);
        Assert.False(drive.ToolFound);
        Assert.Equal(30, drive.KeepCount);
    }

    [Fact]
    public async Task PipelineWithoutTheDatabase_StillFollowsTheEnvironment()
    {
        // اختبارٌ — أو تشغيلٌ بلا قاعدةِ إعداداتٍ — يبني الخطَّ على ملفِ إعداداتٍ وحدَه:
        // متى غابَتِ اللوحةُ تُطاعُ البيئةُ مباشرةً، فلا يكونَ وجودُ الشاشةِ كسراً لسلوكٍ قديم.
        var dir = Path.Combine(Path.GetTempPath(), $"shamstc_drive_env_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Backup:Encryption:Enabled"] = "true",
                ["Backup:Offsite:Enabled"] = "true",
                ["Backup:Offsite:Remote"] = "offsite:nightly",
            }).Build();

            var pipeline = new EncryptedBackupService(
                new BackupService("Server=localhost;Database=absent;Uid=root;", dir),
                configuration, NullLogger<EncryptedBackupService>.Instance);

            var drive = await pipeline.ResolveDriveAsync();

            Assert.Equal("offsite:nightly", drive.Remote);
            Assert.Equal("env", drive.Source);
            Assert.True(drive.CanPush);
            Assert.Equal("waiting", pipeline.StateFor(drive));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* مجلدٌ مؤقت */ }
        }
    }

    // ============================ الصيغةُ المقبولةُ ============================

    [Theory]
    [InlineData("", true)]                                  // فارغةٌ = لا رأيَ للوحة، فالحكمُ للبيئة
    [InlineData("drive:shamstc-backups", true)]
    [InlineData("gdrive:Backups/ShamSTC", true)]
    [InlineData("drive:نسخ احتياطية", true)]
    [InlineData("drive:2026/live", true)]
    [InlineData("shamstc-backups", false)]                  // بلا اسمِ اتصالٍ لا يعرفُ rclone إلى أينَ يذهب
    [InlineData("drive:", false)]
    [InlineData(":shamstc-backups", false)]
    [InlineData("/var/backups", false)]                     // مسارٌ مطلقٌ على القرصِ ليسَ وجهة
    [InlineData("drive:/abs/inside/root", false)]
    [InlineData("drive:../../etc", false)]
    [InlineData("drive:a/../b", false)]
    [InlineData("drive name:x", false)]
    [InlineData("drive:a$(whoami)", false)]
    [InlineData("drive:a;rm -rf /", false)]
    [InlineData("drive:a`b", false)]
    [InlineData("drive:a|b", false)]
    [InlineData("drive:\"quoted\"", false)]
    public void Destination_IsValidated_TheMomentItIsSaved(string raw, bool accepted)
    {
        var descriptor = SettingsCatalog.Find(EncryptedBackupService.DriveRemoteKey);
        Assert.NotNull(descriptor);

        var ok = SettingsCatalog.TryClean(descriptor!, raw, out var value, out var error);

        Assert.Equal(accepted, ok);
        if (accepted)
            Assert.Equal(raw.Trim(), value);
        else
            Assert.False(string.IsNullOrWhiteSpace(error),
                "رُفِضَتِ الوجهةُ بصمتٍ — والسببُ يجبُ أن يُقرأَ في الشاشةِ لا أن يختفي في الردّ.");
    }

    [Fact]
    public void DriveKeys_AreInTheCatalog_NotInAGroupTab()
    {
        // مفتاحٌ خارجَ الكتالوجِ يُحفظُ في الجدولِ ولا يقرأهُ سطرٌ؛ ومحرّرٌ ثانٍ لنفسِ
        // الوجهةِ في تبويبِ المجموعاتِ بدايةُ «أيّهما صدقٌ؟» — فهي هنا ولا تظهرُ هناك.
        foreach (var key in new[] { EncryptedBackupService.DriveRemoteKey, EncryptedBackupService.DriveEnabledKey })
        {
            var d = SettingsCatalog.Find(key);
            Assert.NotNull(d);
            Assert.Equal("backup", d!.Group);
            Assert.False(string.IsNullOrWhiteSpace(d.UsedBy), $"{key}: لا سطرَ في الخلفيةِ يقرأُهُ.");
            Assert.Contains("EncryptedBackupService", d.UsedBy, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(SettingsCatalog.Groups, g => string.Equals(g.Key, "backup", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(SettingsCatalog.InGroup("backup"),
            d => SettingsCatalog.Groups.Any(g => string.Equals(g.Key, d.Group, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void OffsiteConfig_IsReadInOnePlaceOnly()
    {
        // إن قرأَ سطرٌ آخرُ البيئةَ مباشرةً تخطّى اللوحةَ: نسخةٌ تُدفَعُ إلى وجهتينِ في
        // ليلةٍ واحدة، أو إلى الوجهةِ القديمةِ بعدَ أن كتبَ المديرُ الجديدةَ بثلاثِ دقائق.
        var source = StripComments(File.ReadAllText(RepoFile("Services", "EncryptedBackupService.cs")));

        Assert.Equal(1, CountOf(source, "\"Backup:Offsite:Remote\""));
        Assert.Equal(1, CountOf(source, "\"Backup:Offsite:Enabled\""));
        Assert.Contains("await ResolveDriveAsync()", source, StringComparison.Ordinal);
        Assert.DoesNotContain("public bool OffsiteEnabled", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Controller_ExposesTheDestinationAndItsLiveTest()
    {
        // الشاشةُ تقرأُ من نقطةٍ واحدةٍ وتختبرُ بأخرى؛ والفعلُ الخارجيُّ بلا هاتينِ يعني
        // وجهةً تُكتَبُ في البيئةِ وحدَها — وهو بالضبطِ ما شكا منه صاحبُ النظامِ يومَ طلبَ الميزة.
        var controller = StripComments(File.ReadAllText(RepoFile("Controllers", "BackupController.cs")));

        foreach (var route in new[] { "[HttpGet(\"drive\")]", "[HttpPost(\"drive/test\")]" })
            Assert.Contains(route, controller, StringComparison.Ordinal);

        Assert.Contains("ResolveDriveAsync()", controller, StringComparison.Ordinal);
        Assert.Contains("TestDriveAsync()", controller, StringComparison.Ordinal);
    }

    private static int CountOf(string haystack, string needle)
    {
        var count = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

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
        return directory!.FullName;
    }
}
