using System;
using System.Collections.Generic;
using System.Linq;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// عملة أسعار البضاعة. البضاعة تُسعَّر وتُشترى وتُباع بالدولار، والليرة تبقى عملة
    /// الدفاتر: ما يقرؤه المحاسب في كل تقريرٍ هو ليرةَ السعر بتاريخ حركته.
    ///
    /// السعر القديم الذي لا عملةً محفوظة له يبقى ليرياً ولا يُعاد تفسيره: ترميزُ عشرة
    /// آلاف ليرةٍ «دولاراً» واحدًا يُقيم مخزوناً بعشرة آلاف دولار، والخطأ لا يظهر حتى
    /// يأتي من يبيع بخسارةٍ لا يفسّرها أحد.
    /// </summary>
    public static class GoodsPricing
    {
        /// <summary>العملة التي تُفتح بها بطاقةُ مادةٍ جديدة.</summary>
        public const string Default = "USD";

        /// <summary>
        /// لا عملةً محفوظة = سعرٌ قديم بالليرة. قيمةٌ لا يعرفها النظام تُقرأ ليرةً كذلك:
        /// الليرةُ عملةُ الدفاتر، واختراعُ عملةٍ سادسة كل مرةٍ يخطئ فيها المُدخِل يُخرج
        /// رقماً لا يقرؤه ميزان.
        /// </summary>
        public static string Effective(string priceCurrency)
        {
            var c = (priceCurrency ?? "").Trim().ToUpperInvariant();
            return InvoiceCurrency.IsKnown(c) ? c : InvoiceCurrency.Base;
        }

        public static bool IsUsd(string priceCurrency) =>
            string.Equals(Effective(priceCurrency), Default, StringComparison.Ordinal);

        /// <summary>
        /// بطاقةُ المادة لا تحمل إلا عملتَي البضاعة: دولاراً أو ليرة. اليورو والتركية
        /// عملتا صناديقَ لا أسعارَ رفّ، ودخولهما يترك فاتورةً لا تُقوَّم بسعرين.
        /// </summary>
        public static string EnsurePricable(string currency)
        {
            var c = InvoiceCurrency.Normalize(currency);
            if (c != Default && c != InvoiceCurrency.Base)
                throw new Exception($"البضاعة تُسعَّر بالدولار أو الليرة فقط، لا بـ{InvoiceCurrency.Label(c)}");
            return c;
        }

        /// <summary>
        /// عملةُ المستند تُقرأ من موادّه لا من طلب المُدخِل: لو قُبل سطرٌ ليرِيُّ الرقم
        /// داخل فاتورةٍ دولارية لَجُمعت قيمتان في خانةٍ واحدة، وقرأ الدفترُ رقماً لا
        /// يساوي ما دفعه أحدٌ ولا ما خرج من الرفّ.
        /// </summary>
        public static string ResolveDocumentCurrency(IEnumerable<string> priceCurrencies)
        {
            var currencies = (priceCurrencies ?? Enumerable.Empty<string>())
                .Select(Effective)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (currencies.Count == 0) return Default;
            if (currencies.Count > 1)
                throw new Exception(
                    "أسعار مواد هذا المستند ليست بعملةٍ واحدة (" +
                    string.Join(" و", currencies.Select(Label)) + ") — " +
                    "لا تُخلط الليرة بالدولار في فاتورةٍ واحدة: فرّق المواد أو حوّل سعرها من بطاقة المادة");
            return currencies[0];
        }

        /// <summary>اسمٌ قصير يكفي رسالةَ خطأ على الشاشة.</summary>
        public static string Label(string currency) =>
            string.Equals(Effective(currency), Default, StringComparison.Ordinal) ? "دولار" : "ليرة";

        /// <summary>
        /// تحويلُ مبلغ المستند إلى ليرة الدفاتر بسعر اليوم المحفوظ. الليرة تمرّ كما هي
        /// لأن سعرها واحدٌ بحكم التعريف، فلا ضربةَ تقريبٍ زائدة على ما هو ليرة أصلاً.
        /// </summary>
        public static decimal ToBase(decimal amount, string currency, decimal rate) =>
            InvoiceCurrency.IsForeign(currency) ? InvoiceCurrency.Round(amount * rate) : InvoiceCurrency.Round(amount);

        /// <summary>
        /// نقلُ سعرٍ من عملةٍ إلى أخرى بسعرٍ صريح (ليرةٌ لكل دولار). تغييرُ العملة بلا
        /// رقمٍ يُحوَّل هو إعادةُ قراءةٍ للعدد: عشرةُ آلاف ليرة تصير عشرةَ آلاف دولار.
        /// </summary>
        public static decimal ConvertPrice(decimal price, string from, string to, decimal rate)
        {
            var source = Effective(from);
            var target = Effective(to);
            if (string.Equals(source, target, StringComparison.Ordinal)) return InvoiceCurrency.Round(price);
            if (rate <= 0m)
                throw new ArgumentException(
                    $"لا سعر تحويل لـ{Label(source)} إلى {Label(target)} — أرسل سعرَ الصرف المستعمل");
            var inBase = IsUsd(source) ? price * rate : price;
            return InvoiceCurrency.Round(IsUsd(target) ? inBase / rate : inBase);
        }

        /// <summary>
        /// سعرُ الرفِّ بالليرة كما يُقرأُ اليومَ: البطاقةُ لا تخزنُ ليرتَها، لأنَّ الليرةَ
        /// هنا نتيجةُ ضربٍ في سعرٍ يتغيَّرُ كلَّ صباحٍ، ومخزنُها يتركُ الرقمَ الذي وُقِّعَ
        /// بالأمسِ كاذباً في كلِّ قراءةٍ بعدَهُ. بطاقةٌ ليريَّةٌ (قديمةٌ بلا عملةٍ أو SYP)
        /// يمرُّ رقمُها كما هو: ضربُها في سعرِ اليومِ يُضاعِفُ ما هو ليرةٌ أصلاً.
        /// null لا صفرٌ حين لا سعرَ محفوظاً لبطاقةٍ دولارِيَّةٍ: «لا رقمَ بعدَ» غيرُ
        /// «البطاقةُ بلا ثمنٍ»، والعارضُ يفرِّقُ بينهما — فلا يُخترعُ واحدٌ ضرباً بواحدٍ.
        /// </summary>
        public static decimal? ShelfPriceLira(decimal price, string priceCurrency, decimal rate)
        {
            if (!IsUsd(priceCurrency)) return InvoiceCurrency.Round(price);
            if (rate <= 0m) return null;
            return InvoiceCurrency.Round(price * rate);
        }

        /// <summary>
        /// عكسُ سعرِ الرفِّ: يدُ المُشغِّلِ تكتبُ الليرةَ، فلا يُخزَّنُ إلا دولارٌ يُحسبُ من
        /// سعرِ اليومِ نفسِهِ الذي أرى المُشغِّلَ تلك الليرةَ. بطاقةٌ ليرِيَّةٌ رقمُها هو
        /// رقمُها بعملةِها، فلا ضربةَ تحويلٍ على ما هو ليرةٌ أصلاً. الصفرُ هنا استثناءٌ
        /// لا غيبةٌ: بلا سوقٍ محفوظٍ لا تُترجَمُ الليرةُ، والشاشةُ تسألُهُ لا البطاقةُ.
        /// </summary>
        public static decimal PriceFromLira(decimal lira, string priceCurrency, decimal rate)
        {
            if (!IsUsd(priceCurrency)) return InvoiceCurrency.Round(lira);
            if (rate <= 0m)
                throw new Exception(
                    "لا سعرَ صرفٍ مستخدمٍ لهذا اليومِ، فلا تُكتبُ ليرةٌ على بطاقةٍ دولاريّةٍ بلا سوقٍ يترجمُها");
            return ConvertPrice(lira, InvoiceCurrency.Base, Default, rate);
        }
    }
}
