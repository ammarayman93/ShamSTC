using System;
using System.Collections.Generic;

namespace ISPSystem.DTOs
{
    /// <summary>مسردُ ما لا ثمنَ لهُ: رصيدٌ معروفُ الكميةِ مجهولُ التكلفةِ لا يُخترَعُ لهُ
    /// رقمٌ، بل يُعلَنُ هنا لأنَّ قيمةَ الرفِّ وربحَ العامِ كلاهما يُبنى عليهِ.</summary>
    public class StockCostGapDto
    {
        public int ProductId { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public decimal Quantity { get; set; }
        public int WarehouseId { get; set; }
        public string WarehouseName { get; set; }
    }

    /// <summary>سطرٌ في مسودةِ الورقةِ قبلَ أنْ يُوقَّعَ: مصدرُهُ محسوبٌ لا مُنتَجٌ،
    /// والفارقُ بينَ ما عُدَّ وما على الرفِّ الآنِ مكتوبٌ لا يُدارى.</summary>
    public class StockCountDraftLineDto
    {
        public int ProductId { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public int WarehouseId { get; set; }
        public string WarehouseName { get; set; }
        /// <summary>«لم تُعَدَّ» غيرُ «عُدَّ صفرًا»: null سطرٌ لا رقمَ عندَ صاحبِهِ فلا يدخلُ
        /// الورقةَ، و0 عددٌ رآهُ الواقفُ على الرفِّ دخولُهُ قرارٌ لا فراغٌ ملأَهُ.</summary>
        public decimal? CountedQuantity { get; set; }
        public decimal ShelfQuantity { get; set; }
        public int MovementCount { get; set; }
        public decimal? UnitCost { get; set; }
        public string CostSource { get; set; }
        public bool SourceVerified { get; set; }

        /// <summary>لماذا لم تُقبَلِ الورقةُ بعدُ — «لا حركةَ أصليةَ»، أو «الرفُّ لا يوافقُ
        /// ما عُدَّ»، أو «حركاتٌ أكثرُ من واحدةٍ لا تُنسَبُ إلى سطرٍ واحدٍ».</summary>
        public string RejectionReason { get; set; }
    }

    public class StockCountDraftDto
    {
        public DateTime CountDate { get; set; }
        public string SourceReference { get; set; }
        public List<StockCountDraftLineDto> Lines { get; set; } = new List<StockCountDraftLineDto>();
        public int VerifiedLines { get; set; }
        public int UnverifiedLines { get; set; }
        public int UnpricedLines { get; set; }

        /// <summary>كم سطراً تُرِكَ بلا عددٍ — لا صفرًا كُتِبَ لهُ. العدُّ الناقصُ المسمّى
        /// أصدقُ من عدٍّ كاملٍ مختلَعٍ، لأنَّهُ يبقى سؤالاً في الدفترِ بدلَ أن يصيرَ رفًّا فارغًا.</summary>
        public int UncountedLines { get; set; }
        public decimal TotalUnits { get; set; }

        /// <summary>حصادُ ملفِّ العدِّ حين جاؤُ: كم سطراً قرأَ المحرِّكُ، وكم لبسَ رفًّا،
        /// وكلُّ ما رُفِضَ سطرُهُ مسمّى. الأعدادُ هنا نتيجةُ قراءةٍ لا دعوى مُرسَلةٍ.</summary>
        public int FileRows { get; set; }
        public int FileApplied { get; set; }
        public List<string> FileNotes { get; set; } = new List<string>();
    }

    /// <summary>يومٌ واحدٌ من سلسلةِ الرصيدِ: ما دخلَ وما خرجَ وما بقيَ عندَ المساءِ.</summary>
    public class StockBalanceDayDto
    {
        public DateTime Date { get; set; }
        public decimal InQty { get; set; }
        public decimal OutQty { get; set; }
        public decimal Closing { get; set; }
    }

    /// <summary>جوابُ السؤالِ الذي لا يسأَلُهُ أحدٌ الآنَ: كم على الرفِّ نهايةَ يومِ العدِّ،
    /// وما الذي تحرَّكَ بعدَهُ، وكم بقيَ عندَ مساءِ كلِّ يومٍ.</summary>
    public class StockBalanceTrailDto
    {
        public int ProductId { get; set; }
        public string Code { get; set; }
        public int WarehouseId { get; set; }
        public DateTime OpeningDate { get; set; }
        public decimal OpeningQuantity { get; set; }
        public string OpeningSource { get; set; }
        public List<StockBalanceDayDto> Days { get; set; } = new List<StockBalanceDayDto>();
        public decimal ClosingQuantity { get; set; }
    }
}
