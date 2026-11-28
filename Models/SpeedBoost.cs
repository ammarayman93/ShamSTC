using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// رفع سرعة مدفوع: فترةٌ يدفع لها المشترك سعراً أعلى من باقته، ثم ترجع
    /// سرعته القديمة تلقائياً عند الانتهاء. السطر يحفظ السرعة السابقة حرفياً
    /// لأن الرجوع يجب أن يكون إلى ما كان مكتوباً في RADIUS لا إلى ما تغيّر
    /// بعدها (اشتراكٌ مُجدَّد أو يدٌ عدّلت الحد).
    /// </summary>
    public class SpeedBoost
    {
        public int Id { get; set; }

        public int ClientId { get; set; }
        public Client Client { get; set; }

        /// <summary>
        /// مفتاح المستخدم في RADIUS لحظة الشراء. يبقى بعد حذف العميل أو تغيير
        /// اسمه، فهو ما كُتب به الحد في radreply.
        /// </summary>
        public string Username { get; set; }

        /// <summary>الحد الذي كان في radreply قبل الرفع (2M/2M…).</summary>
        public string FromRate { get; set; }

        /// <summary>الحد المرفوع الذي كُتب في radreply.</summary>
        public string ToRate { get; set; }

        public decimal Amount { get; set; }

        public DateTime StartsAt { get; set; } = DateTime.Now;
        public DateTime ExpiresAt { get; set; }

        /// <summary>Active | Expired | Cancelled</summary>
        public string Status { get; set; } = "Active";

        public int? InvoiceId { get; set; }
        public int? PaymentId { get; set; }

        public string Notes { get; set; }

        public int? CreatedBy { get; set; }
        public string CreatedByName { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        /// <summary>لحظة الرجوع الفعلية (انتهاء أو إلغاء) ومن قام بها.</summary>
        public DateTime? EndedAt { get; set; }
        public string EndedBy { get; set; }
    }
}
