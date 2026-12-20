using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ISPSystem.Models
{
    /// <summary>
    /// علبة راديو لها عنوان إدارة يمكن الدخول إليه: مرسلٌ على برج أو مستقبلٌ عند مشترك.
    ///
    /// السجلُ هنا ليس بطاقة عتاد ثانية — الجرد (AccessPoint/SubscriberCpe/PtpLink) يبقى
    /// مكان الوصف، وهذه البطاقة مكانُ الوصول: من يستطيع الدخول، وبأي مشغّل، وما آخرُ ما
    /// قُرئ من إعدادات الراديو. لهذا يُترك البرجُ والمشتركُ اختياريَّين: جهازٌ في ميدانٍ
    /// غير مبرجدٍ بعد يجب أن يبقى قابلاً للتحكم لا قابلاً للوصف فقط.
    /// </summary>
    public class RadioDevice
    {
        public int Id { get; set; }

        /// <summary>اسمٌ يُنطق في الميدان: «برج المزة — قطاع ٣» أو «راوتر فلان — Rocket»</summary>
        [MaxLength(120)]
        public string Name { get; set; }

        /// <summary>MikroTik | Ubiquiti | Mimosa | Cambium | TaRdya | Generic — يحدّد المشغّل.</summary>
        [MaxLength(24)]
        public string Vendor { get; set; }

        /// <summary>Transmitter | Receiver: دوره في الوصلة، لا شكل عتاده.</summary>
        [MaxLength(16)]
        public string Role { get; set; } = "Transmitter";

        /// <summary>PtP | Sector | Omni | CPE | Dish</summary>
        [MaxLength(16)]
        public string Kind { get; set; } = "PtP";

        [MaxLength(96)]
        public string Model { get; set; }

        [MaxLength(64)]
        public string SerialNumber { get; set; }

        [MaxLength(23)]
        public string MacAddress { get; set; }

        /// <summary>عنوان الدخول وحده — لا يُشتق من بطاقة العميل ولا من وصف البرج.</summary>
        [MaxLength(64)]
        public string ManagementIp { get; set; }

        /// <summary>منفذ الويب/HTTP للجهاز، أو منفذ API في MikroTik (8728).</summary>
        public int Port { get; set; } = 443;

        /// <summary>خاطئٌ لمعظم العلَب على شبكة الإدارة — http://192.168.x.x لا يوقّع ولا يُشفّر.</summary>
        public bool UseTls { get; set; }

        [MaxLength(64)]
        public string Username { get; set; }

        /// <summary>سرّ: يُخزَّن مشفّراً ولا يرجع من نقطة API إطلاقاً.</summary>
        public string Password { get; set; }

        /// <summary>اسم الراديو داخل الجهاز حين يحمل أكثر من راديو: wlan1 / radio0 / 0</summary>
        [MaxLength(32)]
        public string RadioName { get; set; }

        /// <summary>للماركات بلا مشغّل مكتوب (كامبيوم/تاكارديا/صيني): أي قالبٍ يُكلَّم به.</summary>
        public int? TemplateId { get; set; }
        public RadioCommandTemplate Template { get; set; }

        public int? TowerSiteId { get; set; }
        public TowerSite TowerSite { get; set; }

        /// <summary>مشتركٌ يقف هذا الجهاز عنده (هوائي الاستقبال عنده)</summary>
        public int? ClientId { get; set; }
        public Client Client { get; set; }

        /// <summary>المرسلُ الذي يرتبط به هذا المستقبل — علاقةٌ يدوية موثوقة لا تُخمَّن.</summary>
        public int? ParentDeviceId { get; set; }
        public RadioDevice ParentDevice { get; set; }

        /// <summary>المستقبلات المرتبطة بهذا المرسل.</summary>
        public ICollection<RadioDevice> ChildDevices { get; set; }

        /// <summary>Approved | Pending | Rejected — سجل الجرد المعتمد أو المنتظر مراجعة الاكتشاف.</summary>
        [MaxLength(16)]
        public string Lifecycle { get; set; } = "Approved";

        /// <summary>مصدر البطاقة: Manual أو مصدر الاكتشاف حين يُفعَّل لاحقاً.</summary>
        [MaxLength(32)]
        public string DiscoverySource { get; set; }

        public DateTime? DiscoveredAt { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public int? ApprovedByUserId { get; set; }

        /// <summary>Unknown | Online | Unreachable | Rejected — يحدّثه القارئ الحيّ لا المشغّل.</summary>
        [MaxLength(16)]
        public string Status { get; set; } = "Unknown";

        public DateTime? LastSeenAt { get; set; }

        [MaxLength(300)]
        public string LastError { get; set; }

        // ---- آخر ما قُرئ من الراديو (صورة، لا مصدر حقيقة) ----

        public bool? RadioEnabled { get; set; }

        /// <summary>
        /// هل الواجهةُ عاملةٌ فعلاً؟ جوابُ علبةِ MikroTik وحدَها حتى الآن. «مُفعَّلة» نيةٌ في
        /// الإعداد، و«عاملة» حالٌ على الهواء: بينَهما وصلةٌ نصفُها ساقطٌ يطمئنُّ إليها المشغّل.
        /// </summary>
        public bool? RadioRunning { get; set; }

        public int? FrequencyMHz { get; set; }
        public int? ChannelWidthMHz { get; set; }
        public int? TxPowerDbm { get; set; }

        [MaxLength(96)]
        public string Ssid { get; set; }

        /// <summary>AP | Station | Bridge | PtP — بأسماء الجهاز لا بأسمائنا.</summary>
        [MaxLength(32)]
        public string Mode { get; set; }

        [MaxLength(16)]
        public string Polarity { get; set; }

        [MaxLength(16)]
        public string GuardInterval { get; set; }

        [MaxLength(64)]
        public string Firmware { get; set; }

        public double? SignalDbm { get; set; }
        public double? TxMbps { get; set; }
        public double? RxMbps { get; set; }
        public int? ConnectedClients { get; set; }

        // البقيةُ من حلقة المراقبة: تُقرأ مع القراءةِ الناجحةِ وتُستقرُّ تاريخاً في
        // RadioMetricSamples، وتبقى هنا كآخرِ صورةٍ فقط — لا كسجلّ.

        public double? NoiseDbm { get; set; }
        public double? SnrDb { get; set; }
        public long? UptimeSeconds { get; set; }
        public double? CpuLoadPercent { get; set; }
        public double? MemoryUsedPercent { get; set; }
        public long? TrafficInBytes { get; set; }
        public long? TrafficOutBytes { get; set; }

        /// <summary>لحظة القراءة الناجحة: بلا هذا لا تعرف الشاشة إن كانت الأرقام حيّةً أو بقايا.</summary>
        public DateTime? ConfigReadAt { get; set; }

        // ==== أثرُ حلقة المراقبة على البطاقة (يكتبها الجامعُ لا المشغّل) ====

        /// <summary>لحظةُ آخر عيّنةِ قياسٍ ناجحة: الفارغةُ تعني أن البطاقةَ لم تُجْمَع بعد.</summary>
        public DateTime? TelemetryReadAt { get; set; }

        /// <summary>
        /// لحظةُ آخر قراءةٍ موثوقةٍ لنسخة البرنامج. تُفصل عن Firmware لأن القيمةَ القديمة
        /// تبقى في العمود بعد فشل القراءة (لا تُكتب فوقها أصفارٌ ولا فراغات)، فلا تعرف
        /// الشاشةُ إن كانت النسخةُ حيّةً أو بقايا — وهذا العمودُ هو الجواب.
        /// </summary>
        public DateTime? FirmwareSeenAt { get; set; }

        /// <summary>النسخةُ المرجعيةُ التي يُقاس إليها الأسطول: يحدّدها المشغّل لا الجهاز.</summary>
        [MaxLength(64)]
        public string FirmwareBaseline { get; set; }

        /// <summary>متى تبدّلت النسخة آخر مرة — سطرٌ في سجل التحوّلات عند كل تغيّر.</summary>
        public DateTime? FirmwareChangedAt { get; set; }

        /// <summary>
        /// آخر صعودٍ وآخر هبوطٍ محسوبَينِ من العيّنات: الزوجُ هو ما يجعل «منذ كم» سؤالاً
        /// له جوابٌ في بطاقةٍ واحدة، بدل أن يُعادَ حسابُه من التاريخ في كل مرة.
        /// </summary>
        public DateTime? LastUpAt { get; set; }

        public DateTime? LastDownAt { get; set; }

        /// <summary>نسبة التوفّر على ثلاثين يوماً: رقمٌ واحدٌ يُقرأ قبل المنحنى.</summary>
        public double? Availability30d { get; set; }

        public int? Outages30d { get; set; }

        [MaxLength(300)]
        public string Notes { get; set; }

        /// <summary>
        /// اللهجةُ التي أجابَت آخرَ مرة (api8 | rpc | cgi-ap | cgi-sta): ليست زينةَ شاشةٍ بل
        /// سجلُّ ما تُعرَفُ به العلبةُ — «api8» على بطاقةٍ تُعرَّفُ airOS 5 يعني أن المسارَ
        /// تبدّل، وأن فشلَ اليومَ ليس سرّاً خاطئاً. تسكتُ العلبةُ فلا يُمَسُّ العمود.
        /// </summary>
        [MaxLength(16)]
        public string Dialect { get; set; }

        /// <summary>بلدُ التنظيمِ كما قرأتْهُ العلبةُ نفسها، لا كما نفترضُهُ نحن: رقمُ ترخيصٍ يُراجَع.</summary>
        [MaxLength(16)]
        public string ReportedCountry { get; set; }

        /// <summary>النطاقُ باسمِهِ كما تُسمّيه العلبة («5 GHz-L» مثلاً)؛ فراغٌ يعني أنها لم تُسمِّه.</summary>
        [MaxLength(24)]
        public string ReportedBand { get; set; }

        /// <summary>
        /// صورةُ هذه القراءةِ لا البطاقة: ما أجابَت به العلبةُ ولا عمودَ له في الجردِ يُحمَلُ
        /// هنا، فيظهرُ في ردِّ القراءةِ التي جرت وحدَها (إصدارُ النظام المُجاب، حالةُ الواجهة).
        /// أما اللهجةُ وبلدُ التنظيمِ والنطاقُ فأعمدةٌ محفوظة، ويُقدَّمُ عليها ما جاءَ في هذا
        /// الجواب: العمودُ إرثٌ، والردُّ خبرٌ.
        /// </summary>
        [NotMapped]
        public Dictionary<string, string> Observed { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }
    }

    /// <summary>
    /// كلامُ جهازٍ لا مشغّل له مكتوبٌ في القاعدة: مسارات ومفاتيح حقول، بدل أن نُخمن
    /// بروتوكول علبةٍ صينية كل مرة ونُصلح الكود في كل إصدار.
    ///
    /// القالبُ لا يحمل عنواناً ولا مستخدماً ولا كلمة مرور — تُؤخذ من البطاقة لحظة
    /// الإرسال، فملفُ الإعدادات لا يصبح مفتاحاً لكل أبراج الشبكة. والمسارات تُرفض
    /// إن فيها إعادة تشغيلٍ أو مسح إعدادات: القالب يُعدّل الراديو ولا يُصلح الجهاز.
    /// </summary>
    public class RadioCommandTemplate
    {
        public int Id { get; set; }

        [MaxLength(120)]
        public string Name { get; set; }

        [MaxLength(400)]
        public string Description { get; set; }

        [MaxLength(300)]
        public string LoginPath { get; set; }

        /// <summary>بدن الدخول: form أو json، و${user}/${pass} تُستبدل لحظة الإرسال.</summary>
        public string LoginBody { get; set; }

        [MaxLength(300)]
        public string ReadPath { get; set; }

        [MaxLength(16)]
        public string WriteVerb { get; set; } = "POST";

        [MaxLength(300)]
        public string WritePath { get; set; }

        /// <summary>بدن الكتابة ب${frequency}/${width}/${power}/${ssid}/${mode}/${polarity}/${guard}</summary>
        public string WriteBody { get; set; }

        [MaxLength(300)]
        public string EnablePath { get; set; }

        [MaxLength(300)]
        public string DisablePath { get; set; }

        /// <summary>خريطة حقولنا إلى مفاتيح ردّ الجهاز: {"frequency":"wlan.0.frequency"}</summary>
        public string FieldMap { get; set; }

        public bool IsActive { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }
    }
}
