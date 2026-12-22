using System;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    /// <summary>
    /// طلب تصفية عهدة. المركز والموظّف ليسا حقلَين يُملآن: كلاهما يُقرأ من الصندوق
    /// المُصفَّى، والطلبُ يخبر بهما فقط ليرفض النظامُ من يختم تصفيةَ مركزٍ في صندوق جار.
    /// </summary>
    public class SettleDto
    {
        [Required]
        public int FromCashBoxId { get; set; }

        /// <summary>صندوق الاستلام — الرئيسي افتراضياً.</summary>
        public int? ToCashBoxId { get; set; }

        /// <summary>true = كل ما في الصندوق. عندئذٍ لا يُقرأ Amount إطلاقاً.</summary>
        public bool Full { get; set; }

        public decimal Amount { get; set; }

        /// <summary>assertion اختيارية: Branch | Custodian — تُطابَق مع الصندوق (صندوقُ المركزِ بلا حاملٍ هو Branch).</summary>
        [StringLength(16)]
        public string Kind { get; set; }

        public int? BranchId { get; set; }
        public int? CustodianUserId { get; set; }

        /// <summary>Cash | Bank | Wire — تُطبع على الوصل ولا تغيّر المحاسبة.</summary>
        [StringLength(20)]
        public string Method { get; set; }

        [StringLength(300)]
        public string Notes { get; set; }
    }

    /// <summary>التراجع عن تصفية: السبب يُخزَن لأن الوصل الملغى يبقى شاهداً.</summary>
    public class UndoSettlementDto
    {
        [Required]
        [StringLength(240)]
        public string Reason { get; set; }
    }

    /// <summary>طلبُ تفريغ عهدة من حاملها: المرحلة الأولى قبل العدّ والاعتماد.</summary>
    public class HandoverRequestDto
    {
        [Required]
        public int CashBoxId { get; set; }

        /// <summary>
        /// فارغٌ أو صفرٌ = تفريغُ الصندوق كلِّه كما كان قبلَ البندِ 13. رقمٌ أكبرُ من
        /// صفرٍ = تفريغٌ جزئيٌّ، وما بقيَ في العهدة يُترَكُ إلى الدورةِ القادمةِ.
        /// </summary>
        public decimal? Amount { get; set; }

        [StringLength(300)]
        public string Notes { get; set; }
    }

    /// <summary>اعتمادُ الاستلام بعد العدّ الفعلي: المبلغُ المعدود قد يخالف الكتابي عجزاً أو زيادة.</summary>
    public class ApproveHandoverDto
    {
        [Required]
        public decimal CountedAmount { get; set; }

        [StringLength(20)]
        public string Method { get; set; }

        [StringLength(300)]
        public string Notes { get; set; }
    }

    public class RejectHandoverDto
    {
        [Required]
        [StringLength(240)]
        public string Reason { get; set; }
    }

    /// <summary>سلفة/عهدة إضافية: حركةٌ واردةٌ صريحةٌ إلى عهدة الموظف مقابل ذمةٍ عليها.</summary>
    public class CustodyAdvanceDto
    {
        [Required]
        public int CashBoxId { get; set; }

        [Required]
        public decimal Amount { get; set; }

        [Required]
        [StringLength(300)]
        public string Notes { get; set; }
    }

    public class CustodyAdvanceResultDto
    {
        public int TransactionId { get; set; }
        public int CashBoxId { get; set; }
        public decimal Amount { get; set; }
        public string Currency { get; set; }
        public decimal BalanceAfter { get; set; }
    }

    public class SettlementDto
    {
        public int Id { get; set; }
        public string Number { get; set; }
        public string Kind { get; set; }
        public int? BranchId { get; set; }
        public string BranchName { get; set; }
        public int? CustodianUserId { get; set; }
        public string CustodianName { get; set; }
        public int FromCashBoxId { get; set; }
        public string FromCashBoxName { get; set; }
        public int ToCashBoxId { get; set; }
        public string ToCashBoxName { get; set; }
        public decimal Amount { get; set; }
        public string Currency { get; set; }
        public decimal BalanceBefore { get; set; }
        public decimal BalanceAfter { get; set; }
        public decimal? CountedAmount { get; set; }
        public decimal ShortageAmount { get; set; }
        public decimal SurplusAmount { get; set; }
        public int? ApprovedByUserId { get; set; }
        public string ApprovedByName { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public string Status { get; set; }
        public DateTime Date { get; set; }
        public string Method { get; set; }
        public string Notes { get; set; }
        public string CreatedByName { get; set; }
        public DateTime? UndoneAt { get; set; }
        public string UndoneBy { get; set; }
    }
}
