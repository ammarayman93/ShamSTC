using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// مركزٌ إضافي يملكه موظّفٌ واحد: «موظف يبيع ويفعّل في أكثر من مركز».
    /// لا يُشتق هذا من User.BranchId لأن الفرع الأمّ واحد بطبيعته (مكان الدوام
    /// وافتراضي الوسم)، بينما التفويض مجموعةٌ تتّسع وتنقص دون أن يبدّل الموظّف دوامه.
    /// الفلترة تُقرأ هنا مباشرةً في BranchScopeService لا عبر Include: الاستعلام
    /// يحتاج معرّفات فقط، وسحب الكيان كان يضيف حلقة موظّف↔مركز إلى كل استجابة.
    /// </summary>
    public class UserBranchAccess
    {
        public int Id { get; set; }

        public int UserId { get; set; }
        public User User { get; set; }

        public int BranchId { get; set; }
        public Branch Branch { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        /// <summary>مَن إسنادٌ هذا — للتدقيق لا للعرض.</summary>
        public int? GrantedBy { get; set; }
    }

    /// <summary>
    /// تصفية عهدة: نقل نقودٍ من صندوق مركزٍ أو صندوق موظّف إلى الصندوق الرئيسي،
    /// كاملةً أو جزئية. ليست حركة صندوق عادية لأنها تُغلِق مسؤوليةً مالية: لها رقم
    /// وحالة وقابلٌ للتراجع، والحركتان النقديتان والقيدها تُعرَفان بها وحدها.
    ///
    /// الجزء الذي لا يُستنتج من الحقول: المبلغ المُصفّى ليس «رصيد الفرع» — الفرع
    /// يبقى له فواتير ومخزون بعد التصفية. التصفية تُصفّي الصندوق لا المركز،
    /// ولهذا يُقبل أي مبلغ ≤ رصيد صندوق العهدة ويُعاد كرّات.
    /// </summary>
    public class BranchSettlement
    {
        public int Id { get; set; }

        /// <summary>STL-000123 — يُطبع على الوصل، فريد.</summary>
        [MaxLength(40)]
        public string Number { get; set; }

        /// <summary>Branch = تصفية مركز | Custodian = تصفية عهدة موظّف.</summary>
        [MaxLength(16)]
        public string Kind { get; set; } = "Branch";

        /// <summary>المُصفّى (إما الفرع أو الموظّف بحسب Kind — الآخر يبقى فارغاً)</summary>
        public int? BranchId { get; set; }
        public Branch Branch { get; set; }

        public int? CustodianUserId { get; set; }
        public User CustodianUser { get; set; }

        /// <summary>صندوق العهدة المخصوم منه.</summary>
        public int FromCashBoxId { get; set; }
        public CashBox FromCashBox { get; set; }

        /// <summary>صندوق الاستلام — الرئيسي افتراضياً، ويجوز مركزٌ يستلم من فرعٍ تابع.</summary>
        public int ToCashBoxId { get; set; }
        public CashBox ToCashBox { get; set; }

        public decimal Amount { get; set; }

        /// <summary>
        /// ما كانت تحمله العهدة لحظة التصفية، يُخزَن لأن الرصيد يتحرّك بعده:
        /// دون هذا السطر لا يمكن إثبات أن «الجزء» كان جزءاً من كل.
        /// </summary>
        public decimal BalanceBefore { get; set; }

        public decimal BalanceAfter { get; set; }

        /// <summary>
        /// المبلغُ المعدودُ فعلياً عند الاستلام. فارغٌ للسندات القديمة التي أُنشئت
        /// بتصفيةٍ مباشرة، ورقمٌ (قد يكون صفراً) لكلِّ سندِ تفريغٍ من مرحلتين.
        /// </summary>
        public decimal? CountedAmount { get; set; }

        /// <summary>عجزُ العهدة: كتابيٌّ ناقصٌ عن المعدود، ذمةٌ على الموظف (1402).</summary>
        public decimal ShortageAmount { get; set; }

        /// <summary>زيادةٌ في المعدود عن الكتابي، تُسجَّل إيراداً (4202) ولا تُصفَّر بصمت.</summary>
        public decimal SurplusAmount { get; set; }

        /// <summary>مَن اعتمد الاستلام ومتى — شاهدٌ على إقفال دورة العهدة.</summary>
        public int? ApprovedByUserId { get; set; }
        public DateTime? ApprovedAt { get; set; }

        /// <summary>Pending | Settled | Rejected | Reverted</summary>
        [MaxLength(16)]
        public string Status { get; set; } = "Settled";

        public DateTime Date { get; set; } = DateTime.Now;

        /// <summary>طريقة الاستلام: Cash | Bank | Wire — تُطبع على الوصل ولا تغيّر المحاسبة.</summary>
        [MaxLength(20)]
        public string Method { get; set; } = "Cash";

        [MaxLength(300)]
        public string Notes { get; set; }

        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        /// <summary>التراجع لا يمحو الصف: من ألغى ومتى يبقى شاهداً على الوصل الملغى.</summary>
        public DateTime? UndoneAt { get; set; }
        [MaxLength(120)]
        public string UndoneBy { get; set; }
    }
}
