using System;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// وصلة نقطة‑لنقطة ( microwave / PTP ) بين برجَين — العمود الفقري للشبكة.
    /// كل طرف له عتاد براديو مستقل: IP إدارة، موديل، منفذ على الراوتر، واسم مستخدم
    /// وكلمة مرور ودخول الراديو. الأسرار تُخزَّن مشفّرة عبر EncryptedSecretConverter
    /// ولا تُقرأ أبداً في استجابات الـ API.
    /// </summary>
    public class PtpLink
    {
        public int Id { get; set; }

        /// <summary>اسم وصفي: برج المزة ← برج صحنايا</summary>
        [MaxLength(150)]
        public string Name { get; set; }

        // ---- الأطراف ----

        public int? FromTowerSiteId { get; set; }
        public TowerSite FromTowerSite { get; set; }

        public int? ToTowerSiteId { get; set; }
        public TowerSite ToTowerSite { get; set; }

        /// <summary>الجهاز المسجَّل في طرف الوصلة — اختياري، والأعمدة القديمة تبقى كما هي.</summary>
        public int? FromDeviceId { get; set; }
        public RadioDevice FromDevice { get; set; }

        public int? ToDeviceId { get; set; }
        public RadioDevice ToDevice { get; set; }

        /// <summary>اسم الطرف إن لم يكن برجاً مسجّلاً في الجرد (موقع عميل، سطح غير مبرج)</summary>
        [MaxLength(120)]
        public string FromEndpoint { get; set; }

        [MaxLength(120)]
        public string ToEndpoint { get; set; }

        /// <summary>برج ملك الغير — حساسية أعلى: العطل خارج سيطرتنا</summary>
        public bool IsExternalTower { get; set; } = false;

        // ---- عتاد الطرف الأول ----

        public string FromModel { get; set; }
        public string FromIp { get; set; }
        public string FromMac { get; set; }
        public string FromSerial { get; set; }

        /// <summary>منفذ الراديو على الراوتر في هذا الطرف: ether5 / sfp1</summary>
        public string FromPort { get; set; }

        public string FromUsername { get; set; }
        public string FromPassword { get; set; }

        /// <summary>مفتاح ترخيص الراديو (Ubiquiti airOS) — سرّ</summary>
        public string FromUnlockKey { get; set; }

        // ---- عتاد الطرف الثاني ----

        public string ToModel { get; set; }
        public string ToIp { get; set; }
        public string ToMac { get; set; }
        public string ToSerial { get; set; }
        public string ToPort { get; set; }
        public string ToUsername { get; set; }
        public string ToPassword { get; set; }
        public string ToUnlockKey { get; set; }

        // ---- مواصفات الراديو ----

        /// <summary>النطاق: 5 GHz / 6 GHz / 11 GHz / 60 GHz</summary>
        public string Band { get; set; }

        /// <summary>التردد الفعلي: 5745 MHz</summary>
        public string Frequency { get; set; }

        /// <summary>عرض القناة: 40 MHz</summary>
        public string ChannelWidth { get; set; }

        /// <summary>التشكيل المحقَّق: 1024 QAM</summary>
        public string Modulation { get; set; }

        public double? DistanceKm { get; set; }

        /// <summary>السعة النظرية القصوى بالميجابت</summary>
        public int? CapacityMbps { get; set; }

        /// <summary>نوع الربط: Backbone | Distribution | LastMile — يحدد أثر العطل</summary>
        public string LinkRole { get; set; } = "Backbone";

        /// <summary>اتصال احتياطي؟ لا ينذر وحده عند السقوط إن كانت هناك وصلة أخرى حية</summary>
        public bool IsBackup { get; set; } = false;

        // ---- التلمترية (تملؤها لاحقاً حلقة مراقبة الراديو) ----

        /// <summary>Online | Offline | Degraded | Unknown</summary>
        public string Status { get; set; } = "Unknown";

        public DateTime? LastSeenAt { get; set; }
        public double? TxMbps { get; set; }
        public double? RxMbps { get; set; }
        public double? UtilizationPercent { get; set; }
        public double? SignalDbm { get; set; }
        public long? ErrorSeconds { get; set; }
        public DateTime? LastUpAt { get; set; }
        public DateTime? LastDownAt { get; set; }

        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }
    }
}
