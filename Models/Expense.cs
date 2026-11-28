using System;

namespace ISPSystem.Models
{
    public class Expense
    {
        public int Id { get; set; }
        public decimal Amount { get; set; }
        public string Reason { get; set; }
        public string Category { get; set; } // Salaries, Rent, Equipment, Marketing, Other
        public DateTime Date { get; set; }
        public string ReferenceNumber { get; set; }
        public string ReceiptImage { get; set; }
        public string Notes { get; set; }
        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        /// <summary>صندوق الصرف — افتراضي صندوق المصاريف EXP</summary>
        public int? CashBoxId { get; set; }
        public CashBox CashBox { get; set; }

        /// <summary>حساب من دليل التكاليف/المصروفات</summary>
        public int? AccountId { get; set; }
        public Account Account { get; set; }

        /// <summary>المركز الذي دفع المصروف من صندوقه (إيجار فرع، وقود برج…).
        ///null = مصروف مركزي على المالك، فلا يُنسب لفرع ولا يدخل ميزانيته.</summary>
        public int? BranchId { get; set; }
        public Branch Branch { get; set; }
    }
}
