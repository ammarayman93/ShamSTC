using System;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// سعرُ اليومِ الذي تُعرَضُ به الليرةُ وتُكتَبُ به: سؤالٌ واحدٌ للمسارينِ. يدٌ تُدخلُ
    /// ليرةً بسعرٍ غيرَ الذي رأَتْهُ الشاشةُ تتركُ رقمَينِ متضادَّينِ في بطاقةٍ واحدةٍ،
    /// فلو تغيَّرَ مصدرُ أحدهما تُرِكا ليُراجَعَ أثرُهُ بعدَ فواتيرَ لا تُصحَّح.
    ///
    /// اليومُ كلُّهُ سعرٌ واحدٌ لأنَّ السعرَ اليوميَّ يُخزَّنُ ظهراً: سؤالٌ باللحظةِ
    /// يتركُ البطاقةَ بلا ليرةٍ كلَّ فجرٍ قبلَ تسجيلِ صباحِها (نفسُ قاعدةِ الدفاترِ).
    /// </summary>
    public static class GoodsShelf
    {
        /// <summary>
        /// مفتاحُ السلوكِ المُعلَنُ في SettingsCatalog: «إعادةُ تقييمِ رفِّ السلعِ عندَ تغييرِ
        /// سعرِ الصرفِ». التصميمُ (ق١=أ) لا يخزِنُ ليرةً على البطاقةِ أصلاً — الليرةُ تُحسبُ
        /// عندَ القراءةِ من سعرِ اليومِ، والحركاتُ مجمَّدةٌ بسعرِ يومِها. فلو قُبِلَ المفتاحُ
        /// مُفعَّلاً وصُمِتَ عنهُ صدَّقَ المُشغِّلُ أن الرفَّ تغيَّرَ ولم يتغيَّرْ شيءٌ، لذا
        /// يُرفَضُ تسجيلُ السعرِ نفسِهِ حتى يُطفَأَ.
        /// </summary>
        public const string RateRepricingSwitchKey = "goods_auto_update_on_rate_change";

        public const string RateRepricingRefusal =
            "مفتاحُ «إعادةُ تقييمِ رفِّ السلعِ عندَ تغييرِ سعرِ الصرفِ» مُفعَّلٌ، ولا رفَّ يُعادُ " +
            "تقييمُهُ: البطاقةُ لا تخزِنُ ليرةً بل تُحسبُ عندَ القراءةِ، والفواتيرُ والحركاتُ " +
            "مجمَّدةٌ بسعرِ يومِها. أطفِئِ المفتاحَ من تبويبِ «الأسعارُ والمخزونُ» لتسجيلِ سعرٍ جديدٍ.";

        /// <summary>صفرٌ حين لا سعرَ محفوظاً — والصفرُ لا يعني «قيِّمِ الوحدةَ بواحدٍ».</summary>
        public static async Task<decimal> RateAsync(AppDbContext context)
        {
            var endOfDay = DateTime.Now.Date.AddDays(1);
            return await context.ExchangeRates.AsNoTracking()
                .Where(r => r.Currency == GoodsPricing.Default && r.EffectiveDate < endOfDay)
                .OrderByDescending(r => r.EffectiveDate)
                .Select(r => r.Rate)
                .FirstOrDefaultAsync();
        }

        /// <summary>
        /// سعرُ ذلكَ التاريخِ لتلكَ العملةِ، لا سعرُ اليومِ ولا سعرُ عملةٍ أخرى: من عَكَسَ
        /// فاتورةَ عامٍ ماضٍ بسعرِ عامٍ حاضرٍ أعادَ تقييمَ تاريخٍ بدلَ أن يعكسَ حركةً،
        /// فترجعُ الكميةُ إلى الرفِّ بتكلفةٍ لم يَرَها صاحبُها يومَ دفعَها. والصفرُ هنا
        /// «لا سجلَّ لذلكَ اليومِ»، ولا يُخمَّنُ واحدٌ ولا يُقرَضُ سوقُ الدولارِ لغيرهِ.
        /// </summary>
        public static async Task<decimal> RateOnAsync(AppDbContext context, DateTime moment, string currency)
        {
            var endOfDay = moment.Date.AddDays(1);
            return await context.ExchangeRates.AsNoTracking()
                .Where(r => r.Currency == currency && r.EffectiveDate < endOfDay)
                .OrderByDescending(r => r.EffectiveDate)
                .Select(r => r.Rate)
                .FirstOrDefaultAsync();
        }
    }
}
