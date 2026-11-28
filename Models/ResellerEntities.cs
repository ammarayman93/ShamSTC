using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    /// <summary>
    /// موزّع — يبيع ويجمع اشتراكات نيابة عن الشركة وله محفظة رصيد.
    /// البورتال الخاص به في المرحلة 5؛ حساب الدخول User بدور Reseller يُربط هنا.
    /// </summary>
    public class Reseller
    {
        public int Id { get; set; }

        public string Name { get; set; }
        public string CompanyName { get; set; }
        public string Phone { get; set; }
        public string Email { get; set; }

        /// <summary>حساب دخول الموزع (اختياري حتى تفعيل البورتال)</summary>
        public int? UserId { get; set; }
        public User User { get; set; }

        /// <summary>نسبة العمولة الافتراضية % (0-100)</summary>
        public decimal CommissionPercent { get; set; }

        /// <summary>الرصيد الحالي — يُحدَّث مع كل حركة محفظة</summary>
        public decimal Balance { get; set; }

        public bool IsActive { get; set; } = true;
        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// حركة على محفظة موزّع — نمط CashBoxTransaction نفسه:
    /// Direction In/Out وBalanceAfter بعد كل حركة، وReference لسند الحركة.
    /// حذف الموزع محمي (Restrict) للحفاظ على التاريخ المالي.
    /// </summary>
    public class WalletTransaction
    {
        public int Id { get; set; }

        public int ResellerId { get; set; }
        public Reseller Reseller { get; set; }

        /// <summary>TopUp | Deduction | Commission | Refund | Adjustment</summary>
        public string Type { get; set; }

        /// <summary>In | Out — اتجاه الحركة على رصيد الموزع</summary>
        public string Direction { get; set; }

        public decimal Amount { get; set; }

        /// <summary>رصيد الموزع بعد هذه الحركة — سجل محاسبي</summary>
        public decimal BalanceAfter { get; set; }

        /// <summary>Invoice | Manual | Billing</summary>
        public string ReferenceType { get; set; }

        public int? ReferenceId { get; set; }
        public string Notes { get; set; }
        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
