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

        /// <summary>عملةُ السعرين على البطاقة: البطاقةُ الجديدة بالدولار (USD)، والليرة
        /// لمن يسعّر بها. لا تُقبل قيمةٌ بلا تحويلٍ صريح عند تغيير عملة بطاقةٍ قائمة.</summary>
        [StringLength(8)]
        public string PriceCurrency { get; set; }

        [Range(0, double.MaxValue)]
        public decimal Quantity { get; set; }

        public int? MinStockAlert { get; set; } = 5;

        public string Description { get; set; }

        /// <summary>منشأة معطّلة = خارج الكتالوج ومن خارج المتجر؛ الافتراضي نشطة.</summary>
        public bool? IsActive { get; set; }

        /// <summary>يقينُ الثمنِ الذي وُلدتْ بهِ البطاقةُ: الغيابُ «تقديريٌّ» لا «مؤكدةٌ»،
        /// فلا تُفتَحُ بطاقةٌ جديدةٌ بدعوى يقينٍ لم يُسألْ صاحبُها عن مستندِهِ.</summary>
        public string CostConfidence { get; set; }

        /// <summary>اسمُ الورقةِ التي نُقلَ عنها ثمنُ الافتتاحِ؛ بلاهُ تبقى التقديريةُ
        /// تقديريةً ولو كانتِ البطاقةُ حديثةَ العهدِ.</summary>
        public string CostSourceReference { get; set; }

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

        /// <summary>تغييرُ عملة البطاقة. رقمٌ ليرِيٌّ يُقرأ دولارياً بلا سعرٍ يُحوّله
        /// يخفض السعر بعشرات المرّات بصمت، فلا يُقبل إلا مع PriceConversionRate
        /// أو مع PricesRewritten تصريحاً بأن الأسعار المرسَلة مكتوبةٌ بالعملة الجديدة.</summary>
        [StringLength(8)]
        public string PriceCurrency { get; set; }

        /// <summary>كم تبلغ الليرةُ الدولار الواحد، لتحويل السعرين عند تغيير العملة.</summary>
        public decimal? PriceConversionRate { get; set; }

        /// <summary>تصريحُ المُدخِل بأن السعرين المرسَلين كُتبا أصلاً بالعملة الجديدة،
        /// فلا يُضربا في سعر صرفٍ وهو لا يحتاجانِه.</summary>
        public bool? PricesRewritten { get; set; }

        /// <summary>يدُ المُشغِّلِ تكتبُ الليرةَ. لا عمودَ ليرِيَّ على البطاقةِ (قرارُ ق١):
        /// يُحسَبُ دولارٌ بسعرِ اليومِ الذي تُعرَضُ به الليرةُ، وتُرفَعُ يدُ البطاقةِ،
        /// فلا يبقى رقمٌ ليرِيٌّ يتيمٌ فوقَ سعرِ صرفٍ تالٍ. لا يُقْبلُ مع CostPrice في
        /// الطلبِ نفسِه: رقمَانِ لحقلٍ واحدٍ يعني بطاقةً تقرأُ نصفَ ما كُتِبَ فيها.</summary>
        public decimal? CostPriceSyp { get; set; }

        /// <summary>سعرُ البيعِ كما كتبَهُ المُشغِّلُ بالليرة، ويُخزَّنُ منه دولارٌ فقط.
        /// البطاقةُ الليرِيَّةُ رقمُها هو رقمُها: لا تحويلَ ولا وسمَ على ما لا يُحسَبُ.</summary>
        public decimal? SellPriceSyp { get; set; }

        public int? MinStockAlert { get; set; }
        public string Description { get; set; }
        public bool? IsActive { get; set; }

        /// <summary>يقينُ ثمنِ الشراءِ. Confirmedُ لا يُقبَلُ بلا CostSourceReference؛
        /// Estimatedُ رقمٌ يعملُ عليهِ الدفترُ ولا يُبنى عليهِ ربحٌ نهائيٌّ؛ Unknownُ
        /// إعلانُ جهلٍ لا صفرُ قيمةٍ. غيابُ الحقلِ «لا تُبدِّلْ» لا «اجعلْها مؤكدةً»:
        /// بطاقةٌ لم تُسألْ قطُّ لا تُرقى لأنَّ طلباً مرَّ من هنا.</summary>
        public string CostConfidence { get; set; }

        /// <summary>اسمُ المستندِ الذي يقومُ عليهِ الرقمُ: رقمُ فاتورةِ شراءٍ أو ورقةُ جردٍ
        /// أو مصدرٌ مسمّىً. «مؤكدةٌ» بلا هذا الاسمِ رفضٌ لا تساهلٌ. ورقمٌ جديدٌ لا يرثُ
        /// شاهدَ الرقمِ القديمِ: من بدَّلَ الثمنَ يسمِّي مستندَ الثمنِ الجديدِ.</summary>
        public string CostSourceReference { get; set; }

        public int? InventoryAccountId { get; set; }
        public int? CostAccountId { get; set; }
        public int? RevenueAccountId { get; set; }
    }

    /// <summary>تعديل كمية يدوياً (جرد / تسوية)</summary>
    public class AdjustStockDto
    {
        /// <summary>الكمية الجديدة المطلقة أو الفرق حسب Mode</summary>
        public decimal Quantity { get; set; }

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

        /// <summary>عملةُ السعرين كما تُقرأ البطاقة: null القديم = ليرة.</summary>
        public string PriceCurrency { get; set; }

        /// <summary>تكلفةُ البطاقةِ بالليرة بسعرِ اليومِ المحفوظِ: محسوبةٌ عندَ القراءةِ
        /// لا عمودٌ على البطاقةِ ينسى ويتغيَّرُ عليهِ سعرُ السوقِ. null = بطاقةٌ دولارِيَّةٌ
        /// ولا سعرَ صرفٍ محفوظاً بعدُ — و«لا سعرَ» غيرُ «لا ثمنَ» عندَ العرضِ.</summary>
        public decimal? CostPriceSyp { get; set; }

        /// <summary>سعرُ البيعِ بالليرة كما تُقوَّمُهُ البطاقةُ الآنَ، وبلا عمودٍ مخزونٍ؛
        /// null نفسُ حالةِ CostPriceSyp.</summary>
        public decimal? SellPriceSyp { get; set; }

        /// <summary>true = ليرةُ هذه البطاقةِ كُتِبَت بيدِ مُشغِّلٍ ثم حُوِّلَت إلى
        /// دولارِها، فالعددُ المعروضُ يتحرَّكُ مع السوقِ وإنْ لم يتحرَّكْ رقمُ البطاقةِ.
        /// false = آخرُ سعرٍ كُتِبَ دولارًا صريحًا. null = لم تلمسْهُ يدٌ من قبلُ.</summary>
        public bool? PriceManualOverride { get; set; }

        /// <summary>يقينُ ثمنِ الشراءِ كما هوَ مخزوناً: Confirmed / Estimated / Unknown.
        /// null يُقرَأُ «مجهولةً» ولا يُعرَضُ فراغاً — البطاقةُ القديمةُ لم تُسألْ قطُّ.</summary>
        public string CostConfidence { get; set; }

        /// <summary>المستندُ المسمّى الذي عليه يقومُ الرقمُ (null = لا شاهدَ مُدَّعىً).</summary>
        public string CostBasis { get; set; }

        public decimal Quantity { get; set; }

        /// <summary>
        /// رصيدُ المادة على الرفّ المطلوب. يبقى null حين لم تُطلب قائمةٌ بمستودعٍ
        /// بعينه: صفرٌ بلا مستودع يعني «لا شيء في اللاشيء»، والعرضُ يفرّق بينهما.
        /// </summary>
        public decimal? WarehouseQuantity { get; set; }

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
        public decimal Quantity { get; set; }
        public bool IsActive { get; set; }

        /// <summary>true = الرقم وُلّد الآن، false = كان مسجَّلاً على البطاقة.</summary>
        public bool Generated { get; set; }

        /// <summary>true = رقم داخلي (200–299) لا اشتراك GS1، فلا يُطبَّق على سلعة مورّد.</summary>
        public bool IsInternal { get; set; }
    }
}
