using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    public sealed record BackupFileResult(string Name, long Size, bool OffsiteOk, string? Error);

    public sealed record BackupRunReport(
        DateTime At,
        bool Success,
        string? PlainFile,
        string? EncryptedFile,
        string? KeyRingFile,
        bool EncryptionEnabled,
        bool OffsiteEnabled,
        bool Verified,
        string? Sha256,
        IReadOnlyList<BackupFileResult> Offsite,
        int LocalKept,
        int RemoteKept,
        string? Error,
        string? Note);

    /// <summary>
    /// خط النسخ الاحتياطي المشفّر: نصّ mysqldump ← gzip ← AES-256-GCM ← دفع خارجي.
    ///
    /// كل الخطوات خلف أعلام مطفأة افتراضياً إلا الاحتفاظ بعددي (30) لأنه ما طُلب صراحة:
    ///   Backup:Encryption:Enabled   = false  (يشغّل التشفير والتحقق)
    ///   Backup:Encryption:Passphrase أو PassphraseFile  — لا سرّ في المستودع
    ///   Backup:IncludeKeyRing       = true   (يُضمّ حلقة مفاتيح Data Protection داخل حزمة مشفّرة)
    ///   Backup:EncryptedKeepCount   = 30     (أحدث 30 نسخة مشفّرة محلياً)
    ///   Backup:DeletePlainAfterEncrypt = false (لا نحذف نصّ الـ .sql قبل أن يتأكد أحد)
    ///   Backup:Offsite:Enabled      = false
    ///   Backup:Offsite:Remote       = اسم وجهة rclone مثل offsite:shamstc-backups
    ///   Backup:Offsite:KeepCount    = 30
    ///
    /// منطق الحذف يعمل فقط على أسماء من نمطنا (backup_*/keyring_*) ولا يمسّ أي ملف آخر.
    /// </summary>
    public class EncryptedBackupService
    {
        private static readonly Regex BackupName =
            new Regex(@"^(backup|keyring)_\d{8}_\d{6}\.[A-Za-z0-9._-]+\.enc$", RegexOptions.Compiled);

        private readonly BackupService _backups;
        private readonly IConfiguration _configuration;
        private readonly ILogger<EncryptedBackupService> _logger;

        public EncryptedBackupService(
            BackupService backups, IConfiguration configuration, ILogger<EncryptedBackupService> logger)
        {
            _backups = backups;
            _configuration = configuration;
            _logger = logger;
        }

        public BackupRunReport? LastRun { get; private set; }

        public bool EncryptionEnabled => _configuration.GetValue("Backup:Encryption:Enabled", false);
        public bool OffsiteEnabled => EncryptionEnabled && _configuration.GetValue("Backup:Offsite:Enabled", false);

        /// <summary>هل طُلب الدفعُ الخارجي في الإعدادات — مستقلّاً عن قدرته على الحدوث الآن؟</summary>
        public bool OffsiteRequested => _configuration.GetValue("Backup:Offsite:Enabled", false);

        /// <summary>
        /// حالةُ الدفعِ الخارجي كما هي لا كما في الملف: «off» لم يُطلب، و«blocked-no-encryption»
        /// طُلب والتشفيرُ مطفأٌ فلا تخرج نسخةٌ قطّ، و«waiting» مضبوطٌ ولم يعمل الخطُّ بعدُ في
        /// هذه الجلسة، و«pushing» دُفع ورُوجع، و«failing» فشل أو لم يُدفع شيء.
        /// الغايةُ أن يسمع القارئُ صمتَ الوجهةِ لا أن يقرأ Healthy ويظنّ أن في Drive شيئاً.
        /// </summary>
        public string OffsiteState
        {
            get
            {
                if (!OffsiteRequested) return "off";
                if (!EncryptionEnabled) return "blocked-no-encryption";
                var last = LastRun;
                if (last == null) return "waiting";
                if (!last.Success || last.Offsite.Count == 0) return "failing";
                return last.Offsite.All(o => o.OffsiteOk) ? "pushing" : "failing";
            }
        }

        /// <summary>يحوّل ملف .sql إلى .sql.gz.enc ويوزّعه خارجياً حسب الإعدادات.</summary>
        public async Task<BackupRunReport> ProcessAsync(string plainPath, CancellationToken ct = default)
        {
            var at = DateTime.Now;
            // تشغيلٌ قُتلَ في منتصفِ تحقّقِ الليلةِ الماضية ترك وسيطاً مكشوفاً؛ الكسحُ هنا
            // يجعلُ النسخةَ اليوميةَ تُصلحُ أثرَ سلفِها بدلَ أن يتراكمَ في صمت.
            BackupTempFiles.SweepStale();
            string? encFile = null, keyRingFile = null, sha = null;
            var verified = false;
            var offsite = new List<BackupFileResult>();
            var localKept = 0;
            var remoteKept = 0;

            try
            {
                if (!EncryptionEnabled)
                {
                    var requestedOffsite = _configuration.GetValue("Backup:Offsite:Enabled", false);
                    return Remember(new BackupRunReport(at, true, Path.GetFileName(plainPath), null, null,
                        false, false, false, null, Array.Empty<BackupFileResult>(), 0, 0, null,
                        "تشفير النسخ مطفي (Backup:Encryption:Enabled=false) — النسخة محفوظة كنص صريح." +
                        (requestedOffsite
                            ? " ولأن الدفعَ الخارجي مشفّرٌ بالضرورة فلم يُرفع شيءٌ إلى الوجهة رغم Backup:Offsite:Enabled=true."
                            : "")));
                }

                var passphrase = GetPassphrase();
                if (string.IsNullOrEmpty(passphrase))
                {
                    return Remember(new BackupRunReport(at, false, Path.GetFileName(plainPath), null, null,
                        true, false, false, null, Array.Empty<BackupFileResult>(), 0, 0,
                        "Backup:Encryption:Enabled=mفعّل لكن لا كلمة مرور: اضبط Backup__Encryption__Passphrase " +
                        "أو Backup__Encryption__PassphraseFile. النسخة تُركت بلا تشفير ولم يُحذف شيء.", null));
                }

                var dir = _backups.BackupDirectory;
                var encPath = Path.Combine(dir, Path.GetFileName(plainPath) + ".gz.enc");
                await BackupCrypto.EncryptFileAsync(plainPath, encPath, passphrase, ct);
                encFile = Path.GetFileName(encPath);

                // التحقق الحقيقي:نفكّ التشفير ونقارن البصمة، لأن نسخة لا تُفتح تساوي صفرًا
                if (_configuration.GetValue("Backup:Encryption:Verify", true))
                {
                    var probe = BackupTempFiles.Create("verify", ".sql");
                    try
                    {
                        await BackupCrypto.DecryptFileAsync(encPath, probe, passphrase, ct);
                        var restored = await BackupCrypto.Sha256FileAsync(probe, ct);
                        var original = await BackupCrypto.Sha256FileAsync(plainPath, ct);
                        sha = original;
                        verified = string.Equals(restored, original, StringComparison.OrdinalIgnoreCase);
                        if (!verified)
                            throw new InvalidDataException($"بصمة الاستعادة لا تطابق الأصل ({restored} ≠ {original}).");
                    }
                    finally
                    {
                        TryDelete(probe);
                    }
                }
                else
                {
                    sha = await BackupCrypto.Sha256FileAsync(plainPath, ct);
                }

                if (verified)
                {
                    keyRingFile = await TryBundleKeyRingAsync(dir, passphrase, ct);

                    if (_configuration.GetValue("Backup:DeletePlainAfterEncrypt", false))
                    {
                        TryDelete(plainPath);
                        _logger.LogInformation("حُذف نصّ الـ .sql بعد تأكيد فتح النسخة المشفّرة");
                    }
                }

                var keep = _configuration.GetValue("Backup:EncryptedKeepCount", 30);
                localKept = PruneLocal(dir, keep);

                if (OffsiteEnabled && verified)
                {
                    foreach (var name in new[] { encFile, keyRingFile }.Where(n => !string.IsNullOrEmpty(n)))
                    {
                        offsite.Add(await PushToOffsiteAsync(Path.Combine(dir, name!), name!, ct));
                    }
                    remoteKept = await PruneOffsiteAsync(_configuration.GetValue("Backup:Offsite:KeepCount", 30), ct);
                }

                var ok = verified && offsite.All(o => o.OffsiteOk);
                var report = new BackupRunReport(
                    at, ok, Path.GetFileName(plainPath), encFile, keyRingFile,
                    true, OffsiteEnabled, verified, sha, offsite, localKept, remoteKept,
                    ok ? null : (offsite.FirstOrDefault(o => !o.OffsiteOk)?.Error ?? "التحقق لم يكتمل"), null);
                LastRun = report;
                Log(report);
                return report;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "فشل خط النسخ الاحتياطي المشفّر");
                return Fail(at, plainPath, ex.Message, ex);
            }
        }

        /// <summary>نسخة فورية بناءً على الإعدادات (يستخدمها زر `POST /api/backup/run`).</summary>
        public async Task<BackupRunReport> RunNowAsync(CancellationToken ct = default)
        {
            var plain = await _backups.CreateBackupAsync();
            return await ProcessAsync(plain, ct);
        }

        // ============================ داخلية ============================

        private BackupRunReport Fail(DateTime at, string? plainPath, string error, Exception? ex)
        {
            var report = new BackupRunReport(
                at, false, plainPath == null ? null : Path.GetFileName(plainPath),
                null, null, EncryptionEnabled, OffsiteEnabled, false, null,
                Array.Empty<BackupFileResult>(), 0, 0, error, null);
            LastRun = report;
            if (ex == null) _logger.LogWarning("نسخة احتياطية بلا تشفير: {Error}", error);
            Log(report);
            return report;
        }

        // المساراتُ المبكرةُ تُبلّغُ ولا تُسجَّل وحدها: «status.last» وصحةُ النسخ يقرآنُ LastRun،
        // فلو أُغفلَ هنا بدا المجلدُ ممتلئاً والنسخةُ «لم تعملْ قط».
        private BackupRunReport Remember(BackupRunReport r)
        {
            LastRun = r;
            return r;
        }

        private void Log(BackupRunReport r)
        {
            _logger.LogInformation(
                "تقرير النسخ: نجاح={Success} مشفّرة={Enc} متحقق={Verified} خارجي={Offsite} محلي_محفوظ={Local} خارجي_محفوظ={Remote} ملف={File} خطأ={Error}",
                r.Success, r.EncryptionEnabled, r.Verified, r.OffsiteEnabled, r.LocalKept, r.RemoteKept, r.EncryptedFile ?? r.PlainFile, r.Error ?? "—");
        }

        private string? GetPassphrase() => TryGetPassphrase();

        /// <summary>كلمة مرور التشفير من الإعدادات أو من ملف، أو null إن لم تُضبط.</summary>
        public string TryGetPassphrase()
        {
            var direct = _configuration["Backup:Encryption:Passphrase"];
            if (!string.IsNullOrWhiteSpace(direct)) return direct;

            var file = _configuration["Backup:Encryption:PassphraseFile"];
            if (!string.IsNullOrWhiteSpace(file) && File.Exists(file))
            {
                // أول سطر غير فارغ، بلا مسافات طرفية
                var line = File.ReadAllLines(file).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
                return line?.Trim();
            }
            return null;
        }

        /// <summary>
        /// يلفّ مجلد حلقة مفاتيح Data Protection داخل حزمة مشفّرة. من دون هذا الملف
        /// النسخة المشفّرة لا تُفتح بعد خسارة السيرفر، لأن الأسرار داخل قاعدة البيانات
        /// مشفّرة بتلك المفاتيح نفسها. لا تُنتج الحزمة أبداً بلا تشفير.
        /// </summary>
        private async Task<string?> TryBundleKeyRingAsync(string dir, string passphrase, CancellationToken ct)
        {
            var keyPath = _configuration["DataProtection:KeyPath"];
            if (!_configuration.GetValue("Backup:IncludeKeyRing", true) || string.IsNullOrWhiteSpace(keyPath))
                return null;
            if (!Directory.Exists(keyPath))
            {
                _logger.LogWarning("مجلد حلقة المفاتيح غير موجود: {Path} — الحزمة لم تُنشأ", keyPath);
                return null;
            }

            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var zip = Path.Combine(dir, $"keyring_{stamp}.zip");
            var enc = zip + ".gz.enc";
            try
            {
                if (File.Exists(zip)) File.Delete(zip);
                ZipFile.CreateFromDirectory(keyPath, zip, CompressionLevel.Optimal, includeBaseDirectory: false);
                await BackupCrypto.EncryptFileAsync(zip, enc, passphrase, ct);
                return Path.GetFileName(enc);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "فشل تغليف حلقة مفاتيح Data Protection");
                return null;
            }
            finally
            {
                // مفاتيح بلا تشفير لا تبقى على القرص أبداً
                TryDelete(zip);
            }
        }

        private int PruneLocal(string dir, int keep)
        {
            if (keep <= 0) return Directory.GetFiles(dir, "*.enc").Length;
            var families = new[] { "backup_", "keyring_" };
            var total = 0;
            foreach (var prefix in families)
            {
                var files = Directory.GetFiles(dir, prefix + "*.enc")
                    .Where(f => BackupName.IsMatch(Path.GetFileName(f)))
                    .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
                    .ToList();
                total += Math.Min(files.Count, keep);
                foreach (var old in files.Skip(keep))
                {
                    TryDelete(old);
                    _logger.LogInformation("تنظيف محلي: حُذفت نسخة مشفّرة قديمة {File}", Path.GetFileName(old));
                }
            }
            return total;
        }

        private async Task<BackupFileResult> PushToOffsiteAsync(string localPath, string name, CancellationToken ct)
        {
            var remote = (_configuration["Backup:Offsite:Remote"] ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(remote))
                return new BackupFileResult(name, 0, false, "Backup:Offsite:Remote غير مضبوط.");
            if (!File.Exists(localPath))
                return new BackupFileResult(name, 0, false, "الملف المفقود محلياً: " + name);

            var tool = _configuration["Backup:Offsite:Tool"];
            if (string.IsNullOrWhiteSpace(tool)) tool = "rclone";

            var target = $"{remote}/{name}";
            try
            {
                var copy = await RunToolAsync(tool, ct, "copyto", localPath, target);
                if (copy.ExitCode != 0)
                    return new BackupFileResult(name, new FileInfo(localPath).Length, false,
                        $"rclone copyto فشل ({copy.ExitCode}): {Clean(copy.Stderr)}");

                var ls = await RunToolAsync(tool, ct, "lsjson", "--files-only", target);
                if (ls.ExitCode != 0)
                    return new BackupFileResult(name, new FileInfo(localPath).Length, false,
                        $"rclone lsjson فشل ({ls.ExitCode}): {Clean(ls.Stderr)}");

                using var doc = JsonDocument.Parse(ls.Stdout);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
                    return new BackupFileResult(name, new FileInfo(localPath).Length, false, "الوجهة لا تعرض الملف بعد الرفع.");

                var remoteSize = root[0].TryGetProperty("Size", out var s) ? s.GetInt64() : -1;
                var localSize = new FileInfo(localPath).Length;
                if (remoteSize != localSize)
                    return new BackupFileResult(name, localSize, false,
                        $"حجم الوجهة {remoteSize} لا يساوي الحجم المحلي {localSize}.");

                return new BackupFileResult(name, localSize, true, null);
            }
            catch (Exception ex)
            {
                return new BackupFileResult(name, 0, false, ex.Message);
            }
        }

        private async Task<int> PruneOffsiteAsync(int keep, CancellationToken ct)
        {
            var remote = (_configuration["Backup:Offsite:Remote"] ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(remote) || keep <= 0) return 0;
            var tool = _configuration["Backup:Offsite:Tool"];
            if (string.IsNullOrWhiteSpace(tool)) tool = "rclone";

            var ls = await RunToolAsync(tool, ct, "lsf", "--files-only", remote);
            if (ls.ExitCode != 0)
            {
                _logger.LogWarning("تعذّر سرد الوجهة للتنظيف: {Error}", Clean(ls.Stderr));
                return 0;
            }

            var names = ls.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(n => n.Trim())
                .Where(n => BackupName.IsMatch(n))
                .ToList();

            var kept = 0;
            foreach (var family in new[] { "backup_", "keyring_" })
            {
                var ordered = names.Where(n => n.StartsWith(family, StringComparison.Ordinal))
                                   .OrderByDescending(n => n, StringComparer.Ordinal)
                                   .ToList();
                kept += Math.Min(ordered.Count, keep);
                foreach (var old in ordered.Skip(keep))
                {
                    // اسم مطابق تماماً لـ نمطنا فقط، بلا glob ولا مسارات فرعية
                    var del = await RunToolAsync(tool, ct, "deletefile", $"{remote}/{old}");
                    if (del.ExitCode == 0)
                        _logger.LogInformation("تنظيف خارجي: حُذفت {File}", old);
                    else
                        _logger.LogWarning("تعذّر حذف {File} من الوجهة: {Error}", old, Clean(del.Stderr));
                }
            }
            return kept;
        }

        private static async Task<(int ExitCode, string Stdout, string Stderr)> RunToolAsync(
            string tool, CancellationToken ct, params string[] args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = tool,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            // ArgumentList بدل نص مركّب: لا تمرير عبر صدفة، فلا حقن أوامر عبر إعدادات الوجهة
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var p = new Process { StartInfo = psi };
            p.Start();
            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            var stderrTask = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync(ct);
            return (p.ExitCode, await stdoutTask, await stderrTask);
        }

        private static string Clean(string? s) =>
            (s ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* ملف مؤقت */ }
        }
    }
}
