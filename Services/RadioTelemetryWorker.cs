#nullable disable
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ISPSystem.Services
{
    /// <summary>
    /// حلقةُ المراقبةِ الخلفية: تسألُ العلَبَ كلَّ دورةٍ وتُودِعُ التاريخَ عندَ خدمةِ القياسات.
    ///
    /// ثلاثُ ضوابط تُطيقُها: بوابةٌ تُطفِيءُ كلَّ شيء (Radio:Telemetry:Enabled)، دورةٌ واحدةٌ
    /// في كلِّ مرةٍ فلا تتداخلُ جولتانِ على بطاقةٍ واحدة، وسقفٌ زمنيٌّ يُنهي الدورةَ المعلّقةَ
    /// بدلَ أن ينتظرَ علبةً ميتةً إلى أبد. لا كتابةَ على الهواء هنا: السؤالُ قراءةٌ فقط.
    /// </summary>
    public class RadioTelemetryWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly RadioTelemetryOptions _options;
        private readonly ILogger<RadioTelemetryWorker> _logger;

        private int _cycle;
        private int _failStreak;

        public RadioTelemetryWorker(IServiceScopeFactory scopeFactory,
            IOptions<RadioTelemetryOptions> options, ILogger<RadioTelemetryWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _options = options.Value ?? new RadioTelemetryOptions();
            _logger = logger;
        }

        /// <summary>ثوانٍ الدورةُ الأساسية: تحتَ نصفِ دقيقةٍ تصبحُ الجولةُ طرْقاً على أبوابٍ مغلقة.</summary>
        internal int IntervalSeconds => Math.Max(30, _options.IntervalSeconds);

        /// <summary>كم دورةً مضت منذ أولها — الاختبارُ يقرأُها ولا يخمّنُها.</summary>
        internal int Cycle => _cycle;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled)
            {
                _logger.LogInformation("RadioTelemetryWorker معطّل من الإعدادات (Radio:Telemetry:Enabled=false)");
                return;
            }

            _logger.LogInformation("جامعُ القياساتِ بدأ — دورةٌ كلَّ {Sec} ثانية", IntervalSeconds);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunCycleAsync(stoppingToken);
                    _failStreak = 0;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _failStreak++;
                    _logger.LogWarning(ex, "دورةُ جامعِ القياساتِ أخفقت ({Streak} متتالية)", _failStreak);
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(BackoffSeconds()), stoppingToken);
                }
                catch (TaskCanceledException) { }
            }
        }

        /// <summary>
        /// العلبةُ الميتةُ لا تُطرَقُ كلَّ نصفِ دقيقة: كلُّ فشلٍ يُضاعفُ الانتظارَ حتى أربعةِ
        /// أضعافِ الدورة، ثم يرجعُ بمجرّدِ ما تعودُ القراءةُ تجيب.
        /// </summary>
        internal int BackoffSeconds() => NextDelaySeconds(IntervalSeconds, _failStreak);

        internal static int NextDelaySeconds(int intervalSeconds, int failStreak)
        {
            var baseSeconds = Math.Max(30, intervalSeconds);
            return (int)Math.Min(baseSeconds * 4L, (long)baseSeconds << Math.Min(Math.Max(0, failStreak), 2));
        }

        internal async Task RunCycleAsync(CancellationToken ct)
        {
            _cycle++;
            var cycle = _cycle;

            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, _options.CycleBudgetMinutes)));

            // نطاقٌ لكل دورة: الجامعُ محمولٌ على DbContextٍ مُطالَبٍ، وحلقةٌ واحدةٌ تعيشُ عمرَها.
            using var scope = _scopeFactory.CreateScope();
            var telemetry = scope.ServiceProvider.GetRequiredService<RadioTelemetryService>();
            var alerts = scope.ServiceProvider.GetRequiredService<RadioAlertService>();
            var capabilities = scope.ServiceProvider.GetRequiredService<FirmwareCapabilityService>();

            var summary = await telemetry.CollectOnceAsync(cycle, budget.Token);

            _logger.LogInformation(
                "دورةُ القياسات {Cycle}: سُئِلت {Asked} (نجحت {Read} وسكتت {Failed} وانتظرت {Config})، "
                + "مُستثناة {Skipped}، حُفِظ {Stored}",
                cycle, summary.Asked, summary.Read, summary.Failed, summary.NeedsConfig,
                summary.Skipped, summary.Stored);

            // التنبيهاتُ تُقيَّمُ بعدَ كلِّ جولةٍ لا بعدَ كلِّ تلخيص: عيّنةٌ متأخّرةُ الحكمِ
            // ساعةً تفتحُ جرسَها بعدَ أن يرى الميدانُ العطلَ بعينِه.
            if (summary.Stored > 0)
            {
                var verdict = await alerts.EvaluateAsync(budget.Token);
                if (verdict.Opened + verdict.Updated + verdict.Closed > 0)
                    _logger.LogInformation(
                        "محرّكُ التنبيهات: فُتِح {Opened} وحُدِّث {Updated} وأُغلِق {Closed} عن {Evaluated} بطاقة",
                        verdict.Opened, verdict.Updated, verdict.Closed, verdict.Evaluated);

                // ما ردّت عليهِ العلبةُ برقمٍ يثبِتُ قدرتَها في المصفوفة: مراقبةٌ لا أمرُ ترقية.
                // النافذةُ دورةٌ واحدةٌ بزيادةِ دقيقة: ما سبقَ الدورةَ السابقةُ مُثبتٌ فيها أو ميّت.
                var proven = await capabilities.ObserveLatestAsync(
                    TimeSpan.FromSeconds(IntervalSeconds + 60), budget.Token);
                if (proven > 0)
                    _logger.LogInformation("مصفوفةُ القدرات: أُثبِتَت قدرةٌ عن {Proven} بطاقةٍ في هذه الجولة", proven);
            }

            if (IsFirstOf(cycle, Math.Max(1, _options.RollupEveryCycles)))
                await telemetry.RollupAsync(budget.Token);

            if (IsFirstOf(cycle, Math.Max(1, _options.TrimEveryCycles)))
                await telemetry.TrimAsync(budget.Token);
        }

        /// <summary>الدورةُ الأولى تُحصي ولا تنتظرُ عدّاً: أولُ جولةٍ تُثبِتُ الرقمَ لا آخرَها.</summary>
        internal static bool IsFirstOf(int cycle, int every) => (Math.Max(1, cycle) - 1) % Math.Max(1, every) == 0;
    }
}
