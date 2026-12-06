using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// رقيبُ الحصةِ: يقيسُ استهلاكَ كلِّ مشتركٍ على باقةٍ محدودةٍ من radacct خلالَ دورتِهِ،
    /// فإن تجاوزَ سقفَهُ أغلقَ بابَهُ في radcheck وقطعَ جلستَهُ الحيّة.
    ///
    /// لماذا لا يكفي سطرُ radreply؟ لأنَّ Mikrotik-Total-Limit يعدُّ من أولِ بايتٍ في
    /// الجلسةِ لا من أولِ بايتٍ في الشهر، ومن أعادَ الاتصالَ استأنفَ رصيدَهُ كاملًا —
    /// فالقطعُ الشهريُّ قرارُ اللوحةِ لا الراوتر، والسطرُ دفاعٌ داخلَ الجلسةِ الواحدةِ فقط.
    ///
    /// الدورةُ تبدأُ من RenewedAt حينَ كانت بعدَ StartDate: التجديدُ يفتحُ شهراً جديدًا،
    /// ولو بقِيَ العدُّ من أولِ اشتراكٍ لقطعَ المُجدِّدَ نفسَهُ في لحظتِهِ.
    ///
    /// Quota:EnforceEnabled مطفأةٌ افتراضياً عمداً: أثرُها ميدانيٌّ — مشتركٌ حيٌّ يُقطعُ
    /// في منتصفِ تحميلِه. لا تُفعَّلُ حتى تُقرأَ الأرقامُ على اللوحةِ أولاً.
    /// </summary>
    public class QuotaGuardService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<QuotaGuardService> _logger;
        private readonly bool _enabled;
        private readonly int _intervalMinutes;
        private readonly bool _sendCoa;

        public QuotaGuardService(
            IServiceScopeFactory scopeFactory,
            IConfiguration configuration,
            ILogger<QuotaGuardService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _enabled = configuration.GetValue("Quota:EnforceEnabled", false);
            _intervalMinutes = Math.Max(1, configuration.GetValue("Quota:IntervalMinutes", 5));
            _sendCoa = configuration.GetValue("Quota:SendCoaDisconnect", false);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_enabled)
            {
                _logger.LogWarning("⏸️ QuotaGuardService معطّل (Quota:EnforceEnabled=false) — الحِصصُ تُعرضُ ولا تُقطَع");
                return;
            }

            _logger.LogInformation($"📉 QuotaGuardService بدأ العمل (كل {_intervalMinutes} دقائق)");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var report = await RunOnceAsync(stoppingToken);
                    if (!string.IsNullOrEmpty(report))
                        _logger.LogInformation($"📉 رقابةُ الحِصص: {report}");
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "❌ خطأ في QuotaGuardService");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(_intervalMinutes), stoppingToken);
                }
                catch (OperationCanceledException) { }
            }
        }

        internal async Task<string> RunOnceAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var radius = scope.ServiceProvider.GetRequiredService<RadiusService>();
            var mikroTik = scope.ServiceProvider.GetService<MikroTikService>();
            var control = scope.ServiceProvider.GetService<DeviceControlService>();

            var coaKill = ExpirationService.CoaDispatcher(
                _sendCoa,
                control == null
                    ? null
                    : new Func<string, int?, Task>(async (user, deviceId) =>
                        await control.DisconnectUserAsync(user, deviceId)));

            return await RunAsync(db, radius, mikroTik, coaKill, DateTime.Now, ct);
        }

        internal static async Task<string> RunAsync(
            AppDbContext db,
            RadiusService radius,
            MikroTikService mikroTik,
            Func<string, int?, Task> coaKill,
            DateTime now,
            CancellationToken ct = default)
        {
            var subs = await db.Subscriptions
                .Include(s => s.Client)
                .Include(s => s.Plan)
                .Where(s => s.IsActive && s.EndDate > now && s.Plan.QuotaGB != null)
                .ToListAsync(ct);

            // اشتراكٌ واحدٌ لكلِّ عميل: الأقدمُ إن كان أحدهما لم يَمُت بعدُ يبقى سقفُهُ
            // هو الساري، والقياسُ على دورتِهِ لا على دورةٍ قطعَها غيرُه.
            var live = subs
                .Where(s => s.Plan != null && s.Plan.QuotaGB.GetValueOrDefault() > 0 && s.Client != null)
                .GroupBy(s => s.ClientId)
                .Select(g => g.OrderByDescending(s => s.EndDate).First())
                .ToList();

            if (live.Count == 0) return "لا اشتراكاً على باقةٍ محدودة";

            var cut = 0;
            var restored = 0;
            var unknown = 0;
            var notes = new List<string>();

            foreach (var sub in live)
            {
                ct.ThrowIfCancellationRequested();

                var username = sub.Client?.Username;
                var limit = QuotaBytes(sub.Plan.QuotaGB);
                if (string.IsNullOrWhiteSpace(username) || limit.GetValueOrDefault() <= 0) continue;

                var from = WindowStart(sub.StartDate, sub.RenewedAt);
                var used = await radius.GetPeriodBytesAsync(username, from, now);

                // القياسُ المجهولُ لا يُقطَعُ ولا يُرفَعُ عليهِ: صفرٌ كاذبٌ يبرّئُ مسروقاً،
                // ومجهولٌ يُلغِي قطعاً سابقاً فيفتحُ بابَ من أكلَ حصَّتَهُ.
                if (used == null)
                {
                    unknown++;
                    notes.Add($"{username}: لم يُقرَأِ الاستهلاك");
                    continue;
                }

                sub.QuotaUsedBytes = used;
                sub.QuotaCheckedAt = now;

                if (IsExhausted(used.Value, limit))
                {
                    if (sub.QuotaCutAt != null) continue;

                    if (!await radius.DisableUser(username))
                    {
                        notes.Add($"{username}: أُكِلَتِ الحصةُ ولم تُكتَبِ الرفضُ في radcheck — بقِيَ متصلًا");
                        continue;
                    }

                    sub.QuotaCutAt = now;
                    cut++;
                    var session = await ExpirationService.KillLiveSessionsAsync(
                        sub.Client, username, mikroTik, coaKill, NullLogger());
                    notes.Add(ExhaustedSentence(username, used.Value, limit.Value, session));
                }
                else if (sub.QuotaCutAt != null)
                {
                    // الحصةُ رُفِعَت أو الدورةُ تبدَّلت: البابُ يعودُ وحدَهُ إن بقيَ
                    // الاشتراكُ حيّاً، فاللوحةُ لا تفتحُ لميتٍ باباً وتسمّيهِ رقابة.
                    if (!await radius.EnableUser(username))
                    {
                        notes.Add($"{username}: رجَعَتِ الحصةُ وبقِيَ الرفضُ مكتوباً في radcheck");
                        continue;
                    }
                    sub.QuotaCutAt = null;
                    restored++;
                    notes.Add(RestoredSentence(username, used.Value, limit.Value));
                }
            }

            await db.SaveChangesAsync(ct);

            var head = $"{live.Count} مشتركاً على حصة | قُطِعَ {cut} | رُفِعَ {restored}" +
                       (unknown > 0 ? $" | لم يُقرأْ قياسُ {unknown}" : "");
            return notes.Count == 0 ? head : $"{head} — {string.Join("؛ ", notes.Take(12))}";
        }

        /// <summary>
        /// البايتاتُ من الغيغابايت، والفراغُ لا سقفَ له. التحويلُ بالـ 1024³ لا بالمليون:
        /// المشتركُ يشتري «GB» كما يقرؤُهُ في الراوتر، والمقارنةُ بايتاتٍ عدَّتْها الجلسات.
        /// </summary>
        internal static long? QuotaBytes(int? quotaGB)
            => quotaGB.GetValueOrDefault() > 0 ? (long)quotaGB.Value * BytesPerGB : (long?)null;

        internal const long BytesPerGB = 1024L * 1024 * 1024;

        /// <summary>التجديدُ يفتحُ دورةً؛ ومن لم يُجدَّدْ فدورتُهُ من أولِ اشتراكِه.</summary>
        internal static DateTime WindowStart(DateTime startDate, DateTime? renewedAt)
            => renewedAt.HasValue && renewedAt.Value > startDate ? renewedAt.Value : startDate;

        /// <summary>المساويةُ قطعٌ لا «اقتربَ»: الحصةُ تُؤكَلُ حتى آخرِ بايتٍ ثم تُغلَق.</summary>
        internal static bool IsExhausted(long used, long? limit)
            => limit.GetValueOrDefault() > 0 && used >= limit.Value;

        internal static string ExhaustedSentence(string username, long used, long limit, PppSessionState session)
        {
            var tail = session switch
            {
                PppSessionState.Dropped => "وفُصِلَتِ الجلسةُ الحيّة",
                PppSessionState.Survived => "وبقِيَتِ الجلسةُ على الراوترِ حيّةً — لن يعودَ بعدَها",
                PppSessionState.Unknown => "ولم تُقرَأْ قائمةُ الجلسات",
                _ => "ولا جلسةَ قائمةً تُقطَع",
            };
            return $"انتهت حصةُ {username}: {Human(used)} من {Human(limit)} — قُطِعَ عندَ البابِ و{tail}";
        }

        internal static string RestoredSentence(string username, long used, long limit)
            => $"رجَعَتِ الحصةُ لـ{username}: {Human(used)} من {Human(limit)} — فُتِحَ البابُ";

        /// <summary>رقمٌ يقرؤه المشغّلُ العربيُّ من غيرِ حاسبة: لا «21474836480 بايت».</summary>
        internal static string Human(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = Math.Abs(bytes);
            int i = 0;
            while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
            return $"{v:0.##} {units[i]}";
        }

        private static ILogger NullLogger()
        {
            // KillLiveSessionsAsync تطلبُ مسجّلاً لتكتبَ عليه فشلَ القراءةِ لا النتيجةَ،
            // والدورةُ تجمعُ ملاحظاتِها وتُبلِّغُها في السطرِ الواحد.
            return Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        }
    }
}
