using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using ISPSystem.Helpers;
using ISPSystem.Services;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using System;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/backup")]
    [Authorize(Policy = "Staff")]
    // سمةُ الدورِ لا تُرى من شاشةِ الصلاحياتِ: صارتِ البوابةُ برمزِ الكتالوجِ، والرمزُ
    // ممنوحٌ للإدارةِ وحدَها في القوالبِ — فمَن يعبرُ اليومَ هو مَن كانَ يعبرُ بالأمسِ.
    [HasPermission("backup.manage")]
    public class BackupController : ControllerBase
    {
        private readonly BackupService _backupService;
        private readonly EncryptedBackupService _pipeline;
        private readonly SystemSettingService _settings;
        private readonly IConfiguration _config;

        public BackupController(BackupService backupService, EncryptedBackupService pipeline,
            SystemSettingService settings, IConfiguration config)
        {
            _backupService = backupService;
            _pipeline = pipeline;
            _settings = settings;
            _config = config;
        }

        /// <summary>حالة خط النسخ: الإعدادات الفعّالة وآخر تشغيل — حتى لا تكون النسخة عمياء.</summary>
        [HttpGet("status")]
        public async Task<IActionResult> Status()
        {
            var last = _pipeline.LastRun;
            var drive = await _pipeline.ResolveDriveAsync();
            return Ok(ApiResponse<object>.Ok(new
            {
                encryptionEnabled = _pipeline.EncryptionEnabled,
                offsiteEnabled = drive.CanPush,
                offsiteRequested = drive.Requested,
                // الحالةُ باسمها: وجهٌ أخضرُ لا يعني أن في Drive شيئاً.
                offsiteState = _pipeline.StateFor(drive),
                offsiteSource = drive.Source,
                backupDirectory = _backupService.BackupDirectory,
                retentionDays = _backupService.RetentionDays,
                last = last == null ? null : new
                {
                    last.At,
                    last.Success,
                    last.PlainFile,
                    last.EncryptedFile,
                    last.KeyRingFile,
                    last.Verified,
                    last.Sha256,
                    last.LocalKept,
                    last.RemoteKept,
                    last.Error,
                    last.Note,
                    last.ConfigFile,
                    offsite = last.Offsite.Select(o => new { o.Name, o.Size, o.OffsiteOk, o.Error })
                },
                // ما سيُدفعُ الليلةَ فعلاً من إعدادِ المضيفِ — لا ما يُفترضُ أنَّه هناك:
                // قائمةٌ فارغةٌ معنى آخرُ تماماً من «الحزمةُ مُعطّلة».
                serverConfig = new
                {
                    enabled = _config.GetValue("Backup:IncludeServerConfig", true),
                    root = _config["Backup:ConfigRoot"] ?? "",
                    files = EncryptedBackupService.PickConfigFiles(_config["Backup:ConfigRoot"])
                        .Select(f => new { f.Relative, f.Bytes }).ToList(),
                }
            }));
        }

        /// <summary>
        /// وجهةُ Google Drive كما هي الآن: ما كُتبَ في اللوحةِ، وما تبقّى من متغيّراتِ
        /// البيئةِ خلفَهُ، وأيُّهما يحكمُ — فالشاشةُ التي تعرضُ «البيئةَ» بينما اللوحةُ
        /// قد كتبتْ وجهةً أخرى هي شاشةٌ تكذبُ على صاحبِها.
        /// </summary>
        [HttpGet("drive")]
        public async Task<IActionResult> Drive()
        {
            var drive = await _pipeline.ResolveDriveAsync();
            return Ok(ApiResponse<object>.Ok(new
            {
                panelRemote = await _settings.GetStringAsync(EncryptedBackupService.DriveRemoteKey, ""),
                panelEnabled = await _settings.GetBoolAsync(EncryptedBackupService.DriveEnabledKey, true),
                remote = drive.Remote,
                source = drive.Source,
                requested = drive.Requested,
                canPush = drive.CanPush,
                state = _pipeline.StateFor(drive),
                tool = drive.Tool,
                toolFound = drive.ToolFound,
                keepCount = drive.KeepCount,
                encryptionEnabled = _pipeline.EncryptionEnabled,
                env = new
                {
                    enabled = _config.GetValue("Backup:Offsite:Enabled", false),
                    remote = _config["Backup:Offsite:Remote"] ?? "",
                },
            }));
        }

        /// <summary>
        /// تجربةٌ حيّةٌ على الوجهةِ بملفٍ وسطيٍّ لا نسخةً حقيقية: يُدفَعُ وتُراجَعُ بصمتُه
        /// ثمَّ يُمحى. لا يلمسُ القاعدةَ ولا مجلدَ النسخِ، فيُستعملُ متى شاءَ المديرُ.
        /// </summary>
        [HttpPost("drive/test")]
        public async Task<IActionResult> TestDrive()
        {
            var probe = await _pipeline.TestDriveAsync();
            return Ok(ApiResponse<object>.Ok(new
            {
                ok = probe.Ok,
                remote = probe.Target.Remote,
                source = probe.Target.Source,
                toolFound = probe.Target.ToolFound,
                state = _pipeline.StateFor(probe.Target),
                message = probe.Message,
            }, probe.Ok ? "نجحت التجربةُ على الوجهة." : "لم تنجح التجربةُ — والسببُ مكتوبٌ في الرسالة."));
        }

        /// <summary>نسخة فورية الآن حسب الإعدادات (dump ← تشفير ← تحقق ← دفع خارجي).</summary>
        [HttpPost("run")]
        public async Task<IActionResult> RunNow()
        {
            try
            {
                var report = await _pipeline.RunNowAsync();
                return report.Success
                    ? Ok(ApiResponse<object>.Ok(report, "اكتملت النسخة الاحتياطية"))
                    : StatusCode(500, ApiResponse<object>.Fail(report.Error ?? "فشلت النسخة الاحتياطية"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// إثبات أن النسخة تُفتح فعلاً: يفكّ التشفير في ملف مؤقت ويقارن البصمة ثم يحذفه.
        /// لا يمسّ قاعدة البيانات.
        /// </summary>
        [HttpPost("verify/{fileName}")]
        public async Task<IActionResult> Verify(string fileName)
        {
            var filePath = ResolveInBackupFolder(fileName);
            if (filePath == null)
                return BadRequest(ApiResponse<string>.Fail("اسم ملف غير صالح أو خارج مجلد النسخ."));
            if (!System.IO.File.Exists(filePath))
                return NotFound(ApiResponse<string>.Fail("الملف غير موجود في السيرفر"));

            // المفتَّحُ للتحقّقِ نصٌّ صريحٌ كلّه، فمكانُه الوسيطُ الخاصُّ لا جوارُ الأرشيف:
            // اسمُ «.verify_» لا تلتقطُه كنسةٌ ولا يعرضُه «/list»، فقتلٌ في منتصفِ التحقّقِ
            // كانَ يتركُ كلماتِ سرِّ المشتركين كلِّها في /app/Backups بلا شاهدٍ إلى الأبد.
            var probe = BackupTempFiles.Create("verify", ".sql");
            try
            {
                var passphrase = PassphraseOrThrow();
                await ISPSystem.Services.BackupCrypto.DecryptFileAsync(filePath, probe, passphrase);
                var sha = await ISPSystem.Services.BackupCrypto.Sha256FileAsync(probe);
                var info = new FileInfo(filePath);
                return Ok(ApiResponse<object>.Ok(new
                {
                    file = Path.GetFileName(filePath),
                    size = info.Length,
                    restoredSha256 = sha,
                    restoredBytes = new FileInfo(probe).Length,
                    message = "النسخة تُفتح وسليمة."
                }));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر فتح النسخة: " + ex.Message));
            }
            finally
            {
                if (System.IO.File.Exists(probe)) System.IO.File.Delete(probe);
            }
        }

        /// <summary>استعادة من ملف مشفّر (.enc) يرفعه الأدمن — يفكّ محلياً ثم يمرر لـ mysql.</summary>
        [HttpPost("restore-encrypted")]
        public async Task<IActionResult> RestoreEncrypted(IFormFile file)
        {
            if (file == null || file.Length == 0)
                return BadRequest(ApiResponse<string>.Fail("الملف غير موجود أو فارغ"));

            var tempEnc = BackupTempFiles.Create("restore", ".enc");
            var tempSql = BackupTempFiles.Create("restore", ".sql");
            try
            {
                await using (var stream = System.IO.File.Create(tempEnc))
                {
                    await file.CopyToAsync(stream);
                }

                await ISPSystem.Services.BackupCrypto.DecryptFileAsync(tempEnc, tempSql, PassphraseOrThrow());
                var result = await _backupService.RestoreBackupAsync(tempSql);
                return Ok(ApiResponse<string>.Ok(result));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            finally
            {
                foreach (var p in new[] { tempEnc, tempSql })
                    if (System.IO.File.Exists(p)) System.IO.File.Delete(p);
            }
        }

        private string PassphraseOrThrow()
        {
            var passphrase = _pipeline.TryGetPassphrase();
            if (string.IsNullOrWhiteSpace(passphrase))
                throw new Exception("لا كلمة مرور تشفير مضبوطة: اضبط Backup__Encryption__Passphrase أو Backup__Encryption__PassphraseFile.");
            return passphrase;
        }

        /// <summary>يُعيد المسار فقط إذا بقي داخل مجلد النسخ بعد تنقية الاسم.</summary>
        private string ResolveInBackupFolder(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            var safe = Path.GetFileName(fileName);
            var root = Path.GetFullPath(_backupService.BackupDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var candidate = Path.GetFullPath(Path.Combine(root, safe));
            return candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? candidate
                : null;
        }

        // 💾 إنشاء نسخة احتياطية جديدة وتحميلها فوراً
        [HttpPost("create")]
        public async Task<IActionResult> CreateBackup()
        {
            // هذه نسخةٌ للتنزيل لا للأرشفة: تُولَّد في ملفٍ مؤقتٍ يُمسح بأوّل إغلاق،
            // فمسارُ الزرِّ لم يكن يشفي كـ«run» ولا يحترم BACKUP_ENCRYPT/DELETE_PLAIN،
            // وكان يترك كلَّ كلمات سرِّ المشتركين نصّاً صريحاً في /app/Backups.
            // للنسخة التي تُحفظ واسترجاعُها لاحقاً استعمل «POST /api/backup/run».
            var tempDir = BackupTempFiles.Directory;
            string filePath = null;
            try
            {
                BackupTempFiles.SweepStale();
                filePath = await _backupService.CreateBackupAsync(tempDir);

                if (!System.IO.File.Exists(filePath))
                    return BadRequest(ApiResponse<string>.Fail("فشل توليد ملف النسخة الاحتياطية."));

                var fileName = Path.GetFileName(filePath);

                // 🚀 تحسين: استخدام FileStream بدلاً من ReadAllBytesAsync لتوفير الذاكرة ومنع قفل الملف
                var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    81920, FileOptions.DeleteOnClose);
                return File(fileStream, "application/octet-stream", fileName);
            }
            catch (Exception ex)
            {
                if (filePath != null && System.IO.File.Exists(filePath))
                {
                    try { System.IO.File.Delete(filePath); } catch { /* ملفٌ مؤقت */ }
                }
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // 🔄 استعادة نسخة احتياطية مرفوعة من الـ Frontend
        [HttpPost("restore")]
        public async Task<IActionResult> RestoreBackup(IFormFile file)
        {
            if (file == null || file.Length == 0)
                return BadRequest(ApiResponse<string>.Fail("الملف غير موجود أو فارغ"));

            // الاستعادةُ الفاشلةُ هي الغالبُ مع دفقٍ تالف: كانَ الحذفُ بعدَ النجاحِ وحدَه،
            // فيبقى دفقُ كلماتِ سرِّ المشتركين كلِّها ملفّاً في /tmp بلا صاحبٍ ولا ذكر.
            var tempPath = BackupTempFiles.Create("restore", ".sql");
            try
            {
                await using (var stream = System.IO.File.Create(tempPath))
                {
                    await file.CopyToAsync(stream);
                }

                var result = await _backupService.RestoreBackupAsync(tempPath);
                return Ok(ApiResponse<string>.Ok(result));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            finally
            {
                if (System.IO.File.Exists(tempPath)) System.IO.File.Delete(tempPath);
            }
        }

        // 📋 عرض قائمة الملفات المتوفرة في مجلد النسخ (نصّ .sql وحزم .enc المشفّرة)
        [HttpGet("list")]
        public IActionResult ListBackups()
        {
            try
            {
                // كان يقرأ من المجلد الافتراضي فقط، فيخفي الملفات حين يُضبط Backup:Directory
                var backupPath = _backupService.BackupDirectory;
                if (!Directory.Exists(backupPath))
                    Directory.CreateDirectory(backupPath);

                var files = Directory.GetFiles(backupPath)
                    .Where(f =>
                    {
                        var n = Path.GetFileName(f);
                        return n.StartsWith("backup_", StringComparison.OrdinalIgnoreCase)
                            || n.StartsWith("keyring_", StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderByDescending(f => System.IO.File.GetLastWriteTimeUtc(f))
                    .ToList();

                var backups = files.Select(f =>
                {
                    var fileInfo = new FileInfo(f);
                    return (object)new
                    {
                        Name = fileInfo.Name,
                        Size = fileInfo.Length,
                        CreatedAt = fileInfo.CreationTime,
                        ModifiedAt = fileInfo.LastWriteTime,
                        Encrypted = fileInfo.Name.EndsWith(".enc", StringComparison.OrdinalIgnoreCase),
                        Restorable = !fileInfo.Name.EndsWith(".enc", StringComparison.OrdinalIgnoreCase)
                    };
                }).ToList();

                return Ok(ApiResponse<object>.Ok(backups));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // ⬇️ تحميل ملف باكاب محدد من القائمة باسمه
        [HttpGet("download/{fileName}")]
        public IActionResult DownloadBackup(string fileName)
        {
            try
            {
                if (string.IsNullOrEmpty(fileName))
                    return BadRequest(ApiResponse<string>.Fail("اسم الملف مطلوب"));

                // الحماية من هجمات الـ Path Traversal: لا مسار خارج مجلد النسخ إطلاقاً
                var safeFileName = Path.GetFileName(fileName);
                var filePath = ResolveInBackupFolder(safeFileName);
                if (filePath == null)
                    return BadRequest(ApiResponse<string>.Fail("اسم ملف غير صالح."));

                if (!System.IO.File.Exists(filePath))
                    return NotFound(ApiResponse<string>.Fail("الملف المطلوب غير موجود في السيرفر"));

                // 🚀 بث الملف عبر الـ Stream لضمان الاستقرار مع الملفات الضخمة
                var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                return File(fileStream, "application/octet-stream", safeFileName);
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}