using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// الاحتسابُ الأسبوعيُّ للجمعة: يمنحُ كلَّ موظفٍ نشطٍ «حاضر» — راحةً أسبوعيةً مدفوعة —
    /// في كلِّ جمعةٍ من تاريخِ تعيينه حتى اليوم. يعملُ عندَ الإقلاعِ ثمَّ كلَّ ستِّ ساعات؛
    /// التكرارُ مأمونٌ لأنَّ الدالّةَ تتخطّى أي يومٍ له سجلٌ أو بصمة.
    /// </summary>
    public class HrFridayGrantWorker : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
        private static readonly TimeSpan FirstRunDelay = TimeSpan.FromSeconds(60);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<HrFridayGrantWorker> _logger;

        public HrFridayGrantWorker(IServiceScopeFactory scopeFactory, ILogger<HrFridayGrantWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // مهلةٌ قصيرةٌ بعد الإقلاع: الترحيلُ واستقبالُ البصماتِ أولى من مسحِ التقويم.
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
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var hr = scope.ServiceProvider.GetRequiredService<HrService>();
                    var (created, employees) = await hr.EnsurePaidFridaysAsync(DateTime.Today);
                    _logger.LogInformation(
                        "مهمة الجمعة: {Created} سجل جديد، {Employees} موظفاً نشطاً حتى {Date:yyyy-MM-dd}",
                        created, employees, DateTime.Today);
                }
                catch (Exception ex)
                {
                    // يومُ جمعةٍ لم يُسجَّل أخيرٌ من سقوطِ الخدمة كلها، والدورةُ القادمةُ تُدرِكُهُ.
                    _logger.LogError(ex, "فشل احتساب جمعات الراحة الأسبوعية");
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
    }
}
