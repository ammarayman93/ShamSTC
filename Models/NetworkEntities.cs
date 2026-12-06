using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// برج/موقع شبكي — الوحدة الجغرافية الأم للأجهزة (المرحلة 2 من خطة البنية).
    /// كل NasRouter وAccessPoint وIpPool يمكن ربطه ببرج.
    /// </summary>
    public class TowerSite
    {
        public int Id { get; set; }

        /// <summary>اسم البرج: برج المزة</summary>
        public string Name { get; set; }

        /// <summary>رمز قصير فريد: TW-MZ</summary>
        [MaxLength(30)]
        public string Code { get; set; }

        /// <summary>المنطقة/المدينة — موحّدة مع Region في MikroTikDevice</summary>
        public string Region { get; set; }

        /// <summary>الفرع الذي يتبع له هذا البرج</summary>
        public int? BranchId { get; set; }
        public Branch Branch { get; set; }

        /// <summary>وصف الموقع: شارع، معلم قريب…</summary>
        public string Location { get; set; }

        public decimal? Latitude { get; set; }
        public decimal? Longitude { get; set; }

        public string Notes { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public ICollection<NasRouter> NasRouters { get; set; }
        public ICollection<AccessPoint> AccessPoints { get; set; }
        public ICollection<IpPool> IpPools { get; set; }
    }

    /// <summary>
    /// راوتر NAS في البرج (CCR2004 مثلاً) — طبقة عمليات الشبكة فوق سجل الاتصال.
    /// بيانات الاتصال والأسرار (User/Password/RadiusSecret) تبقى في MikroTikDevice المربوط 1:1،
    /// وهنا تُخزَّن هوية الـ NAS في RADIUS وعنوان النفق ومؤشرات التلمترية
    /// التي سيحدّثها TowerTelemetryWorker لاحقاً (كل 45 ثانية).
    /// </summary>
    public class NasRouter
    {
        public int Id { get; set; }

        public string Name { get; set; }

        public int? TowerSiteId { get; set; }
        public TowerSite TowerSite { get; set; }

        /// <summary>سجل الجهاز الحامل لبيانات الاتصال والأسرار المشفّرة</summary>
        public int? MikroTikDeviceId { get; set; }
        public MikroTikDevice MikroTikDevice { get; set; }

        /// <summary>NAS-Identifier كما يظهر في FreeRADIUS (مثل nas-damascus-01)</summary>
        [MaxLength(80)]
        public string NasIdentifier { get; set; }

        /// <summary>IP إدارة داخل VLAN البرج: 172.16.10.1</summary>
        public string ManagementIp { get; set; }

        /// <summary>IP داخل نفق WireGuard: 10.200.0.x</summary>
        [MaxLength(45)]
        public string VpnIp { get; set; }

        public string RouterOsVersion { get; set; }

        /// <summary>Online | Offline | Unknown — يحدّثه عامل التلمترية</summary>
        public string Status { get; set; } = "Unknown";

        public DateTime? LastSeenAt { get; set; }
        public double? CpuLoadPercent { get; set; }
        public double? MemoryUsedPercent { get; set; }
        public long? UptimeSeconds { get; set; }

        /// <summary>عدد جلسات PPPoE النشطة عليه</summary>
        public int? ActiveSessions { get; set; }

        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// نقطة وصول/أنتين في البرج — العقدة الوسطى بين الـ NAS وCPE المشتركين.
    /// </summary>
    public class AccessPoint
    {
        public int Id { get; set; }

        public string Name { get; set; }

        public int TowerSiteId { get; set; }
        public TowerSite TowerSite { get; set; }

        public string Model { get; set; }
        public string Ssid { get; set; }

        /// <summary>IP إدارة داخل شبكة البرج</summary>
        public string ManagementIp { get; set; }

        /// <summary>
        /// بصمةُ العلبةِ نفسها: العنوانُ يتبدّل بين مساءٍ وصباحٍ فتعودُ القراءةُ وتُنشِئ
        /// بطاقةً ثانيةً للراديو نفسِه، والماك هو الجهاز. فارغٌ = نقطةٌ كتبَها المشغّلُ
        /// يدوياً ولم يقرأها أحدٌ من الراوتر بعد.
        /// </summary>
        [MaxLength(30)]
        public string MacAddress { get; set; }

        public string Status { get; set; } = "Unknown";
        public DateTime? LastSeenAt { get; set; }

        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public ICollection<SubscriberCpe> SubscriberCpes { get; set; }
    }

    /// <summary>
    /// نقطة توزيع — علبةٌ في موقعٍ يخدم عدة مشتركين. اسمُها هو ما يسأله الفني
    /// («من أي نقطة تغذي هذا البيت؟»), ورقم العلبة منفصل لأن النقطة الواحدة
    /// تحمل عدة علب، ولكل مشترك علبتُه.
    /// </summary>
    public class DistributionPoint
    {
        public int Id { get; set; }

        /// <summary>اسم النقطة كما يُنطق في الميدان: «نقطة صحنايا — بلوك 3»</summary>
        public string Name { get; set; }

        /// <summary>البرج الذي تُغذّيه هذه النقطة — اختياري: نقطة قد تُمدّ من موزّع خارج الجرد</summary>
        public int? TowerSiteId { get; set; }
        public TowerSite TowerSite { get; set; }

        /// <summary>المنطقة/المدينة للتصفية، تُترك فارغة فيُقرأ البرج إن وُصل</summary>
        public string Region { get; set; }

        /// <summary>كم علبة في النقطة — صفرٌ يعني غير معدودة، لا يعني ولا علبة</summary>
        public int BoxCount { get; set; }

        public bool IsActive { get; set; } = true;
        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// جهاز المشترك المنزلي (CPE) — مربوط بعميل موجود.
    /// حذف العميل لا يحذف سجل الجهاز (Restrict) حتى لا تضيع سجلات العتاد.
    /// </summary>
    public class SubscriberCpe
    {
        public int Id { get; set; }

        public int ClientId { get; set; }
        public Client Client { get; set; }

        public int? AccessPointId { get; set; }
        public AccessPoint AccessPoint { get; set; }

        public string Model { get; set; }
        public string SerialNumber { get; set; }
        public string MacAddress { get; set; }
        public string ManagementIp { get; set; }

        public string Status { get; set; } = "Unknown";
        public DateTime? LastSeenAt { get; set; }

        /// <summary>مستوى الإشارة dBm — من التلمترية لاحقاً</summary>
        public double? SignalLevel { get; set; }

        public DateTime? InstalledAt { get; set; }
        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
