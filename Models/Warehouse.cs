using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    /// <summary>
    /// مستودع: مكانٌ تُخزَّن فيه المواد. الفرق عن الفرع أن الفرع مكانٌ إداري
    /// (موظفون وفواتير)، أما المستودع فيحمل كميةً لكل مادة، فتتفرّع الأرقام منه.
    /// </summary>
    public class Warehouse
    {
        public int Id { get; set; }

        /// <summary>رمز قصير يُطبع على البطاقات: MAIN, BRANCH-HM…</summary>
        public string Code { get; set; }

        public string Name { get; set; }

        /// <summary>ربط اختياري بفرع، للعرض فقط: المستودع يبقى مستقلاً لو حُذف الفرع.</summary>
        public int? BranchId { get; set; }

        /// <summary>
        /// المستودع الذي تستقبله الحركات التي لا تذكر مستودعاً — وهو وحده من يُرحَّل
        /// إليه مخزون المواد الموجود قبل هذا التطوير.
        /// </summary>
        public bool IsMain { get; set; }

        public bool IsActive { get; set; } = true;

        public string Notes { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public ICollection<ProductStock> Stocks { get; set; }
    }

    /// <summary>كمية مادة داخل مستودع واحد.</summary>
    public class ProductStock
    {
        public int Id { get; set; }

        public int ProductId { get; set; }
        public Product Product { get; set; }

        public int WarehouseId { get; set; }
        public Warehouse Warehouse { get; set; }

        public decimal Quantity { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// سجل حركة المادة — لا يُحذف ولا يُعدَّل أبداً. الرصيد الحالي يُقرأ من
    /// ProductStocks، والحساب هنا للجدول: آخر رصيد لكل مستودع يُكتب في الحركة
    /// نفسها (BalanceAfter) كما في حركات الصناديق، لا احتساباً لاحقاً.
    /// </summary>
    public class MaterialMovement
    {
        public int Id { get; set; }

        public int ProductId { get; set; }
        public Product Product { get; set; }

        public int WarehouseId { get; set; }
        public Warehouse Warehouse { get; set; }

        /// <summary>In = وارد | Out = صادر</summary>
        public string Direction { get; set; }

        /// <summary>مقدارٌ موجب دائماً؛ الاتجاه هو ما يفرّقه.</summary>
        public decimal Quantity { get; set; }

        /// <summary>كمية المادة في هذا المستودع بعد الحركة.</summary>
        public decimal BalanceAfter { get; set; }

        /// <summary>
        /// Purchase, PurchaseInvoice, Sale, SalesInvoice, Adjust, Transfer,
        /// Import, Manual — ونفس المرجع يعود معاكساً عند إلغاء الوثيقة.
        /// </summary>
        public string ReferenceType { get; set; }

        public int? ReferenceId { get; set; }

        /// <summary>
        /// سطرُ الوثيقةِ صاحبِ هذه الحركةِ (سطرُ فاتورةٍ أو سطرُ استيراد). لا مرجعَ الرأسِ
        /// وحدهُ يمنعُ التكرارَ: فاتورةٌ فيها المادةُ نفسُها مرّتينَ سطرانِ لا حركةٌ واحدةٌ
        /// مكرّرة، والفاصلُ بينهما هو هذا المعرّفُ لا غير.
        /// </summary>
        public int? SourceLineId { get; set; }

        /// <summary>تكلفة الوحدة وقت الحركة، لتُقرأ قيمة المخزون لاحقاً بلا تخمين.</summary>
        public decimal? UnitCost { get; set; }

        /// <summary>null = تكلفة تاريخية بالليرة؛ لا يُعاد تقييم سجل الحركة عند التحويل.</summary>
        [System.ComponentModel.DataAnnotations.MaxLength(8)]
        public string CostCurrency { get; set; }

        public DateTime Date { get; set; } = DateTime.Now;

        public string Notes { get; set; }

        public int? CreatedBy { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// رأس تذكرة تحويل: يجمع حركتَي الصادر والوارد لنفس العملية، فيُعرف المقابل
    /// ويُتراجَع التحويل بصفٍ واحد بدل مطابقة الحركات يدوياً.
    /// </summary>
    public class MaterialTransfer
    {
        public int Id { get; set; }

        public int FromWarehouseId { get; set; }
        public Warehouse FromWarehouse { get; set; }

        public int ToWarehouseId { get; set; }
        public Warehouse ToWarehouse { get; set; }

        public string Notes { get; set; }

        /// <summary>Active | Reverted</summary>
        public string Status { get; set; } = "Active";

        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UndoneAt { get; set; }
        public string UndoneBy { get; set; }
    }
}
