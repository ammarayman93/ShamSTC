using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace ISPSystem.Services
{
    /// <summary>
    /// جلسة PPP حيّة كما يراها RADIUS: سطر radacct لم يُغلَق (acctstoptime IS NULL).
    /// لا شيء هنا يُكتب — اللوحة تقرأ ما يقوله المحاسب عن الشبكة الآن.
    /// </summary>
    public class LiveSession
    {
        public string SessionId { get; set; }
        public string UniqueId { get; set; }
        public string Username { get; set; }
        public string Realm { get; set; }
        public string NasIp { get; set; }
        public string NasPortId { get; set; }
        public string Ip { get; set; }
        public string Mac { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? LastUpdate { get; set; }
        public long? DurationSeconds { get; set; }
        public long BytesIn { get; set; }
        public long BytesOut { get; set; }

        /// <summary>المدة: المحاسب يرسلها، وعند غيابها تُحسب من لحظة البدء.</summary>
        public long Duration => DurationSeconds.HasValue && DurationSeconds.Value > 0
            ? DurationSeconds.Value
            : StartedAt == null ? 0 : Math.Max(0, (long)(DateTime.Now - StartedAt.Value).TotalSeconds);
    }

    /// <summary>
    /// حِصارُ سياسة الجلسات. حقولٌ لا شكلُ JSON: المتحكّمُ يكتب سجلَه من الأرقام
    /// («ضبطنا 12 من 40») لا من نصٍ جاهز، فالسجلُ يُقرأ بعد سنةٍ ولا يُعاد توليده.
    /// </summary>
    public class SessionPolicyReport
    {
        public bool Reachable { get; set; }
        public string Attribute { get; set; }
        public string Policy { get; set; }
        public int Accounts { get; set; }
        public int Provisioned { get; set; }
        public int Limited { get; set; }
        public int NeedsFix { get; set; }
        public int Fixed { get; set; }
        public bool Apply { get; set; }
        public int SharedAccounts { get; set; }
        public int OpenSessions { get; set; }
        public List<object> Shared { get; set; } = new List<object>();
        public List<object> Missing { get; set; } = new List<object>();
        public List<object> Wrong { get; set; } = new List<object>();
        public List<object> Unprovisioned { get; set; } = new List<object>();
        public List<object> SplitIdentities { get; set; } = new List<object>();
        public List<object> Collisions { get; set; } = new List<object>();
        public List<string> Orphans { get; set; } = new List<string>();
        public int OrphanTotal { get; set; }
        public int UnprovisionedTotal { get; set; }
        public string Note { get; set; }
    }

    /// <summary>
    /// لوحة الجلسات الحيّة. radacct يعيش في قاعدة RADIUS (قد تكون على سيرفر آخر)
    /// وهوية المشترك في قاعدة التطبيق، فلا join واحد بينهما: تُقرأ الجلسات أولاً
    /// ثم تُسأل هويات أصحابها دفعةً واحدة — رحلة لكل اسم كانت ستعني ثلاثمئة رحلة
    /// على لوحة تُفتح كل نصف دقيقة.
    /// </summary>
    public class RadiusSessionService
    {
        /// <summary>ما تكفي اللوحة معرفته عن صاحب الجلسة.</summary>
        private class ClientHint
        {
            public int Id { get; set; }
            public string Username { get; set; }
            public string FullName { get; set; }
            public string Phone { get; set; }
            public string PlanName { get; set; }
            public string PlanSpeed { get; set; }
            public DateTime? EndsAt { get; set; }
            public int? BranchId { get; set; }
        }

        private class NasHint
        {
            public string Name { get; set; }
            public string Tower { get; set; }
        }

        /// <summary>سطر اللوحة كما يُبنى ثم يُصفّى ثم يُسلسل (حقل واحد لكل عمود يُقرأ).</summary>
        private class SessionRow
        {
            public string SessionId { get; set; }
            public string Username { get; set; }
            public int? ClientId { get; set; }
            public string FullName { get; set; }
            public string Phone { get; set; }
            public string PlanName { get; set; }
            public string PlanSpeed { get; set; }
            public DateTime? SubscriptionEndsAt { get; set; }
            public string Ip { get; set; }
            public string Mac { get; set; }
            public string NasIp { get; set; }
            public string NasName { get; set; }
            public string TowerName { get; set; }
            public string NasPort { get; set; }
            public string RateLimit { get; set; }
            public DateTime? StartedAt { get; set; }
            public DateTime? LastUpdate { get; set; }
            public long DurationSeconds { get; set; }
            public long BytesIn { get; set; }
            public long BytesOut { get; set; }

            /// <summary>كم خطّاً مفتوحاً لاسم الجلسة الآن — 2 يعني أن الحدّ لم يُطبَّق بعد.</summary>
            public int SessionsForUser { get; set; } = 1;
            public string TotalHuman { get; set; }
            public string InputHuman { get; set; }
            public string OutputHuman { get; set; }
            public double AvgMbps { get; set; }

            /// <summary>مركز البطاقة — للترشيح وحده، لا يُعرض ولا يدخل الاستجابة.</summary>
            internal int? BranchId { get; set; }

            /// <summary>ما تبحث فيه اللوحة: اسمٌ أو رقمٌ أو عنوانٌ أو معرّف جلسة.</summary>
            public bool Matches(string q) => new[]
            {
                Username, FullName, Phone, Ip, Mac, NasIp, NasName, TowerName, PlanName, SessionId
            }.Any(v => !string.IsNullOrEmpty(v) && v.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);

            public object ToDto() => new
            {
                sessionId = SessionId,
                username = Username,
                clientId = ClientId,
                fullName = FullName,
                phone = Phone,
                planName = PlanName,
                planSpeed = PlanSpeed,
                subscriptionEndsAt = SubscriptionEndsAt,
                ip = Ip,
                mac = Mac,
                nasIp = NasIp,
                nasName = NasName,
                towerName = TowerName,
                nasPort = NasPort,
                rateLimit = RateLimit,
                startedAt = StartedAt,
                lastUpdate = LastUpdate,
                durationSeconds = DurationSeconds,
                bytesIn = BytesIn,
                bytesOut = BytesOut,
                totalHuman = TotalHuman,
                inputHuman = InputHuman,
                outputHuman = OutputHuman,
                sessionsForUser = SessionsForUser,
                avgMbps = AvgMbps
            };
        }

        private readonly string _connectionString;
        private readonly AppDbContext _db;
        private readonly RadiusService _radius;
        private readonly BranchScopeService _branches;
        private readonly ILogger<RadiusSessionService> _logger;

        public RadiusSessionService(IConfiguration config, AppDbContext db,
            RadiusService radius, BranchScopeService branches, ILogger<RadiusSessionService> logger)
        {
            _connectionString = RadiusService.ResolveConnectionString(config);
            _db = db;
            _radius = radius;
            _branches = branches;
            _logger = logger;
        }

        private bool HasDatabase => !string.IsNullOrWhiteSpace(_connectionString);

        /// <summary>كل الجلسات المفتوحة في radacct (بلا إغلاق محاسبي).</summary>
        public async Task<List<LiveSession>> GetOpenSessionsAsync()
        {
            var list = new List<LiveSession>();
            if (!HasDatabase) return list;

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    @"SELECT acctsessionid, acctuniqueid, username, realm,
                             nasipaddress, nasportid, framedipaddress, callingstationid,
                             acctstarttime, acctupdatetime, acctsessiontime,
                             acctinputoctets, acctoutputoctets
                      FROM radacct
                      WHERE acctstoptime IS NULL
                      ORDER BY acctstarttime DESC", conn);

                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    list.Add(new LiveSession
                    {
                        SessionId = GetStr(r, 0),
                        UniqueId = GetStr(r, 1),
                        Username = GetStr(r, 2),
                        Realm = GetStr(r, 3),
                        NasIp = GetStr(r, 4),
                        NasPortId = GetStr(r, 5),
                        Ip = GetStr(r, 6),
                        Mac = GetStr(r, 7),
                        StartedAt = GetDt(r, 8),
                        LastUpdate = GetDt(r, 9),
                        DurationSeconds = GetLong(r, 10),
                        BytesIn = GetLong(r, 11) ?? 0,
                        BytesOut = GetLong(r, 12) ?? 0
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetOpenSessionsAsync failed");
            }
            return list;
        }

        /// <summary>أسماء أجهزة NAS كما سجلتها قاعدة RADIUS نفسها (جدول nas).</summary>
        private async Task<Dictionary<string, string>> GetNasNamesAsync()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!HasDatabase) return map;

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    "SELECT nasname, IFNULL(shortname, ''), IFNULL(description, '') FROM nas", conn);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var host = GetStr(r, 0);
                    if (string.IsNullOrWhiteSpace(host)) continue;
                    map[host] = FirstNonEmpty(GetStr(r, 1), GetStr(r, 2));
                }
            }
            catch (Exception ex)
            {
                // جدول nas اختياري بين نسخ FreeRADIUS: اللوحة تعمل ودون الأسماء
                _logger.LogWarning(ex, "جدول nas غير مقروء — تُعرض عناوين NAS بأرقامها");
            }
            return map;
        }

        /// <summary>حدّ السرعة المكتوب لكل مستخدم في radreply — رحلة واحدة للجميع.</summary>
        public async Task<Dictionary<string, string>> GetRatesAsync(IEnumerable<string> usernames)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var names = usernames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!HasDatabase || names.Count == 0) return map;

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
                while (await r.ReadAsync())
                    map[GetStr(r, 0)] = GetStr(r, 1);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetRatesAsync failed");
            }
            return map;
        }

        /// <summary>
        /// الجلسات مع هوية أصحابها: اسمٌ ورقمٌ وباقةٌ واسم راوتر وحدّ سرعة.
        /// مشتركٌ بلا بطاقة في قاعدة التطبيق يبقى ظاهراً للمالك — جلسته حقيقية على
        /// الشبكة وإن جهل النظامُ صاحبها. وللموظّف المُقيَّد تسقط الجلسة حيث يسقط
        /// صاحبُها: لا اسم ولا هاتف في صفِّ المجهول، لكن اللوحةُ قائمة عملائه لا قائمة الشركة.
        /// </summary>
        public async Task<List<object>> GetSessionsAsync(string search = null)
        {
            var sessions = await GetOpenSessionsAsync();
            if (sessions.Count == 0) return new List<object>();

            var scope = await _branches.CurrentAsync();
            var names = sessions.Select(s => s.Username).Where(n => !string.IsNullOrEmpty(n)).ToList();
            var bare = names.Select(StripRealm).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var clients = await _db.Clients
                .Where(c => c.Username != null && (names.Contains(c.Username) || bare.Contains(c.Username)))
                .Select(c => new ClientHint
                {
                    Id = c.Id,
                    Username = c.Username,
                    FullName = c.FullName,
                    Phone = c.Phone,
                    PlanName = c.Subscriptions.OrderByDescending(s => s.EndDate)
                        .Select(s => s.Plan.Name).FirstOrDefault(),
                    PlanSpeed = c.Subscriptions.OrderByDescending(s => s.EndDate)
                        .Select(s => s.Plan.Speed).FirstOrDefault(),
                    EndsAt = c.Subscriptions.OrderByDescending(s => s.EndDate)
                        .Select(s => (DateTime?)s.EndDate).FirstOrDefault(),
                    BranchId = c.BranchId
                })
                .ToListAsync();

            // المطابقة تقبل الاسم وحده: radacct يحمل user@sham.net والبطاقة تحمل user
            var byName = new Dictionary<string, ClientHint>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in clients)
            {
                if (string.IsNullOrEmpty(c.Username)) continue;
                byName[c.Username] = c;
                byName[StripRealm(c.Username)] = c;
            }

            var nasNames = await GetNasNamesAsync();
            var routers = await _db.NasRouters
                .Select(n => new { n.Name, n.ManagementIp, n.VpnIp, Tower = n.TowerSite.Name })
                .ToListAsync();
            var routerByIp = new Dictionary<string, NasHint>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in routers)
            {
                var hint = new NasHint { Name = n.Name, Tower = n.Tower };
                if (!string.IsNullOrWhiteSpace(n.ManagementIp)) routerByIp[n.ManagementIp] = hint;
                if (!string.IsNullOrWhiteSpace(n.VpnIp)) routerByIp[n.VpnIp] = hint;
            }

            var rates = await GetRatesAsync(names);

            var rows = sessions.Select(s =>
            {
                // المفتاح مكتوب من البطاقة (مجرّدةً ومحمّلةً Realmَها)، والبحثُ باسم
                // الجلسة: لو طُلب بالصيغة الواحدة فقط بقيت كل جلسةٍ بـ user@realm
                // بلا صاحب — فتسقط كلها من لوحة الموظّف المُقيَّد وتظهر للمالك
                // أسماءً مجهولة. المطابقةُ تُجرَّب بالاسمين، لا بأحدهما.
                var key = s.Username ?? "";
                if (!byName.TryGetValue(key, out var client))
                    byName.TryGetValue(StripRealm(key), out client);
                routerByIp.TryGetValue(s.NasIp ?? "", out var router);
                nasNames.TryGetValue(s.NasIp ?? "", out var nasLabel);
                rates.TryGetValue(s.Username ?? "", out var rate);

                return new SessionRow
                {
                    SessionId = s.SessionId,
                    Username = s.Username,
                    ClientId = client?.Id,
                    BranchId = client?.BranchId,
                    FullName = client?.FullName,
                    Phone = client?.Phone,
                    PlanName = client?.PlanName,
                    PlanSpeed = client?.PlanSpeed,
                    SubscriptionEndsAt = client?.EndsAt,
                    Ip = s.Ip,
                    Mac = s.Mac,
                    NasIp = s.NasIp,
                    NasName = FirstNonEmpty(router?.Name, nasLabel),
                    TowerName = router?.Tower,
                    NasPort = s.NasPortId,
                    RateLimit = rate,
                    StartedAt = s.StartedAt,
                    LastUpdate = s.LastUpdate,
                    DurationSeconds = s.Duration,
                    BytesIn = s.BytesIn,
                    BytesOut = s.BytesOut,
                    TotalHuman = FormatBytes(s.BytesIn + s.BytesOut),
                    InputHuman = FormatBytes(s.BytesIn),
                    OutputHuman = FormatBytes(s.BytesOut),
                    // متوسط الجلسة لا معدل اللحظة: radacct لا يرسل الثانية الأخيرة
                    AvgMbps = s.Duration > 0
                        ? Math.Round((s.BytesIn + s.BytesOut) * 8.0 / 1_000_000.0 / s.Duration, 2)
                        : 0
                };
            }).ToList();

            // الجلسة التي لا تُنسَب إلى بطاقةٍ في مراكزه تسقط معه: «عميلٌ بلا مركز»
            // مسؤوليته على المالك لا على أول موظف يفتح اللوحة — نفس قاعدة قوائم العملاء.
            rows = _branches.FilterLoaded(rows, scope, r => r.BranchId).ToList();

            // كم خطّاً لهذا الاسم مفتوحٌ الآن: بالهوية لا بالصيغة — «user» و
            // «user@sham.net» مشتركٌ واحد على اللوحة، ولو عُدّت كل صيغةٍ وحدها ظهر
            // الخطُّ المنقسم جلسةً واحدة فبدت السياسة سليمة وهي مكسورة.
            var counts = sessions
                .Where(s => !string.IsNullOrWhiteSpace(s.Username))
                .GroupBy(s => Key(s.Username), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows)
                r.SessionsForUser = counts.TryGetValue(Key(r.Username), out var c) ? c : 1;

            if (!string.IsNullOrWhiteSpace(search))
            {
                var q = search.Trim();
                rows = rows.Where(r => r.Matches(q)).ToList();
            }
            return rows.Select(r => r.ToDto()).ToList();
        }

        /// <summary>
        /// عدّادات اللوحة: كم متصل، وكم استهلاك، وكم جلسة على كل راوتر. رقمٌ على راوتر
        /// لا على بطاقة مشترك، والراوتر لم يُنسَب إلى مركز بعد — فتبقى على مستوى الشركة
        /// كما الأبراج في غرفة العمليات، لا تُجزَّ لمركزٍ فيوهم أن الشبكة الصغيرة كل الشبكة.
        /// </summary>
        public async Task<object> GetSummaryAsync()
        {
            var sessions = await GetOpenSessionsAsync();
            var nasNames = await GetNasNamesAsync();

            var perNas = sessions
                .GroupBy(s => s.NasIp ?? "—")
                .Select(g => new
                {
                    nasIp = g.Key,
                    nasName = nasNames.TryGetValue(g.Key, out var label) ? label : null,
                    sessions = g.Count(),
                    users = g.Select(s => StripRealm(s.Username)).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    bytes = g.Sum(s => s.BytesIn + s.BytesOut),
                    totalHuman = FormatBytes(g.Sum(s => s.BytesIn + s.BytesOut))
                })
                .OrderByDescending(x => x.sessions)
                .ToList();

            var shared = sessions
                .Where(s => Key(s.Username).Length > 0)
                .GroupBy(s => Key(s.Username), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => new
                {
                    username = g.Key,
                    sessions = g.Count(),
                    nasIps = g.Select(s => s.NasIp).Where(n => !string.IsNullOrWhiteSpace(n))
                               .Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                })
                .OrderByDescending(x => x.sessions)
                .ToList();

            return new
            {
                onlineSessions = sessions.Count,
                onlineUsers = sessions.Select(s => StripRealm(s.Username)).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                totalBytesIn = sessions.Sum(s => s.BytesIn),
                totalBytesOut = sessions.Sum(s => s.BytesOut),
                totalHuman = FormatBytes(sessions.Sum(s => s.BytesIn + s.BytesOut)),
                longestSeconds = sessions.Count == 0 ? 0 : sessions.Max(s => s.Duration),
                distinctNas = perNas.Count,
                // حسابٌ واحد على أكثر من خطّ: هذا بالضبط ما تمنعه Simultaneous-Use،
                // فعدُّهُ هنا يجعل السياسة قابلة للملاحظة لا للاستنتاج من السطور.
                sharedAccounts = shared.Count,
                shared,
                perNas
            };
        }

        /// <summary>
        /// «حسابٌ واحدٌ وجلسةٌ واحدة على أي برج» كما هي على الشبكة الآن، لا كما يفترضها
        /// الكود: كم بطاقةٍ مُهيّأةٌ في RADIUS، وكم واحدةٍ بلا قيدٍ أو بقيدٍ غير الحدّ،
        /// وأيُّ هويةٍ تحملها بطاقتان أو صُفٌّ بلا بطاقة، وكم اسمٍ يفتح خطّين الآن.
        ///
        /// apply=false لا يلمس شيئاً. apply=true يكتب الحدّ للبطاقات التي لها أسطرٌ في
        /// radcheck فقط: إحياءُ مشتركٍ حُذف أو تسويةُ يتيمةٍ لا بطاقة له قرارُ مالكٍ
        /// لا أثرٌ جانبي لفحص.
        /// </summary>
        public async Task<SessionPolicyReport> GetSessionPolicyAsync(bool apply = false, int take = 50)
        {
            if (take < 1 || take > 500) take = 50;
            var reachable = await _radius.IsReachableAsync();

            var cards = await _db.Clients.AsNoTracking()
                .Where(c => c.Username != null && c.Username != "")
                .Select(c => new { c.Id, c.Username, c.FullName, c.BranchId })
                .OrderBy(c => c.Id)
                .ToListAsync();

            var names = cards.Select(c => c.Username).ToList();
            var identityNames = reachable ? await _radius.GetIdentitiesAsync() : new List<string>();
            // الحدُّ يُقرأ لكل صيغةٍ حيّة لا لاسمِ البطاقةِ وحده: صيغةٌ بلا قيدٍ تحت
            // صيغةٍ مقيّدة تفتح خطّاً ثانياً لا يراه العدُّ بالاسمِ المكتوب في البطاقة.
            var limitNames = reachable
                ? await _radius.GetSessionLimitsAsync(
                    names.Concat(names.Select(Key)).Concat(identityNames)
                         .Where(n => !string.IsNullOrWhiteSpace(n)))
                : new Dictionary<string, List<string>>();
            var openCounts = reachable ? await _radius.GetOpenSessionCountsAsync() : new Dictionary<string, int>();

            // الهويةُ تُقاس بالاسم مجرَّداً من realm: اللوحةُ والراوتر يعدُّون «user» و
            // «user@sham.net» شخصاً واحداً، فصيغتان حيّتان يعنيان خطّين مباحين لاشتراكٍ واحد.
            var identityByKey = identityNames
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .GroupBy(n => Key(n), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Key.Length > 0)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var limitsByKey = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in limitNames)
            {
                if (!limitsByKey.TryGetValue(Key(kv.Key), out var list)) limitsByKey[Key(kv.Key)] = list = new List<string>();
                list.AddRange(kv.Value);
            }

            string StateOf(string username)
            {
                var k = Key(username);
                if (k.Length == 0 || !identityByKey.TryGetValue(k, out var spellings)) return "unprovisioned";
                var found = spellings
                    .SelectMany(n => limitNames.TryGetValue(n, out var v) ? v : Enumerable.Empty<string>())
                    .ToList();
                if (found.Count == 0) return "missing";
                // الصيغةُ الواحدةُ المقيّدة مرّةً واحدة بالحدِّ الصحيح هي الحالة السليمة:
                // حسابُ «ok» يبقى ok، فالتكرارُ على apply لا يكتب شيئاً.
                return spellings.All(n => limitNames.TryGetValue(n, out var v)
                                          && v.Count == 1 && v[0] == RadiusService.SessionLimit)
                    ? "ok" : "wrong";
            }

            var provisioned = 0;
            var limited = 0;
            var fixTargets = new List<string>();
            var missing = new List<object>();
            var wrong = new List<object>();
            var unprovisioned = new List<object>();

            foreach (var c in cards)
            {
                var state = StateOf(c.Username);
                if (state == "unprovisioned")
                {
                    if (unprovisioned.Count < take)
                        unprovisioned.Add(new { c.Id, username = c.Username, fullName = c.FullName });
                    continue;
                }
                provisioned++;
                if (state == "ok") { limited++; continue; }

                // كلُّ صيغةٍ حيّةٍ للهوية تحمل الحدّ: تركُ واحدةٍ بلا قيدٍ يترك لها
                // خطَّين في radacct لا يُحسب أحدهما على الآخر.
                var k = Key(c.Username);
                if (identityByKey.TryGetValue(k, out var spellings)) fixTargets.AddRange(spellings);
                else fixTargets.Add(c.Username);

                limitsByKey.TryGetValue(k, out var found);
                var row = (object)new { c.Id, username = c.Username, fullName = c.FullName, found };
                if (state == "missing") { if (missing.Count < take) missing.Add(row); }
                else if (wrong.Count < take) wrong.Add(row);
            }

            var fixedCount = 0;
            if (apply && fixTargets.Count > 0)
                fixedCount = await _radius.SetSessionLimitsAsync(fixTargets);

            var cardKeys = new HashSet<string>(
                cards.Select(c => Key(c.Username)).Where(k => k.Length > 0), StringComparer.OrdinalIgnoreCase);
            var orphanKeys = identityByKey.Keys.Where(k => !cardKeys.Contains(k)).ToList();

            // الخطوطُ تُعدُّ بالهوية: صيغتان حيّتان باسمٍ واحد خطّان لاشتراكٍ واحد،
            // ولو عُدّت الصيغةُ وحدها بدت السياسةُ سليمةً والمخالفةُ تحت العين.
            var openByIdentity = openCounts
                .GroupBy(kv => Key(kv.Key), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Key.Length > 0)
                .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value), StringComparer.OrdinalIgnoreCase);

            return new SessionPolicyReport
            {
                Reachable = reachable,
                Policy = RadiusService.SessionLimit,
                Attribute = RadiusService.SessionLimitAttribute,
                Accounts = cards.Count,
                Provisioned = provisioned,
                Limited = limited,
                NeedsFix = fixTargets.Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                Fixed = fixedCount,
                Apply = apply,
                SharedAccounts = openByIdentity.Count(kv => kv.Value > 1),
                OpenSessions = openByIdentity.Values.Sum(),
                Shared = openByIdentity
                    .Where(kv => kv.Value > 1)
                    .OrderByDescending(kv => kv.Value)
                    .Select(kv => (object)new { identity = kv.Key, sessions = kv.Value, overLimit = kv.Value - 1 })
                    .Take(take).ToList(),
                Missing = missing,
                Wrong = wrong,
                Unprovisioned = unprovisioned,
                SplitIdentities = identityByKey.Where(kv => kv.Value.Count > 1)
                    .Select(kv => (object)new { identity = kv.Key, spellings = kv.Value })
                    .Take(take).ToList(),
                Collisions = cards.Where(c => Key(c.Username).Length > 0)
                    .GroupBy(c => Key(c.Username), StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.Count() > 1)
                    .Select(g => (object)new { identity = g.Key, clients = g.Select(x => x.Id).ToList() })
                    .Take(take).ToList(),
                Orphans = orphanKeys.Take(take).ToList(),
                OrphanTotal = orphanKeys.Count,
                UnprovisionedTotal = cards.Count - provisioned,
                Note = !reachable
                    ? "قاعدةُ RADIUS غير موصولة الآن — أرقامُ هذا الجردِ مجهولةٌ لا صفر"
                    : (apply
                        ? $"ضُبط الحدّ لـ{fixedCount} هوية. حسابٌ بلا أسطرٍ في RADIUS لم يُنشَأ: تهيئتُه قرارُ ترميمٍ لا أثرٌ جانبي"
                        : "هذا جردٌ لا إصلاح: apply=true يكتب الحدّ للبطاقات المهيَّأة وحدها")
            };
        }

        private static string Key(string username) => RadiusService.IdentityKey(username);

        /// <summary>
        /// إغلاق الحلقة المحاسبية لكل جلسة مفتوحة لهذا الاسم: تُوسم acctstoptime بـ
        /// Admin-Reset، ويُردّ عدد ما أُغلق — الفصل بالاسم لا بالجلسة، فقد يكون
        /// للمشترك أكثر من خطٍّ مفتوح والموظف يظن أنه قطع سطراً واحداً.
        /// هذا لا يلمس الراوتر — حدّ Mikrotik-Rate-Limit لا يسري على جلسة قائمة،
        /// فالتطبيق الفعلي يكون بإعادة اتصال المشترك أو بالفصل من الراوتر نفسه.
        /// كذبُ النجاح أسوأ من الفشل المسموع: لا يُقال «فُصلت» لمن لا جلسة له.
        /// </summary>
        public async Task<int> CloseAccountingSessionAsync(string username)
        {
            if (!HasDatabase) return 0;
            try
            {
                return await _radius.CloseOpenSessions(username);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "CloseAccountingSessionAsync failed: {User}", username);
                return 0;
            }
        }

        // ---- أدوات ----

        /// <summary>داخلية: التلخيصُ والتحليلُ يعدّان «user» و«user@sham.net» شخصاً واحداً كما تفعل اللوحة.</summary>
        internal static string StripRealm(string username)
            => string.IsNullOrEmpty(username)
                ? ""
                : (username.Contains('@') ? username.Split('@')[0] : username);

        private static string FirstNonEmpty(params string[] values)
            => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        internal static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
            return $"{v:0.##} {units[i]}";
        }

        private static string GetStr(IDataReader r, int i) => r.IsDBNull(i) ? null : r.GetValue(i)?.ToString();
        private static long? GetLong(IDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToInt64(r.GetValue(i));
        private static DateTime? GetDt(IDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToDateTime(r.GetValue(i));
    }
}
