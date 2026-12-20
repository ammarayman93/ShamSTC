#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// نقطةُ التحكم بأجهزة الراديو: السجلُّ والكتابة على الهواء معاً.
    ///
    /// ثلاثُ قواعد تحكم كل شيء هنا:
    ///
    /// 1) القراءةُ لا تحتاج بوابةً ولا تأكيداً، الكتابةُ تحتاج الاثنين. المفتاح
    ///    Radio:Control:Enabled مغلقٌ افتراضياً فلا تصل كتابةٌ إلى الهواء مهما كانت
    ///    صلاحية الدخول — شاشةُ الجرد وحدها تعمل، والصيانةُ تفتحه من البيئة وتُغلقه.
    /// 2) لا كتابةَ بلا قراءةٍ قبلها. الجهازُ هو مصدر الحقيقة، والفرقُ المعروض على
    ///    الشاشة يُحسب من آخر صورةٍ قُرئت منه لا من حقول النموذج.
    /// 3) لا سرّ يخرج: البطاقةُ تُرجع hasPassword، وسجلُّ التدقيق يذكر الحقول لا كلمة
    ///    المرور التي يفتح بها المشغّل الباب أصلاً.
    /// </summary>
    public class RadioControlService
    {
        private static readonly string[] KnownVendors =
            { "MikroTik", "Ubiquiti", "Mimosa", "Cambium", "TaRdya", "Generic" };
        private static readonly string[] Lifecycles = { "Approved", "Pending", "Rejected" };

        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly IConfiguration _config;
        private readonly RouterCircuitBreaker _breaker;
        private readonly ILogger<RadioControlService> _logger;

        /// <summary>الترتيبُ مهم: قالبُ الأوامر يقبل كل شيء، فيأتي أخيراً كملجأ.</summary>
        private readonly IRadioDriver[] _drivers;

        public RadioControlService(AppDbContext context, AuditService audit, IConfiguration config,
            RouterCircuitBreaker breaker, ILogger<RadioControlService> logger, IRadioDriver[] drivers)
        {
            _context = context;
            _audit = audit;
            _config = config;
            _breaker = breaker;
            _logger = logger;
            _drivers = drivers;
        }

        // =========================================================
        // البوابة والإعدادات
        // =========================================================

        public bool ControlEnabled => _config.GetValue<bool?>("Radio:Control:Enabled") ?? false;
        public bool AllowInsecureHttp => _config.GetValue<bool?>("Radio:AllowInsecureHttp") ?? true;
        public bool AllowLoopbackTargets => _config.GetValue<bool?>("Radio:AllowLoopbackTargets") ?? false;

        public TimeSpan Timeout => TimeSpan.FromSeconds(
            Math.Clamp(_config.GetValue<int?>("Radio:TimeoutSeconds") ?? 12, 2, 120));

        private int MaxParallelReads =>
            Math.Clamp(_config.GetValue<int?>("Radio:MaxParallelReads") ?? 6, 1, 16);

        public RadioGateResponse Gate() => new RadioGateResponse
        {
            ControlEnabled = ControlEnabled,
            TimeoutSeconds = (int)Timeout.TotalSeconds,
            AllowInsecureHttp = AllowInsecureHttp,
            AllowLoopbackTargets = AllowLoopbackTargets,
            Drivers = _drivers.Select(d => d.Name).ToList(),
            MaxParallelReads = MaxParallelReads
        };

        /// <summary>رسالةُ الرفض واحدة في كل المسارات: يقرأها المشغّل كما هي على الشاشة.</summary>
        private void RequireControl()
        {
            if (!ControlEnabled)
                throw new Exception("التحكم بأجهزة الراديو مغلق (Radio:Control:Enabled=false). "
                    + "القراءةُ تعمل، والكتابةُ تُفعَّل وقت الصيانة من البيئة ثم تُطفأ.");
        }

        // =========================================================
        // السجل: قائمة + بطاقة
        // =========================================================

        public async Task<List<RadioDevice>> GetDevices(int? towerId, string vendor, string status, string search,
            string model = null, string ipRange = null, string role = null, string kind = null,
            string lifecycle = null, string category = null)
        {
            var q = _context.RadioDevices.AsNoTracking().AsQueryable();

            if (towerId != null) q = q.Where(d => d.TowerSiteId == towerId);
            if (!string.IsNullOrWhiteSpace(vendor))
            {
                var v = vendor.Trim();
                q = q.Where(d => d.Vendor == v);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim();
                q = q.Where(d => d.Status == st);
            }
            if (!string.IsNullOrWhiteSpace(model))
            {
                var m = model.Trim();
                q = q.Where(d => d.Model == m);
            }
            if (!string.IsNullOrWhiteSpace(kind))
            {
                var k = kind.Trim();
                q = q.Where(d => d.Kind == k);
            }
            if (!string.IsNullOrWhiteSpace(role))
            {
                var r = RoleOr(role);
                if (string.Equals(role.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase))
                    q = q.Where(d => d.Role != "Transmitter" && d.Role != "Receiver");
                else if (r == "Unknown")
                    throw new Exception("دور غير معروف — استخدم Transmitter أو Receiver أو Unknown");
                else
                    q = q.Where(d => d.Role == r);
            }
            if (!string.IsNullOrWhiteSpace(lifecycle))
            {
                var lc = NormalizeLifecycleOrNull(lifecycle);
                if (lc == null)
                    throw new Exception("نمط الحياة غير معروف — استخدم Approved أو Pending أو Rejected");
                q = q.Where(d => d.Lifecycle == lc);
            }
            if (!string.IsNullOrWhiteSpace(category))
            {
                var c = category.Trim().ToLowerInvariant();
                if (c == "transmitters" || c == "transmitter")
                    q = q.Where(d => d.Role == "Transmitter");
                else if (c == "receivers" || c == "receiver")
                    q = q.Where(d => d.Role == "Receiver");
                else if (c == "ptp" || c == "ptp-links" || c == "ptplinks")
                    q = q.Where(d => d.Kind == "PtP"
                        || _context.PtpLinks.Any(l => l.FromDeviceId == d.Id || l.ToDeviceId == d.Id));
                else if (c != "all")
                    throw new Exception("تصنيف غير معروف");
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(d => d.Name.Contains(s) || d.ManagementIp.Contains(s)
                                 || d.Model.Contains(s) || d.Ssid.Contains(s)
                                 || d.MacAddress.Contains(s) || d.SerialNumber.Contains(s));
            }

            var list = await q.OrderBy(d => d.TowerSiteId).ThenBy(d => d.Name).ToListAsync();
            if (!string.IsNullOrWhiteSpace(ipRange))
            {
                var matches = IpRangePredicate(ipRange);
                list = list.Where(d => matches(d.ManagementIp)).ToList();
            }
            return list;
        }

        /// <summary>
        /// مصفاة نطاق IP: عنوانٌ واحد أو CIDR أو مدى بشرطة أو بادئة تنتهي بنقطة.
        /// تُطابق نصَّ الإدارة كما هو مخزَّن، ولا تُخمَّن عناوين الجهاز من حقولٍ أخرى.
        /// </summary>
        public static Func<string, bool> IpRangePredicate(string spec)
        {
            if (string.IsNullOrWhiteSpace(spec)) return _ => true;
            var text = spec.Trim();
            if (text.EndsWith(".", StringComparison.Ordinal))
                return ip => !string.IsNullOrWhiteSpace(ip) && ip.Trim().StartsWith(text, StringComparison.OrdinalIgnoreCase);

            if (text.Contains('/'))
            {
                var parts = text.Split('/', 2);
                if (!IPAddress.TryParse(parts[0].Trim(), out var network) || !int.TryParse(parts[1].Trim(), out var prefix))
                    throw new Exception("صيغة نطاق IP غير صالحة — استخدم CIDR مثل 10.0.0.0/24 أو مدى مثل 10.0.0.1-10.0.0.50");
                var nb = network.GetAddressBytes();
                if (prefix < 0 || prefix > nb.Length * 8)
                    throw new Exception("طول بادئة CIDR غير صالح");
                return ip =>
                {
                    if (!IPAddress.TryParse((ip ?? "").Trim(), out var addr)) return false;
                    var ab = addr.GetAddressBytes();
                    if (ab.Length != nb.Length) return false;
                    int full = prefix / 8, rem = prefix % 8;
                    for (int i = 0; i < full; i++) if (ab[i] != nb[i]) return false;
                    if (rem > 0)
                    {
                        int mask = (0xFF << (8 - rem)) & 0xFF;
                        if ((ab[full] & mask) != (nb[full] & mask)) return false;
                    }
                    return true;
                };
            }

            if (text.Contains('-'))
            {
                var parts = text.Split('-', 2);
                if (!IPAddress.TryParse(parts[0].Trim(), out var first) || !IPAddress.TryParse(parts[1].Trim(), out var last))
                    throw new Exception("صيغة نطاق IP غير صالحة — استخدم CIDR مثل 10.0.0.0/24 أو مدى مثل 10.0.0.1-10.0.0.50");
                var sb = first.GetAddressBytes();
                var eb = last.GetAddressBytes();
                if (sb.Length != eb.Length || CompareBytes(sb, eb) > 0)
                    throw new Exception("مدى IP غير صالح: البداية يجب أن تسبق النهاية");
                return ip =>
                {
                    if (!IPAddress.TryParse((ip ?? "").Trim(), out var addr)) return false;
                    var ab = addr.GetAddressBytes();
                    if (ab.Length != sb.Length) return false;
                    return CompareBytes(ab, sb) >= 0 && CompareBytes(ab, eb) <= 0;
                };
            }

            if (!IPAddress.TryParse(text, out var single))
                throw new Exception("صيغة نطاق IP غير صالحة — أدخل عنواناً أو CIDR أو مدى");
            var target = single.GetAddressBytes();
            return ip => IPAddress.TryParse((ip ?? "").Trim(), out var addr)
                         && CompareBytes(addr.GetAddressBytes(), target) == 0;
        }

        private static int CompareBytes(byte[] a, byte[] b)
        {
            for (int i = 0; i < a.Length && i < b.Length; i++)
            {
                if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1;
            }
            return a.Length.CompareTo(b.Length);
        }

        public async Task<RadioDevice> GetDevice(int id)
            => await _context.RadioDevices.Include(d => d.Template)
                .FirstOrDefaultAsync(d => d.Id == id);

        public async Task<RadioDevice> Create(RadioDevice input)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            if (RoleOr(input.Role) != "Receiver") input.ParentDeviceId = null;
            await Validate(input, null);

            var device = new RadioDevice
            {
                Name = Trim(input.Name),
                Vendor = VendorOr(input.Vendor),
                Role = RoleOr(input.Role),
                Kind = Trim(input.Kind),
                Model = Trim(input.Model),
                SerialNumber = Trim(input.SerialNumber),
                MacAddress = NormalizeMac(input.MacAddress),
                ManagementIp = Trim(input.ManagementIp) ?? string.Empty,
                Port = PortOr(input.Port, input.UseTls),
                UseTls = input.UseTls,
                Username = Trim(input.Username),
                Password = input.Password,
                RadioName = Trim(input.RadioName),
                TemplateId = input.TemplateId,
                TowerSiteId = input.TowerSiteId,
                ClientId = input.ClientId,
                ParentDeviceId = input.ParentDeviceId,
                Lifecycle = NormalizeLifecycleOrNull(input.Lifecycle) ?? "Approved",
                DiscoverySource = Trim(input.DiscoverySource) ?? "Manual",
                DiscoveredAt = input.DiscoveredAt,
                ApprovedAt = input.ApprovedAt,
                ApprovedByUserId = input.ApprovedByUserId,
                Status = "Unknown",
                Notes = Trim(input.Notes),
                CreatedAt = DateTime.Now
            };

            _context.RadioDevices.Add(device);
            await _context.SaveChangesAsync();

            await _audit.Log("RadioCreate", "RadioDevice", device.Id,
                $"{device.Name} → {device.ManagementIp}:{device.Port} ({device.Vendor})");

            return device;
        }

        public async Task<RadioDevice> Update(int id, RadioDevice input)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            var device = await _context.RadioDevices.FirstOrDefaultAsync(d => d.Id == id);
            if (device == null) return null;

            input.TemplateId = input.TemplateId ?? device.TemplateId;
            if (RoleOr(input.Role) != "Receiver") input.ParentDeviceId = null;
            await Validate(input, id);

            await DiscoveryInventory.MarkAsync(_context, DiscoveryInventory.RadioKind, device.Id,
                device.TowerSiteId, device.MacAddress, device.ManagementIp);
            device.Name = Trim(input.Name);
            device.Vendor = VendorOr(input.Vendor);
            device.Role = RoleOr(input.Role);
            device.Kind = Trim(input.Kind);
            device.Model = Trim(input.Model);
            device.SerialNumber = Trim(input.SerialNumber);
            device.MacAddress = NormalizeMac(input.MacAddress);
            device.ManagementIp = Trim(input.ManagementIp) ?? string.Empty;
            device.Port = PortOr(input.Port, input.UseTls);
            device.UseTls = input.UseTls;
            device.Username = Trim(input.Username);

            // السرُّ كتابةٌ فقط: حقلٌ فارغٌ في نموذجٍ فتحته للتعديل يعني «لم أغيّره»،
            // لا «انسه» — وإلا صار كل حفظٍ للوصفِ مُعطِّلاً للدخول.
            if (!string.IsNullOrEmpty(input.Password))
                device.Password = input.Password;

            device.RadioName = Trim(input.RadioName);
            device.TemplateId = input.TemplateId;
            device.TowerSiteId = input.TowerSiteId;
            device.ClientId = input.ClientId;
            device.ParentDeviceId = input.ParentDeviceId;
            var lifecycle = NormalizeLifecycleOrNull(input.Lifecycle);
            if (lifecycle != null) device.Lifecycle = lifecycle;
            device.Notes = Trim(input.Notes);
            device.UpdatedAt = DateTime.Now;
            await DiscoveryInventory.MarkAsync(_context, DiscoveryInventory.RadioKind, device.Id,
                device.TowerSiteId, device.MacAddress, device.ManagementIp);

            await _context.SaveChangesAsync();

            await _audit.Log("RadioUpdate", "RadioDevice", device.Id,
                $"{device.Name} → {device.ManagementIp}:{device.Port}، "
                + (string.IsNullOrEmpty(input.Password) ? "بلا تغيير كلمة المرور" : "مع كلمة مرور جديدة"));

            return device;
        }

        public async Task<bool> Delete(int id)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            var device = await _context.RadioDevices.FirstOrDefaultAsync(d => d.Id == id);
            if (device == null) return false;

            if (await _context.RadioDevices.AnyAsync(d => d.ParentDeviceId == id))
                throw new Exception("لا يمكن حذف الجهاز: توجد مستقبلات مرتبطة به — افصل العلاقة أولاً");
            if (await _context.PtpLinks.AnyAsync(l => l.FromDeviceId == id || l.ToDeviceId == id))
                throw new Exception("لا يمكن حذف الجهاز: مرتبط بوصلة PTP — افصل الوصلة أولاً");

            await DiscoveryInventory.MarkAsync(_context, DiscoveryInventory.RadioKind, device.Id,
                device.TowerSiteId, device.MacAddress, device.ManagementIp, deleted: true);
            _context.RadioDevices.Remove(device);
            await _context.SaveChangesAsync();

            await _audit.Log("RadioDelete", "RadioDevice", id,
                $"حُذفَت بطاقة {device.Name} ({device.ManagementIp}) — لم يُمسَّ الجهازُ على الهواء");

            return true;
        }

        // =========================================================
        // القراءة الحيّة
        // =========================================================

        /// <summary>
        /// صورةٌ من الجهاز تُحفظ وتُعاد. الفشلُ لا يُبقي الحالة «Online»: بطاقةٌ لا
        /// تُجاب تُعرض ميتةً فوراً، لأن قائمةً فيها عشرون «Online» قديمة تُطمئن خطأً.
        /// </summary>
        public async Task<RadioDevice> Read(int id, CancellationToken ct)
        {
            var device = await GetDevice(id);
            if (device == null) throw new Exception("جهاز الراديو غير موجود");

            if (NeedsConfiguration(device))
            {
                device.Status = "NeedsConfig";
                device.LastError = ConfigurationMessage;
                await _context.SaveChangesAsync(ct);
                return device;
            }

            RadioSettings settings;
            try
            {
                settings = await WithLinkGuards(device, d => DriverFor(d).ReadAsync(Target(d), ct), ct);
            }
            catch when (!ct.IsCancellationRequested)
            {
                // الوسمُ عابرٌ في الذاكرة إن لم يُحفظ، فتبقى البطاقة «Online» من جولةٍ
                // سابقة وتُطمئن من لا يجب أن يطمئن. الحفظُ هُنا هو الخبرُ نفسه.
                await _context.SaveChangesAsync(CancellationToken.None);
                await RadioLinkSync.ForDevicesAsync(_context, new[] { id }, CancellationToken.None);
                throw;
            }

            Snapshot(device, settings, DateTime.Now);
            await _context.SaveChangesAsync();
            await RadioLinkSync.ForDevicesAsync(_context, new[] { id }, ct);

            return device;
        }

        /// <summary>
        /// تحديثٌ شامل بترددٍ مقصور: بلا حدٍّ، جولةٌ على مئة علبةٍ تعني مئة socket
        /// في لحظةٍ واحدة ونافذةً تُغلق قبل أن تعود.
        /// </summary>
        public async Task<List<RadioRefreshRow>> Refresh(int? towerId, string search, CancellationToken ct)
        {
            // متتبَّعةٌ هذه المرة: الجولةُ تكتب صورتها، و AsNoTracking كانت ستفرض
            // رحلةً لكل سطرٍ بعد القراءة.
            var q = _context.RadioDevices.AsQueryable();
            if (towerId != null) q = q.Where(d => d.TowerSiteId == towerId);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(d => d.Name.Contains(s) || d.ManagementIp.Contains(s) || d.Model.Contains(s));
            }
            var devices = await q.OrderBy(d => d.Name).ToListAsync();

            // القوالبُ تُحمَّل الآن كلها بسؤالٍ واحد: الخيوطُ المتوازية لا تلمس
            // DbContext، فلو تُرك التحميلُ للكاتب لانفجرت الجولةُ في منتصفها.
            await AttachTemplates(devices, ct);

            var read = new ConcurrentDictionary<int, RadioSettings>();
            var failed = new ConcurrentDictionary<int, Exception>();
            using var gate = new SemaphoreSlim(MaxParallelReads, MaxParallelReads);
            var budget = Timeout + TimeSpan.FromSeconds(3);

            await Task.WhenAll(devices.Select(async d =>
            {
                if (NeedsConfiguration(d))
                {
                    failed[d.Id] = new NeedsConfigurationException();
                    return;
                }
                await gate.WaitAsync(ct);
                try
                {
                    try
                    {
                        // سقفٌ لكلِّ علبةٍ لا للطلبِ كلِّه: مهلةُ HttpClient تعدُّ كلَّ
                        // عمليةِ قراءةٍ على الوصلة، والجولةُ على علبةٍ واحدةٍ دخولٌ ثم
                        // أسئلةٌ ثم خروج — فبلا هذا السقفِ تُطِلُّ علبةٌ صامتةٌ على مئةٍ
                        // حيّةٍ وتبقى الشاشةُ تدورُ حتى يُبطِلَها الموظف. الجامعُ يضعُ
                        // السقفَ نفسِهِ منذ كانَ «طويلُ الانتظارِ عطلُ وصلةٍ» خبراً يُجمَع.
                        using var deviceToken = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        deviceToken.CancelAfter(budget);
                        read[d.Id] = await WithLinkGuards(d, async x =>
                        {
                            try
                            {
                                return await DriverFor(x).ReadAsync(Target(x), deviceToken.Token);
                            }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                            {
                                // التحويلُ إلى عطلِ وصلةٍ لا إلى عطلٍ عام: القاطعُ يعملُ
                                // للأولِ دونَ الثاني، وإلا طُرِقتِ العلبةُ الصامتةُ في كلِّ
                                // تحديثٍ شاملٍ إلى أبدِ الآبدِ بلا استراحةٍ واحدة.
                                throw new RadioLinkException(
                                    $"انتهت مهلةُ قراءةِ {x.Name} — لم تُكمِلِ العلبةُ جوابَها في "
                                    + $"{budget.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} ثانية");
                            }
                        }, ct);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        failed[d.Id] = ex;
                    }
                }
                finally
                {
                    gate.Release();
                }
            }));

            var now = DateTime.Now;
            foreach (var d in devices)
            {
                if (read.TryGetValue(d.Id, out var s)) Snapshot(d, s, now);
                else if (failed.TryGetValue(d.Id, out var e))
                {
                    d.Status = StatusOf(e);
                    d.LastError = Cut(e.Message, 300);
                }
            }
            await _context.SaveChangesAsync();
            await RadioLinkSync.ForDevicesAsync(_context, devices.Select(d => d.Id));

            var rows = devices.Select(d => new RadioRefreshRow
            {
                Id = d.Id,
                Name = d.Name,
                ManagementIp = d.ManagementIp,
                Ok = failed.TryGetValue(d.Id, out var error) == false,
                Status = d.Status,
                Message = error?.Message,
                RadioEnabled = d.RadioEnabled,
                FrequencyMHz = d.FrequencyMHz,
                TxPowerDbm = d.TxPowerDbm,
                SignalDbm = d.SignalDbm,
                ConnectedClients = d.ConnectedClients,
                ConfigReadAt = d.ConfigReadAt
            }).ToList();

            var okCount = rows.Count(r => r.Ok);
            await _audit.Log("RadioRefresh", "RadioDevice", 0,
                $"تحديثٌ شامل: نجح {okCount} وفشل {rows.Count - okCount} من {rows.Count} بطاقة"
                + (towerId != null ? $" (برج {towerId})" : ""));

            return rows;
        }

        /// <summary>
        /// نتيجةُ سؤالٍ واحدٍ في دورةِ الجامع: «Read» تحملُ الصورةَ كلَّها، و«Failed» تحملُ
        /// جنسَ العطلِ وحدَه، و«Skipped» تعني أن البطاقةَ لم تُسأل لأن مسارَها مقفلٌ لحظةَ
        /// الدورة. الفرقُ بين «لم يُجِب» و«لم تُسأل» هو ما يمنعُ تاريخاً يكذب.
        /// </summary>
        public sealed class RadioCycleRead
        {
            public int DeviceId { get; set; }
            public string Outcome { get; set; }
            public string ErrorKind { get; set; }
            public int DurationMs { get; set; }
            public RadioSettings Settings { get; set; }
        }

        /// <summary>
        /// حلقةُ قراءةٍ بلا زرّ ولا سجلِّ تدقيق: الجامعُ يسألُ كلَّ بضعِ دقائق، ولو سلكَ
        /// مسارَ «تحديثٌ شامل» لأملى سجلَّ التدقيقِ حتى يصمتَ كلُّ شيءٍ آخر. البطاقةُ تُحدَّثُ
        /// كآخرِ صورة، والنتائجُ تُعاد ليُبنى عليها التاريخُ في خدمةِ القياسات.
        /// </summary>
        public async Task<List<RadioCycleRead>> ReadCycleAsync(List<RadioDevice> devices, DateTime now,
            CancellationToken ct)
        {
            await AttachTemplates(devices, ct);

            var results = new ConcurrentDictionary<int, RadioCycleRead>();
            using var gate = new SemaphoreSlim(MaxParallelReads, MaxParallelReads);
            var budget = Timeout + TimeSpan.FromSeconds(3);

            await Task.WhenAll(devices.Select(async d =>
            {
                // المستثنى انتظارٌ لا موت: من طَرقَ باباً مقفلاً كتبَ انقطاعاً لم يقع في الهواء.
                if (_breaker.IsOpen(d.ManagementIp, d.Port))
                {
                    results[d.Id] = new RadioCycleRead { DeviceId = d.Id, Outcome = "Skipped" };
                    return;
                }

                await gate.WaitAsync(ct);
                var sw = Stopwatch.StartNew();
                try
                {
                    using var deviceToken = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    deviceToken.CancelAfter(budget);
                    try
                    {
                        var settings = await WithLinkGuards(d,
                            x => DriverFor(x).ReadAsync(Target(x), deviceToken.Token), ct);
                        results[d.Id] = new RadioCycleRead
                        {
                            DeviceId = d.Id, Outcome = "Read", Settings = settings,
                            DurationMs = (int)sw.ElapsedMilliseconds
                        };
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (OperationCanceledException) when (deviceToken.IsCancellationRequested)
                    {
                        // سقفتِ الدورةُ لا العلبةُ سكتت: النصُّ العربيُّ يبقى في البطاقة،
                        // والتاريخُ يقرأُ الجنسَ مصنّفاً فلا يخلطُ بطيئاً بميّت.
                        d.Status = "Unreachable";
                        d.LastError = Cut($"لم يُجِب خلال {(int)budget.TotalSeconds} ثانية", 300);
                        results[d.Id] = new RadioCycleRead
                        {
                            DeviceId = d.Id, Outcome = "Failed", ErrorKind = "Timeout",
                            DurationMs = (int)sw.ElapsedMilliseconds
                        };
                    }
                    catch (NeedsConfigurationException) when (!ct.IsCancellationRequested)
                    {
                        results[d.Id] = new RadioCycleRead
                        {
                            DeviceId = d.Id, Outcome = "NeedsConfig", ErrorKind = "NeedsConfig",
                            DurationMs = (int)sw.ElapsedMilliseconds
                        };
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        results[d.Id] = new RadioCycleRead
                        {
                            DeviceId = d.Id, Outcome = "Failed", ErrorKind = StatusOf(ex),
                            DurationMs = (int)sw.ElapsedMilliseconds
                        };
                    }
                }
                finally
                {
                    gate.Release();
                }
            }));

            foreach (var d in devices)
                if (results.TryGetValue(d.Id, out var r) && r.Outcome == "Read")
                    Snapshot(d, r.Settings, now);

            await _context.SaveChangesAsync(ct);

            // الساقطُ في هذه الجولةِ خبرٌ حيٌّ على الوصلة لا على البطاقةِ وحدها: من طَرقَ
            // ولم يُجِبْ في هذه الجولةِ لا يُنتظَرُ حتى يَسقُطَ ختمُ آخرِ جوابٍ له.
            var asked = devices
                .Where(d => results.TryGetValue(d.Id, out var r) && r.Outcome != "Skipped")
                .Select(d => d.Id)
                .ToList();
            if (asked.Count > 0) await RadioLinkSync.ForDevicesAsync(_context, asked, ct);

            return devices.Select(d => results.TryGetValue(d.Id, out var r)
                ? r
                : new RadioCycleRead { DeviceId = d.Id, Outcome = "Skipped" }).ToList();
        }

        // =========================================================
        // المعاينة والتنفيذ
        // =========================================================

        /// <summary>
        /// الفرقُ بين ما على الهواء وما يريد المشغّل. لا يكتب شيئاً، ولا يُرجع سوى
        /// الحقول التي مَلأها — الباقي يظهر «لا يتغيّر» لا «فارغ».
        /// </summary>
        public async Task<RadioPreviewResponse> Preview(int id, RadioSettings desired, CancellationToken ct)
        {
            var device = await GetDevice(id);
            if (device == null) throw new Exception("جهاز الراديو غير موجود");

            ValidateSettings(desired);
            var current = await WithLinkGuards(device, d => DriverFor(d).ReadAsync(Target(d), ct), ct);
            Snapshot(device, current, DateTime.Now);
            await _context.SaveChangesAsync();

            var rows = Diff(current, desired);
            return new RadioPreviewResponse
            {
                Id = device.Id,
                Name = device.Name,
                Driver = DriverFor(device).Name,
                ControlEnabled = ControlEnabled,
                HasChanges = rows.Any(r => r.Changed),
                Rows = rows,
                After = await Shape(device),
                Warning = PreviewWarning(device, desired)
            };
        }

        /// <summary>
        /// التنفيذُ قراءةٌ ثم كتابةٌ ثم قراءة. الثالثةُ هي الجواب: إن قال الجهازُ بعد
        /// أن قبل الأمرُ شيئاً آخر، تظهر الشاشةُ ما يقوله هو لا ما أردناه.
        /// </summary>
        public async Task<RadioDevice> Apply(int id, RadioSettings desired, bool confirm, CancellationToken ct)
        {
            RequireControl();
            RequireConfirm(confirm);

            var device = await GetDevice(id);
            if (device == null) throw new Exception("جهاز الراديو غير موجود");

            ValidateSettings(desired);
            if (!desired.HasWritable())
                throw new Exception("لا حقلَ مُدخلٌ ليُكتب — املأ ما تريد تغييره ثم نفّذ");

            var before = await WithLinkGuards(device, d => DriverFor(d).ReadAsync(Target(d), ct), ct);

            var after = await WithLinkGuards(device, d => DriverFor(d).ApplyAsync(Target(d), desired, ct), ct);

            Snapshot(device, after, DateTime.Now);
            await _context.SaveChangesAsync();

            await _audit.Log("RadioApply", "RadioDevice", device.Id,
                $"{device.Name} ({device.ManagementIp}): "
                + string.Join(" | ", Diff(before, desired).Where(r => r.Changed)
                    .Select(r => $"{r.Label}: {r.Current} ← {r.Desired}")));

            return device;
        }

        /// <summary>
        /// وصلُ الراديو أو فصلُه. الفصلُ لا يلمس التردد والقدرة: زرٌّ في لوحةٍ يجب
        /// ألا يكون تعديلَ إعدادات بالخطأ.
        /// </summary>
        public async Task<RadioDevice> SetPower(int id, bool enabled, bool confirm, CancellationToken ct)
        {
            RequireControl();
            RequireConfirm(confirm);

            var device = await GetDevice(id);
            if (device == null) throw new Exception("جهاز الراديو غير موجود");

            if (!enabled && string.Equals(device.Role, "Transmitter", StringComparison.OrdinalIgnoreCase))
                _logger.LogWarning("فصلُ مرسل {Name} ({Ip}) بطلب من المشغّل", device.Name, device.ManagementIp);

            var after = await WithLinkGuards(device,
                d => DriverFor(d).SetRadioEnabledAsync(Target(d), enabled, ct), ct);

            Snapshot(device, after, DateTime.Now);
            await _context.SaveChangesAsync();

            await _audit.Log(enabled ? "RadioLinkUp" : "RadioLinkDown", "RadioDevice", device.Id,
                $"{(enabled ? "وصل" : "فصل")} الراديو {device.Name} ({device.ManagementIp})"
                + (device.TowerSiteId != null ? $" — برج {device.TowerSiteId}" : ""));

            return device;
        }

        // =========================================================
        // قوالب الأوامر
        // =========================================================

        public async Task<List<RadioCommandTemplate>> GetTemplates()
            => await _context.RadioCommandTemplates.AsNoTracking()
                .OrderBy(t => t.Name).ToListAsync();

        public async Task<RadioCommandTemplate> GetTemplate(int id)
            => await _context.RadioCommandTemplates.FirstOrDefaultAsync(t => t.Id == id);

        public async Task<RadioCommandTemplate> SaveTemplate(int? id, RadioCommandTemplate input)
        {
            var warnings = TemplateWarnings(input);
            var blocked = warnings.FirstOrDefault(w => w.StartsWith("مرفوض"));
            if (blocked != null) throw new Exception(blocked);

            RadioCommandTemplate tpl;
            if (id == null)
            {
                tpl = input;
                tpl.CreatedAt = DateTime.Now;
                _context.RadioCommandTemplates.Add(tpl);
            }
            else
            {
                tpl = await _context.RadioCommandTemplates.FirstOrDefaultAsync(t => t.Id == id);
                if (tpl == null) return null;
                tpl.Name = Trim(input.Name);
                tpl.Description = input.Description;
                tpl.LoginPath = input.LoginPath;
                tpl.LoginBody = input.LoginBody;
                tpl.ReadPath = input.ReadPath;
                tpl.WriteVerb = input.WriteVerb;
                tpl.WritePath = input.WritePath;
                tpl.WriteBody = input.WriteBody;
                tpl.EnablePath = input.EnablePath;
                tpl.DisablePath = input.DisablePath;
                tpl.FieldMap = input.FieldMap;
                tpl.IsActive = input.IsActive;
                tpl.UpdatedAt = DateTime.Now;
            }

            if (await _context.RadioCommandTemplates.AnyAsync(t => t.Name == tpl.Name && t.Id != tpl.Id))
                throw new Exception("يوجد قالبٌ بهذا الاسم مسبقاً");

            await _context.SaveChangesAsync();

            await _audit.Log(id == null ? "RadioTemplateCreate" : "RadioTemplateUpdate",
                "RadioCommandTemplate", tpl.Id, $"القالب «{tpl.Name}»");

            return tpl;
        }

        public async Task<bool> DeleteTemplate(int id)
        {
            var tpl = await _context.RadioCommandTemplates.FirstOrDefaultAsync(t => t.Id == id);
            if (tpl == null) return false;

            var usedBy = await _context.RadioDevices.CountAsync(d => d.TemplateId == id);
            if (usedBy > 0)
                throw new Exception($"لا يُحذف القالب: {usedBy} بطاقة راديو تعتمد عليه");

            _context.RadioCommandTemplates.Remove(tpl);
            await _context.SaveChangesAsync();

            await _audit.Log("RadioTemplateDelete", "RadioCommandTemplate", id, $"حُذف القالب «{tpl.Name}»");
            return true;
        }

        /// <summary>
        /// تحذيرانِ القالب: سرٌّ مكتوبٌ حرفياً فيه (والقالبُ مشتركٌ بين العلَب، فتجربةُ
        /// دخولٍ واحدة تصير مفتاح كل برج)، ومسارٌ يصلح الجهازَ لا يضبط راديوه.
        /// </summary>
        public List<string> TemplateWarnings(RadioCommandTemplate tpl)
        {
            var list = new List<string>();
            if (tpl == null) return list;

            foreach (var body in new[] { tpl.LoginBody, tpl.WriteBody })
            {
                if (string.IsNullOrWhiteSpace(body)) continue;
                var looksLiteral = body.Contains("password", StringComparison.OrdinalIgnoreCase)
                                   || body.Contains("passwd", StringComparison.OrdinalIgnoreCase)
                                   || body.Contains("pass=", StringComparison.OrdinalIgnoreCase);
                if (looksLiteral && !body.Contains("${pass}", StringComparison.OrdinalIgnoreCase)
                                  && !body.Contains("${user}", StringComparison.OrdinalIgnoreCase))
                    list.Add("مرفوض: كلمة مرورٍ حرفية في القالب. اكتب ${pass} لتؤخذ من بطاقة الجهاز وقت الإرسال.");
            }

            foreach (var path in new[] { tpl.LoginPath, tpl.ReadPath, tpl.WritePath, tpl.EnablePath, tpl.DisablePath })
            {
                var v = RadioTemplateDriver.RejectedPath(path);
                if (v != null) list.Add($"مرفوض: {v}");
            }

            if (list.Count == 0 && string.IsNullOrWhiteSpace(tpl.ReadPath))
                list.Add("لا مسار قراءة في القالب: ستعمل المعاينةُ على ما في القاعدة فقط، وتبقى الكتابةُ بلا تحقق.");

            return list;
        }

        public async Task<Dictionary<int, int>> TemplateUsage(List<int> templateIds)
        {
            if (templateIds == null || templateIds.Count == 0) return new Dictionary<int, int>();
            return await _context.RadioDevices
                .Where(d => d.TemplateId != null && templateIds.Contains(d.TemplateId.Value))
                .GroupBy(d => d.TemplateId.Value)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);
        }

        // =========================================================
        // الشكل للردود
        // =========================================================

        public async Task<RadioDeviceResponse> Shape(RadioDevice d)
        {
            if (d == null) return null;

            string towerName = null, clientName = null, parentName = null;

            if (d.TowerSiteId != null)
                towerName = await _context.TowerSites.Where(t => t.Id == d.TowerSiteId)
                    .Select(t => t.Name).FirstOrDefaultAsync();
            if (d.ClientId != null)
                clientName = await _context.Clients.Where(c => c.Id == d.ClientId)
                    .Select(c => c.FullName).FirstOrDefaultAsync();
            if (d.ParentDeviceId != null)
                parentName = await _context.RadioDevices.Where(x => x.Id == d.ParentDeviceId)
                    .Select(x => x.Name).FirstOrDefaultAsync();

            return Render(d, towerName, clientName, await TemplateNameAsync(d), parentName);
        }

        /// <summary>
        /// اسمُ القالبِ من البطاقةِ أولاً: من جلبَ «Include(d => d.Template)» لا يسألُ ثانيةً،
        /// ومن لم يجلبهُ — كبطاقةٍ أُنشئتَ الآن — يُسألُ سؤالٌ واحدٌ بالمعرِّف. أمّا إعادةُ
        /// سؤالِ جدولِ الأجهزةِ عن «TemplateId» الذي في اليدِ فليستْ توفيراً لسؤالٍ بل هُوَ
        /// السؤالُ نفسُهُ مرّةً ثانيةً بلا جوابٍ جديد.
        /// </summary>
        private async Task<string> TemplateNameAsync(RadioDevice d)
        {
            if (d.Template != null) return d.Template.Name;
            if (d.TemplateId == null) return null;
            return await _context.RadioCommandTemplates.Where(t => t.Id == d.TemplateId)
                .Select(t => t.Name).FirstOrDefaultAsync();
        }

        private RadioDeviceResponse Render(RadioDevice d, string towerName, string clientName,
            string templateName, string parentName)
            => RadioDeviceResponse.From(d, towerName, clientName, templateName,
                DriverFor(d).Name, DateTime.Now, parentName);

        public async Task<List<RadioDeviceResponse>> ShapeMany(List<RadioDevice> devices)
        {
            if (devices.Count == 0) return new List<RadioDeviceResponse>();

            var towerIds = devices.Where(d => d.TowerSiteId != null).Select(d => d.TowerSiteId.Value).Distinct().ToList();
            var clientIds = devices.Where(d => d.ClientId != null).Select(d => d.ClientId.Value).Distinct().ToList();
            var templateIds = devices.Where(d => d.TemplateId != null).Select(d => d.TemplateId.Value).Distinct().ToList();
            var parentIds = devices.Where(d => d.ParentDeviceId != null).Select(d => d.ParentDeviceId.Value).Distinct().ToList();

            var towers = await _context.TowerSites.Where(t => towerIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.Name);
            var clients = await _context.Clients.Where(c => clientIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.FullName);
            var templates = await _context.RadioCommandTemplates.Where(t => templateIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.Name);
            var parents = await _context.RadioDevices.Where(p => parentIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Name);

            var now = DateTime.Now;
            return devices.Select(d => RadioDeviceResponse.From(d,
                d.TowerSiteId != null && towers.TryGetValue(d.TowerSiteId.Value, out var tn) ? tn : null,
                d.ClientId != null && clients.TryGetValue(d.ClientId.Value, out var cn) ? cn : null,
                d.TemplateId != null && templates.TryGetValue(d.TemplateId.Value, out var tm) ? tm : null,
                DriverFor(d).Name, now,
                d.ParentDeviceId != null && parents.TryGetValue(d.ParentDeviceId.Value, out var pn) ? pn : null)).ToList();
        }

        public async Task<RadioDeviceDetailResponse> GetDetail(int id)
        {
            var device = await GetDevice(id);
            if (device == null) return null;

            var parent = device.ParentDeviceId == null
                ? null
                : await _context.RadioDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == device.ParentDeviceId);

            var children = await _context.RadioDevices.AsNoTracking()
                .Where(d => d.ParentDeviceId == id)
                .OrderBy(d => d.Name).ToListAsync();

            var links = await _context.PtpLinks.AsNoTracking()
                .Include(l => l.FromDevice)
                .Include(l => l.ToDevice)
                .Include(l => l.FromTowerSite)
                .Include(l => l.ToTowerSite)
                .Where(l => l.FromDeviceId == id || l.ToDeviceId == id)
                .OrderBy(l => l.Name).ToListAsync();

            var towerIds = new HashSet<int>();
            void AddTower(int? towerId) { if (towerId != null) towerIds.Add(towerId.Value); }
            AddTower(device.TowerSiteId);
            if (parent != null) AddTower(parent.TowerSiteId);
            foreach (var child in children) AddTower(child.TowerSiteId);
            foreach (var link in links)
            {
                AddTower(link.FromDevice?.TowerSiteId);
                AddTower(link.ToDevice?.TowerSiteId);
                AddTower(link.FromTowerSiteId);
                AddTower(link.ToTowerSiteId);
            }
            var towers = await _context.TowerSites.Where(t => towerIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.Name);
            string TowerName(int? towerId)
                => towerId != null && towers.TryGetValue(towerId.Value, out var tn) ? tn : null;

            RadioDeviceSummary Summary(RadioDevice d) => new RadioDeviceSummary
            {
                Id = d.Id,
                Name = d.Name,
                Vendor = d.Vendor,
                Role = d.Role,
                Kind = d.Kind,
                Model = d.Model,
                ManagementIp = d.ManagementIp,
                Status = d.Status,
                Lifecycle = string.IsNullOrWhiteSpace(d.Lifecycle) ? "Approved" : d.Lifecycle,
                TowerSiteId = d.TowerSiteId,
                TowerSiteName = TowerName(d.TowerSiteId)
            };

            var now = DateTime.Now;

            // البطاقةُ المفصّلةُ تملكُ أسماءِ ما حولَها قبلَ أن ترسمَ نفسها: البرجُ في قاموسِ
            // الأبراجِ الذي جُمِعَ للسطرِ كلِّه، والأبُ في اليدِ كياناً، والقالبُ جاءَ مع
            // «Include». الذي يُطلَبُ وحدهُ اسمُ العميلِ المشترك، لأنَّهُ لم يُسألْ في جولةٍ.
            var deviceClientName = device.ClientId == null ? null
                : await _context.Clients.Where(c => c.Id == device.ClientId)
                    .Select(c => c.FullName).FirstOrDefaultAsync();

            var detail = new RadioDeviceDetailResponse
            {
                Device = Render(device, TowerName(device.TowerSiteId), deviceClientName,
                    await TemplateNameAsync(device), parent?.Name),
                Parent = parent == null ? null : Summary(parent),
                Children = children.Select(Summary).ToList(),
                PtpLinks = links.Select(l =>
                {
                    var isFrom = l.FromDeviceId == id;
                    var peer = isFrom ? l.ToDevice : l.FromDevice;
                    return RadioPtpRelation.Of(l, isFrom, peer, TowerName, now);
                }).ToList()
            };

            var role = RoleOr(device.Role);
            if (role == "Receiver" && device.ParentDeviceId == null)
                detail.ReviewNotes.Add("مستقبِل بلا مرسِل مرتبط: العلاقة غير محدَّدة وتحتاج مراجعة يدوية");
            if (role != "Transmitter" && role != "Receiver")
                detail.ReviewNotes.Add("دور الجهاز غير محدَّد: صُنِّف للمراجعة دون تخمين");
            if (parent != null && RoleOr(parent.Role) != "Transmitter")
                detail.ReviewNotes.Add("الجهاز المرتبط ليس مرسِلاً: راجع العلاقة");
            foreach (var link in links)
            {
                if (link.FromDeviceId == null || link.ToDeviceId == null)
                    detail.ReviewNotes.Add($"وصلة «{link.Name}» فيها طرفٌ غير مرتبط بجهاز مسجَّل: راجعها دون تخمين");
            }

            return detail;
        }

        public async Task<RadioInventoryMetaResponse> GetMeta()
        {
            return new RadioInventoryMetaResponse
            {
                Vendors = await _context.RadioDevices.AsNoTracking()
                    .Where(d => d.Vendor != null && d.Vendor != "")
                    .Select(d => d.Vendor).Distinct().OrderBy(v => v).ToListAsync(),
                Models = await _context.RadioDevices.AsNoTracking()
                    .Where(d => d.Model != null && d.Model != "")
                    .Select(d => d.Model).Distinct().OrderBy(m => m).ToListAsync(),
                Statuses = await _context.RadioDevices.AsNoTracking()
                    .Where(d => d.Status != null && d.Status != "")
                    .Select(d => d.Status).Distinct().OrderBy(s => s).ToListAsync(),
                Kinds = await _context.RadioDevices.AsNoTracking()
                    .Where(d => d.Kind != null && d.Kind != "")
                    .Select(d => d.Kind).Distinct().OrderBy(k => k).ToListAsync(),
                Roles = new List<string> { "Transmitter", "Receiver", "Unknown" },
                Lifecycles = Lifecycles.ToList(),
                // القائمةُ تُقرأُ من المحرّكِ لا من الشاشة: مقياسٌ أو عمودٌ تتخيّلُهُ الشاشةُ
                // يفتحُ قاعدةً لا تقيسُ شيئاً، أو مصفوفةً بأعمدةَ لا تملأُها علبةٌ قطّ.
                Metrics = RadioAlertService.KnownMetrics.ToList(),
                Features = FirmwareCapabilityService.Features.ToList()
            };
        }

        // =========================================================
        // داخلي
        // =========================================================

        /// <summary>
        /// القوالبُ تُحمَّل دفعةً واحدةً بسؤالٍ واحد: الخيوطُ المتوازية لا تلمس DbContext،
        /// فلو تُرك التحميلُ للكاتب لانفجرت الجولةُ في منتصفها.
        /// </summary>
        private async Task AttachTemplates(List<RadioDevice> devices, CancellationToken ct)
        {
            var templateIds = devices.Where(d => d.TemplateId != null).Select(d => d.TemplateId.Value).Distinct().ToList();
            if (templateIds.Count == 0) return;

            var templates = await _context.RadioCommandTemplates.AsNoTracking()
                .Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
            foreach (var d in devices)
                if (d.TemplateId != null && templates.TryGetValue(d.TemplateId.Value, out var tpl))
                    d.Template = tpl;
        }

        /// <summary>
        /// قاطعُ الدائرة حول كل وصلة: علبةٌ لا تُجاب تُستثنى لحظةً بدل أن تُطرق أبوابها
        /// في كل طلبٍ من كل مستخدم. الاستثناءُ عطلُ وصولٍ لا كلمة مرورٍ خاطئة، وإلا
        /// صار خطأٌ في بطاقةٍ واحدٍ سبباً لإقفال البرج.
        /// </summary>
        private async Task<T> WithLinkGuards<T>(RadioDevice device, Func<RadioDevice, Task<T>> op, CancellationToken ct)
        {
            var host = device.ManagementIp;

            // «EnsureClosed» داخل المحاولة لا قبلها: قاطعٌ مفتوحٌ تركٌ للباب بلا
            // طَرْق، والبطاقةُ معه عاجزةٌ لا مرفوضة. خارجَ المحاولة كان يستثني
            // الصامتَ من الوسم، فتبقى البطاقة «Online» من آخر نجاحٍ وتُطمئن
            // من لا يجب أن يطمئن.
            try
            {
                if (NeedsConfiguration(device)) throw new NeedsConfigurationException();
                _breaker.EnsureClosed(host, device.Port);

                var result = await op(device);
                _breaker.RecordSuccess(host, device.Port);
                return result;
            }
            catch (RadioLinkException ex)
            {
                _breaker.RecordFailure(host, device.Port);
                device.Status = "Unreachable";
                device.LastError = Cut(ex.Message, 300);
                throw;
            }
            catch (Exception ex)
            {
                device.Status = StatusOf(ex);
                device.LastError = Cut(ex.Message, 300);
                throw;
            }
        }

        private IRadioDriver DriverFor(RadioDevice d)
        {
            // البطاقةُ التي تحمل قالباً صراحةً تُكلَّم بالقالب: من ضبطَ مساراتٍ بيده
            // لا يريد مشغّلاً مكتوباً يخمّن مكانها.
            if (d.TemplateId != null)
                return _drivers.FirstOrDefault(x => x is RadioTemplateDriver) ?? _drivers.Last();

            return _drivers.First(x => x.Handles(d.Vendor));
        }

        private RadioTarget Target(RadioDevice d) => new RadioTarget
        {
            Id = d.Id,
            Name = d.Name,
            Vendor = d.Vendor,
            Host = d.ManagementIp,
            Port = d.Port,
            UseTls = d.UseTls,
            Username = d.Username,
            Password = d.Password,
            RadioName = d.RadioName,
            Model = d.Model,
            Role = d.Role,
            Template = d.Template
        };

        /// <summary>
        /// تنسخُ صورةَ الجهاز على البطاقة وتؤرّخها. البطاقةُ «آخرُ ما قُرئ» لا سجلٌّ:
        /// ما لا يُجاب عنه يُترك فارغاً ليُقرأ جهلاً لا صفر، والتاريخُ هو الفارقُ بين
        /// رقمٍ حيٍّ ورقمٍ بقيَ من جولةٍ ساقطة. داخليٌّ ليُختبر عقدُ القياس ببطاقةٍ
        /// مبنيةٍ في الاختبار، لا بعلبةٍ على الهواء.
        /// </summary>
        internal static void Snapshot(RadioDevice d, RadioSettings s, DateTime now)
        {
            d.Status = "Online";
            d.LastSeenAt = now;
            d.LastError = null;
            d.ConfigReadAt = now;

            d.RadioEnabled = s.RadioEnabled;
            d.FrequencyMHz = s.FrequencyMHz;
            d.ChannelWidthMHz = s.ChannelWidthMHz;
            d.TxPowerDbm = s.TxPowerDbm;
            d.Ssid = s.Ssid;
            d.Mode = s.Mode;
            d.Polarity = s.Polarity;
            d.GuardInterval = s.GuardInterval;
            d.Model = string.IsNullOrWhiteSpace(s.Model) ? d.Model : s.Model;
            d.MacAddress = string.IsNullOrWhiteSpace(s.MacAddress) ? d.MacAddress : s.MacAddress;
            d.SerialNumber = string.IsNullOrWhiteSpace(s.SerialNumber) ? d.SerialNumber : s.SerialNumber;
            d.SignalDbm = s.SignalDbm;
            d.TxMbps = s.TxRateMbps;
            d.RxMbps = s.RxRateMbps;
            d.ConnectedClients = s.ConnectedClients;

            // نسخةُ البرنامج تُؤرَّخُ عند كلِ قراءةٍ تُجيبُ عنها، وتُبقى القيمةُ القديمةُ حين
            // لا تُجيب: «5.6.4» بقيةٌ من شهرٍ يجب أن تُقرأ بقيةً لا حقيقةً حيّة. والتحوّلُ
            // يُوسَمُ لحظتَه لأن سجلَّ التحوّلات يحتاج الطرفين، والذاكرةُ لا تحتفظ بهما.
            if (!string.IsNullOrWhiteSpace(s.Firmware))
            {
                var seen = s.Firmware.Trim();
                if (!string.IsNullOrWhiteSpace(d.Firmware)
                    && !string.Equals(d.Firmware, seen, StringComparison.Ordinal))
                    d.FirmwareChangedAt = now;
                d.Firmware = seen;
                d.FirmwareSeenAt = now;
            }

            d.NoiseDbm = s.NoiseDbm;
            d.SnrDb = s.SnrDb;
            d.UptimeSeconds = s.UptimeSeconds;
            d.CpuLoadPercent = s.CpuLoadPercent;
            d.MemoryUsedPercent = s.MemoryUsedPercent;
            d.TrafficInBytes = s.TrafficInBytes;
            d.TrafficOutBytes = s.TrafficOutBytes;

            // وسمُ القياسِ لا وسمُ الإعداد: مشغّلٌ يقرأ بطاقةً من زرّ «قراءة» يستحق أن
            // يرى أن الضجيجَ والمهلةَ جاءا مع هذه القراءة أم أن الجهازَ لا يجيب عنهما.
            if (s.NoiseDbm != null || s.SnrDb != null || s.UptimeSeconds != null
                || s.CpuLoadPercent != null || s.MemoryUsedPercent != null
                || s.TrafficInBytes != null || s.TrafficOutBytes != null)
                d.TelemetryReadAt = now;

            // صورةُ هذه القراءةِ لا صورةُ القراءةِ التي قبلها: تُفرَّغُ ثم تُملأ، فيبقى الجوابُ
            // الخامُ منسوباً إلى العلبةِ الآنَ وحده، فلا يُخلَطُ بما في الأعمدةِ من إرثِ الأسئلة.
            d.Observed.Clear();
            if (s.Extra != null)
            {
                foreach (var kv in s.Extra)
                    if (!string.IsNullOrWhiteSpace(kv.Value)) d.Observed[kv.Key] = kv.Value.Trim();
            }

            // وما لهُ عمودٌ في الجردِ يُحفَظُ حين أجابَت العلبةُ، وتُترَكُ القديمَةُ حين سكَتَت:
            // لهجةٌ قُرِئتْ شهراً لا تُمحى لأنَّ علبةً لم تُجبْ عنها في هذه الجولة، كحالِ
            // النسخةِ تماماً — البطاقةُ تُخبِرُ بما عُلِم، لا بما نَسيَ آخرُ سؤال.
            var dialect = Answer(s, "dialect", 16);
            if (dialect != null) d.Dialect = dialect;
            var country = Answer(s, "country", 16);
            if (country != null) d.ReportedCountry = country;
            var band = Answer(s, "band", 24);
            if (band != null) d.ReportedBand = band;

            // عاملةٌ أم مُفعَّلة: تُحفَظُ دلالةُ النصِّ لا نصُّه، لأنَّ ما يقرؤهُ المشغّلُ
            // حالةٌ تُقارَنُ بالنيةِ لا حرفٌ من العلبة. جوابٌ ليس نعم ولا لا كسكوتٍ تام.
            if (Flag(s, "running") is { } running) d.RadioRunning = running;
        }

        /// <summary>
        /// جوابُ العلبةِ عن مفتاحٍ، مقطوعاً عند سعةِ العمود: العلبةُ طرفٌ خارجيٌّ يجيبُ بما
        /// شاء، وسطرٌ أطولُ من عمودِهِ يُبطِلُ حفظَ البطاقةِ كلِّها لا خانةً واحدة.
        /// </summary>
        private static string Answer(RadioSettings s, string key, int max)
        {
            if (s?.Extra == null || !s.Extra.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
                return null;
            var v = raw.Trim();
            return v.Length <= max ? v : v.Substring(0, max);
        }

        /// <summary>
        /// جوابٌ نعم/لا من العلبة، أو لا جواب. «true» و«1» و«yes» أوجهٌ مختلفةٌ لنفسِ
        /// الحالةِ بين المشغّلات، وما ليس أحداً منها لا يُجعَلُ «راقدة»: صمتٌ يُترَكُ.
        /// </summary>
        private static bool? Flag(RadioSettings s, string key)
        {
            var v = Answer(s, key, 16);
            if (v == null) return null;
            if (bool.TryParse(v, out var b)) return b;
            if (v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v == "1") return true;
            if (v.Equals("no", StringComparison.OrdinalIgnoreCase) || v == "0") return false;
            return null;
        }

        /// <summary>
        /// حالةُ السطر حين تفشل القراءة: الرفضُ غير العجز، والفرقُ يهمّ المشغّل.
        /// نوعُ الاستثناء هو الحكمُ لا نصّه — «رفض» كلمةٌ قد تظهر في رسالةٍ عطلُها شبكة.
        /// </summary>
        internal const string ConfigurationMessage = "يلزم إعداد عنوان الإدارة واسم المستخدم وكلمة المرور قبل قراءة الراديو";

        internal static bool NeedsConfiguration(RadioDevice device)
            => string.IsNullOrWhiteSpace(device.ManagementIp) || string.IsNullOrWhiteSpace(device.Username)
                || string.IsNullOrEmpty(device.Password) || device.Port is <= 0 or >= 65536;

        private sealed class NeedsConfigurationException : Exception
        {
            public NeedsConfigurationException() : base(ConfigurationMessage) { }
        }

        private static string StatusOf(Exception ex)
            => ex is NeedsConfigurationException ? "NeedsConfig" : ex is RadioAuthException || (ex?.Message ?? "").Contains("رفض", StringComparison.Ordinal)
                ? "Rejected" : "Unreachable";

        private async Task Validate(RadioDevice input, int? currentId)
        {
            if (string.IsNullOrWhiteSpace(input.Name))
                throw new Exception("اسم الجهاز مطلوب — يُنطق في الميدان، فلا بطاقةَ بلا اسم");

            var host = Trim(input.ManagementIp);
            var discovered = currentId != null && await _context.DiscoveryOwnerships
                .AnyAsync(o => o.Kind == DiscoveryInventory.RadioKind && o.TargetId == currentId);
            if (host == null && !discovered)
                throw new Exception("عنوان الإدارة مطلوب (IP الراديو)");

            var bad = host == null ? null : RadioAddressGuard.Validate(host, AllowLoopbackTargets);
            if (bad != null) throw new Exception(bad);

            // جلسةٌ بلا توقيعٍ ولا تشفير تعني أن سرَّ البرج يسير على السلك واضحاً.
            // على شبكة إدارةٍ داخلية هذا هو الواقع، فللمشغّل مفتاحٌ يسمح به؛ وإلا
            // فالبطاقة تُرفض قبل أن تُفتح لها وصلة، لا بعد أن ينجح الدخول.
            if (host != null && !input.UseTls && !AllowInsecureHttp)
                throw new Exception($"الدخول إلى {host} بلا TLS مرفوض (Radio:AllowInsecureHttp=false): "
                    + "فعّل HTTPS في الجهاز أو اسمح بالجلسات غير المشفّرة صراحةً");

            if (!string.IsNullOrWhiteSpace(input.SerialNumber)
                && await _context.RadioDevices.AnyAsync(d => d.SerialNumber == input.SerialNumber && d.Id != (currentId ?? 0)))
                throw new Exception("الرقم التسلسلي مسجَّلٌ على بطاقةٍ أخرى — العلبةُ واحدةٌ لا اثنتان");

            if (input.Port is <= 0 or >= 65536)
                throw new Exception("منفذٌ غير صالح (1–65535)");

            // المنفذُ والتشفيرُ وجهٌ واحدٌ لا خيارانِ مستقلّانِ: httpsٌ على 80 وhttpٌ على
            // 443 يُخرجانِ «تعذّرَ الوصول» على جهازٍ حيٍّ يُجابُ على السؤالِ لو كانَ
            // مكتوباً صحيحاً. القياسُ على هذه الشبكةِ (2026-12-09): ثمانِ علَبٍ تخدمُ
            // صفحةً عاديّةً على 80 ولا تعرفُ TLS، وبطاقةٌ واحدةٌ على الأقلِّ مكتوبةٌ
            // https://…:80 — فالتعارضُ يُرفَضُ عندَ الحفظِ لا بعدَ أن يُقرأَ فشلاً.
            if (input.UseTls && input.Port == 80)
                throw new Exception("تعارضُ منفذٍ وتشفيرٍ: المنفذُ 80 يقدّم صفحةً بلا TLS — أطفئ TLS أو اجعلِ المنفذَ 443");
            if (!input.UseTls && input.Port == 443)
                throw new Exception("تعارضُ منفذٍ وتشفيرٍ: المنفذُ 443 يعملُ بـ TLS عادةً — فعّل TLS أو اجعلِ المنفذَ 80");

            if (input.ClientId != null && !await _context.Clients.AnyAsync(c => c.Id == input.ClientId))
                throw new Exception("المشترك المحدد غير موجود");

            if (input.TowerSiteId != null && !await _context.TowerSites.AnyAsync(t => t.Id == input.TowerSiteId))
                throw new Exception("البرج المحدد غير موجود");

            if (input.TemplateId != null && !await _context.RadioCommandTemplates.AnyAsync(t => t.Id == input.TemplateId))
                throw new Exception("القالب المحدد غير موجود");

            if (!string.IsNullOrWhiteSpace(input.Lifecycle) && NormalizeLifecycleOrNull(input.Lifecycle) == null)
                throw new Exception("نمط الحياة غير معروف — استخدم Approved أو Pending أو Rejected");

            if (input.ParentDeviceId != null)
            {
                if (RoleOr(input.Role) != "Receiver")
                    throw new Exception("لا يُربط بمرسلٍ إلا جهازٌ دورُه مستقبِل");
                if (currentId != null && input.ParentDeviceId == currentId)
                    throw new Exception("لا يرتبط الجهاز بنفسه");

                var parent = await _context.RadioDevices.AsNoTracking()
                    .Where(d => d.Id == input.ParentDeviceId)
                    .Select(d => new { d.Id, d.Role, d.ParentDeviceId })
                    .FirstOrDefaultAsync();
                if (parent == null)
                    throw new Exception("الجهاز المرسِل المحدد غير موجود");
                if (RoleOr(parent.Role) != "Transmitter")
                    throw new Exception("الجهاز المرتبط يجب أن يكون مرسِلاً");

                var walkId = parent.ParentDeviceId;
                var guard = 0;
                while (walkId != null && guard++ < 64)
                {
                    if (currentId != null && walkId == currentId)
                        throw new Exception("دورة في علاقة الأجهزة — لا يُربط الجهاز بسلسلةٍ تعود إليه");
                    walkId = await _context.RadioDevices.AsNoTracking()
                        .Where(d => d.Id == walkId)
                        .Select(d => d.ParentDeviceId)
                        .FirstOrDefaultAsync();
                }
            }

            var vendor = VendorOr(input.Vendor);
            if (!KnownVendors.Contains(vendor, StringComparer.OrdinalIgnoreCase) && input.TemplateId == null)
                throw new Exception($"ماركة غير معروفة: {vendor} — اختر واحدة من القائمة أو اربط البطاقة بقالب أوامر");
        }

        /// <summary>
        /// حدودُ ما يُرسَل إلى الهواء. رقمٌ مكتوبٌ بيدٍ مرتجفة — 47 instead of 5747 —
        /// يعني راديوً على خارج النطاق أو قدرةٌ تحرق المكبر: نرفض قبل أن نقول «تم».
        /// </summary>
        private static void ValidateSettings(RadioSettings d)
        {
            if (d == null) throw new Exception("لا إعدادات مطلوبة");

            if (d.FrequencyMHz is < 100 or > 70000)
                throw new Exception("التردد يجب أن يكون بالميغاهيرتز بين 100 و70000 (مثال 5745)");

            if (d.ChannelWidthMHz is <= 0 or > 1000)
                throw new Exception("عرض القناة يجب أن يكون بالميغاهيرتز بين 1 و1000 (مثال 20 أو 40 أو 80)");

            if (d.TxPowerDbm is < -30 or > 50)
                throw new Exception("قدرة الإرسال يجب أن تكون بين ‎-30‎ و50 ديسيبل-ميليواط");

            if ((d.Ssid ?? "").Length > 96)
                throw new Exception("اسم الشبكة طويل جداً (٩٦ حرفاً كحدٍّ أقصى)");

            foreach (var (value, label, max) in new[]
                     {
                         (d.Mode, "الوضع", 32), (d.Polarity, "الاستقطاب", 16), (d.GuardInterval, "فاصل الحماية", 16)
                     })
                if ((value ?? "").Length > max)
                    throw new Exception($"{label} طويل جداً ({max} حرفاً كحدٍّ أقصى)");
        }

        private static void RequireConfirm(bool confirm)
        {
            if (!confirm)
                throw new Exception("هذه الكتابة تصل إلى الهواء: أعد الإرسال مع تأكيدٍ صريح (confirm=true) بعد مراجعة الفرق");
        }

        private static string PreviewWarning(RadioDevice device, RadioSettings desired)
        {
            if (desired?.RadioEnabled == false)
                return "فصلُ الراديو يقطع الخدمة عن كل مشتركٍ خلف هذه العلبة حتى يُعاد الوصل.";

            if (desired?.TxPowerDbm != null && desired.TxPowerDbm > 30)
                return "قدرة إرسالٍ أعلى من 30 dBm: راجع الهوائي والمكبر قبل التنفيذ.";

            if (desired?.FrequencyMHz != null && string.Equals(device.Role, "Receiver", StringComparison.OrdinalIgnoreCase))
                return "تعديل تردد المستقبِل وحده قد يقصم الوصلة إن لم يُعدّل المرسلُ مثلَه.";

            return null;
        }

        /// <summary>
        /// الفرقُ المعروض. حقلٌ طلبَه المشغّل ولم يقرأه الجهازُ يظهر «مجهول» لا «فارغ»:
        /// الكتابةُ على عمياء يجب أن تُرى قبل أن تُنفَّذ، لا بعدها.
        /// </summary>
        private static List<RadioDiffRow> Diff(RadioSettings current, RadioSettings desired)
        {
            var rows = new List<RadioDiffRow>();

            void Add(string field, string label, object old, object neu, bool wanted, bool unknown)
                => rows.Add(new RadioDiffRow
                {
                    Field = field,
                    Label = label,
                    Current = Display(old),
                    Desired = wanted ? Display(neu) : "لا يتغيّر",
                    Changed = wanted && !Same(old, neu),
                    Unknown = wanted && unknown
                });

            Add("radioEnabled", "الراديو", OnOff(current?.RadioEnabled), OnOff(desired?.RadioEnabled),
                desired?.RadioEnabled != null, current?.RadioEnabled == null);
            Add("frequencyMHz", "التردد (MHz)", current?.FrequencyMHz, desired?.FrequencyMHz,
                desired?.FrequencyMHz != null, current?.FrequencyMHz == null);
            Add("channelWidthMHz", "عرض القناة (MHz)", current?.ChannelWidthMHz, desired?.ChannelWidthMHz,
                desired?.ChannelWidthMHz != null, current?.ChannelWidthMHz == null);
            Add("txPowerDbm", "القدرة (dBm)", current?.TxPowerDbm, desired?.TxPowerDbm,
                desired?.TxPowerDbm != null, current?.TxPowerDbm == null);
            Add("ssid", "اسم الشبكة", current?.Ssid, desired?.Ssid,
                !string.IsNullOrWhiteSpace(desired?.Ssid), string.IsNullOrWhiteSpace(current?.Ssid));
            Add("mode", "الوضع", current?.Mode, desired?.Mode,
                !string.IsNullOrWhiteSpace(desired?.Mode), string.IsNullOrWhiteSpace(current?.Mode));
            Add("polarity", "الاستقطاب", current?.Polarity, desired?.Polarity,
                !string.IsNullOrWhiteSpace(desired?.Polarity), string.IsNullOrWhiteSpace(current?.Polarity));
            Add("guardInterval", "فاصل الحماية", current?.GuardInterval, desired?.GuardInterval,
                !string.IsNullOrWhiteSpace(desired?.GuardInterval), string.IsNullOrWhiteSpace(current?.GuardInterval));

            return rows;
        }

        private static bool Same(object a, object b)
        {
            if (a is bool || b is bool)
                return string.Equals(OnOff(a), OnOff(b), StringComparison.Ordinal);
            if (a is null || b is null) return a == null && b == null;
            if (a is string || b is string)
                return string.Equals($"{a}".Trim(), $"{b}".Trim(), StringComparison.OrdinalIgnoreCase);
            return string.Equals($"{a}", $"{b}", StringComparison.Ordinal);
        }

        private static string OnOff(object v)
            => v == null ? "مجهول" : Convert.ToBoolean(v) ? "موصول" : "مفصول";

        private static string Display(object v)
            => v == null ? "—" : v is bool b ? (b ? "نعم" : "لا") : $"{v}";

        private static string Trim(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        private static string VendorOr(string v)
        {
            var t = Trim(v);
            if (t == null) return "Generic";
            var match = KnownVendors.FirstOrDefault(k => string.Equals(k, t, StringComparison.OrdinalIgnoreCase));
            return match ?? t;
        }

        private static string RoleOr(string r)
        {
            var t = Trim(r);
            if (string.Equals(t, "Receiver", StringComparison.OrdinalIgnoreCase)) return "Receiver";
            if (string.Equals(t, "Transmitter", StringComparison.OrdinalIgnoreCase)) return "Transmitter";
            return "Unknown";
        }

        private static string NormalizeLifecycleOrNull(string value)
        {
            var t = Trim(value);
            if (t == null) return null;
            return Lifecycles.FirstOrDefault(l => string.Equals(l, t, StringComparison.OrdinalIgnoreCase));
        }

        private static int PortOr(int? port, bool useTls)
            => port is > 0 and < 65536 ? port.Value : useTls ? 443 : 80;

        private static string NormalizeMac(string mac)
        {
            var m = Trim(mac);
            return m == null ? null : m.ToUpperInvariant().Replace(":", "-");
        }

        private static string Cut(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return value.Length <= max ? value : value.Substring(0, max - 1) + "…";
        }
    }
}
