using System;
using System.Collections.Generic;

namespace ISPSystem.DTOs
{
    /// <summary>سطرُ فاتورةٍ داخل الذممِ: ما طُلِبَ، ما قُبِضَ، ما بقيَ، ومتى استحقَّ.</summary>
    public class ReceivableInvoiceLine
    {
        public int InvoiceId { get; set; }
        public string InvoiceNumber { get; set; }
        public DateTime Date { get; set; }
        public DateTime DueDate { get; set; }
        public decimal Total { get; set; }
        public decimal Paid { get; set; }
        public decimal Outstanding { get; set; }
        public int DaysOverdue { get; set; }
        public int Bucket { get; set; }
        public string Status { get; set; }
    }

    /// <summary>ذممُ عميلٍ واحدٍ مقسومةٌ على سلّالِ الاستحقاقِ.</summary>
    public class ReceivableClientRow
    {
        public int ClientId { get; set; }
        public string FullName { get; set; }
        public string Username { get; set; }
        public string Phone { get; set; }
        public int InvoiceCount { get; set; }
        public decimal NotDue { get; set; }
        public decimal D1To30 { get; set; }
        public decimal D31To60 { get; set; }
        public decimal D61To90 { get; set; }
        public decimal Over90 { get; set; }
        public decimal Total { get; set; }
        public int OldestDaysOverdue { get; set; }
        public DateTime? OldestDueDate { get; set; }

        /// <summary>بطاقتُها موجودةٌ: الشاشةُ لا تربطُ السطرَ بصفحةِ المشتركِ بلا بطاقةٍ تُفتَحُ.</summary>
        public bool HasClient { get; set; }

        public List<ReceivableInvoiceLine> Invoices { get; set; } = new();
    }

    /// <summary>خلاصةُ الذممِ: الأرقامُ الكبيرةُ أولاً، ثمَّ الصفوفُ المؤيِّدةُ لها.</summary>
    public class ReceivablesAging
    {
        public string Currency { get; set; }
        public DateTime AsOf { get; set; }
        public decimal NotDue { get; set; }
        public decimal D1To30 { get; set; }
        public decimal D31To60 { get; set; }
        public decimal D61To90 { get; set; }
        public decimal Over90 { get; set; }
        public decimal Total { get; set; }
        public int ClientCount { get; set; }
        public int InvoiceCount { get; set; }

        /// <summary>فواتيرُ قُبِضَ لها أكثرُ من إجماليِّها ولم تُعلَّمْ مدفوعةً: تُعرَضُ ولا تُجمَعُ.</summary>
        public int CoveredButUnmarked { get; set; }
        public decimal CoveredButUnmarkedAmount { get; set; }

        /// <summary>
        /// فواتيرُ بقيتْ بعدَ حذفِ بطاقةِ عميلِها: داخلُ المجموعِ لا خارجَهُ، وتُعلَنُ بعددِها
        /// وقيمتِها معاً لأنَّ رقمَ الفواتيرَ وحدَهُ لا يقولُ للموظفِ أيَّ ليرةٍ لا تُطالَبُ.
        /// </summary>
        public int HomelessInvoices { get; set; }
        public decimal HomelessAmount { get; set; }

        /// <summary>true حين اقتُطِعَتِ القائمةُ عندَ سقفٍ — والإجمالياتُ قبلَ القطعِ لا بعدَهُ.</summary>
        public bool Truncated { get; set; }

        /// <summary>السقفُ المستعمَلُ فعلاً: الشاشةُ تذكُرُ رقمَهُ الذي قرَّرَهُ الخادمُ، لا رقمَها هي.</summary>
        public int Limit { get; set; }

        /// <summary>فواتيرُ الاشتراكِ وحدَها؛ ذممُ البضاعةِ موقوفٌ حتى تُسمَّى أساسُ الليرةِ في PaidAmount.</summary>
        public string Scope { get; set; }
        public List<string> Excluded { get; set; } = new();

        public List<ReceivableClientRow> Rows { get; set; } = new();
    }
}
