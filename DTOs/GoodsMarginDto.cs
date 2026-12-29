using System;
using System.Collections.Generic;

namespace ISPSystem.DTOs
{
    /// <summary>
    /// صنفٌ واحدٌ من سطورِ البيعِ على يقينِ ثمنِها: «مؤكَّدٌ» ما لهُ لقطةٌ بمستندٍ،
    /// «تقديرٌ» ما لهُ رقمٌ بلا ورقةٍ، «غيرُ مُوقَّعٍ» ما لهُ رقمٌ لم تسألْهُ بطاقةٌ
    /// قطُّ، «بلا ثمنٍ» ما خرجَ من رفٍّ لا ثمنَ لهُ. لا يُمزَجُ صنفانِ في خانةٍ.
    /// </summary>
    public class MarginClassDto
    {
        /// <summary>Confirmed | Estimated | Unverified | Unpriced.</summary>
        public string Confidence { get; set; }

        /// <summary>الاسمُ الذي تقرأُهُ الشاشةُ بالعربيةِ، فلا يُترَكُ القارئُ يخمِّنُ
        /// معنى «غيرُ مُوقَّعٍ» تحتَ رقمٍ يقرَأُهُ ربحاً.</summary>
        public string ConfidenceArabic { get; set; }

        public int Lines { get; set; }

        /// <summary>عددُ الوحداتِ في هذا الصنفِ: المجهولُ يُعلَنُ بوحداتِهِ لا يُستَرُ
        /// بصفْرٍ يقرَأُهُ القارئُ «بضاعةً مجانيةً».</summary>
        public decimal Units { get; set; }

        public decimal RevenueSyp { get; set; }

        /// <summary>صفرٌ هنا يعني «لا ثمنَ مدوَّناً» لا «ثمنُهُ صفرٌ»، ولا يدخلُ الصنفُ
        /// البلا ثمنٍ في مجموعِ التكلفةِ.</summary>
        public decimal CostSyp { get; set; }

        /// <summary>هامشُ هذا الصنفِ وحدَهُ: لا يُجمَعُ معَ غيرِهِ ليخرجَ رقمٌ واحدٌ
        /// يقرَأُهُ الميزانُ «ربحاً» وهوَ خليطُ يقينٍ وشكٍّ.</summary>
        public decimal MarginSyp { get; set; }
    }

    /// <summary>ربحُ البضاعةِ في فترةٍ، مقسوماً على يقينِ تكلفةِ كلِّ سطرٍ من سطورِها.</summary>
    public class GoodsMarginDto
    {
        public DateTime Start { get; set; }
        public DateTime End { get; set; }

        /// <summary>لا بيعَ في النطاقِ: «IsFinal» معهُ false، فلا تُقرَأُ شاشةٌ فارغةٌ
        /// «ربحاً مؤكَّداً بصفرٍ».</summary>
        public bool HasSales { get; set; }

        public int Invoices { get; set; }
        public int Lines { get; set; }

        public List<MarginClassDto> Classes { get; set; } = new List<MarginClassDto>();

        /// <summary>إيرادُ السطورِ بالليرةِ (لقطاتُها لا سعرُ اليومِ).</summary>
        public decimal RevenueSyp { get; set; }

        /// <summary>ما دخلَ 5101 من أرقامٍ لها مستندٌ فقط.</summary>
        public decimal CostConfirmedSyp { get; set; }

        /// <summary>تكلفةٌ مكتوبةٌ على سطورٍ لكنها لم تُوقَّعْ بعدَ: تقديرٌ أو رقمٌ بلا سؤالٍ.</summary>
        public decimal CostPendingSyp { get; set; }

        public decimal CostTotalSyp { get; set; }

        /// <summary>الربحُ الذي يجرؤُ التقريرُ على تسميتِهِ ربْحاً: إيرادُ المؤكَّدِ ناقصَ
        /// تكلفةَ المؤكَّدِ، ولا يدخلُهُ سطرٌ واحدٌ بلا شاهدٍ.</summary>
        public decimal MarginConfirmedSyp { get; set; }

        /// <summary>هامشٌ حسابُهُ صحيحٌ وثمنُ البضاعةِ فيهِ غيرُ موثَّقٍ: يُعرَضُ ولا
        /// يُجمَعُ معَ المؤكَّدِ.</summary>
        public decimal MarginPendingSyp { get; set; }

        /// <summary>سطرٌ لا ثمنَ لهُ: هامشُهُ مجهولٌ عدداً، فيُعلَنُ بعددِهِ ووحداتِهِ
        /// وإيرادِهِ لا يُمَّلُ برقمٍ.</summary>
        public int MarginUnknownLines { get; set; }
        public decimal MarginUnknownUnits { get; set; }
        public decimal MarginUnknownRevenueSyp { get; set; }

        /// <summary>مجموعُ رؤوسِ الفواتيرِ بالليرةِ — ما دخلَ الصندوقَ والذممَ.</summary>
        public decimal LedgerRevenueSyp { get; set; }

        /// <summary>فرقُ الرؤوسِ عن السطورِ: خصمٌ أو ضريبةٌ على الرأسِ لا تُنسَبُ لسطرٍ،
        /// تُسمَّى هنا حتى لا يبدوَ إيرادُ البضاعةِ أقلَّ من إيرادِ الدفترِ بصمتٍ.</summary>
        public decimal DocumentAdjustmentSyp { get; set; }

        /// <summary>نسبةُ الإيرادِ الذي خلفَ تكلفتَهُ مستندٌ — رقمٌ واحدٌ يقولُ للشاشةِ
        /// كم من هذا الربحِ يقينٌ.</summary>
        public decimal ConfirmedRevenueShare { get; set; }

        /// <summary>true فقط حينَ كلُّ سطرٍ في الفترةِ خرجَ بثمنٍ موقَّعٍ بمستندٍ. ما
        /// عداها قراءةٌ أوليّةٌ لا قرارٌ ماليٌّ، ولا تُعرَضُ «نهائيةً».</summary>
        public bool IsFinal { get; set; }
    }
}
