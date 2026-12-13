using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ISPSystem.DTOs
{
    public class ClientQuery
    {
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 10;
        public string Search { get; set; } = "";
        public string Status { get; set; } = "";

        /// <summary>فلترة بالفرع</summary>
        public int? BranchId { get; set; }

        /// <summary>فلترة بالمدينة، بعد قصّ حواف النص لأنها حرة في السجل</summary>
        public string City { get; set; } = "";

        /// <summary>Verified | Rejected | Unverified — عمودٌ جديد فلا يُفلتر على نصٍّ حرّ</summary>
        public string Verification { get; set; } = "";

        /// <summary>بحث بالرقم الوطني وحده: البحث الحرّ يخلط الاسم بالمدينة ولا يكفي للتوثيق</summary>
        public string NationalId { get; set; } = "";

        /// <summary>
        /// المكرّرون المدموجون لا يظهرون افتراضياً: الشاشة التي تُظهر «12 عميلاً» ثم
        /// تعدّ صفّين لنفس المشترك تقرأ الرقم خطأ. المدموج يبقى في القاعدة شاهداً،
        /// ويظهر فقط عند فلترة صريحة بحالة Merged أو برفع هذا الحصر.
        /// </summary>
        public bool IncludeMerged { get; set; }

        /// <summary>
        /// Online | Offline | Unread — الاتصالُ ليس عموداً في الجدول بل جوابٌ من الراوتر
        /// لحظةَ الطلب، ومن لا راوترَ له لم تُقرأ حالتهُ فلا يُقالُ غيرُ متصل.
        /// </summary>
        public string Connection { get; set; } = "";

        /// <summary>Active | Expired | None — يُفلترُ في القاعدةِ قبلَ الترقيمِ لا بعدَ سحبِ الصفحة</summary>
        public string Subscription { get; set; } = "";

        /// <summary>
        /// باقةُ الاشتراكِ الجاريِ، لا أيُّ بطاقةٍ مرَّت على هذا الاسم: عدَّ عميلاً غادرَ
        /// الباقةَ قبلَ عامٍ ضمنَ أهلِها يُفسدُ قائمةَ رفعِ السرعةِ أو تنبيهَ التجديدِ.
        /// </summary>
        public int? PlanId { get; set; }

        /// <summary>بدايةُ مدى تاريخِ التفعيل: اشتراكُ الاسمِ الحاكمِ (StartDate).</summary>
        public DateTime? ActivatedFrom { get; set; }

        /// <summary>نهايةُ مدى تاريخِ التفعيل، وتشملُ اليومَ كاملاً.</summary>
        public DateTime? ActivatedTo { get; set; }

        /// <summary>بدايةُ مدى تاريخِ انتهاءِ الاشتراك (EndDate).</summary>
        public DateTime? ExpiresFrom { get; set; }

        /// <summary>نهايةُ مدى تاريخِ انتهاءِ الاشتراك، وتشملُ اليومَ كاملاً.</summary>
        public DateTime? ExpiresTo { get; set; }
    }
}
