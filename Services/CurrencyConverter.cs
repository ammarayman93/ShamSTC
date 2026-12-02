using System;
using ISPSystem.Helpers;

namespace ISPSystem.Services
{
    /// <summary>
    /// تحويل مبلغٍ من عملة المستند إلى عملة الدفاتر (الليرة).
    /// لا يُختصر هذا في قسمةٍ وناتج في كلِّ خدمة: تقريبُ الليرة يُقرَّر مرةً واحدة،
    /// والسعرُ المحفوظ لحظة البيع لا السعر الجاري — فإعادة تقييمٍ لاحقةٍ للميزان
    /// لا يجوز أن تعيد كتابة ما قُوّمت به فاتورةٌ يوم وقّعت.
    /// </summary>
    public readonly struct MoneyInBase
    {
        public MoneyInBase(decimal amount, decimal rate, decimal baseAmount, string currency)
        {
            Amount = amount;
            Rate = rate;
            BaseAmount = baseAmount;
            Currency = currency;
        }

        /// <summary>المبلغ بعملة المستند.</summary>
        public decimal Amount { get; }

        /// <summary>كم تبلغ الليرة وحدةُ العملة؛ 1 لليرة نفسها.</summary>
        public decimal Rate { get; }

        /// <summary>المبلغ بالليرة — وهو ما يُرحَّل إلى الدفتر.</summary>
        public decimal BaseAmount { get; }

        public string Currency { get; }

        public bool IsForeign => InvoiceCurrency.IsForeign(Currency);
    }

    public static class CurrencyConverter
    {
        /// <summary>
        /// تقييمُ مبلغٍ بعملة المستند إلى الليرة. السعرُ الصفريُّ على عملةٍ أجنبية
        /// رفضٌ لا تجاهل: دولارٌ بـ 1 ليرة يعني أن المُدخِل نسي السعر، والنتيجةُ
        /// قيدٌ بأقلَّ من قيمته بعشرات المرّات يصمت عنه الدفتر.
        /// </summary>
        public static MoneyInBase ToBase(decimal amount, string currency, decimal rate)
        {
            var cur = InvoiceCurrency.Normalize(currency);
            if (!InvoiceCurrency.IsForeign(cur))
                return new MoneyInBase(InvoiceCurrency.Round(amount), 1m, InvoiceCurrency.Round(amount), cur);

            if (rate <= 0m)
                throw new ArgumentException(
                    $"لا سعر صرف لـ {cur} — سجّل السعر من شاشة الصناديق أو أرسله مع المستند");

            return new MoneyInBase(
                InvoiceCurrency.Round(amount), rate, InvoiceCurrency.Round(amount * rate), cur);
        }

        /// <summary>تحويل بين عملتين عبر قيمتهما بالليرة، مع تقريب الوحدات إلى منزلتين.</summary>
        public static decimal Convert(
            decimal amount, string fromCurrency, decimal fromRate,
            string toCurrency, decimal toRate)
        {
            var from = ToBase(amount, fromCurrency, fromRate);
            var to = InvoiceCurrency.Normalize(toCurrency);
            if (to == InvoiceCurrency.Base) return from.BaseAmount;
            if (toRate <= 0m)
                throw new ArgumentException(
                    $"لا سعر صرف لـ {to} — سجّل السعر من شاشة الصناديق أو أرسله مع الحركة");
            if (from.Currency == to) return from.Amount;

            var converted = InvoiceCurrency.Round(from.BaseAmount / toRate);
            if (converted <= 0m)
                throw new ArgumentException("المبلغ بعد التحويل أصغر من أصغر وحدة نقدية معتمدة");
            return converted;
        }
    }
}
