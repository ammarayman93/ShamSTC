using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    /// <summary>
    /// طلب شراء يرفعه العميل من بوابة العميل. وعاء مستقل عن التذكرة: التذكرة نصّ حرّ
    /// لا تُبنى عليها فاتورة، والطلب أسطر (مادة/كمية/سعر) يجب أن تتحوّل فاتورة بيع بنفس
    /// الأرقام التي رآها العميل لحظة الطلب.
    ///
    /// السعر يُنسخ عند الإنشاء لا عند التحويل: لو حُسب سعر المادة يوم التحويل لكان العميل
    /// يوافق على رقم ويُحاسَب على رقم آخر بعد تغيير قائمة الأسعار.
    /// </summary>
    public class ClientOrder
    {
        public int Id { get; set; }
        public string OrderNumber { get; set; }

        public int ClientId { get; set; }
        public Client Client { get; set; }

        /// <summary>New | Accepted | Converted | Rejected | Cancelled</summary>
        public string Status { get; set; } = "New";

        public decimal SubTotal { get; set; }
        public decimal Total { get; set; }

        /// <summary>null = طلب تاريخي بالليرة؛ الطلب الجديد ينسخ أسعار المواد بالدولار.</summary>
        [System.ComponentModel.DataAnnotations.MaxLength(8)]
        public string Currency { get; set; }

        /// <summary>كلمة العميل عند الطلب — تظهر له وللموظف.</summary>
        public string Notes { get; set; }

        /// <summary>ردّ الإدارة: سبب الرفض أو ملاحظة التسليم. لا يحرّره العميل.</summary>
        public string StaffNotes { get; set; }

        /// <summary>
        /// فاتورة البيع الناتجة. حذف الفاتورة يُبقي الطلب (SetNull) لأن سجلّ العميل
        /// لا يُمحى بحذف محاسبي لاحق؛ الشاشة تعرض «الفاتورة حُذفت» حين يكون الحالة
        /// مُحوَّلة وبلا رقم فاتورة.
        /// </summary>
        public int? SalesInvoiceId { get; set; }
        public SalesInvoice SalesInvoice { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? HandledAt { get; set; }

        /// <summary>موظف آخر معالجة (قبول/رفض/تحويل) — من التوكن لا من المتصفح.</summary>
        public int? HandledBy { get; set; }
        public User HandledUser { get; set; }

        public ICollection<ClientOrderItem> Items { get; set; }
    }

    public class ClientOrderItem
    {
        public int Id { get; set; }

        public int ClientOrderId { get; set; }
        public ClientOrder ClientOrder { get; set; }

        /// <summary>
        /// nullable + SetNull: «بطاقة المادة» تحذف المادة حذفاً حقيقياً إذا لم تكن عليها
        /// حركات شراء أو بيع، والطلب وحده ليس حركة بيع. بلا هذا السطر كان حذف مادة يمسح
        /// تاريخ طلب العميل أو يمنع الحذف كله.
        /// </summary>
        public int? ProductId { get; set; }
        public Product Product { get; set; }

        // نسخة لحظة الطلب: تبقى بعد تغيير الاسم أو حذف المادة
        public string ProductName { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
    }
}
