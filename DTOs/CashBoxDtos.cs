using System;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    public class CreateCashBoxDto
    {
        [Required]
        [StringLength(20)]
        public string Code { get; set; }

        [Required]
        [StringLength(100)]
        public string Name { get; set; }

        public string Currency { get; set; } = "SYP";

        public int? AccountId { get; set; }

        public decimal OpeningBalance { get; set; }

        /// <summary>
        /// مركز الصندوق: null يبقى صندوقاً مشتركاً لا تُعرف له تصفية، وله مركزٌ يُصفّى
        /// نقدُه إلى الرئيسي.
        /// </summary>
        public int? BranchId { get; set; }

        /// <summary>عهدةُ موظّف: الصندوق في يد حامله لا في فرعٍ.</summary>
        public int? CustodianUserId { get; set; }

        /// <summary>صندوق الشركة الرئيسي — واحدٌ فقط، وهو وجهّة كل تصفية.</summary>
        public bool IsMain { get; set; }

        public string Notes { get; set; }
    }

    public class UpdateCashBoxDto
    {
        [Required]
        [StringLength(100)]
        public string Name { get; set; }

        public int? AccountId { get; set; }

        public bool IsActive { get; set; }

        /// <summary>العهدة تنتقل بيدٍ جديدة: تُحدَّث هنا لأن الموظّف قد يستقيل ويبقى
        /// الصندوق. أمّا مركزُ الصندوق فلا يُنقل، لأن التصفيات المكتوبة باسمه تُقرأ به.</summary>
        public int? CustodianUserId { get; set; }

        public bool IsMain { get; set; }

        public string Notes { get; set; }
    }

    public class CashBoxTransferDto
    {
        [Required]
        public int FromCashBoxId { get; set; }

        [Required]
        public int ToCashBoxId { get; set; }

        [Range(0.01, double.MaxValue)]
        public decimal Amount { get; set; }

        public string Notes { get; set; }
    }

    public class ManualCashMovementDto
    {
        [Required]
        public int CashBoxId { get; set; }

        /// <summary>In أو Out</summary>
        [Required]
        public string Direction { get; set; }

        [Range(0.01, double.MaxValue)]
        public decimal Amount { get; set; }

        public int? AccountId { get; set; }

        public string Notes { get; set; }
    }

    public class CashBoxDto
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string Currency { get; set; }
        public int? AccountId { get; set; }
        public string AccountName { get; set; }

        /// <summary>مركز الصندوق — null يعني مشتركاً لم يُقسَّم بعد.</summary>
        public int? BranchId { get; set; }
        public string BranchName { get; set; }
        public bool IsMain { get; set; }

        /// <summary>العهدَة في يد موظّف بعينه، لا في فرع.</summary>
        public int? CustodianUserId { get; set; }
        public string CustodianName { get; set; }

        public decimal Balance { get; set; }
        public bool IsActive { get; set; }
        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class CashBoxTransactionDto
    {
        public int Id { get; set; }
        public int CashBoxId { get; set; }
        public string CashBoxName { get; set; }
        public string Direction { get; set; }
        public decimal Amount { get; set; }
        public string Currency { get; set; }
        public string SourceCurrency { get; set; }
        public decimal? SourceAmount { get; set; }
        public decimal ExchangeRate { get; set; }
        public decimal SettlementRate { get; set; }
        public decimal BaseAmount { get; set; }
        public int? ReversesTransactionId { get; set; }
        public decimal BalanceAfter { get; set; }
        public int? AccountId { get; set; }
        public string AccountName { get; set; }
        public string ReferenceType { get; set; }
        public int? ReferenceId { get; set; }
        public DateTime Date { get; set; }
        public string Notes { get; set; }
    }
}
