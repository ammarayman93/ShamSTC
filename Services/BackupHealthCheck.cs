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

        /// <summary>
        /// عمرُ النسخةِ يُقرأُ من ساعتينٍ لا من واحدة: وقتُ كتابةِ القرصِ يُخدَعُ بنسخِ ملفٍ
        /// قديمٍ إلى المجلدِ — استعادةٌ يدويّةٌ أو نقلٌ بالناسخِ — فيَتجدّدُ ختمُ القرصِ ويخضرُ
        /// الفحصُ فوقَ نسخةٍ عمرُها أسبوع. ختمُ الاسمِ يُفهمُ بالتوقيتِ المحليِّ للكاتِبِ، وهو
        /// توقيتُ هذه الحاويةِ عندَ القراءةِ، فلا يُدخلُ انحرافُ المنطقةِ بينَ الساعتين.
        /// ملفٌ أُعيدتْ تسميتُهُ فلا ختمَ في اسمِهِ يبقى على وقتِ القرصِ وحدَه.
        /// </summary>
        private static TimeSpan AgeOfNewestCopy(string path)
        {
            var fromDisk = DateTime.UtcNow - File.GetLastWriteTimeUtc(path);
            var stamped = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(path), @"\d{8}_\d{6}");
            if (!stamped.Success || !DateTime.TryParseExact(stamped.Value, "yyyyMMdd_HHmmss",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var writtenAt))
                return fromDisk;

            var fromName = DateTime.UtcNow - writtenAt.ToUniversalTime();
            return fromName > fromDisk ? fromName : fromDisk;
        }

        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            var maxAgeHours = _configuration.GetValue("Backup:HealthMaxAgeHours", 36);

            if (!_configuration.GetValue("Backup:CreateDaily", true))
                return HealthCheckResult.Healthy(
                    "النسخ المجدول مطفي (Backup:CreateDaily=false) — لا يُتوقّع ملفات جديدة.");

            var files = !Directory.Exists(_backups.BackupDirectory)
                ? Array.Empty<string>()
                : Directory.GetFiles(_backups.BackupDirectory);

            // الصحةُ تسألُ عن نسخةِ قاعدةٍ لا عن أيِّ ملفٍ في المجلد: ملفُ حلقةِ المفاتيحِ
            // — وحتى الفارغُ منهُ — كان يُقرّ «Healthy» بينما قاعدةُ اليومِ لم تُنسخْ قط.
            static bool IsDatabaseCopy(string name) =>
                name.StartsWith("backup_", StringComparison.OrdinalIgnoreCase) &&
                (name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ||
                 name.EndsWith(".sql.gz", StringComparison.OrdinalIgnoreCase) ||
                 name.EndsWith(".sql.gz.enc", StringComparison.OrdinalIgnoreCase));

            var copies = files.Select(Path.GetFileName)
                .Where(IsDatabaseCopy)
                .ToList();

            if (copies.Count == 0)
            {
                var shadow = files.FirstOrDefault(f =>
                    Path.GetFileName(f).StartsWith("keyring_", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(f).StartsWith("config_", StringComparison.OrdinalIgnoreCase));
                return shadow != null
                    ? HealthCheckResult.Unhealthy(
                        $"لا نسخةَ قاعدةٍ في المجلدِ — الموجودُ ملفاتُ مفاتيحَ وإعدادٍ فقط (أحدثُها {Path.GetFileName(shadow)}).")
                    : HealthCheckResult.Unhealthy("لا توجد أي نسخة احتياطية في مجلد النسخ.");
            }

            var newest = files
                .Where(f => IsDatabaseCopy(Path.GetFileName(f)))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .First();

            if (new FileInfo(newest).Length == 0)
            {
                // صفرُ بايتٍ لا يُستعادُ منه شيء، والوجهةُ تُقرأُ هنا أيضاً: مشغّلٌ يرى
                // نسخةً صفريةً بلا ذكرٍ للدفعِ الخارجي يفتّشُ عن السبب في مكانٍ خطأ.
                var empty = await _pipeline.GetOffsiteStateAsync();
                return HealthCheckResult.Unhealthy(
                    $"أحدثُ نسخةِ قاعدةٍ ({Path.GetFileName(newest)}) بحجمِ صفر: الكاتِبُ تعطلَ قبلَ أن يكتبَ، ولا شيءَ يُستعادُ هنا.",
                    data: new System.Collections.Generic.Dictionary<string, object>
                    {
                        ["file"] = Path.GetFileName(newest),
                        ["sizeMb"] = 0d,
                        ["offsite"] = empty,
                    });
            }

            var age = AgeOfNewestCopy(newest);
            var data = new System.Collections.Generic.Dictionary<string, object>
            {
                ["file"] = Path.GetFileName(newest),
                ["ageHours"] = Math.Round(age.TotalHours, 1),
                ["sizeMb"] = Math.Round(new FileInfo(newest).Length / 1024d / 1024d, 1),
            };

            // الحالةُ تُقرأُ من الدالةِ لا من خاصيةٍ: وجهةُ تبويبِ النسخِ تُخزَّنُ في القاعدةِ
            // بعدَ الإقلاعِ، وخاصيةٌ لا تنتظرُها تقولُ «مطفأٌ» عن رفعٍ مضبوطٌ أمامَ المديرِ.
            // وتُقرأُ قبلَ أيِّ فرعٍ لأنَّ كلَّ رسالةٍ يجبُ أن تحملَها: الشاشةُ تعرضُ offsite
            // في الحالاتِ كلِّها، ففرعٌ يُجريها بعدَ الفروعِ يحرمُ المشغّلَ من السببِ.
            var offsite = await _pipeline.GetOffsiteStateAsync();
            data["offsite"] = offsite;

            var last = _pipeline.LastRun;
            if (last != null)
            {
                data["lastRun"] = last.At.ToString("yyyy-MM-dd HH:mm");
                data["encrypted"] = last.EncryptedFile ?? "—";
                data["verified"] = last.Verified;
                if (last.Error != null) data["error"] = last.Error;
            }

            // التشفيرُ مُشعَلٌ والأحدثُ نصٌّ صريحٌ: خطُّ التشفيرِ لم يُنتجْ ملفاً، فالذي في
            // المجلدِ dumpٌ يُقرأُ بمحررٍ — وإعلانُ الصحةِ فوقَهُ يطمئنُ المشغّلَ إلى غيرِ ما هو.
            if (_pipeline.EncryptionEnabled && !newest.EndsWith(".enc", StringComparison.OrdinalIgnoreCase))
                return HealthCheckResult.Degraded(
                    $"التشفيرُ مُشعَلٌ وأحدثُ نسخةِ قاعدةٍ ({Path.GetFileName(newest)}) غيرُ مشفّرةٍ: لم يُنتج خطُّ التشفيرِ ملفاً في المجلد.",
                    data: data);

            if (age > TimeSpan.FromHours(maxAgeHours))
                return HealthCheckResult.Unhealthy(
                    $"أحدث نسخة عمرها {Math.Round(age.TotalHours, 1)} ساعة (السقف {maxAgeHours}).", data: data);

            // النسخُ المحليُّ ضمن العمرِ والوجهةُ الخارجيةَ صمّاء: السقفُ الزمنيُّ لا يسأل
            // هل خرجتْ نسخةٌ فعلاً، فبلا هذه القراءة يبدو Healthy لمن لا يجد شيئاً في Drive.
            if (offsite == "blocked-no-encryption")
                return HealthCheckResult.Degraded(
                    "طُلب الرفعُ الخارجيُّ (من اللوحةِ أو Backup:Offsite:Enabled) لكن التشفيرَ مطفأ — لا يُرفع شيءٌ إلى الوجهة إطلاقاً.", data: data);
            if (offsite == "waiting")
                return HealthCheckResult.Degraded(
                    "الدفعُ الخارجي مضبوطٌ ولم يعمل خطُّ النسخ منذ هذا الإقلاع — لا دليلَ بعدُ على نسخةٍ في الوجهة.", data: data);
            if (offsite == "failing")
                return HealthCheckResult.Unhealthy(
                    $"الدفعُ الخارجي مطلوبٌ ولا يتمّ: {last?.Error ?? "لم تُدفع أيُّ نسخةٍ إلى الوجهة في آخر تشغيل."}", data: data);

            if (_pipeline.EncryptionEnabled && last != null && !last.Success)
                return HealthCheckResult.Unhealthy(
                    $"آخر تشغيل نسخ فشل: {last.Error}", data: data);

            var tail = offsite == "pushing" ? " والدفعُ الخارجي مؤكَّدٌ في آخر تشغيل." : "";
            return HealthCheckResult.Healthy("النسخ ضمن العمر المقبول." + tail, data: data);
        }
    }
}
