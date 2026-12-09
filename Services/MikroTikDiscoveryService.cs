using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ISPSystem.Services
{
    /// <summary>إعدادات اكتشاف المايكروتيك — تُربط من قسم MikroTikDiscovery في appsettings</summary>
    public class MikroTikDiscoveryOptions
    {
        /// <summary>
        /// مُطفأ افتراضاً: المسحُ يسأل كل راوترٍ مسجّلٍ عن جيرانه، وهو سلوكُ شبكةٍ
        /// كاملٌ يُدار من شاشة، لا ضريبةٌ صامتة على كل وصلة API.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>دورة المسح بالدقائق — أقلّ من ثلاثٍ يزدحم سجلُ التدقيق بلا معنى.</summary>
        public int IntervalMinutes { get; set; } = 5;

        public int MaxParallelRouters { get; set; } = 3;
    }

    /// <summary>
    /// طبقة الاكتشاف: من ظهر على الشبكة حديثاً، كيف سُجّل، ومتى يُتناسى.
    ///
    /// المصدرُ الوحيد للمعلومة هو الراوترات المسجّلة نفسها — لا مسحُ منافذَ ولا
    /// تجربةُ دخول. جهازٌ جديدٌ في الشبكة يظهر في /ip/neighbor لراوترٍ يعرفه،
    /// ومن هنا يأتي «يظهر فوراً» بلا أي طرفٍ ثالث.
    /// </summary>
    public class MikroTikDiscoveryService
    {
        private readonly AppDbContext _db;
        private readonly MikroTikService _mikroTik;
        private readonly MikroTikDeviceService _devices;
        private readonly MikroTikProvisionService _provision;
        private readonly AuditService _audit;
        private readonly ILogger<MikroTikDiscoveryService> _logger;
        private readonly TowerAdoptionService _adoption;

        public MikroTikDiscoveryService(AppDbContext db, MikroTikService mikroTik,
            MikroTikDeviceService devices, MikroTikProvisionService provision,
            AuditService audit, ILogger<MikroTikDiscoveryService> logger, TowerAdoptionService adoption)
        {
            _db = db;
            _mikroTik = mikroTik;
            _devices = devices;
            _provision = provision;
            _audit = audit;
            _logger = logger;
            _adoption = adoption;
        }

        public async Task<List<DiscoveredDeviceResponse>> ListAsync(string status)
        {
            var rows = await _db.MikroTikDiscoveredDevices.AsNoTracking()
                .OrderByDescending(r => r.LastSeenAt)
                .ToListAsync();

            // الأسماءُ من بطاقةٍ واحدةٍ لكل سطرٍ مربوط: لا رحلةُ DbContextٍ لكل صف
            // في شاشةٍ تُفتح كل عشرين ثانية.
            var ids = rows.Where(r => r.DeviceId != null).Select(r => r.DeviceId.Value).Distinct().ToList();
            var names = ids.Count == 0
                ? new Dictionary<int, string>()
                : await _db.MikroTikDevices.Where(d => ids.Contains(d.Id))
                    .ToDictionaryAsync(d => d.Id, d => d.Name);

            var now = DateTime.Now;
            return rows
                .Where(r => string.IsNullOrWhiteSpace(status) || status == "all" || r.Status == status)
                .Select(r => DiscoveredDeviceResponse.From(r,
                    r.DeviceId != null && names.TryGetValue(r.DeviceId.Value, out var n) ? n : null, now))
                .ToList();
        }

        /// <summary>
        /// دورةُ مسحٍ كاملة: سؤالُ كل راوترٍ مفعّلٍ عن جيرانه، ثم دمجُ ما ظهر في
        /// سجلٍ واحدٍ لكل جهازٍ حقيقي. القراءةُ متوازنةٌ بحدّ والدمجُ تسلسليّ —
        /// التكرارُ يُحسب في الذاكرة لا باصطدامٍ على مفتاحٍ فريد.
        /// </summary>
        public async Task<DiscoverySweepResult> SweepAsync(string trigger, int maxParallel = 3)
        {
            var result = new DiscoverySweepResult { Trigger = trigger };
            var routers = await _db.MikroTikDevices.Where(d => d.IsEnabled).ToListAsync();
            result.Routers = routers.Count;

            if (routers.Count == 0)
            {
                result.Errors.Add("لا راوتر مفعّل يُسأل عن جيرانه — سجّل سيرفراً في صفحة «السيرفرات» أولاً");
                return result;
            }

            using var gate = new SemaphoreSlim(Math.Max(1, maxParallel));
            var sightings = new ConcurrentBag<(MikroTikDevice Router, List<RouterNeighbor> Neighbors, string Error)>();
            await Task.WhenAll(routers.Select(async router =>
            {
                await gate.WaitAsync();
                try
                {
                    sightings.Add((router, await _mikroTik.GetNeighborsAsync(router), null));
                }
                catch (Exception ex)
                {
                    // راوترٌ ميتٌ لا يُبطل مسحَ الأحياء: القاطعُ يتولّاه والفشلُ يُعلَن في الخلاصة.
                    sightings.Add((router, null, ex.Message));
                }
                finally { gate.Release(); }
            }));

            await using (var inventoryGate = await DiscoveryInventory.EnterAsync(_db))
            {
            var rows = await _db.MikroTikDiscoveredDevices.ToListAsync();
            var liveCards = new HashSet<int>(await _db.MikroTikDevices.Select(d => d.Id).ToListAsync());
            var byMac = new Dictionary<string, MikroTikDiscoveredDevice>(StringComparer.OrdinalIgnoreCase);
            var byAddr = new Dictionary<string, MikroTikDiscoveredDevice>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows)
            {
                var normalizedMac = DiscoveryInventory.Mac(r.MacAddress);
                if (normalizedMac != null) byMac[normalizedMac] = r;
                if (!string.IsNullOrEmpty(r.Address)) byAddr[$"{r.ViaDeviceId}:{r.Address}"] = r;
            }

            // عنوانٌ يساوي عنوان بطاقةٍ مسجّلة = الجهازُ معروفٌ سلفاً، وسطرُه ليس
            // «جديداً». البطاقةُ لا تحمل ماكها، فالعنوانُ هو الدليل المتاح.
            var knownByAddress = new Dictionary<string, MikroTikDevice>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in routers)
            {
                if (!string.IsNullOrWhiteSpace(d.IpAddress)) knownByAddress[d.IpAddress.Trim()] = d;
                if (!string.IsNullOrWhiteSpace(d.VpnIp)) knownByAddress[d.VpnIp.Trim()] = d;
                if (!string.IsNullOrWhiteSpace(d.PublicIp)) knownByAddress[d.PublicIp.Trim()] = d;
            }

            var now = DateTime.Now;
            var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var freshKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var batch in sightings.OrderBy(s => s.Router?.Id))
            {
                if (batch.Error != null)
                {
                    result.Errors.Add($"{batch.Router?.Name}: {batch.Error}");
                    continue;
                }
                result.RoutersAnswered++;

                foreach (var n in batch.Neighbors ?? new List<RouterNeighbor>())
                {
                    var address = DiscoveryInventory.Ip(n.Address) ?? "";
                    var mac = DiscoveryInventory.Mac(n.MacAddress) ?? "";
                    if (address.Length == 0 && mac.Length == 0) continue;

                    var addressKey = $"{batch.Router.Id}:{address}";
                    var key = mac.Length > 0 ? "mac:" + mac : "ip:" + addressKey;
                    if (!counted.Add(key)) continue;
                    result.Seen++;

                    var row = mac.Length > 0 && byMac.TryGetValue(mac, out var byM) ? byM : null;
                    if (row == null && byAddr.TryGetValue(addressKey, out var byA)
                        && (mac.Length == 0 || DiscoveryInventory.Mac(byA.MacAddress) == null || DiscoveryInventory.Mac(byA.MacAddress) == mac))
                        row = byA;
                    // السجل القديم مفتاحه عنوان/منفذ/MAC؛ لا ننشئ نسخة تخالف فهرسه.
                    row ??= rows.FirstOrDefault(r => r.Address == address && r.ApiPort == 8728
                        && (DiscoveryInventory.Mac(r.MacAddress) ?? "") == mac);

                    // حذفُ بطاقةٍ يُخلي سطرَها فيعود مرشّحاً للتسجيل لا «مسجّلاً بلا بطاقة»،
                    // وعنوانٌ مطابقٌ لبطاقةٍ مسجّلة يُرمَّم الرابطُ إليه.
                    var card = knownByAddress.TryGetValue(address, out var byAddrCard) ? byAddrCard : null;
                    if (row != null && row.Status == "Registered" && card == null
                        && (row.DeviceId == null || !liveCards.Contains(row.DeviceId.Value)))
                    {
                        row.Status = "New";
                        row.DeviceId = null;
                    }

                    if (row == null)
                    {
                        row = new MikroTikDiscoveredDevice
                        {
                            Address = address,
                            MacAddress = mac,
                            FirstSeenAt = now,
                            Source = "Neighbor",
                            Status = card != null ? "Registered" : "New",
                            DeviceId = card?.Id
                        };
                        _db.MikroTikDiscoveredDevices.Add(row);
                        rows.Add(row);
                        if (mac.Length > 0) byMac[mac] = row;
                        if (address.Length > 0) byAddr[addressKey] = row;
                    }
                    else if (row.Status == "New" && card != null)
                    {
                        // بطاقةٌ مسجّلةٌ وسطرُها غير مربوطٍ بها: حُذفت بطاقتُه أو
                        // اكتُشف بعنوانٍ جديد — الرابطُ يُرمَّم، وإلا بقي «جديداً»
                        // إلى أبد الآبدين في شاشةٍ تُصدّق نفسها.
                        row.Status = "Registered";
                        row.DeviceId = card.Id;
                    }

                    var oldAddressKey = $"{row.ViaDeviceId}:{row.Address}";
                    if (byAddr.TryGetValue(oldAddressKey, out var previous) && previous == row) byAddr.Remove(oldAddressKey);
                    row.Address = address;
                    if (mac.Length > 0) { row.MacAddress = mac; byMac[mac] = row; }
                    if (address.Length > 0) byAddr[addressKey] = row;
                    row.Identity = Coalesce(n.Identity, row.Identity);
                    row.Model = Coalesce(n.Model, row.Model);
                    row.Version = Coalesce(n.Version, row.Version);
                    row.ViaDeviceId = batch.Router?.Id;
                    row.ViaDeviceName = batch.Router?.Name ?? row.ViaDeviceName;
                    row.ViaInterface = Coalesce(n.Interface, row.ViaInterface);
                    if (row.Source != "Manual") row.Source = "Neighbor";
                    row.LastSeenAt = now;
                    row.SeenCount++;

                    if (row.Status == "New" && (now - row.FirstSeenAt) <= DiscoveredDeviceResponse.FreshWindow)
                        freshKeys.Add(key);
                }
            }

            await _db.SaveChangesAsync();
            result.Fresh = freshKeys.Count;
            }

            foreach (var batch in sightings.Where(s => s.Error == null).OrderBy(s => s.Router.Id))
            {
                var report = await _adoption.MergeSightingsAsync(batch.Router, batch.Neighbors);
                await _audit.Log("DiscoverTowerInventory", "TowerSite", report.TowerSiteId, report.Sentence);
            }

            await _audit.Log("MikroTikDiscoverySweep", "MikroTikDiscovery", 0,
                $"مسحٌ ({trigger}): {result.RoutersAnswered}/{result.Routers} راوتراً أجاب، "
                + $"{result.Seen} جاراً، {result.Fresh} ظهر حديثاً",
                result.Errors.Count == 0 ? "Success" : "Warning");

            return result;
        }

        /// <summary>
        /// فحصُ عنوانٍ باعتمادياتٍ يكتبها المشغّل الآن. نجاحُ الفحص يستحق سطراً في
        /// القائمة: من أثبتَ أنه مايكروتيك حيٌّ صار معروفاً قبل أن تُفتح له بطاقة.
        /// كلمة المرور لا تُخزَّن في السطر ولا تُعاد في الردّ.
        /// </summary>
        public async Task<MikroTikProbeResult> ProbeAsync(ProbeAddressRequest dto)
        {
            var port = dto.Port is > 0 and < 65536 ? dto.Port.Value : 8728;
            var probe = await _mikroTik.TestConnectionAsync(dto.Address, port, dto.Username, dto.Password);

            var address = (dto.Address ?? "").Trim();
            var row = await _db.MikroTikDiscoveredDevices.FirstOrDefaultAsync(r =>
                r.Address == address && r.ApiPort == port);
            var now = DateTime.Now;
            if (row == null)
            {
                row = new MikroTikDiscoveredDevice
                {
                    Address = address,
                    // فارغةٌ لا null: الفهرسُ الفريد يعدُّ nulls متغايرة، فالتكرارُ
                    // بالفحصِ نفسه كان سينشر أسطراً متطابقة لا يميّزها شيء.
                    MacAddress = "",
                    ApiPort = port,
                    Source = "Probe",
                    FirstSeenAt = now,
                    LastSeenAt = now
                };
                _db.MikroTikDiscoveredDevices.Add(row);
            }
            else
            {
                row.LastSeenAt = now;
                row.SeenCount++;
            }
            row.Identity = Coalesce(probe.Identity, row.Identity);
            row.Version = Coalesce(probe.Version, row.Version);
            row.Model = Coalesce(probe.BoardName, row.Model);
            await _db.SaveChangesAsync();

            var readiness = MikroTikService.DescribeRadiusReadiness(probe.RadiusWarnings);
            await _audit.Log("MikroTikProbeAddress", "MikroTikDiscovery", row.Id,
                $"فحصُ العنوان {address}:{port} — هويّة {probe.Identity ?? "غير معروفة"}"
                + (readiness == null ? "" : $" — {readiness}"),
                readiness == null ? "Success" : "Warning");
            return probe;
        }

        /// <summary>سطرٌ يُضاف باليد: سلكٌ في برجٍ لا يراه أي راوترٍ مسجّل بعد.</summary>
        public async Task<MikroTikDiscoveredDevice> AddManualAsync(string address, int port, string notes)
        {
            address = (address ?? "").Trim();
            if (address.Length == 0)
                throw new Exception("العنوان مطلوب");
            if (port < 1 || port > 65535) port = 8728;

            var row = await _db.MikroTikDiscoveredDevices.FirstOrDefaultAsync(r =>
                r.Address == address && r.ApiPort == port);
            var now = DateTime.Now;
            if (row == null)
            {
                row = new MikroTikDiscoveredDevice
                {
                    Address = address,
                    MacAddress = "",
                    ApiPort = port,
                    Source = "Manual",
                    FirstSeenAt = now,
                    LastSeenAt = now
                };
                _db.MikroTikDiscoveredDevices.Add(row);
            }
            else
            {
                row.Source = "Manual";
                row.LastSeenAt = now;
                row.SeenCount++;
            }
            row.Notes = Truncate(notes, 500) ?? row.Notes;
            await _db.SaveChangesAsync();

            await _audit.Log("AddDiscoveredDevice", "MikroTikDiscovery", row.Id,
                $"أُضيف يدوياً: {address}:{port}");
            return row;
        }

        /// <summary>تناسٍ لا حذف: السطرُ يبقى بشاهديهِ، وشاشةُ «الجديد» تتنظّف.</summary>
        public async Task<MikroTikDiscoveredDevice> SetStatusAsync(int id, string status, string notes)
        {
            if (status != "New" && status != "Ignored")
                throw new Exception("الحالة المسموح بتعديلها: جديد أو متجاهَل");

            var row = await _db.MikroTikDiscoveredDevices.FindAsync(id);
            if (row == null) throw new Exception("السطر غير موجود");
            if (row.Status == "Registered")
                throw new Exception("هذا السطر سُجّل بطاقةً — أدرِ الجهاز من صفحة السيرفرات");

            row.Status = status;
            if (notes != null) row.Notes = Truncate(notes, 500);
            await _db.SaveChangesAsync();

            await _audit.Log(status == "Ignored" ? "IgnoreDiscoveredDevice" : "RestoreDiscoveredDevice",
                "MikroTikDiscovery", row.Id,
                $"{(status == "Ignored" ? "تجاهُل" : "إعادة")}: {Describe(row)}");
            return row;
        }

        /// <summary>
        /// بطاقةٌ من سطرٍ مكتشَف، ثم قالبُ الضبط إن طُلب — الطلبُ واحدٌ لأن الفنيّ
        /// واقفٌ أمام صندوقٍ جديد ولا يريد زرتين تفصلهما شاشة.
        /// </summary>
        public async Task<(MikroTikDevice Device, List<CommandOutcome> Apply, string ApplyError)> RegisterAsync(
            int id, RegisterDiscoveredDeviceRequest dto)
        {
            var row = await _db.MikroTikDiscoveredDevices.FindAsync(id);
            if (row == null) throw new Exception("السطر غير موجود");
            if (row.Status == "Registered" && row.DeviceId != null)
                throw new Exception($"هذا السطر مسجّل مسبقاً في البطاقة رقم {row.DeviceId}");

            if (string.IsNullOrWhiteSpace(dto.Name))
                throw new Exception("اسم الجهاز مطلوب");

            var address = (dto.IpAddress ?? dto.VpnIp ?? row.Address ?? "").Trim();
            if (address.Length == 0)
                throw new Exception("لا عنوان للجهاز — أدرِجه في الحقل: الجهازُ لم يبثّ عنواناً بعد");
            if (string.IsNullOrEmpty(dto.Password))
                throw new Exception("كلمة مرور الجهاز مطلوبة للتسجيل — الاكتشافُ لا يخزّن أسراراً");

            var port = dto.ApiPort is > 0 and < 65536 ? dto.ApiPort.Value : row.ApiPort;

            // منعُ تكرار مفتاح السطر قبل إنشاء البطاقة: لو مررنا بالفهرس الفريد
            // (عنوان+منفذ+ماك) لسقط التسجيل برسالة EF إنجليزية لا يفهمها أحد في البرج.
            var clash = await _db.MikroTikDiscoveredDevices.FirstOrDefaultAsync(r =>
                r.Id != row.Id && r.Address == address && r.ApiPort == port && r.MacAddress == row.MacAddress);
            if (clash != null)
                throw new Exception(
                    $"{address}:{port} يملأه السطر رقم {clash.Id} بالفعل — سجّل البطاقة من ذلك السطر أو صحّح العنوان");

            var device = await _devices.Create(new MikroTikDevice
            {
                Name = dto.Name.Trim(),
                Region = dto.Region,
                IpAddress = address,
                VpnIp = (dto.VpnIp ?? address).Trim(),
                ConnectionType = string.IsNullOrWhiteSpace(dto.ConnectionType) ? "Direct" : dto.ConnectionType,
                Username = string.IsNullOrWhiteSpace(dto.Username) ? "admin" : dto.Username.Trim(),
                Password = dto.Password,
                ApiPort = port,
                RadiusSecret = dto.RadiusSecret,
                Location = dto.Location,
                Notes = Truncate(dto.Notes ?? row.Notes, 1000),
                IsEnabled = true
            });

            row.Status = "Registered";
            row.DeviceId = device.Id;
            row.Address = address;
            row.ApiPort = port;
            await _db.SaveChangesAsync();

            await _audit.Log("RegisterDiscoveredDevice", "MikroTik", device.Id,
                $"بطاقة «{device.Name}» من سطرٍ مكتشَف ({(row.MacAddress?.Length > 0 ? row.MacAddress : address)})");

            List<CommandOutcome> apply = null;
            string applyError = null;
            if (dto.ProfileId != null && dto.ProfileId.Value > 0)
            {
                try
                {
                    apply = await _provision.ApplyToDeviceAsync(device.Id, dto.ProfileId.Value);
                }
                catch (Exception ex)
                {
                    // البطاقةُ أُنشئت والسرٌّ محفوظ: التسجيلُ نجح ولو تعذّر القالب،
                    // فالسطرُ يصبح «مسجّلاً» ويظهر عليه زرُّ «طبّق قالباً» من جديد.
                    // رميُ استثناء هنا كان يترك الفنيّ في حوارٍ مفتوح يردّ عليه
                    // هذه المرة بـ«مسجّل مسبقاً» — لا مخرج له منه.
                    _logger.LogWarning(ex, "جارٍ مسجّل {Name}: فشل تطبيق القالب {Profile}",
                        device.Name, dto.ProfileId);
                    applyError = ex.Message;
                }
            }

            return (device, apply, applyError);
        }

        private static string Coalesce(string fresh, string fallback)
            => string.IsNullOrWhiteSpace(fresh) ? fallback : fresh.Trim();

        /// <summary>أقصرُ وصفٍ يُعرّف السطر في سجلٍ مقروء: العنوانُ فإن ماكُه.</summary>
        private static string Describe(MikroTikDiscoveredDevice r)
            => !string.IsNullOrWhiteSpace(r.Address) ? r.Address
                : !string.IsNullOrWhiteSpace(r.MacAddress) ? r.MacAddress : "بلا عنوان";

        private static string Truncate(string v, int max)
        {
            if (string.IsNullOrWhiteSpace(v)) return null;
            var t = v.Trim();
            return t.Length <= max ? t : t[..max];
        }
    }

    /// <summary>
    /// الحلقة الخلفية: كل دورةٍ تسأل الراوتراتُ عن جيرانها، فيظهر الصندوق الجديد
    /// في الشاشة قبل أن يسأل أحد. مُطفأٌ افتراضاً — السؤالُ رحلةُ API لكل راوتر،
    /// ومن يُشغّله يعرف شبكته أفضل من أيّ افتراضٍ هنا.
    /// </summary>
    public class MikroTikDiscoveryWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly MikroTikDiscoveryOptions _options;
        private readonly ILogger<MikroTikDiscoveryWorker> _logger;

        public MikroTikDiscoveryWorker(IServiceScopeFactory scopeFactory,
            IOptions<MikroTikDiscoveryOptions> options, ILogger<MikroTikDiscoveryWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _options = options.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled)
            {
                _logger.LogInformation("MikroTikDiscoveryWorker معطّل من الإعدادات (MikroTikDiscovery:Enabled=false)");
                return;
            }

            var minutes = Math.Max(1, _options.IntervalMinutes);
            _logger.LogInformation("MikroTikDiscoveryWorker بدأ — مسحٌ كل {Min} دقيقة", minutes);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var service = scope.ServiceProvider.GetRequiredService<MikroTikDiscoveryService>();
                    var result = await service.SweepAsync("خلفية", _options.MaxParallelRouters);
                    if (result.Fresh > 0)
                        _logger.LogInformation("اكتشاف المايكروتيك: {Fresh} جهازاً ظهر حديثاً", result.Fresh);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "خطأ في دورة اكتشاف المايكروتيك");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(minutes), stoppingToken);
                }
                catch (TaskCanceledException) { }
            }
        }
    }
}
