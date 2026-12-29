using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    public class SalesInvoice
    {
        public int Id { get; set; }
        public string InvoiceNumber { get; set; }

        public int? ClientId { get; set; }
        public Client Client { get; set; }
        public string ClientName { get; set; }
        public string ClientPhone { get; set; }

        public DateTime Date { get; set; } = DateTime.Now;

        public decimal SubTotal { get; set; }
        public decimal Tax { get; set; }
        public decimal Discount { get; set; }
        public decimal Total { get; set; }

        /// <summary>Paid | Partial | Unpaid</summary>
        public string PaymentStatus { get; set; } = "Paid";

        /// <summary>المبلغ المدفوع بعملة الفاتورة.</summary>
        public decimal PaidAmount { get; set; }

        /// <summary>
        /// عملة الفاتورة. الدفاتر تُمسك بالليرة، فكلُّ تجميعٍ نقدي يقرأ TotalBase
        /// لا Total: فاتورةٌ بالدولار وأخرى بالليرة في عمودٍ واحد مجموعٌ بلا معنى.
        /// </summary>
        [MaxLength(8)]
        public string Currency { get; set; } = "SYP";

        /// <summary>كم تبلغ الليرة وحدةُ العملة لحظة البيع. سعرٌ محفوظ لا مستعاد:
        /// السعر الجاري يتغيّر، والفاتورة يجب أن تُقرأ بما قُوّمت به يوم وُقّعت.</summary>
        public decimal ExchangeRate { get; set; } = 1m;

        /// <summary>الإجمالي بالليرة — وهو ما يدخل الدفتر والميزان.</summary>
        public decimal TotalBase { get; set; }

        /// <summary>لقطة التسوية؛ null في الفواتير التاريخية التي سبقت فصل العملتين.</summary>
        [MaxLength(8)]
        public string SettlementCurrency { get; set; }
        public decimal? SettlementRate { get; set; }
        public decimal? SettlementAmount { get; set; }

        /// <summary>Cash | ShamCash | Bank | Card: أين وقع القبض، لا كم.</summary>
        [MaxLength(20)]
        public string PaymentChannel { get; set; } = "Cash";

        /// <summary>مرجع الدفع الإلكتروني (رقم عملية الشام كاش أو رقم التحويل).</summary>
        [MaxLength(80)]
        public string PaymentReference { get; set; }

        /// <summary>افتراضي: صندوق المبيعات SALES</summary>
        public int? CashBoxId { get; set; }
        public CashBox CashBox { get; set; }

        /// <summary>المستودع الذي خرجت منه البضاعة. null = المستودع الرئيسي.</summary>
        public int? WarehouseId { get; set; }
        public Warehouse Warehouse { get; set; }

        /// <summary>
        /// المركز الذي وقع فيه البيع. وسمٌ صريح لا اشتقاق من العميل: فاتورةٌ نقدية
        /// لشارٍ بلا حساب، وفاتورة عميل نُقل لاحقاً إلى مركز آخر — في الحالتين البيع
        /// بقي حيث وقع. الوسم يتم لحظة الإنشاء من الفرع المُختار أو صندوقه أو مستودعه.
        /// </summary>
        public int? BranchId { get; set; }
        public Branch Branch { get; set; }

        public string Notes { get; set; }

        /// <summary>
        /// حالةُ قيدِ التكلفةِ: Confirmed (كلُّ سطرٍ بمُكلِّفٍ وقيدُهُ في الدفترِ)،
        /// CostPending (سطرٌ بلا تكلفةٍ مدوَّنةٍ فالربحُ ناقصُ شاهدٍ)، JournalPending
        /// (الفاتورةُ صحَّ والقيدُ تعذَّرَ — مالٌ خرجَ من الرفِّ بلا دفترٍ). الفراغُ في
        /// القديمةِ يعني «لم تُسألْ»، فلا تُعادُ كتابتُها ولم تُعلَمْ مُخالفةً.
        /// </summary>
        [MaxLength(16)]
        public string CostingStatus { get; set; }

        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public ICollection<SalesInvoiceItem> Items { get; set; }
    }

    public class SalesInvoiceItem
    {
        public int Id { get; set; }
        public int SalesInvoiceId { get; set; }
        public SalesInvoice SalesInvoice { get; set; }

        public int ProductId { get; set; }
        public Product Product { get; set; }

        public string ProductName { get; set; }
        public string ProductCode { get; set; }

        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }

        /// <summary>
        /// سعرُ الليرة لحظةَ التوقيعِ على هذا السطرِ وحدَه. الرأسُ يحفظُ سعرَهُ منذُ فصلِ
        /// العملتين، لكنَّ بطاقتَينِ على عملةٍ واحدةٍ في مستندٍ واحدٍ تتقاسَمانِ رقماً واحداً
        /// في الرأسِ لا لقطةَ لكلِّ واحدةٍ منهما؛ والسطرُ ما وقّعَهُ صاحبُهُ لا ما يوازيهِ
        /// اليومُ. null = سطرٌ وُقّعَ قبلَ لقطةِ السطرِ، فلا يُخمَّنُ لهُ سعرٌ عندَ القراءةِ.
        /// </summary>
        public decimal? ExchangeRate { get; set; }

        /// <summary>سعرُ الوحدةِ بالليرة كما قُوِّمَ يومَ وُقِّعَ السطرُ، لا مجموعُهُ:
        /// المجموعُ `LineTotal` في عددِ الوحداتِ، والقيمةُ الواحديةُ وحدَها ما يدخلُ
        /// المتوسطَ المرجَّحَ. تُجمَّدُ ولا تُعادُ قيمتُها بتغيّرِ السوقِ.</summary>
        public decimal? PriceSyp { get; set; }

        /// <summary>
        /// تكلفةُ الوحدةِ بالليرة لحظةَ الخروجِ من الرفِّ. البطاقةُ تتغيَّرُ والصادرُ لا
        /// يتغيَّرُ: من قرَأَ التكلفةَ وقتَ القيدِ لا وقتَ البيعِ عدَّ بضاعةً خرجتْ بأمسِها
        /// بثمنِ اليومِ، فأرباحُ الفترةِ قراءةٌ في سوقٍ لم يقعْ فيهِ بيعٌ. null = لا تكلفةَ
        /// مؤكَّدةَ لهذا السطرِ (بطاقةٌ بلا ثمنِ شراءٍ)، والفراغُ يُعلَنُ ولا يُمَّلُ صفراً.
        /// </summary>
        public decimal? UnitCostSyp { get; set; }

        /// <summary>من أين جاءَ رقمُ التكلفةِ: Card = بطاقةٌ مسعَّرةٌ لحظةَ الترحيلِ،
        /// Unpriced = لا تكلفةَ مدوَّنةَ، فلا يدخلُ السطرُ قيدَ 5101 ولا يبرِّرُ ربحاً.</summary>
        [MaxLength(16)]
        public string CostSource { get; set; }

        /// <summary>
        /// يقينُ البطاقةِ لحظةَ تجميدِ الرقمِ لا يقينُها اليومَ: Confirmed ثمنٌ بمُوقِّعٍ
        /// ومستندٍ، Estimated رقمٌ بلا فاتورةٍ، Unknown بطاقةٌ لم تُسألْ قطُّ. البطاقةُ
        /// تُوسَمُ بعدَ البيعِ فتصيرُ مؤكَّدةً أو تهبطُ تقديريةً، والصادرُ لا يتغيَّرُ:
        /// من قرَأَ الوسمَ الحيَّ بدَلَ هذا أعادَ كتابةَ ربحِ ماضٍ بموافقةٍ لم تُعطَ يومَهُ.
        /// null = سطرٌ من قبلِ العمودِ أو «Unpriced» — معلَّقٌ لا مؤكَّدٌ، والفراغُ يُعلَنُ.
        /// </summary>
        [MaxLength(16)]
        public string UnitCostConfidence { get; set; }
    }
}
