using System.Collections.Generic;

namespace ISPSystem.DTOs
{
    public class FinancialDashboardDto
    {
        // الإحصائيات الرئيسية
        public decimal TodayRevenue { get; set; }
        public decimal WeekRevenue { get; set; }
        public decimal MonthRevenue { get; set; }
        public decimal YearRevenue { get; set; }
        public decimal TotalRevenue { get; set; }

        // المصروفات
        public decimal TodayExpenses { get; set; }
        public decimal MonthExpenses { get; set; }
        public decimal TotalExpenses { get; set; }

        // الفائضُ النقديُّ: تحصيلٌ مطبوعٌ في دفترِ الدفعاتِ ناقصَ مصروفاتٍ مسجَّلةٍ.
        // لا «ربحٌ» في هذا الاسمِ: تكلفةُ البضاعةِ التي خرجتْ من الرفوفِ لا تدخلُهُ،
        // ولا ربحُ الاشتراكاتِ يُعرَفُ من هذا البابِ — فمن سمّاهُ ربحاً جمعَ دفترينِ
        // وسكِتَ عن ثالثِهِما، وهوَ ما منعتْهُ هذه الشاشةُ.
        public decimal TodaySurplus { get; set; }
        public decimal MonthSurplus { get; set; }
        public decimal TotalSurplus { get; set; }

        /// <summary>هامشُ بضاعةِ هذا الشهرِ ممّا لهُ ثمنٌ موقَّعٌ بمستندٍ — لا يدخلُهُ
        /// سطرٌ بتقديرٍ ولا بجهالةٍ، فالرقمُ هنا قرارٌ لا قراءةٌ أولى.</summary>
        public decimal MonthMarginConfirmedSyp { get; set; }

        /// <summary>هامشٌ حسابُهُ صحيحٌ وثمنُ بضاعَتِهِ لم يُوقَّعْ بعدَ: يُعرَضُ وحدهُ
        /// ولا يُجمَعُ معَ المؤكَّدِ في خانةٍ واحدةٍ تُوقَّعُ عليهِا الشاشةُ.</summary>
        public decimal MonthMarginPendingSyp { get; set; }

        /// <summary>سطورٌ بيعتْ وبطاقتُها بلا ثمنِ شراءٍ: هامشُها مجهولُ العددِ، فلا
        /// «GoodsMarginIsFinal» معها، ولا ربحٌ نهائيٌّ يُعرَضُ في غيبتِها.</summary>
        public int MonthMarginUnpricedLines { get; set; }

        /// <summary>true حينَ كلُّ سطرٍ في الشهرِ خرجَ بثمنٍ لهُ مستندٌ. false تعني أنَّ
        /// ما فوقَها قراءةٌ أوليّةٌ لا ميزانٌ، وتُعرَضُ على الشاشةِ بهذا المعنى.</summary>
        public bool GoodsMarginIsFinal { get; set; }

        // الفواتير
        public int TotalInvoices { get; set; }
        public int PaidInvoices { get; set; }
        public int UnpaidInvoices { get; set; }
        public int OverdueInvoices { get; set; }
        public decimal OverdueAmount { get; set; }

        // المدفوعات
        public int TotalPayments { get; set; }
        public decimal AveragePayment { get; set; }

        // الرسوم البيانية
        public List<MonthlyRevenueDto> MonthlyRevenue { get; set; }
        public List<CategoryExpenseDto> ExpensesByCategory { get; set; }
    }

    public class MonthlyRevenueDto
    {
        public string Month { get; set; }
        public decimal Revenue { get; set; }
        public decimal Expenses { get; set; }

        /// <summary>فائضُ الشهرِ النقديُّ (تحصيلٌ ناقصَ مصروفاتٍ) لا ربحُهُ: تكلفةُ
        /// البضاعةِ خارجَ هذا العمودِ، والاسمُ يسمّي ما في الرقمِ لا ما يُشبيهُهُ.</summary>
        public decimal Surplus { get; set; }
    }

    public class CategoryExpenseDto
    {
        public string Category { get; set; }
        public decimal Amount { get; set; }
        public int Percentage { get; set; }
    }
}