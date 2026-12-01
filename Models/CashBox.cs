using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    /// <summary>
    /// صندوق نقدي/بنكي
    /// Codes: ACT | SALES | EXP | PUR | BANK | CASH
    /// </summary>
    public class CashBox
    {
        public int Id { get; set; }

        public string Code { get; set; }

        public string Name { get; set; }

        /// <summary>عملة رصيد الصندوق الفعلية، وليست عملة دفتر الأستاذ.</summary>
        public string Currency { get; set; } = "SYP";

        /// <summary>ربط اختياري بحساب في دليل الحسابات (نقدية)</summary>
        public int? AccountId { get; set; }
        public Account Account { get; set; }

        public decimal Balance { get; set; }

        public bool IsActive { get; set; } = true;

        public string Notes { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        /// <summary>
        /// الصندوق الرئيسي للمالك: الوجهة الافتراضية للتصفيات، وهو وحده من يجمع
        /// نقد المراكز. لا يُشتق من «أول صندوق» لأن الترتيب يتغيّر بإدراج صندوق،
        /// فلا بدّ من علمٍ صريح يُضبَط مرةً واحدة.
        /// </summary>
        public bool IsMain { get; set; }

        /// <summary>صندوق مركزٍ بعينه — null للصندوق الرئيسي أو لعهدة موظّف بلا فرع.</summary>
        public int? BranchId { get; set; }
        public Branch Branch { get; set; }

        /// <summary>
        /// عهدَة موظّف: الصندوق في يده لا في فرع، فيبيع ويفعّل من أي مركزٍ مُفوّض فيه
        /// ثم يصفّي حسابه مع المركز الرئيسي. لا يُشتق من CreatedBy لأن مَن سجّل
        /// حركة ليس بالضرورة مَن يحمل النقد.
        /// </summary>
        public int? CustodianUserId { get; set; }
        public User CustodianUser { get; set; }

        public ICollection<CashBoxTransaction> Transactions { get; set; }
    }
}
