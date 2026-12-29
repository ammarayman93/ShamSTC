using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    /// <summary>
    /// بطاقة المادة (المخزون) — تطوير Product
    /// </summary>
    public class Product
    {
        public int Id { get; set; }

        /// <summary>رمز المادة الفريد</summary>
        public string Code { get; set; }

        public string Name { get; set; }

        /// <summary>وحدة القياس: قطعة، متر، كرتون...</summary>
        public string Unit { get; set; } = "قطعة";

        public string Category { get; set; }

        public string ModelNumber { get; set; }
        public string SerialNumber { get; set; }
        public string Barcode { get; set; }

        public decimal CostPrice { get; set; }
        public decimal SellPrice { get; set; }

        /// <summary>
        /// يقينُ ثمنِ الشراءِ: Confirmedُ لها مستندٌ مسمّىً، Estimatedُ رقمٌ يُعمَلُ عليهِ ولا
        /// يُبنى عليهِ ربحٌ نهائيٌّ، Unknownُ (وكلُّ null) لا رقمَ أو رقمٌ لا يُدرى من أينَ جاءَ —
        /// وصفْرُ البطاقةِ القديمةِ مجهولٌ لا مجانٌ، فلا يُرقى بالافتراضِ ولا يُحمَلُ على صفرٍ.
        /// </summary>
        [System.ComponentModel.DataAnnotations.MaxLength(16)]
        public string CostConfidence { get; set; }

        /// <summary>اسمُ المستندِ الذي يقومُ عليهِ الرقمُ: رقمُ فاتورةِ شراءٍ، أو ورقةُ جردٍ،
        /// أو ملفُ استيرادٍ. لا يُملأُ وحدَهُ: صاحبُهُ CostConfidence، ومن كتبَ واحدَهُما
        /// دونَ الأخرى بقيَ الرقمُ بلا شاهدٍ.</summary>
        [System.ComponentModel.DataAnnotations.MaxLength(96)]
        public string CostBasis { get; set; }


        /// <summary>null = سعر قديم بالليرة؛ البضاعة الجديدة تُسعَّر بالدولار فقط.</summary>
        [System.ComponentModel.DataAnnotations.MaxLength(8)]
        public string PriceCurrency { get; set; }

        /// <summary>
        /// وسمُ اليدِ: true أنَّ مُشغِّلًا كتبَ السعرَ الليرِيَّ بيدِهِ فرُجِعَ منهُ إلى دولارٍ
        /// بسعرِ يومِهِ — فالرقمُ ليس ناتجَ ضربٍ جارٍ يُعادُ كلَّ صباحٍ. null لم تَمسّهُ يدٌ
        /// (وهو حالةُ كلِّ بطاقةٍ قبلَ #12)، وقيمةُ false أنَّ المحسوبَ يتبعُ سعرَ اليومِ.
        /// </summary>
        public bool? PriceManualOverride { get; set; }
        /// <summary>
        /// الكميةُ عشريةٌ لا صحيحةٌ: سطرُ الفاتورةِ `decimal(18,3)` من قبلُ، فلو بقيتِ
        /// البطاقةُ عدداً صحيحاً لَتَقارَبَ رقمانِ لا رقمٌ واحدٌ — ٢٫٤ مِترٍ تُباعُ وتُنقَصُ ٢.
        /// </summary>
        public decimal Quantity { get; set; }
        public int? MinStockAlert { get; set; } = 5;

        public string Description { get; set; }

        /// <summary>صورة المادة بصيغة data URL (base64) — تأتي من استيراد ShamTechPOS أو من الواجهة.</summary>
        public string Image { get; set; }

        /// <summary>ربط اختياري بحساب المخزون</summary>
        public int? InventoryAccountId { get; set; }
        public Account InventoryAccount { get; set; }

        /// <summary>حساب تكلفة المبيعات / البضاعة</summary>
        public int? CostAccountId { get; set; }
        public Account CostAccount { get; set; }

        /// <summary>حساب إيراد المبيعات</summary>
        public int? RevenueAccountId { get; set; }
        public Account RevenueAccount { get; set; }

        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }

        public ICollection<Purchase> Purchases { get; set; }
        public ICollection<Sale> Sales { get; set; }
    }
}
