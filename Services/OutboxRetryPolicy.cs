using System;
using System.Globalization;
using System.Linq;

namespace ISPSystem.Services
{
    /// <summary>
    /// سياسةُ إعادةِ محاولةِ الرسائل الخارجة: موعِدُ المحاولةِ القادمة، ومتى تسقطُ
    /// صلاحيةُ النصّ، وما الذي يُبطِلُ messageً بعدَ كتابتِه.
    ///
    /// ثلاثُ قواعدَ لا رابعَ لها، وكلُّها من قياسٍ لا من نظريةٍ:
    /// 1) لا إعادةَ بلا سقف: مزوّدٌ ميتٌ لا يُجدى أن يُقرَعَ بابَهُ كلَّ خمسِ دقائق.
    /// 2) لا خبرَ قديم: النصُّ الذي كُتب قبل أسبوعين ليس وعداً معلّقاً بل خبرٌ وصلَ متأخّراً؛
    ///    القياسُ على الإنتاجِ 2026-12-21: 99 سطراً معلّقاً 8–18 يوماً، منها 82 «تفعيلاً»
    ///    و14 «ترحيباً» — لا أحدَ في العالمِ ينتظرُ ترحيباً بعدَ ثمانيةَ عشرَ يوماً.
    /// 3) لا إعادةَ لما كذَبَ الواقعُ عليهِ: فاتورةٌ سُدِّدت لا يُطالَبُ بها، واشتراكٌ
    ///    تجّدَدَ مرتين لا يُخبَرُ بانتهاءِ دورتِهِ الأولى.
    ///
    /// الدوالُّ كلها ساكنةٌ تعمَدٌ: القرارُ يُمحَصُ في اختبارٍ بلا قاعدةٍ ولا شبكة،
    /// فلا يبقى السقفُ حقيقةً في الكودِ ووهمًا في الشاشة.
    /// </summary>
    public static class OutboxRetryPolicy
    {
        /// <summary>دقائقُ الانتظارِ بعدَ المحاولةِ الأولى والثانيةِ والثالثةِ والرابعة؛ الأخيرةُ تتكرّر.</summary>
        public static readonly int[] DefaultBackoffMinutes = { 2, 10, 30, 120 };

        public const int DefaultMaxAttempts = 5;
        public const int DefaultRetireAfterHours = 72;
        public const int DefaultSweepMinutes = 5;
        public const int DefaultBatch = 50;

        /// <summary>
        /// كم تنتظرُ بعدَ المحاولةِ رقمِ <paramref name="attemptsJustMade"/>: السَّلَّمُ يتّسعُ
        /// ثمّ يستقرُّ على آخرِ درجة، فالمزوّدُ المتعثّرُ يُقرَعُ مرةً كلَّ ساعتينِ لا كلَّ دقيقة.
        /// </summary>
        public static int BackoffMinutes(int attemptsJustMade, int[] ladder)
        {
            var steps = ladder == null || ladder.Length == 0 ? DefaultBackoffMinutes : ladder;
            var i = attemptsJustMade - 1;
            if (i < 0) i = 0;
            if (i >= steps.Length) i = steps.Length - 1;
            var m = steps[i];
            return m < 1 ? 1 : m;
        }

        /// <summary>
        /// موعدُ المحاولةِ القادمة، أو null حين لا القادمةَ: استُنفِدَتِ المحاولاتُ أو أُغلقَ
        /// السطرُ بنجاح. null هي التي تُخرِجُ الصفَّ من مسحةِ المستحقّينَ بالفهرسِ لا بالفلترة.
        /// </summary>
        public static DateTime? NextAttempt(DateTime now, int attemptsJustMade, int maxAttempts, int[] ladder)
        {
            if (attemptsJustMade <= 0) return null;
            if (attemptsJustMade >= Math.Max(1, maxAttempts)) return null;
            return now.AddMinutes(BackoffMinutes(attemptsJustMade, ladder));
        }

        /// <summary>هل طالَ عمرُ السطرِ عن نافذةِ الصلاحية؟ صفرٌ في السقفِ يعني لا تقاعدَ.</summary>
        public static bool IsPastRetirement(DateTime createdAt, DateTime now, int retireAfterHours)
        {
            if (retireAfterHours <= 0) return false;
            return createdAt <= now.AddHours(-retireAfterHours);
        }

        /// <summary>
        /// بصمةُ الحدثِ مختومةٌ في آخرِ مقطعٍ من DedupeKey: «activation:12:202701111200»،
        /// «expiry:12:20270111»، «invoice:239»، «welcome:402». ما يُقرأُ منها يُقارَنُ بالواقعِ
        /// الحيِّ، وما لا يُقرَأُ لا يُدَّعى عليهِ — عدمُ الدليلِ ليسَ دليلاً على التقادم.
        /// </summary>
        public static bool TryReadStamp(string dedupeKey, out DateTime stamp)
        {
            stamp = default;
            var key = (dedupeKey ?? "").Trim();
            var cut = key.LastIndexOf(':');
            if (cut < 0 || cut == key.Length - 1) return false;
            var tail = key.Substring(cut + 1);
            return
                DateTime.TryParseExact(tail, "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out stamp) ||
                DateTime.TryParseExact(tail, "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out stamp);
        }

        /// <summary>معرّفُ الموضوعِ (المشتركُ أو الاشتراكُ أو الفاتورة) من مقطعِ البصمةِ الأوسط.</summary>
        public static bool TryReadSubjectId(string dedupeKey, out int id)
        {
            id = 0;
            var parts = (dedupeKey ?? "").Split(':');
            if (parts.Length < 2) return false;
            return int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
        }

        /// <summary>
        /// لماذا لم يبقَ للرسالةِ معنى؟ السببُ بالعربيةِ ليُقرأَ من الشاشةِ لا من السجلّات،
        /// وnull تعني أنَّ الواقعَ لم يُبطِلْها فتُعاد.
        /// </summary>
        /// <param name="subjectExists">الاشتراكُ أو العميلُ أو الفاتورةُ ما زالت في القاعدة.</param>
        /// <param name="liveEndDate">تاريخُ انتهاءِ الاشتراكِ الحيِّ — للاشتراكياتِ فقط.</param>
        /// <param name="invoicePaid">هل سُدِّدت الفاتورة؟ للفاتورةِ فقط.</param>
        public static string StaleReason(string kind, string dedupeKey, bool subjectExists,
            DateTime? liveEndDate, bool? invoicePaid)
        {
            var k = (kind ?? "").Trim();

            if (!subjectExists)
                return k switch
                {
                    "Welcome" => "حُذفت بطاقةُ المشترك — لا أحدَ يُرسَلُ إليهِ اليوم.",
                    "Invoice" => "حُذفت الفاتورةُ التي تُخبِرُ بها الرسالة.",
                    _ => "حُذف الاشتراكُ الذي تُخبِرُ بهِ الرسالة."
                };

            switch (k)
            {
                case "Invoice":
                    if (invoicePaid == true)
                        return "سُدِّدت الفاتورةُ بعدَ كتابتها — لا يُطالَبُ أحدٌ بمالٍ دفعَه.";
                    return null;

                case "Welcome":
                    // لا شيءَ يُبطِلُ الترحيبَ غيرَ زوالِ صاحبِه: النصُّ لا يحملُ موعداً.
                    return null;

                case "Expiry":
                case "Expired":
                {
                    if (!TryReadStamp(dedupeKey, out var stamp)) return null;
                    if (liveEndDate == null) return null;
                    if (sameDay(liveEndDate.Value, stamp)) return null;
                    return "تغيّرَ تاريخُ انتهاءِ الاشتراكِ بعدَ كتابتها — ما يُرسَلُ اليومَ خبرٌ عن دورةٍ أخرى.";
                }

                case "Activation":
                case "Renewal":
                {
                    if (!TryReadStamp(dedupeKey, out var stamp)) return null;
                    if (liveEndDate == null) return null;
                    if (Math.Abs((liveEndDate.Value - stamp).TotalMinutes) < 1) return null;
                    return "تجدّدَ الاشتراكُ بعدها مرّةً أخرى — الرسالةُ تسبقُ موعداً لم يعد قائماً.";
                }

                default:
                    return null;
            }
        }

        private static bool sameDay(DateTime a, DateTime b)
            => a.Year == b.Year && a.Month == b.Month && a.Day == b.Day;

        /// <summary>
        /// «2,10,30,120» من البيئةِ أو من appsettings. رقمٌ غيرُ موجبٍ أو قائمةٌ فارغةٌ
        /// تُردُّ إلى الافتراضيِ بصمتٍ محسوب: إعدادٌ معطوبٌ لا يُبطِلُ إعادةَ المحاولةِ كلها.
        /// </summary>
        public static int[] ParseBackoff(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return DefaultBackoffMinutes;
            var steps = raw.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0)
                .Where(v => v > 0)
                .ToArray();
            return steps.Length > 0 ? steps : DefaultBackoffMinutes;
        }

        public static int ClampAttempts(int v) => v < 1 ? 1 : (v > 20 ? 20 : v);
        public static int ClampBatch(int v) => v < 1 ? 1 : (v > 200 ? 200 : v);
        public static int ClampSweepMinutes(int v) => v < 1 ? 1 : (v > 1440 ? 1440 : v);
    }
}
