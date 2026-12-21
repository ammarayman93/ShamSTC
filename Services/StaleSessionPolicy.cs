using System;

namespace ISPSystem.Services
{
    /// <summary>
    /// ما يملِكُهُ المرءُ عن سطرِ radacct مفتوحٍ قبلَ أن يقرّرَ فيهِ: عمرُهُ، وهل تعرفُ
    /// اللوحةُ الراوترَ الذي يخدمُهُ، وهل أجابَ الراوترُ حين سُئِلَ، وهل ذكرَ الجلسةَ.
    ///
    /// الحقولُ كلُّها مقروءةٌ — هذه نسخةُ معطياتٍ لا أمرُ كتابةٍ. الصمتُ محسوبٌ من آخرِ
    /// محاسبةٍ لا من بدءِ الجلسةِ، والمقيسُ على الإنتاجِ 2026-12-21 (304 أسطرَ مفتوحةً):
    /// كلُّها حُدِّثَتْ في آخرِ دقيقةٍ، وعلى 303 من 304 إيقاعُ الدقيقةِ (60 ث، وأربعةٌ 61) —
    /// أيْ أنَّ المحاسبةَ
    /// تصلُ بالوقتِ لا بالحركةِ، فالصمتُ علامةٌ قويةٌ على انقطاعٍ. ومع ذلكَ لا يكفي
    /// علامةً للإغلاقِ: نفقٌ ساقطٌ يَصِمُ أسطرَ أبراجٍ كاملةٍ وجلساتُها حيّةٌ على الهواءِ،
    /// فلا يُغلَقُ سطرٌ إلا بروايةِ العلبةِ نفسِها.
    /// </summary>
    public struct StaleSessionFacts
    {
        /// <summary>acctstarttime كما كَتَبَهَا المحاسبُ؛ null تعني سطرًا بلا بدايةٍ تُقاسُ عليها المهلةُ.</summary>
        public DateTime? StartedAt;

        /// <summary>
        /// آخرُ محاسبةٍ رآها السيرفرُ: `acctupdatetime`، وإلا بدايةُ الجلسةِ. هو ساعةُ الصمتِ،
        /// لا ساعةُ العمرِ: المحاسبةُ عندَنا تصلُ بالوقتِ لا بالحركةِ (المقيسُ 2026-12-21:
        /// 303 من 304 سطراً مفتوحاً بإيقاعِ الدقيقةِ — 299 على 60 ث وأربعةٌ على 61، وأقصى
        /// صمتٍ دقيقةٌ)، فسطرٌ لم يتحدّثْ منذُ
        /// عشرينَ دقيقةٍ صامتٌ حقّاً — وهذا كلُّ ما يجوزُ استنتاجُهُ، أمّا انقطاعُهُ فروايةُ
        /// الراوترِ لا روايةُ الصمتِ: سقوطُ نفقٍ يَصِمُ أسطرَ أبراجٍ كاملةً وجلساتُها حيّةٌ.
        /// </summary>
        public DateTime? LastSeenAt;

        /// <summary>عنوانُ الجلسةِ في radacct له بطاقةُ NAS في اللوحةِ — بلاهُ لا يُسأَلُ عنهُ راوترٌ.</summary>
        public bool RouterKnown;

        /// <summary>
        /// الراوترُ ردَّ على قائمتَيِ الجلساتِ وARP معاً في هذه الدورةِ. نصفُ جوابٍ ليس
        /// جواباً: قائمةُ جلساتٍ فارغةٌ لأنَّ النمطَ PPPoE وسؤالُ HotSpotٍ هو المصدَرُ،
        /// أو ARPٌ لم يُقرَأْ، تترُكُ «غيرُ موجودٍ» بلا معنى.
        /// </summary>
        public bool RouterAnswered;

        /// <summary>الاسمُ أو عنوانُ الجلسةِ ظاهرٌ الآنَ في جوابِ الراوترِ — حضورٌ مُثبَتٌ، لا غيابٌ مُستنتَجٌ.</summary>
        public bool PresentOnRouter;

        /// <summary>لحظةُ السؤالِ: من أُغرِقَ بسؤالٍ سبقَ بدءَ الجلسةِ فقدْ قرأَ فراغاً لا انقطاعاً.</summary>
        public DateTime ProbedAt;
    }

    /// <summary>
    /// سياسةُ الجلساتِ البائتةِ (#256 — البندُ 2.6): متى يكونُ السطرُ المفتوحُ شبحاً
    /// يستحقُّ إغلاقاً، ومتى يكونُ جهلَنا نحنُ.
    ///
    /// المبدأُ الذي لا يُساوَمُ عليهِ: الإغلاقُ شطبُ وقتٍ في الفوترةِ وإعلانُ «غير متصلٍ»
    /// على شاشةٍ، وخطؤُهُ أفدحُ من تركِ السطرِ مفتوحاً دورةً أخرى. لذلكَ لا تُغلِقُ هذهِ
    /// السياسةُ سطرَاً بعلامةٍ زمنٍ وحدَها — الصمتُ في radacct ترشيحٌ لا برهانٌ، والدليلُ
    /// وحدَهُ جوابُ الراوترِ نفسِهِ بأنَّهُ لا يحملُ الجلسةَ. ومن لم يُجِبْ، أو لم تُعرَفْ علبتُهُ،
    /// أو كانَ على الهواءِ، يبقى سطرُهُ حيثُ هو ويُسمَّى سببُ ذلكَ في التقريرِ.
    ///
    /// صيغةٌ صرفةٌ بلا قاعدةٍ ولا شبكةٍ: ما تُمتَحَنُ عليهِ الأحكامُ هنا هي نفسها ما يمشي
    /// في الدورةِ الخلفيةِ، فلا انحرافَ بين «ما اختُبِرَ» و«ما كُتِبَ».
    /// </summary>
    public static class StaleSessionPolicy
    {
        // ==== الأدلةُ المسمّاةُ كما تُعرَضُ على الشاشةِ وفي السجلِّ ====
        public const string Live = "live";

        /// <summary>الراوترُ أجابَ ولا جلسةَ لهُ عندَهُ وقد بلغَتِ المهلةَ — الشبحُ الوحيدُ الذي لهُ يدٌ.</summary>
        public const string Ghost = "ghost";

        /// <summary>أحدثُ من المهلةِ: لم تُقرَّرْ بعدُ، وقد تكونُ في أولِ دقيقةٍ بعدَ الدخولِ.</summary>
        public const string Young = "young";

        /// <summary>بدأتْ بعدَ لحظةِ السؤالِ (أو تقدّمتْ ساعةُ القاعدةِ على ساعةِ الحاويةِ): الجوابُ لا يغطّيها.</summary>
        public const string Racing = "racing";

        /// <summary>العلبةُ معروفةٌ لكنها لم تُجِبْ — API معطّلٌ، أو قاطعُ دائرةٍ مفتوحٌ، أو نفقٌ ساقطٌ.</summary>
        public const string Unproven = "unproven";

        /// <summary>عنوانُ NASٍ لا بطاقةَ لهُ في جدولِ الراوتراتِ: لا أحدَ يُسأَلُ، فلا إغلاقَ.</summary>
        public const string UnknownNas = "unknown-nas";

        /// <summary>سطرٌ بلا acctstarttime: عمرُهُ مجهولٌ، والمهلةُ على المجهولِ لا تُحاسَبُ.</summary>
        public const string NoStart = "no-start";

        // ==== الإصلاحاتُ ====
        public const string RepairNone = "none";

        /// <summary>الإغلاقُ الوحيدُ الذي تعرفُهُ هذهِ السياسةُ: سطرٌ واحدٌ بمفتاحِهِ.</summary>
        public const string RepairClose = "close";

        /// <summary>
        /// سببُ الإنهاءِ الافتراضيُّ المكتوبٌ في السطرِ: «Stale-Timeout» هو ما أمرَ بِهِ المالكُ
        /// في البندِ 2.6، ويبقى مميّزاً عن Admin-Reset («قطعَها موظفٌ») وSession-Timeout
        /// («انتهتْ مدةُ الاستعارةِ»). التنظيفُ اليدويُّ الذي سبقَ البندَ كتبَ «Lost-Carrier» على
        /// 233 سطراً، فالقيمةُ بابٌ في الإعداداتِ لا نصٌّ مضمّنٌ: من يريدُ توحيدَ السببِ في
        /// قاعدةٍ فيها الصيغتَينِ يسمّي ما يشاءُ، ولا تُختلَعُ صيغةٌ لم يطلبْها.
        /// </summary>
        public const string DefaultTerminateCause = "Stale-Timeout";

        /// <summary>الصيغةُ التي استعملَها تنظيفُ التبويبِ اليدويُّ، مذكورةٌ لتُقرأَ لا لتُفرَضَ.</summary>
        public const string LostCarrierCause = "Lost-Carrier";

        /// <summary>
        /// حروفُ لاتينيةُ واسمٌ قصيرٌ فقط: العمودُ في radacct يُقارَنُ في الاستعلاماتِ نصّاً،
        /// وصيغةٌ فيها مسافةٌ أو فاصلةٌ أو حرفاً عربياً تُخرِجُ سطورَنا من كلِّ عدٍّ لاحقٍ
        /// بلا خطأٍ واحدٍ في السجلِّ. المرفوضُ يعودُ إلى الافتراضِ، لا إلى ما كتَبَهُ المُعدِّلُ.
        /// </summary>
        public static string NormalizeCause(string raw)
        {
            var s = (raw ?? "").Trim();
            if (s.Length == 0) return DefaultTerminateCause;
            if (s.Length > 32) s = s.Substring(0, 32);
            foreach (var c in s)
            {
                if (c >= 'a' && c <= 'z') continue;
                if (c >= 'A' && c <= 'Z') continue;
                if (c >= '0' && c <= '9') continue;
                if (c == '-' || c == '_') continue;
                return DefaultTerminateCause;
            }
            return s;
        }

        // ==== الأبوابُ الافتراضيةُ ====
        public const int DefaultIntervalMinutes = 10;

        /// <summary>
        /// مهلةُ الصمتِ دقائقُ: 15 هي خمسةُ أضعافِ إيقاعِ المحاسبةِ المقيسِ على الإنتاجِ
        /// 2026-12-21 (303 من 304 أسطرَ مفتوحةً على إيقاعِ الدقيقةِ، وأقصى صمتٍ مرصودٍ
        /// دقيقةٌ واحدةٌ)، فهي هامشٌ لا يُبلَعُ بتأخّرِ سطرٍ أو باثنينِ. تبقى عتبةَ الترشيحِ
        /// لا عتبةَ الإغلاقِ: من سقطَ نفقُهُ يصمتُ كلُّ أسطرِهِ، وتلكَ حيّةٌ لا بائتةٌ.
        /// </summary>
        public const int DefaultStaleMinutes = 15;

        /// <summary>
        /// سقفُ الدورةِ 200 سطراً: رقمُ الحمايةِ الذي طلبَهُ المالكُ من موجةٍ تقعُ حين يسقطُ
        /// نفقٌ واسعٌ فتصيرُ كلُّ أسطرِ أبراجِهِ «لا جلسةَ عندَ راوترِها» — والعلةُ النفقُ لا
        /// المشتركُ. صفرٌ جردٌ بلا يدٍ.
        /// </summary>
        public const int DefaultMaxCloses = 200;
        public const int MaxClosesCeiling = 200;

        /// <summary>
        /// خمسونَ إغلاقاً في دورةٍ واحدةٍ ليس تطهيراً بل خبراً: إمّا برجٌ سقطَ كلُّهُ، أو
        /// قائمةُ جلساتٍ قرِئتْ ناقصةً. عندَهُ يُطلَبُ تنبيهٌ، لأنَّ مئةَ إغلاقٍ صامتٍ كلَّ
        /// عشرِ دقائقَ هي بالضبطِ ما مرَّ اثنا عشرَ يوماً قبلَ أن يلاحظَهُ أحدٌ.
        /// </summary>
        public const int DefaultAlertAt = 50;

        /// <summary>كم سطراً مفتوحاً يُقرَأُ في الدورةِ: الإنتاجُ 278 سطراً 2026-12-21، فالجردُ بلا سقفٍ يُغرقُ السؤالَ.</summary>
        public const int DefaultScanRows = 300;
        public const int MaxScanRows = 500;

        /// <summary>
        /// الحكمُ على سطرٍ واحدٍ. الترتيبُ مقصودٌ: سؤالُ «هل نعرفُ مَن يسألُ؟» قبلَ
        /// «ماذا قالَ؟»، وحضورُ الجلسةِ عندَ الراوترِ قبلَ أيِّ عمرٍ — من كانَ على الهواءِ
        /// فمُهِلَتُهُ لا تعنيهِ. ما يبقى بعدَ الجوابِ سلبيّاً هو صمتُ المحاسبةِ وحدَهُ،
        /// لأنَّهُ شرطٌ لازمٌ لا كافٍ: يكفي لإرجاءِ السؤالِ، ولا يكفي لإغلاقِ سطرٍ.
        /// </summary>
        public static string Classify(StaleSessionFacts f, DateTime now, int staleMinutes)
        {
            if (!f.RouterKnown) return UnknownNas;
            if (!f.RouterAnswered) return Unproven;

            // الحضورُ عندَ الراوترِ يُبطِلُ كلَّ استنتاجٍ آخرَ: سطرٌ مفتوحٌ وجلسَةٌ حيّةٌ
            // تعني أنَّ المحاسبَ لم يستلمْ Stop — فوترةٌ ناقصةٌ لا جلسةٌ شبحيةٌ.
            if (f.PresentOnRouter) return Live;

            if (!f.StartedAt.HasValue) return NoStart;

            // السؤالُ الذي سبقَ البدءَ لا جوابَ لهُ: الجلسةُ لم تكنْ موجودةً في اللحظةِ
            // التي قيلَ فيها «لا أحدَ بهذا الاسمِ».
            if (f.StartedAt.Value > f.ProbedAt) return Racing;

            if (QuietMinutes(f, now) < ClampStaleMinutes(staleMinutes)) return Young;

            return Ghost;
        }

        /// <summary>
        /// دقائقُ الصمتِ: كم مضى منذُ آخرَ محاسبةٍ رآها السيرفرُ لهذا السطرِ. سطرٌ بلا بدايةٍ
        /// ولا تحديثٍ «صامتٌ إلى الأبدِ» (∞) حتى يُسمَّى بما هو — no-start — لا يُغلَقُ برقمٍ
        /// لا يُقرأُ. الوقتُ السلبيُّ (ساعةُ القاعدةِ سبقتْ ساعةَ الحاويةِ) صمتٌ صفرٌ: لا
        /// إغلاقٍ على ما لم يسقطْ بعدُ.
        /// </summary>
        public static double QuietMinutes(StaleSessionFacts f, DateTime now)
        {
            var last = f.LastSeenAt ?? f.StartedAt;
            if (!last.HasValue) return double.PositiveInfinity;
            return Math.Max(0, (now - last.Value).TotalMinutes);
        }

        /// <summary>
        /// صامتٌ بما يكفي ليُطلَبَ من العلبةِ جواباً؟ هو بابُ التحذيرِ لا بابُ الكتابةِ:
        /// سطرٌ صامتٌ لا تعرفُ لهُ راوتراً ليس شبحاً، لكنَّهُ السطرُ الذي يجبُ أن يُذكَرَ
        /// في auditlogs سبباً وساعةً وعنواناً — لا يُترَكُ مجهولاً لأنَّ أحداً لم يسألْهُ.
        /// </summary>
        public static bool IsQuietStale(StaleSessionFacts f, DateTime now, int staleMinutes)
            => QuietMinutes(f, now) >= ClampStaleMinutes(staleMinutes);

        /// <summary>لا يدَ إلا للشبحِ المُثبَتِ؛ كلُّ حكمٍ آخرَ جردٌ يُقرَأُ ويُبلَّغُ.</summary>
        public static string RepairFor(string verdict)
            => verdict == Ghost ? RepairClose : RepairNone;

        /// <summary>
        /// حرجٌ: ما يُنسِي صاحِبُهُ مالاً أو يُظهِرُ مشتركاً ميتاً وهو حيٌّ. أمّا unknown-nas
        /// وunproven فأمانةُ التقريرِ لا طوارئُ الليلةِ — يُعرَضانِ بأسمائهما لأنَّ «278 سطراً
        /// بلا إغلاقٍ» سؤالٌ يبقى مفتوحاً حتى تُعرَفَ علبتُهُ.
        /// </summary>
        public static bool IsCritical(string verdict) => verdict == Ghost;

        /// <summary>
        /// دونَ الخمسِ دقائقَ تصيرُ الدورةُ سباقاً معَ FreeRADIUS: المحاسبةُ تُحدَّثُ كلَّ
        /// دقيقةٍ على بعضِ الأنماطِ، ومن يسألُ كلَّ دقيقةٍ يرى فراغاً حيثُ الكتابةُ جاريةٌ.
        /// </summary>
        public static int ClampInterval(int minutes)
            => minutes < 5 ? 5 : (minutes > 1440 ? 1440 : minutes);

        /// <summary>المهلةُ دقائقُ موجبةٌ: صفرٌ يعني إغلاقَ أيِّ سطرٍ لم تُثبِتْهُ العلبةُ، ومنهُ ما عمرُهُ ثانيتانِ.</summary>
        public static int ClampStaleMinutes(int minutes)
            => minutes < 1 ? 1 : (minutes > 1440 ? 1440 : minutes);

        /// <summary>
        /// سقفُ الدورةِ: صفرٌ جردٌ بلا يدٍ، وحدُّهُ الأعلى MaxClosesCeiling حارسٌ لا رقمٌ
        /// تفاوضيٌّ — انقطاعُ نفقٍ واسعٍ يجعلُ كلَّ أسطرِ أبراجِهِ «لا جلسةَ عندَ راوترِها»
        /// في دورةٍ واحدةٍ، ومن يتركُ السقفَ مفتوحاً أغلَقَ الشبكةَ كلَّها بعلّةِ أنَّ العلبةَ
        /// لم تذكرْ جلسةً لم تسألْ عنْها أصلاً.
        /// </summary>
        public static int ClampMaxCloses(int n)
            => n < 0 ? 0 : (n > MaxClosesCeiling ? MaxClosesCeiling : n);

        /// <summary>عددُ الأسطرِ المقروءةِ: بلا حدٍّ أدنى تُجعَلُ الدورةُ قراءةَ جدولٍ كاملٍ لكلِّ شاشةٍ، وبلا أعلى يتحوّلُ take إلى طلبِ إغراقٍ.</summary>
        public static int ClampScanRows(int n)
            => n < 1 ? DefaultScanRows : (n > MaxScanRows ? MaxScanRows : n);

        /// <summary>حدُّ التنبيهِ لا يُترَكُ صفراً: صفرٌ يعني جرساً في كلِّ دورةٍ فيها إغلاقٌ واحدٌ، والجرسُ الذي يقرعُ دائماً لا يسمعُهُ أحدٌ.</summary>
        public static int ClampAlertAt(int n)
            => n < 1 ? DefaultAlertAt : n;

        /// <summary>الجملةُ العربيةُ للحكمِ، تُقرَأُ في الشاشةِ وفي السجلِّ بلا فتحِ قاعدةٍ.</summary>
        public static string Sentence(string verdict)
        {
            switch (verdict)
            {
                case Live: return "الراوترُ يقولُ إنَّ الجلسةَ قائمةٌ الآنَ — السطرُ مفتوحٌ لأنَّ Stop لم يصلْ";
                case Ghost: return "الراوترُ أجابَ ولا جلسةَ لهُ عندَهُ ولا عنوانَهُ في ARP، وصمتَتِ المحاسبةُ مهلةَ الدورةِ";
                case Young: return "لم يبلغْ مهلةَ الصمتِ — لا يُغلَقُ بعدُ";
                case Racing: return "بدءُ الجلسةِ بعدَ لحظةِ السؤالِ: الجوابُ لا يغطّيها، تُعادُ الدورةُ القادمةَ";
                case Unproven: return "الراوترُ لم يُجِبْ — صمتُ المحاسبةِ ليس دليلاً على انقطاعٍ";
                case UnknownNas: return "عنوانُ NASٍ لا بطاقةَ لهُ في سجلِ الراوتراتِ، فلا مَن يُسأَلُ";
                case NoStart: return "سطرٌ بلا acctstarttime — عمرُهُ مجهولٌ فلا مهلةَ تُطبَّقُ عليهِ";
                default: return "لا حكمَ";
            }
        }

        /// <summary>اسمُ اليدِ بالعربيةِ للشاشةِ؛ «لا شيءَ» تعني أنَّ الكتابةَ ممنوعةٌ على هذا السطرِ.</summary>
        public static string RepairSentence(string repair, string terminateCause = null)
        {
            switch (repair)
            {
                case RepairClose: return $"إغلاقُ السطرِ بمفتاحِهِ مع acctterminatecause={NormalizeCause(terminateCause)} وشروطِها";
                default: return "لا شيءَ";
            }
        }
    }
}
