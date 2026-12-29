using System;

namespace ISPSystem.Models
{
    public class Sale
    {
        public int Id { get; set; }

        public int ProductId { get; set; }
        public Product Product { get; set; }

        // للعرض السريع (بدون join)
        public string ProductName { get; set; }
        public string ModelNumber { get; set; }
        public string SerialNumber { get; set; }

        /// <summary>سطرُ الفاتورةِ والرفُّ والسجلُ رقمٌ واحدٌ بعملةٍ واحدةٍ من الكميةِ،
        /// فالكسرُ هنا ليس زينةً: ٢٫٤ تُكتبُ ٢٫٤ في الثلاثةِ أو لا يُشرَحُ فارقُها.</summary>
        public decimal Quantity { get; set; }
        public decimal UnitSellPrice { get; set; }
        public decimal Total { get; set; }

        /// <summary>null = سجل تاريخي بالليرة؛ البيع الجديد بالدولار.</summary>
        [System.ComponentModel.DataAnnotations.MaxLength(8)]
        public string Currency { get; set; }

        public int? ClientId { get; set; }
        public Client Client { get; set; }
        public string ClientName { get; set; }   // للعرض السريع

        public DateTime Date { get; set; } = DateTime.Now;
        public string Notes { get; set; }

        public int? CreatedBy { get; set; }

        /// <summary>المستودع الذي خرجت منه الكمية. null = المستودع الرئيسي.</summary>
        public int? WarehouseId { get; set; }
    }
}