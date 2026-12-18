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
/// أخضرُ يكذبُ أخطرُ من أحمرَ يخيف: شاشةُ الصحةِ هي المكانُ الذي يقرّرُ صاحبُ النظامِ
/// منه هل نامَ الليلةَ ونسخةُهُ موجودة. هذه الإثباتُ تُسقطُ ثلاثَ كذباتٍ كانت تمرّ:
/// ملفُ مفاتيحَ وحدهُ في المجلدِ كان «نسخةً حديثة»، ونسخةٌ بحجمِ صفرَ كان لها عمرٌ يُحسَب،
/// وتشفيرٌ مشعَلٌ لم يُنتجْ ملفاً كان يقرّ صحةً فوقَ dumpٍ يُقرأُ بمحررٍ نَصّي.
/// وكلُّ رسالةٍ يجبُ أن تحملَ حالةَ الدفعِ الخارجي، لأنَّ من لا يرى offsite في البياناتِ
/// يخمّنُ أن لا رفعَ مضبوطاً بينما الوجهةُ تنتظرُ منذَ أسبوع.
/// </summary>
public sealed class BackupHealthTruthTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"shamstc_healthtruth_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch { /* مجلدٌ مؤقت */ }
    }

    private BackupHealthCheck Arrange(string leaf, out string dir, bool encryption = true, bool offsite = false)
    {
        dir = Path.Combine(_root, leaf);
        Directory.CreateDirectory(dir);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Backup:Encryption:Enabled"] = encryption ? "true" : "false",
            ["Backup:Offsite:Enabled"] = offsite ? "true" : "false",
        }).Build();
        var backups = new BackupService("Server=localhost;Database=absent;Uid=root;", dir);
        var pipeline = new EncryptedBackupService(backups, configuration, NullLogger<EncryptedBackupService>.Instance);
        return new BackupHealthCheck(pipeline, backups, configuration);
    }

    private static string Write(string dir, string name, string content, TimeSpan? age = null)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - (age ?? TimeSpan.FromMinutes(5)));
        return name;
    }

    private static string Stamp(TimeSpan age) => (DateTime.UtcNow - age).ToString("yyyyMMdd_HHmmss");

    [Fact]
    public async Task KeyringFilesAlone_AreNotADatabaseCopy()
    {
        var health = Arrange("shadow-only", out var dir);
        Write(dir, $"keyring_{Stamp(TimeSpan.FromMinutes(5))}.zip.gz.enc", "keys");
        Write(dir, $"config_{Stamp(TimeSpan.FromMinutes(5))}.zip.gz.enc", "config");

        var result = await health.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        OrdinalText.Has("لا نسخةَ قاعدةٍ", result.Description, "الحاجة تُسمّى لا تُخفَى");
    }

    [Fact]
    public async Task ZeroSizeCopy_IsUnhealthyAndStillCarriesTheOffsiteState()
    {
        var health = Arrange("zero-size", out var dir, offsite: true);
        Write(dir, $"backup_{Stamp(TimeSpan.FromMinutes(3))}_a1b2c3d4.sql.gz.enc", "");

        var result = await health.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        OrdinalText.Has("بحجمِ صفر", result.Description, "العلة مسمّاة");
        Assert.True(result.Data.ContainsKey("offsite"),
            "رسالةٌ بلا حالةِ الدفعِ الخارجي تُضلّلُ من يقرأُ البيانات: keys=[" + string.Join(", ", result.Data.Keys) + "]");
    }

    /// <summary>
    /// التشفيرُ مشعَلٌ والأحدثُ نصٌّ صريح: خطُّ التشفيرِ لم يُنتِجْ ملفاً، فإمّا أنَّ النسخَ
    /// يفشلُ أو أنَّ أحداً أطفأَهُ يدويّاً. الاثنانِ ليسا أخضر.
    /// </summary>
    [Fact]
    public async Task EncryptionOnWithPlainNewest_IsDegradedNotHealthy()
    {
        var health = Arrange("plain-while-encrypted", out var dir, encryption: true);
        Write(dir, $"backup_{Stamp(TimeSpan.FromMinutes(2))}_a1b2c3d4.sql", "-- dump plaintext");

        var result = await health.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Degraded, result.Status);
        OrdinalText.Has("غيرُ مشفّرةٍ", result.Description, "يُسمّى أن النسخة غير مشفّرة");
    }

    /// <summary>من أطفأَ التشفيرَ صراحةً لا يُلامُ على نسخةٍ صريحة: الحكمُ للإعدادِ لا للذوق.</summary>
    [Fact]
    public async Task EncryptionOffWithPlainCopyWithinAge_IsHealthy()
    {
        var health = Arrange("plain-allowed", out var dir, encryption: false);
        Write(dir, $"backup_{Stamp(TimeSpan.FromMinutes(2))}_a1b2c3d4.sql", "-- dump plaintext");

        var result = await health.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task FreshEncryptedCopyWithoutOffsiteRequest_IsHealthy()
    {
        var health = Arrange("healthy", out var dir, encryption: true, offsite: false);
        Write(dir, $"backup_{Stamp(TimeSpan.FromMinutes(1))}_a1b2c3d4.sql.gz.enc", "encrypted bytes here");

        var result = await health.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal("off", result.Data["offsite"]);
    }

    [Fact]
    public async Task CopyBeyondTheAgeCeiling_IsUnhealthyAndNamesTheAge()
    {
        var health = Arrange("too-old", out var dir, encryption: true);
        Write(dir, $"backup_{Stamp(TimeSpan.FromHours(80))}_a1b2c3d4.sql.gz.enc", "encrypted bytes here");

        var result = await health.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        OrdinalText.Has("ساعة", result.Description, "العمر مذكور");
        Assert.Equal("off", result.Data["offsite"]);
    }

    /// <summary>
    /// المِحوَرُ الذي تُبنى عليه الشاشةُ الأمامية: لا فرعَ يعودُ بلا offsite في البيانات.
    /// الحالاتُ الأربعُ كلُّها تُفحَصُ لا حالةٌ واحدة، لأنَّ الفرعَ المنسيَّ هو بالضبطِ
    /// ما يجعلُ المشغّلَ يظنُّ أنَّ الرفعَ غيرُ مضبوطٍ أصلاً.
    /// </summary>
    [Fact]
    public async Task EveryVerdict_CarriesTheOffsiteField()
    {
        var cases = new (string Leaf, bool Encryption, bool Offsite, string Suffix, double AgeHours, string Content)[]
        {
            ("carry-healthy", true, false, "sql.gz.enc", 0.05, "bytes"),
            ("carry-degraded", true, false, "sql", 0.05, "-- plain"),
            ("carry-zero", true, true, "sql.gz.enc", 0.05, ""),
            ("carry-old", true, true, "sql.gz.enc", 80, "bytes"),
        };

        foreach (var (leaf, encryption, offsite, suffix, ageHours, content) in cases)
        {
            var health = Arrange(leaf, out var dir, encryption, offsite);
            var age = TimeSpan.FromHours(ageHours);
            Write(dir, $"backup_{Stamp(age)}_a1b2c3d4.{suffix}", content, age);

            var result = await health.CheckHealthAsync(new HealthCheckContext());
            Assert.True(result.Data.ContainsKey("offsite"),
                leaf + " أعاد بلا offsite: keys=[" + string.Join(", ", result.Data.Keys) + "]");
        }
    }
}
