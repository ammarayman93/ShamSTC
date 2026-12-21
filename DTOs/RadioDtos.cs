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

        // ==== حالةُ حلقة المراقبة على البطاقة ====

        public DateTime? TelemetryReadAt { get; set; }
        public DateTime? FirmwareSeenAt { get; set; }
        public string FirmwareBaseline { get; set; }
        public DateTime? FirmwareChangedAt { get; set; }
        public DateTime? LastUpAt { get; set; }
        public DateTime? LastDownAt { get; set; }
        public double? Availability30d { get; set; }
        public int? Outages30d { get; set; }

        /// <summary>
        /// القياساتُ أقدَمُ من نافذةٍ تسمح بها البوابة: الشاشة تُشير إليها رماديةً بدل
        /// أن تبيع «ضجيجٌ -95» بقيةِ شهرٍ على أنها قراءةُ هذه الدقيقة.
        /// </summary>
        public bool IsTelemetryStale { get; set; }

        /// <summary>النسخةُ الحاليةُ خارجُ ما قرّره المشغّل أساساً للأسطول — فارغٌ = لا أساس.</summary>
        public bool FirmwareDrift { get; set; }

        /// <summary>الأرقام المعروضة بقايا من قراءةٍ قديمة — الشاشة تُميّز الحيّ عن الميت.</summary>
        public bool IsStale { get; set; }

        /// <summary>لا عنوان إدارةٍ صالح: الجهاز لا يُقرأ ولا يُكتب، والقائمة تُخبر قبل أن يُنقر.</summary>
        public bool IsUnreachableConfig { get; set; }

        /// <summary>أي مشغّلٍ سيكلّمه — «قالب أوامر» تعني أن المسارات من القالب لا من الكود.</summary>
        public string Driver { get; set; }

        /// <summary>
        /// النطاقُ باسمِه المعروف («5 GHz» لا 5745): يُفضَّلُ جوابُ العلبةِ نفسها،
        /// وإلا يُستنتَجُ من الترددِ المحفوظ. خارجَ الحدودِ المعروفةٍ فارغٌ لا اسمٌ مخمَّن.
        /// </summary>
        public string Band { get; set; }

        /// <summary>بلدُ التنظيمِ كما قرأتْهُ العلبة: جوابُ هذه القراءةِ المقدَّمُ على العمودِ المحفوظ.</summary>
        public string Country { get; set; }

        /// <summary>لهجةُ المشغّلِ التي أجابَت (api8/rpc/cgi-ap/cgi-sta) — محفوظةٌ في الجردِ الآن.</summary>
        public string Dialect { get; set; }

        /// <summary>
        /// هل واجهةُ الراديو عاملةٌ فعلاً؟ لا تُخلَطْ بـ radioEnabled: تلك نيةُ الإعدادِ في
        /// البطاقة، وهذه حالُ الهواءِ كما تجيبُ العلبة. مُفعَّلةٌ راقدةٌ = وصلةٌ نصفُها ساقط.
        /// الفراغُ جوابُ «لم تُجِب هذه العلبةُ عن هذا» — مشغّلٌ لا يجيبُ عنهُ لا يُجعَلُ «راقدة».
        /// </summary>
        public bool? RadioRunning { get; set; }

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
                RadioRunning = r.RadioRunning,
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
                TelemetryReadAt = r.TelemetryReadAt,
                FirmwareSeenAt = r.FirmwareSeenAt,
                FirmwareBaseline = r.FirmwareBaseline,
                FirmwareChangedAt = r.FirmwareChangedAt,
                LastUpAt = r.LastUpAt,
                LastDownAt = r.LastDownAt,
                Availability30d = r.Availability30d,
                Outages30d = r.Outages30d,
                IsTelemetryStale = r.TelemetryReadAt == null || (now - r.TelemetryReadAt.Value) > TelemetryStaleWindow,
                FirmwareDrift = !string.IsNullOrWhiteSpace(r.FirmwareBaseline)
                    && !string.IsNullOrWhiteSpace(r.Firmware)
                    && !string.Equals(r.Firmware.Trim(), r.FirmwareBaseline.Trim(), StringComparison.OrdinalIgnoreCase),
                IsUnreachableConfig = string.IsNullOrWhiteSpace(r.ManagementIp),
                Driver = driver,
                Band = BandOf(r.FrequencyMHz, Seen(r, "band") ?? r.ReportedBand),
                Country = Seen(r, "country") ?? r.ReportedCountry,
                Dialect = Seen(r, "dialect") ?? r.Dialect,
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

        /// <summary>
        /// نافذةُ القياسِ الحيّ: أوسعُ من نافذةِ الإعداد لأن الجامعَ دوره أطولُ عمداً،
        /// ولأن علبةً تُجمَع كلُ خمسِ دقائق تسقط من الحيّ بعد جولتَينِ لا بعد دقيقة.
        /// </summary>
        public static readonly TimeSpan TelemetryStaleWindow = TimeSpan.FromMinutes(45);

        /// <summary>جوابٌ خامٌ حُمِل مع القراءةِ الحيّة، أو لا شيء إن كانت البطاقةُ باردة.</summary>
        private static string Seen(RadioDevice r, string key)
        {
            if (r?.Observed == null) return null;
            return r.Observed.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value.Trim()
                : null;
        }

        /// <summary>
        /// اسمُ النطاقِ كما يُنطَقُ في الميدان. جوابُ العلبةِ أوَّلٌ إن أعطَتهُ — هو أصدقُ من
        /// حسابِنا لأنَّ بعضَ العلَبِ تُسمِّي «5 GHz-L». بلاهِ يُستنتَجُ من التردد: الحدودُ
        /// مخصّصاتُ الاتحادِ الدوليّ للاتصالاتِ للروابطِ الثابتة، فالترددُ
        /// خارجَها يُترَكُ بلا اسم: نطاقٌ مخمّنٌ قرارُ ترخيصٍ لا زينةُ شاشة.
        /// </summary>
        internal static string BandOf(int? frequencyMHz, string reported)
        {
            if (!string.IsNullOrWhiteSpace(reported)) return reported.Trim();
            if (frequencyMHz == null || frequencyMHz.Value <= 0) return null;

            var m = frequencyMHz.Value;
            return m switch
            {
                < 1000 => "Sub-1 GHz",
                >= 2300 and < 2400 => "2.3 GHz",
                >= 2400 and <= 2483 => "2.4 GHz",
                >= 2484 and <= 2690 => "2.6 GHz",
                >= 3300 and <= 3800 => "3.5 GHz",
                >= 4400 and <= 4990 => "4.9 GHz",
                >= 5000 and <= 5149 => "5 GHz (U-NII-1)",
                >= 5150 and <= 5895 => "5 GHz",
                > 5895 and <= 7125 => "6 GHz",
                > 7125 and <= 8400 => "7/8 GHz",
                > 8400 and <= 10500 => "9/10 GHz",
                > 10500 and <= 11700 => "11 GHz",
                > 11700 and <= 12700 => "12 GHz",
                > 12700 and <= 13250 => "13 GHz",
                > 13250 and <= 14500 => "14 GHz",
                > 14500 and <= 15350 => "15 GHz",
                > 15350 and <= 17300 => "17 GHz",
                > 17300 and <= 18300 => "18 GHz",
                > 18300 and <= 19700 => "19 GHz",
                > 19700 and <= 20900 => "20 GHz",
                > 20900 and <= 23150 => "23 GHz",
                > 23150 and <= 26000 => "25/26 GHz",
                > 26000 and <= 31000 => "28/31 GHz",
                > 31000 and <= 38000 => "38 GHz",
                > 38000 and <= 57000 => "42/50 GHz",
                > 57000 and <= 71000 => "60 GHz",
                > 71000 and <= 86000 => "70/80 GHz (E-band)",
                > 86000 and <= 98000 => "90 GHz (W-band)",
                _ => null
            };
        }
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

    /// <summary>
    /// الوصلةُ كما تراها بطاقةُ الجهاز: طرفاها وأرقامُ مراقبتِها. الأرقامُ من كاتبِ الوصلةِ
    /// لا من العلبةِ الثالثة — الفارغُ يعني أنَّ أحداً لم يسألْ بعد، لا أنَّ الوصلةَ صامتة.
    /// </summary>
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

        // ==== خصائص التشغيل المقيسة ====

        public string Band { get; set; }
        public string Frequency { get; set; }
        public string ChannelWidth { get; set; }
        public string Modulation { get; set; }
        public double? DistanceKm { get; set; }
        public int? CapacityMbps { get; set; }
        public double? TxMbps { get; set; }
        public double? RxMbps { get; set; }
        public double? UtilizationPercent { get; set; }
        public double? SignalDbm { get; set; }
        public long? ErrorSeconds { get; set; }

        /// <summary>وصلةٌ احتياطية: سقوطُها لا يُنذِرُ وحدهُ ما دامَ لها ظهرٌ يعمل.</summary>
        public bool IsBackup { get; set; }

        /// <summary>برجُ الطرفِ الآخر ملكُ الغير: العطلُ خارجَ السيطرة، وحساسيته أعلى.</summary>
        public bool IsExternal { get; set; }

        public DateTime? LastSeenAt { get; set; }
        public DateTime? LastUpAt { get; set; }
        public DateTime? LastDownAt { get; set; }

        /// <summary>الحالةُ بقايا من جولةٍ ساقطة: الشاشةُ تُشيرُ إليها رماديةً ولا تبيعُها حيّة.</summary>
        public bool IsStale { get; set; }

        /// <summary>هل للوصلةِ طرفٌ واحدٌ على الأقلُ مقيس؟ لا بطاقات: لا أرقام، لا ادّعاء.</summary>
        public bool HasTelemetry { get; set; }

        public static RadioPtpRelation Of(PtpLink l, bool isFrom, RadioDevice peer,
            Func<int?, string> towerName, DateTime now)
        {
            var from = l.FromDevice;
            var to = l.ToDevice;
            // الوصلةُ أبردُ طرفَيها: حيٌّ مع ميّتٍ ليس وصلةً حيّة.
            var seen = new[] { from?.LastSeenAt, to?.LastSeenAt }.Where(v => v != null).Select(v => v.Value).ToList();
            var lastSeen = seen.Count > 0 ? seen.Min() : (DateTime?)l.LastSeenAt;
            var linked = from != null || to != null;

            return new RadioPtpRelation
            {
                LinkId = l.Id,
                Name = l.Name,
                LinkRole = l.LinkRole,
                Status = l.Status,
                Side = isFrom ? "From" : "To",
                PeerDeviceId = peer?.Id,
                PeerDeviceName = peer?.Name,
                PeerTowerName = peer != null ? TowerOf(peer, towerName) ?? peer.TowerSite?.Name : null,
                FromTowerName = (from != null ? TowerOf(from, towerName) : null) ?? l.FromTowerSite?.Name ?? l.FromEndpoint,
                ToTowerName = (to != null ? TowerOf(to, towerName) : null) ?? l.ToTowerSite?.Name ?? l.ToEndpoint,
                FromLinked = l.FromDeviceId != null,
                ToLinked = l.ToDeviceId != null,
                Band = l.Band,
                Frequency = l.Frequency,
                ChannelWidth = l.ChannelWidth,
                Modulation = l.Modulation,
                DistanceKm = l.DistanceKm,
                CapacityMbps = l.CapacityMbps,
                TxMbps = l.TxMbps,
                RxMbps = l.RxMbps,
                UtilizationPercent = l.UtilizationPercent ?? NetworkTrafficService.UtilOf(l.TxMbps, l.RxMbps, l.CapacityMbps),
                SignalDbm = l.SignalDbm,
                ErrorSeconds = l.ErrorSeconds,
                IsBackup = l.IsBackup,
                IsExternal = l.IsExternalTower,
                LastSeenAt = lastSeen,
                LastUpAt = l.LastUpAt,
                LastDownAt = l.LastDownAt,
                IsStale = !linked || lastSeen == null || now - lastSeen.Value > RadioLinkSync.FreshWindow,
                HasTelemetry = linked && l.LastSeenAt != null
            };
        }

        private static string TowerOf(RadioDevice d, Func<int?, string> towerName)
            => towerName?.Invoke(d.TowerSiteId) ?? d.TowerSite?.Name;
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

        /// <summary>
        /// القياساتُ التي تفهمُها قواعدُ الإنذارِ فعلاً: الشاشةُ التي تملأُ قائمةً بنفسِها
        /// تفتحُ قاعدةً باسمٍ لا يقيسُ شيئاً، فيصمتُ الجرسُ ويظنُّ صاحبُها أنَّ الشبكةَ بخير.
        /// </summary>
        public List<string> Metrics { get; set; } = new();

        /// <summary>أعمدةُ مصفوفةِ القدراتِ المعدودة: قدرةٌ خارجَها لا يملأُ أحدٌ عمودَها.</summary>
        public List<string> Features { get; set; } = new();
    }

    /// <summary>
    /// دلوٌ واحدٌ من سلسلةٍ زمنية: قيمةٌ مُجمَّعةٌ عن فترة، أو لا شيء. الفارغُ هنا معناه
    /// «لم تُقرأ عيّنة» لا «صفر»: خطٌّ يصل رقمَ الأمسِ برقمِ اليومِ يكذبُ على الشاشة.
    /// </summary>
    public class RadioSeriesPoint
    {
        public DateTime At { get; set; }
        public int Samples { get; set; }

        /// <summary>حيٌّ في هذه الفترة؟ الباقي فارغاً يعني أن أحداً لم يسأل.</summary>
        public bool? IsUp { get; set; }

        public double? SignalDbm { get; set; }
        public double? NoiseDbm { get; set; }
        public double? SnrDb { get; set; }
        public double? TxMbps { get; set; }
        public double? RxMbps { get; set; }
        public int? ConnectedClients { get; set; }
        public double? CpuLoadPercent { get; set; }
        public double? MemoryUsedPercent { get; set; }

        /// <summary>متوسطُ زمنِ الإجابة بالميلي ثانية: البطيءُ يسبقُ الميّتَ دائماً.</summary>
        public double? LatencyMs { get; set; }

        // ==== ما كان يُجمَعُ ولا يُرسَم: إعدادٌ حيٌّ وعدّادٌ محمول ====

        /// <summary>مدةُ التشغيلِ عند آخرِ عيّنةٍ في الدلو: الانخفاضُ المفاجِئُ إعادةُ تشغيلٍ لا قياس.</summary>
        public long? UptimeSeconds { get; set; }

        /// <summary>قدرةُ الإرسالِ كما قرأَها الجهازُ في آخرِ عيّنةٍ من الدلو — لا ما نريدُهُ نحن.</summary>
        public int? TxPowerDbm { get; set; }

        public int? FrequencyMHz { get; set; }
        public int? ChannelWidthMHz { get; set; }

        /// <summary>
        /// المرورُ في الدّلو من عدّادِ الجهازِ نفسه: الخطواتُ الموجبةُ بينَ عيّنتَينِ متتاليتَين.
        /// عدّادٍ ارتدَّ إلى الوراءِ إعادةُ تشغيلٍ، فالخطوةُ عبرَها تُسقَطُ ولا تُحسَب —
        /// فرقٌ سالبٌ يُجمَعُ في الدّلو يَبيعُ الصَّمتَ حملاً.
        /// </summary>
        public long? TrafficInBytes { get; set; }

        public long? TrafficOutBytes { get; set; }
    }

    /// <summary>سلسلةُ قياسٍ لبطاقةٍ على نافذةٍ مختارة — مادةُ الرسمِ لا تفسيرُه.</summary>
    public class RadioSeriesResponse
    {
        public int DeviceId { get; set; }
        public string DeviceName { get; set; }
        public string Window { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public int StepMinutes { get; set; }
        public int Samples { get; set; }

        /// <summary>كم دلوٍ بلا عيّنة: الفجوةُ خبرٌ، وإخفاؤُها يجعلُ المنحنى أكملَ مما جرى.</summary>
        public int EmptyBuckets { get; set; }

        public List<RadioSeriesPoint> Points { get; set; } = new();
    }

    /// <summary>
    /// حالةُ الجامع كما يقرأها المشغّل: البوابةُ مفتوحةٌ أم مغلقة، وكم بقيَ من التاريخ.
    /// الشاشةُ تعرضُ ما هو كائنٌ لا ما يُفترضُ أن يكون، لذلك تُقرأ الأرقامُ من القاعدة.
    /// </summary>
    public class RadioTelemetryStatusResponse
    {
        public bool Enabled { get; set; }

        /// <summary>
        /// حالُ الجامعِ بكلمةٍ: `Off` أو `NoTarget` أو `NoCycle` أو `Stalled` أو `Running`. الشاشةُ تُلوِّنُ
        /// بها، وبجانبِها جملةٌ تقولُ ما لا تقولُهُ الكلمةُ — فمطفوءٌ بقرارٍ ليس متوقفاً بعطلٍ.
        /// </summary>
        public string State { get; set; }

        /// <summary>جملةُ الحالةِ العربيةُ: تسمّي مفتاحَ الإعدادِ إن كانَ إيقافاً، وجوابَ العلبةِ إن كانَ فشلاً.</summary>
        public string Note { get; set; }

        /// <summary>آخرُ جوابٍ خاطئٍ محفوظٍ على بطاقةٍ مؤهَّلةٍ — نصُّ العلبةِ لا تخمينُ اللوحةِ.</summary>
        public string SampleError { get; set; }

        public int IntervalSeconds { get; set; }
        public int SampleRetentionDays { get; set; }
        public int ClosedAlertRetentionDays { get; set; }
        public int DevicesEligible { get; set; }
        public long StoredSamples { get; set; }
        public DateTime? OldestSample { get; set; }
        public DateTime? NewestSample { get; set; }
        public DateTime? LastCycleAt { get; set; }
    }

    /// <summary>
    /// تنبيهٌ كما يُعرَض: الشاهدُ مكتوبٌ لا مُخَمَّن، ومن أطفَأَهُ منسوبٌ إليه، ولماذا سكتَ معروف.
    /// اسمُ القاعدةِ منسوخٌ من السطرِ ساعةَ الفتحِ فلا يضيعُ المعنى بعدَ حذفِها أو تسميتِها.
    /// </summary>
    public class RadioAlertResponse
    {
        public long Id { get; set; }
        public int DeviceId { get; set; }
        public string DeviceName { get; set; }
        public int? RuleId { get; set; }
        public string RuleName { get; set; }
        public string Kind { get; set; }
        public string Severity { get; set; }
        public string Status { get; set; }
        public string Title { get; set; }
        public string Details { get; set; }
        public double? ObservedValue { get; set; }
        public double? Threshold { get; set; }
        public int SampleCount { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime LastSeenAt { get; set; }
        public DateTime? AcknowledgedAt { get; set; }
        public int? AcknowledgedByUserId { get; set; }
        public DateTime? ClosedAt { get; set; }
        public string CloseReason { get; set; }
    }

    /// <summary>قاعدةُ تنبيهٍ كما يحرّرُها المشغّل: القياسُ والاتجاهُ والحدُّ وعددُ المتتاليات.</summary>
    public class RadioAlertRuleResponse
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Metric { get; set; }
        public string Operator { get; set; }
        public double Threshold { get; set; }
        public int ConsecutiveSamples { get; set; }
        public string Severity { get; set; }
        public string VendorScope { get; set; }
        public string KindScope { get; set; }
        public bool Enabled { get; set; }
        public string Description { get; set; }
        public bool IsSystem { get; set; }
        public int OpenAlerts { get; set; }
        public DateTime? LastTriggeredAt { get; set; }
    }

    /// <summary>
    /// الطلبُ كما يصل: Enabled قرارُ المشغّلِ لا تفصيلٌ داخليّ، والاسمُ الفارغُ يُرفَضُ قبلَ أن
    /// يدخلَ قائمةً لا تُقرأ.
    /// </summary>
    public class RadioAlertRuleInput
    {
        public string Name { get; set; }
        public string Metric { get; set; }
        public string Operator { get; set; } = "<";
        public double Threshold { get; set; }
        public int ConsecutiveSamples { get; set; } = 3;
        public string Severity { get; set; } = "warning";
        public string VendorScope { get; set; }
        public string KindScope { get; set; }
        public bool Enabled { get; set; } = true;
        public string Description { get; set; }
    }

    /// <summary>
    /// ما ثبَتَ عن تركيبةٍ بعينِها: قدرةٌ لم تُثبَت تُترَكُ بلا قيمةٍ لا بـ«no»، فالفرقُ بين
    /// «لم ندرِ» و«ثبتَ العَدَم» هو الجوابُ الذي يبنِيهِ المشغّلُ قراراً.
    /// </summary>
    public class RadioCapabilityProfile
    {
        public string Vendor { get; set; }
        public string Model { get; set; }
        public string Firmware { get; set; }
        public bool Matched { get; set; }

        /// <summary>firmware / model / vendor / none — أيُّ سطرٍ من المصفوفةِ حَكَم، لا هل حَكَمَ شيءٌ فقط.</summary>
        public string MatchLevel { get; set; }

        public string Source { get; set; }
        public string Evidence { get; set; }
        public bool Recommended { get; set; }
        public string BaselineVersion { get; set; }
        public string Reference { get; set; }
        public Dictionary<string, string> Capabilities { get; set; } = new();
        public List<string> Unproven { get; set; } = new();
    }

    /// <summary>سطرُ بطاقةٍ في شاشةِ Firmware: نسختُها، المرجعُ، حالتُها، وكم ثبَتَ عنها.</summary>
    public class RadioFleetFirmwareRow
    {
        public int DeviceId { get; set; }
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string Model { get; set; }
        public string Tower { get; set; }
        public string Firmware { get; set; }
        public DateTime? SeenAt { get; set; }
        public string Recommended { get; set; }
        public bool IsRecommendedRow { get; set; }

        /// <summary>Current | Behind | Ahead | Unknown | Unreported — خمسٌ لأن الفارغَ حالةٌ قائمة.</summary>
        public string State { get; set; }

        public int Proven { get; set; }
        public int Denied { get; set; }
        public int Unknown { get; set; }
        public string Source { get; set; }
        public bool Matched { get; set; }
    }

    /// <summary>مجموعُ المجهولِ على قدرِ الطراز: الشاشةُ التي تُخبِرُ بما لم يُعرَف بعد.</summary>
    public class RadioCapabilityGapResponse
    {
        public List<RadioCapabilityGapProfile> Profiles { get; set; } = new();
        public List<string> Tracked { get; set; } = new();
    }

    public class RadioCapabilityGapProfile
    {
        public string Vendor { get; set; }
        public string Model { get; set; }
        public int Devices { get; set; }
        public int Firmwares { get; set; }
        public int Unknown { get; set; }
        public int Denied { get; set; }
        public int Unreported { get; set; }
        public int Behind { get; set; }
    }

    /// <summary>
    /// سطرُ مصفوفةٍ يكتبُهُ الإنسانُ من وثيقةٍ أو من تجربة: yes/no لا غير، لأن قدرةً ثالثةً
    /// خارجَ القائمةِ المعروفةِ لا يملأُ أحدٌ عمودَها.
    /// </summary>
    public class RadioFirmwareCapabilityInput
    {
        public string Vendor { get; set; }
        public string Model { get; set; }
        public string FirmwareVersion { get; set; }
        public Dictionary<string, string> Features { get; set; } = new();
        public bool Recommended { get; set; }
        public string BaselineVersion { get; set; }
        public string Evidence { get; set; }
    }

    /// <summary>
    /// عقدةٌ في شجرةِ الأثر: بطاقةٌ ستظلمُ معَ المعطوب، أو بقيت تُغذَّى من طريقٍ آخر.
    /// لا رقمَ هنا بلا قراءةٍ ولا اسمَ بلا وصلةٍ مسجَّلة: من لم تُقرأ علَبُهُ يُذكَرُ
    /// بمجهولِه لا بصفرِه، لأنَّ صفرَ الشاشةِ يُقرَأُ «لا أحدَ عنده» فيُغلَقُ ملفٌ حيّ.
    /// </summary>
    public class RadioImpactNode
    {
        public int DeviceId { get; set; }
        public string Name { get; set; }
        public string Role { get; set; }
        public string Kind { get; set; }
        public string Lifecycle { get; set; }
        public string Status { get; set; }
        public int? TowerSiteId { get; set; }
        public string Tower { get; set; }

        /// <summary>كم عقدةً بينَهُ وبينَ المعطوب: واحدٌ سقوطٌ مباشر، وما فوقَهُ تسلسل.</summary>
        public int Depth { get; set; }

        /// <summary>من أين كانت التغذية: أبٌ مسجَّلٌ في البطاقة، أو وصلةٌ موثَّقةُ الاتجاه.</summary>
        public string Via { get; set; }

        public int? ViaLinkId { get; set; }
        public string ViaLinkName { get; set; }

        /// <summary>آخرُ قراءةٍ لعددِ العلَب: فارغةٌ تعني أن أحداً لم يقرأ، لا أن أحداً لا يسحب.</summary>
        public int? ConnectedClients { get; set; }
        public DateTime? ClientsReadAt { get; set; }

        /// <summary>اسمُ العميلِ المسجَّلِ على هذه البطاقةِ نفسِها — هوائيُّ مشتركٍ واحد.</summary>
        public string LinkedClientName { get; set; }

        /// <summary>لماذا في هذه السلةِ لا في غيرها: جوابٌ يُقرَأُ على الشاشةِ بلا فتحِ قاعدة.</summary>
        public string Reason { get; set; }
    }

    /// <summary>
    /// جوابُ سؤالٍ واحد: إن سقطت هذه البطاقة، من ينطفئ؟ الأرقامُ هنا حدٌّ أدنى لا توقّع:
    /// ما لا شاهدَ عليه في السجلِّ لا يُحمَلُ على الشبكةِ تخميناً.
    /// </summary>
    public class RadioImpactResponse
    {
        /// <summary>device | site | simulate — من أين جاء السؤال، لأن الجوابَ يتّسعُ معه.</summary>
        public string Scope { get; set; }

        public int? DeviceId { get; set; }
        public string DeviceName { get; set; }
        public int? SiteId { get; set; }
        public string SiteName { get; set; }
        public DateTime At { get; set; }

        public List<RadioImpactNode> Failed { get; set; } = new();

        /// <summary>ما كان تحتَ المعطوبِ مباشرة: الإجابةُ عن «كم قطاعاً يسقطُ معه».</summary>
        public List<RadioImpactNode> Direct { get; set; } = new();

        public List<RadioImpactNode> Transitive { get; set; } = new();

        /// <summary>بطاقاتٌ تحتَ المعطوبِ لكنَّ لها طريقَ تغذيةٍ آخرَ حيًّا — الاحتياطي الذي يعمل.</summary>
        public List<RadioImpactNode> Surviving { get; set; } = new();

        /// <summary>بطاقاتٌ لم تُعتمد بعد: تُعرَضُ منسولةً ولا تُحصَى ضمنَ الساقطين.</summary>
        public List<RadioImpactNode> NeedsReview { get; set; } = new();

        /// <summary>لا أبَ لها ولا وصلة: لا يقطعُ انقطاعُ هذه الشبكةِ شيئاً ممّا هنا.</summary>
        public List<RadioImpactNode> Unlinked { get; set; } = new();

        /// <summary>حلقةٌ بلا رأس: لا أصلَ يصلُها، فالقولُ إنها حيّةٌ أو ميّتةٌ كلاهما ادّعاء.</summary>
        public List<RadioImpactNode> Detached { get; set; } = new();

        /// <summary>سلاسلُ أبوةٍ تعودُ إلى نفسها — خطأُ سجلٍ يجبُ أن يُرى لا أن يُدارى بالتكرار.</summary>
        public List<string> Loops { get; set; } = new();

        public List<string> Warnings { get; set; } = new();

        /// <summary>البطاقاتُ المنطفئة فعلًا: المعطوبُ وما تحته وما لم يُنقِذْهُ طريقٌ آخر.</summary>
        public int DevicesDown { get; set; }

        public int PendingReview { get; set; }

        /// <summary>مجموعُ ما قُرِئَ من العلَب على البطاقاتِ المنطفئة.</summary>
        public int SubscribersFromCards { get; set; }

        /// <summary>عددُ بطاقاتِ المشتركين المفردةِ ذاتِ السجلِّ باسمِ عميل.</summary>
        public int LinkedClientRecords { get; set; }

        /// <summary>
        /// حدٌّ أدنى بعددِ المتأثرين: علبةُ القطاعِ تعدُّ من تحتَها، ومن تحتَها قد يكونُ
        /// مبرجَداً بطاقةً بطاقة، فأخذُ الأكبرِ يمنعُ عدَّ المشتركِ مرتين.
        /// </summary>
        public int SubscribersFloor { get; set; }

        /// <summary>بطاقاتٌ منطفئةٌ بلا قراءةِ عددٍ قطّ: المجهولُ مُعلَنٌ لا مُذوَّب.</summary>
        public int NodesWithoutReading { get; set; }

        /// <summary>قراءاتٌ أقدمُ من يوم: تُحسَبُ لكنها تُوسَمُ بأنها ليست حيّة.</summary>
        public int StaleReadings { get; set; }

        public int FeedRoots { get; set; }

        /// <summary>وصلاتٌ لا يُعرَفُ أيُّ طرفٍ منها يُغذِّي الآخر: خرجت من الرسمِ لا من السؤال.</summary>
        public int AmbiguousLinks { get; set; }
    }

    /// <summary>رأسُ تغذيةٍ وكم بطاقةً حيّةً تحته: الشجرةُ الأضخمُ أوّلُ من يُسأَلُ عن أثرِه.</summary>
    public class RadioGraphHead
    {
        public int DeviceId { get; set; }
        public string Name { get; set; }
        public string Tower { get; set; }
        public int Downstream { get; set; }
        public int SubscribersFloor { get; set; }
    }

    /// <summary>
    /// صحةُ رسمِ التغذيةِ نفسِها: كم علاقةً مسجَّلةٌ تكفي للجواب، وكم واحدةً تنتظرُ صاحبَ الميدان.
    /// الشاشةُ التي تعرضُ أثرَ العطلِ يجبُ أن تقولَ أولاً إن كان سجلُّها يسمحُ بالجواب.
    /// </summary>
    public class RadioGraphHealthResponse
    {
        public int Devices { get; set; }
        public int ParentEdges { get; set; }
        public int LinkEdges { get; set; }
        public int FeedRoots { get; set; }
        public int Alive { get; set; }
        public int Detached { get; set; }
        public int NeedsReview { get; set; }
        public int Unlinked { get; set; }
        public int AmbiguousLinks { get; set; }
        public int LinksMissingDevice { get; set; }
        public List<string> Loops { get; set; } = new();
        public List<RadioGraphHead> Heads { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
    }

    /// <summary>
    /// سيناريو «ماذا لو»: قائمةُ بطاقاتٍ تُفتَرَضُ ساقطةً معاً. السقودُ مجموعةٌ واحدة لأنَّ
    /// سؤالَ «هل تنجو هذه» يعتمدُ على الطريقِ كلِّهِ، والطريقُ قد يمرُّ ببطاقةٍ في القائمة.
    /// </summary>
    public class RadioImpactSimulateRequest
    {
        public List<int> DeviceIds { get; set; } = new();
    }
}
