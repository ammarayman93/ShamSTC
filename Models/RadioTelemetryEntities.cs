using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// عيّنةُ قياسٍ واحدةٌ من حلقة المراقبة: سطرٌ في تاريخٍ لا بطاقةُ وصف.
    ///
    /// تُكتبُ العيّنةُ سواءَ أجاب الجهازُ أم سكت، لأن «لم يُجِب» هو الدليلُ الذي تُبنى عليه
    /// انقطاعاتُ الأسطولِ ونسبُ التوفّر — ولو حُفظت النجاحاتُ وحدَها لبدت العلبةُ الميّتةُ
    /// غياباً لا عطلاً. وأعمدةُ القياس تبقى فارغةً حين لا جواب: الصفرُ في الضجيج كذبةٌ
    /// يقرأها المشغّلُ هواءً صافياً.
    ///
    /// المفتاحُ الفريدُ (الجهاز، اللحظة) يجعلُ إعادةُ الدورة نفسها لا تُكرّر سطراً، فمرّتُ
    /// الجامعِ بعد انقطاعِ شبكةٍ تعودُ بالأثرِ ذاته لا بضعفِه.
    /// </summary>
    public class RadioMetricSample
    {
        public long Id { get; set; }

        public int DeviceId { get; set; }
        public RadioDevice Device { get; set; }

        /// <summary>توقيتٌ محليٌّ عارٍ كبقية القاعدة: الوعاءُ على دمشق، ولا منزلقَ في المقارنة.</summary>
        public DateTime SampledAt { get; set; }

        /// <summary>Read | Failed | NeedsConfig — ماذا حدث حين سُئل الجهاز، لا ماذا كانت النتيجة.</summary>
        [MaxLength(16)]
        public string Outcome { get; set; } = "Read";

        /// <summary>أجابَ الجهازُ؟ منفصلٌ عن Outcome لأن قراءةً ناجحةً قد لا تحمل رقماً واحداً.</summary>
        public bool IsUp { get; set; }

        /// <summary>
        /// Unreachable | Rejected | NeedsConfig | Timeout. لا نصَّ للخطأ هنا: الرسالةُ قد تحمل
        /// عنوانَ الإدارة أو وصفاً للسبب، وجدولٌ بمئاتِ آلافِ الأسطر ليس مكانَ ذلك ولا مأمناً منه.
        /// </summary>
        [MaxLength(24)]
        public string ErrorKind { get; set; }

        /// <summary>كم استغرقَ السؤالُ بالميلي ثانية: منحنى الاستجابة هو ما يفرّق البطيء عن الميت.</summary>
        public int? DurationMs { get; set; }

        /// <summary>Telemetry | Manual — جولةُ الجامع لا تُخلط بنقرةِ المشغّل، فعددُ النقرات ليس دورية.</summary>
        [MaxLength(16)]
        public string Source { get; set; } = "Telemetry";

        // ==== القياساتُ كما جاءت: الفارغُ جهلٌ، والموجودُ من الجهازِ لا من تخميننا ====

        public bool? RadioEnabled { get; set; }
        public int? FrequencyMHz { get; set; }
        public int? ChannelWidthMHz { get; set; }
        public int? TxPowerDbm { get; set; }
        public double? SignalDbm { get; set; }
        public double? NoiseDbm { get; set; }
        public double? SnrDb { get; set; }
        public double? TxMbps { get; set; }
        public double? RxMbps { get; set; }
        public int? ConnectedClients { get; set; }
        public double? CpuLoadPercent { get; set; }
        public double? MemoryUsedPercent { get; set; }
        public long? UptimeSeconds { get; set; }
        public long? TrafficInBytes { get; set; }
        public long? TrafficOutBytes { get; set; }

        /// <summary>النسخةُ لحظةَ العيّنة: سجلُ Firmware لا يُستعاد من العمودِ الحيِّ بعد ترقية.</summary>
        [MaxLength(64)]
        public string Firmware { get; set; }
    }

    /// <summary>
    /// قاعدةُ تنبيهٍ موصوفةٌ لا كودٌ مكتوب: القياسُ والاتجاهُ والحدُّ وعددُ العيناتِ المتتالية.
    ///
    /// «متتالية» هي الفارقُ بين جرسٍ يُطفيءُ نفسَه كلَ خمسِ دقائق وجرسٍ يُعلنُ عطباً. عيّنةٌ
    /// واحدةٌ خارجَ الحدِّ ضجيجُ قناةٍ عابرة، والثلاثُ المتتالياتُ قرار.
    /// </summary>
    public class RadioAlertRule
    {
        public int Id { get; set; }

        [MaxLength(120)]
        public string Name { get; set; }

        /// <summary>
        /// signal | noise | snr | cpu | memory | unreachable | availability | tx | rx |
        /// clients | uptime | latency | firmware. القائمةُ الحيّةُ في KnownMetrics لا هنا،
        /// واسمٌ يملأُ الشاشةَ ولا يقيسُهُ أحدٌ يجعلُ الجرسَ يصمتُ والبرجُ يبدو سليماً.
        /// </summary>
        [MaxLength(32)]
        public string Metric { get; set; }

        /// <summary>«&lt;» أو «&gt;»: الحدُّ بلا اتجاهٍ لا يعني شيئاً — ستٌّ وأربعون ديسيبل جيدٌ وسيءٌ معاً.</summary>
        [MaxLength(2)]
        public string Operator { get; set; } = "<";

        public double Threshold { get; set; }

        /// <summary>كم عيّنةٍ متتاليةٍ يجب أن تخالف قبل أن يُفتح تنبيه.</summary>
        public int ConsecutiveSamples { get; set; } = 3;

        /// <summary>info | warning | critical — يُعرضُ ويُفرَز، ولا يُبدّلُ حكمَ القاعدة.</summary>
        [MaxLength(16)]
        public string Severity { get; set; } = "warning";

        /// <summary>الفارغُ يشملُ كلَّ المشغّلين: عتبةُ الضجيج عند مصنعٍ ليست عند آخر.</summary>
        [MaxLength(24)]
        public string VendorScope { get; set; }

        /// <summary>الفارغُ يشملُ كلَّ الأشكال: PtP يفقدُ وصلاً، والقطاعُ يفقدُ مشتركين.</summary>
        [MaxLength(16)]
        public string KindScope { get; set; }

        public bool Enabled { get; set; } = true;

        /// <summary>لماذا هذه العتبةُ بهذا القدر — يقرؤها من سيُطفئُ القاعدةَ بعدَ سنة.</summary>
        [MaxLength(400)]
        public string Description { get; set; }

        /// <summary>بذرُ المخططِ لا يدُ المشغّل: تُعرفُ القواعدُ الجاهزةُ فلا تُعادَ بذرَتُها كلَّ إقلاع.</summary>
        public bool IsSystem { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }
    }

    /// <summary>
    /// تنبيهٌ واحدٌ في دورة حياتِه: فتحٌ، فاعتراف، فإغلاقٌ تلقائيٌّ عند التعافي أو يدويّ.
    ///
    /// السطرُ لا يُمحى عند الإغلاق: تاريخُ الأسطولِ يحتاجُ أن يعرفَ أن القناة سقَطت ثلاثَ
    /// مراتٍ في الأسبوع، لا أن يقرأَ صفحةً بيضاءَ بعد أن عاد الهواء.
    /// </summary>
    public class RadioAlert
    {
        public long Id { get; set; }

        public int DeviceId { get; set; }
        public RadioDevice Device { get; set; }

        /// <summary>القاعدةُ التي فتحَتهُ. SetNull: حذفُ قاعدةٍ لا يمحو شاهداً على عطلٍ وقع.</summary>
        public int? RuleId { get; set; }

        /// <summary>اسمُ القاعدةِ لحظةَ الفتح: يبقى مقروءاً بعد حذفِها أو إعادةِ تسميتِها.</summary>
        [MaxLength(120)]
        public string RuleName { get; set; }

        /// <summary>نوعُ القياسِ المخالِف — يُطابَقُ به التاريخُ عند إعادةِ البناء.</summary>
        [MaxLength(32)]
        public string Kind { get; set; }

        [MaxLength(16)]
        public string Severity { get; set; } = "warning";

        /// <summary>Open | Acknowledged | Closed. الاعترافُ حالةٌ لا حذفٌ: الجرسُ سكتَ والعطلُ باقٍ.</summary>
        [MaxLength(16)]
        public string Status { get; set; } = "Open";

        [MaxLength(200)]
        public string Title { get; set; }

        /// <summary>الشاهدُ ساعةَ الفتح: الرقمُ المخالِفُ والحدُّ واسمُ الجهاز، بلا سرٍّ ولا عنوانٍ حيّ.</summary>
        [MaxLength(500)]
        public string Details { get; set; }

        public double? ObservedValue { get; set; }
        public double? Threshold { get; set; }

        /// <summary>كم عيّنةً بقيَ مخالفاً منذُ الفتح: رقمُ الإلحاحِ الذي يقرأُه المشغّلُ أولاً.</summary>
        public int SampleCount { get; set; } = 1;

        /// <summary>
        /// مفتاحُ التفرّدِ للتنبيه الحيّ: «جهاز|قاعدة». يُفرَغُ عند الإغلاقِ لأن الفهرسَ الفريدَ
        /// في MySQL يُكرّرُ الفارغَ بلا حدّ — فالتاريخُ يبقى مكدَّساً حيّاً لا يتزاوج،
        /// والحيُّ وحدَهُ لا يتكرّر.
        /// </summary>
        [MaxLength(140)]
        public string ActiveKey { get; set; }

        public DateTime StartedAt { get; set; } = DateTime.Now;
        public DateTime LastSeenAt { get; set; } = DateTime.Now;
        public DateTime? AcknowledgedAt { get; set; }
        public int? AcknowledgedByUserId { get; set; }
        public DateTime? ClosedAt { get; set; }

        /// <summary>Recovered | Manual | RuleRemoved | DeviceRemoved — لماذا سكتَ الجرس.</summary>
        [MaxLength(32)]
        public string CloseReason { get; set; }

        /// <summary>من أغلقَ التنبيهَ يدوياً: الإغلاقُ قرارٌ يُنسَبُ لصاحبِه لا ضجيجٌ بلا صاحب.</summary>
        public int? ClosedByUserId { get; set; }
    }

    /// <summary>
    /// ما ثبتَ فعلاً أن هذه النسخةَ من هذا الطرازِ تُجيبُ عنه: مصفوفةُ القدرات.
    ///
    /// الفارغُ هنا هو الجوابُ الصدوق: قدرةٌ لم تثبت تُعرضُ مجهولةً لا مدعومة، لأن شاشةً
    /// تَعِدُ بقراءةِ الضجيجِ ثم تصمتُ تُفقِدُ الثقةَ باللوحةِ كلِّها. المصدرُ مزدوج:
    /// «Observed» من علبةٍ سُئِلت فأجابت أو سكتت، و«Manual» من وثيقةِ المصنع.
    /// </summary>
    public class RadioFirmwareCapability
    {
        public int Id { get; set; }

        [MaxLength(24)]
        public string Vendor { get; set; }

        /// <summary>«*» تعني كلَّ موديلات المشغّل: ما ثبتَ على مشغّلٍ ثابتِ العتادِ يثبتُ على أخيه.</summary>
        [MaxLength(96)]
        public string Model { get; set; } = "*";

        /// <summary>«*» تعني كلَّ النسخ، وإلا فالسطرُ خاصٌّ بهذه النسخةِ وحدَها.</summary>
        [MaxLength(64)]
        public string FirmwareVersion { get; set; } = "*";

        /// <summary>النسخةُ الموصى بها لهذا الطراز — عرضٌ ومراقبة، لا أمرُ ترقيةٍ أبداً.</summary>
        public bool Recommended { get; set; }

        /// <summary>النسخةُ المرجعيةُ التي يُقاسُ إليها الأسطولُ حين لا تكون هذه موصى بها.</summary>
        [MaxLength(64)]
        public string BaselineVersion { get; set; }

        /// <summary>
        /// خريطةُ القدراتِ المثبتة نصّاً: «{"signal":"yes","noise":"no"}». الغائبُ مجهولٌ
        /// ولا يُعرضُ مدعوماً، و«no» مثبتةُ العَدَم — الفرقُ بينهما هو ما يقرّ به المشغّل.
        /// </summary>
        [MaxLength(1000)]
        public string Features { get; set; }

        /// <summary>من أين جاء الحكم: علبةٌ سُئِلت، أو وثيقةٌ قُرئت. لا حكمَ بلا شاهد.</summary>
        [MaxLength(400)]
        public string Evidence { get; set; }

        /// <summary>Observed | Manual — المجهولُ المكتسبُ من الهواء لا يُخلطُ بالقرارِ المكتوب.</summary>
        [MaxLength(16)]
        public string Source { get; set; } = "Manual";

        public int? VerifiedByUserId { get; set; }
        public DateTime? VerifiedAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }
    }
}
