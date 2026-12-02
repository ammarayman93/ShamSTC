using System;
using System.Collections.Generic;
using System.Linq;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// عملةُ الرواتب. الراتبُ يُقام بالدولار كما تُقام البضاعة، والليرةُ تبقى عملةَ
    /// الدفاتر: ما يقرؤه الميزانُ هو ليرَ الراتبِ بسعرِ لحظةِ صرفه، لا رقماً يجاور
    /// الدولارَ في العمود نفسه.
    ///
    /// راتبٌ قديمٌ لا عملةً محفوظة له يبقى ليرياً ولا يُعاد تفسيره — وسمُ ثمانمئةِ ألف
    /// ليرةٍ «دولاراً» واحداً يرفع تكلفةَ العملِ عشراتِ الآلافِ من المرّات، ولا يظهر
    /// الخطأ حتى يأتي شهرُ رواتبَ لا يصدّقه صندوق.
    /// </summary>
    public static class SalaryPricing
    {
        /// <summary>العملةُ التي يُفتح بها ملفُ موظفٍ جديد.</summary>
        public const string Default = "USD";

        /// <summary>لا عملةً محفوظة = راتبٌ قديمٌ بالليرة، لأن الليرةَ عملةُ الدفاتر.</summary>
        public static string Effective(string salaryCurrency)
        {
            var c = (salaryCurrency ?? "").Trim().ToUpperInvariant();
            return InvoiceCurrency.IsKnown(c) ? c : InvoiceCurrency.Base;
        }

        public static bool IsUsd(string salaryCurrency) =>
            string.Equals(Effective(salaryCurrency), Default, StringComparison.Ordinal);

        /// <summary>
        /// الراتبُ يُقام بالدولار أو الليرة فقط. اليورو والتركية عملتا صناديقَ لا رواتبَ
        /// دفاتر، ودخولهما يترك مسيراً لا يُقوَّم بسعرين.
        /// </summary>
        public static string EnsurePayable(string currency)
        {
            var c = InvoiceCurrency.Normalize(currency);
            if (c != Default && c != InvoiceCurrency.Base)
                throw new Exception($"الراتبُ يُقام بالدولار أو الليرة فقط، لا بـ{InvoiceCurrency.Label(c)}");
            return c;
        }

        /// <summary>
        /// عملةُ المسير تُقرأ من رواتبِ موظّفيه. جمعُ مئتي دولارٍ مع ثمانمئةِ ألفِ ليرةٍ
        /// في خانةِ الصافي الواحد يُخرِج رقماً لا في صندوقٍ ولا في دفتر.
        /// </summary>
        public static string ResolveRunCurrency(IEnumerable<string> salaryCurrencies)
        {
            var currencies = (salaryCurrencies ?? Enumerable.Empty<string>())
                .Select(Effective)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (currencies.Count == 0) return Default;
            if (currencies.Count > 1)
                throw new Exception(
                    "رواتب هؤلاء الموظفين ليست بعملةٍ واحدة (" +
                    string.Join(" و", currencies.Select(Label)) + ") — " +
                    "حوّل راتبَ الموظف من ملفه بسعرٍ صريح، أو اجعل لكل عملةٍ مسيرها");
            return currencies[0];
        }

        /// <summary>اسمٌ قصير يكفي رسالةَ خطأٍ على الشاشة.</summary>
        public static string Label(string currency) =>
            string.Equals(Effective(currency), Default, StringComparison.Ordinal) ? "دولار" : "ليرة";

        /// <summary>
        /// نقلُ راتبٍ من عملةٍ إلى أخرى بسعرٍ صريح (ليرةٌ لكل دولار). بلا رقمٍ يُحوَّل
        /// يتغيّر تفسيرُ العددِ وحده ويبقى العددُ كما هو، وهو أخطرُ ما يقع على الرواتب.
        /// </summary>
        public static decimal Convert(decimal salary, string from, string to, decimal rate)
        {
            var source = Effective(from);
            var target = Effective(to);
            if (string.Equals(source, target, StringComparison.Ordinal)) return InvoiceCurrency.Round(salary);
            if (rate <= 0m)
                throw new ArgumentException("لا سعر تحويل للراتب — أرسل سعرَ الصرف المستعمل");
            var inBase = IsUsd(source) ? salary * rate : salary;
            return InvoiceCurrency.Round(IsUsd(target) ? inBase / rate : inBase);
        }
    }
}
