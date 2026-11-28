using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// يفصل العملاء عند انتهاء الاشتراك.
    /// EndDate مضبوط على الساعة 12:00 ظهراً.
    /// يستخدم MikroTikServerId الخاص بالعميل لفصل الجلسة من الراوتر الصحيح.
    /// الحلقة تكتب Auth-Type:=Reject في radcheck وترسل CoA، لذلك تُعطّل بالكامل
    /// بـ Scheduling:Enabled=false عند التشغيل من نسخة تطوير على نسخة من القاعدة.
    /// </summary>
    public class ExpirationService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ExpirationService> _logger;
        private readonly bool _enabled;

        public ExpirationService(
            IServiceScopeFactory scopeFactory,
            IConfiguration configuration,
            ILogger<ExpirationService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _enabled = configuration.GetValue("Scheduling:Enabled", true);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_enabled)
            {
                _logger.LogWarning("⏸️ ExpirationService معطّل (Scheduling:Enabled=false) — لا فصل ولا كتابة radcheck");
                return;
            }

            _logger.LogInformation("🚀 ExpirationService بدأ العمل (فصل عند الساعة 12 ظهراً حسب EndDate + multi MikroTik)");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();

                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var radius = scope.ServiceProvider.GetRequiredService<RadiusService>();
                    var mikroTik = scope.ServiceProvider.GetService<MikroTikService>();

                    var now = DateTime.Now;

                    var expiredSubs = await db.Subscriptions
                        .Include(s => s.Client)
                        .Where(x => x.EndDate <= now && x.IsActive)
                        .ToListAsync(stoppingToken);

                    if (expiredSubs.Any())
                    {
                        _logger.LogInformation(
                            "⏰ تم العثور على {Count} اشتراك منتهٍ",
                            expiredSubs.Count);

                        // التسابق كان سؤال القاعدة «هل بقي لهذا العميل اشتراك نشط؟»
                        // داخل الحلقة، فثلاثمئة منتهٍ تصبح ثلاثمئة رحلة. المجموعة
                        // واحدة تُقرأ مرة: ما لم يُحفظ بعدُ لا تراه الاستعلامات أصلاً،
                        // فالنتيجة مطابقة للسؤال الفردي حرفياً.
                        var stillActiveClientIds = (await db.Subscriptions
                            .Where(s => s.IsActive && s.EndDate > now)
                            .Select(s => s.ClientId)
                            .Distinct()
                            .ToListAsync(stoppingToken)).ToHashSet();

                        foreach (var sub in expiredSubs)
                        {
                            sub.IsActive = false;
                            sub.Status = "Expired";

                            if (sub.Client == null)
                                continue;

                            var username = sub.Client.Username;
                            var disabled = await radius.DisableUser(username);
                            await radius.DisconnectUser(username);

                            if (mikroTik != null)
                            {
                                try
                                {
                                    await KickOnClientRouter(mikroTik, db, sub.Client);
                                }
                                catch (Exception kex)
                                {
                                    _logger.LogWarning(
                                        kex,
                                        "فشل فصل جلسة MikroTik لـ {User} (ServerId={Sid})",
                                        username,
                                        sub.Client.MikroTikServerId);
                                }
                            }

                            if (!stillActiveClientIds.Contains(sub.ClientId))
                                sub.Client.Status = "Expired";

                            _logger.LogInformation(
                                "⛔ تعطيل {Username} عند انتهاء الاشتراك ({End:yyyy-MM-dd HH:mm}) RADIUS={Result} MT={Sid}",
                                username,
                                sub.EndDate,
                                disabled,
                                sub.Client.MikroTikServerId);
                        }

                        await db.SaveChangesAsync(stoppingToken);
                    }

                    var settings = scope.ServiceProvider.GetService<SystemSettingService>();
                    var messages = scope.ServiceProvider.GetService<MessagingService>();
                    var warnDays = settings != null
                        ? await settings.ExpiryWarningDaysAsync()
                        : 3;

                    // النافذةُ نفسها التي تعدّ اللوحةُ والجرسُ بها: العاملُ الخلفي لا
                    // يختار مشتركين غير الذين تراهم الشاشة.
                    var windowEnd = SystemSettingService.ExpiryWindowEnd(now, warnDays);
                    var expiringSoon = await db.Subscriptions
                        .AsNoTracking()
                        .Where(x => x.IsActive
                                 && x.EndDate > now
                                 && x.EndDate <= windowEnd)
                        .Select(x => new { x.Id, Username = x.Client.Username, x.EndDate })
                        .ToListAsync(stoppingToken);

                    foreach (var sub in expiringSoon)
                    {
                        _logger.LogWarning(
                            "⚠️ الاشتراك للعميل {Username} ينتهي في {End:yyyy-MM-dd HH:mm} (خلال {Days} أيام)",
                            sub.Username, sub.EndDate, (sub.EndDate - now).Days);

                        // النبضة تتكرر كل خمس دقائق، فالتكرار ممنوع بمفتاح التمييز لا
                        // بحارس في الذاكرة: دورةُ تجديدٍ جديدةٍ وحدها تفتح رسالةً جديدة.
                        if (messages != null)
                            await messages.EnqueueExpiryAsync(sub.Id);
                    }

                    // رفعات السرعة الحان وقتها ترجع في نفس النبضة: العامل واحد لأنه
                    // العامل الوحيد الذي يملك إذن الكتابة إلى RADIUS (Scheduling:Enabled)،
                    // فلو تُركت لمهلة أخرى تُرجع الحدّ خارج ذلك السور.
                    var boosts = scope.ServiceProvider.GetService<SpeedBoostService>();
                    if (boosts != null)
                    {
                        var reverted = await boosts.ExpireDueAsync("النظام");
                        if (reverted > 0)
                            _logger.LogInformation("⏱️ رجع حدّ {Count} رفع سرعة منتهي إلى سرعته السابقة", reverted);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "❌ خطأ في ExpirationService");
                }

                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
        }

        /// <summary>
        /// فصل الجلسة من الراوتر المرتبط بالعميل، أو الافتراضي إن لم يُحدد.
        /// </summary>
        private static async Task KickOnClientRouter(
            MikroTikService mikroTik,
            AppDbContext db,
            Client client)
        {
            if (client.MikroTikServerId.HasValue && client.MikroTikServerId.Value > 0)
            {
                await mikroTik.KickActiveUserByDeviceId(
                    client.Username,
                    client.MikroTikServerId.Value);
                return;
            }

            // بدون ServerId: جرب الجهاز الافتراضي
            await mikroTik.KickActiveUser(client.Username);
        }
    }
}
