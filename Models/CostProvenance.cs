using System;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// شاهدٌ على كتابةِ ثمنٍ: من كتبَ الرقمَ، ومتى، ومن أينَ جاءَ، وبأيِّ يقينٍ هوَ لهُ.
    /// البطاقةُ وحدَها لا تُخبِرُ أحداً — رقمٌ بلا كاتبٍ ولا مستندٍ يُقرأُ اليومَ «تكلفةً»
    /// ويُعكَسُ غداً ربحاً لا شاهدَ لهُ، ومن هنا جاءت أرباحُ 2026 معلّقةً: ٢٠٣ موادَ ثمنُها
    /// صفرٌ لا لأنَّ أحداً قالَ إنَّها مجاناً، بل لأنَّ لا أحدَ قالَ شيئاً.
    ///
    /// السجلُّ إضافةٌ لا بديلٌ: يحكي كلَّ كتابةٍ ولا يُلغي ما قبلَها، ومن حَذَفَ سطراً منهُ
    /// صارَ يقضِي على إثباتٍ لا على رقمٍ — لذا الربطُ بالبطاقةِ RESTRICT كسائرِ الشواهدِ.
    /// </summary>
    public class CostChangeEntry
    {
        public int Id { get; set; }

        public int ProductId { get; set; }
        public Product Product { get; set; }

        /// <summary>ما كانَ مكتوباً على البطاقةِ قبلَ هذهِ الكتابةِ.
        /// null = البطاقةُ لا تحملُ رقماً أصلاً، وصفْرُ العمودِ القديمِ «غيرُ مدوَّنٍ»
        /// لا «مجاناً» — والفرقُ بينهما هوَ الفرقُ بينَ بضاعةٍ بلا ثمنٍ وبضاعةٍ بلا قيمةٍ.</summary>
        public decimal? CostBefore { get; set; }

        /// <summary>ما كُتِبَ بعدَها، بعملةِ البطاقةِ في تلكَ اللحظةِ.</summary>
        public decimal CostAfter { get; set; }

        /// <summary>Confirmed | Estimated | Unknown — يقينُ الرقمِ بعدَ الكتابةِ، لا رقمٌ آخرُ.</summary>
        [MaxLength(16)]
        public string Confidence { get; set; }

        /// <summary>Purchase | Manual | CountSheet | Import | Reversal — أيُّ بابٍ كتبَ.</summary>
        [MaxLength(16)]
        public string Source { get; set; }

        /// <summary>المستندُ نفسُهُ: رقمُ فاتورةٍ أو ورقةِ جردٍ أو ملفٍ. «مؤكدٌ» بلا هذا
        /// الرقمِ مرفوضٌ، لأنَّ اليقينَ ادّعاءٌ يحتاجُ شاهداً لا خانَةً.</summary>
        [MaxLength(96)]
        public string SourceReference { get; set; }

        /// <summary>مَن كتبَ. الاسمُ منسوخٌ معَ الرقمِ لأنَّ حذفَ موظفٍ لاحقاً لا يسعُ أن
        /// يُمحِيَ شاهدَهُ — البطاقةُ تبقى مسؤولةً عن رقمِها بعدَ رحيلِ كاتبِها.</summary>
        public int? ActorId { get; set; }

        [MaxLength(80)]
        public string ActorName { get; set; }

        /// <summary>ساعةُ الكتابةِ لا يومُها: ثلاثُ كتاباتٍ في دقيقةٍ واحدةٍ (فاتورةٌ
        /// ثمَّ حذفٌ ثمَّ إعادةُ إدخالٍ) قصَةٌ يجبُ أن تُقرَأَ بترتيبِها.</summary>
        public DateTime At { get; set; } = DateTime.Now;

        public string Note { get; set; }
    }
}
