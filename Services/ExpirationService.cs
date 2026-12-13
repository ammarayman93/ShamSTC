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
    /// الحلقة تكتب Auth-Type:=Reject في radcheck وتغلق radacct دائماً، أما الحزمة
    /// الحيّة إلى الراوتر فبابان مستقلان: API المايكروتيك خلف MikroTik:Enabled،
    /// وDisconnect-Request (40) خلف Scheduling:DisconnectOnExpiry — وكلاهما مطفأ
    /// افتراضياً، فكتابة الرفض وحدها تكفي لإسقاط الجلسة عند أول إعادة اتصال.
    /// الحلقة كلها تُعطّل بـ Scheduling:Enabled=false عند التشغيل من نسخة تطوير
    /// على نسخة من القاعدة الحية.
    /// </summary>
    public class ExpirationService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ExpirationService> _logger;
        private readonly bool _enabled;
        private readonly bool _disconnectOnExpiry;

        public ExpirationService(
            IServiceScopeFactory scopeFactory,
            IConfiguration configuration,
            ILogger<ExpirationService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _enabled = configuration.GetValue("Scheduling:Enabled", true);
            _disconnectOnExpiry = configuration.GetValue("Scheduling:DisconnectOnExpiry", false);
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
                    var control = scope.ServiceProvider.GetService<DeviceControlService>();

                    var now = DateTime.Now;

                    // الرفضُ في radcheck يسري على المصادقة القادمة لا على الجلسة القائمة؛
                    // فمن أريد قطعَها الآن يحتاج حزمةً إلى الراوتر نفسه. البابُ مطفأ
                    // افتراضياً لأن أثره ميداني: مشتركٌ حيٌّ ينقطع في منتصف تحميله.
                    var coaKill = CoaDispatcher(
                        _disconnectOnExpiry,
                        control == null
                            ? null
                            : new Func<string, int?, Task>(async (user, deviceId) =>
                                await control.DisconnectUserAsync(user, deviceId)));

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
                            // الرفضُ كُتِبَ وفُحصَ في السطرِ السابقِ: كانَ الطلبُ بتمامِ disableUser
                            // يعيدُ كتابتَهُ ويُلقي بالردِّ أرضاً — ثلاثمئةُ منتهٍ بستّمئةِ كتابةٍ
                            // ولا أحدَ يسمَعُ إن كانَ الإغلاقُ نفسُهُ قد فشلَ.
                            if (!await radius.DisconnectUser(username, disableUser: false))
                                _logger.LogWarning(
                                    "⚠️ انتهاء {Username}: أُغلقَ البابُ في radcheck وبقِيَ سطرُ radacct مفتوحاً — الجلسةُ تُحصى حيّةً واللوحةُ تقولُ منتهياً.",
                                    username);

                            var mtSession = await KillLiveSessionsAsync(
                                sub.Client, username, mikroTik, coaKill, _logger);

                            if (!stillActiveClientIds.Contains(sub.ClientId))
                                sub.Client.Status = "Expired";

                            if (mtSession == PppSessionState.Survived)
                                _logger.LogWarning(
                                    "⚠️ انتهاء {Username}: البابُ أُغلقَ في RADIUS والجلسةُ على الراوترِ قائمةٌ — العميلُ ما زالَ في الشبكةِ حتى تُفصلَ يدوياً أو يُعادَ الاتصالُ.",
                                    username);

                            _logger.LogInformation(
                                "⛔ تعطيل {Username} عند انتهاء الاشتراك ({End:yyyy-MM-dd HH:mm}) RADIUS={Result} MT={Sid}/{Session}",
                                username,
                                sub.EndDate,
                                disabled,
                                sub.Client.MikroTikServerId,
                                mtSession);
                        }

                        await db.SaveChangesAsync(stoppingToken);
                    }

                    var settings = scope.ServiceProvider.GetService<SystemSettingService>();
                    var messages = scope.ServiceProvider.GetService<MessagingService>();

                    // إشعارُ الانتهاء الفعلي بعد نجاح الحفظ: الخدمةُ تقرأ الاشتراك من
                    // جديد وتحرس على ألّا يُرسَل لتاريخٍ مضى قبل أكثر من ثلاثة أيام.
                    if (messages != null)
                    {
                        foreach (var expired in expiredSubs)
                            await messages.EnqueueExpiredAsync(expired.Id);
                    }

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
                        var (reverted, stillOnBoost) = await boosts.ExpireDueAsync("النظام");
                        if (reverted > 0)
                            _logger.LogInformation("⏱️ رجع حدّ {Count} رفع سرعة منتهي إلى سرعته السابقة", reverted);
                        // الرجوعُ في radreply لا يُنزلُ السقفَ عن اتصالٍ قائمٍ: من بقيتْ
                        // جلستُهُ يستعملُ سرعةً لم يعدْ يدفعُ ثمنَها، وهذا تسرّبٌ يتكررُ
                        // كلَّ نبضةٍ صامتةٍ إن لم تُسمَّ الأسماءُ.
                        if (stillOnBoost.Count > 0)
                            _logger.LogWarning(
                                "⚠️ رفعُ سرعةٍ منتهٍ رجعَ حدُّهُ وجلستُهُ لم تُقطَعْ لـ{Count}: {Names} — بقوا على الحدِّ المرفوعِ حتى يُعادَ الاتصالَ، فإما أنَّ SpeedBoost:KickSessionOnExpiry مطفأٌ وإما أنَّ الراوترَ صامتٌ.",
                                stillOnBoost.Count, string.Join("، ", stillOnBoost));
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
        /// البابُ مُطفأ، أو لا تحكّمَ في الأجهزة في هذا النشر = لا مُمرِّرَ إطلاقاً.
        /// الحلبةُ بعدُ تكتب الرفضَ في radcheck وتغلق الجلسةَ في السجل، لكنها لا ترسل
        /// حزمةً تقطع مشتركاً حيّاً في منتصف تحميله.
        /// </summary>
        internal static Func<string, int?, Task> CoaDispatcher(bool enabled, Func<string, int?, Task> disconnect) =>
            enabled && disconnect != null ? disconnect : null;

        /// <summary>
        /// قطع الجلسة الحيّة لعميلٍ واحد بطريقتين مستقلتين: API المايكروتيك على جهازه،
        /// ثم Disconnect-Request القياسي (RFC 5176) إن أُذن به. إحداهما تفشل والأخرى
        /// تنجح، فكلٌّ منهما في غلافه: صمتُ واحدةٍ لا يُلغي الأخرى ولا يُلغي الفصل
        /// المؤكد بـ Auth-Type:=Reject عند أول إعادة اتصال.
        /// </summary>
        internal static async Task<PppSessionState> KillLiveSessionsAsync(
            Client client,
            string username,
            MikroTikService mikroTik,
            Func<string, int?, Task> coaDisconnect,
            ILogger logger)
        {
            var session = PppSessionState.None;

            if (mikroTik != null)
            {
                try
                {
                    session = client.MikroTikServerId.HasValue && client.MikroTikServerId.Value > 0
                        ? await mikroTik.KickActiveUserByDeviceIdAndCheck(username, client.MikroTikServerId.Value)
                        : await mikroTik.KickActiveUserAndCheck(username);
                }
                catch (Exception kex)
                {
                    session = PppSessionState.Unknown;
                    logger.LogWarning(kex, "فشل فصل جلسة MikroTik لـ {User} (ServerId={Sid})",
                        username, client.MikroTikServerId);
                }
            }

            if (coaDisconnect == null) return session;

            try
            {
                await coaDisconnect(username, client.MikroTikServerId);
            }
            catch (Exception cex)
            {
                logger.LogWarning(cex, "فشل Disconnect-Request لـ {User} (ServerId={Sid})",
                    username, client.MikroTikServerId);
            }

            return session;
        }
    }
}
