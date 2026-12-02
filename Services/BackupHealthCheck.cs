using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ISPSystem.Services
{
    /// <summary>
    /// فحص صحة النسخ الاحتياطي: أهم نقطة صمّاء في أي نظام نسخ هي أن لا أحد يعرف أنها توقفت.
    /// يعرض عمر أحدث نسخة وحالة آخر تشغيل، ويصير unhealthy عند التوقف أو فشل التشفير/الدفع.
    /// </summary>
    public class BackupHealthCheck : IHealthCheck
    {
        private readonly EncryptedBackupService _pipeline;
        private readonly BackupService _backups;
        private readonly IConfiguration _configuration;

        public BackupHealthCheck(EncryptedBackupService pipeline, BackupService backups, IConfiguration configuration)
        {
            _pipeline = pipeline;
            _backups = backups;
            _configuration = configuration;
        }

        public Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            var maxAgeHours = _configuration.GetValue("Backup:HealthMaxAgeHours", 36);

            if (!_configuration.GetValue("Backup:CreateDaily", true))
                return Task.FromResult(HealthCheckResult.Healthy(
                    "النسخ المجدول مطفي (Backup:CreateDaily=false) — لا يُتوقّع ملفات جديدة."));

            var newest = !Directory.Exists(_backups.BackupDirectory)
                ? null
                : Directory.GetFiles(_backups.BackupDirectory)
                    .Where(f => Path.GetFileName(f).StartsWith("backup_", StringComparison.OrdinalIgnoreCase)
                                || Path.GetFileName(f).StartsWith("keyring_", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();

            if (newest == null)
                return Task.FromResult(HealthCheckResult.Unhealthy("لا توجد أي نسخة احتياطية في مجلد النسخ."));

            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(newest);
            var data = new System.Collections.Generic.Dictionary<string, object>
            {
                ["file"] = Path.GetFileName(newest),
                ["ageHours"] = Math.Round(age.TotalHours, 1),
                ["sizeMb"] = Math.Round(new FileInfo(newest).Length / 1024d / 1024d, 1),
            };

            var last = _pipeline.LastRun;
            if (last != null)
            {
                data["lastRun"] = last.At.ToString("yyyy-MM-dd HH:mm");
                data["encrypted"] = last.EncryptedFile ?? "—";
                data["verified"] = last.Verified;
                if (last.Error != null) data["error"] = last.Error;
            }

            if (age > TimeSpan.FromHours(maxAgeHours))
                return Task.FromResult(HealthCheckResult.Unhealthy(
                    $"أحدث نسخة عمرها {Math.Round(age.TotalHours, 1)} ساعة (السقف {maxAgeHours}).", data: data));

            // النسخُ المحليُّ ضمن العمرِ والوجهةُ الخارجيةَ صمّاء: السقفُ الزمنيُّ لا يسأل
            // هل خرجتْ نسخةٌ فعلاً، ف بلا هذه القراءة يبدو Healthy لمن لا يجد شيئاً في Drive.
            var offsite = _pipeline.OffsiteState;
            data["offsite"] = offsite;
            if (offsite == "blocked-no-encryption")
                return Task.FromResult(HealthCheckResult.Degraded(
                    "طُلب الدفعُ الخارجي (Backup:Offsite:Enabled=true) لكن التشفيرَ مطفأ — لا يُرفع شيءٌ إلى الوجهة إطلاقاً.", data: data));
            if (offsite == "waiting")
                return Task.FromResult(HealthCheckResult.Degraded(
                    "الدفعُ الخارجي مضبوطٌ ولم يعمل خطُّ النسخ منذ هذا الإقلاع — لا دليلَ بعدُ على نسخةٍ في الوجهة.", data: data));
            if (offsite == "failing")
                return Task.FromResult(HealthCheckResult.Unhealthy(
                    $"الدفعُ الخارجي مطلوبٌ ولا يتمّ: {last?.Error ?? "لم تُدفع أيُّ نسخةٍ إلى الوجهة في آخر تشغيل."}", data: data));

            if (_pipeline.EncryptionEnabled && last != null && !last.Success)
                return Task.FromResult(HealthCheckResult.Unhealthy(
                    $"آخر تشغيل نسخ فشل: {last.Error}", data: data));

            var tail = offsite == "pushing" ? " والدفعُ الخارجي مؤكَّدٌ في آخر تشغيل." : "";
            return Task.FromResult(HealthCheckResult.Healthy("النسخ ضمن العمر المقبول." + tail, data: data));
        }
    }
}
