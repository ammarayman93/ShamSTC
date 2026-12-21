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

        /// <summary>
        /// عنوانُ الشبكةِ الوسيطةُ لا عنوانُ المتصفّحِ: قِيسَ 2026-12-21 أربعةُ عناوينَ
        /// مميّزةً في نافذةِ أسبوعٍ (خمسةٌ على الجدولِ كلِّهِ) وكلُّها شبكاتُ دوكرَ
        /// الداخليّةُ، فالعمودُ يصفُ القفزةَ من الشبكةِ إلى الحاويةِ لا مكانَ طالبِ
        /// الخدمةِ — لا يُسنَدُ إليهِ «مصدرُ هجومٍ» ولا يُضيَّقُ بهِ سطرُ جدارٍ.
        /// </summary>
        public string IPAddress { get; set; }

        // ===== تعميق السجل =====

        /// <summary>
        /// معرّف الحساب وقت الحدث. الفضاءُ رقمٌ واحدٌ لجدولينِ: توكنُ اللوحةِ يحملُ
        /// Users.Id وتوكنُ بوابةِ العميلِ يحملُ Clients.Id في الحقلِ نفسِهِ، فالفاعلُ
        /// يُقرَأُ من Username لا من هنا (قِيسَ 2026-12-21: 455 سطراً بمعرّفٍ لا يوجدُ
        /// في Users وكلُّها موجودةٌ في Clients).
        /// </summary>
        public int? UserId { get; set; }

        /// <summary>دور الحساب وقت الحدث — الصلاحيات تتغير والسجل يبقى ثابتاً</summary>
        public string Role { get; set; }

        /// <summary>مسار الطلب، مثل /api/clients/42/suspend</summary>
        public string Endpoint { get; set; }

        public string Method { get; set; }

        /// <summary>
        /// نتيجةُ الحدثِ. القيمُ السبعُ هذه هي ما يقرؤهُ Scripts/audit-weekly-review.sh
        /// من قياسِ الإنتاجِ (2026-12-21): Success / Denied / Failed / Failure /
        /// Unauthenticated / Warning / Info. Failed قرارُ صلاحيةٍ من الوسيطِ، وFailure
        /// فشلُ عمليةٍ على مرفأٍ، وقيمةٌ ثامنةٌ تظهرُ = مسارُ كتابةٍ جديدٌ لم يُوثَقْ.
        /// </summary>
        public string Outcome { get; set; }

        /// <summary>تفاصيل التغيير أو سبب الرفض — JSON مختصر بلا أسرار؛ يُعَدُّ فيه
        /// ولا يُرسَلُ: مراجعُ الأسبوعِ تقرأُ عددَ الشكوكِ لا نصَّ الأسطرِ.</summary>
        public string Details { get; set; }
    }
}
