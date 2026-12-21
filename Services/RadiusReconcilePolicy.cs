using System;
using System.Globalization;

namespace ISPSystem.Services
{
    /// <summary>
    /// ما تعرفُهُ اللوحةُ عن بطاقةٍ واحدةٍ وما يقرؤُهُ RADIUS عنها، مجمَّعاً في سطرٍ
    /// واحدٍ ليُحكَمَ عليهِ بلا قاعدةٍ ولا اتصالٍ: المُصالحةُ قرارٌ قبلَ أن تكونَ كتابةً.
    ///
    /// الحقولُ كلُّها مقروءةٌ لا مكتوبةٌ — هذه نسخةُ معطياتٍ لا أمرُ إصلاحٍ.
    /// </summary>
    public struct RadiusCardFacts
    {
        /// <summary>بطاقةٌ أُدمجت بغيرها وبقيت شاهداً: اسمُها مضى مع الرابحِ، فلا حقَّ لها.</summary>
        public bool IsMerged;

        /// <summary>إيقافٌ بقرار موظفٍ (حالةُ البطاقةِ موقوفةٌ) — بابٌ يُراد موصداً مهما كان التاريخُ.</summary>
        public bool IsSuspended;

        /// <summary>
        /// علامةُ «اشتراكٌ مجانيٌّ» في البطاقة. لا كاتبَ لها في RADIUS (قُرِئَ المستودعُ
        /// 2026-12-21: أربعةُ مواضعَ قراءةً في الواجهةِ والجردِ، ولا سطرٍ واحدَ يستمدُّ منها
        /// سطراً في radcheck)، فهي علامةُ فوترةٍ لا نيّةُ وصولٍ — ومن يُقفَلْ عليهِ البابُ
        /// قطعاً خطٌّ قصديٌّ، فيُبلَّغُ ولا يُمَسُّ.
        /// </summary>
        public bool HasFreeFlag;

        /// <summary>اشتراكٌ نشطٌ ينتهي في المستقبل — المرجعُ الوحيدُ لـ«ينبغي أن يدخل».</summary>
        public bool HasLiveSubscription;

        /// <summary>أبعدُ تاريخِ انتهاءٍ بين ما للاسمِ من اشتراكاتٍ حيّةٍ؛ باطلٌ إن لم يكن حيٌّ.</summary>
        public DateTime? LiveEndDate;

        /// <summary>آخرُ تجديدٍ مدفوعٍ — به تبدأُ دورةُ الحِصةِ لا بتاريخِ الاشتراكِ الأولِ.</summary>
        public DateTime? RenewedAt;

        /// <summary>قطعةُ رقيبِ الحِصصِ: رفضٌ مكتوبٌ عن قصدٍ على اشتراكٍ حيٍّ، لا انحرافٌ.</summary>
        public DateTime? QuotaCutAt;

        // ==== ما يقرؤُهُ RADIUS ====
        public bool RadiusHasRows;
        public bool RadiusHasCredentials;
        public bool RadiusRejected;
        public string RadiusExpirationRaw;
    }

    /// <summary>
    /// سياسةُ المُصالحةِ بين اللوحةِ وRADIUS: من نيّةِ البطاقةِ وحالةِ السطرِ يخرجُ حكمٌ
    /// مسمّى، والحكمُ يسمّي إصلاحَهُ أو امتناعَهُ. صيغةٌ صرفةٌ بلا قاعدةٍ ولا شبكةٍ، لأنَّ
    /// الخطأَ هنا يكتبُ Auth-Type Reject على الناسِ فلا يُختبَرُ بعدَ الوقوعِ.
    ///
    /// ثلاثةُ أحكامٍ لها يدٌ عندَ المالكِ: قفلُ بابٍ مفتوحٍ على ميتٍ، ورفعُ رفضٍ عن حيٍّ،
    /// وتصحيحُ سطرِ التاريخِ. ما عداها جردٌ لا تنفيذٌ: حسابٌ بلا كلمةِ مرورٍ لا يُختلَعُ
    /// لهُ سرٌّ، وهويةٌ بلا بطاقةٍ قرارُ حذفٍ لا أثرٌ جانبيٌّ لفحصٍ دوريٍّ.
    /// </summary>
    public static class RadiusReconcilePolicy
    {
        // ==== الأدلةُ المسمّاةُ كما تُعرَضُ على الشاشةِ وفي السجلِّ ====
        public const string Ok = "ok";

        /// <summary>البطاقةُ ميتةٌ أو موقوفةٌ والبابُ في RADIUS مفتوحٌ — مالٌ يسيلُ بلا فاتورةٍ.</summary>
        public const string OpenDoor = "open-door";

        /// <summary>البطاقةُ حيّةٌ والسطورُ موجودةٌ لكن مرفوضةٌ — مشتركٌ دفعَ وبابُهُ موصدٌ.</summary>
        public const string Blocked = "blocked";

        /// <summary>بطاقةٌ حيّةٌ لا سطرَ لها في radcheck إطلاقاً — لا يُنشَأُ سرٌّ في الخلفيةِ.</summary>
        public const string NoAccount = "no-account";

        /// <summary>أسطرٌ بلا سطرِ كلمةِ مرورٍ — لا مصادقةَ تقبلُهُ ولا تاريخَ يُصلِحُهُ.</summary>
        public const string NoCredentials = "no-credentials";

        /// <summary>سطرُ الانتهاءِ يخالفُ تاريخَ الاشتراكِ أو غابَ أو لم يُقرَأْ — القطعُ لن يقعَ في وقتِهِ.</summary>
        public const string DateStale = "date-stale";

        /// <summary>هويةٌ في RADIUS لا بطاقةَ لها في اللوحةِ — تُرى ولا تُحذَفُ.</summary>
        public const string Orphan = "orphan";

        /// <summary>قطعٌ بجوابِ رقيبِ الحِصصِ على اشتراكٍ حيٍّ — الرفضُ هنا هو الحالةُ الصحيحةُ.</summary>
        public const string QuotaHold = "quota-hold";

        /// <summary>خطٌّ بلا اشتراكٍ حيٍّ وعليهِ علامةُ «مجاني» — لا نيّةَ وصولٍ مكتوبةً، فلا يدَ.</summary>
        public const string FreeLine = "free-line";

        /// <summary>بطاقةٌ مُدمجةٌ بغيرها: شاهدٌ تاريخيٌّ، واسمُها في RADIUS قد مضى أو بقِيَ من عصرِ الدمجِ.</summary>
        public const string Witness = "witness";

        // ==== الإصلاحاتُ ====
        public const string RepairNone = "none";
        public const string RepairDisable = "disable";
        public const string RepairEnable = "enable";
        public const string RepairExpiration = "expiration";

        // ==== الأبوابُ الافتراضيةُ ====
        public const int DefaultIntervalMinutes = 60;
        public const int DefaultMaxRepairs = 20;
        public const int DefaultQuietMinutes = 10;
        public const int DefaultToleranceMinutes = 10;

        /// <summary>
        /// الحكمُ على بطاقةٍ واحدةٍ. الترتيبُ مقصودٌ: ما لا حقَّ له أولاً (شاهدٌ)، ثمَّ
        /// السطرُ الغائبُ، ثمَّ الرفضُ، ثمَّ البابُ المفتوحُ على ميتٍ — أخطرُ ما في الجردِ.
        /// </summary>
        public static string Classify(RadiusCardFacts f, int toleranceMinutes)
        {
            if (f.IsMerged) return Witness;

            var shouldAllow = f.HasLiveSubscription && !f.IsSuspended;

            // لا سطرَ في RADIUS: ميتٌّ فلا شيءَ يُغلَقُ، أو حيٌّ فلا سرَّ يُختلَعُ لهُ.
            if (!f.RadiusHasRows)
                return shouldAllow ? NoAccount : Ok;

            if (f.RadiusRejected)
            {
                if (!shouldAllow) return Ok;
                if (f.QuotaCutAt.HasValue) return QuotaHold;
                return Blocked;
            }

            // البابُ مفتوحٌ الآن: من لا نيّةَ له في الوصولِ هو الدليلُ الأخطرُ.
            if (!shouldAllow)
                return f.HasFreeFlag && !f.HasLiveSubscription ? FreeLine : OpenDoor;

            if (!f.RadiusHasCredentials) return NoCredentials;

            if (IsDateStale(f.RadiusExpirationRaw, f.LiveEndDate, ClampTolerance(toleranceMinutes)))
                return DateStale;

            return Ok;
        }

        /// <summary>
        /// الإصلاحُ المترتّبُ على الحكمِ أو لا شيءَ. القرارُ هنا لا يعرفُ الوقتَ ولا التاريخَ:
        /// متى يؤجَّلُ الإصلاحُ مسؤوليّةُ caller يملكُ ساعةَ الدورةِ وآخرَ تجديدٍ، أمّا
        /// «أيُّ يدٍ تُطلَبُ لهذا الحكمِ» فسؤالٌ ثابتٌ يُجابُ عنهِ مرّةً واحدةً ويُختبَرُ هنا.
        /// </summary>
        public static string RepairFor(string verdict)
        {
            switch (verdict)
            {
                case OpenDoor: return RepairDisable;
                case Blocked: return RepairEnable;
                case DateStale: return RepairExpiration;
                default: return RepairNone;
            }
        }

        /// <summary>حرجٌ أم ملاحظةٌ؟ الحرجُ ما يأكُلُ مالاً أو يقطعُ خدمةً؛ الباقي يُعرَضُ ولا يُنبِّهُ.</summary>
        public static bool IsCritical(string verdict)
            => verdict == OpenDoor || verdict == Blocked || verdict == NoAccount;

        /// <summary>
        /// نافذةُ الهدوءِ: تجديدٌ وقعَ في أقلَّ من quietMinutes يُترَكُ وشأنَهُ هذه الدورةَ.
        /// صفرٌ يلغي النافذةَ، ومن يلغيها يكتبُ في مُنتَصَفِ كتابةِ غيرِهِ.
        /// </summary>
        public static bool IsWithinQuiet(DateTime? renewedAt, DateTime now, int quietMinutes)
        {
            if (quietMinutes <= 0 || !renewedAt.HasValue) return false;
            var age = now - renewedAt.Value;
            return age >= TimeSpan.Zero && age.TotalMinutes < quietMinutes;
        }

        /// <summary>
        /// سطرُ الانتهاءِ كما يكتبُهُ FormatExpiration في RadiusService: يومٌ ثم اسمُ شهرٍ
        /// إنجليزيٌّ ثم سنةٌ وساعةٌ بدقيقةٍ وثانيةٍ. الصيغةُ التي لا تُقرَأُ ليست «بلا تاريخٍ»
        /// بل حزامٌ مزخرفٌ على بابٍ لا يُغلَقُ، فتحكمُ عليها المُصالحةُ stale لتستبدلَها.
        /// </summary>
        public static bool TryParseExpiration(string raw, out DateTime when)
        {
            when = default;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw.Trim();
            var eq = s.IndexOf('=');
            if (eq >= 0) s = s.Substring(eq + 1).Trim();
            return DateTime.TryParseExact(
                s,
                new[]
                {
                    "dd MMM yyyy HH:mm:ss",
                    "ddd MMM d yyyy HH:mm:ss",
                    "MMM d yyyy HH:mm:ss",
                    "yyyy-MM-dd HH:mm:ss",
                    "yyyy-MM-dd"
                },
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out when);
        }

        /// <summary>
        /// المخالفةُ دقائقِ لا ثوانٍ: MySQL قد يقرّبُ، والفرقُ بأقلَّ من التسامحِ ليسَ
        /// انحرافاً بل ضجيجاً يعيدُ كتابةَ ثلاثِ مئةِ سطرٍ كلَّ دورةٍ بلا سببٍ.
        /// </summary>
        public static bool IsDateStale(string raw, DateTime? expected, int toleranceMinutes)
        {
            if (!expected.HasValue) return false;
            if (!TryParseExpiration(raw, out var parsed)) return true;
            return Math.Abs((parsed - expected.Value).TotalMinutes) > (toleranceMinutes < 0 ? 0 : toleranceMinutes);
        }

        public static int ClampInterval(int minutes)
            => minutes < 5 ? 5 : (minutes > 1440 ? 1440 : minutes);

        /// <summary>سقفُ الإصلاحِ في الدورةِ: صفرٌ جردٌ بلا يدٍ، ولا يُترَكُ بلا حدٍّ أعلى.</summary>
        public static int ClampMaxRepairs(int n)
            => n < 0 ? 0 : (n > 500 ? 500 : n);

        public static int ClampQuietMinutes(int minutes)
            => minutes < 0 ? 0 : (minutes > 720 ? 720 : minutes);

        public static int ClampTolerance(int minutes)
            => minutes < 0 ? 0 : (minutes > 1440 ? 1440 : minutes);

        /// <summary>الجملةُ العربيةُ للحكمِ، تُقرَأُ في الشاشةِ وفي السجلِّ بلا فتحِ قاعدةٍ.</summary>
        public static string Sentence(string verdict)
        {
            switch (verdict)
            {
                case OpenDoor: return "البابُ مفتوحٌ في RADIUS واللوحةُ تقولُ منتهياً أو موقوفاً";
                case Blocked: return "الاشتراكُ حيٌّ والبطاقةُ مرفوضةٌ في RADIUS";
                case NoAccount: return "اشتراكٌ حيٌّ بلا أيِّ سطرٍ في radcheck";
                case NoCredentials: return "أسطرٌ في radcheck بلا سطرِ كلمةِ مرورٍ";
                case DateStale: return "سطرُ الانتهاءِ في RADIUS لا يطابقُ تاريخَ الاشتراكِ";
                case Orphan: return "هويةٌ في RADIUS لا بطاقةَ لها في اللوحةِ";
                case QuotaHold: return "قطعٌ برقيبِ الحِصةِ على اشتراكٍ حيٍّ — رفضٌ مقصودٌ";
                case FreeLine: return "علامةُ «اشتراكٌ مجانيٌّ» بلا اشتراكٍ حيٍّ — لا نيّةَ وصولٍ مكتوبةً";
                case Witness: return "بطاقةٌ مُدمجةٌ بغيرها — شاهدٌ لا صاحبَ حقٍّ";
                default: return "مطابقٌ";
            }
        }

        /// <summary>اسمُ الإصلاحِ بالعربيةِ للشاشةِ؛ «لا شيءَ» تعني أنَّ اليدَ مرفوعةٌ عن هذهِ البطاقةِ.</summary>
        public static string RepairSentence(string repair)
        {
            switch (repair)
            {
                case RepairDisable: return "كتابةُ Auth-Type Reject";
                case RepairEnable: return "محوُ الرفضِ عن البطاقةِ";
                case RepairExpiration: return "إعادةُ كتابةِ سطرِ Expiration";
                default: return "لا شيءَ";
            }
        }
    }
}
