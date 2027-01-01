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
        string? Note,
        // حزمةُ إعدادِ المضيفِ (config_*.zip.gz.enc) — null تعني أنَّها لم تُطلَبْ أو لم يُعثرْ عليها،
        // لا أنَّ النسخةَ فاشلة: لذلك تُرى في الحالةِ ولا تُدخلُ في قرارِ النجاحِ.
        string? ConfigFile = null);

    /// <summary>
    /// خط النسخ الاحتياطي المشفّر: نصّ mysqldump ← gzip ← AES-256-GCM ← دفع خارجي.
    ///
    /// كل الخطوات خلف أعلام مطفأة افتراضياً إلا الاحتفاظ بعددي (30) لأنه ما طُلب صراحة:
    ///   Backup:Encryption:Enabled   = false  (يشغّل التشفير والتحقق)
    ///   Backup:Encryption:Passphrase أو PassphraseFile  — لا سرّ في المستودع
    ///   Backup:IncludeKeyRing       = true   (يُضمّ حلقة مفاتيح Data Protection داخل حزمة مشفّرة)
    ///   Backup:IncludeServerConfig  = true   (يُضمّ إعدادُ المضيفِ — .env والنفقُ والجدارَ والوجهةُ — في حزمةٍ مشفّرةٍ)
    ///   Backup:ConfigRoot           = /host-config (جذرُ القراءةِ فقطِ الذي تُركَّبُ عليه ملفاتُ المضيفِ)
    ///   Backup:EncryptedKeepCount   = 30     (أحدث 30 نسخة مشفّرة محلياً)
    ///   Backup:DeletePlainAfterEncrypt = false (لا نحذف نصّ الـ .sql قبل أن يتأكد أحد)
    ///   Backup:Offsite:Enabled      = false
    ///   Backup:Offsite:Remote       = اسم وجهة rclone مثل offsite:shamstc-backups
    ///   Backup:Offsite:KeepCount    = 30
    ///
    /// منطق الحذف يعمل فقط على أسماء من نمطنا (backup_*/keyring_*/config_*) ولا يمسّ أي ملف آخر.
    /// </summary>
    public class EncryptedBackupService
    {
        // النمطُ يجب أن يطابقَ الاسمَ الذي يكتبهُ المنتجُ فعليّاً: نسخةُ القاعدةِ
        // «backup_<yyyyMMdd>_<HHmmss>_<8hex>.sql.gz.enc» — اللاحقةُ العشوائيةُ مانعةُ
        // التضاربِ في الثانيةِ الواحدة. النمطُ السابقُ كان يطلبُ نقطةً بعدَ الثواني
        // مباشرةً، فلم تكن matches أيُّ نسخةِ قاعدةٍ حقيقية، وبقيَ العدُّ يرى صفراً
        // ولا يحذفُ شيئاً إلى ما لا نهاية.
        private static readonly Regex BackupName =
            new Regex(@"^(backup|keyring|config)_\d{8}_\d{6}(_[0-9A-Za-z]+)?\.[A-Za-z0-9._-]+\.enc$", RegexOptions.Compiled);

        // مفاتيحُ الكتالوجِ التي تكتبُها اللوحةُ في القاعدة: فارغةً يعني «لا رأيَ للوحةِ،
        // فمتغيّراتُ البيئة تحكم» — وهو ما يبقي سيرفرًا هيّأ الدفعَ من ملفِ البيئة يعملُ
        // كما كانَ يومَ أن أُضيفَ هذا البابُ إلى الشاشةِ، فلا يُطفأُ رفعٌ حيٌّ بافتراضيٍّ جديد.
        public const string DriveRemoteKey = "backup_drive_remote";
        public const string DriveEnabledKey = "backup_drive_enabled";

        private readonly BackupService _backups;
        private readonly IConfiguration _configuration;
        private readonly ILogger<EncryptedBackupService> _logger;

        /// <summary>قد يغيبُ في اختبارٍ يبني الخطَّ على ملفِ إعداداتٍ فقط — فمتى غابَتِ القاعدةُ حكَمَتِ البيئةُ وحدَها.</summary>
        private readonly SystemSettingService? _settings;

        public EncryptedBackupService(
            BackupService backups, IConfiguration configuration, ILogger<EncryptedBackupService> logger,
            SystemSettingService? settings = null)
        {
            _backups = backups;
            _configuration = configuration;
            _logger = logger;
            _settings = settings;
        }

        public BackupRunReport? LastRun { get; private set; }

        public bool EncryptionEnabled => _configuration.GetValue("Backup:Encryption:Enabled", false);

        /// <summary>
        /// وجهةُ الدفعِ الخارجيِّ كما قرّرتْها اللوحةُ أو البيئةُ في هذه اللحظة، لا كما في
        /// ملفِ الإعداداتِ عندَ الإقلاع: <paramref name="Source"/> يقولُ أيُّهما سبقَ، و
        /// <paramref name="CanPush"/> هو القرارُ الذي يمشي به الخطُّ فعلاً.
        /// </summary>
        public sealed record DriveTarget(
            string Remote,
            bool Requested,
            bool CanPush,
            string Source,
            string Tool,
            bool ToolFound,
            int KeepCount);

        /// <summary>نتيجةُ الفحصِ الحيِّ للوجهةِ بزرِّ «جرّب الرفعَ الآن»: لا تكتبُ نسخةً ولا تلمسُ القاعدة.</summary>
        public sealed record DriveProbeResult(bool Ok, DriveTarget Target, string Message);

        /// <summary>
        /// قاعدةُ التفضيلِ كلُّها في دالةٍ صافيةٍ واحدة: وجهةٌ مكتوبةٌ في اللوحةِ تسبقُ
        /// البيئةَ وتتحكَّمُ بها مفتاحُها، ووجهةٌ فارغةٌ تُرجعُ الأمرَ لمتغيّراتِ البيئةِ كما
        /// كانَ قبلَ وجودِ الشاشةِ. لا قراءةَ هنا لملفٍ ولا للقاعدةِ — كي تُختبَرَ الحالاتُ
        /// الأربعُ كلُّها بلا حاويةٍ ولا سيرفر.
        /// </summary>
        public static DriveTarget DecideDrive(
            string? panelRemote, bool panelEnabled,
            bool envEnabled, string? envRemote,
            bool encryptionEnabled, string tool, bool toolFound, int keepCount)
        {
            var panel = (panelRemote ?? "").Trim();
            string remote;
            bool requested;
            string source;

            if (panel.Length > 0)
            {
                remote = panel.TrimEnd('/');
                requested = panelEnabled;
                source = "panel";
            }
            else
            {
                remote = (envRemote ?? "").Trim().TrimEnd('/');
                requested = envEnabled;
                source = "env";
            }

            return new DriveTarget(
                remote, requested, requested && encryptionEnabled, source,
                string.IsNullOrWhiteSpace(tool) ? "rclone" : tool.Trim(),
                toolFound, keepCount > 0 ? keepCount : 30);
        }

        /// <summary>
    /// كلُّ ما يُركَّبُ على المضيفِ من إعدادٍ: نصُّ القاعدةِ ومفاتيحُها في «.env»، وطريقُ
    /// النفقِ في wg0.conf، ومن يُسمَعُ من الراديوس في قواعدِ nftables، واسمُ الموقعِ وشهاداتُهُ
    /// في Caddyfile. لا شيءَ من هذا في git (ملفاتٌ متجاهَلةٌ بأسرارِها)، فبلا حِفظِهِ في
    /// الحزمةِ المشفّرةِ يكونُ القرصُ الضائعُ شبكةً كاملةً تُعادُ من الصفرِ بيدٍ واحدة.
    /// شهادةُ الحلقةِ (secrets/dp/*.pfx) داخلُ القائمةِ لا خارجَها: من يومِ تفعيلِها لا يُفَكُّ
    /// أيُّ سرٍّ كُتِبَ بعدَهُ بلا المفتاحِ الخاصِ فيها، فنسخةٌ تُفتَحُ وحلقةٌ لا تُقرَؤُ أنقصُ
    /// فائدةً من نسخةٍ غائبة. كلمةُ سرِّ الشهادةِ نفسها خارجُ الحزمةِ عمداً — فذلك قرانُ
    /// القُفلِ بمفتاحِهِ في ظرفٍ واحد؛ الاسترجاعُ يحتاجُ الحزمةَ ومديرَ كلماتِ السرِّ معاً.
    /// الأنماطُ نسبيّةٌ إلى Backup:ConfigRoot، والمونتاجُ للقراءةِ فقطِ في docker-compose.
    /// </summary>
    public static readonly string[] ConfigGlobs =
    {
        ".env",
        "docker-compose.yml",
        "infra/wireguard/config/wg0.conf",
        "infra/wireguard/config/wg_confs/wg0.conf",
        "infra/wireguard/docker-compose.wireguard.yml",
        "infra/nftables/*.nft",
        "infra/nftables/apply.sh",
        "infra/caddy/Caddyfile",
        "infra/rclone/docker-compose.offsite.yml",
        "secrets/dp/*.pfx",
    };

    /// <summary>لا يُدفَعُ ملفٌ أكبرَ من هذا في حزمةِ الإعدادِ: الإعدادُ صفحاتٌ لا أرشيفٌ، وحجمٌ شاذٌّ يعني أنَّ أحداً دفعَ قاعدةً إلى هنا.</summary>
    public const long MaxConfigFileBytes = 2L * 1024 * 1024;

    public sealed record BackupFileHit(string Relative, string Path, long Bytes);

    /// <summary>
    /// أيُّ ملفاتِ المضيفِ موجودةٌ فعلاً الآنَ وفي الحدِّ المسموح: دالةٌ صافيةٌ على جذرٍ
    /// واحدٍ تُستعملُ في الحزمةِ وفي الشاشةِ معاً، فلا تعرضُ اللوحةُ قائمةً غيرَ ما سيُدفَعُ الليلةَ.
    /// المجلدُ الذي بنفسِ الاسمِ (مونتاجٌ على مسارٍ غيرِ موجودٍ يولّدُهُ Dockerُ مجلداً) يُتجاوَزُ لأنَّهُ ليسَ ملفّاً.
    /// </summary>
    public static IReadOnlyList<BackupFileHit> PickConfigFiles(string? root)
    {
        var picked = new List<BackupFileHit>();
        if (string.IsNullOrWhiteSpace(root) || !System.IO.Directory.Exists(root)) return picked;

        foreach (var glob in ConfigGlobs)
        {
            var full = Path.Combine(root, glob.Replace('/', Path.DirectorySeparatorChar));
            var dir = Path.GetDirectoryName(full);
            if (dir == null || !System.IO.Directory.Exists(dir)) continue;

            foreach (var path in System.IO.Directory.EnumerateFiles(dir, Path.GetFileName(full)))
            {
                long bytes;
                try { bytes = new FileInfo(path).Length; }
                catch { continue; }
                if (bytes == 0 || bytes > MaxConfigFileBytes) continue;

                var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                if (!picked.Any(p => string.Equals(p.Relative, relative, StringComparison.Ordinal)))
                    picked.Add(new BackupFileHit(relative, path, bytes));
            }
        }

        return picked.OrderBy(p => p.Relative, StringComparer.Ordinal).ToList();
    }

    /// <summary>وجهةُ الدفعِ الآن: اللوحةُ إن كُتبت فيها وجهةٌ، وإلا متغيّراتُ البيئة.</summary>
        public async Task<DriveTarget> ResolveDriveAsync()
        {
            var tool = _configuration["Backup:Offsite:Tool"];
            if (string.IsNullOrWhiteSpace(tool)) tool = "rclone";

            string? panelRemote = null;
            var panelEnabled = true;
            if (_settings != null)
            {
                panelRemote = await _settings.GetStringAsync(DriveRemoteKey, "");
                panelEnabled = await _settings.GetBoolAsync(DriveEnabledKey, true);
            }

            return DecideDrive(
                panelRemote, panelEnabled,
                _configuration.GetValue("Backup:Offsite:Enabled", false),
                _configuration["Backup:Offsite:Remote"],
                EncryptionEnabled, tool, ToolOnPath(tool),
                _configuration.GetValue("Backup:Offsite:KeepCount", 30));
        }

        /// <summary>
        /// حالةُ الدفعِ الخارجي كما هي لا كما في الملف: «off» لم يُطلب، و«blocked-no-encryption»
        /// طُلب والتشفيرُ مطفأٌ فلا تخرج نسخةٌ قطّ، و«waiting» مضبوطٌ ولم يعمل الخطُّ بعدُ في
        /// هذه الجلسة، و«pushing» دُفع ورُوجع، و«failing» فشل أو لم يُدفع شيء.
        /// الغايةُ أن يسمع القارئُ صمتَ الوجهةِ لا أن يقرأ Healthy ويظنّ أن في Drive شيئاً.
        ///
        /// تُقرأُ من الدالةِ لا من خاصيةٍ: خاصيةٌ لا تنتظرُ القاعدةَ، فلو بقيَت لكانت اللوحةُ
        /// تقولُ «مضغوطٌ على Drive» والوجهةُ فيها مكتوبةٌ منذ دقيقةٍ لم تُخزَّنْ بعدُ في البيئة.
        /// </summary>
        public async Task<string> GetOffsiteStateAsync() => StateOf(await ResolveDriveAsync(), LastRun);

        /// <summary>الحالةُ لوجهةٍ قُرئتْ فعلاً — كي لا تُقرأَ القاعدةُ مرّتينِ في طلبٍ واحدٍ يعرضُ الوجهةَ وحالتَها معاً.</summary>
        public string StateFor(DriveTarget drive) => StateOf(drive, LastRun);

        private static string StateOf(DriveTarget drive, BackupRunReport? last)
        {
            if (!drive.Requested) return "off";
            if (!drive.CanPush) return "blocked-no-encryption";
            if (last == null) return "waiting";
            if (!last.Success || last.Offsite.Count == 0) return "failing";
            return last.Offsite.All(o => o.OffsiteOk) ? "pushing" : "failing";
        }

        /// <summary>
        /// إثباتٌ حيٌّ على الوجهةِ المكتوبةِ في اللوحة: ملفٌ وسطيٌّ صغيرٌ يُدفَعُ ويُراجَعُ
        /// حجمُه ثمَّ يُمحى. لا نسخةَ حقيقيةً تُلمَسُ ولا القاعدةَ تُقرأُ — والغايةُ أن يعرفَ
        /// صاحبُ النظامِ قبلَ الليلةِ القادمةِ أنَّ التوثيقَ قد انتهى أو أنَّ rclone غيرُ هناك.
        /// </summary>
        public async Task<DriveProbeResult> TestDriveAsync(CancellationToken ct = default)
        {
            var drive = await ResolveDriveAsync();

            if (string.IsNullOrEmpty(drive.Remote))
                return new DriveProbeResult(false, drive,
                    drive.Source == "panel"
                        ? "لم تُكتبْ وجهةٌ في اللوحةِ ولم تُضبَطْ Backup__Offsite__Remote — فلا وجهةَ يُجرَّبُ عليها."
                        : "اللوحةُ فارغةٌ ومتغيّرُ البيئةِ Backup__Offsite__Remote أيضاً فارغٌ — لا وجهةَ بعدُ.");
            if (!drive.ToolFound)
                return new DriveProbeResult(false, drive,
                    $"الأداة «{drive.Tool}» ليست في مسارِ الحاويةِ؛ ثبّتْها أو مرّرْها من المضيفِ عبر ملفِ docker المرافِق.");
            if (!drive.CanPush)
                return new DriveProbeResult(false, drive, drive.Requested
                    ? "الدفعُ مشفّرٌ بالضرورة: Backup__Encryption__Enabled مطفأٌ فلا يخرجُ شيءٌ إلى الوجهةِ مهما صُحَّ التوثيق."
                    : "الرفعُ مُطفأٌ من اللوحةِ (مفتاحُ «رفعٌ دوريٌّ إلى هذه الوجهة») — الوجهةُ محفوظةٌ ولا يُدفعُ شيء.");

            var probe = BackupTempFiles.Create("drive-probe", ".txt");
            var name = Path.GetFileName(probe);
            try
            {
                await File.WriteAllTextAsync(probe, $"ShamSTC drive probe {DateTime.Now:yyyy-MM-dd HH:mm:ss}", ct);

                var push = await PushToOffsiteAsync(drive, probe, name, ct);
                if (!push.OffsiteOk)
                    return new DriveProbeResult(false, drive, push.Error ?? "لم يُدفَع ملفُ التجربة.");

                // الاسمُ لا يطابقُ نمطَ النسخِ (backup_*/keyring_*) فلا يلمسُهُ تنظيفُ الوجهةِ
                // ولو تأخّرَ الحذفُ؛ ويُحذفُ هنا صراحةً كي لا يتركَ الفحصُ قمامةً في Drive.
                var remove = await RunToolAsync(drive.Tool, ct, "deletefile", $"{drive.Remote}/{name}");
                var tail = remove.ExitCode == 0
                    ? " ومُحِيَ ملفُ التجربةِ من الوجهة."
                    : $" لكنَّ حذفَ ملفِ التجربةِ من الوجهةِ تعذّرَ ({Clean(remove.Stderr)}) فامحُهُ يدويّاً.";

                return new DriveProbeResult(true, drive,
                    $"دُفعَ {push.Size / 1024d:N1} kB إلى {drive.Remote}/{name} وبُورِطَ حجمُه من الوجهةِ نفسها{tail}");
            }
            catch (Exception ex)
            {
                return new DriveProbeResult(false, drive, ex.Message);
            }
            finally
            {
                TryDelete(probe);
            }
        }

        /// <summary>يحوّل ملف .sql إلى .sql.gz.enc ويوزّعه خارجياً حسب الإعدادات.</summary>
        public async Task<BackupRunReport> ProcessAsync(string plainPath, CancellationToken ct = default)
        {
            var at = DateTime.Now;
            // تشغيلٌ قُتلَ في منتصفِ تحقّقِ الليلةِ الماضية ترك وسيطاً مكشوفاً؛ الكسحُ هنا
            // يجعلُ النسخةَ اليوميةَ تُصلحُ أثرَ سلفِها بدلَ أن يتراكمَ في صمت.
            BackupTempFiles.SweepStale();
            var drive = await ResolveDriveAsync();
            string? encFile = null, keyRingFile = null, configFile = null, sha = null;
            var verified = false;
            var offsite = new List<BackupFileResult>();
            var localKept = 0;
            var remoteKept = 0;

            try
            {
                if (!EncryptionEnabled)
                {
                    return Remember(new BackupRunReport(at, true, Path.GetFileName(plainPath), null, null,
                        false, false, false, null, Array.Empty<BackupFileResult>(), 0, 0, null,
                        "تشفير النسخ مطفي (Backup:Encryption:Enabled=false) — النسخة محفوظة كنص صريح." +
                        (drive.Requested
                            ? " ولأن الدفعَ الخارجي مشفّرٌ بالضرورة فلم يُرفع شيءٌ إلى الوجهة رغم طلبِ الرفعِ الدوريّ."
                            : "")));
                }

                var passphrase = GetPassphrase();
                if (string.IsNullOrEmpty(passphrase))
                {
                    return Remember(new BackupRunReport(at, false, Path.GetFileName(plainPath), null, null,
                        true, false, false, null, Array.Empty<BackupFileResult>(), 0, 0,
                        "Backup:Encryption:Enabled مفعّلٌ لكن لا كلمة مرور: اضبط Backup__Encryption__Passphrase " +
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
                    configFile = await TryBundleServerConfigAsync(dir, passphrase, ct);

                    if (_configuration.GetValue("Backup:DeletePlainAfterEncrypt", false))
                    {
                        TryDelete(plainPath);
                        _logger.LogInformation("حُذف نصّ الـ .sql بعد تأكيد فتح النسخة المشفّرة");
                    }
                }

                var keep = _configuration.GetValue("Backup:EncryptedKeepCount", 30);
                localKept = PruneLocal(dir, keep);

                if (drive.CanPush && verified)
                {
                    foreach (var name in new[] { encFile, keyRingFile, configFile }.Where(n => !string.IsNullOrEmpty(n)))
                    {
                        offsite.Add(await PushToOffsiteAsync(drive, Path.Combine(dir, name!), name!, ct));
                    }
                    remoteKept = await PruneOffsiteAsync(drive, ct);
                }

                var ok = verified && offsite.All(o => o.OffsiteOk);
                var report = new BackupRunReport(
                    at, ok, Path.GetFileName(plainPath), encFile, keyRingFile,
                    true, drive.CanPush, verified, sha, offsite, localKept, remoteKept,
                    ok ? null : (offsite.FirstOrDefault(o => !o.OffsiteOk)?.Error ?? "التحقق لم يكتمل"), null,
                    configFile);
                LastRun = report;
                Log(report);
                return report;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "فشل خط النسخ الاحتياطي المشفّر");
                return Fail(at, plainPath, ex.Message, ex, drive);
            }
        }

        /// <summary>نسخة فورية بناءً على الإعدادات (يستخدمها زر `POST /api/backup/run`).</summary>
        public async Task<BackupRunReport> RunNowAsync(CancellationToken ct = default)
        {
            var plain = await _backups.CreateBackupAsync();
            return await ProcessAsync(plain, ct);
        }

        // ============================ داخلية ============================

        private BackupRunReport Fail(DateTime at, string? plainPath, string error, Exception? ex, DriveTarget drive)
        {
            var report = new BackupRunReport(
                at, false, plainPath == null ? null : Path.GetFileName(plainPath),
                null, null, EncryptionEnabled, drive.CanPush, false, null,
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

        /// <summary>
        /// حزمةُ إعدادِ المضيفِ داخلَ النسخةِ المشفّرةِ نفسها: بلا «.env» لا تُقامُ قاعدةٌ ولا
        /// يُفتحُ نفقٌ، وبلا Caddyfile لا يعرفُ أحدٌ اسمَ الموقعِ. الوسيطُ المكشوفُ يُكتبُ في
        /// المجلدِ الخاصِّ (0700) لا في مجلدِ الأرشفةِ — ملفٌّ مكشوفٌ فيه مفاتيحُ حيّةٌ بجوارَ
        /// ثلاثينَ نسخةً مشفّرةٍ يبيعُ كلَّ ما حفظَتْهُ النسخُ. لا حزمةَ بلا تشفيرٍ إطلاقاً،
        /// وفشلُها لا يُسقطُ النسخةَ: إعدادٌ ناقصٌ خيرٌ من قاعدةٍ بلا نسخة.
        /// </summary>
        private async Task<string?> TryBundleServerConfigAsync(string dir, string passphrase, CancellationToken ct)
        {
            var root = _configuration["Backup:ConfigRoot"];
            if (!_configuration.GetValue("Backup:IncludeServerConfig", true)) return null;

            var files = PickConfigFiles(root);
            if (files.Count == 0)
            {
                _logger.LogWarning(
                    "لم يُعثرْ على ملفِ إعدادٍ واحدٍ تحت {Root} — حزمةُ الإعدادِ لم تُنشأ (تُركَّبُ ملفاتُ المضيفِ هناك للقراءةِ فقطِ في docker-compose)",
                    string.IsNullOrWhiteSpace(root) ? "Backup:ConfigRoot غير مضبوط" : root);
                return null;
            }

            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var zip = BackupTempFiles.Create("config", ".zip");
            var enc = Path.Combine(dir, $"config_{stamp}.zip.gz.enc");
            try
            {
                File.Delete(zip);
                using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                {
                    foreach (var f in files)
                        archive.CreateEntryFromFile(f.Path, f.Relative, CompressionLevel.Optimal);
                }

                await BackupCrypto.EncryptFileAsync(zip, enc, passphrase, ct);
                _logger.LogInformation("حزمةُ إعدادِ المضيفِ: {Count} ملفّاً في {File}", files.Count, Path.GetFileName(enc));
                return Path.GetFileName(enc);
            }
            catch (Exception ex)
            {
                TryDelete(enc);
                _logger.LogError(ex, "فشل تغليف إعداد المضيف");
                return null;
            }
            finally
            {
                TryDelete(zip);
            }
        }

        private int PruneLocal(string dir, int keep)
        {
            if (keep <= 0) return Directory.GetFiles(dir, "*.enc").Length;
            var families = new[] { "backup_", "keyring_", "config_" };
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

        private async Task<BackupFileResult> PushToOffsiteAsync(DriveTarget drive, string localPath, string name, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(drive.Remote))
                return new BackupFileResult(name, 0, false,
                    "لا وجهة مضبوطة: اكتبها في تبويب النسخ الاحتياطي (مثال drive:shamstc-backups) أو اضبط Backup__Offsite__Remote.");
            if (!File.Exists(localPath))
                return new BackupFileResult(name, 0, false, "الملف المفقود محلياً: " + name);
            if (!drive.ToolFound)
                // من دونِ الفحصِ يستحيلُ النداءُ إلى استثناءٍ إنجليزيٍّ «Required command was not
                // found» يقرؤه المشغّلُ كأنَّ الوجهةَ معطوبةٌ لا أنَّ الأداةَ غيرُ موجودةٍ أصلاً.
                return new BackupFileResult(name, new FileInfo(localPath).Length, false,
                    $"الأداة «{drive.Tool}» ليست في مسارِ الحاويةِ — ثبّتْها في الصورةِ أو مرّرْها من المضيفِ عبر ملفِ docker المرافِق.");

            var tool = drive.Tool;
            var target = $"{drive.Remote}/{name}";
            try
            {
                var copy = await RunToolAsync(tool, ct, "copyto", localPath, target);
                if (copy.ExitCode != 0)
                    return new BackupFileResult(name, new FileInfo(localPath).Length, false,
                        $"rclone copyto فشل ({copy.ExitCode}): {Clean(copy.Stderr)}");

                var ls = await RunToolAsync(tool, ct, "lsjson", "--files-only", "--hash", target);
                if (ls.ExitCode != 0)
                {
                    // إصدارٌ لا يعرفُ --hash؟ يُعادُ السؤالُ بلا الرايةِ، فإنْ رُئيَ الملفُ بلا بصمةٍ
                    // فالحكمُ «غيرُ موثَّقٍ» لا «ناجحٌ»: الحجمُ وحدهُ يقولُ إنَّ هنا ملفاً
                    // بطولٍ ما، لا أنَّ فيهِ نسختَك.
                    ls = await RunToolAsync(tool, ct, "lsjson", "--files-only", target);
                    if (ls.ExitCode != 0)
                        return new BackupFileResult(name, new FileInfo(localPath).Length, false,
                            $"rclone lsjson فشل ({ls.ExitCode}): {Clean(ls.Stderr)}");
                }

                var localSize = new FileInfo(localPath).Length;
                var localMd5 = await Md5FileAsync(localPath, ct);
                var verdict = OffsiteVerdict(ls.Stdout, localSize, localMd5);
                return new BackupFileResult(name, localSize, verdict.Ok, verdict.Error);
            }
            catch (Exception ex)
            {
                return new BackupFileResult(name, 0, false, ex.Message);
            }
        }

        /// <summary>
        /// الحكمُ على ما رأتْهُ الوجهةُ بعدَ الرفع: لا يكفي أن يُعرَضَ اسمٌ، فملفٌ بطولٍ
        /// ما ليس نسختَك. البصمةُ تُقارنُ هنا لا هناك، لأنَّ «رُفعَتْ ولم تُقرأْ» هي
        /// الكذبةُ التي تجعلُ المشغّلَ ينامُ ونسخةُ Drive مبتورةٌ في الحضيض.
        /// الدالةُ صافيةٌ لأنَّ الإثباتَ بلا rclone لا يكونُ إلا على مخرَجِهِ حرفيّاً.
        /// </summary>
        internal static (bool Ok, string? Error) OffsiteVerdict(string lsjsonStdout, long localSize, string localMd5)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(lsjsonStdout);
            }
            catch (JsonException)
            {
                return (false, "مخرَجُ الوجهةِ ليس JSON مقروءاً: لا يُثبتُ الرفعَ شيءٌ هنا.");
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
                    return (false, "الوجهة لا تعرض الملف بعد الرفع.");

                var first = root[0];
                var remoteSize = first.TryGetProperty("Size", out var s) ? s.GetInt64() : -1;
                if (remoteSize != localSize)
                    return (false, $"حجم الوجهة {remoteSize} لا يساوي الحجم المحلي {localSize}.");

                var remoteMd5 = RemoteMd5(first);
                if (string.IsNullOrWhiteSpace(remoteMd5))
                    return (false,
                        "الملفُ في الوجهةِ بلا بصمةٍ تُقرأ، فالحجمُ وحدَهُ لا يُثبتُ المحتوى: لا تُعلَّم النسخةُ مرفوعةً موثَّقة.");

                if (!string.Equals(localMd5, remoteMd5, StringComparison.OrdinalIgnoreCase))
                    return (false,
                        $"بصمةُ الوجهة {remoteMd5} لا تطابقُ البصمةَ المحلية {localMd5}: الرفعُ ناقصٌ أو مُعدَّل.");

                return (true, null);
            }
        }

        /// <summary>
        /// بصمةُ MD5 كما تُخرِجُها rclone: `--hash` يضعُها في `Hashes.md5`، والإصداراتُ
        /// القديمةُ تعطيها في `Md5` العاريةِ. الحقلانِ يُقرَآنِ لأنَّ شكلَ الجوابِ ليس قرارَنا
        /// — أمّا أن يُعلَّمَ الرفعُ موثَّقاً ببصمةٍ لم تُقرَأْ فليس اختلافاً في الشكلِ بل
        /// كذبةٌ في الحكمِ، لذا يبقى الغيابُ فيهما «غيرَ موثَّقٍ».
        /// </summary>
        private static string? RemoteMd5(JsonElement entry)
        {
            if (entry.ValueKind != JsonValueKind.Object)
                return null;
            if (entry.TryGetProperty("Hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Object)
            {
                var fromHashes = StringProperty(hashes, "md5");
                if (fromHashes is not null)
                    return fromHashes;
            }
            return StringProperty(entry, "Md5");
        }

        private static string? StringProperty(JsonElement obj, string name)
        {
            foreach (var property in obj.EnumerateObject())
            {
                if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) ||
                    property.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }
                var value = property.Value.GetString();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
            return null;
        }

        private async Task<int> PruneOffsiteAsync(DriveTarget drive, CancellationToken ct)
        {
            var remote = drive.Remote;
            var keep = drive.KeepCount;
            if (string.IsNullOrEmpty(remote) || keep <= 0) return 0;
            var tool = drive.Tool;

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
            foreach (var family in new[] { "backup_", "keyring_", "config_" })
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

        /// <summary>
        /// بصمةُ MD5 للملفِ المحليِّ كما تُعطيها Drive: القراءةُ تياراً لا مرّةً واحدة،
        /// فنسخةُ قاعدةٍ بحدودِ الغيغابايت لا تُحمَلُ في الذاكرةِ لتُقاس.
        /// </summary>
        private static async Task<string> Md5FileAsync(string path, CancellationToken ct)
        {
            using var md5 = System.Security.Cryptography.MD5.Create();
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = await md5.ComputeHashAsync(fs, ct);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        /// <summary>
        /// هل تُرى الأداةُ في مسارِ التنفيذِ الآن؟ السؤالُ يُجابُ بـ File.Exists لا بتشغيلِ
        /// «--version»: نسخةُ الاحتياطِ تُنادى في حاويةٍ قد لا فيها rclone أصلاً، والانتظارُ
        /// حتى انهيارِ العمليةِ يجعلُ «الوجهةُ معطوبةٌ» كذباً — العطبُ هنا في الأداةِ لا في Drive.
        /// </summary>
        private static bool ToolOnPath(string tool)
        {
            if (string.IsNullOrWhiteSpace(tool)) return false;
            if (tool.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) >= 0)
                return File.Exists(tool);

            var extensions = OperatingSystem.IsWindows()
                ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT;.COM").Split(';')
                : new[] { "" };

            foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(directory)) continue;
                foreach (var extension in extensions)
                {
                    try
                    {
                        if (File.Exists(Path.Combine(directory.Trim('"'), tool + extension))) return true;
                    }
                    catch { /* مسارٌ في البيئةِ غيرُ صالحٍ للقراءةِ */ }
                }
            }
            return false;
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
