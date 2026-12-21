using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// حلقةُ إعادةِ محاولةِ الرسائلِ الخارجة: تدقُّ كلَّ <c>Messaging:Retry:SweepMinutes</c>
    /// فتُعيدُ ما استحقَّ من صندوقِ الرسائلِ، وتُغلِقُ ما انقضتْ صلاحيتُهُ أو أبطلَهُ الواقع.
    ///
    /// لماذا حلقةٌ لا انتظارٌ داخلَ النداءِ الأصلي؟ لأنَّ الإرسالَ يحدثُ داخلَ طلبٍ وظيفيٍّ
    /// (تفعيلٌ، تجديدٌ، فاتورةٌ) والمزوّدُ قد يكونُ ميتاً: إعادةُ المحاولةِ هناك تُعطِّلُ
    /// الموظفَ على الشاشةِ، والفشلُ هناك لا يُلغي ما كُتِبَ في القاعدةِ. الفرقُ بينَ
    /// «جرّبنا وردَّ المزوّدُ» و«لم نُجرِّبْ بعدُ» هو Attempts وNextAttemptAt، لا الذاكرة.
    ///
    /// لا تُرسَلُ رسالةٌ من هنا لم تُكتبْ سطرًا في OutboxMessages، ولا يمسُّ المسحُ المالَ
    /// ولا حالةَ اشتراكٍ: يُحدِّثُ حالةَ السطرِ وحدَها.
    /// </summary>
    public class OutboxRetryWorker : BackgroundService
    {
        /// <summary>مهلةٌ بعدَ الإقلاعِ: الترقيةُ واستقبالُ الطلباتِ أولى من قرعِ المزوّدِ.</summary>
        private static readonly TimeSpan FirstRunDelay = TimeSpan.FromSeconds(45);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<OutboxRetryWorker> _logger;

        public OutboxRetryWorker(IServiceScopeFactory scopeFactory, ILogger<OutboxRetryWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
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
                var minutes = OutboxRetryPolicy.DefaultSweepMinutes;
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var messaging = scope.ServiceProvider.GetRequiredService<MessagingService>();
                    var r = await messaging.SweepAsync();
                    minutes = messaging.RetrySweepMinutes();

                    if (r.Retired + r.Attempted > 0)
                        _logger.LogInformation(
                            "مسحُ صندوقِ الرسائل: {Retired} إغلاقٌ بالسببِ، {Attempted} إعادةُ محاولةٍ — " +
                            "{Delivered} وصلتْ، {Deferred} لموعدٍ في السَّلَّمِ، {Closed} استُنزِفَت محاولاتُها.",
                            r.Retired, r.Attempted, r.Delivered, r.Deferred, r.Closed);
                }
                catch (Exception ex)
                {
                    // رسالةٌ لم تُعَدْ هذهِ الدورةَ أخفُّ من حاويةٍ تسقطُ بمسحٍ خلفيٍّ؛
                    // الموعدُ القادمُ يُدرِكُ ما فاتَ لأنَّ لا شيءَ في الصندوقِ يضيعُ بانتهاءِ الدورةِ.
                    _logger.LogError(ex, "فشلَ مسحُ صندوقِ الرسائلِ الخارجة");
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
    }
}
