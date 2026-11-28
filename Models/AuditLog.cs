using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// سجل تدقيق: من فعل ماذا، بأي حساب، من أي عنوان، وبأي نتيجة.
    /// الأعمدة المضافة حديثاً تعطي العمق الذي كان ناقصاً: النتيجة (نجاح/مرفوض/فشل)،
    /// نقطة الـ API المطلوبة، وما تغيّر فعلياً داخل Details بصيغة JSON مصحوحة من الأسرار.
    /// </summary>
    public class AuditLog
    {
        public int Id { get; set; }

        public string Action { get; set; } // Create / Update / Delete / Login / LoginFailed ...

        public string Entity { get; set; } // User / Invoice / Product / Client

        public int EntityId { get; set; }

        public string Username { get; set; }

        public DateTime Date { get; set; } = DateTime.Now;

        public string IPAddress { get; set; }

        // ===== تعميق السجل =====

        /// <summary>معرّف الحساب في جدول المستخدمين (null للمسجلين غير المعروفين)</summary>
        public int? UserId { get; set; }

        /// <summary>دور الحساب وقت الحدث — الصلاحيات تتغير والسجل يبقى ثابتاً</summary>
        public string Role { get; set; }

        /// <summary>مسار الطلب، مثل /api/clients/42/suspend</summary>
        public string Endpoint { get; set; }

        public string Method { get; set; }

        /// <summary>Success / Denied / Failed / Info</summary>
        public string Outcome { get; set; }

        /// <summary>تفاصيل التغيير أو سبب الرفض — JSON مختصر بلا أسرار</summary>
        public string Details { get; set; }
    }
}
