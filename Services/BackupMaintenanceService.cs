using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// النسخ الاحتياطي المجدول: نسخة كل 24 ساعة + حذف الأقدم من مدة الاحتفاظ،
    /// ثم تحويلها إلى حزمة مشفّرة ودفعها خارجياً حسب إعدادات EncryptedBackupService.
    /// (الدالة CleanOldBackupsAsync كانت مكتوبة ولا يستدعيها أي مكان، فلا كانت النسخ تتنظف.)
    /// </summary>
    public class BackupMaintenanceService : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

        private readonly BackupService _backups;
        private readonly EncryptedBackupService _pipeline;
        private readonly IConfiguration _configuration;
        private readonly ILogger<BackupMaintenanceService> _logger;

        public BackupMaintenanceService(
            BackupService backups,
            EncryptedBackupService pipeline,
            IConfiguration configuration,
            ILogger<BackupMaintenanceService> logger)
        {
            _backups = backups;
            _pipeline = pipeline;
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var createDaily = _configuration.GetValue("Backup:CreateDaily", true);
            // إعادة إقلاع الحاوية كانت تولّد نسخة جديدة فوراً وتزحم المجلد
            var minIntervalHours = _configuration.GetValue("Backup:MinIntervalHours", 20);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (createDaily)
                    {
                        if (IsFresh(minIntervalHours))
                        {
                            _logger.LogInformation("تخطي نسخة مجدولة: أحدث نسخة عمرها أقل من {Hours} ساعة",
                                minIntervalHours);
                        }
                        else
                        {
                            var path = await _backups.CreateBackupAsync();
                            _logger.LogInformation("نسخة احتياطية مجدولة محفوظة في {Path}", path);
                            await _pipeline.ProcessAsync(path, stoppingToken);
                        }
                    }

                    // التنظيفُ بعدَ الإنشاءِ لا قبلَه: دورةٌ تُقلّصُ النسخَ ثم يفشلُ
                    // mysqldumpُ تترككَ بأقلِّ مما كانَت، ولا نسخةَ جديدةَ تُعوّضُ ما مَضى.
                    var removed = await _backups.CleanOldBackupsAsync();
                    if (removed > 0)
                        _logger.LogInformation("احتفاظُ النسخ: حُذف {Count} ملفٍ تجاوز المدّة", removed);
                }
                catch (Exception ex)
                {
                    // لا يجوز أن تُسقط مشكلة نسخة احتياطية بقية التطبيق
                    _logger.LogError(ex, "فشل إجراء النسخ الاحتياطي المجدول");
                }

                try
                {
                    await Task.Delay(Interval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private bool IsFresh(double minIntervalHours)
        {
            if (minIntervalHours <= 0 || !Directory.Exists(_backups.BackupDirectory)) return false;
            var cutoff = DateTime.UtcNow.AddHours(-minIntervalHours);
            return Directory.GetFiles(_backups.BackupDirectory, "backup_*")
                .Any(f => File.GetLastWriteTimeUtc(f) > cutoff);
        }
    }
}
