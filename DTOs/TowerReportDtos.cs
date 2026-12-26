using System;
using System.Collections.Generic;

namespace ISPSystem.DTOs
{
    /// <summary>
    /// عقود نقل تقرير «برج 360». إسقاط صريح بلا كيانات EF: لا مراجع دوّارة ولا أسرار.
    /// </summary>
    public class TowerInfoDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Code { get; set; }
        public string Region { get; set; }
        public string Location { get; set; }
        public decimal? Latitude { get; set; }
        public decimal? Longitude { get; set; }
        public bool IsActive { get; set; }
        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; }

        /// <summary>مصدرُ نطاق البرج للحاجز: لا يُستنتج من الدور ولا من اسم المنطقة.</summary>
        public int? BranchId { get; set; }
    }

    public class TowerRouterDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string NasIdentifier { get; set; }
        public string ManagementIp { get; set; }
        public string VpnIp { get; set; }
        public string RouterOsVersion { get; set; }
        public string Status { get; set; }
        /// <summary>آخر وصول ناجح، وليس وقت آخر محاولة ولا وقت مقاييس SNMP بالضرورة.</summary>
        public DateTime? LastSeenAt { get; set; }
        public double? CpuLoadPercent { get; set; }
        public double? MemoryUsedPercent { get; set; }
        public long? UptimeSeconds { get; set; }
        public int? ActiveSessions { get; set; }
        public string Notes { get; set; }
        public int? DeviceId { get; set; }
        public string DeviceName { get; set; }
        /// <summary>نتيجة فحص API الحديث؛ بلا حكم عند قدم الفحص أو تعطيل الجهاز.</summary>
        public bool? DeviceOnline { get; set; }
        public DateTime? DeviceLastCheckedAt { get; set; }
        public bool? DeviceEnabled { get; set; }
        public bool DeviceIsStale { get; set; }
        public string StatusSource { get; set; }
        public bool ReachabilityIsStale { get; set; }
        /// <summary>قدم مقاييس SNMP مستقل عن نجاح الوصول عبر API.</summary>
        public bool IsStale { get; set; }
    }

    public class TowerApDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Model { get; set; }
        public string Ssid { get; set; }
        public string ManagementIp { get; set; }
        public string Status { get; set; }
        public DateTime? LastSeenAt { get; set; }
        public string Notes { get; set; }
        public int CpeCount { get; set; }
        public int CpeOnline { get; set; }
        public double? AvgSignal { get; set; }

        /// <summary>بطاقة الوصول المقابلة في سجل الراديو — لا شيء يُمسّ، مجرد ربطٍ للقراءة.</summary>
        public int? RadioDeviceId { get; set; }
    }

    public class TowerCpeDto
    {
        public int Id { get; set; }
        public int ClientId { get; set; }
        public string ClientName { get; set; }
        public string ClientUsername { get; set; }
        public string ClientPhone { get; set; }
        public string Model { get; set; }
        public string SerialNumber { get; set; }
        public string MacAddress { get; set; }
        public string ManagementIp { get; set; }
        public string Status { get; set; }
        public DateTime? LastSeenAt { get; set; }
        public double? SignalLevel { get; set; }
        public DateTime? InstalledAt { get; set; }
        public string Notes { get; set; }
        public int? AccessPointId { get; set; }
        public string AccessPointName { get; set; }

        /// <summary>بطاقة الراديو عند هذا المشترك، إن سُجّلت له بطاقة وصول.</summary>
        public int? RadioDeviceId { get; set; }

        /// <summary>جهاز MikroTik الذي يستضيف هذا الحساب: فصلُ الجلسة يُوجَّه إليه وحده.</summary>
        public int? ServerId { get; set; }
    }

    public class TowerCpeSummaryDto
    {
        public int Total { get; set; }
        public int Online { get; set; }
        public int Offline { get; set; }
        public int Unknown { get; set; }
        public int Weak { get; set; }
        public double? AvgSignal { get; set; }
        public List<TowerCpeDto> Weakest { get; set; } = new List<TowerCpeDto>();
    }

    public class TowerLinkDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Status { get; set; }
        public string LinkRole { get; set; }
        public string Band { get; set; }
        public string Frequency { get; set; }
        public string ChannelWidth { get; set; }
        public string Modulation { get; set; }
        public double? DistanceKm { get; set; }
        public int? CapacityMbps { get; set; }
        public bool IsBackup { get; set; }
        public bool IsExternalTower { get; set; }
        public string FromIp { get; set; }
        public string ToIp { get; set; }
        public string FromPort { get; set; }
        public string ToPort { get; set; }
        public string FromModel { get; set; }
        public string ToModel { get; set; }
        public double? TxMbps { get; set; }
        public double? RxMbps { get; set; }
        public double? UtilizationPercent { get; set; }
        public double? SignalDbm { get; set; }
        public long? ErrorSeconds { get; set; }
        public DateTime? LastSeenAt { get; set; }
        public DateTime? LastUpAt { get; set; }
        public DateTime? LastDownAt { get; set; }
        public string Notes { get; set; }
        public int? FromTowerId { get; set; }
        public string FromTowerName { get; set; }
        public int? ToTowerId { get; set; }
        public string ToTowerName { get; set; }
    }

    public class TowerPoolDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Subnet { get; set; }
        public string Gateway { get; set; }
        public string PoolType { get; set; }
        public int? VlanId { get; set; }
        public string Dns1 { get; set; }
        public string Dns2 { get; set; }
        public bool IsActive { get; set; }
        public string Notes { get; set; }
        public int Assigned { get; set; }
        public int? AddressCount { get; set; }
        public double? UsedPercent { get; set; }
    }

    public class TowerTicketDto
    {
        public int Id { get; set; }
        public string Title { get; set; }
        public string Status { get; set; }
        public string Priority { get; set; }
        public string Category { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? ResolvedAt { get; set; }
        public string ClientName { get; set; }
        public bool IsOpen { get; set; }
    }

    public class TowerPlanDto
    {
        public string Plan { get; set; }
        public string Speed { get; set; }
        public int Count { get; set; }
    }

    /// <summary>
    /// بطاقة راديو موصولة بهذا البرج — الوصولُ لا الوصف: الجردُ يقول «أي علبة»،
    /// وهذه تقول «من أي عنوانٍ أُكلّمها وماذا قالت آخرَ مرة». الأسرار لا تمرّ من هنا:
    /// عمودُ كلمةِ المرورِ المشفَّرةِ لا يُقرأ في هذا المسار إطلاقاً.
    /// </summary>
    public class TowerRadioDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string Role { get; set; }
        public string Kind { get; set; }
        public string Model { get; set; }
        public string ManagementIp { get; set; }
        public int Port { get; set; }
        public string Status { get; set; }
        public DateTime? LastSeenAt { get; set; }
        public string LastError { get; set; }
        public bool? RadioEnabled { get; set; }
        public int? FrequencyMHz { get; set; }
        public int? ChannelWidthMHz { get; set; }
        public int? TxPowerDbm { get; set; }
        public string Ssid { get; set; }
        public string Mode { get; set; }
        public string Firmware { get; set; }
        public double? SignalDbm { get; set; }
        public double? TxMbps { get; set; }
        public double? RxMbps { get; set; }
        public int? ConnectedClients { get; set; }
        public DateTime? ConfigReadAt { get; set; }
        public string Notes { get; set; }

        public int? TowerSiteId { get; set; }
        public int? ClientId { get; set; }
        public string ClientName { get; set; }

        /// <summary>كيف تعلّقت بهذا البرج: من جرد البرج أم من مشتركٍ يقف خلفه.</summary>
        public string Owner { get; set; }

        /// <summary>القراءة أقدم من مهلة التلمترية — الأرقام المعروضة بقايا لا حالةٌ حيّة.</summary>
        public bool IsStale { get; set; }
    }

    public class TowerIssueDto
    {
        public string Severity { get; set; }
        public string Message { get; set; }
    }

    public class TowerHealthDto
    {
        public int Score { get; set; }
        public string Grade { get; set; }
        public int Errors { get; set; }
        public int Warnings { get; set; }
        public List<TowerIssueDto> Issues { get; set; } = new List<TowerIssueDto>();
    }

    public class TowerSummaryDto
    {
        public int RouterCount { get; set; }
        public int RoutersOnline { get; set; }
        public int ApCount { get; set; }
        public int ApsOnline { get; set; }
        public int RadioCount { get; set; }
        public int RadiosOnline { get; set; }
        public int SubscriberCount { get; set; }
        public int ActiveSubscriptions { get; set; }
        public int ExpiringSoon { get; set; }
        public int ExpiredSubscriptions { get; set; }
        public int LinkCount { get; set; }
        public int LinksDown { get; set; }
        public int OpenTickets { get; set; }
        public int ActiveSessions { get; set; }
        public decimal MonthCollected { get; set; }
        public decimal Outstanding { get; set; }
        public int OverdueInvoices { get; set; }
        public TowerHealthDto Health { get; set; }
    }

    /// <summary>
    /// ساعةُ البرجِ وحكمُ قراءتِهِ: لا مقاييسَ هنا لأنَّ الأرقامَ تسكنُ جدولَ
    /// راوتراتِ البرجِ سطرًا سطرًا، وجمعُها في رقمٍ واحدٍ اختراعٌ لا قياسٌ.
    /// </summary>
    public class TowerTelemetryDto
    {
        /// <summary>Online حيٌّ، Unreachable تعذّرت إجابَتُهُ، Disabled موقوفٌ، Unknown لم يُقرأْ.</summary>
        public string State { get; set; } = "Unknown";
        /// <summary>آخرُ وقتٍ رأى فيهِ أحدٌ الجهازَ فعلاً — لا آخرُ محاولةٍ فشلتْ.</summary>
        public DateTime? LastReadingAt { get; set; }
        public int? AgeMinutes { get; set; }
        /// <summary>None / SNMP / API / NAS — من أينَ جاءَ الحكمُ، لا ماذا يقولُ.</summary>
        public string Source { get; set; } = "None";
        public int RouterCount { get; set; }
        public int RoutersOnline { get; set; }
        /// <summary>كم راوترًا بقياسِ SNMP كاملٍ حديثٍ — صفرٌ معناه أنَّ المقاييسَ المعروضةَ بقايا قراءةٍ.</summary>
        public int LiveMetricRouters { get; set; }
    }

    public class TowerReportDto
    {
        public TowerInfoDto Tower { get; set; }
        public TowerSummaryDto Summary { get; set; }
        public TowerHealthDto Health { get; set; }
        public TowerTelemetryDto Telemetry { get; set; } = new TowerTelemetryDto();
        public List<TowerRouterDto> Routers { get; set; } = new List<TowerRouterDto>();
        public List<TowerApDto> AccessPoints { get; set; } = new List<TowerApDto>();
        public TowerCpeSummaryDto CpeSummary { get; set; }
        public List<TowerCpeDto> Cpes { get; set; } = new List<TowerCpeDto>();
        public List<TowerLinkDto> Links { get; set; } = new List<TowerLinkDto>();
        public List<TowerRadioDto> Radios { get; set; } = new List<TowerRadioDto>();
        public List<TowerPoolDto> Pools { get; set; } = new List<TowerPoolDto>();
        public List<TowerPlanDto> PlanMix { get; set; } = new List<TowerPlanDto>();
        public List<TowerTicketDto> Tickets { get; set; } = new List<TowerTicketDto>();
        public DateTime GeneratedAt { get; set; }
    }

    /// <summary>سطرُ البرجِ في بطاقةِ المشتركِ: القياسُ منسوبٌ إلى صاحبِهِ لا رقمٌ طليقٌ.</summary>
    public class SubscriberTowerDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public TowerTelemetryDto Telemetry { get; set; } = new TowerTelemetryDto();
    }

    public class TowerBoardRowDto
    {
        public TowerInfoDto Tower { get; set; }
        public int RouterCount { get; set; }
        public int RoutersOnline { get; set; }
        public int ApCount { get; set; }
        public int ApsOnline { get; set; }
        public int RadioCount { get; set; }
        public int RadiosOnline { get; set; }
        public int CpeCount { get; set; }
        public int CpeOnline { get; set; }
        public int WeakSignals { get; set; }
        public int LinkCount { get; set; }
        public int LinksDown { get; set; }
        public int ActiveSessions { get; set; }
        public int IpAssigned { get; set; }
        public int OpenTickets { get; set; }
        public bool HasCoords { get; set; }
        public bool StaleTelemetry { get; set; }
        /// <summary>هل وُجد حكم سابق من NAS أو فحص API موثّق؟ لا يثبت حداثة القياس.</summary>
        public bool TelemetryEverRead { get; set; }
        /// <summary>آخرُ قراءةٍ فعليةٍ لراوتراتِ البرجِ، وعمرُها بالدقائقِ، ومصدرُها — اللوحةُ تعدُ بلا تاريخٍ.</summary>
        public DateTime? TelemetryAt { get; set; }
        public int? TelemetryAgeMinutes { get; set; }
        public string TelemetryState { get; set; } = "Unknown";
        public string TelemetrySource { get; set; } = "None";
        public string Status { get; set; }
    }
}
