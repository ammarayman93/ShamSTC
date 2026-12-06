using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    public class MikroTikDeviceService
    {
        private readonly AppDbContext _context;
        private readonly ILogger<MikroTikDeviceService> _logger;
        private readonly MikroTikService _mikroTik;
        private readonly RadiusNasRegistry _nas;
        private readonly RouterCircuitBreaker _breaker;
        private readonly AuditService _audit;
        private readonly TowerAdoptionService _tower;

        public MikroTikDeviceService(AppDbContext context, ILogger<MikroTikDeviceService> logger,
            MikroTikService mikroTik, RadiusNasRegistry nas, RouterCircuitBreaker breaker,
            AuditService audit, TowerAdoptionService tower)
        {
            _context = context;
            _logger = logger;
            _mikroTik = mikroTik;
            _nas = nas;
            _breaker = breaker;
            _audit = audit;
            _tower = tower;
        }

        public async Task<List<MikroTikDevice>> GetAll()
        {
            return await _context.MikroTikDevices
                .OrderBy(d => d.Region)
                .ThenBy(d => d.Name)
                .ToListAsync();
        }

        /// <summary>
        /// كم عميلاً على كلِّ سيرفر: الصفحةُ تعدُّ من روابطِ العملاءِ لا من سؤالِ الراوتر،
        /// فالبطاقةُ التي لم تُفتَحْ بعدُ تعرفُ أصحابَها. ومَن لا بطاقةَ لهُ لا يُعَدُّ.
        /// </summary>
        public async Task<Dictionary<int, int>> CountClientsByServerAsync()
        {
            var grouped = await _context.Clients
                .Where(c => c.MikroTikServerId != null)
                .GroupBy(c => c.MikroTikServerId)
                .Select(g => new { Server = g.Key, Count = g.Count() })
                .ToListAsync();

            return grouped
                .Where(g => g.Server != null)
                .ToDictionary(g => g.Server!.Value, g => g.Count);
        }

        /// <summary>تجميع السيرفرات حسب المنطقة للوحة التحكم</summary>
        public async Task<object> GetGroupedByRegion()
        {
            var devices = await GetAll();
            var groups = devices
                .GroupBy(d => string.IsNullOrWhiteSpace(d.Region) ? "بدون منطقة" : d.Region)
                .OrderBy(g => g.Key)
                .Select(g => new
                {
                    region = g.Key,
                    total = g.Count(),
                    online = g.Count(x => x.IsOnline || x.Status == "Online"),
                    offline = g.Count(x => !x.IsOnline && x.Status != "Online"),
                    servers = g.Select(d => new
                    {
                        d.Id,
                        d.Name,
                        d.Region,
                        d.IpAddress,
                        d.VpnIp,
                        d.PublicIp,
                        d.ApiPort,
                        d.IsEnabled,
                        d.IsOnline,
                        status = string.IsNullOrEmpty(d.Status)
                            ? (d.IsOnline ? "Online" : "Offline")
                            : d.Status,
                        d.LastCheckedAt,
                        LastError = SafeLastError(d.LastError, d.IsOnline),
                        d.RouterIdentity,
                        d.RouterOsVersion,
                        d.Location
                    }).ToList()
                })
                .ToList();

            return new
            {
                totalServers = devices.Count,
                onlineServers = devices.Count(d => d.IsOnline || d.Status == "Online"),
                regions = groups
            };
        }

        public async Task<MikroTikDevice> GetById(int id)
        {
            return await _context.MikroTikDevices.FindAsync(id);
        }

        public async Task<MikroTikDevice> Create(MikroTikDevice device)
        {
            if (string.IsNullOrWhiteSpace(device.ConnectionType))
                device.ConnectionType = "L2TP";
            // البطاقةُ التي لم تخترْ نمطاً PPPoE ككلِّ ما سبقها: الافتراضُ الصريحُ هنا
            // خيرٌ من nullٍ يجعلُ الفحصَ يخمّنُ خدمةَ راوترٍ يعرفُ المشغّلُ نمطَهُ.
            device.ServerMode = MikroTikService.NormalizeServerMode(device.ServerMode);
            device.CreatedAt = DateTime.Now;
            device.IsOnline = false;
            device.Status = "Unknown";

            if (string.IsNullOrWhiteSpace(device.VpnIp) && !string.IsNullOrWhiteSpace(device.IpAddress))
                device.VpnIp = device.IpAddress;
            if (string.IsNullOrWhiteSpace(device.IpAddress) && !string.IsNullOrWhiteSpace(device.VpnIp))
                device.IpAddress = device.VpnIp;

            _context.MikroTikDevices.Add(device);
            await _context.SaveChangesAsync();
            await TrySyncNasAsync(device);

            // لا تُترَكُ البطاقةُ وحيدةً في صفحةِ السيرفرات: السيرفرُ برجٌ، وما عليهِ من
            // علَبٍ يُقرَأُ منهُ الآن ما دامَ المشغّلُ واقفٌ على الإضافة. لا تُرمِي:
            // راوترٌ لم يُجبْ بعدُ لا يُلغي بطاقةً حُفِظَت ولا يُرجِعُ للوحةٍ خطأ.
            try
            {
                device.TowerAdoption = await _tower.AdoptAsync(device.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Create MikroTik device {Device}: فشل الإبراج", device.Name);
            }

            return device;
        }

        public async Task<MikroTikDevice> Update(int id, DTOs.UpsertMikroTikDeviceRequest request)
        {
            var device = await _context.MikroTikDevices.FindAsync(id);
            if (device == null) return null;

            var previousHost = NasName(device);

            request.ApplyTo(device);

            await _context.SaveChangesAsync();

            // عنوانٌ تغيّر = سجلٌ قديم في جدول nas: بقي راوترٌ لا يمثّل أحداً،
            // ولوحة الجلسات ما زالت تسمّيه.
            var nowHost = NasName(device);
            if (!string.Equals(previousHost, nowHost, StringComparison.OrdinalIgnoreCase))
                await TryRemoveNasAsync(previousHost);
            await TrySyncNasAsync(device);
            return device;
        }

        public async Task<bool> Delete(int id)
        {
            var device = await _context.MikroTikDevices.FindAsync(id);
            if (device == null) return false;

            var linked = await _context.Clients.CountAsync(c => c.MikroTikServerId == id);
            if (linked > 0)
                throw new Exception($"لا يمكن الحذف: يوجد {linked} عميل مرتبط بهذا السيرفر. انقل العملاء أولاً.");

            var host = NasName(device);
            _context.MikroTikDevices.Remove(device);
            await _context.SaveChangesAsync();

            // لا مرجعَ خارجيّ (navigation) بين السطرِ والبطاقة، فالسطرُ يبقى يشير
            // إلى بطاقةٍ صارت في خبر كان: الشاشةُ تقرأها «مسجّلاً» وزرُّ «طبّق
            // قالباً» ينفجر على مهلك. الحرّيةُ تُؤخذ عند الحذف لا في المسح وحده.
            var orphans = await _context.MikroTikDiscoveredDevices
                .Where(r => r.DeviceId == id)
                .ToListAsync();
            if (orphans.Count > 0)
            {
                foreach (var r in orphans)
                {
                    r.DeviceId = null;
                    r.Status = "New";
                }
                await _context.SaveChangesAsync();
            }

            await TryRemoveNasAsync(host);
            return true;
        }

        public async Task<MikroTikDevice> CheckConnection(int id)
        {
            var device = await _context.MikroTikDevices.FindAsync(id);
            if (device == null) return null;

            // المسار المتوازي (check-all) يبقى محميّاً بالقاطع؛ هنا مشغّلٌ يقف أمام
            // الشاشة بعد أن صحّح عنوان الجهاز. يُفتح القاطع عند إثبات النجاح فقط،
            // ففحصٌ فاشل لا يهدي الراوتر الميت فرصةً جديدة للتعليق.
            await ProbeAsync(device);
            if (device.IsOnline) _breaker.Reset(NasName(device), device.ApiPort);
            await _context.SaveChangesAsync();

            // البطاقةُ تُغلَقُ والشاشةُ تنتقلُ، فالحكمُ على الجاهزيةِ إنْ لم يَجِدْ لهُ سطراً
            // في السجلِّ ضاعَ معَها. المسارُ المتوازيُ (check-all) لا يمرُّ هنا كي لا يمتلئَ
            // السجلُّ بنفسِ الجملةِ عشرينَ مرَّةً كلَّ جولةٍ.
            if (device.IsOnline)
            {
                var note = MikroTikService.DescribeRadiusReadiness(device.RadiusWarnings);
                if (note != null)
                    await _audit.Log("MikroTikRadiusReadiness", "MikroTikDevice", device.Id,
                        $"«{device.Name}» ({NasName(device)}:{device.ApiPort}) — {note}", "Warning");
            }
            return device;
        }

        /// <summary>
        /// فحصٌ متوازٍ بحدّ: عشرين فرعاً بفحصٍ تتالٍ على مهلة ثمانيةِ ثوانٍ يعني
        /// دقيقةً ونصف أمام شاشةٍ تنتظر، وجلسة API واحدة لكل جهاز في الوقت نفسه.
        /// </summary>
        public async Task<List<MikroTikDevice>> CheckAllConnections()
        {
            var devices = await _context.MikroTikDevices
                .Where(d => d.IsEnabled)
                .ToListAsync();

            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll(devices.Select(async d =>
            {
                await gate.WaitAsync();
                try { await ProbeAsync(d); }
                finally { gate.Release(); }
            }));

            await _context.SaveChangesAsync();
            return devices;
        }

        private static string NasName(MikroTikDevice d)
        {
            var host = !string.IsNullOrWhiteSpace(d.VpnIp) ? d.VpnIp : d.IpAddress;
            return string.IsNullOrWhiteSpace(host) ? null : host.Trim();
        }

        private async Task TrySyncNasAsync(MikroTikDevice device)
        {
            var host = NasName(device);
            if (string.IsNullOrWhiteSpace(host)) return;
            var res = await _nas.UpsertAsync(host, device.Name, device.RadiusSecret,
                $"MikroTik API — {device.Region}", device.ApiPort);
            if (!res.Ok)
            {
                _logger.LogWarning("لم يُسجَّل {Host} في جدول nas: {Err}", host, res.Error);
                await _audit.Log("RegisterNas", "RadiusNas", device.Id,
                    $"{host} — {res.Error}", "Failure");
                return;
            }
            await _audit.LogChanges("RegisterNas", "RadiusNas", device.Id,
                new Dictionary<string, string>
                {
                    ["nasname"] = host,
                    ["shortname"] = device.Name,
                    ["secret"] = $"مصدره: {res.SecretFrom}",
                    ["differsFromGlobal"] = res.DiffersFromGlobal ? "نعم" : "لا"
                });
        }

        private async Task TryRemoveNasAsync(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return;
            var res = await _nas.RemoveAsync(host);
            if (!res.Ok)
            {
                _logger.LogWarning("لم يُحذف {Host} من جدول nas: {Err}", host, res.Error);
                await _audit.Log("UnregisterNas", "RadiusNas", 0, $"{host} — {res.Error}", "Failure");
                return;
            }
            await _audit.Log("UnregisterNas", "RadiusNas", 0, $"حُذف سطر {host} مع الجهاز");
        }

        /// <summary>سطر واحد في تقرير مزامنة nas — بلا السرّ، بمصدره فقط.</summary>
        public class NasSyncRow
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Host { get; set; }
            public bool Ok { get; set; }
            public string Error { get; set; }
            public string SecretFrom { get; set; }
            public bool DiffersFromGlobal { get; set; }
        }

        /// <summary>
        /// إعادة تسجيل كل الراوترات في جدول nas دفعةً واحدة: لتلمترية الجلسات أن
        /// تُسمّي الراوتر، والسرّ فيه يجب أن يكون ما كُتب على الجهاز نفسه.
        /// تُرجع سطراً لكل جهاز — لا تُلقى اللوم على قاعدة RADIUS بصمت.
        /// </summary>
        public async Task<List<NasSyncRow>> SyncNasAll()
        {
            var devices = await _context.MikroTikDevices.ToListAsync();
            var rows = new List<NasSyncRow>();
            foreach (var d in devices)
            {
                var host = NasName(d);
                if (string.IsNullOrWhiteSpace(host))
                {
                    rows.Add(new NasSyncRow { Id = d.Id, Name = d.Name, Ok = false,
                        Error = "لا عنوان وصول مسجّل" });
                    continue;
                }
                var res = await _nas.UpsertAsync(host, d.Name, d.RadiusSecret,
                    $"MikroTik API — {d.Region}", d.ApiPort);
                rows.Add(new NasSyncRow
                {
                    Id = d.Id,
                    Name = d.Name,
                    Host = host,
                    Ok = res.Ok,
                    Error = res.Error,
                    SecretFrom = res.SecretFrom,
                    DiffersFromGlobal = res.DiffersFromGlobal
                });
            }
            return rows;
        }

        /// <summary>
        /// سطر لوحة nas: صفُّ القاعدة بجانب البطاقة التي يشير إليها. لا قيمة للسرّ فيه
        /// بل طولُه ومصدرُه، فالعمودُ نسخةٌ صريحةٌ من مفتاحٍ حيّ.
        /// </summary>
        public class NasBoardRow
        {
            public int? DeviceId { get; set; }

            /// <summary>معرّف السطر في جدول nas؛ null تعني أن العنوان غير مسجَّل بعدُ.</summary>
            public int? NasId { get; set; }

            public string Name { get; set; }
            public string Region { get; set; }
            public string ServerMode { get; set; }
            public string Host { get; set; }

            /// <summary>هل لهذا العنوان سطرٌ في الجدول فعلاً.</summary>
            public bool Registered { get; set; }

            /// <summary>سطرٌ بلا بطاقة: بقيَ في nas بعد تغيير العنوان أو حذف الجهاز.</summary>
            public bool Orphan { get; set; }

            public string Type { get; set; }
            public string Description { get; set; }
            public string SecretFrom { get; set; }
            public int SecretLength { get; set; }

            /// <summary>
            /// هل يسمع clients.conf بهذا العنوان؟ null حين القائمة غير مضبوطة: لم نقرأْ،
            /// فليست الإجابةُ «ممنوع».
            /// </summary>
            public bool? AllowedByClientsConf { get; set; }
        }

        public class NasBoardResult
        {
            /// <summary>false تعني «لم تُقرأ» — قاعدة RADIUS غير مضبوطة أو الجدول مفقود.</summary>
            public bool Readable { get; set; }

            /// <summary>بلا سرّ عام لا معنى لكلمة «عام»: المقارنةُ نفسها متوقّفة.</summary>
            public bool GlobalSecretConfigured { get; set; }

            /// <summary>أين قرارُ العملاء: عند جدول nas أم عند clients.conf.</summary>
            public bool ReadClientsFromNas { get; set; }

            /// <summary>false حين قائمة المضيفين المسموحين غير مضبوطة: لا حكمَ على السطور.</summary>
            public bool AllowedClientsConfigured { get; set; }

            /// <summary>ما يسمعُ به clients.conf حرفيّاً، كما ولّدَه entrypoint.sh.</summary>
            public List<string> AllowedClients { get; set; } = new List<string>();

            public List<NasBoardRow> Rows { get; set; } = new List<NasBoardRow>();
        }

        /// <summary>
        /// تجميعُ الجدولِ مع بطاقاتِ السيرفراتِ على اسمِضيفِ nas. السطرُ الذي لا بطاقةَ له
        /// يتيمٌ، والبطاقةُ التي لا سطرَ لها غيرُ مسجَّلةٍ بعد — والفرقُ يقرّرُ من أين
        /// يبدأ التصليح: من اللوحةِ أم من الجدولِ نفسِه.
        /// </summary>
        public static List<NasBoardRow> ShapeNasBoard(List<RadiusNasRegistry.NasEntry> entries,
            List<MikroTikDevice> devices, Func<string, bool> allowedByClientsConf = null)
        {
            var rows = new List<NasBoardRow>();
            if (entries == null) return rows;

            var cards = devices ?? new List<MikroTikDevice>();
            var byHost = new Dictionary<string, MikroTikDevice>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in cards)
            {
                var host = NasName(d);
                if (!string.IsNullOrWhiteSpace(host)) byHost.TryAdd(host, d);
            }

            foreach (var e in entries)
            {
                var nasname = (e.NasName ?? string.Empty).Trim();
                byHost.TryGetValue(nasname, out var device);
                rows.Add(new NasBoardRow
                {
                    DeviceId = device?.Id,
                    NasId = e.Id,
                    Name = device?.Name ?? (string.IsNullOrWhiteSpace(e.ShortName) ? null : e.ShortName),
                    Region = device?.Region,
                    ServerMode = device?.ServerMode,
                    Host = nasname,
                    Registered = true,
                    Orphan = device == null,
                    Type = e.Type,
                    Description = e.Description,
                    SecretLength = e.SecretLength,
                    AllowedByClientsConf = e.AllowedByClientsConf,
                    SecretFrom = e.SecretLength == 0 ? "بلا سرّ"
                        : e.SecretEqualsGlobal ? "عام" : "جهاز"
                });
            }

            var listed = new HashSet<string>(entries
                .Select(e => (e.NasName ?? string.Empty).Trim())
                .Where(h => h.Length > 0), StringComparer.OrdinalIgnoreCase);
            foreach (var d in cards)
            {
                var host = NasName(d);
                // عنوانٌ في الجدول سطرُهُ واحدٌ مهما تكاثرتِ البطاقاتُ عليه: عدَّها
                // غيرَ مسجَّلةٍ يوجّهُ التصليحَ للغلطِ نفسِه.
                if (host != null && listed.Contains(host)) continue;
                rows.Add(new NasBoardRow
                {
                    DeviceId = d.Id,
                    Name = d.Name,
                    Region = d.Region,
                    ServerMode = d.ServerMode,
                    Host = host,
                    Registered = false,
                    AllowedByClientsConf = allowedByClientsConf == null || host == null
                        ? (bool?)null
                        : allowedByClientsConf(host)
                });
            }
            return rows;
        }

        /// <summary>
        /// لوحةُ nas: قراءةٌ لا تُظهرُ سرّاً، وحكمٌ على كلِّ عنوانٍ بما يسمعُ به
        /// clients.conf — فسطرٌ أخضرُ في الجدولِ لا يفتحُ باباً إن لم يكن المضيفُ في القائمة.
        /// </summary>
        public async Task<NasBoardResult> ListNasAsync()
        {
            var devices = await _context.MikroTikDevices
                .OrderBy(d => d.Region)
                .ThenBy(d => d.Name)
                .ToListAsync();
            var entries = await _nas.ListAsync();
            return new NasBoardResult
            {
                Readable = entries != null,
                GlobalSecretConfigured = _nas.HasGlobalSecret,
                ReadClientsFromNas = _nas.ReadClientsFromNas,
                AllowedClientsConfigured = _nas.AllowedClients.Count > 0,
                AllowedClients = _nas.AllowedClients.ToList(),
                Rows = ShapeNasBoard(entries, devices, host => _nas.IsHostAllowed(host) ?? false)
            };
        }

        public static string SafeLastError(string error, bool isOnline)
            => isOnline || string.IsNullOrWhiteSpace(error)
                ? null
                : "تعذّر الاتصال بالراوتر — راجع العنوان والمنفذ وبيانات API وسجل الخادم";

        private async Task ProbeAsync(MikroTikDevice device)
        {
            var host = NasName(device);
            try
            {
                var probe = await _mikroTik.TestConnectionAsync(device);
                device.IsOnline = true;
                device.Status = "Online";
                device.LastError = null;
                device.RouterIdentity = probe.Identity;
                device.RouterOsVersion = probe.Version;
                device.RadiusWarnings = probe.RadiusWarnings
                    ?? new List<string> { MikroTikService.RadiusUnreadableNote };
                if (probe.RadiusWarnings?.Count > 0)
                    _logger.LogWarning("MikroTik {Name}: الراوتر متصل لكنه غير جاهز للراديوس — {Warnings}",
                        device.Name, string.Join(" | ", probe.RadiusWarnings));
            }
            catch (Exception ex)
            {
                device.IsOnline = false;
                device.Status = "Offline";
                device.LastError = SafeLastError(ex.Message, false);
                // هويةٌ قديمة بجانب «غير متصل» تُقنع المشغّل أن العنوان ما زال هو
                // هو، وهو ما لا يعرفه: الفحص هذه المرة لم يصل لأحد.
                device.RouterIdentity = null;
                device.RouterOsVersion = null;
                device.RadiusWarnings = null;
                _logger.LogWarning("MikroTik {Name} ({Host}:{Port}) offline: {Msg}",
                    device.Name, host, device.ApiPort, ex.Message);
            }
            device.LastCheckedAt = DateTime.Now;
        }
    }
}
