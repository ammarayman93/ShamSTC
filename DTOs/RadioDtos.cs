#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using ISPSystem.Models;
using ISPSystem.Services;

namespace ISPSystem.DTOs
{
    /// <summary>بطاقة جهاز الراديو كما ترسمها الشاشة. كلمة المرور حقلٌ كتابةٌ فقط: تدخل عند
    /// الحفظ وتختفي في الردّ — لا نقطة API في هذه الوحدة تُرجع سرّاً، لأن قائمة
    /// الأبراج تُقرأ بصلاحيات أوسع بكثير من صلاحيات الدخول إليها.
    /// </summary>
    public class RadioDeviceRequest
    {
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string Role { get; set; }
        public string Kind { get; set; }
        public string Model { get; set; }
        public string SerialNumber { get; set; }
        public string MacAddress { get; set; }
        public string ManagementIp { get; set; }
        public int? Port { get; set; }
        public bool? UseTls { get; set; }
        public string Username { get; set; }

        /// <summary>فارغٌ عند التعديل = اترك السرّ كما هو، لا امسحه.</summary>
        public string Password { get; set; }

        public string RadioName { get; set; }
        public int? TemplateId { get; set; }
        public int? TowerSiteId { get; set; }
        public int? ClientId { get; set; }
        public int? ParentDeviceId { get; set; }
        public string Lifecycle { get; set; }
        public string Notes { get; set; }

        public RadioDevice ToEntity() => new RadioDevice
        {
            Name = Name,
            Vendor = Vendor,
            Role = Role,
            Kind = Kind,
            Model = Model,
            SerialNumber = SerialNumber,
            MacAddress = MacAddress,
            ManagementIp = ManagementIp,
            Port = Port ?? 0,
            UseTls = UseTls ?? false,
            Username = Username,
            Password = Password,
            RadioName = RadioName,
            TemplateId = TemplateId,
            TowerSiteId = TowerSiteId,
            ClientId = ClientId,
            ParentDeviceId = ParentDeviceId,
            Lifecycle = Lifecycle,
            Notes = Notes
        };
    }

    public class RadioDeviceResponse
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string Role { get; set; }
        public string Kind { get; set; }
        public string Model { get; set; }
        public string SerialNumber { get; set; }
        public string MacAddress { get; set; }
        public string ManagementIp { get; set; }
        public int Port { get; set; }
        public bool UseTls { get; set; }
        public string Username { get; set; }

        /// <summary>علمٌ فقط: البطاقة تقول إن هناك سرّاً محفوظاً، ولا تقول ما هو.</summary>
        public bool HasPassword { get; set; }

        public string RadioName { get; set; }
        public int? TemplateId { get; set; }
        public string TemplateName { get; set; }
        public int? TowerSiteId { get; set; }
        public string TowerSiteName { get; set; }
        public int? ClientId { get; set; }
        public string ClientName { get; set; }
        public int? ParentDeviceId { get; set; }
        public string ParentDeviceName { get; set; }
        public string Lifecycle { get; set; }
        public string DiscoverySource { get; set; }
        public DateTime? DiscoveredAt { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public int? ApprovedByUserId { get; set; }
        public bool NeedsRelationReview { get; set; }
        public string Status { get; set; }
        public DateTime? LastSeenAt { get; set; }
        public string LastError { get; set; }

        public bool? RadioEnabled { get; set; }
        public int? FrequencyMHz { get; set; }
        public int? ChannelWidthMHz { get; set; }
        public int? TxPowerDbm { get; set; }
        public string Ssid { get; set; }
        public string Mode { get; set; }
        public string Polarity { get; set; }
        public string GuardInterval { get; set; }
        public string Firmware { get; set; }
        public double? SignalDbm { get; set; }
        public double? TxMbps { get; set; }
        public double? RxMbps { get; set; }
        public int? ConnectedClients { get; set; }
        public double? NoiseDbm { get; set; }
        public double? SnrDb { get; set; }
        public long? UptimeSeconds { get; set; }
        public double? CpuLoadPercent { get; set; }
        public double? MemoryUsedPercent { get; set; }
        public long? TrafficInBytes { get; set; }
        public long? TrafficOutBytes { get; set; }
        public DateTime? ConfigReadAt { get; set; }

        /// <summary>الأرقام المعروضة بقايا من قراءةٍ قديمة — الشاشة تُميّز الحيّ عن الميت.</summary>
        public bool IsStale { get; set; }

        /// <summary>لا عنوان إدارةٍ صالح: الجهاز لا يُقرأ ولا يُكتب، والقائمة تُخبر قبل أن يُنقر.</summary>
        public bool IsUnreachableConfig { get; set; }

        /// <summary>أي مشغّلٍ سيكلّمه — «قالب أوامر» تعني أن المسارات من القالب لا من الكود.</summary>
        public string Driver { get; set; }

        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }

        public static RadioDeviceResponse From(RadioDevice r, string towerName, string clientName,
            string templateName, string driver, DateTime now, string parentDeviceName = null)
        {
            var readAt = r.ConfigReadAt;
            var role = r.Role;
            return new RadioDeviceResponse
            {
                Id = r.Id,
                Name = r.Name,
                Vendor = r.Vendor,
                Role = role,
                Kind = r.Kind,
                Model = r.Model,
                SerialNumber = r.SerialNumber,
                MacAddress = r.MacAddress,
                ManagementIp = r.ManagementIp,
                Port = r.Port,
                UseTls = r.UseTls,
                Username = r.Username,
                HasPassword = !string.IsNullOrEmpty(r.Password),
                RadioName = r.RadioName,
                TemplateId = r.TemplateId,
                TemplateName = templateName,
                TowerSiteId = r.TowerSiteId,
                TowerSiteName = towerName,
                ClientId = r.ClientId,
                ClientName = clientName,
                ParentDeviceId = r.ParentDeviceId,
                ParentDeviceName = parentDeviceName,
                Lifecycle = string.IsNullOrWhiteSpace(r.Lifecycle) ? "Approved" : r.Lifecycle,
                DiscoverySource = r.DiscoverySource,
                DiscoveredAt = r.DiscoveredAt,
                ApprovedAt = r.ApprovedAt,
                ApprovedByUserId = r.ApprovedByUserId,
                NeedsRelationReview = (string.Equals(role, "Receiver", StringComparison.OrdinalIgnoreCase) && r.ParentDeviceId == null)
                    || !(string.Equals(role, "Transmitter", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(role, "Receiver", StringComparison.OrdinalIgnoreCase)),
                Status = r.Status,
                LastSeenAt = r.LastSeenAt,
                LastError = r.LastError,
                RadioEnabled = r.RadioEnabled,
                FrequencyMHz = r.FrequencyMHz,
                ChannelWidthMHz = r.ChannelWidthMHz,
                TxPowerDbm = r.TxPowerDbm,
                Ssid = r.Ssid,
                Mode = r.Mode,
                Polarity = r.Polarity,
                GuardInterval = r.GuardInterval,
                Firmware = r.Firmware,
                SignalDbm = r.SignalDbm,
                TxMbps = r.TxMbps,
                RxMbps = r.RxMbps,
                ConnectedClients = r.ConnectedClients,
                NoiseDbm = r.NoiseDbm,
                SnrDb = r.SnrDb,
                UptimeSeconds = r.UptimeSeconds,
                CpuLoadPercent = r.CpuLoadPercent,
                MemoryUsedPercent = r.MemoryUsedPercent,
                TrafficInBytes = r.TrafficInBytes,
                TrafficOutBytes = r.TrafficOutBytes,
                ConfigReadAt = readAt,
                IsStale = readAt == null || (now - readAt.Value) > StaleWindow,
                IsUnreachableConfig = string.IsNullOrWhiteSpace(r.ManagementIp),
                Driver = driver,
                Notes = r.Notes,
                CreatedAt = r.CreatedAt,
                UpdatedAt = r.UpdatedAt
            };
        }

        /// <summary>
        /// نافذة «حيّ»: قراءةٌ أقدَمَ من هذا تُعرض رمادية. القيمةُ لا تُشتق من دورةٍ
        /// زمنية معلومة، بل من أقصر مدةٍ يجعلها المشغّل بين جولتَي تفقّدٍ يدويتين.
        /// </summary>
        public static readonly TimeSpan StaleWindow = TimeSpan.FromMinutes(10);
    }

    /// <summary>
    /// ما يريد المشغّل كتابته. الحقلُ الفارغُ يعني «لا تلمسه» لا «اجعله صفراً» —
    /// وهذه القاعدة وحدها ما يمنع خانةٌ لم يملأها أحدٌ من إسكاتِ هوائيٍّ على برج.
    /// </summary>
    public class RadioSettingsRequest
    {
        public bool? RadioEnabled { get; set; }
        public int? FrequencyMHz { get; set; }
        public int? ChannelWidthMHz { get; set; }
        public int? TxPowerDbm { get; set; }
        public string Ssid { get; set; }
        public string Mode { get; set; }
        public string Polarity { get; set; }
        public string GuardInterval { get; set; }

        public RadioSettings ToSettings() => new RadioSettings
        {
            RadioEnabled = RadioEnabled,
            FrequencyMHz = FrequencyMHz,
            ChannelWidthMHz = ChannelWidthMHz,
            TxPowerDbm = TxPowerDbm,
            Ssid = Ssid,
            Mode = Mode,
            Polarity = Polarity,
            GuardInterval = GuardInterval
        };
    }

    /// <summary>
    /// بوابة الوحدة: تُخبر الشاشة قبل أي زرٍّ بوضع التحكم الحقيقي، فلا يُعرض «فصل
    /// الراديو» فعالاً بينما Configuration يقول مغلقاً. القراءةُ لا تحتاج البوابة.
    /// </summary>
    public class RadioGateResponse
    {
        public bool ControlEnabled { get; set; }
        public int TimeoutSeconds { get; set; }
        public bool AllowInsecureHttp { get; set; }
        public bool AllowLoopbackTargets { get; set; }
        public List<string> Drivers { get; set; } = new();
        public int StaleAfterMinutes { get; set; } = (int)RadioDeviceResponse.StaleWindow.TotalMinutes;

        /// <summary>كم علبةً تُقرأ في وقتٍ واحد في التحديث الشامل.</summary>
        public int MaxParallelReads { get; set; }
    }

    public class RadioDiffRow
    {
        public string Field { get; set; }
        public string Label { get; set; }
        public string Current { get; set; }
        public string Desired { get; set; }
        public bool Changed { get; set; }

        /// <summary>الحقلُ على الهواء لا يُقرأ منه شيء — الكتابةُ فيه أعمى، فتُصرَّح.</summary>
        public bool Unknown { get; set; }
    }

    public class RadioPreviewResponse
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Driver { get; set; }
        public bool ControlEnabled { get; set; }
        public bool HasChanges { get; set; }
        public List<RadioDiffRow> Rows { get; set; } = new();
        public RadioDeviceResponse After { get; set; }
        public string Warning { get; set; }
    }

    /// <summary>نتيجة كتابةٍ واحدة: ما يقوله الجهازُ بعد التنفيذ، لا ما طُلب منه.</summary>
    public class RadioApplyResponse
    {
        public bool Applied { get; set; }
        public string Message { get; set; }
        public RadioDeviceResponse Device { get; set; }
    }

    /// <summary>سطرٌ في التحديث الشامل — الفشلُ فيه سطرٌ لا استثناء، فبرجٌ واحدٌ ميت لا يُسقط الجولة.</summary>
    public class RadioRefreshRow
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string ManagementIp { get; set; }
        public bool Ok { get; set; }
        public string Status { get; set; }
        public string Message { get; set; }
        public bool? RadioEnabled { get; set; }
        public int? FrequencyMHz { get; set; }
        public int? TxPowerDbm { get; set; }
        public double? SignalDbm { get; set; }
        public int? ConnectedClients { get; set; }
        public DateTime? ConfigReadAt { get; set; }
    }

    /// <summary>
    /// قالبُ جهازٍ لا مشغّل له. لا يحمل عنواناً ولا مستخدماً ولا كلمة مرور: هذه تُؤخذ
    /// من البطاقة لحظة الإرسال، فلا يصبح ملفُ القالب مفتاحاً لكل أبراج الشبكة.
    /// </summary>
    public class RadioTemplateRequest
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string LoginPath { get; set; }
        public string LoginBody { get; set; }
        public string ReadPath { get; set; }
        public string WriteVerb { get; set; }
        public string WritePath { get; set; }
        public string WriteBody { get; set; }
        public string EnablePath { get; set; }
        public string DisablePath { get; set; }
        public string FieldMap { get; set; }
        public bool? IsActive { get; set; }

        public RadioCommandTemplate ToEntity() => new RadioCommandTemplate
        {
            Name = Name,
            Description = Description,
            LoginPath = LoginPath,
            LoginBody = LoginBody,
            ReadPath = ReadPath,
            WriteVerb = WriteVerb,
            WritePath = WritePath,
            WriteBody = WriteBody,
            EnablePath = EnablePath,
            DisablePath = DisablePath,
            FieldMap = FieldMap,
            IsActive = IsActive ?? true
        };
    }

    public class RadioTemplateResponse
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string LoginPath { get; set; }
        public string LoginBody { get; set; }
        public string ReadPath { get; set; }
        public string WriteVerb { get; set; }
        public string WritePath { get; set; }
        public string WriteBody { get; set; }
        public string EnablePath { get; set; }
        public string DisablePath { get; set; }
        public string FieldMap { get; set; }
        public bool IsActive { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }

        /// <summary>كم بطاقةً تعتمد على هذا القالب — الحذفُ يترك أثراً، فلا يُفعل بصمت.</summary>
        public int UsedByCount { get; set; }

        /// <summary>
        /// إن كان في writeBody كلمة مرورٍ حرفية بدل ${pass}: القالبُ مشتركٌ بين العلَب،
        /// فسرٌّ مكتوبٌ فيه يُجرَّب على كل بطاقةٍ تشير إليه.
        /// </summary>
        public List<string> Warnings { get; set; } = new();

        public static RadioTemplateResponse From(RadioCommandTemplate t, int usedByCount, List<string> warnings)
            => new RadioTemplateResponse
            {
                Id = t.Id,
                Name = t.Name,
                Description = t.Description,
                LoginPath = t.LoginPath,
                LoginBody = t.LoginBody,
                ReadPath = t.ReadPath,
                WriteVerb = t.WriteVerb,
                WritePath = t.WritePath,
                WriteBody = t.WriteBody,
                EnablePath = t.EnablePath,
                DisablePath = t.DisablePath,
                FieldMap = t.FieldMap,
                IsActive = t.IsActive,
                CreatedAt = t.CreatedAt,
                UpdatedAt = t.UpdatedAt,
                UsedByCount = usedByCount,
                Warnings = warnings ?? new List<string>()
            };
    }

    public class RadioDeviceSummary
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string Role { get; set; }
        public string Kind { get; set; }
        public string Model { get; set; }
        public string ManagementIp { get; set; }
        public string Status { get; set; }
        public string Lifecycle { get; set; }
        public int? TowerSiteId { get; set; }
        public string TowerSiteName { get; set; }
    }

    public class RadioPtpRelation
    {
        public int LinkId { get; set; }
        public string Name { get; set; }
        public string LinkRole { get; set; }
        public string Status { get; set; }
        public string Side { get; set; }
        public int? PeerDeviceId { get; set; }
        public string PeerDeviceName { get; set; }
        public string PeerTowerName { get; set; }
        public string FromTowerName { get; set; }
        public string ToTowerName { get; set; }
        public bool FromLinked { get; set; }
        public bool ToLinked { get; set; }
    }

    public class RadioDeviceDetailResponse
    {
        public RadioDeviceResponse Device { get; set; }
        public RadioDeviceSummary Parent { get; set; }
        public List<RadioDeviceSummary> Children { get; set; } = new();
        public List<RadioPtpRelation> PtpLinks { get; set; } = new();
        public List<string> ReviewNotes { get; set; } = new();
    }

    public class RadioInventoryMetaResponse
    {
        public List<string> Vendors { get; set; } = new();
        public List<string> Models { get; set; } = new();
        public List<string> Statuses { get; set; } = new();
        public List<string> Kinds { get; set; } = new();
        public List<string> Roles { get; set; } = new();
        public List<string> Lifecycles { get; set; } = new();
    }
}
