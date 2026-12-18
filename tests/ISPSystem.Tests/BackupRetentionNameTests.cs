using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الاحتفاظُ الذي لا يحذفُ ليس سياسةً بل تسريبٌ صامت: كان نمطُ العدِّ يسألُ عن أسماءٍ لا
/// يكتبُها المنتجُ (بلا لاحقةٍ عشوائيةٍ وبلا .enc)، فتمضي الشهورُ والمجلدُ يمتلئُ ولا أحدَ
/// يُبلَّغ. هنا يُقاسُ على الدالتينِ الحقيقيتين: نمطُ الاسمِ في خطِّ النسخ، وPruneLocal
/// على مجلدٍ حقيقيٍّ بأختامِ زمنيةٍ متباعدة، ثم احتفاظُ BackupService القديمِ بالأنماط.
/// كلُّ الملفاتِ اصطناعيةٌ في مجلدٍ مؤقتٍ يُكسَحُ بعدَ الاختبار.
/// </summary>
public sealed class BackupRetentionNameTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"shamstc_retention_{Guid.NewGuid():N}");

    public BackupRetentionNameTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* مجلدٌ مؤقت */ }
    }

    private static Regex NamePattern()
    {
        var field = typeof(EncryptedBackupService).GetField(
            "BackupName", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(field);
        return (Regex)field!.GetValue(null)!;
    }

    /// <summary>
    /// الأسماءُ التي يكتبُها المنتجُ فعلاً (backup/keyring/config + ختمٌ + لاحقةٌ عشوائية
    /// + الامتدادُ المزدوجُ المشفَّر). من لا يُرَ اسمُهُ هنا لا يُعَدُّ ولا يُحفَظُ ولا يُحذَف.
    /// </summary>
    [Theory]
    [InlineData("backup_20261218_101112_ab12CD34.sql.gz.enc")]
    [InlineData("keyring_20261218_101112.zip.gz.enc")]
    [InlineData("config_20261218_101112_ff00aa.zip.gz.enc")]
    [InlineData("backup_20260101_000000_0000abcd.sql.gz.enc")]
    public void ProductNames_AreRecognised(string name) => Assert.True(NamePattern().IsMatch(name), "لم يُعترف باسم المنتج: " + name);

    /// <summary>
    /// أسماءُ تشبهُ ولا تطابق: لا تُقبَل، لأنَّ كلَّ قبولٍ زائدٍ يفتحُ البابَ لحذفِ ملفٍ
    /// ليس نسخةً (اسمٌ ممرَّرٌ من مستخدمٍ أو قمامةٌ بجانبِ النسخ).
    /// </summary>
    [Theory]
    [InlineData("backup_notatimestamp.sql.gz.enc")]
    [InlineData("backup_20261218_101112_ab12CD34.sql.gz")]
    [InlineData("backup_20261218_101112_ab12CD34.sql.gz.enc.tmp")]
    [InlineData("notes.enc")]
    [InlineData("backup_20261218_101112_ab12CD34.sql.gz.enc\nother")]
    [InlineData("*")]
    [InlineData("../../../etc/passwd.enc")]
    [InlineData("backup_20261218_101112_ab12CD34.sql.gz.enc; rm -rf /")]
    public void Lookalikes_AreRejected(string name) => Assert.False(NamePattern().IsMatch(name), "قُبل اسمٌ لا يشبه نمط المنتج: " + name);

    private EncryptedBackupService Pipeline(string dir)
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();
        var backups = new BackupService("Server=localhost;Database=absent;Uid=root;", dir);
        return new EncryptedBackupService(backups, configuration, NullLogger<EncryptedBackupService>.Instance);
    }

    private int Prune(string dir, int keep)
    {
        var method = typeof(EncryptedBackupService).GetMethod(
            "PruneLocal", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);
        return (int)method!.Invoke(Pipeline(dir), new object[] { dir, keep })!;
    }

    /// <summary>
    /// خمسُ نسخٍ مشفّرةٍ بأختامٍ متباعدةٍ وابقِ ثلاثة: المحفوظُ = ثلاثُ الأحدث، والمقروءُ
    /// عدَّاداً = 3، والقديمتانِ تختفيانِ من القرص. هذا هو الإثباتُ الذي كان مستحيلاً حين
    /// كان النمطُ لا يطابقُ الاسمَ الحقيقيَّ — كان العدُّ صفراً والحذفُ صفراً والبلاءُ صامتاً.
    /// </summary>
    [Fact]
    public void PruneLocal_KeepsTheNewestOfRealNames_AndDeletesTheRest()
    {
        var dir = Path.Combine(_dir, "prune");
        Directory.CreateDirectory(dir);
        var names = new[]
        {
            "backup_20261210_010101_aaaaaaaa.sql.gz.enc",
            "backup_20261211_010101_bbbbbbbb.sql.gz.enc",
            "backup_20261212_010101_cccccccc.sql.gz.enc",
            "backup_20261213_010101_dddddddd.sql.gz.enc",
            "backup_20261214_010101_eeeeeeee.sql.gz.enc",
        };
        for (var i = 0; i < names.Length; i++)
        {
            var path = Path.Combine(dir, names[i]);
            File.WriteAllText(path, "x");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-100 + i * 10));
        }

        var kept = Prune(dir, keep: 3);

        Assert.Equal(3, kept);
        Assert.True(File.Exists(Path.Combine(dir, names[4])));
        Assert.True(File.Exists(Path.Combine(dir, names[3])));
        Assert.True(File.Exists(Path.Combine(dir, names[2])));
        Assert.False(File.Exists(Path.Combine(dir, names[1])));
        Assert.False(File.Exists(Path.Combine(dir, names[0])));
    }

    /// <summary>
    /// ملفٌ لا يطابقُ النمطَ لا يلمسُهُ التنظيفُ أبداً: ورقةُ ملاحظةٍ أو نسخةٌ يدويَّةٌ
    /// باسمٍ آخر تبقى حيث هي. الحذفُ الأعمى أخطرُ من الاحتفاظِ الأعمى.
    /// </summary>
    [Fact]
    public void PruneLocal_NeverTouchesNamesOutsideThePattern()
    {
        var dir = Path.Combine(_dir, "collateral");
        Directory.CreateDirectory(dir);
        var old = DateTime.UtcNow.AddDays(-400);
        foreach (var name in new[] { "backup_manual_before_migration.sql.gz.enc", "readme.enc", "keyring_loser.zip.gz.enc" })
        {
            var path = Path.Combine(dir, name);
            File.WriteAllText(path, "keep me");
            File.SetLastWriteTimeUtc(path, old);
        }

        Prune(dir, keep: 1);

        Assert.Equal(3, Directory.GetFiles(dir).Length);
    }

    /// <summary>
    /// العائلاتُ الثلاثُ تُعَدُّ كلٌّ منها بحسابِها: ثلاثُ نسخِ قاعدةٍ واثنتا حلقةِ مفاتيحَ
    /// مع keep=2 تُبقي 2+2 وتحذفُ الباقيةَ من كلِّ عائلة. جمعُها في سلّةٍ واحدةٍ كان
    /// يتركُ حلقةَ المفاتيحِ القديمةَ تتكاثرُ تحتَ سقفٍ يحسبُها نسخةَ قاعدة.
    /// </summary>
    [Fact]
    public void PruneLocal_CountsEachFamilyOnItsOwnCeiling()
    {
        var dir = Path.Combine(_dir, "families");
        Directory.CreateDirectory(dir);
        var written = new List<string>();
        for (var d = 1; d <= 3; d++)
            written.Add(WriteStamped(dir, "backup", d));
        for (var d = 1; d <= 2; d++)
            written.Add(WriteStamped(dir, "keyring", d));

        var kept = Prune(dir, keep: 2);

        Assert.Equal(4, kept);
        Assert.Equal(2, Directory.GetFiles(dir, "backup_*.enc").Length);
        Assert.Equal(2, Directory.GetFiles(dir, "keyring_*.enc").Length);
    }

    private static string WriteStamped(string dir, string family, int dayBack)
    {
        var stamp = DateTime.UtcNow.AddDays(-dayBack).ToString("yyyyMMdd_HHmmss");
        var suffix = family == "backup" ? ".sql.gz.enc" : ".zip.gz.enc";
        var path = Path.Combine(dir, $"{family}_{stamp}{suffix}");
        File.WriteAllText(path, "x");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-dayBack));
        return Path.GetFileName(path);
    }

    /// <summary>
    /// احتفاظُ BackupService بالأنماطِ القديمةِ (`.sql` و`.sql.gz` و`.sql.gz.enc`): النصُّ
    /// الصريحُ والمضغوطُ والمشفَّرُ كلُّها تُرى. كان النمطُ `backup_*.sql` فقط، فملفٌ
    /// مشفَّرٌ لا يكبرُ ولا يُحذَفُ ولا يُبلَّغُ عنه.
    /// </summary>
    [Fact]
    public async Task CleanOldBackups_SweepsEveryRealExtension()
    {
        var dir = Path.Combine(_dir, "clean");
        Directory.CreateDirectory(dir);
        var stale = DateTime.UtcNow.AddDays(-60);
        var names = new[]
        {
            "backup_20261001_010101_aaaaaaaa.sql",
            "backup_20261002_010102_bbbbbbbb.sql.gz",
            "backup_20261003_010103_cccccccc.sql.gz.enc",
        };
        foreach (var n in names)
        {
            var p = Path.Combine(dir, n);
            File.WriteAllText(p, "old");
            File.SetLastWriteTimeUtc(p, stale);
        }
        var freshName = "backup_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss") + "_dddddddd.sql.gz.enc";
        File.WriteAllText(Path.Combine(dir, freshName), "fresh");

        var backups = new BackupService("Server=localhost;Database=absent;Uid=root;", dir, retentionDays: 30);
        var removed = await backups.CleanOldBackupsAsync();

        Assert.Equal(3, removed);
        Assert.True(File.Exists(Path.Combine(dir, freshName)));
        foreach (var n in names) Assert.False(File.Exists(Path.Combine(dir, n)));
    }
}
