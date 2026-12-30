using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// وثيقةُ جردٍ تحملُ ما عُدَّ على الرفِّ يومَ العدِّ، لا يومَ الإدخالِ: رصيدُ 2026 دُخِّلَ
    /// في 30/11 بصيغةِ استيرادٍ، وصاحبُ العملِ يقولُ إنَّ العدَّ كانَ وقوفاً في 18/11 — قولٌ
    /// لا ورقةَ تُشهَدُ لهُ بعدَ، ومن جعلَ تاريخَ الإدخالِ تاريخَ الرصيدِ أضافَ ما بينَهما من
    /// الحركةِ إلى رصيدٍ لم يَرَهُ أحدٌ فيهِ. الوثيقةُ تُثبِتُ المصدرَ لا تُبدِّلُ الرقمَ:
    /// الحركاتُ الأصليةُ تبقى كما هي ويُربَطُ بها السطرُ، فلا يُحسَبُ رصيدٌ مرّتينِ ولا يُمحى شاهدٌ.
    /// </summary>
    public class StockCountDocument
    {
        public int Id { get; set; }

        /// <summary>رقمٌ يُطبعُ على الورقةِ ويُرفَعُ بهِ الاستشهادُ في السجلِّ.</summary>
        [MaxLength(32)]
        public string DocumentNumber { get; set; }

        /// <summary>يومُ الوقوفِ على الرفِّ. هو أساسُ كلِّ رصيدٍ لاحقٍ لا ساعةُ الإدخالِ.</summary>
        public DateTime CountDate { get; set; }

        /// <summary>ساعةُ كتابةِ الورقةِ في النظامِ — تُحفَظُ لتُفرَّقَ عن تاريخِ العدِّ.</summary>
        public DateTime EnteredAt { get; set; } = DateTime.Now;

        /// <summary>Baseline = رصيدٌ افتتاحيٌّ تاريخيٌّ يُبنى عليهِ ما بعدَهُ؛
        /// Periodic = عدٌّ دوريٌّ لا يُنشِئُ أساساً.</summary>
        [MaxLength(16)]
        public string Scope { get; set; }

        /// <summary>من أينَ جاءَ الرقمُ: ملفٌ أو نسخةٌ احتياطيةٌ أو ورقةٌ موقّعةٌ.
        /// رصيدٌ لا مصدرَ لهُ لا يُعتمَدُ، وهذا الحقلُ هو المصدرُ.</summary>
        [MaxLength(96)]
        public string SourceReference { get; set; }

        /// <summary>Draft | Approved — والاعتمادُ هو ما يُجوِّزُ نسبةَ الحركاتِ إلى الورقةِ.</summary>
        [MaxLength(16)]
        public string Status { get; set; }

        /// <summary>فارغٌ = كلُّ المستودعاتِ في ورقةٍ واحدةٍ، ورقمٌ = رفٌّ واحدٌ.</summary>
        public int? WarehouseId { get; set; }
        public Warehouse Warehouse { get; set; }

        public int? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }

        public string Notes { get; set; }

        public List<StockCountLine> Lines { get; set; } = new List<StockCountLine>();
    }

    /// <summary>
    /// سطرُ الورقةِ: مادةٌ في رفٍّ بكميةٍ عُدَّتْ. الكميةُ بكسرِها لأنَّ بالمترِ تُعدُّ
    /// ٢٫٤ لا ٢، والثمنُ إنْ لم يُدوَّنْ يبقى فارغاً: صفْرٌ مكتوبٌ يقرَأُهُ الميزانُ
    /// بضاعةً مجاناً ويُنقصُ قيمةَ الرفِّ.
    /// </summary>
    public class StockCountLine
    {
        public int Id { get; set; }

        public int StockCountDocumentId { get; set; }
        public StockCountDocument Document { get; set; }

        public int ProductId { get; set; }
        public Product Product { get; set; }

        public int WarehouseId { get; set; }
        public Warehouse Warehouse { get; set; }

        /// <summary>ما عُدَّ على الرفِّ يومَ العدِّ، موجباً.</summary>
        public decimal Quantity { get; set; }

        /// <summary>ثمنُ الوحدةِ لحظةَ العدِّ بعملةِ البطاقةِ. null = غيرُ مدوَّنٍ.</summary>
        public decimal? UnitCost { get; set; }

        /// <summary>Card | Sheet | Unpriced — من أينَ جاءَ الثمنُ، فلا يُنسَبُ رقمٌ إلى سوقٍ لم يسألْهُ.</summary>
        [MaxLength(16)]
        public string CostSource { get; set; }

        /// <summary>هل وُجِدَ للحركةِ الأصليةِ ما يُطابِقُ هذا السطرَ؟ لا يُعتمَدُ رصيدٌ
        /// مصدرُهُ مجهولٌ، والعلَمُ هو ما يقرَأُهُ سجلُّ الحركاتِ قبلَ أنْ يقولَ «تمَّ».</summary>
        public bool SourceVerified { get; set; }
    }
}
