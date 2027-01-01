using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «نسخةٌ كاملةٌ» كانت تعني القاعدةَ وحدَها: من يخسرِ القرصَ يستعيدُ الجداولَ ثم يقفُ
/// بلا «.env» ولا wg0.conf ولا قاعدةِ جدارٍ ولا Caddyfile — أربعةُ ملفاتٍ لا تعيشُ في
/// git، فيها كلُّ ما يعرفهُ السيرفرُ عن نفسِه. الاختباراتُ تقرأُ الشجرةَ كما يقرأُها
/// الخطُّ: ما يُنتَخبُ، وما يُطرَدُ لحجمِهِ أو فراغِه، وأينَ يوضعُ الوسيطُ المكشوف.
/// </summary>
public sealed class BackupConfigBundleTests
{
    private static string MakeTree(out string envPath)
    {
        var root = Path.Combine(Path.GetTempPath(), $"shamstc_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "infra/caddy"));
        Directory.CreateDirectory(Path.Combine(root, "infra/nftables"));
        Directory.CreateDirectory(Path.Combine(root, "infra/wireguard/config"));
        Directory.CreateDirectory(Path.Combine(root, ".git"));

        envPath = Path.Combine(root, ".env");
        File.WriteAllText(envPath, "DB_ROOT_PASSWORD=x\n");
        File.WriteAllText(Path.Combine(root, "infra/caddy/Caddyfile"), "shamstc.tech {\n  reverse_proxy /api/* isp_backend:5000\n}\n");
        File.WriteAllText(Path.Combine(root, "infra/nftables/radius_guard.nft"), "table inet shamstc_guard\n");
        File.WriteAllText(Path.Combine(root, "infra/nftables/vps-ruleset-2026-12-09.snapshot.nft"), "table inet vps\n");
        File.WriteAllText(Path.Combine(root, "infra/wireguard/config/wg0.conf"), "[Interface]\n");

        // خارجُ القائمةِ عمداً: لا أرشيفُ git ولا وسيطٌ مكشوفٌ في حزمةِ الإعدادِ.
        File.WriteAllText(Path.Combine(root, ".git/config"), "bare = false\n");
        File.WriteAllText(Path.Combine(root, "docker-compose.yml"), "services:\n");
        return root;
    }

    [Fact]
    public void PicksTheFilesAServerCannotBootWithout()
    {
        var root = MakeTree(out _);
        try
        {
            var names = EncryptedBackupService.PickConfigFiles(root).Select(f => f.Relative).ToList();

            Has(".env", names);
            Has("infra/caddy/Caddyfile", names);
            Has("infra/wireguard/config/wg0.conf", names);
            Has("infra/nftables/radius_guard.nft", names);
            Has("docker-compose.yml", names);
            // كلُّ قاعدةِ جدارٍ في مكانِها، لا الملفُ الذي كان اسمه مكتوباً في الشيفرةِ يومَها.
            Has("infra/nftables/vps-ruleset-2026-12-09.snapshot.nft", names);

            // .git ليس أرشيفاً ولا يُدفَعُ إلى الوجهةِ مع الإعدادِ.
            Assert.DoesNotContain(".git/config", names, StringComparer.Ordinal);
            // الأسماءُ نسبيّةٌ بميلَةٍ أماميٍّ: هي مسارُ الدخولِ في zip عندَ الاستعادةِ.
            // الممنوعُ هو الميلُ الخلفيُّ بعينِهِ لا «فاصلُ المنصّةِ»؛ فـ Path.DirectorySeparatorChar
            // ميلٌ أماميٌّ على لينكس، فلو استُعمِلَ هنا لرفضَ كلَّ اسمٍ مشروعٍ وأخفقتِ البوابةُ
            // على المُشغِّلِ المُستضافِ لا محلّيّاً. الخدمةُ تُطبِّعُ إلى '/' (EncryptedBackupService:197).
            Assert.All(names, n => Assert.False(n.Contains('\\'), $"اسمٌ بميلَةٍ خلفيَّةٍ في الحزمةِ: {n}"));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void SkipsEmptyAndOversizedInsteadOfShippingGarbage()
    {
        var root = MakeTree(out var envPath);
        try
        {
            File.WriteAllText(envPath, "");
            var fat = Path.Combine(root, "infra/nftables/fat.nft");
            using (var fs = new FileStream(fat, FileMode.CreateNew))
                fs.SetLength(EncryptedBackupService.MaxConfigFileBytes + 1);

            var picked = EncryptedBackupService.PickConfigFiles(root);

            Assert.DoesNotContain(picked, p => p.Relative == ".env");
            Assert.DoesNotContain(picked, p => p.Relative.EndsWith("fat.nft", StringComparison.Ordinal));
            // الإعدادُ صفحاتٌ؛ ملفٌّ بميغابايتَينِ تحتَ infra معناه أنَّ أحداً دفعَ قاعدةً إلى هناك.
            Assert.All(picked, p => Assert.True(p.Bytes <= EncryptedBackupService.MaxConfigFileBytes, $"{p.Relative} فوقَ الحدِّ"));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void MissingRootOrFolderIsNotAnError()
    {
        Assert.Empty(EncryptedBackupService.PickConfigFiles(null));
        Assert.Empty(EncryptedBackupService.PickConfigFiles(""));
        Assert.Empty(EncryptedBackupService.PickConfigFiles(Path.Combine(Path.GetTempPath(), $"shamstc_absent_{Guid.NewGuid():N}")));

        // جذرٌ بلا شيءٍ من القائمةِ (سيرفرٌ لم يُركَّبْ بعدُ) — لا استثناءَ ولا كذبٌ.
        var bare = Path.Combine(Path.GetTempPath(), $"shamstc_bare_{Guid.NewGuid():N}");
        Directory.CreateDirectory(bare);
        try { Assert.Empty(EncryptedBackupService.PickConfigFiles(bare)); }
        finally { TryDelete(bare); }
    }

    [Fact]
    public void DirectoryWhereAFileWasExpectedIsSkippedNotCrashed()
    {
        // Dockerُ يولّدُ دليلاً مكانَ مونتاجٍ مصدرُهُ مفقودٌ: «ملفٌّ» اسمه wg0.conf لكنَّهُ
        // مجلدٌ — الحزمةُ تتجاوَزُهُ ولا تنفجرُ في منتصفِ نسخةِ الليلِ.
        var root = MakeTree(out _);
        try
        {
            var fake = Path.Combine(root, "infra/nftables/dir.nft");
            Directory.CreateDirectory(fake);

            var picked = EncryptedBackupService.PickConfigFiles(root);
            Assert.DoesNotContain(picked, p => p.Relative.EndsWith("dir.nft", StringComparison.Ordinal));
        }
        finally { TryDelete(root); }
    }

    /// <summary>
    /// شهادةُ الحلقةِ جزءٌ من إعدادِ المضيفِ لا بندٌ نسيَتهُ القائمةُ: ملفاتُ المفاتيحِ
    /// المحميّةُ لا تُفَكُّ إلا بـ.pfx، فنسخةٌ خارجيّةٌ تُفتَحُ ولا تُستعمَلُ. أمَّا كلمةُ السرِّ
    /// فداخلَ الحزمةِ نفسِها قرانُ القُفلِ بمفتاحِهِ — فالنمطُ يلتقطُ .pfx وحدَهُ، ويُرادُ
    /// للاسترجاعِ بعدَها عامِلانِ مستقلّانِ: الحزمةُ من Drive ومديرُ كلماتِ السرِّ.
    /// </summary>
    [Fact]
    public void CertificateRingIsInsideTheBundleButItsPasswordIsNot()
    {
        var root = MakeTree(out _);
        try
        {
            var dp = Path.Combine(root, "secrets/dp");
            Directory.CreateDirectory(dp);
            File.WriteAllText(Path.Combine(dp, "dp-ring-2026.pfx"), "0x3082stub");
            File.WriteAllText(Path.Combine(dp, "dp-ring-2031.pfx"), "0x3082next");
            File.WriteAllText(Path.Combine(dp, ".cert_password"), "cG9zdC1zZWNyZXQK");

            var names = EncryptedBackupService.PickConfigFiles(root).Select(f => f.Relative).ToList();

            Has("secrets/dp/dp-ring-2026.pfx", names);
            // النمطُ لا الاسمُ مكتوبٌ في القائمةِ: شهادةُ التبديلِ القادمةُ تدخلُ بلا تعديلِ شيفرةٍ.
            Has("secrets/dp/dp-ring-2031.pfx", names);
            Assert.DoesNotContain(names, n => n.Contains("cert_password", StringComparison.Ordinal));
        }
        finally { TryDelete(root); }
    }

    /// <summary>
    /// العقدُ ثابتٌ على النصِّ لا على السلوكِ: لا يُختبَرُ هنا مسارُ التشفيرِ كلُّهُ (يتطلبُ
    /// passphrase ومجلدَ أرشفةٍ وحَاكِياً)، لكنَّ ما يُفقِدُ النسخةَ قيمتَها هو وسيطٌ مكشوفٌ
    /// بجوارَها أو اسمٌ لا تلتقطُهُ كنسةُ الاحتفاظِ فتُطيلُ عمرَ الأسرارِ بلا حدٍّ.
    /// </summary>
    [Fact]
    public void Bundling_StagesPlaintextOutsideTheArchiveAndNamesInsideThePruneFamily()
    {
        var source = StripComments(File.ReadAllText(RepoFile("Services", "EncryptedBackupService.cs")));
        // التعليمةُ تُقرأُ من التعريفِ لا من أوّلِ ذكرٍ للاسمِ، وإلا كانَ الجسدُ المأخوذُ
        // هو سطرَ النداءِ في ProcessAsync وعقدٌ يثبتُ على قطعةٍ لا علاقةَ لها به.
        var body = MethodBody(source, "TryBundleServerConfigAsync(string dir");

        Has("BackupTempFiles.Create(\"config\"", body);
        // لا نصَّ مكشوفاً لإعدادٍ فيه كلماتُ قاعدةٍ حيّةٍ داخلَ مجلدِ الأرشفةِ أبداً.
        Assert.DoesNotContain("var zip = Path.Combine(dir,", body, StringComparison.Ordinal);
        // الاسمُ داخلُ نمطِ الحذفِ، وإلا تراكمَتِ الحِزَمُ في الوجهةِ بلا كنسٍ ولا أحدٌ يدري.
        Has("config_{stamp}.zip.gz.enc", body);
        Has("foreach (var name in new[] { encFile, keyRingFile, configFile }", source);
        Assert.Contains("\"config_\"", source, StringComparison.Ordinal);
        Assert.Contains("^(backup|keyring|config)_", source, StringComparison.Ordinal);
        // الفشلُ في الحزمةِ لا يُسقطُ النسخةَ: لا return null بلا تسجيلٍ ولا استثناءً خارجَ الدالةِ.
        Has("_logger.LogError(ex, \"فشل تغليف إعداد المضيف\")", body);
    }

    [Fact]
    public void Compose_MountsHostConfigReadOnlyForTheBackupContainer()
    {
        var compose = File.ReadAllText(RepoFile("docker-compose.yml"));

        Assert.Contains("- .:/host-config:ro", compose, StringComparison.Ordinal);
        Assert.Contains("Backup__ConfigRoot: ${BACKUP_CONFIG_ROOT:-/host-config}", compose, StringComparison.Ordinal);
        Assert.Contains("Backup__IncludeServerConfig: ${BACKUP_INCLUDE_SERVER_CONFIG:-true}", compose, StringComparison.Ordinal);
    }

    private static void Has(string needle, string haystack)
        => Assert.True(haystack.Contains(needle, StringComparison.Ordinal), $"لم تُوجدْ «{needle}» في النصِّ.");

    private static void Has(string needle, IEnumerable<string> lines)
        => Assert.Contains(needle, lines.ToList(), StringComparer.Ordinal);

    private static string MethodBody(string source, string signatureNeedle)
    {
        var signature = source.IndexOf(signatureNeedle, StringComparison.Ordinal);
        Assert.True(signature >= 0, $"الدالةُ {signatureNeedle} مفقودةٌ من المصدرِ — اختُبرَ عقدٌ على شيفرةٍ لا توجدُ.");
        var open = source.IndexOf('{', signature);
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source.Substring(open, i - open + 1);
        }
        throw new InvalidOperationException("جسمُ الدالةِ غيرُ مغلقٍ في المصدرِ.");
    }

    // «/*.nft» داخلَ نصٍّ مقصوصٍ ليست بدايةَ تعليقٍ: بلا شرطِ السابقِ تُقرأُ الحواجزُ
    // خضراءَ على محارفَ لا على شيفرةٍ.
    private static string StripComments(string source) => System.Text.RegularExpressions.Regex.Replace(
        System.Text.RegularExpressions.Regex.Replace(source, @"(?<![\w/])/\*.*?\*/", string.Empty,
            System.Text.RegularExpressions.RegexOptions.Singleline),
        @"^\s*//.*$", string.Empty, System.Text.RegularExpressions.RegexOptions.Multiline);

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch { /* مجلدٌ وسطيٌّ */ }
    }

    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        Assert.True(File.Exists(candidate), $"ملفٌّ مفقودٌ: {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبارِ.");
        return directory.FullName;
    }
}
