using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace ISPSystem.Services
{
    /// <summary>
    /// لوحة المرور والشبكة الجغرافية. كل أرقامها مبنية على radacct، لأنه السجل الوحيد
    /// الذي يحمل «متى» و«كم بايت» معاً: عمودُ حالةٍ في جدول الأبراج لا يحكي شيئاً
    /// عن ساعة الذروة ولا عمن أكل الوصلة.
    ///
    /// لا كتابة هنا إطلاقاً ولا لمس للراوترات — قراءةٌ من قاعدة RADIUS وقاعدة
    /// التطبيق، والخريطة تُبنى من الإحداثيات المخزّنة.
    ///
    /// المنحنى والراوتراتُ والأبراجُ ملكُ الشركة كلها (بنيةٌ لا أسماء)، أما «أثقل
    /// المستهلكين» فهو قائمةُ مشتركين بأسمائهم وهواتفهم وباقاتهم — فتُحاسَب على مركز
    /// صاحب الاستهلاك كما يُحاسَب ملخّصُ المشترك.
    /// </summary>
    public class NetworkTrafficService
    {
        /// <summary>
        /// سقفُ الأسطر المقروءة للنافذة: radacct الحيّ قد يحمل مئات الآلاف، ولوحةٌ
        /// تُنهي الطلب بتعذّر الوصول أسوأ من لوحة تقول «ضيّق المدة».
        /// </summary>
        private const int MaxSpans = 60_000;

        /// <summary>عند هذه النسبة من السعة تُعد الوصلة مُشبعة وإن لم تسقط.</summary>
        internal const double SaturatedPercent = 85;

        /// <summary>حلقة محاسبية بفترة صلاحية: البداية من المحاسب، والنهاية acctstoptime.</summary>
        private class Span
        {
            public string Username { get; set; }
            public string NasIp { get; set; }
            public DateTime Start { get; set; }
            public DateTime End { get; set; }
            public long BytesIn { get; set; }
            public long BytesOut { get; set; }
            public bool IsOpen { get; set; }

            /// <summary>ثواني الحلقة، وواحدة على الأقل كي تُقسم بلا قسمة على صفر.</summary>
            public double Seconds => Math.Max(1, (End - Start).TotalSeconds);

            public double Overlap(DateTime from, DateTime to)
            {
                var a = Start > from ? Start : from;
                var b = End < to ? End : to;
                return b > a ? (b - a).TotalSeconds : 0;
            }
        }

        private class Bucket
        {
            public DateTime At { get; set; }
            public DateTime To { get; set; }
            public double BytesIn { get; set; }
            public double BytesOut { get; set; }
            public int Sessions { get; set; }
        }

        private class NasHint
        {
            public string Name { get; set; }
            public int? TowerId { get; set; }
            public string Tower { get; set; }
            public string Status { get; set; }
        }

        private class NasRow
        {
            public string NasIp { get; set; }
            public string NasName { get; set; }
            public string TowerName { get; set; }
            public int? TowerId { get; set; }
            public int Sessions { get; set; }
            public int OnlineSessions { get; set; }
            public int Users { get; set; }
            public long BytesIn { get; set; }
            public long BytesOut { get; set; }
            public double AvgMbps { get; set; }
            public double PeakMbps { get; set; }
            public string RouterStatus { get; set; }
            public bool Mapped => !string.IsNullOrWhiteSpace(NasName);
        }

        private class LinkRow
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Ends { get; set; }
            public string LinkRole { get; set; }
            public string Band { get; set; }
            public bool IsBackup { get; set; }
            public bool IsExternal { get; set; }
            public int? CapacityMbps { get; set; }
            public double? TxMbps { get; set; }
            public double? RxMbps { get; set; }
            public double? UtilizationPercent { get; set; }
            public double? SignalDbm { get; set; }
            public long? ErrorSeconds { get; set; }
            public string Status { get; set; }
            public string Health { get; set; }
            public DateTime? LastUpAt { get; set; }
            public DateTime? LastDownAt { get; set; }
            public DateTime? LastSeenAt { get; set; }
            public bool Stale { get; set; }
        }

        private class UserAcc
        {
            public string Name { get; set; }

            /// <summary>
            /// الاسم كما كتبه المحاسب (بال Realm غالباً): البطاقة تُطلب مجرّداً، أما
            /// radreply فيُكتب فيه الحدّ بالاسم الكامل، فبغير هذا يضيع سقف المشترك.
            /// </summary>
            public string RawName { get; set; }

            public long BytesIn { get; set; }
            public long BytesOut { get; set; }
            public double ActiveSeconds { get; set; }
            public int Sessions { get; set; }
            public double PeakMbps { get; set; }
            public string NasIp { get; set; }
        }

        private class RouterRow
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Status { get; set; }
            public string ManagementIp { get; set; }
            public double? Cpu { get; set; }
            public double? Memory { get; set; }
            public int? Sessions { get; set; }
            public DateTime? LastSeenAt { get; set; }
            public bool Stale { get; set; }
            public int? TowerId { get; set; }
        }

        private class TowerLive
        {
            public int Sessions { get; set; }
            public long Bytes { get; set; }
            public HashSet<string> Users { get; } = new(StringComparer.OrdinalIgnoreCase);
        }

        private readonly string _connectionString;
        private readonly AppDbContext _db;
        private readonly ILogger<NetworkTrafficService> _logger;
        private readonly BranchScopeService _branches;

        public NetworkTrafficService(IConfiguration config, AppDbContext db,
            ILogger<NetworkTrafficService> logger, BranchScopeService branches)
        {
            _connectionString = RadiusService.ResolveConnectionString(config);
            _db = db;
            _logger = logger;
            _branches = branches;
        }

        private bool HasRadius => !string.IsNullOrWhiteSpace(_connectionString);

        // ============ 1) لوحة المرور ============

        /// <summary>
        /// المنحنى الزمني + توزيعٌ على الراوترات + صحة الوصلات + ما يجب الانتباه إليه.
        /// </summary>
        public async Task<object> GetBoardAsync(int hours = 24)
        {
            hours = Math.Clamp(hours, 1, 720);
            var end = DateTime.Now;
            var start = end.AddHours(-hours);
            var bucketMinutes = BucketMinutes(hours);
            var windowSeconds = Math.Max(1, (end - start).TotalSeconds);

            var (spans, truncated) = await ReadSpansAsync(start, end);
            var nasNames = await ResolveNasAsync();
            var buckets = BuildBuckets(start, end, bucketMinutes, spans);
            var perNas = AggregatePerNas(spans, nasNames, bucketMinutes, start, end, windowSeconds);
            var links = await ReadLinksAsync();

            // «استهلاك النافذة» حرفياً: حلقةٌ بدأت قبلها لا تُنسب whole، وإلا بدا
            // اتصالٌ عمره ثلاثة أيام كأنه استُهلك في آخر أربع وعشرين ساعة.
            var bytesIn = (long)Math.Round(buckets.Sum(b => b.BytesIn));
            var bytesOut = (long)Math.Round(buckets.Sum(b => b.BytesOut));
            Bucket peakBucket = null;
            double peakMbps = 0;
            foreach (var b in buckets)
            {
                var mbps = MbpsOf(b, end);
                // ذروةٌ صفر لا تُروى: «لا قمة» أصدق من قمةٍ عند أول دلوٍ فارغ
                if (mbps <= 0) continue;
                if (peakBucket != null && mbps <= peakMbps) continue;
                peakBucket = b;
                peakMbps = mbps;
            }
            var openNow = spans.Count(s => s.IsOpen);

            return new
            {
                generatedAt = end,
                windowHours = hours,
                bucketMinutes,
                from = start,
                to = end,
                sessionsRead = spans.Count,
                truncated,
                hint = truncated
                    ? $"النافذة تحوي أكثر من {MaxSpans:N0} حلقة محاسبية، والأقدم منها لم يُقرأ — ضيّق المدة لتأخذ الرقم كاملاً"
                    : null,
                totals = new
                {
                    bytesIn,
                    bytesOut,
                    bytesHuman = RadiusSessionService.FormatBytes(bytesIn + bytesOut),
                    // المتوسط على زمن النافذة: «كم جرى على الشبكة في اليوم» لا «كم سرعة الجلسة»
                    avgMbps = Math.Round((bytesIn + bytesOut) * 8.0 / 1_000_000.0 / windowSeconds, 2),
                    peakMbps = Math.Round(peakMbps, 2),
                    peakAt = peakBucket?.At,
                    onlineNow = openNow,
                    usersNow = spans.Where(s => s.IsOpen).Select(s => Bare(s.Username))
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    activeUsers = spans.Select(s => Bare(s.Username)).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    nasCount = perNas.Count,
                    unmappedNas = perNas.Count(n => !n.Mapped),
                    linksDown = links.Count(l => l.Health == "down"),
                    linksSaturated = links.Count(l => l.Health == "saturated")
                },
                buckets = buckets.Select(b => new
                {
                    t = b.At,
                    mbps = Math.Round(MbpsOf(b, end), 2),
                    mbpsIn = Math.Round(b.BytesIn * 8.0 / 1_000_000.0 / BucketSeconds(b, end), 2),
                    mbpsOut = Math.Round(b.BytesOut * 8.0 / 1_000_000.0 / BucketSeconds(b, end), 2),
                    gb = Math.Round((b.BytesIn + b.BytesOut) / 1_073_741_824.0, 3),
                    sessions = b.Sessions
                }).ToList(),
                nas = perNas.Select(n => new
                {
                    nasIp = n.NasIp,
                    nasName = n.NasName,
                    towerName = n.TowerName,
                    towerId = n.TowerId,
                    sessions = n.Sessions,
                    onlineSessions = n.OnlineSessions,
                    users = n.Users,
                    bytesIn = n.BytesIn,
                    bytesOut = n.BytesOut,
                    bytesHuman = RadiusSessionService.FormatBytes(n.BytesIn + n.BytesOut),
                    avgMbps = Math.Round(n.AvgMbps, 2),
                    peakMbps = Math.Round(n.PeakMbps, 2),
                    mapped = n.Mapped,
                    routerStatus = n.RouterStatus
                }).ToList(),
                links = links.Select(LinkDto).ToList(),
                alerts = BuildAlerts(perNas, links),
                note = spans.Count == 0
                    ? "لا حلقات محاسبية في هذه النافذة — اللوحة تُبنى من radacct، فإمّا أن المحاسب لا يكتب أو أن النافذة أقدم من السجل"
                    : null
            };
        }

        // ============ 2) أعلى المستهلكين ============

        /// <summary>
        /// المتوسط محسوبٌ على زمن اتصال المشترك نفسه لا على زمن النافذة: وإلا بدا
        /// مشترَكُ ليلٍ طويلٍ هادئٍ كأنه يسرق عرضاً النطاق نهاراً.
        /// </summary>
        public async Task<object> GetTopConsumersAsync(int hours = 24, int take = 25)
        {
            hours = Math.Clamp(hours, 1, 720);
            take = Math.Clamp(take, 1, 200);
            var end = DateTime.Now;
            var start = end.AddHours(-hours);
            var bucketMinutes = BucketMinutes(hours);

            var (spans, truncated) = await ReadSpansAsync(start, end);
            var nasNames = await ResolveNasAsync();

            var accs = new Dictionary<string, UserAcc>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in spans)
            {
                var key = Bare(s.Username);
                if (string.IsNullOrEmpty(key)) continue;
                if (!accs.TryGetValue(key, out var acc))
                    accs[key] = acc = new UserAcc { Name = key };
                acc.Sessions++;
                if (string.IsNullOrEmpty(acc.RawName)) acc.RawName = s.Username;
                if (!string.IsNullOrWhiteSpace(s.NasIp)) acc.NasIp = s.NasIp;

                var from = s.Start < start ? start : s.Start;
                var to = s.End > end ? end : s.End;

                // المحاسب يرسل مجموع الحلقة لا عينات لحظية، فمعدلُ الجلسة يسري على
                // كل قطعها بالقيمة نفسها: «الذروة» هنا أرفعُ جلسةٍ له لا أغلى ثانية.
                var rate = (s.BytesIn + s.BytesOut) * 8.0 / 1_000_000.0 / s.Seconds;
                if (rate > acc.PeakMbps) acc.PeakMbps = rate;

                if (to <= from) continue;
                // البايت يُقطع بقدر ما جرى داخل النافذة: المحاسب يعطي مجموع الحلقة
                // كاملاً، وإلا نُحمّل يوماً استهلاكَ ثلاثة.
                var share = (to - from).TotalSeconds / s.Seconds;
                acc.BytesIn += (long)Math.Round(s.BytesIn * share);
                acc.BytesOut += (long)Math.Round(s.BytesOut * share);
                acc.ActiveSeconds += (to - from).TotalSeconds;
            }

            var names = accs.Keys.ToList();
            // البطاقة باسم المحاسب الكامل: قاعدةُ التطبيق تخزّن clients.Username كما
            // تُرسله للراديو (بالـ Realm غالباً)، فالبحث بالمجرّد وحده يترك كل
            // المستهلكين بلا اسمٍ ولا رقمٍ ولا باقة — لوحةٌ عمياء عمن تراهم.
            var forms = names.Concat(accs.Values.Select(a => a.RawName)).ToList();
            var clientInfo = await ClientHintsAsync(forms);
            var rates = await RatesAsync(forms);

            // ثلاثُ محاولاتٍ للارتباط بالبطاقة، تُستعمل للترشيح وللتزيين معاً: صفٌّ
            // يُحجب صاحبُه عن الحارس ثم يظهر في القائمة لأن التزيين وجدَه بغير الطريق
            // الذي وجدَه الترشيح — خطأٌ في الأمان لا في الزينة.
            ClientHint HintOf(UserAcc a)
            {
                if (clientInfo.TryGetValue(a.Name ?? "", out var found)) return found;
                if (!string.IsNullOrWhiteSpace(a.RawName) && clientInfo.TryGetValue(a.RawName, out found)) return found;
                return clientInfo.TryGetValue(Bare(a.Name), out found) ? found : null;
            }

            var scope = await _branches.CurrentAsync();
            IEnumerable<UserAcc> ranked = accs.Values.OrderByDescending(a => a.BytesIn + a.BytesOut);
            if (scope != null && !scope.Unrestricted)
            {
                // الاستهلاكُ بلا بطاقةٍ تُسمّي صاحبه لا يُنسَب إلى مركز، فلا يُرى عند
                // المُقيَّد: «من هذا المشترك؟» سؤالُ المالك لا أولُ فنيٍّ يفتح اللوحة.
                // والترشيحُ قبل القطعِ لا بعده: «أثقل خمسة» عند الموظّف يجب أن تكون
                // خمسةَ مركزه، لا بقيةً قائمةٍ قطعَها ترتيبُ الشركة.
                ranked = ranked.Where(a => scope.Sees(HintOf(a)?.BranchId));
            }

            var rows = ranked
                .Take(take)
                .Select(a =>
                {
                    var c = HintOf(a);
                    rates.TryGetValue(a.RawName ?? "", out var rate);
                    if (string.IsNullOrEmpty(rate)) rates.TryGetValue(a.Name, out rate);
                    if (string.IsNullOrEmpty(rate)) rates.TryGetValue(Bare(a.Name), out rate);
                    nasNames.TryGetValue(a.NasIp ?? "", out var nas);

                    var limit = DownMbps(!string.IsNullOrEmpty(rate) ? rate : c?.PlanSpeed);
                    var avg = a.ActiveSeconds > 0
                        ? (a.BytesIn + a.BytesOut) * 8.0 / 1_000_000.0 / a.ActiveSeconds
                        : 0;

                    return (object)new
                    {
                        username = a.Name,
                        fullName = c?.FullName,
                        phone = c?.Phone,
                        planName = c?.PlanName,
                        planSpeed = FirstNonEmpty(rate, c?.PlanSpeed),
                        nasIp = a.NasIp,
                        nasName = nas?.Name,
                        towerName = nas?.Tower,
                        clientId = c?.Id,
                        sessions = a.Sessions,
                        activeMinutes = Math.Round(a.ActiveSeconds / 60.0, 1),
                        bytesIn = a.BytesIn,
                        bytesOut = a.BytesOut,
                        bytesHuman = RadiusSessionService.FormatBytes(a.BytesIn + a.BytesOut),
                        gb = Math.Round((a.BytesIn + a.BytesOut) / 1_073_741_824.0, 2),
                        avgMbps = Math.Round(avg, 2),
                        peakMbps = Math.Round(a.PeakMbps, 2),
                        planLimitMbps = limit > 0 ? Math.Round(limit, 1) : (double?)null,
                        // ذروةٌ فوق حدّ الباقة: إمّا حدٌّ أوسع مما دُفع له، أو أن
                        // المحاسب يُقرّب. لا يُقال «سرقة» بلا بينة.
                        overPlan = limit > 0 && a.PeakMbps > limit * 1.05
                    };
                })
                .ToList();

            return new
            {
                windowHours = hours,
                bucketMinutes,
                from = start,
                to = end,
                truncated,
                rows,
                note = rows.Count == 0 ? "لا استهلاكاً مسجّلاً في هذه النافذة" : null
            };
        }

        // ============ 3) الخريطة ============

        /// <summary>
        /// الأبراج بإحداثياتها وصحة ما عليها، ووصلات PTP بينها، ومتصلوها الآن من
        /// radacct. الأبراج بلا إحداثيات تُردّ قائمةً مستقلة: إخفاؤها عن الخريطة
        /// إخفاءٌ لجزء من الشبكة عن العين.
        /// </summary>
        public async Task<object> GetMapAsync()
        {
            var towers = await _db.TowerSites
                .OrderBy(t => t.Name)
                .Select(t => new
                {
                    t.Id, t.Name, t.Code, t.Region, t.Location, t.IsActive, t.Notes,
                    t.Latitude, t.Longitude,
                    ApCount = t.AccessPoints.Count
                })
                .ToListAsync();

            var routerReadings = await _db.NasRouters
                .Select(n => new
                {
                    n.Id, n.Name, n.Status, n.ManagementIp, n.CpuLoadPercent, n.MemoryUsedPercent,
                    n.ActiveSessions, n.LastSeenAt, n.TowerSiteId,
                    HasMetrics = n.CpuLoadPercent != null && n.MemoryUsedPercent != null && n.UptimeSeconds != null,
                    DeviceOnline = n.MikroTikDevice != null ? (bool?)n.MikroTikDevice.IsOnline : null,
                    DeviceLastCheckedAt = n.MikroTikDevice != null ? n.MikroTikDevice.LastCheckedAt : null,
                    DeviceEnabled = n.MikroTikDevice != null ? (bool?)n.MikroTikDevice.IsEnabled : null
                })
                .ToListAsync();
            var now = DateTime.Now;
            var routers = routerReadings.Select(n =>
                {
                    var reading = TowerRouterStatus.Resolve(n.Status, n.LastSeenAt, n.DeviceOnline,
                        n.DeviceLastCheckedAt, n.DeviceEnabled, now, n.HasMetrics);
                    return new RouterRow
                    {
                        Id = n.Id, Name = n.Name, Status = reading.Status, ManagementIp = n.ManagementIp,
                        Cpu = n.CpuLoadPercent, Memory = n.MemoryUsedPercent,
                        Sessions = n.ActiveSessions, LastSeenAt = reading.LastSeenAt,
                        Stale = reading.IsStale, TowerId = n.TowerSiteId
                    };
                })
                .GroupBy(r => r.TowerId ?? 0)
                .ToDictionary(g => g.Key, g => g.ToList());

            var links = await _db.PtpLinks
                .Where(l => l.FromTowerSiteId != null || l.ToTowerSiteId != null)
                .Select(l => new
                {
                    l.Id, l.Name, l.FromTowerSiteId, l.ToTowerSiteId, l.FromEndpoint, l.ToEndpoint,
                    l.Status, l.CapacityMbps, l.TxMbps, l.RxMbps, l.UtilizationPercent, l.SignalDbm,
                    l.DistanceKm, l.LinkRole, l.IsBackup, l.IsExternalTower, l.LastSeenAt
                })
                .ToListAsync();

            var dayEnd = DateTime.Now;
            var dayStart = dayEnd.AddHours(-24);
            var (daySpans, _) = await ReadSpansAsync(dayStart, dayEnd);
            var nasNames = await ResolveNasAsync();

            var perTower = new Dictionary<int, TowerLive>();
            foreach (var g in daySpans.GroupBy(s => s.NasIp ?? ""))
            {
                if (!nasNames.TryGetValue(g.Key, out var hint) || hint.TowerId == null) continue;
                if (!perTower.TryGetValue(hint.TowerId.Value, out var live))
                    perTower[hint.TowerId.Value] = live = new TowerLive();
                // «حيّة» تعني مفتوحة الآن لا ما جرى في اليوم: وإلا صار عدّاد الخريطة
                // ينافسه عدّاد اللوحة بمعنىً مختلف.
                var liveSpans = g.Where(s => s.IsOpen).ToList();
                live.Sessions += liveSpans.Count;
                // والبايت بقدر ما جرى داخل اليوم لا مجموع الحلقة كلها.
                live.Bytes += (long)Math.Round(g.Sum(s =>
                {
                    var ov = s.Overlap(dayStart, dayEnd);
                    return ov <= 0 ? 0 : (s.BytesIn + s.BytesOut) * ov / s.Seconds;
                }));
                foreach (var u in liveSpans.Select(s => Bare(s.Username))) live.Users.Add(u);
            }

            var located = new List<object>();
            var unlocated = new List<object>();
            double? minLat = null, maxLat = null, minLng = null, maxLng = null;

            foreach (var t in towers)
            {
                perTower.TryGetValue(t.Id, out var live);
                routers.TryGetValue(t.Id, out var towerRouters);
                towerRouters ??= new List<RouterRow>();
                var health = TowerHealth(towerRouters);
                var towerLinks = links.Where(l => l.FromTowerSiteId == t.Id || l.ToTowerSiteId == t.Id).ToList();

                var hasCoords = t.Latitude.HasValue && t.Longitude.HasValue
                    && (t.Latitude.Value != 0 || t.Longitude.Value != 0);

                if (!hasCoords)
                {
                    unlocated.Add(new
                    {
                        id = t.Id, name = t.Name, code = t.Code, region = t.Region,
                        location = t.Location, health, isActive = t.IsActive,
                        routers = towerRouters.Count, linkCount = towerLinks.Count,
                        onlineSessions = live?.Sessions ?? 0
                    });
                    continue;
                }

                var lat = (double)t.Latitude.Value;
                var lng = (double)t.Longitude.Value;
                minLat = minLat == null || lat < minLat ? lat : minLat;
                maxLat = maxLat == null || lat > maxLat ? lat : maxLat;
                minLng = minLng == null || lng < minLng ? lng : minLng;
                maxLng = maxLng == null || lng > maxLng ? lng : maxLng;

                located.Add(new
                {
                    id = t.Id, name = t.Name, code = t.Code, region = t.Region,
                    lat, lng, isActive = t.IsActive, health, notes = t.Notes,
                    routers = towerRouters.Select(r => new
                    {
                        r.Id, r.Name, r.Status, r.ManagementIp, cpu = r.Cpu, memory = r.Memory,
                        sessions = r.Sessions, lastSeenAt = r.LastSeenAt,
                        stale = r.Stale
                    }),
                    accessPoints = t.ApCount,
                    linkCount = towerLinks.Count,
                    onlineSessions = live?.Sessions ?? 0,
                    onlineUsers = live?.Users.Count ?? 0,
                    bytes24h = live == null ? "0 B" : RadiusSessionService.FormatBytes(live.Bytes)
                });
            }

            var edgeRows = links.Select(l =>
            {
                var util = l.UtilizationPercent ?? UtilOf(l.TxMbps, l.RxMbps, l.CapacityMbps);
                var health = LinkHealth(l.Status, util, l.LastSeenAt);
                return (
                    Health: health,
                    Dto: (object)new
                    {
                        id = l.Id, name = l.Name,
                        fromTowerId = l.FromTowerSiteId, toTowerId = l.ToTowerSiteId,
                        from = l.FromEndpoint, to = l.ToEndpoint,
                        status = l.Status,
                        health,
                        capacityMbps = l.CapacityMbps, txMbps = l.TxMbps, rxMbps = l.RxMbps,
                        utilizationPercent = util, signalDbm = l.SignalDbm, distanceKm = l.DistanceKm,
                        linkRole = l.LinkRole, isBackup = l.IsBackup, isExternal = l.IsExternalTower,
                        lastSeenAt = l.LastSeenAt
                    });
            }).ToList();

            return new
            {
                generatedAt = DateTime.Now,
                towers = located,
                unlocated,
                links = edgeRows.Select(e => e.Dto).ToList(),
                bounds = located.Count == 0 ? null : new
                {
                    minLat, maxLat, minLng, maxLng,
                    spread = located.Count < 2
                },
                stats = new
                {
                    towers = towers.Count,
                    located = located.Count,
                    unlocated = unlocated.Count,
                    routers = routers.Values.Sum(g => g.Count),
                    onlineRouters = routers.Values.Sum(g => g.Count(r => r.Status == "Online")),
                    offlineRouters = routers.Values.Sum(g => g.Count(r => r.Status == "Unreachable")),
                    accessPoints = towers.Sum(t => t.ApCount),
                    links = links.Count,
                    downLinks = edgeRows.Count(e => e.Health == "down"),
                    saturatedLinks = edgeRows.Count(e => e.Health == "saturated"),
                    onlineSessions = daySpans.Count(s => s.IsOpen)
                },
                note = located.Count == 0
                    ? "لا برج بإحداثيات محفوظة — أضف خط العرض والطول في شاشة الأبراج لتُرسَم الخريطة"
                    : null
            };
        }

        // ============ 4) صحة الوصلات ============

        /// <summary>سطور الوصلات للتصدير الخارجي — نفس الحساب، بصيغة الشاشة.</summary>
        public async Task<List<object>> GetLinkRowsAsync()
            => (await ReadLinksAsync()).Select(LinkDto).ToList();

        /// <summary>
        /// صحة الوصلات من الأعمدة التي يملؤها سبرُ الراديو. لا تُختلق الأرقام:
        /// الوصلة التي لا تلمترية لها تُقال كذلك، وإلا بدا ميتُ الرصد حيّاً.
        /// </summary>
        private async Task<List<LinkRow>> ReadLinksAsync()
        {
            var rows = await _db.PtpLinks
                .OrderBy(l => l.Name)
                .Select(l => new
                {
                    l.Id, l.Name, l.Status, l.CapacityMbps, l.TxMbps, l.RxMbps, l.UtilizationPercent,
                    l.SignalDbm, l.ErrorSeconds, l.LastUpAt, l.LastDownAt, l.LastSeenAt,
                    l.LinkRole, l.IsBackup, l.IsExternalTower, l.Band,
                    From = l.FromTowerSite.Name, To = l.ToTowerSite.Name,
                    l.FromEndpoint, l.ToEndpoint
                })
                .ToListAsync();

            var now = DateTime.Now;
            return rows.Select(l =>
            {
                var util = l.UtilizationPercent ?? UtilOf(l.TxMbps, l.RxMbps, l.CapacityMbps);
                return new LinkRow
                {
                    Id = l.Id,
                    Name = l.Name,
                    Ends = $"{FirstNonEmpty(l.From, l.FromEndpoint, "—")} ← {FirstNonEmpty(l.To, l.ToEndpoint, "—")}",
                    LinkRole = l.LinkRole,
                    Band = l.Band,
                    IsBackup = l.IsBackup,
                    IsExternal = l.IsExternalTower,
                    CapacityMbps = l.CapacityMbps,
                    TxMbps = l.TxMbps,
                    RxMbps = l.RxMbps,
                    UtilizationPercent = util == null ? null : Math.Round(util.Value, 1),
                    SignalDbm = l.SignalDbm,
                    ErrorSeconds = l.ErrorSeconds,
                    Status = l.Status,
                    Health = LinkHealth(l.Status, util, l.LastSeenAt),
                    LastUpAt = l.LastUpAt,
                    LastDownAt = l.LastDownAt,
                    LastSeenAt = l.LastSeenAt,
                    Stale = l.LastSeenAt == null || now - l.LastSeenAt > RadioLinkSync.FreshWindow
                };
            }).ToList();
        }

        private static object LinkDto(LinkRow l) => new
        {
            id = l.Id,
            name = l.Name,
            ends = l.Ends,
            linkRole = l.LinkRole,
            band = l.Band,
            isBackup = l.IsBackup,
            isExternal = l.IsExternal,
            capacityMbps = l.CapacityMbps,
            txMbps = l.TxMbps,
            rxMbps = l.RxMbps,
            utilizationPercent = l.UtilizationPercent,
            signalDbm = l.SignalDbm,
            errorSeconds = l.ErrorSeconds,
            status = l.Status,
            health = l.Health,
            lastUpAt = l.LastUpAt,
            lastDownAt = l.LastDownAt,
            lastSeenAt = l.LastSeenAt,
            stale = l.Stale
        };

        /// <summary>
        /// التنبيه بالأخطر أولاً: ساقطةٌ قبل مُشبعة، ومُشبعةٌ قبل صامتة. اللوحة تُفتح
        /// وقت العطل، والترتيب هو ما يُقرأ أولًا.
        /// </summary>
        private static List<object> BuildAlerts(List<NasRow> nas, List<LinkRow> links)
        {
            var alerts = new List<(int Rank, object Row)>();

            foreach (var l in links)
            {
                switch (l.Health)
                {
                    case "down":
                        if (!l.IsBackup)
                            alerts.Add((0, new { level = "error", kind = "link", linkId = l.Id,
                                title = $"وصلتٌ ساقطة: {l.Name}", detail = l.Ends }));
                        break;
                    case "saturated":
                        alerts.Add((1, new { level = "warn", kind = "link", linkId = l.Id,
                            title = $"وصلتٌ مُشبعة {l.UtilizationPercent}%: {l.Name}",
                            detail = $"اقتربت من سعتها {l.CapacityMbps}M — الذروة ستتقطّع" }));
                        break;
                    case "degraded":
                        alerts.Add((2, new { level = "warn", kind = "link", linkId = l.Id,
                            title = $"وصلتٌ متدهورة: {l.Name}", detail = l.Ends }));
                        break;
                    case "stale":
                        alerts.Add((3, new { level = "info", kind = "link", linkId = l.Id,
                            title = $"لا تلمترية للوصلة: {l.Name}",
                            detail = "آخر قراءةٍ أقدم من ١٥ دقيقة — حلقة سبر الراديو معطّلة أو بلا بيانات دخول" }));
                        break;
                }
            }

            foreach (var n in nas)
            {
                if (!n.Mapped)
                    alerts.Add((4, new { level = "info", kind = "nas", linkId = (int?)null,
                        title = $"راوتر غير مربوط بالجرد: {n.NasIp}",
                        detail = $"{n.Sessions} جلسة عليه لا تُعرف أبراجها — أضِفه في شاشة الراوترات" }));
                else if (string.Equals(n.RouterStatus, "Unreachable", StringComparison.OrdinalIgnoreCase))
                    alerts.Add((1, new { level = "warn", kind = "nas", linkId = (int?)null,
                        title = $"راوترٌ لا يجيب للسبر: {n.NasName}",
                        detail = $"ومع ذلك له {n.OnlineSessions} جلسة مفتوحة في المحاسب — إمّا أنه صامتٌ عن SNMP أو أن الجلسات يتيمة" }));
            }

            return alerts.OrderBy(a => a.Rank).Select(a => a.Row).ToList();
        }

        // ============ القراءة من radacct ============

        private async Task<(List<Span> Spans, bool Truncated)> ReadSpansAsync(DateTime start, DateTime end)
        {
            var truncated = false;
            var list = new List<Span>();
            if (!HasRadius) return (list, false);

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    @"SELECT username, nasipaddress, acctstarttime, acctstoptime, acctupdatetime,
                             acctinputoctets, acctoutputoctets
                      FROM radacct
                      WHERE acctstarttime IS NOT NULL AND acctstarttime < @end
                        AND (acctstoptime IS NULL OR acctstoptime > @start)
                      ORDER BY acctstarttime DESC
                      LIMIT @cap", conn);
                cmd.Parameters.AddWithValue("@start", start);
                cmd.Parameters.AddWithValue("@end", end);
                cmd.Parameters.AddWithValue("@cap", MaxSpans + 1);

                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var started = Convert.ToDateTime(r.GetValue(2));
                    var stop = r.IsDBNull(3) ? (DateTime?)null : Convert.ToDateTime(r.GetValue(3));
                    var update = r.IsDBNull(4) ? (DateTime?)null : Convert.ToDateTime(r.GetValue(4));
                    var isOpen = stop == null;

                    // المفتوحة تنتهي عند آخر تحديث لا عند «الآن»: المحاسب قد يصمت
                    // ساعة، فتمديدُها إلى الآن يطيل الجلسة ويُخفض معدلها قسراً.
                    var tail = isOpen ? (update ?? started) : stop.Value;
                    if (tail < started) tail = started;

                    list.Add(new Span
                    {
                        Username = Str(r, 0),
                        NasIp = Str(r, 1),
                        Start = started,
                        End = tail,
                        BytesIn = CLong(r, 5),
                        BytesOut = CLong(r, 6),
                        IsOpen = isOpen
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ReadSpansAsync failed");
            }

            if (list.Count > MaxSpans)
            {
                truncated = true;
                list = list.Take(MaxSpans).ToList();
            }
            return (list, truncated);
        }

        /// <summary>
        /// توزيع البايتات على القطع بقدر تداخل الحلقة مع كل قطعة: جلسةٌ بدأت قبل
        /// النافذة وانتهت بعدها لا تُنسب whole لقطعةٍ واحدة.
        /// </summary>
        private static List<Bucket> BuildBuckets(DateTime start, DateTime end, int bucketMinutes, List<Span> spans)
        {
            var count = Math.Max(1, (int)Math.Ceiling((end - start).TotalMinutes / bucketMinutes));
            var buckets = new List<Bucket>(count);
            for (var i = 0; i < count; i++)
            {
                var at = start.AddMinutes(i * (double)bucketMinutes);
                buckets.Add(new Bucket { At = at, To = at.AddMinutes(bucketMinutes) });
            }

            foreach (var s in spans)
            {
                var first = FirstBucket(buckets, s.Start);
                var last = FirstBucket(buckets, s.End);
                for (var i = first; i <= last && i < buckets.Count; i++)
                {
                    var b = buckets[i];
                    var ov = s.Overlap(b.At, b.To);
                    if (ov <= 0) continue;
                    var share = ov / s.Seconds;
                    b.BytesIn += s.BytesIn * share;
                    b.BytesOut += s.BytesOut * share;
                    b.Sessions++;
                }
            }
            return buckets;
        }

        private static int FirstBucket(List<Bucket> buckets, DateTime at)
        {
            for (var i = 0; i < buckets.Count; i++)
                if (buckets[i].To > at) return i;
            return Math.Max(0, buckets.Count - 1);
        }

        private static List<NasRow> AggregatePerNas(List<Span> spans, Dictionary<string, NasHint> nasNames,
            int bucketMinutes, DateTime start, DateTime end, double windowSeconds)
        {
            return spans.GroupBy(s => s.NasIp ?? "")
                .Select(g =>
                {
                    var local = BuildBuckets(start, end, bucketMinutes, g.ToList());
                    var peak = local.Count == 0 ? 0 : local.Max(b => MbpsOf(b, end));
                    nasNames.TryGetValue(g.Key, out var hint);
                    // نفس تقطيع النافذة أعلاه: ما جرى على هذا الراوتر داخل النافذة فقط
                    var bytes = (long)Math.Round(local.Sum(b => b.BytesIn + b.BytesOut));
                    return new NasRow
                    {
                        NasIp = g.Key,
                        NasName = hint?.Name,
                        TowerName = hint?.Tower,
                        TowerId = hint?.TowerId,
                        Sessions = g.Count(),
                        OnlineSessions = g.Count(s => s.IsOpen),
                        Users = g.Select(s => Bare(s.Username)).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                        BytesIn = (long)Math.Round(local.Sum(b => b.BytesIn)),
                        BytesOut = (long)Math.Round(local.Sum(b => b.BytesOut)),
                        AvgMbps = bytes * 8.0 / 1_000_000.0 / Math.Max(1, windowSeconds),
                        PeakMbps = peak,
                        RouterStatus = hint?.Status
                    };
                })
                .OrderByDescending(n => n.BytesIn + n.BytesOut)
                .ToList();
        }

        // ============ الربط بالراوترات ============

        /// <summary>
        /// عنوان NAS ← اسم الراوتر وبرجه. المطابقة بالعنوان الإداري وعنوان النفق
        /// ومعرّف NAS معاً، لأن المحاسب يرسل ما يراه الراوتر لا ما كتبه المهندسون.
        /// </summary>
        private async Task<Dictionary<string, NasHint>> ResolveNasAsync()
        {
            var map = new Dictionary<string, NasHint>(StringComparer.OrdinalIgnoreCase);
            var routers = await _db.NasRouters
                .Select(n => new
                {
                    n.Name, n.ManagementIp, n.VpnIp, n.NasIdentifier, n.TowerSiteId, Tower = n.TowerSite.Name,
                    n.Status, n.LastSeenAt,
                    HasMetrics = n.CpuLoadPercent != null && n.MemoryUsedPercent != null && n.UptimeSeconds != null,
                    DeviceOnline = n.MikroTikDevice != null ? (bool?)n.MikroTikDevice.IsOnline : null,
                    DeviceLastCheckedAt = n.MikroTikDevice != null ? n.MikroTikDevice.LastCheckedAt : null,
                    DeviceEnabled = n.MikroTikDevice != null ? (bool?)n.MikroTikDevice.IsEnabled : null
                })
                .ToListAsync();

            var now = DateTime.Now;
            foreach (var n in routers)
            {
                var reading = TowerRouterStatus.Resolve(n.Status, n.LastSeenAt, n.DeviceOnline,
                    n.DeviceLastCheckedAt, n.DeviceEnabled, now, n.HasMetrics);
                var hint = new NasHint { Name = n.Name, TowerId = n.TowerSiteId, Tower = n.Tower, Status = reading.Status };
                foreach (var key in new[] { n.ManagementIp, n.VpnIp, n.NasIdentifier })
                    if (!string.IsNullOrWhiteSpace(key)) map[key.Trim()] = hint;
            }

            foreach (var kv in await ReadNasTableAsync())
                if (!map.ContainsKey(kv.Key)) map[kv.Key] = new NasHint { Name = kv.Value };

            return map;
        }

        private async Task<Dictionary<string, string>> ReadNasTableAsync()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!HasRadius) return map;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    "SELECT nasname, IFNULL(shortname, ''), IFNULL(description, '') FROM nas", conn);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var host = Str(r, 0);
                    if (string.IsNullOrWhiteSpace(host)) continue;
                    map[host] = FirstNonEmpty(Str(r, 1), Str(r, 2));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "جدول nas غير مقروء — تُعرض الراوترات بأرقامها");
            }
            return map;
        }

        private async Task<Dictionary<string, string>> RatesAsync(IEnumerable<string> usernames)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var names = usernames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!HasRadius || names.Count == 0) return map;

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                var ps = names.Select((n, i) => (Name: $"@n{i}", Value: (object)n)).ToArray();
                await using var cmd = new MySqlCommand(
                    "SELECT username, value FROM radreply WHERE attribute='Mikrotik-Rate-Limit' AND username IN ("
                    + string.Join(",", ps.Select(p => p.Name)) + ")", conn);
                foreach (var p in ps) cmd.Parameters.AddWithValue(p.Name, p.Value);

                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) map[Str(r, 0)] = Str(r, 1);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "RatesAsync failed");
            }
            return map;
        }

        private class ClientHint
        {
            public int Id { get; set; }
            public string FullName { get; set; }
            public string Phone { get; set; }
            public string PlanName { get; set; }
            public string PlanSpeed { get; set; }
            public int? BranchId { get; set; }
        }

        /// <summary>هوية أصحاب الاستهلاك برحلة واحدة، بالمسمّى وبالمجرّد من Realm.</summary>
        private async Task<Dictionary<string, ClientHint>> ClientHintsAsync(IEnumerable<string> usernames)
        {
            var map = new Dictionary<string, ClientHint>(StringComparer.OrdinalIgnoreCase);
            var names = usernames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count == 0) return map;
            var bare = names.Select(Bare).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var clients = await _db.Clients
                .Where(c => c.Username != null && (names.Contains(c.Username) || bare.Contains(c.Username)))
                .Select(c => new
                {
                    c.Username,
                    Id = c.Id,
                    FullName = c.FullName,
                    Phone = c.Phone,
                    c.BranchId,
                    PlanName = c.Subscriptions.OrderByDescending(s => s.EndDate).Select(s => s.Plan.Name).FirstOrDefault(),
                    PlanSpeed = c.Subscriptions.OrderByDescending(s => s.EndDate).Select(s => s.Plan.Speed).FirstOrDefault()
                })
                .ToListAsync();

            foreach (var c in clients)
            {
                if (string.IsNullOrWhiteSpace(c.Username)) continue;
                var hint = new ClientHint
                {
                    Id = c.Id,
                    FullName = c.FullName,
                    Phone = c.Phone,
                    PlanName = c.PlanName,
                    PlanSpeed = c.PlanSpeed,
                    BranchId = c.BranchId
                };
                map[c.Username] = hint;
                map[Bare(c.Username)] = hint;
            }
            return map;
        }

        // ============ أدوات ============

        private static int BucketMinutes(int hours) => hours switch
        {
            <= 6 => 10,
            <= 48 => 30,
            <= 168 => 60,
            _ => 180
        };

        private static double BucketSeconds(Bucket b, DateTime windowEnd)
        {
            var to = b.To > windowEnd ? windowEnd : b.To;
            return Math.Max(1, (to - b.At).TotalSeconds);
        }

        private static double MbpsOf(Bucket b, DateTime windowEnd)
            => (b.BytesIn + b.BytesOut) * 8.0 / 1_000_000.0 / BucketSeconds(b, windowEnd);

        /// <summary>اسم المستخدم كما تعرفه البطاقة: الجلسة تحمل Realm والبطاقة لا تحمله.</summary>
        private static string Bare(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return "";
            var u = username.Trim();
            return u.Contains('@') ? u.Split('@')[0] : u;
        }

        /// <summary>
        /// تنزيلُ الباقةِ بالميجابتِ من «35M/70M» أو «10M» أو «512K» أو «2Mb/s» كما تكتبُها
        /// الباقاتُ. صفرٌ حين تُجهَل، لأنَّ التنبيهَ على سقفٍ مجهولٍ اتهامٌ بلا بيّنة.
        /// </summary>
        private static double DownMbps(string rate)
        {
            if (string.IsNullOrWhiteSpace(rate)) return 0;

            // المُجمِّعُ نفسُهُ الذي يكتبُ radreply: القسمةُ على الشرطةِ قبلَ قراءةِ
            // الوحدةِ كانتْ تجعلُ «2Mb/s» تنزيلُهُ «s» فالسقفُ صفراً ولوحةُ المرورِ كاذبةٍ.
            string text;
            try { text = RadiusService.NormalizeRateOrThrow(rate); }
            catch (ArgumentException) { text = rate.Trim(); }

            var parts = text.Split('/', StringSplitOptions.TrimEntries);
            return ParseMbps(parts.Last()) ?? 0;
        }

        private static double? ParseMbps(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            var t = token.Trim().ToUpperInvariant();
            double multiplier = 1;
            if (t.EndsWith("K")) { multiplier = 0.001; t = t[..^1]; }
            else if (t.EndsWith("M")) { t = t[..^1]; }
            else if (t.EndsWith("G")) { multiplier = 1000; t = t[..^1]; }
            return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0
                ? v * multiplier
                : (double?)null;
        }

        /// <summary>
        /// نسختُها في كاتبِ الوصلةِ المحفوظة: قاعدةٌ واحدةٌ للنسبةِ حتى لا يُعرَضَ عمودٌ
        /// محفوظٌ بحسابٍ واللوحةُ بحسابٍ آخر.
        /// </summary>
        internal static double? UtilOf(double? tx, double? rx, int? capacityMbps)
        {
            if (capacityMbps == null || capacityMbps <= 0 || (tx == null && rx == null)) return null;
            return Math.Round(((tx ?? 0) + (rx ?? 0)) * 100.0 / capacityMbps.Value, 1);
        }

        /// <summary>
        /// صحّتُها محكومةٌ بنافذةِ كاتبِها نفسها: لوحةٌ تسمّي الوصلة «بلا قياسٍ» عند
        /// الخامسةَ عشرةَ وبطاقةُ الجهازِ تعدُها حيّةً إلى الثلاثين تُعلّمُ على علبةٍ
        /// سليمةٍ بخطأٍ — وأجهزةُ المشتركين لا تُسألُ أصلاً إلا كل ثلاث دورات.
        /// </summary>
        private static string LinkHealth(string status, double? util, DateTime? lastSeenAt)
        {
            var s = (status ?? "").Trim();
            if (s.Equals("Offline", StringComparison.OrdinalIgnoreCase) || s.Equals("Down", StringComparison.OrdinalIgnoreCase))
                return "down";
            if (util != null && util >= SaturatedPercent) return "saturated";
            if (s.Equals("Degraded", StringComparison.OrdinalIgnoreCase)) return "degraded";
            if (lastSeenAt == null || DateTime.Now - lastSeenAt.Value > RadioLinkSync.FreshWindow) return "stale";
            if (s.Equals("Online", StringComparison.OrdinalIgnoreCase)) return "up";
            return "unknown";
        }

        /// <summary>
        /// البرج «حيّ» إذا أجاب راوترٌ واحد عليه، و«ساقط» إن كانت راوتراته مسجلة
        /// كلها Unreachable. بلا راوترات هو «empty» لا «down»: لا دليل على انقطاع.
        /// </summary>
        private static string TowerHealth(List<RouterRow> routers)
        {
            if (routers == null || routers.Count == 0) return "empty";
            if (routers.Any(r => string.Equals(r.Status, "Online", StringComparison.OrdinalIgnoreCase))) return "up";
            if (routers.All(r => string.Equals(r.Status, "Unreachable", StringComparison.OrdinalIgnoreCase))) return "down";
            return "unknown";
        }

        private static string FirstNonEmpty(params string[] values)
            => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        private static string Str(IDataReader r, int i) => r.IsDBNull(i) ? null : r.GetValue(i)?.ToString();
        private static long CLong(IDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt64(r.GetValue(i));
    }
}
