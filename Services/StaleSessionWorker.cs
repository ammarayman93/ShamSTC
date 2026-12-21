using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// حلقةُ الجلساتِ البائتةِ كلَّ عشرِ دقائقَ (#256 — البندُ 2.6).
    ///
    /// البابُ الأولُ Enabled يقرّرُ هل تُقرَأُ الدورةُ؛ والثاني AutoClose يقرّرُ هل تمدُّ اليدُ
    /// وتُغلِقُ أسطرَ radacct أو تقفُ عندَ الجردِ. كلاهما مطفأٌ افتراضياً لأنَّ ما خلفَهُ
    /// وقتٌ في الفوترةٍ وشريطُ «متصلٍ» على شاشةِ المشتركِ: أولُ دورةٍ على الإنتاجِ جردٌ
    /// يُقرَأُ من /api/radius/stale-sessions، ثمَّ تُفتحُ اليدُ بعدَ أن تُعرَفَ العلَبُ التي
    /// تجيبُ والعلَبُ التي لا تجيبُ.
    ///
    /// لماذا حلقةٌ لا نداءٌ في الطلبِ الوظيفيِّ؟ لأنَّ السطرَ الشبحيَّ لا يقعُ لحظةَ ضغطِ زرٍّ،
    /// بل حين ينقطعُ مشتركٌ بلا Stop: خطٌّ يحجزُ Simultaneous-Use اثني عشرَ يوماً، ورقمُ
    /// «المتصلين» يكذبُ على الشاشةِ، والفاترةُ تُخطئُ في الاتجاهينِ. الدوريةُ وحدها تجعلُ
    /// عمرَ الخطأِ عشرَ دقائقَ بدلَ اثنتي عشرةَ ليلةٍ.
    ///
    /// كلُّ دورةٍ تتركُ أثراً في auditlogs حين يكونُ فيها ما يُذكَرُ: إغلاقاً وقعَ، أو سطراً
    /// صامتاً لم نستطعْ إثباتَ غيابِهِ، أو فورةً تستدعي عيناً الليلةَ. الفحصُ الذي لا يُخلِّفُ
    /// سطراً يُقرأُ يتحوَّلُ عندَ أولِ شكٍّ إلى «هل عملَ أصلاً؟».
    /// </summary>
    public class StaleSessionWorker : BackgroundService
    {
        /// <summary>إقلاعٌ بعدَ الترقيةِ والاستقبالِ: لا كتابةَ في radacct قبلَ أن تُقرَأَ البيئةُ.</summary>
        private static readonly TimeSpan FirstRunDelay = TimeSpan.FromSeconds(45);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<StaleSessionWorker> _logger;
        private readonly bool _enabled;
        private readonly bool _autoClose;

        public StaleSessionWorker(
            IServiceScopeFactory scopeFactory,
            IConfiguration configuration,
            ILogger<StaleSessionWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _enabled = configuration.GetValue("Radius:StaleSessions:Enabled", false);
            _autoClose = configuration.GetValue("Radius:StaleSessions:AutoClose", false);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_enabled)
            {
                _logger.LogWarning(
                    "إغلاقُ الجلساتِ البائتةِ مطفأٌ (Radius:StaleSessions:Enabled=false) — أسطرُ radacct بلا Stop لا تُجرَدُ ولا تُغلَقُ");
                return;
            }

            _logger.LogInformation(
                "الجلساتُ البائتةُ بدأتْ: يدُ الإغلاقِ {Mode}؛ الجردُ يُعادُ كلَّ دورةٍ مهما كانتِ اليدُ.",
                _autoClose ? "مفتوحةٌ خلفَ سقفِ الدورةِ" : "مغلقةٌ (جردٌ فقط)");

            try
            {
                await Task.Delay(FirstRunDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                var minutes = StaleSessionPolicy.DefaultIntervalMinutes;
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var svc = scope.ServiceProvider.GetRequiredService<StaleSessionService>();
                    minutes = svc.IntervalMinutes;
                    var report = await svc.RunAsync(_autoClose, stoppingToken);

                    var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
                    await PersistAsync(audit, report, stoppingToken);
                }
                catch (Exception ex)
                {
                    // دورةٌ سقطتْ أخفُّ من حاويةٍ تسقطُ بمسحٍ خلفيٍّ: السطرُ الشبحيُّ يبقى
                    // في radacct ويُقرَأُ الدورةَ القادمةَ، ولا شيءَ يضيعُ بانتهاءِ المحاولةِ.
                    _logger.LogError(ex, "فشلتْ دورةُ الجلساتِ البائتةِ");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(minutes), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        /// <summary>
        /// أثرٌ مقروءٌ لكلِّ ما فعلتْهُ الدورةُ أو عجزَتْ عنهُ. أسطرُ auditlogs ثلاثةٌ لا
        /// ثلاثمئةٍ: دورةٌ على 278 سطراً تكتُبُ مئتي سطرِ سجلٍّ لكلِّ إغلاقٍ هي دورةٌ تُبطِئُ
        /// نفسَها، والعبرةُ بالعددِ والسببِ والعيّنةِ.
        /// </summary>
        private async Task PersistAsync(
            AuditService audit, StaleSessionReport report, CancellationToken ct)
        {
            if (audit == null || report == null) return;

            if (!report.RadiusReachable)
            {
                _logger.LogWarning("الجلساتُ البائتةُ: {Note}", report.Note);
                return;
            }

            if (!report.MikroTikEnabled)
                _logger.LogWarning(
                    "الجلساتُ البائتةُ: بابُ MikroTik مطفأٌ (MikroTik:Enabled=false) — لا إثباتَ غيابٍ، وكلُّ شبحٍ يبقى unproven");

            if (report.Closed > 0 || report.Failed > 0)
            {
                ct.ThrowIfCancellationRequested();
                await audit.Log("StaleSessions", "RadAcct", 0,
                    $"إغلاقُ جلساتٍ بائتةٍ: أُغلِقَ {report.Closed}، تعذّرَ {report.Failed}، سبقتِ الشبكةُ {report.AlreadyClosed}، " +
                    $"وفوقَ السقفِ {report.SkippedByCeiling} من {report.Ghosts} شبحاً مُثبَتاً | مهلةُ صمتٍ {report.StaleMinutes}د " +
                    $"وسقفُ {report.MaxCloses} وacctterminatecause={report.TerminateCause} | {report.Note}");
            }

            // الصامتُ الذي لم نُثبِتْ غيابُهُ هو سؤالُ المالكِ لا جوابُنا: سطرٌ لكلِّ علبةٍ لم
            // تجِبْ، بالاسمِ والعنوانِ وساعةِ آخرِ محاسبةٍ، لا «لم يُغلَقْ شيءٌ».
            if (report.SilentUnproven > 0 && report.AuditLines.Any())
            {
                ct.ThrowIfCancellationRequested();
                await audit.Log("StaleSessions", "RadAcct", 0,
                    $"جلساتٌ صامتةٌ بلا إثباتٍ ({report.SilentUnproven} سطراً من {report.OpenRows}) — تُترَكُ مفتوحةً لأنَّ جهلَنا ليس دليلاً:\n" +
                    string.Join("\n", report.AuditLines) +
                    (report.SilentUnproven > report.AuditLines.Count
                        ? $"\n… و{report.SilentUnproven - report.AuditLines.Count} سطراً آخرَ في /api/radius/stale-sessions"
                        : ""),
                    "Warning");
            }

            if (report.Alert != null)
            {
                ct.ThrowIfCancellationRequested();
                await audit.Log("StaleSessions", "RadAcct", 0, report.Alert, "Warning");
                _logger.LogWarning("{Alert}", report.Alert);
            }
        }
    }
}
