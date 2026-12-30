using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    public class SalesInvoiceItemDto
    {
        [Required]
        public int ProductId { get; set; }

        [Range(0.001, double.MaxValue)]
        public decimal Quantity { get; set; }

        [Range(0, double.MaxValue)]
        public decimal UnitPrice { get; set; }
    }

    public class CreateSalesInvoiceDto
    {
        public string InvoiceNumber { get; set; }
        public int? ClientId { get; set; }
        public string ClientName { get; set; }
        public string ClientPhone { get; set; }
        public DateTime? Date { get; set; }
        public decimal Tax { get; set; }
        public decimal Discount { get; set; }
        public string PaymentStatus { get; set; } = "Paid";
        public decimal? PaidAmount { get; set; }
        /// <summary>عملة أسعار البضاعة؛ الفواتير الجديدة بالدولار فقط.</summary>
        public string Currency { get; set; }
        public decimal ExchangeRate { get; set; }

        /// <summary>عملة الصندوق الذي يُسوَّى فيه المبلغ، منفصلة عن عملة الفاتورة.</summary>
        public string SettlementCurrency { get; set; }

        /// <summary>البيعُ النقديُّ بالليرة لا سعرَ تسويةٍ له: الشاشةُ تُرسِلُ فراغاً والخادمُ
        /// يأخذُ سعرَ يومِه. رقمٌ لا يقبلُ الفراغَ كان يرفضُ الفاتورةَ في بابِ الطلبِ لا في
        /// الدفترِ، فتُغلَقُ أقومُ عمليةٍ في المتجرِ بأجرأِ ما فيها.</summary>
        public decimal? SettlementRate { get; set; }
        public string PaymentChannel { get; set; }
        public string PaymentReference { get; set; }
        public int? CashBoxId { get; set; }

        /// <summary>الرفّ الذي يُصرف منه البيع؛ null = رفّ المركز ثم الرئيسي</summary>
        public int? WarehouseId { get; set; }

        /// <summary>مركز الفاتورة؛ null = مركز العميل ثم فرع الموظّف</summary>
        public int? BranchId { get; set; }

        public string Notes { get; set; }

        [Required, MinLength(1)]
        public List<SalesInvoiceItemDto> Items { get; set; }
    }

    public class SalesInvoiceListDto
    {
        public int Id { get; set; }
        public string InvoiceNumber { get; set; }
        public string ClientName { get; set; }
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

        /// <summary>هل خلَّفتِ الفاتورةُ سطراً في الدفترِ؟ الصحيحةُ تحتاجُ سبباً يُنسبُ إلى
        /// صاحبِهِ عندَ الحذفِ، والفاسدةُ مسودَةٌ تُمحُو بيدٍ واحدةٍ. ولا تُقرَأُ من حالةِ
        /// الدفعِ: فاتورةٌ غيرُ مدفوعةٍ أخرجتْ رفّاً كاملاً، وأخرى «دُفِعتْ» لم تُرحَّلْ
        /// لأنَّ قيدَها سقطَ في الطريقِ.</summary>
        public bool HasLedgerEffect { get; set; }
    }

    public class SalesInvoiceDetailDto
    {
        public int Id { get; set; }
        public string InvoiceNumber { get; set; }
        public int? ClientId { get; set; }
        public string ClientName { get; set; }
        public string ClientPhone { get; set; }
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

        /// <summary>Confirmed | CostPending | JournalPending — وnullptr معنى «لم تُسألْ»
        /// للفواتيرِ القديمةِ، فلا تُعلَمُ مُخالفةً ولم يُختَرَعْ لهُا قيدٌ.</summary>
        public string CostingStatus { get; set; }

        public DateTime CreatedAt { get; set; }
        public List<SalesInvoiceItemDetailDto> Items { get; set; }
    }

    public class SalesInvoiceItemDetailDto
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public string ProductName { get; set; }
        public string ProductCode { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }

        /// <summary>لقطةُ السطرِ: كم كانت الليرةُ يومَ وُقِّعَ هذا البندُ بالذاتِ، لا
        /// يومَ تُقرأُ الشاشةُ. null = بندٌ قبلَ لقطةِ السطرِ، ولا سعرَ لهُ يُدَّعى.</summary>
        public decimal? ExchangeRate { get; set; }

        /// <summary>سعرُ الوحدةِ بالليرة كما جُمِّدَ يومَ الفاتورةِ؛ المجموعُ الليرِيُّ
        /// يُقرأُ من الرأسِ لا من جمعِ السطورِ، لأنَّ الضريبةَ والخصمَ على الرأسِ.</summary>
        public decimal? PriceSyp { get; set; }

        /// <summary>تكلفةُ الوحدةِ بالليرة لحظةَ الخروجِ من الرفِّ — لا تكلفةُ البطاقةِ
        /// اليومَ. null = لا لقطةَ لهُ، والشاشةُ تسألُ عنها ولا تُخمِّنُ صفراً.</summary>
        public decimal? UnitCostSyp { get; set; }

        /// <summary>Card | Unpriced — من أينَ جاءَ رقمُ التكلفةِ.</summary>
        public string CostSource { get; set; }

        /// <summary>يقينُ البطاقةِ يومَ جُمِّدَ الرقمُ: Confirmed | Estimated | Unknown،
        /// وربحُ السطرِ يُقرَأُ معَهُ لا معَهُ الرقمُ وحدَهُ. null = سطرٌ من قبلِ الوسمِ أو
        /// «Unpriced» — معلَّقٌ لا مؤكَّدٌ، فلا تُعرَضُ الشاشةُ هامشَهُ ربحاً نهائياً.</summary>
        public string UnitCostConfidence { get; set; }
    }
}
