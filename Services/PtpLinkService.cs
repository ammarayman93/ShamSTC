using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// جرد وصلات PTP بين الأبراج. القراءات لا تُرجع أسراراً إطلاقاً — تُرجع علماً فقط
    /// (hasPassword) حتى يعرف المشغّل أن الحقل معبّأ دون أن يخرج النص من السيرفر.
    /// </summary>
    public class PtpLinkService
    {
        private static readonly string[] LinkRoles = { "Backbone", "Distribution", "LastMile", "Unknown" };
        private static readonly string[] Statuses = { "Online", "Offline", "Degraded", "Unknown" };

        private readonly AppDbContext _context;
        private readonly AuditService _audit;

        public PtpLinkService(AppDbContext context, AuditService audit)
        {
            _context = context;
            _audit = audit;
        }

        public async Task<List<PtpLink>> GetLinks(int? towerId = null, string status = null, string search = null)
        {
            var q = _context.PtpLinks
                .Include(l => l.FromTowerSite)
                .Include(l => l.ToTowerSite)
                .Include(l => l.FromDevice).ThenInclude(d => d.TowerSite)
                .Include(l => l.ToDevice).ThenInclude(d => d.TowerSite)
                .AsQueryable();

            if (towerId != null)
                q = q.Where(l => l.FromTowerSiteId == towerId || l.ToTowerSiteId == towerId
                    || (l.FromDevice != null && l.FromDevice.TowerSiteId == towerId)
                    || (l.ToDevice != null && l.ToDevice.TowerSiteId == towerId));
            if (!string.IsNullOrWhiteSpace(status) && Statuses.Contains(status))
                q = q.Where(l => l.Status == status);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(l => l.Name.Contains(s)
                    || (l.FromIp != null && l.FromIp.Contains(s))
                    || (l.ToIp != null && l.ToIp.Contains(s))
                    || (l.FromSerial != null && l.FromSerial.Contains(s))
                    || (l.ToSerial != null && l.ToSerial.Contains(s))
                    || (l.FromTowerSite != null && l.FromTowerSite.Name.Contains(s))
                    || (l.ToTowerSite != null && l.ToTowerSite.Name.Contains(s))
                    || (l.FromDevice != null && (l.FromDevice.Name.Contains(s) || l.FromDevice.ManagementIp.Contains(s)))
                    || (l.ToDevice != null && (l.ToDevice.Name.Contains(s) || l.ToDevice.ManagementIp.Contains(s))));
            }

            return await q.OrderBy(l => l.Name).ToListAsync();
        }

        public async Task<PtpLink> GetLink(int id)
        {
            return await _context.PtpLinks
                .Include(l => l.FromTowerSite)
                .Include(l => l.ToTowerSite)
                .Include(l => l.FromDevice).ThenInclude(d => d.TowerSite)
                .Include(l => l.ToDevice).ThenInclude(d => d.TowerSite)
                .FirstOrDefaultAsync(l => l.Id == id);
        }

        public async Task<PtpLink> CreateLink(PtpLinkInput input)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            Validate(input);
            await EnsureTowers(input);
            await EnsureDevices(input);

            var link = new PtpLink { CreatedAt = DateTime.Now, Status = "Unknown" };
            Apply(link, input);

            _context.PtpLinks.Add(link);
            await _context.SaveChangesAsync();
            await _audit.Log("CreatePtpLink", "PtpLink", link.Id, $"{link.Name} ({link.LinkRole})");
            return link;
        }

        public async Task<PtpLink> UpdateLink(int id, PtpLinkInput input)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            var link = await _context.PtpLinks.FirstOrDefaultAsync(l => l.Id == id);
            if (link == null) return null;

            var discovered = await _context.DiscoveryOwnerships.AnyAsync(o => o.Kind == DiscoveryInventory.PtpKind && o.TargetId == id);
            Validate(input, discovered);
            await EnsureTowers(input);
            await EnsureDevices(input);

            await MarkOwnership(link);
            Apply(link, input);
            await MarkOwnership(link);
            link.UpdatedAt = DateTime.Now;

            await _context.SaveChangesAsync();
            await _audit.Log("UpdatePtpLink", "PtpLink", link.Id, link.Name);
            return link;
        }

        public async Task<bool> DeleteLink(int id)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            var link = await _context.PtpLinks.FindAsync(id);
            if (link == null) return false;

            await MarkOwnership(link, deleted: true);
            _context.PtpLinks.Remove(link);
            await _context.SaveChangesAsync();
            await _audit.Log("DeletePtpLink", "PtpLink", id, link.Name);
            return true;
        }

        private async Task MarkOwnership(PtpLink link, bool deleted = false)
        {
            await DiscoveryInventory.MarkAsync(_context, DiscoveryInventory.PtpKind, link.Id,
                link.FromTowerSiteId, link.FromMac, link.FromIp, deleted);
            await DiscoveryInventory.MarkAsync(_context, DiscoveryInventory.PtpKind, link.Id,
                link.ToTowerSiteId, link.ToMac, link.ToIp, deleted, targetIsTo: true);
        }

        /// <summary>
        /// بطاقاتُ الراديو التي تصلح أطرافاً لوصلة PTP — قراءةٌ لا كتابةٌ: تظهر البطاقةُ هنا
        /// بلا إدخالٍ يدوي، والاقترانُ يبقى قرارَ مشغّل لأنَّ الطرفَ الثاني تخمينٌ لا قياس.
        /// </summary>
        public async Task<List<PtpCandidate>> DiscoverAsync(int? towerId = null, string search = null,
            bool onlyUnlinked = false)
        {
            var now = DateTime.Now;
            var devices = await _context.RadioDevices.AsNoTracking()
                .Include(d => d.TowerSite)
                .Include(d => d.ParentDevice)
                .ToListAsync();

            var links = await _context.PtpLinks.AsNoTracking()
                .Select(l => new { l.Id, l.Name, l.Status, l.FromDeviceId, l.ToDeviceId,
                                  FromName = l.FromDevice != null ? l.FromDevice.Name : l.FromEndpoint,
                                  ToName = l.ToDevice != null ? l.ToDevice.Name : l.ToEndpoint })
                .ToListAsync();

            var nameOf = devices.ToDictionary(d => d.Id, d => d.Name);
            var towerOf = devices.ToDictionary(d => d.Id, d => d.TowerSite?.Name);

            var rows = new List<PtpCandidate>();
            foreach (var d in devices)
            {
                var declared = string.Equals(d.Kind, "PtP", StringComparison.OrdinalIgnoreCase);
                var read = IsPtpMode(d.Mode);
                if (!declared && !read) continue;

                var mine = links.Where(l => l.FromDeviceId == d.Id || l.ToDeviceId == d.Id).ToList();
                var row = new PtpCandidate
                {
                    DeviceId = d.Id,
                    Name = d.Name,
                    Model = d.Model,
                    Vendor = d.Vendor,
                    Kind = d.Kind,
                    Mode = d.Mode,
                    Role = d.Role,
                    ManagementIp = d.ManagementIp,
                    TowerSiteId = d.TowerSiteId,
                    TowerName = d.TowerSite?.Name,
                    Status = d.Status,
                    SignalDbm = d.SignalDbm,
                    TxMbps = d.TxMbps,
                    RxMbps = d.RxMbps,
                    LastSeenAt = d.LastSeenAt,
                    TelemetryReadAt = d.TelemetryReadAt,
                    ConfigReadAt = d.ConfigReadAt,
                    PtpDeclared = declared,
                    PtpRead = read,
                    Reason = Reason(declared, read, d.Mode),
                    ParentDeviceId = d.ParentDeviceId,
                    ParentDeviceName = d.ParentDevice?.Name ?? IdOr(d.ParentDeviceId, nameOf),
                    ParentTowerName = TowerOfParent(d.ParentDeviceId, devices, towerOf),
                    Links = mine.Select(l => new PtpCandidateLink
                    {
                        LinkId = l.Id,
                        LinkName = l.Name,
                        Status = l.Status,
                        Side = l.FromDeviceId == d.Id ? "From" : "To",
                        PeerName = l.FromDeviceId == d.Id ? l.ToName : l.FromName
                    }).ToList(),
                    IsLinked = mine.Count > 0
                };
                row.LastReadAt = row.TelemetryReadAt ?? row.LastSeenAt ?? row.ConfigReadAt;
                row.IsStale = row.LastReadAt == null || row.LastReadAt < now.AddMinutes(-StaleMinutes);

                if (onlyUnlinked && row.IsLinked) continue;
                if (towerId != null && row.TowerSiteId != towerId) continue;
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var s = search.Trim();
                    if (!Matches(row, s)) continue;
                }
                rows.Add(row);
            }

            return rows.OrderBy(r => r.TowerName).ThenBy(r => r.Name).ToList();
        }

        private static bool Matches(PtpCandidate r, string s) =>
            Contains(r.Name, s) || Contains(r.ManagementIp, s) || Contains(r.Model, s) || Contains(r.TowerName, s);

        private static bool Contains(string haystack, string needle) =>
            haystack != null && haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

        private static string IdOr(int? id, Dictionary<int, string> names) =>
            id != null && names.TryGetValue(id.Value, out var n) ? n : null;

        private static string TowerOfParent(int? parentId, List<RadioDevice> devices, Dictionary<int, string> towerOf)
        {
            if (parentId == null) return null;
            var p = devices.FirstOrDefault(d => d.Id == parentId);
            return p?.TowerSite?.Name ?? (towerOf.TryGetValue(parentId.Value, out var t) ? t : null);
        }

        /// <summary>
        /// حالةُ الوضع كما تجيبُ العلبةُ لا كما نسمّيها: airOS تردُّ «ap-ptp» و«sta-ptp» و«ap-ptmp».
        /// والأخيرةُ نقطةٌ تخدمُ عدةَ مستقبلينَ لا وصلةُ نقطةٍ لنقطةٍ، والفرقُ حرفٌ يضيعُ
        /// لو قورنتِ السلاسلُ بالمساواةِ، فيُستثنى بالبحثِ لا بالمطابقةِ.
        /// </summary>
        internal static bool IsPtpMode(string mode)
        {
            if (string.IsNullOrWhiteSpace(mode)) return false;
            var m = mode.Trim().ToUpperInvariant();
            return m.Contains("PTP") && !m.Contains("PTMP");
        }

        private static string Reason(bool declared, bool read, string mode)
        {
            if (declared && read) return "الجردُ يقولُ PtP والعلبةُ تجيبُ " + mode;
            if (read) return "العلبةُ تجيبُ " + mode;
            return "البطاقةُ مصنَّفةٌ PtP في الجردِ";
        }

        internal const int StaleMinutes = 15;

        private static void Apply(PtpLink link, PtpLinkInput input)
        {
            link.Name = input.Name.Trim();
            link.FromTowerSiteId = input.FromTowerSiteId;
            link.ToTowerSiteId = input.ToTowerSiteId;
            link.FromDeviceId = input.FromDeviceId;
            link.ToDeviceId = input.ToDeviceId;
            link.FromEndpoint = Trim(input.FromEndpoint);
            link.ToEndpoint = Trim(input.ToEndpoint);
            link.IsExternalTower = input.IsExternalTower;

            link.FromModel = Trim(input.FromModel);
            link.FromIp = Trim(input.FromIp);
            link.FromMac = NormalizeMac(input.FromMac);
            link.FromSerial = Trim(input.FromSerial);
            link.FromPort = Trim(input.FromPort);
            link.FromUsername = Trim(input.FromUsername);
            if (input.FromPassword != null) link.FromPassword = input.FromPassword == "" ? null : input.FromPassword;
            if (input.FromUnlockKey != null) link.FromUnlockKey = input.FromUnlockKey == "" ? null : input.FromUnlockKey;

            link.ToModel = Trim(input.ToModel);
            link.ToIp = Trim(input.ToIp);
            link.ToMac = NormalizeMac(input.ToMac);
            link.ToSerial = Trim(input.ToSerial);
            link.ToPort = Trim(input.ToPort);
            link.ToUsername = Trim(input.ToUsername);
            if (input.ToPassword != null) link.ToPassword = input.ToPassword == "" ? null : input.ToPassword;
            if (input.ToUnlockKey != null) link.ToUnlockKey = input.ToUnlockKey == "" ? null : input.ToUnlockKey;

            link.Band = Trim(input.Band);
            link.Frequency = Trim(input.Frequency);
            link.ChannelWidth = Trim(input.ChannelWidth);
            link.Modulation = Trim(input.Modulation);
            link.DistanceKm = input.DistanceKm;
            link.CapacityMbps = input.CapacityMbps;
            link.LinkRole = string.IsNullOrWhiteSpace(input.LinkRole) ? "Unknown" : input.LinkRole.Trim();
            link.IsBackup = input.IsBackup;
            if (!string.IsNullOrWhiteSpace(input.Status) && Statuses.Contains(input.Status))
                link.Status = input.Status;
            link.Notes = input.Notes;
        }

        private void Validate(PtpLinkInput input, bool allowDraft = false)
        {
            if (input == null || string.IsNullOrWhiteSpace(input.Name))
                throw new Exception("اسم الوصلة مطلوب");
            if (!allowDraft && input.FromTowerSiteId == null && string.IsNullOrWhiteSpace(input.FromEndpoint)
                && input.FromDeviceId == null)
                throw new Exception("حدّد برجاً أو جهازاً مسجَّلاً أو اسم الطرف الأول");
            if (!allowDraft && input.ToTowerSiteId == null && string.IsNullOrWhiteSpace(input.ToEndpoint)
                && input.ToDeviceId == null)
                throw new Exception("حدّد برجاً أو جهازاً مسجَّلاً أو اسم الطرف الثاني");
            if (input.FromTowerSiteId != null && input.ToTowerSiteId != null
                && input.FromTowerSiteId == input.ToTowerSiteId)
                throw new Exception("الوصلة لا تربط البرج بنفسه");
            if (input.FromDeviceId != null && input.ToDeviceId != null
                && input.FromDeviceId == input.ToDeviceId)
                throw new Exception("طرفا الوصلة لا يكونان الجهاز نفسه");
            if (input.CapacityMbps != null && input.CapacityMbps <= 0)
                throw new Exception("السعة يجب أن تكون أكبر من صفر");
            if (input.DistanceKm != null && input.DistanceKm <= 0)
                throw new Exception("المسافة يجب أن تكون أكبر من صفر");
            if (!string.IsNullOrWhiteSpace(input.LinkRole) && !LinkRoles.Contains(input.LinkRole.Trim()))
                throw new Exception("نوع الربط غير معروف");
        }

        private async Task EnsureTowers(PtpLinkInput input)
        {
            if (input.FromTowerSiteId != null && !await _context.TowerSites.AnyAsync(t => t.Id == input.FromTowerSiteId))
                throw new Exception("البرج الأول غير موجود");
            if (input.ToTowerSiteId != null && !await _context.TowerSites.AnyAsync(t => t.Id == input.ToTowerSiteId))
                throw new Exception("البرج الثاني غير موجود");
        }

        private async Task EnsureDevices(PtpLinkInput input)
        {
            if (input.FromDeviceId != null && !await _context.RadioDevices.AnyAsync(d => d.Id == input.FromDeviceId))
                throw new Exception("جهاز الطرف الأول غير موجود");
            if (input.ToDeviceId != null && !await _context.RadioDevices.AnyAsync(d => d.Id == input.ToDeviceId))
                throw new Exception("جهاز الطرف الثاني غير موجود");
        }

        private static string Trim(string v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

        private static string NormalizeMac(string mac)
        {
            var v = Trim(mac);
            if (v == null) return null;
            var hex = new string(v.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
            // لا نُعيد تشكيل ما ليس MAC صحيحاً — نتركه كما كتبه المشغّل بدل إفساده
            if (hex.Length != 12) return v;
            return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
        }
    }

    /// <summary>
    /// مُدخَل الوصلة. null في حقول الأسرار = لا تغيير، "" = حذف السر المخزَّن.
    /// </summary>
    public class PtpLinkInput
    {
        public string Name { get; set; }
        public int? FromTowerSiteId { get; set; }
        public int? ToTowerSiteId { get; set; }
        public int? FromDeviceId { get; set; }
        public int? ToDeviceId { get; set; }
        public string FromEndpoint { get; set; }
        public string ToEndpoint { get; set; }
        public bool IsExternalTower { get; set; }

        public string FromModel { get; set; }
        public string FromIp { get; set; }
        public string FromMac { get; set; }
        public string FromSerial { get; set; }
        public string FromPort { get; set; }
        public string FromUsername { get; set; }
        public string FromPassword { get; set; }
        public string FromUnlockKey { get; set; }

        public string ToModel { get; set; }
        public string ToIp { get; set; }
        public string ToMac { get; set; }
        public string ToSerial { get; set; }
        public string ToPort { get; set; }
        public string ToUsername { get; set; }
        public string ToPassword { get; set; }
        public string ToUnlockKey { get; set; }

        public string Band { get; set; }
        public string Frequency { get; set; }
        public string ChannelWidth { get; set; }
        public string Modulation { get; set; }
        public double? DistanceKm { get; set; }
        public int? CapacityMbps { get; set; }
        public string LinkRole { get; set; }
        public bool IsBackup { get; set; }
        public string Status { get; set; }
        public string Notes { get; set; }
    }

    /// <summary>
    /// بطاقةُ راديو تُرشَّحُ طرفاً لوصلة PTP. لا سرَّ هنا: العنوانُ والقياساتُ فقط، لأنَّ
    /// المرشَّحَ يُعرضُ للقراءةِ قبلَ أن يقرّرَ أحدٌ.
    /// </summary>
    public class PtpCandidate
    {
        public int DeviceId { get; set; }
        public string Name { get; set; }
        public string Model { get; set; }
        public string Vendor { get; set; }
        public string Kind { get; set; }
        public string Mode { get; set; }
        public string Role { get; set; }
        public string ManagementIp { get; set; }
        public int? TowerSiteId { get; set; }
        public string TowerName { get; set; }
        public string Status { get; set; }

        /// <summary>نعم من الجرد (Kind=PtP) — البطاقةُ مصنَّفةٌ كذلك ولو لم تُقرأ العلبةُ بعدَ.</summary>
        public bool PtpDeclared { get; set; }

        /// <summary>نعم من العلبةِ نفسها (Mode يحمل PTP بلا PTMP) — قراءةٌ لا نيّةٌ.</summary>
        public bool PtpRead { get; set; }

        /// <summary>لماذا تُعرضُ البطاقةُ هنا، بجملةٍ يقرؤها المشغّلُ في العمودِ الأخيرِ.</summary>
        public string Reason { get; set; }

        public double? SignalDbm { get; set; }
        public double? TxMbps { get; set; }
        public double? RxMbps { get; set; }
        public DateTime? LastSeenAt { get; set; }
        public DateTime? TelemetryReadAt { get; set; }
        public DateTime? ConfigReadAt { get; set; }

        /// <summary>آخرُ قراءةٍ موثوقةٍ من الأقدمِ في الثلاثةِ — لا يُمزَّقُ التاريخُ على الشاشةِ.</summary>
        public DateTime? LastReadAt { get; set; }

        public bool IsStale { get; set; }

        public int? ParentDeviceId { get; set; }
        public string ParentDeviceName { get; set; }
        public string ParentTowerName { get; set; }

        /// <summary>الوصلاتُ المسجَّلةُ التي يقفُ هذا الجهازُ طرفاً فيها — ساقطةٌ إن لم تُربطْ بعدَ.</summary>
        public List<PtpCandidateLink> Links { get; set; } = new List<PtpCandidateLink>();

        public bool IsLinked { get; set; }
    }

    public class PtpCandidateLink
    {
        public int LinkId { get; set; }
        public string LinkName { get; set; }
        public string Status { get; set; }
        public string Side { get; set; }
        public string PeerName { get; set; }
    }
}
