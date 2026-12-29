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
}
