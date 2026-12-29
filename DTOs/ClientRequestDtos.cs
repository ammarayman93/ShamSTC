using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    // ── بوابة العميل ──────────────────────────────────────────────────────────

    public class ClientOrderLineDto
    {
        [Required]
        public int ProductId { get; set; }

        [Range(0.001, 9999)]
        public decimal Quantity { get; set; } = 1;
    }

    /// <summary>
    /// لا سعر في الطلب: السعر يُقرأ من المادة لحظة الإنشاء ويُخزَّن في السطر. لو قَبِل
    /// الخادم سعراً من المتصفح لطلب العميل قطعة بـ 1 ل.س.
    /// </summary>
    public class CreateClientOrderDto
    {
        [Required, MinLength(1), MaxLength(50)]
        public List<ClientOrderLineDto> Items { get; set; }

        [MaxLength(1000)]
        public string Notes { get; set; }
    }

    public class CreateInstallationDto
    {
        [MaxLength(120)]
        public string ContactName { get; set; }

        [Required, MaxLength(40)]
        public string Phone { get; set; }

        [Required, MaxLength(300)]
        public string Address { get; set; }

        public DateTime? PreferredDate { get; set; }

        [Required, MinLength(10), MaxLength(1500)]
        public string Description { get; set; }
    }

    /// <summary>اختياري: يملأ ملاحظة الإلغاء بدل النص الافتراضي.</summary>
    public class CancelClientOrderDto
    {
        [MaxLength(500)]
        public string Reason { get; set; }
    }

    // ── شاشة الموظف ───────────────────────────────────────────────────────────

    public class UpdateOrderStatusDto
    {
        /// <summary>Accepted | Rejected | Cancelled — التحويل له نقطة مستقلة.</summary>
        [Required]
        public string Status { get; set; }

        [MaxLength(1000)]
        public string StaffNotes { get; set; }
    }

    public class ConvertOrderDto
    {
        /// <summary>Paid | Partial | Unpaid — نفس قيم فاتورة البيع.</summary>
        public string PaymentStatus { get; set; } = "Paid";

        public decimal? PaidAmount { get; set; }
        public int? CashBoxId { get; set; }

        /// <summary>عملةُ المال المدفوع. الفاتورة تُختم بعملة مواد الطلب، فلا تُختار هنا.</summary>
        public string Currency { get; set; }

        /// <summary>سعرُ يوم التحويل لعملةٍ أجنبية؛ صفرٌ = أحدث سعرٍ مسجَّل.</summary>
        public decimal ExchangeRate { get; set; }

        /// <summary>Cash | ShamCash | Bank | Card — القناة لا تغيّر المبلغ، بل أيَّ جيبٍ يَدين به.</summary>
        public string PaymentChannel { get; set; }

        /// <summary>رقم عمليةٍ خارجي (شام كاش/بنك) يُطبع في الفاتورة للرجوع إليه.</summary>
        [MaxLength(80)]
        public string PaymentReference { get; set; }

        [Range(0, 999999999)]
        public decimal Discount { get; set; }

        [Range(0, 999999999)]
        public decimal Tax { get; set; }

        [MaxLength(1000)]
        public string Notes { get; set; }
    }

    public class UpdateInstallationDto
    {
        /// <summary>Scheduled | Done | Cancelled</summary>
        [Required]
        public string Status { get; set; }

        public DateTime? ScheduledDate { get; set; }
        public int? AssignedTo { get; set; }

        /// <summary>
        /// فكّ الإسناد. AssignTo=null تعني «لا تغيير» — ومن يرد الإرجاع لطابور
        /// «بلا فنّي» يحتاج وصفاً صريحاً للحالة، لا قيمة غائبة.
        /// </summary>
        public bool Unassign { get; set; }

        [MaxLength(1000)]
        public string StaffNotes { get; set; }
    }

    /// <summary>مشروع تعارض المواعيد لفنّي في يومٍ واحد.</summary>
    public class InstallationSlotDto
    {
        public int Id { get; set; }
        public string RequestNumber { get; set; }
        public DateTime? ScheduledDate { get; set; }
        public string ClientName { get; set; }
        public string Address { get; set; }
    }

    public class InstallationConflictDto
    {
        public int TechId { get; set; }
        public DateTime Date { get; set; }
        public int SameDay { get; set; }
        public int SameHour { get; set; }

        /// <summary>يومٌ مثقل: التحذير لا المنع، فالفني قد ينجز أكثر من تركيب قصير.</summary>
        public bool Busy { get; set; }
        public List<InstallationSlotDto> Slots { get; set; } = new();
    }

    /// <summary>
    /// معالج التركيب من جهة الطاقم: الطلب يُنشأ باسم عميلٍ موجود، والعنوان يُسحب من
    /// ملفه لا من رأس الموظف — ومن يكتب عنواناً حرّاً في كل مرة لا يملك تقريراً لاحقاً.
    /// </summary>
    public class StaffCreateInstallationDto : CreateInstallationDto
    {
        [Range(1, int.MaxValue)]
        public int ClientId { get; set; }

        public int? AssignedTo { get; set; }
        public DateTime? ScheduledDate { get; set; }
    }

    // ── الإسقاطات: لا كيان EF يخرج للمتصفح (دورات Client → Orders → Items) ──────

    public class ClientOrderSummaryDto
    {
        public int Id { get; set; }
        public string OrderNumber { get; set; }
        public string Status { get; set; }
        public decimal Total { get; set; }

        /// <summary>عملةُ مواد الطلب: بلا عملتها يبدو الإجمالي رقماً معلّقاً.</summary>
        public string Currency { get; set; }

        public int ItemsCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? HandledAt { get; set; }
        public string InvoiceNumber { get; set; }
    }

    public class ClientOrderDetailDto
    {
        public int Id { get; set; }
        public string OrderNumber { get; set; }
        public string Status { get; set; }
        public decimal SubTotal { get; set; }
        public decimal Total { get; set; }

        /// <summary>عملةُ الأسعار المكتوبة في الأسطر، لا عملةُ المال المدفوع.</summary>
        public string Currency { get; set; }

        public string Notes { get; set; }
        public string StaffNotes { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? HandledAt { get; set; }
        public int ClientId { get; set; }
        public string ClientName { get; set; }
        public string ClientPhone { get; set; }
        public string HandledByName { get; set; }
        public string InvoiceNumber { get; set; }
        public int? SalesInvoiceId { get; set; }
        public List<ClientOrderLineViewDto> Items { get; set; }
    }

    public class ClientOrderLineViewDto
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }

        /// <summary>المتوفر لحظة العرض، ليعرف الموظف سبب تعذّر التحويل قبل أن يضغط.</summary>
        public decimal? Available { get; set; }
    }

    public class InstallationSummaryDto
    {
        public int Id { get; set; }
        public string RequestNumber { get; set; }
        public string Status { get; set; }
        public string ContactName { get; set; }
        public string Phone { get; set; }
        public string Address { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? ScheduledDate { get; set; }
        public DateTime? PreferredDate { get; set; }
        public string AssignedName { get; set; }
    }

    public class InstallationDetailDto : InstallationSummaryDto
    {
        public int ClientId { get; set; }
        public string ClientName { get; set; }
        public string Description { get; set; }
        public string StaffNotes { get; set; }
        public int? AssignedTo { get; set; }
        public DateTime? ClosedAt { get; set; }
    }
}
