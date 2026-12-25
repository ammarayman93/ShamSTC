using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    public class PurchaseInvoice
    {
        public int Id { get; set; }
        public string InvoiceNumber { get; set; }
        public string SupplierName { get; set; }
        public string SupplierPhone { get; set; }
        public DateTime Date { get; set; } = DateTime.Now;

        public decimal SubTotal { get; set; }
        public decimal Tax { get; set; }
        public decimal Discount { get; set; }
        public decimal Total { get; set; }

        /// <summary>Paid | Partial | Unpaid</summary>
        public string PaymentStatus { get; set; } = "Paid";

        /// <summary>المبلغ المدفوع بعملة الفاتورة.</summary>
        public decimal PaidAmount { get; set; }

        /// <summary>عملة الفاتورة؛ الدفاتر تُمسك بالليرة فيُقرأ المجموع النقدي من
        /// TotalBase لا من Total — وإلا جُمعت الليرات بالدولارات في خانةٍ واحدة.</summary>
        [MaxLength(8)]
        public string Currency { get; set; } = "SYP";

        /// <summary>كم تبلغ الليرة وحدةُ العملة لحظة الدفع. سعرٌ محفوظ لا مستعاد.</summary>
        public decimal ExchangeRate { get; set; } = 1m;

        /// <summary>الإجمالي بالليرة — ما يدخل الدفتر والميزان.</summary>
        public decimal TotalBase { get; set; }

        /// <summary>لقطة التسوية؛ null في الفواتير التاريخية التي سبقت فصل العملتين.</summary>
        [MaxLength(8)]
        public string SettlementCurrency { get; set; }
        public decimal? SettlementRate { get; set; }
        public decimal? SettlementAmount { get; set; }

        /// <summary>Cash | ShamCash | Bank | Card: من أي يدٍ خرج المال.</summary>
        [MaxLength(20)]
        public string PaymentChannel { get; set; } = "Cash";

        /// <summary>مرجع الدفع الإلكتروني (رقم عملية الشام كاش أو رقم التحويل).</summary>
        [MaxLength(80)]
        public string PaymentReference { get; set; }

        /// <summary>صندوق الدفع (افتراضي: صندوق المشتريات PUR)</summary>
        public int? CashBoxId { get; set; }
        public CashBox CashBox { get; set; }

        /// <summary>المستودع الذي استقبل البضاعة. null = المستودع الرئيسي.</summary>
        public int? WarehouseId { get; set; }
        public Warehouse Warehouse { get; set; }

        /// <summary>المركز الذي اشترى ودفع. وسمٌ صريح كما في فاتورة البيع: الشراء
        /// يحرّك مخزون مركزٍ بعينه وصندوقه، لا مخزون المالك عامّة.</summary>
        public int? BranchId { get; set; }
        public Branch Branch { get; set; }

        public string Notes { get; set; }
        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public ICollection<PurchaseInvoiceItem> Items { get; set; }
    }

    public class PurchaseInvoiceItem
    {
        public int Id { get; set; }
        public int PurchaseInvoiceId { get; set; }
        public PurchaseInvoice PurchaseInvoice { get; set; }

        public int ProductId { get; set; }
        public Product Product { get; set; }

        public string ProductName { get; set; }
        public string ProductCode { get; set; }

        public decimal Quantity { get; set; }
        public decimal UnitCost { get; set; }
        public decimal LineTotal { get; set; }

        /// <summary>سعرُ الليرة لحظةَ الشراءِ على هذا السطرِ: سطرٌ ليرِيٌّ وسطَ فاتورةٍ
        /// دولارِيَّةٍ لا يُقسَمُ على سعرِ الرأسِ. null = سطرٌ قديمٌ بلا لقطةٍ، ولا يُخمَّنُ لهُ سعرٌ.</summary>
        public decimal? ExchangeRate { get; set; }

        /// <summary>تكلفةُ الوحدةِ بالليرة كما دُفِعَت يومَها، لا مجموعُ السطرِ: المجموعُ
        /// `LineTotal` في عددِ الوحداتِ. تدخلُ المتوسطَ المرجَّحَ بعملةٍ واحدةٍ ولا
        /// تُعادُ قيمتُها أبداً، لأنَّ التاريخَ لا يُعادُ تقييمُه.</summary>
        public decimal? PriceSyp { get; set; }
    }
}
