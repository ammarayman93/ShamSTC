using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    public class QuotationItemDto
    {
        [Required]
        public int ProductId { get; set; }

        [Range(0.001, double.MaxValue)]
        public decimal Quantity { get; set; }

        [Range(0, double.MaxValue)]
        public decimal UnitPrice { get; set; }
    }

    public class CreateQuotationDto
    {
        public int? ClientId { get; set; }

        /// <summary>لا يُؤخذ من المتصفح للمعرف المسجّل: الاسم يُقرأ من العميل نفسه.</summary>
        public string ClientName { get; set; }

        public DateTime? Date { get; set; }
        public DateTime? ValidUntil { get; set; }
        public decimal Tax { get; set; }
        public decimal Discount { get; set; }
        public int? SourceOrderId { get; set; }
        public string Notes { get; set; }

        [Required, MinLength(1)]
        public List<QuotationItemDto> Items { get; set; }
    }

    public class UpdateQuotationStatusDto
    {
        [Required]
        public string Status { get; set; }
        public string Notes { get; set; }
    }

    public class ConvertQuotationDto
    {
        public string PaymentStatus { get; set; } = "Paid";
        public decimal? PaidAmount { get; set; }
        public int? CashBoxId { get; set; }

        /// <summary>عملةُ المال المدفوع. الفاتورة تُختم بعملة مواد العرض، فلا تُختار هنا.</summary>
        public string Currency { get; set; }

        /// <summary>سعرُ يوم الدفع لعملةٍ أجنبية؛ صفرٌ = أحدث سعرٍ مسجَّل.</summary>
        public decimal ExchangeRate { get; set; }

        /// <summary>Cash | ShamCash | Bank | Card — القناة تقرّر أيَّ جيبٍ يَدين به.</summary>
        public string PaymentChannel { get; set; }

        public string Notes { get; set; }
    }

    public class QuotationListDto
    {
        public int Id { get; set; }
        public string Number { get; set; }
        public string ClientName { get; set; }
        public DateTime Date { get; set; }
        public DateTime? ValidUntil { get; set; }
        public decimal Total { get; set; }

        /// <summary>عملةُ أسعار العرض؛ بلاهما يُقارَن رقمٌ برقمٍ لا معنى لجمعها.</summary>
        public string Currency { get; set; }

        public string Status { get; set; }
        public int ItemsCount { get; set; }
        public string InvoiceNumber { get; set; }
    }

    public class QuotationItemViewDto
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; }
        public string ProductCode { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }

        /// <summary>المتوفر الآن — يُعرض تنبيهاً، فالتحويل هو الذي يُنقص المخزون.</summary>
        public decimal? Available { get; set; }
    }

    public class QuotationDetailDto
    {
        public int Id { get; set; }
        public string Number { get; set; }
        public int? ClientId { get; set; }
        public string ClientName { get; set; }
        public string ClientPhone { get; set; }
        public DateTime Date { get; set; }
        public DateTime? ValidUntil { get; set; }
        public decimal SubTotal { get; set; }
        public decimal Tax { get; set; }
        public decimal Discount { get; set; }
        public decimal Total { get; set; }

        /// <summary>عملةُ الأسعار المكتوبة في الأسطر، لا عملةُ المال المدفوع.</summary>
        public string Currency { get; set; }

        public string Status { get; set; }
        public string Notes { get; set; }
        public int? SourceOrderId { get; set; }
        public int? SalesInvoiceId { get; set; }
        public string InvoiceNumber { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? HandledAt { get; set; }
        public string CreatedByName { get; set; }
        public List<QuotationItemViewDto> Items { get; set; }
    }
}
