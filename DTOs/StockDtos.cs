using System;
using System.Collections.Generic;

namespace ISPSystem.DTOs
{
    // ==================== المستودعات ====================

    public class WarehouseDto
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public int? BranchId { get; set; }
        public string BranchName { get; set; }
        public bool IsMain { get; set; }
        public bool IsActive { get; set; }
        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; }

        /// <summary>عدد المواد التي لها رصيد في هذا المستودع.</summary>
        public int ProductCount { get; set; }

        /// <summary>مجموع الوحدات على الرفّ — عشريةٌ لأنَّ الرفَّ يُباع بالكسرِ.</summary>
        public decimal TotalUnits { get; set; }

        /// <summary>قيمةُ المخزونِ بثمنِ الشراءِ المكتوبِ على البطاقةِ — بكلِّ ما خلفَ
        /// الرقمِ من يقينٍ أو شكّ. لا يُوقَّعُ عليهِ رقمٌ إلا معَ الخانتينِ تحتَهُ.</summary>
        public decimal StockValue { get; set; }

        /// <summary>ما لهُ ثمنٌ بمستندٍ (بطاقةٌ مُؤكَّدةٌ في سجلِّ الشاهدِ).</summary>
        public decimal StockValueConfirmed { get; set; }

        /// <summary>ما لهُ ثمنٌ مكتوبٌ ولم يُوقَّعْ بعدَ: تقديرٌ أو رقمٌ لم تسألْهُ بطاقةٌ.</summary>
        public decimal StockValuePending { get; set; }

        /// <summary>وحداتٌ على الرفِّ لا ثمنَ لبطاقتِها: لا تدخلُ «StockValue» ولا تُترَكُ
        /// بلا اسمٍ — صفرُ القيمةِ قراءةٌ «مجاناً» لم يقلْها أحدٌ.</summary>
        public decimal UnpricedUnits { get; set; }

        /// <summary>عددُ أسطرِ الرفوفِ التي لا ثمنَ لها، لا عددُ الموادِّ: المادةُ الواحدةُ
        /// على رفَّينِ سطرانِ هنا ومادةٌ واحدةٌ في عدِّ الموادِ.</summary>
        public int UnpricedLines { get; set; }

        /// <summary>
        /// عملةُ الرقم أعلاه، أو null حين يخلط الرفّ ليرةً قديمة بدولارٍ جديد فلا يكون له
        /// رقمٌ واحدٌ بعملةٍ واحدة (يُعرض حينها بليرة الدفاتر بسعر الصرف المحفوظ).
        /// </summary>
        public string StockValueCurrency { get; set; }
    }

    public class CreateWarehouseDto
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public int? BranchId { get; set; }
        public string Notes { get; set; }
    }

    public class UpdateWarehouseDto
    {
        public string Name { get; set; }
        public int? BranchId { get; set; }
        public bool? IsActive { get; set; }
        public string Notes { get; set; }
    }

    // ==================== لوحة الأرصدة ====================

    public class WarehouseQtyDto
    {
        public int WarehouseId { get; set; }
        public string WarehouseName { get; set; }
        public decimal Quantity { get; set; }
    }

    public class StockLineDto
    {
        public int ProductId { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string Unit { get; set; }
        public string Category { get; set; }
        public bool HasImage { get; set; }

        /// <summary>الكمية في بطاقة المادة — الإجمالي عبر كل المستودعات.</summary>
        public decimal Total { get; set; }

        public int? MinStockAlert { get; set; }
        public bool IsLowStock { get; set; }
        public decimal CostPrice { get; set; }
        public decimal SellPrice { get; set; }

        /// <summary>عملةُ السعرين: «USD» للمواد الجديدة، و«SYP» للبطاقات القديمة.</summary>
        public string PriceCurrency { get; set; }

        /// <summary>مجموع أرصدة المستودعات. يختلف عن Total عند انحرافٍ لم يُردَم بعد.</summary>
        public decimal Allocated { get; set; }

        public bool HasDrift { get; set; }
        public List<WarehouseQtyDto> Stocks { get; set; } = new();
    }

    // ==================== سجل الحركة ====================

    public class MovementDto
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public string ProductName { get; set; }
        public string ProductCode { get; set; }
        public string Unit { get; set; }
        public int WarehouseId { get; set; }
        public string WarehouseName { get; set; }
        public string Direction { get; set; }
        public decimal Quantity { get; set; }
        public decimal BalanceAfter { get; set; }
        public string ReferenceType { get; set; }

        /// <summary>عربي مختصر يُطبع بدل الرمز التقني.</summary>
        public string ReferenceLabel { get; set; }

        public int? ReferenceId { get; set; }
        public decimal? UnitCost { get; set; }

        /// <summary>عملةُ تكلفة الحركة: null التاريخية تُقرأ ليرة، والجديدةٌ دولار.</summary>
        public string CostCurrency { get; set; }

        public DateTime Date { get; set; }
        public string Notes { get; set; }
        public int? CreatedBy { get; set; }
        public string CreatedByName { get; set; }
    }

    /// <summary>وارد/صادر يدوي — للجرّات التالفة والعهد والهدايا، لا للفواتير.</summary>
    public class ManualStockDto
    {
        public int ProductId { get; set; }
        public int? WarehouseId { get; set; }

        /// <summary>In | Out</summary>
        public string Direction { get; set; } = "In";

        public decimal Quantity { get; set; }
        public decimal? UnitCost { get; set; }

        /// <summary>عملةُ الثمنِ المكتوبِ هنا: لا تُؤخَذُ من البطاقةِ، فإنْ ثبَتَ رقمٌ بلا
        /// عملةٍ رُفِضَت الحركةُ بدلَ أن تُقرَأَ ليرةً وهيَ دولارٌ.</summary>
        public string CostCurrency { get; set; }

        public string Notes { get; set; }
    }

    // ==================== التحويل بين المستودعات ====================

    public class TransferLineDto
    {
        public int ProductId { get; set; }
        public decimal Quantity { get; set; }
    }

    public class TransferStockDto
    {
        public int FromWarehouseId { get; set; }
        public int ToWarehouseId { get; set; }
        public List<TransferLineDto> Items { get; set; }
        public string Notes { get; set; }
    }

    public class TransferDto
    {
        public int Id { get; set; }
        public int FromWarehouseId { get; set; }
        public string FromWarehouseName { get; set; }
        public int ToWarehouseId { get; set; }
        public string ToWarehouseName { get; set; }
        public string Notes { get; set; }
        public string Status { get; set; }
        public int? CreatedBy { get; set; }
        public string CreatedByName { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UndoneAt { get; set; }
        public string UndoneBy { get; set; }

        /// <summary>عدد الأسطر المنقولة ومجموع الوحدات.</summary>
        public int LineCount { get; set; }
        public decimal TotalUnits { get; set; }
        public List<MovementDto> Movements { get; set; } = new();
    }

    // ==================== الميزان ====================

    /// <summary>مادةٌ واحدة لا يتساوى فيها رقم البطاقة مع مجموع مستودعاتها مع صافي سجلها.</summary>
    public class DriftLine
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; }

        /// <summary>الكمية في بطاقة المادة — ما تبيعه الشاشة.</summary>
        public decimal CardQuantity { get; set; }

        /// <summary>مجموع الأرصدة في المستودعات.</summary>
        public decimal Allocated { get; set; }

        /// <summary>وارد السجل ناقص صادره.</summary>
        public decimal LedgerNet { get; set; }

        public decimal StockGap { get; set; }
        public decimal LedgerGap { get; set; }
    }

    public class ReconcileReport
    {
        public int Scanned { get; set; }
        public int Drifted { get; set; }
        public int Repaired { get; set; }
        public bool Applied { get; set; }

        /// <summary>هل أُوقِف الفحص عند السقف — قد يكون وراءه انحرافٌ لم يُرَ.</summary>
        public bool CapReached { get; set; }

        public List<DriftLine> Sample { get; set; } = new();
        public string Message { get; set; }
    }

    // ==================== مطابقةُ الجردِ التاريخيةُ ====================

    /// <summary>
    /// سطرُ المطابقةِ: مادةٌ في رفٍّ بعينِهِ، وأرقامُهُ الثلاثةُ تُعرَضُ ولا تُمزَجُ —
    /// ما يقولُهُ السجلُّ، وما يقرؤُهُ الرفُّ، وما كتبَهُ العادُّ على الورقةِ.
    /// الفروقةُ رقمٌ وسببٌ مسمّى، لا صفرٌ يُسكَّتُ بهِ سؤالٌ.
    /// </summary>
    public class StockSettlementLineDto
    {
        public int ProductId { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string Unit { get; set; }

        public int WarehouseId { get; set; }
        public string WarehouseName { get; set; }

        /// <summary>واردُ السجلِّ ناقصُ صادرِهِ إلى مساءِ اليومِ المطلوبِ.</summary>
        public decimal LedgerQuantity { get; set; }

        /// <summary>رفُّ المادةِ في هذا المستودعِ عندَ مساءِ اليومِ المطلوبِ: رقمُ الصفِّ
        /// اليومَ ناقصُ ما تحرَّكَ بعدَهُ. الساعةُ واحدةٌ للمصادرِ الثلاثةِ، ومن مزَجَ
        /// «الآنَ» بـ«يومَئذٍ» قرَأَ فروقةً لا وجودَ لها.</summary>
        public decimal ShelfQuantity { get; set; }

        /// <summary>بطاقةُ المادةِ عندَ مساءِ اليومِ نفسِهِ — إجماليُ المستودعاتِ يُعرَضُ
        /// ولا يُصدَّقُ، لأنَّ البطاقةَ رقمٌ واحدٌ عن رفوفٍ عدّةٍ.</summary>
        public decimal CardQuantity { get; set; }

        /// <summary>فارغٌ = لا ورقةَ جردٍ معتمدةً تذكُرُ هذه المادةَ في هذا الرفِّ.</summary>
        public decimal? CountedQuantity { get; set; }

        public DateTime? CountDate { get; set; }
        public string CountDocumentNumber { get; set; }

        /// <summary>ما كانَ الدفترُ يقرَأُهُ عندَ مساءِ يومِ العدِّ نفسِهِ: حركاتُ ما قبلَ
        /// الورقةِ زائدَ ما نُسِبَ إليها من حركاتٍ دُخِلَتْ بعدَها. بلا هذا الرقمِ تُقارَنُ
        /// الورقةُ بساعةٍ أخرى، فتُعدُّ مبيعاتُ الأسابيعِ فروقةً وتُغلَقُ بيدٍ ضاعَفَتِ المخزونَ.</summary>
        public decimal? LedgerAtSheetDate { get; set; }

        public decimal ShelfLedgerGap { get; set; }

        /// <summary>الورقةُ ناقصَ دفترَ مساءِها، بعدَ طرحِ ما صُحِّحَ لها من تسوياتٍ:
        /// هذهِ الفروقةُ هيَ التي تنتظرُ يدًا، وتنغلقُ حينَ تُكتَبُ حركتُها.</summary>
        public decimal SheetLedgerGap { get; set; }

        /// <summary>رفٌّ زادَهُ استيرادٌ لم تُنسَبْ ورقَتَهُ: لا يُغلَقُ بحركةٍ، لأنَّ السؤالَ
        /// عن المصدرِ لا عن العدِّ — تُترَكُ سطرًا ظاهرًا حتى تُطابَقَ يدويًّا.</summary>
        public bool UnattributedImport { get; set; }

        /// <summary>وسمُ البطاقةِ (Confirmed أو Estimated أو Unknown): الرفُّ يُقيَّمُ بثمنٍ
        /// يقينُهُ يقينُ بطاقةِها، فلا يُعرَضُ مجهولُ الثمنِ قيمةً في الميزانِ.</summary>
        public string CostConfidence { get; set; }

        /// <summary>اسمُ الفروقةِ، و«لا فروقةَ» تعني تساوياً حقيقيًّا لا غيابَ بياناتٍ.</summary>
        public string Cause { get; set; }

        /// <summary>true فقط حينَ يمكن لموظفٍ أن يُغلِقَ السطرَ بحركةٍ موثَّقةٍ: بطاقةٌ
        /// معطَّلةٌ أو سطرٌ متساوٍ لا يُغلَقانِ بيدٍ، وفجوةُ يومٍ ماضٍ لا تُسَدُّ بحركةِ
        /// اليومِ — تُترَكُ تُقرَأُ في المسارِ وتُغلَقُ بورقةِ عدٍّ بتاريخِها.</summary>
        public bool Actionable { get; set; }
    }

    /// <summary>لوحةُ المطابقةِ: سطرٌ لكلِّ (مادةٍ، رفٍّ) له رقمٌ في أيِّ مصدرٍ من الثلاثةِ.</summary>
    public class StockSettlementDto
    {
        public DateTime AsOf { get; set; }

        public List<StockSettlementLineDto> Rows { get; set; } = new();

        public int GappedRows { get; set; }

        /// <summary>سطورٌ رفُّها لا يُنتِجُهُ سجلُّها: أخطرُ من الفروقةِ العدديّةِ لأنَّ
        /// شرحَ الرقمِ مفقودٌ كلّيًّا، فلا تُغلَقُ بتسويةٍ بل بتوثيقِ مصدرٍ.</summary>
        public int UnexplainedRows { get; set; }

        /// <summary>سطورٌ عليها استيرادٌ دُخِلَ بعدَ يومِ العدِّ ولم تُنسَبْ إلى ورقتهِ:
        /// لا تُغلَقُ بحركةٍ، فنسبتُها هيَ المطابقةُ اليدويّةُ الباقيةُ عملًا مستقلًّا.</summary>
        public int UnattributedRows { get; set; }

        public int CountedRows { get; set; }

        /// <summary>كميّةُ الرفوفِ مجموعةً: لا تُنطَقُ قيمةً ما دمَتِ البطاقاتُ مجهولةَ الثمنِ.</summary>
        public decimal ShelfUnits { get; set; }

        public decimal LedgerUnits { get; set; }

        /// <summary>وحداتٌ عليها فروقةٌ لم تُغلَقْ: العددُ الذي يرونَهُ قبلَ أن يُقالَ «تمَّتْ».</summary>
        public decimal GapUnits { get; set; }

        /// <summary>هل أُوقِفَ العرضُ عندَ سقفٍ — السطورُ خلفَ السقفِ لم تُعرَضْ فروقتُها.</summary>
        public bool CapReached { get; set; }
    }

    /// <summary>إغلاقُ سطرٍ واحدٍ: لا دفعةَ ولا موافقةً جملةً، فالتسويةُ قرارٌ على رفٍّ بعينِهِ.</summary>
    public class StockSettleRequestDto
    {
        public int ProductId { get; set; }
        public int WarehouseId { get; set; }

        /// <summary>ما يقرِّرُ الموظفُ أنَّ الرفَّ يحملُهُ — ولا تُشتَقُّ الشاشةُ الرقمَ من
        /// الفروقةِ المعروضةِ، لأنَّ عرضَ الفرقِ ليسَ حكماً بأنَّهُ صوابٌ. الفراغُ ليسَ صفرًا:
        /// بلا رقمٍ لا يُغلَقُ سطرٌ، وصفرٌ مكتوبٌ يدٌ تقصدُ رفًّا خاليًا.</summary>
        public decimal? CountedQuantity { get; set; }

        /// <summary>السببُ المسمّى: رقمُ ورقةِ الجردِ أو المستندُ الذي يُرفَعُ إليهِ القرارُ.
        /// بلا سببٍ لا تُغلَقُ فروقةٌ، فالسجلُّ يقرأُهُ لاحقًا شاهدًا لا زينةً.</summary>
        public string Reason { get; set; }
    }

    /// <summary>ما كتبَتْهُ التسويةُ فعليًّا: حركةٌ أو حركاتٌ قليلةٌ، أو لا شيءَ مع سببٍ مسمّى.</summary>
    public class StockSettleResultDto
    {
        public int ProductId { get; set; }
        public string Code { get; set; }
        public int WarehouseId { get; set; }
        public string WarehouseName { get; set; }

        public decimal Before { get; set; }
        public decimal After { get; set; }
        public decimal Delta { get; set; }

        /// <summary>معرّفاتُ الحركاتِ المكتوبةِ: فارغةٌ تعني «لم تُكتَبْ حركةٌ» لا «فشَلَ الطلبُ».</summary>
        public List<int> MovementIds { get; set; } = new();

        /// <summary>
        /// حالَةُ القيدِ إلى جوارِ الحركةِ: «Posted» كُتِبَ بمقابلِهِ، و«Skipped» تحرَّكَ الرفُّ
        /// وثمنُهُ مجهولٌ أو بعملةٍ لا سعرَ موثَّقاً لها، و«Failed» الحركةُ نافذةٌ والدفترُ أبى.
        /// الحالاتُ الثلاثُ تُعرَضُ على الشاشةِ، لأنَّ مخزوناً هبطَ بلا شاهدٍ في الدفترِ أوّلُ
        /// ما يسألُهُ الميزانُ ولا يجيبُهُ أحدٌ.
        /// </summary>
        public string JournalStatus { get; set; }

        public string JournalReference { get; set; }
        public decimal? JournalAmount { get; set; }

        /// <summary>
        /// العلّةُ بلسانِ الدفترِ عندَ «Skipped»: ثمنٌ غيرُ مُدوَّنٍ، أو عملةٌ بلا سعرِ صرفٍ
        /// موثَّقٍ بتاريخٍ ومصدرٍ، أو قيمةٌ صفريةٌ. الشاشةُ تقرَأُ هذا النصَّ ولا تُخمِّنُ
        /// سببَها — «الرفُّ تحرَّكَ» حقيقةٌ و«القيدُ كُتِبَ» أخرى، وأحدُهما لا يلبسُ ثوبَ الآخرِ.
        /// </summary>
        public string JournalReason { get; set; }

        public string Message { get; set; }
    }
}
