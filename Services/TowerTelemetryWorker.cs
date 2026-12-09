using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ISPSystem.Services
{
    /// <summary>إعدادات TowerTelemetryWorker — تُربط من قسم Telemetry في appsettings</summary>
    public class TelemetryOptions
    {
        public bool Enabled { get; set; } = true;

        /// <summary>دورة السبر الأساسية بالثواني — الخطة تنص على 45</summary>
        public int IntervalSeconds { get; set; } = 45;

        /// <summary>community الـ SNMP v2c — غيّرها على الأجهزة الحقيقية</summary>
        public string SnmpCommunity { get; set; } = "public";

        public int SnmpTimeoutMs { get; set; } = 1500;

        /// <summary>سبر CPE كل كم دورة (الأثقل عدداً)</summary>
        public int PollCpeEveryCycles { get; set; } = 4;

        /// <summary>جلب عدد الجلسات النشطة عبر MikroTik API كل كم دورة</summary>
        public int PollSessionsEveryCycles { get; set; } = 3;
    }

    /// <summary>
    /// عامل التلمترية: سبر SNMP كل دورة افتراضياً 45 ثانية.
    /// الراوترات: uptime + CPU + ذاكرة (OIDs خاصة بMikroTik) + عدد جلسات PPPoE عبر API.
    /// نقاط الوصول وأجهزة المشتركين: uptime → Online/Offline.
    /// حكمُ الحالةِ هنا محصورٌ في <c>NasRouter</c>: فالسبرُ يسألُ باباً غيرَ بابِ لوحةِ
    /// الأجهزةِ، ولا يقرّرُ «متصل/غير متصل» لبطاقةِ MikroTikDevice — ذلكَ حُكمُ فحصِ API،
    /// يُقالُ حينَ سُئِلَ الراوترُ فعلاً لا حينَ سكتَ بروتوكولٌ مجاورٌ (#280).
    /// </summary>
    public class TowerTelemetryWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<TowerTelemetryWorker> _logger;
        private readonly TelemetryOptions _options;

        private int _cycle;
        private readonly Dictionary<int, DateTime> _apiSuccesses = new Dictionary<int, DateTime>();

        public TowerTelemetryWorker(IServiceScopeFactory scopeFactory,
            IOptions<TelemetryOptions> options, ILogger<TowerTelemetryWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _options = options.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled)
            {
                _logger.LogInformation("TowerTelemetryWorker معطّل من الإعدادات (Telemetry:Enabled=false)");
                return;
            }

            _logger.LogInformation("TowerTelemetryWorker بدأ — دورة كل {Sec} ثانية", _options.IntervalSeconds);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    _cycle++;
                    await PollOnceAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "خطأ في دورة التلمترية");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, _options.IntervalSeconds)), stoppingToken);
                }
                catch (TaskCanceledException) { }
            }
        }

        internal async Task PollOnceAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var mikroTik = scope.ServiceProvider.GetService<MikroTikService>();
            var alerts = scope.ServiceProvider.GetService<AlertService>();
            var snmp = new SnmpClient(_options.SnmpTimeoutMs, retries: 1);

            // الأسماء تُلتقط مرةً واحدة لكل الدورة: الإشعارُ شاهدٌ على اسم البرج ساعة
            // السقوط، فلا يُستدلُّ به من صفٍّ قد يُعاد تسميته بعد ساعة.
            var towerNames = alerts == null
                ? new Dictionary<int, string>()
                : await db.TowerSites.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);

            // الانتقالاتُ تُجمع هنا وتُفرَز بعد الحفظ: إشعارٌ بخللٍ لم يُحفظ بعد
            // وعدٌ بكذبٍ إن فشل الحفظ، والعكسُ هو الذي يجعل الجرسَ يقرع لما وقع فعلاً.
            var transitions = new List<AlertService.TowerTransition>();

            // ---- الراوترات NAS ----
            var routers = await db.NasRouters
                .Include(n => n.MikroTikDevice)
                .ToListAsync(ct);

            var deviceIds = routers.Where(r => r.MikroTikDeviceId.HasValue)
                .Select(r => r.MikroTikDeviceId.Value).ToHashSet();
            foreach (var id in _apiSuccesses.Keys.Where(id => !deviceIds.Contains(id)
                || !TowerRouterStatus.IsFresh(_apiSuccesses[id], DateTime.Now)).ToList())
                _apiSuccesses.Remove(id);

            int online = 0;

            foreach (var router in routers)
            {
                ct.ThrowIfCancellationRequested();
                var target = ResolveHost(router.ManagementIp, router.VpnIp,
                    router.MikroTikDevice?.VpnIp, router.MikroTikDevice?.IpAddress);

                Func<Task<int?>> sessions = null;
                if (mikroTik != null && router.MikroTikDeviceId != null
                    && _options.PollSessionsEveryCycles > 0
                    && _cycle % _options.PollSessionsEveryCycles == 0)
                {
                    sessions = async () =>
                    {
                        var users = await mikroTik.GetActiveUsersByDeviceId(router.MikroTikDeviceId.Value);
                        return users?.Count;
                    };
                }

                await PollRouterAsync(router, () => ProbeAsync(snmp, target, "راوتر", router.Name, new[]
                {
                    SnmpClient.OidSysUpTime,
                    SnmpClient.OidMikrotikCpuLoad,
                    SnmpClient.OidMikrotikMemUsed,
                    SnmpClient.OidMikrotikMemTotal
                }, ct), sessions, ct);

                // صمت بروتوكول الإدارة لا يثبت انقطاع الخدمة، فلا يُرسل تنبيه سقوط NAS.
                if (TowerRouterStatus.Resolve(router.Status, router.LastSeenAt,
                    router.MikroTikDevice?.IsOnline, router.MikroTikDevice?.LastCheckedAt,
                    router.MikroTikDevice?.IsEnabled, DateTime.Now).Status == "Online")
                    online++;
            }

            // ---- نقاط الوصول ----
            var aps = await db.AccessPoints
                .Where(a => a.ManagementIp != null && a.ManagementIp != "")
                .ToListAsync(ct);

            int apOnline = 0;
            foreach (var ap in aps)
            {
                ct.ThrowIfCancellationRequested();

                var wasUp = ap.Status == "Online";
                var wasDown = ap.Status == "Offline";

                var apProbe = await ProbeAsync(snmp, ap.ManagementIp, "نقطة وصول", ap.Name,
                    new[] { SnmpClient.OidSysUpTime }, ct);

                // سطرٌ بعنوانٍ لا يُسألُ كانَ يرمي الدورةَ كلَّها في الهواءِ — فالحالُ
                // هنا «لم تُقرأْ» لا «سقطتْ»، ولا جرسَ على سؤالٍ لم يُطرَحْ.
                if (!apProbe.Asked)
                {
                    ap.Status = "Unknown";
                    continue;
                }

                if (apProbe.Values.Count > 0)
                {
                    ap.Status = "Online";
                    ap.LastSeenAt = DateTime.Now;
                    apOnline++;
                    if (alerts != null && wasDown)
                        transitions.Add(new AlertService.TowerTransition
                        {
                            DeviceType = "AccessPoint",
                            DeviceId = ap.Id,
                            DeviceName = ap.Name,
                            TowerSiteId = ap.TowerSiteId,
                            TowerName = towerNames.GetValueOrDefault(ap.TowerSiteId),
                            IsDown = false
                        });
                }
                else
                {
                    ap.Status = "Offline";
                    if (alerts != null && wasUp)
                        transitions.Add(new AlertService.TowerTransition
                        {
                            DeviceType = "AccessPoint",
                            DeviceId = ap.Id,
                            DeviceName = ap.Name,
                            TowerSiteId = ap.TowerSiteId,
                            TowerName = towerNames.GetValueOrDefault(ap.TowerSiteId),
                            IsDown = true
                        });
                }
            }

            // ---- أجهزة المشتركين — كل كم دورات ----
            int cpeOnline = 0, cpeTotal = 0;
            if (_options.PollCpeEveryCycles > 0 && _cycle % _options.PollCpeEveryCycles == 0)
            {
                var cpes = await db.SubscriberCpes
                    .Where(c => c.ManagementIp != null && c.ManagementIp != "")
                    .ToListAsync(ct);

                cpeTotal = cpes.Count;
                foreach (var cpe in cpes)
                {
                    ct.ThrowIfCancellationRequested();
                    var cpeProbe = await ProbeAsync(snmp, cpe.ManagementIp, "جهاز مشترك",
                        cpe.SerialNumber ?? cpe.Model ?? $"#{cpe.Id}",
                        new[] { SnmpClient.OidSysUpTime }, ct);

                    if (!cpeProbe.Asked)
                    {
                        cpe.Status = "Unknown";
                        continue;
                    }

                    if (cpeProbe.Values.Count > 0)
                    {
                        cpe.Status = "Online";
                        cpe.LastSeenAt = DateTime.Now;
                        cpeOnline++;
                    }
                    else
                    {
                        cpe.Status = "Offline";
                    }
                }
            }

            await db.SaveChangesAsync(ct);

            // بعد الحفظ لا قبله: الحالةُ استقرّت في القاعدة، فالإشعارُ الآن خبرٌ صادق
            // لا حدسٌ بما قد يلفظه SaveChanges. والتوزيعُ لا يرمي — فشلُ جرسٍ لا يُسقط دورة.
            foreach (var t in transitions)
            {
                ct.ThrowIfCancellationRequested();
                var written = await alerts.RaiseTowerTransitionAsync(t);
                if (written > 0)
                    _logger.LogWarning("{Kind}: {Device} في {Tower} — نُبه {Count} مستخدماً",
                        t.IsDown ? "⚠️ انقطاع" : "✅ عودة", t.DeviceName,
                        string.IsNullOrWhiteSpace(t.TowerName) ? "بلا برج" : t.TowerName, written);
            }

            if (routers.Count > 0 || aps.Count > 0)
                _logger.LogInformation("تلمترية دورة {Cycle}: راوترات {Online}/{Total} حية، AP {ApOnline}/{ApTotal}{Cpe}",
                    _cycle, online, routers.Count, apOnline, aps.Count,
                    cpeTotal > 0 ? $", CPE {cpeOnline}/{cpeTotal}" : "");
        }

        internal async Task PollRouterAsync(NasRouter router, Func<Task<SnmpProbe>> pollSnmp,
            Func<Task<int?>> pollSessions, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (router.MikroTikDevice?.IsEnabled == false)
            {
                router.Status = "Disabled";
                if (router.MikroTikDeviceId.HasValue) _apiSuccesses.Remove(router.MikroTikDeviceId.Value);
                return;
            }

            var now = DateTime.Now;
            var apiSeen = router.Status == TowerRouterStatus.ApiOnline
                && TowerRouterStatus.IsFresh(router.LastSeenAt, now) ? router.LastSeenAt : null;
            // نجاح SNMP بين جولتي API لا يمحو شاهد API الحديث في هذه الدورة التشغيلية.
            if (router.MikroTikDeviceId.HasValue
                && _apiSuccesses.TryGetValue(router.MikroTikDeviceId.Value, out var cachedApi)
                && TowerRouterStatus.IsFresh(cachedApi, now) && (apiSeen == null || cachedApi > apiSeen))
                apiSeen = cachedApi;
            var device = router.MikroTikDevice;
            if (device?.IsOnline == false && device.LastCheckedAt >= apiSeen)
                apiSeen = null;
            if (device?.IsOnline == true && TowerRouterStatus.IsFresh(device.LastCheckedAt, now)
                && (apiSeen == null || device.LastCheckedAt > apiSeen))
                apiSeen = device.LastCheckedAt;

            var probe = await pollSnmp();
            ct.ThrowIfCancellationRequested();
            var values = probe.Values;
            var snmpSucceeded = probe.Asked && values.Count > 0;
            if (snmpSucceeded)
            {
                bool HasNumber(string oid, out SnmpValue value)
                    => values.TryGetValue(oid, out value) && value != null
                        && value.Type is SnmpValueType.Integer or SnmpValueType.Counter32
                            or SnmpValueType.Gauge32 or SnmpValueType.TimeTicks or SnmpValueType.Counter64;
                var hasUp = HasNumber(SnmpClient.OidSysUpTime, out var up);
                var hasCpu = HasNumber(SnmpClient.OidMikrotikCpuLoad, out var cpu);
                var hasMemory = HasNumber(SnmpClient.OidMikrotikMemUsed, out var memUsed)
                    && HasNumber(SnmpClient.OidMikrotikMemTotal, out var memTotal)
                    && memTotal.ToLong() > 0;

                if (hasUp) router.UptimeSeconds = up.ToLong() / 100;
                if (hasCpu) router.CpuLoadPercent = cpu.ToLong();
                if (hasMemory)
                    router.MemoryUsedPercent = Math.Round(memUsed.ToLong() * 100.0
                        / values[SnmpClient.OidMikrotikMemTotal].ToLong(), 1);

                // القراءة الجزئية لا تجدّد صلاحية المقاييس المحتفظ بها.
                router.Status = hasUp && hasCpu && hasMemory ? "Online" : TowerRouterStatus.SnmpOnline;
                router.LastSeenAt = DateTime.Now;
            }
            else
            {
                router.Status = probe.Asked ? "Unreachable" : "Unknown";
            }

            // سؤال الجلسات مستقل عن صمت SNMP أو تعذّر توجيه سؤاله.
            if (pollSessions != null && router.MikroTikDeviceId != null)
            {
                try
                {
                    var count = await pollSessions();
                    ct.ThrowIfCancellationRequested();
                    if (count.HasValue)
                    {
                        router.ActiveSessions = count.Value;
                        apiSeen = DateTime.Now;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "فشل جلب الجلسات النشطة من {Router}", router.Name);
                }
            }

            var apiFresh = TowerRouterStatus.IsFresh(apiSeen, DateTime.Now);
            if (router.MikroTikDeviceId.HasValue)
            {
                if (apiFresh) _apiSuccesses[router.MikroTikDeviceId.Value] = apiSeen.Value;
                else _apiSuccesses.Remove(router.MikroTikDeviceId.Value);
            }
            if (!snmpSucceeded && apiFresh)
            {
                router.Status = TowerRouterStatus.ApiOnline;
                router.LastSeenAt = apiSeen;
            }
        }

        /// <summary>تعذّر السؤال غير الصمت، والصمت لا يثبت انقطاع الجهاز.</summary>
        internal sealed class SnmpProbe
        {
            public bool Asked { get; set; }
            public Dictionary<string, SnmpValue> Values { get; set; } = new Dictionary<string, SnmpValue>();
        }

        /// <summary>سبرٌ محروسٌ لسطرٍ واحدٍ: لا استثناءَ من جهازٍ يُسقط دورةَ التلمتريةِ.</summary>
        private async Task<SnmpProbe> ProbeAsync(SnmpClient snmp, string host, string kind,
            string device, string[] oids, CancellationToken ct)
        {
            var probe = new SnmpProbe();
            if (!SnmpClient.CanAddress(host))
            {
                // ليس خطأً يقعُ كلَّ دورةٍ بل عنواناً كُتبَ كذلكَ، فالإنذارُ في السجلِّ
                // صمْتٌ والشاشةُ تقرأُ «لم تُقرأْ» من حالةِ السطرِ لا من زحمةِ الكتابةِ.
                _logger.LogDebug("{Kind} {Device}: عنوانٌ لا يُسألُ من مقبسِ IPv4 ({Host}) — لم تُقرأْ",
                    kind, device, host);
                return probe;
            }

            try
            {
                probe.Values = await snmp.GetAsync(host.Trim(), _options.SnmpCommunity, oids)
                               ?? new Dictionary<string, SnmpValue>();
                probe.Asked = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "{Kind} {Device}: لم يُسألِ الجهازُ على 161 — اسمٌ لا يُحلُّ أو مقبسٌ رفضَ",
                    kind, device);
            }

            return probe;
        }

        private static string ResolveHost(params string[] candidates)
        {
            foreach (var c in candidates)
                if (!string.IsNullOrWhiteSpace(c))
                    return c.Trim();
            return null;
        }
    }
}
