using System;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    public class CreateMaterialDto
    {
        [StringLength(50)]
        public string Code { get; set; }

        [Required, StringLength(200)]
        public string Name { get; set; }

        [StringLength(30)]
        public string Unit { get; set; } = "قطعة";

        [StringLength(100)]
        public string Category { get; set; }

        [StringLength(100)]
        public string ModelNumber { get; set; }

        [StringLength(100)]
        public string SerialNumber { get; set; }

        [StringLength(100)]
        public string Barcode { get; set; }

        [Range(0, double.MaxValue)]
        public decimal CostPrice { get; set; }

        [Range(0, double.MaxValue)]
        public decimal SellPrice { get; set; }

        [Range(0, int.MaxValue)]
        public int Quantity { get; set; }

        public int? MinStockAlert { get; set; } = 5;

        public string Description { get; set; }

        /// <summary>منشأة معطّلة = خارج الكتالوج ومن خارج المتجر؛ الافتراضي نشطة.</summary>
        public bool? IsActive { get; set; }

        public int? InventoryAccountId { get; set; }
        public int? CostAccountId { get; set; }
        public int? RevenueAccountId { get; set; }

        /// <summary>المستودع الذي يستقبل الرصيد الافتتاحي؛ null = الرئيسي</summary>
        public int? WarehouseId { get; set; }
    }

    public class UpdateMaterialDto
    {
        [StringLength(50)]
        public string Code { get; set; }

        [Required, StringLength(200)]
        public string Name { get; set; }

        [StringLength(30)]
        public string Unit { get; set; }

        [StringLength(100)]
        public string Category { get; set; }

        [StringLength(100)]
        public string ModelNumber { get; set; }

        [StringLength(100)]
        public string SerialNumber { get; set; }

        [StringLength(100)]
        public string Barcode { get; set; }

        public decimal? CostPrice { get; set; }
        public decimal? SellPrice { get; set; }
        public int? MinStockAlert { get; set; }
        public string Description { get; set; }
        public bool? IsActive { get; set; }

        public int? InventoryAccountId { get; set; }
        public int? CostAccountId { get; set; }
        public int? RevenueAccountId { get; set; }
    }

    /// <summary>تعديل كمية يدوياً (جرد / تسوية)</summary>
    public class AdjustStockDto
    {
        /// <summary>الكمية الجديدة المطلقة أو الفرق حسب Mode</summary>
        public int Quantity { get; set; }

        /// <summary>Set = تعيين | Add = إضافة | Subtract = طرح</summary>
        public string Mode { get; set; } = "Set";

        /// <summary>الرفّ الذي تُلمسه التسوية؛ null = المستودع الرئيسي</summary>
        public int? WarehouseId { get; set; }

        public string Notes { get; set; }
    }

    public class MaterialDto
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string Unit { get; set; }
        public string Category { get; set; }
        public string ModelNumber { get; set; }
        public string SerialNumber { get; set; }
        public string Barcode { get; set; }
        public decimal CostPrice { get; set; }
        public decimal SellPrice { get; set; }
        public int Quantity { get; set; }

        /// <summary>
        /// رصيدُ المادة على الرفّ المطلوب. يبقى null حين لم تُطلب قائمةٌ بمستودعٍ
        /// بعينه: صفرٌ بلا مستودع يعني «لا شيء في اللاشيء»، والعرضُ يفرّق بينهما.
        /// </summary>
        public int? WarehouseQuantity { get; set; }

        public int? MinStockAlert { get; set; }
        public bool IsLowStock { get; set; }
        public string Description { get; set; }

        /// <summary>
        /// الصورة تأتي كاملة في بطاقة واحدة (GET /api/materials/{id}) ولا تُحمل في
        /// القوائم: مئة مادة بصور 40 كيلوبايت تعني 4 ميغابايت في استجابة القائمة.
        /// </summary>
        public bool HasImage { get; set; }
        public string Image { get; set; }

        public int? InventoryAccountId { get; set; }
        public string InventoryAccountName { get; set; }
        public int? CostAccountId { get; set; }
        public string CostAccountName { get; set; }
        public int? RevenueAccountId { get; set; }
        public string RevenueAccountName { get; set; }
        public bool IsActive { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    /// <summary>نتيجة توليد/قراءة باركود المادة — تُطبع منها الملصقة بلا رجعة للبطاقة كاملة.</summary>
    public class MaterialBarcodeDto
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string Barcode { get; set; }
        public decimal SellPrice { get; set; }
        public int Quantity { get; set; }
        public bool IsActive { get; set; }

        /// <summary>true = الرقم وُلّد الآن، false = كان مسجَّلاً على البطاقة.</summary>
        public bool Generated { get; set; }

        /// <summary>true = رقم داخلي (200–299) لا اشتراك GS1، فلا يُطبَّق على سلعة مورّد.</summary>
        public bool IsInternal { get; set; }
    }
}
