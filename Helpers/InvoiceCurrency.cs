using System;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// عملة المستند وقناة دفعه. الليرة هي عملة الدفاتر: كل تقريرٍ وميزانٍ يقرآن
    /// القيدَ لا المستند، فأيُّ مستندٍ بعملةٍ أخرى يجب أن يحمل قيمتها بالليرة
    /// (TotalBase) وإلا جُمعت الليرات مع الدولارات في خانةٍ واحدة.
    /// </summary>
    public static class InvoiceCurrency
    {
        /// <summary>عملة الدفاتر.</summary>
        public const string Base = "SYP";

        /// <summary>عملاتٌ يعرفها النظام. غيرها يُرفض قبل أن يُكتب، فلا يُقبل
        /// «syr» و«S.P.» عملةً جديدة كل مرة يخطئ فيها المُدخِل.</summary>
        public static readonly string[] Known = { "SYP", "USD", "EUR", "TRY" };

        public const string Cash = "Cash";
        public const string ShamCash = "ShamCash";
        public const string Bank = "Bank";
        public const string Card = "Card";

        /// <summary>
        /// تقريبُ المال إلى أخفّ وحدةٍ نقدية (فِئتانِ عشريتان). النصفُ يصعدُ ولا يهبط:
        /// Math.Round الافتراضي يقرّب «إلى الزوجي» فيصير 1200.5 ليرةً 1200 — والدرجُ
        /// الذي يُبنى على سعرِ صرفٍ مضروبٍ يصادفُ النصفَ كل بضعة آلافٍ من الليرات،
        /// فتُجمع الفواتيرُ على مجموعٍ لا يطابق ما يدفعه الكاشيرُ في الصندوق.
        /// </summary>
        public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

        /// <summary>هل تُقبَل هذه العملة؟ الليرة مقبولة دائماً وإن غابت من القائمة.</summary>
        public static bool IsKnown(string currency)
        {
            foreach (var c in Known)
                if (string.Equals(c, currency, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>تطبيعٌ إلى الحرف الكبير المعتمد، أو إعادة السطر للمدخِل.</summary>
        public static string Normalize(string currency, string fallback = Base)
        {
            var candidate = (currency ?? "").Trim().ToUpperInvariant();
            if (candidate.Length == 0) return fallback;
            if (candidate == "SYP" || candidate == "LL" || candidate == "ليرة" || candidate == "سوري") return Base;
            if (candidate == "US$" || candidate == "US_DOLLAR") return "USD";
            if (!IsKnown(candidate))
                throw new ArgumentException(
                    $"عملة غير معروفة: {currency} — العملات المقبولة: {string.Join("، ", Known)}");
            return candidate;
        }

        /// <summary>تطبيع قناة الدفع. كلمة مجهولة تُعيد «نقداً» لأن الفاتورة تُقبل
        /// ولا تُرفض على خانةٍ وصفية، وما عدا النقود يُصحَّح من البطاقة لاحقاً.</summary>
        public static string NormalizeChannel(string channel)
        {
            var c = (channel ?? "").Trim();
            if (c.Length == 0) return Cash;
            if (string.Equals(c, ShamCash, StringComparison.OrdinalIgnoreCase) || c.Contains("شام")) return ShamCash;
            if (string.Equals(c, Bank, StringComparison.OrdinalIgnoreCase) || c.Contains("بنك") || c.Contains("تحويل")) return Bank;
            if (string.Equals(c, Card, StringComparison.OrdinalIgnoreCase) || c.Contains("بطاقة")) return Card;
            return Cash;
        }

        public static bool IsForeign(string currency) =>
            !string.Equals(Normalize(currency), Base, StringComparison.Ordinal);

        /// <summary>الحساب الذي يَحفظ قيمة هذه العملة في الدفتر: الليرة نقديّةٌ أو
        /// محفظة شام كاش، والأجنبية صندوقُ عملتها. لا يُخترع حسابٌ غير موجود.</summary>
        /// <remarks>
        /// شام كاش محفظتان لا واحدة: ما بالدولار في التطبيق لا يماثل ما بالليرة،
        /// فلو جرى الاثنتان في 1104 لَجمعَ الدفترُ دولاراً وليرةً في سطرٍ واحد
        /// ولَمَحهَ أحدٌ عن saldoٍ لا يملكه أحد. عملةُ المستند هي التي تقرر المحفظة،
        /// لا القناة وحدها.
        /// </remarks>
        public static string LedgerAccountFor(string currency, string channel)
        {
            if (NormalizeChannel(channel) == ShamCash) return ShamCashAccountFor(currency);
            return IsForeign(currency) ? ForeignAccount : BaseAccount;
        }

        /// <summary>محفظة شام كاش بحسب عملة المال: ليرةً في 1104، وكلِّ عملةٍ أخرى
        /// في 1105. لا قرارَ هنا على السعر — السعرُ قرينه في المستند.</summary>
        public static string ShamCashAccountFor(string currency) =>
            IsForeign(currency) ? ShamCashUsdAccount : ShamCashAccount;

        /// <summary>الحساب الذي يُمسكه صندوقُ المحفظة برمزِه، أو null لصندوقٍ ليس
        /// محفظة. الرمزُ هنا عنوانٌ لا حكم: الحكمُ لعملة المستند.</summary>
        public static string WalletAccountOfBox(string boxCode) => (boxCode ?? "").Trim().ToUpperInvariant() switch
        {
            "SHAMCASH" => ShamCashAccount,
            "SHAMCASH-USD" => ShamCashUsdAccount,
            _ => null
        };

        /// <summary>لا دولارَ في جيب الليرة: صندوقُ المحفظة المُنتقى يُطابَق بعملة
        /// المستند، والخطأ يُقال قبل الكتابة لا يُصحَّح بصمتٍ بعدها.</summary>
        public static void EnsureWalletBoxMatches(string boxCode, string currency)
        {
            var held = WalletAccountOfBox(boxCode);
            if (held == null) return;
            var want = ShamCashAccountFor(currency);
            if (held == want) return;
            throw new ArgumentException(
                $"صندوق «{boxCode}» يُمسك {AccountName(held)}، والمستندُ بـ{Label(currency)} — " +
                $"اختر «{BoxCodeForAccount(want)}» أو اترك الصندوق يُختار تلقائياً");
        }

        public static string AccountName(string code) => code switch
        {
            ShamCashUsdAccount => "دولار الشام كاش",
            ShamCashAccount => "ليرة الشام كاش",
            ForeignAccount => "صندوق العملات الأجنبية",
            _ => "النقدية"
        };

        public static string BoxCodeForAccount(string code) => code switch
        {
            ShamCashUsdAccount => "SHAMCASH-USD",
            ShamCashAccount => "SHAMCASH",
            _ => "CASH"
        };

        public const string BaseAccount = "1101";
        public const string ForeignAccount = "1103";
        public const string ShamCashAccount = "1104";
        public const string ShamCashUsdAccount = "1105";

        /// <summary>الاسم الذي يراه الموظّف في الواجهة.</summary>
        public static string Label(string currency) => Normalize(currency) switch
        {
            "USD" => "دولار أمريكي",
            "EUR" => "يورو",
            "TRY" => "ليرة تركية",
            _ => "ليرة سورية"
        };

        public static string ChannelLabel(string channel) => NormalizeChannel(channel) switch
        {
            ShamCash => "الشام كاش",
            Bank => "تحويل بنكي",
            Card => "بطاقة",
            _ => "نقداً"
        };

        /// <summary>اسمٌ يفرّق المحفظتين: الموظفُ الذي يرى «الشام كاش» في كشفٍ
        /// شهريٍ لا يعرف أيَّ الجيبين يُطابِق. غير الشام كاش يُسمَّى كما كان.</summary>
        public static string ChannelLabel(string channel, string currency)
        {
            if (NormalizeChannel(channel) != ShamCash) return ChannelLabel(channel);
            var cur = Normalize(currency);
            return cur == Base ? "شام كاش (ليرة)" : $"شام كاش ({Label(cur)})";
        }
    }
}
