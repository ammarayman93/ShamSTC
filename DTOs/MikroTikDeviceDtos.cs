using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using ISPSystem.Models;
using ISPSystem.Services;

namespace ISPSystem.DTOs
{
    /// <summary>
    /// استجابة سيرفر مايكروتيك بدون أي سر: كلمة المرور و RADIUS secret
    /// لا تخرجان من الـ API إطلاقاً، ويُكتفى بعلومي "مضبوط/غير مضبوط".
    /// </summary>
    public class MikroTikDeviceResponse
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Region { get; set; }
        public string IpAddress { get; set; }
        public string PublicIp { get; set; }
        public string VpnIp { get; set; }
        public string ConnectionType { get; set; }

        /// <summary>نمطُ الخدمةِ: PPPoE أو HotSpot — هو ما يحدّدُ أين تُقرأُ الجلساتُ ومن يصادقُ عليها.</summary>
        public string ServerMode { get; set; }
        public string Username { get; set; }
        public int ApiPort { get; set; }
        public bool IsEnabled { get; set; }
        public bool IsOnline { get; set; }
        public string Status { get; set; }
        public DateTime? LastCheckedAt { get; set; }
        public string LastError { get; set; }

        /// <summary>اسم الجهاز كما قرأه الفحص من /system/identity — دليلٌ على هوية ما خلف الـ IP.</summary>
        public string RouterIdentity { get; set; }
        public string RouterOsVersion { get; set; }
        public string Location { get; set; }
        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; }

        /// <summary>
        /// أسبابٌ تسمّى ما قرأهُ الفحصُ من الجهازِ — أو جملةُ «لم تُقرأ» نفسُها. تُحذفُ من
        /// الردِّ حينَ لا فحصَ بعدَ هذا التشغيلِ، فغيابُها ليسَ حكماً على الجاهزيةِ.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> RadiusWarnings { get; set; }

        /// <summary>
        /// ما أخرجتهُ هذه الرميةُ من إبراجٍ وقراءةِ تجهيزات. تُحذَفُ من الردِّ حين لا
        /// رميةَ: فراغُها «لم يُبرَجْ الآن» لا «السيرفرُ بلا برج».
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TowerAdoptionReport TowerAdoption { get; set; }

        public bool HasPassword { get; set; }
        public bool HasRadiusSecret { get; set; }

        /// <summary>
        /// كم عميلاً معلَّقٌ بهذه البطاقة. غائبٌ في الردودِ التي لم تجمَعِ الأعداد:
        /// الفراغُ في الصفحةِ يجبُ أن يبقى «لم نعدَّ» لا «لا أحدَ على هذا السيرفر».
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ClientsCount { get; set; }

        public static MikroTikDeviceResponse From(MikroTikDevice d, int? clientsCount = null)
            => new MikroTikDeviceResponse
        {
            Id = d.Id,
            Name = d.Name,
            Region = d.Region,
            IpAddress = d.IpAddress,
            PublicIp = d.PublicIp,
            VpnIp = d.VpnIp,
            ConnectionType = d.ConnectionType,
            ServerMode = d.ServerMode,
            Username = d.Username,
            ApiPort = d.ApiPort,
            IsEnabled = d.IsEnabled,
            IsOnline = d.IsOnline,
            Status = d.Status,
            LastCheckedAt = d.LastCheckedAt,
            LastError = MikroTikDeviceService.SafeLastError(d.LastError, d.IsOnline),
            RouterIdentity = d.RouterIdentity,
            RouterOsVersion = d.RouterOsVersion,
            RadiusWarnings = d.RadiusWarnings,
            TowerAdoption = d.TowerAdoption,
            Location = d.Location,
            Notes = d.Notes,
            CreatedAt = d.CreatedAt,
            HasPassword = !string.IsNullOrEmpty(d.Password),
            HasRadiusSecret = !string.IsNullOrEmpty(d.RadiusSecret),
            ClientsCount = clientsCount
        };

        public static List<MikroTikDeviceResponse> FromMany(IEnumerable<MikroTikDevice> devices,
            IReadOnlyDictionary<int, int> clientsByServer = null)
            => devices.Select(d => From(d, clientsByServer == null
                ? (int?)null
                : clientsByServer.TryGetValue(d.Id, out var n) ? n : 0)).ToList();
    }

    /// <summary>
    /// طلب إنشاء/تحديث سيرفر. لا يقبل IsOnline ولا Status ولا LastError ولا CreatedAt:
    /// هذه قيم يقررها الخادم فقط، ولو قُبلت من الجسم لأ يستطيع العميل تعديل الحالة.
    /// Password و RadiusSecret قيمتان اختياريتان: الفراغ يعني "لا تغيير" عند التحديث.
    /// </summary>
    public class UpsertMikroTikDeviceRequest
    {
        public string Name { get; set; }
        public string Region { get; set; }
        public string IpAddress { get; set; }
        public string PublicIp { get; set; }
        public string VpnIp { get; set; }
        public string ConnectionType { get; set; }

        /// <summary>PPPoE أو HotSpot. الفراغُ عند التحديثِ لا يغيّرُ ما في البطاقةِ، كسائرِ الحقولِ الاختياريّةِ.</summary>
        public string ServerMode { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
        public int? ApiPort { get; set; }
        public string RadiusSecret { get; set; }
        public bool? IsEnabled { get; set; }
        public string Location { get; set; }
        public string Notes { get; set; }

        public void ApplyTo(MikroTikDevice device)
        {
            device.Name = Name;
            device.IpAddress = IpAddress;
            if (Region != null) device.Region = Region;
            if (VpnIp != null) device.VpnIp = string.IsNullOrWhiteSpace(VpnIp) ? IpAddress : VpnIp;
            if (PublicIp != null) device.PublicIp = PublicIp;
            if (Username != null) device.Username = Username;
            if (!string.IsNullOrWhiteSpace(Password))
                device.Password = Password;
            device.ApiPort = ApiPort ?? device.ApiPort;
            if (!string.IsNullOrWhiteSpace(RadiusSecret))
                device.RadiusSecret = RadiusSecret;
            device.IsEnabled = IsEnabled ?? device.IsEnabled;
            if (Location != null) device.Location = Location;
            if (Notes != null) device.Notes = Notes;
            if (!string.IsNullOrWhiteSpace(ConnectionType))
                device.ConnectionType = ConnectionType;
            if (!string.IsNullOrWhiteSpace(ServerMode))
                device.ServerMode = MikroTikService.NormalizeServerMode(ServerMode);
        }

        public MikroTikDevice ToEntity() => new MikroTikDevice
        {
            Name = Name,
            Region = Region ?? string.Empty,
            IpAddress = IpAddress,
            PublicIp = PublicIp ?? string.Empty,
            VpnIp = string.IsNullOrWhiteSpace(VpnIp) ? IpAddress : VpnIp,
            ConnectionType = ConnectionType,
            ServerMode = MikroTikService.NormalizeServerMode(ServerMode),
            Username = Username ?? string.Empty,
            Password = Password,
            ApiPort = ApiPort ?? 8728,
            RadiusSecret = RadiusSecret,
            IsEnabled = IsEnabled ?? true,
            Location = Location ?? string.Empty,
            Notes = Notes ?? string.Empty
        };
    }
}
