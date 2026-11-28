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

            if (_pipeline.EncryptionEnabled && last != null && !last.Success)
                return Task.FromResult(HealthCheckResult.Unhealthy(
                    $"آخر تشغيل نسخ فشل: {last.Error}", data: data));

            return Task.FromResult(HealthCheckResult.Healthy("النسخ ضمن العمر المقبول.", data: data));
        }
    }
}
