using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// نسخةٌ لا تخرج إلى الوجهةِ ليست نسخةً احتياطيةً بل ملفاً في نفس الصندوق. هذه الإثباتات
/// لا تدّعي أن rclone يعمل — ذاك يحتاج حسابَ صاحبِ النظام ومتصفّحَه — بل تثبت أن لا كذب:
/// من طلب الدفعَ الخارجي ولم يخرج منه شيءٌ يقرأ Degraded باسمه وسببه، لا أخضرَ يسكت.
/// </summary>
public class BackupOffsiteHealthTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"shamstc_offsite_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch { /* مجلدٌ مؤقت */ }
    }

    [Fact]
    public async Task OffsiteRequestedWhileEncryptionOff_IsNamedNotGuessed()
    {
        var pipeline = Arrange("offsite-encrypted-off", encryption: false, offsite: true, out _);
        var drive = await pipeline.ResolveDriveAsync();

        // البابُ مطفأٌ والطلبُ مرفوع: لا تخرج نسخةٌ أبداً، والسكوتُ هنا هو الضياعُ نفسه.
        Assert.Equal("blocked-no-encryption", pipeline.StateFor(drive));
        Assert.False(drive.CanPush);
        Assert.True(drive.Requested);
    }

    [Fact]
    public async Task OffsiteArmedButNothingRanYet_IsWaitingNotPushing()
    {
        var pipeline = Arrange("offsite-waiting", encryption: true, offsite: true, out _);
        var drive = await pipeline.ResolveDriveAsync();

        // لم يعمل الخطُّ في هذه الجلسة: «في Drive نسخةٌ اليوم» كذبٌ لم يُثبَت بعد.
        Assert.Equal("waiting", pipeline.StateFor(drive));
        Assert.True(drive.CanPush);
    }

    [Fact]
    public async Task OffsiteNeverRequested_IsOffAndStaysQuiet()
    {
        var pipeline = Arrange("offsite-none", encryption: true, offsite: false, out _);

        // من لا يرفع نسخه إلى الخارج لا يُقلَق: لا Degraded ولا Unhealthy بلا طلب.
        Assert.Equal("off", await pipeline.GetOffsiteStateAsync());
    }

    [Fact]
    public async Task Health_ReportsDegradedWhenTheRequestedPushCannotHappen()
    {
        foreach (var (encryption, offsite, expected) in new[]
        {
            (false, true, HealthStatus.Degraded),   // طلبٌ بلا تشفير: لا يُرفع شيء
            (true, true, HealthStatus.Degraded),    // سلاحٌ لم يُطلَق بعد: لا دليل
            (true, false, HealthStatus.Healthy),    // لا طلب: لا شيءَ يُخبَّأ
        })
        {
            var name = $"case-{encryption}-{offsite}";
            var pipeline = Arrange(name, encryption, offsite, out var health);
            var result = await health.CheckHealthAsync(new HealthCheckContext());

            Assert.Equal(expected, result.Status);
            Assert.Equal(await pipeline.GetOffsiteStateAsync(), result.Data["offsite"]);
        }
    }

    [Fact]
    public async Task Health_DoesNotPunishAnEmptyServerWithAnOffsiteComplaint()
    {
        // لا نسخةَ في المجلد أصلاً: العطبُ المحقَّقُ هو غيابُ النسخ، والرسالةُ تقول ذلك
        // قبل أي كلامٍ عن الوجهة — لا يُشغَل المشغّلُ بجدارٍ لم يُبنَ بعد.
        var pipeline = Arrange("case-no-files", encryption: true, offsite: true, out var health);
        var result = await health.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        OrdinalText.Has("لا توجد أي نسخة احتياطية", result.Description);
        Assert.Equal("waiting", await pipeline.GetOffsiteStateAsync());
    }

    /// <summary>
    /// يبني خطَّ نسخٍ على مجلدٍ رمزيٍّ — ونسخةٌ عمرها دقيقةٌ كي لا يقرّبَها عمرُها.
    /// الأسماءُ هنا كنمطِ المنتجِ حرفيّاً (لاحقةٌ عشوائيةٌ تمنعُ التضاربَ في الثانيةِ
    /// الواحدة، وامتداد .enc عند إشعالِ التشفير): كان المجلدُ يملأُ بنسخةٍ بلا لاحقةٍ ولا تشفير،
    /// وهو عينُ العمى الذي جعلَ عدَّ الاحتفاظِ لا يرى نسخةً قط.
    /// </summary>
    private EncryptedBackupService Arrange(string leaf, bool encryption, bool offsite, out BackupHealthCheck health)
    {
        var dir = Path.Combine(_root, leaf);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Backup:Encryption:Enabled"] = encryption ? "true" : "false",
            ["Backup:Offsite:Enabled"] = offsite ? "true" : "false",
        }).Build();

        var backups = new BackupService("Server=localhost;Database=absent;Uid=root;", dir);
        if (leaf != "case-no-files")
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            var name = encryption
                ? $"backup_{stamp}_{suffix}.sql.gz.enc"
                : $"backup_{stamp}_{suffix}.sql";
            File.WriteAllText(Path.Combine(dir, name), encryption ? "encrypted-bytes" : "-- test");
        }

        var pipeline = new EncryptedBackupService(
            backups, configuration, NullLogger<EncryptedBackupService>.Instance);
        health = new BackupHealthCheck(pipeline, backups, configuration);
        return pipeline;
    }
}
