using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    public class PurchaseInvoiceItemDto
    {
        [Required]
        public int ProductId { get; set; }

        [Range(0.001, double.MaxValue)]
        public decimal Quantity { get; set; }

        [Range(0, double.MaxValue)]
        public decimal UnitCost { get; set; }
    }

    public class CreatePurchaseInvoiceDto
    {
        public string InvoiceNumber { get; set; }

        [Required]
        public string SupplierName { get; set; }

        public string SupplierPhone { get; set; }

        public DateTime? Date { get; set; }

        public decimal Tax { get; set; }
        public decimal Discount { get; set; }

        /// <summary>Paid | Partial | Unpaid</summary>
        public string PaymentStatus { get; set; } = "Paid";

        public decimal? PaidAmount { get; set; }

        /// <summary>عملة الفاتورة؛ الفواتير الجديدة بالدولار فقط.</summary>
        public string Currency { get; set; }

        /// <summary>كم تبلغ الليرة وحدةَ العملة. صفرٌ على عملة أجنبية يعني «استخدم
        /// آخر سعر مسجَّل»، لا «قيّم الدولار بالدولار».</summary>
        public decimal ExchangeRate { get; set; }

        /// <summary>عملة الصندوق الذي يُسوَّى فيه المبلغ، منفصلة عن عملة الفاتورة.</summary>
        public string SettlementCurrency { get; set; }

        /// <summary>الشراءُ النقديُّ بالليرة بلا سعرِ تسويةٍ يُرسَل: الفراغُ «استخدمْ سعرَ
        /// اليومِ» لا «رقمٌ غيرُ مقروءٍ»، فالفاتورةُ تُرفَضُ في الطلبِ لا في الدفترِ.</summary>
        public decimal? SettlementRate { get; set; }

        /// <summary>Cash | ShamCash | Bank | Card</summary>
        public string PaymentChannel { get; set; }

        /// <summary>مرجع الدفع الإلكتروني (رقم عملية الشام كاش أو رقم التحويل)</summary>
        public string PaymentReference { get; set; }

        public int? CashBoxId { get; set; }

        /// <summary>الرفّ الذي تستقبله الفاتورة؛ null = رفّ المركز ثم الرئيسي</summary>
        public int? WarehouseId { get; set; }

        /// <summary>مركز الشراء؛ null = فرع الموظّف</summary>
        public int? BranchId { get; set; }

        public string Notes { get; set; }

        [Required, MinLength(1)]
        public List<PurchaseInvoiceItemDto> Items { get; set; }
    }

    public class PurchaseInvoiceListDto
    {
        public int Id { get; set; }
        public string InvoiceNumber { get; set; }
        public string SupplierName { get; set; }
        public DateTime Date { get; set; }
        public decimal Total { get; set; }
        public decimal PaidAmount { get; set; }
        public string PaymentStatus { get; set; }
        public string Currency { get; set; }
        public decimal ExchangeRate { get; set; }
        public decimal TotalBase { get; set; }
        public string SettlementCurrency { get; set; }
        public decimal? SettlementRate { get; set; }
        public decimal? SettlementAmount { get; set; }
        public string PaymentChannel { get; set; }
        public string CashBoxName { get; set; }
        public int? BranchId { get; set; }
        public int ItemsCount { get; set; }
        public int? CreatedBy { get; set; }
        public string CreatedByName { get; set; }

        /// <summary>هل خلَّفتِ الفاتورةُ سطراً في الدفترِ؟ الصحيحةُ تحتاجُ سبباً يُنسبُ إلى
        /// صاحبِهِ عندَ الحذفِ، والفاسدةُ مسودَةٌ تُمحُو بيدٍ واحدةٍ. ولا تُقرَأُ من حالةِ
        /// الدفعِ ولا من عددِ السطورِ: أثرُ الفاتورةِ في رفٍّ وقيدٍ وصندوقٍ، لا في رأسِها.</summary>
        public bool HasLedgerEffect { get; set; }
    }

    public class PurchaseInvoiceDetailDto
    {
        public int Id { get; set; }
        public string InvoiceNumber { get; set; }
        public string SupplierName { get; set; }
        public string SupplierPhone { get; set; }
        public DateTime Date { get; set; }
        public decimal SubTotal { get; set; }
        public decimal Tax { get; set; }
        public decimal Discount { get; set; }
        public decimal Total { get; set; }
        public decimal PaidAmount { get; set; }
        public string PaymentStatus { get; set; }
        public string Currency { get; set; }
        public decimal ExchangeRate { get; set; }
        public decimal TotalBase { get; set; }
        public decimal PaidBase { get; set; }
        public string SettlementCurrency { get; set; }
        public decimal? SettlementRate { get; set; }
        public decimal? SettlementAmount { get; set; }
        public string PaymentChannel { get; set; }
        public string PaymentChannelLabel { get; set; }
        public string PaymentReference { get; set; }
        public int? CashBoxId { get; set; }
        public string CashBoxName { get; set; }
        public int? WarehouseId { get; set; }
        public string WarehouseName { get; set; }
        public int? BranchId { get; set; }
        public string Notes { get; set; }
        public int? CreatedBy { get; set; }
        public string CreatedByName { get; set; }
        public DateTime CreatedAt { get; set; }
        public List<PurchaseInvoiceItemDetailDto> Items { get; set; }
    }

    public class PurchaseInvoiceItemDetailDto
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public string ProductName { get; set; }
        public string ProductCode { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitCost { get; set; }
        public decimal LineTotal { get; set; }

        /// <summary>لقطةُ السطرِ: كم كانت الليرةُ يومَ دُفِعَت هذه الوحدةُ بالذاتِ.
        /// null = سطرٌ قبلَ لقطةِ السطرِ، ولا سعرَ لهُ يُدَّعى عندَ القراءةِ.</summary>
        public decimal? ExchangeRate { get; set; }

        /// <summary>تكلفةُ الوحدةِ بالليرة كما جُمِّدَت يومَ الشراءِ — وهيَ ما يدخلُ
        /// المتوسطَ المرجَّحَ، فلا يُعادُ حسابُها بسوقٍ متأخّرٍ.</summary>
        public decimal? PriceSyp { get; set; }
    }
}
