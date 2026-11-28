using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// طلب تركيب/زيارة فنية من بوابة العميل. مستقل عن تذكرة الدعم لأن مخرجه جدول
    /// مواعيد وفني ومسؤول فرع، لا نصّ محادثة: العميل يسأل «متى يأتون؟» والإدارة
    /// تجيب بتاريخ وتقني، ولا شيء من هذا يُبنى داخل حقل نصّي.
    ///
    /// العنوان والهاتف يُنسخان من ملف العميل وقت الطلب لأن موقع التركيب قد يكون
    /// جديداً غير عنوان الاشتراك، ولأن تعديل الملف لاحقاً لا يغير ما طلبه العميل.
    /// </summary>
    public class InstallationRequest
    {
        public int Id { get; set; }
        public string RequestNumber { get; set; }

        public int ClientId { get; set; }
        public Client Client { get; set; }

        /// <summary>New | Scheduled | Done | Cancelled</summary>
        public string Status { get; set; } = "New";

        public string ContactName { get; set; }
        public string Phone { get; set; }
        public string Address { get; set; }

        /// <summary>رغبة العميل لا موعد مُثبَت — الموعد في ScheduledDate.</summary>
        public DateTime? PreferredDate { get; set; }

        /// <summary>موعد حددته الإدارة.</summary>
        public DateTime? ScheduledDate { get; set; }

        /// <summary>وصف الموقع/الطلب كما كتبه العميل.</summary>
        public string Description { get; set; }

        /// <summary>ما تكتبه الإدارة (تم التركيب/تعذّر/أسباب الإلغاء).</summary>
        public string StaffNotes { get; set; }

        public int? AssignedTo { get; set; }
        public User AssignedUser { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? ClosedAt { get; set; }
    }
}
