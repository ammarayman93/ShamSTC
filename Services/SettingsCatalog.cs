using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace ISPSystem.Services
{
    public enum SettingKind
    {
        Text,
        Multiline,
        Email,
        Phone,
        Int,
        Bool
    }

    /// <summary>
    /// وصفُ مفتاح إعداد واحد: ما اسمه، وأين يظهر، وما القيمة المقبولة له، ومن يستهلكه.
    ///
    /// السبب: كانت لوحة الإعدادات تعرض حقولاً لا يقرأها أي سطر في النظام
    /// («المصادقة الثنائية»، «مدة الجلسة»، «الشعار»)، فتُحفظ القيمة في جدول
    /// SystemSettings وتنام هناك. الكتالوج صار المصدر الوحيد: ما ليس هنا لا تُظهره
    /// اللوحة ولا تقبله نقطة API، وكل مفتاحٍ فيه مكتوبٌ له من يقرأه فعلاً.
    /// </summary>
    public sealed class SettingDescriptor
    {
        public string Key { get; init; }
        public string Group { get; init; }
        public string Label { get; init; }
        public SettingKind Kind { get; init; }
        public string Default { get; init; }
        public string Hint { get; init; }
        public string UsedBy { get; init; }
        public int? Min { get; init; }
        public int? Max { get; init; }
        public int MaxLength { get; init; } = 255;
        public bool Required { get; init; }

        /// <summary>
        /// صيغةٌ اختياريةٌ للنصِّ الحرِّ: من يكتب وجهةَ رفعٍ أو عنوانَ اتصالٍ لا يحتمل
        /// الحقلُ منه أيَّ سطرٍ، لأنَّ قيمتَهُ تمرُّ لاحقاً إلى سطر أوامرٍ أو مسار.
        /// تُرفض القيمةُ هنا لحظةَ الحفظِ برسالةٍ عربيةٍ، لا أن تُقرأَ في الخلفيةِ بشكلٍ لا يتوقعه أحد.
        /// </summary>
        public string Pattern { get; init; }
        public string PatternError { get; init; }
    }

    public sealed class SettingGroup
    {
        public string Key { get; init; }
        public string Label { get; init; }
        public string Description { get; init; }
    }

    public static class SettingsCatalog
    {
        // مجموعةُ «النسخ إلى Drive» (backup) موجودةٌ في المفاتيح أدناه لكنها ليست هنا:
        // تحريرُها في تبويب النسخ الاحتياطي وحده، فمحرّرانِ للوجهةِ نفسِها في شاشةٍ واحدةٍ
        // بدايةُ «أيّهما صدقٌ؟». قراءتُها وعرضُها في GET /api/backup/drive.
        public static readonly IReadOnlyList<SettingGroup> Groups = new List<SettingGroup>
        {
            new() { Key = "brand", Label = "هوية الشركة", Description = "ما يطبعه النظام على مستنداته باسم مالكه." },
            new() { Key = "print", Label = "الفاتورة والطباعة", Description = "أرقامٌ ونصوصٌ تظهر على كل فاتورة PDF بعد إصدارها." },
            new() { Key = "notify", Label = "الإشعارات والتنبيهات", Description = "متى يقرع الجرس، وبأي حدٍّ يُعدّ الشيء ناقصاً أو قارب على الانتهاء." },
            new() { Key = "messaging", Label = "رسائل المشتركين", Description = "ما يخرج إلى واتساب: ترحيبٌ عند فتح الحساب، وتنبيهٌ قبل الانتهاء، وإشعارٌ عند التفعيل." },
            new() { Key = "goods", Label = "الأسعارُ والمخزون", Description = "كيف تتصرَّفُ بطاقةُ السلعةِ حين يتحرَّكُ سعرُ الصرفِ بعدها." },
        };

        private static readonly List<SettingDescriptor> Descriptors = new()
        {
            // ===== الهوية =====
            new()
            {
                Key = "company_name", Group = "brand", Label = "اسم الشركة", Kind = SettingKind.Text,
                Default = "شام تك", Required = true, MaxLength = 120,
                Hint = "يظهر في عنوان المستند وعبارة الشكر في ذيل الفاتورة.",
                UsedBy = "رأس فاتورة PDF وذيلها"
            },
            new()
            {
                Key = "company_name_latin", Group = "brand", Label = "الاسم باللاتينية", Kind = SettingKind.Text,
                Default = "SHAM TECH", MaxLength = 120,
                Hint = "السطر الثاني تحت الاسم؛ يُستخدم أيضاً بديلاً عن الشعار حين لا يكون ملف logo.png موجوداً.",
                UsedBy = "رأس فاتورة PDF"
            },
            new()
            {
                Key = "company_phone", Group = "brand", Label = "هاتف الشركة", Kind = SettingKind.Phone,
                Default = "0946608064", MaxLength = 32,
                Hint = "اتركه فارغاً ليختفي السطر من الفاتورة بدل ظهور «هاتف: » بلا رقم.",
                UsedBy = "رأس فاتورة PDF"
            },
            new()
            {
                Key = "company_email", Group = "brand", Label = "بريد الشركة", Kind = SettingKind.Email,
                Default = "info@sham.net", MaxLength = 160,
                Hint = "بريد التواصل المطبوع للمراجع، وليس بريد إرسال الرسائل.",
                UsedBy = "رأس فاتورة PDF"
            },
            new()
            {
                Key = "company_address", Group = "brand", Label = "عنوان الشركة", Kind = SettingKind.Multiline,
                Default = "", MaxLength = 300,
                Hint = "سطر واحد أو سطران؛ يظهر تحت البريد فقط إذا كان مكتوباً.",
                UsedBy = "رأس فاتورة PDF"
            },

            // ===== الفاتورة =====
            new()
            {
                Key = "currency_symbol", Group = "print", Label = "رمز العملة", Kind = SettingKind.Text,
                Default = "ل.س", Required = true, MaxLength = 12,
                Hint = "يلحق كل مبلغ في الفاتورة. غيّره فقط إن صارت فاتورتك بعملة أخرى.",
                UsedBy = "مجاميع فاتورة PDF"
            },
            new()
            {
                Key = "payment_instructions", Group = "print", Label = "تعليمات الدفع", Kind = SettingKind.Multiline,
                Default = "", MaxLength = 500,
                Hint = "نص حر (اسم بنك، رقم حساب، مكتب حوالات) يُطبع في الفاتورة. فارغ = لا يُطبع شيء.",
                UsedBy = "ذيل فاتورة PDF"
            },

            // ===== الإشعارات =====
            new()
            {
                Key = "expiry_days", Group = "notify", Label = "أيام التحذير قبل انتهاء الاشتراك",
                Kind = SettingKind.Int, Default = "3", Min = 0, Max = 90,
                Hint = "كلُّ اشتراكٍ ينتهي ضمن هذه النافذة يُعدّ «قارباً على الانتهاء» في اللوحة وفي الجرس، وتكتب له حلقةُ الفصل تنبيهَ واتساب عند أول نبضةٍ داخلها. صفر يعني اليوم فقط.",
                UsedBy = "لوحة القيادة + جرس الإشعارات + تنبيه الرسائل"
            },
            new()
            {
                Key = "low_stock_threshold", Group = "notify", Label = "حدّ المخزون المنخفض",
                Kind = SettingKind.Int, Default = "5", Min = 0, Max = 1000,
                Hint = "المادة التي يصل رصيدها إلى هذا الرقم أو أقل تُعدّ ناقصة.",
                UsedBy = "جرس الإشعارات"
            },
            new()
            {
                Key = "notify_expiring", Group = "notify", Label = "تنبيه الاشتراكات القريبة الانتهاء",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "إيقافه يخفي البند من الجرس فقط؛ العدّاد يبقى في اللوحة لأن الحساب لم يتغير.",
                UsedBy = "جرس الإشعارات"
            },
            new()
            {
                Key = "notify_overdue", Group = "notify", Label = "تنبيه الفواتير المتأخرة",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "الفواتير التي تجاوزت تاريخ استحقاقها.",
                UsedBy = "جرس الإشعارات"
            },

            // ===== رسائل المشتركين =====
            new()
            {
                Key = "messaging_enabled", Group = "messaging", Label = "رسائل واتساب — المفتاح العام",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "إيقافُه لا يحذف ما كُتب ولا يُرسل جديداً: السجلّ يبقى وشاشته تعملان.",
                UsedBy = "MessagingService — كلُّ سطرٍ في صندوق الرسائل"
            },
            new()
            {
                Key = "messaging_welcome", Group = "messaging", Label = "رسالة الترحيب عند إنشاء الحساب",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "تُكتب مرةً واحدة لكل مشترك: من حُذف وأُعيد إنشاؤه بمعرّفٍ جديد يُرحَّب به من جديد.",
                UsedBy = "UserService.CreateClient"
            },
            new()
            {
                Key = "messaging_welcome_password", Group = "messaging", Label = "إرفاق كلمة المرور في الترحيب",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "تظهر كلمة المرور في الرسالة التي تخرج مرةً واحدة (رابطُ الإنشاء أو نداء المزوّد) " +
                       "ولا تُحفظ في سجل الرسائل. أوقفها إن كان مشتركوك يعرفون بياناتهم من ورقة العقد.",
                UsedBy = "MessagingService — نصُّ الترحيب"
            },
            new()
            {
                Key = "messaging_expiry", Group = "messaging", Label = "تنبيه قبل انتهاء الاشتراك",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "سطرٌ واحد لكل دورة اشتراك، مهما دقّت الحلقة الخلفية. النافذة من «أيام التحذير» في مجموعة الإشعارات.",
                UsedBy = "ExpirationService — حلقة كل خمس دقائق"
            },
            new()
            {
                Key = "messaging_activation", Group = "messaging", Label = "إشعار عند التفعيل الأول",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "يتولّد عند كل تاريخ انتهاءٍ جديد للاشتراك الذي يُفعَّل أول مرة أو تُعدَّل تواريخه.",
                UsedBy = "SubscriptionService · ClientsController — مسار التواريخ"
            },
            new()
            {
                Key = "messaging_expired", Group = "messaging", Label = "إشعار انتهاء الاشتراك الفعلي",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "يُكتب حين تُوقف حلقةُ الانتهاء الاشتراكَ، ولا يُكتب لاشتراكٍ انتهى قبل أكثر من ثلاثة أيام " +
                       "حتى لا يبثّ أولُ تشغيلٍ رسائلاً لتاريخٍ قديم.",
                UsedBy = "ExpirationService — حلقة الانتهاء"
            },
            new()
            {
                Key = "messaging_renewal", Group = "messaging", Label = "تأكيد تجديد الاشتراك",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "نصٌّ مستقلٌّ عن إشعار التفعيل: «جُدِّد» لا «فُعِّل»، يُكتب بعد قيد القبض من الشاشات الثلاث.",
                UsedBy = "ClientsController · SubscriptionsController · PaymentService"
            },
            new()
            {
                Key = "messaging_invoice", Group = "messaging", Label = "إشعار الفاتورة مع رابطها",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "رسالةٌ لكل فاتورةٍ تُنشأ، فيها رقمُها ومبلغُها ورابطُ تبويب الفواتير في بوابة العميل.",
                UsedBy = "مسارات إنشاء الفواتير — بعد نجاح المعاملة"
            },
            new()
            {
                Key = "messaging_provider", Group = "messaging", Label = "قناة الإرسال",
                Kind = SettingKind.Text, Default = "Link", MaxLength = 8,
                Hint = "Link = النظام يكتب الرسالة والموظّف يفتح واتساب من شاشة الرسائل. " +
                       "Http = يرسل النظام بنفسه إلى مزوّد، ويحتاج Messaging__Http__Url في البيئة " +
                       "(والمفاتيح لا تُكتب هنا أبداً). أيُّ قيمةٍ أخرى تُعامل كـ Link.",
                UsedBy = "MessagingService — أيُّ سبيلٍ يخرج به السطر"
            },
            new()
            {
                Key = "messaging_portal_url", Group = "messaging", Label = "رابط بوابة العميل",
                Kind = SettingKind.Text, Default = "", MaxLength = 200,
                Hint = "سطرُ «بوابة العميل: …» في الرسائل. اتركه فارغاً ليختفي السطر — رابطٌ خاطئ " +
                       "أفسدُ من لا رابط: المشترك يظن أن خدمته على موقعٍ لا يعرفه.",
                UsedBy = "نصوص الترحيب والتنبيه والتفعيل"
            },
            new()
            {
                Key = "notify_low_stock", Group = "notify", Label = "تنبيه انخفاض المخزون",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "بند المخزون رقم الشركة لا المركز: بطاقة المادة واحدة ورفوفها لم تُقسَّم بعد.",
                UsedBy = "جرس الإشعارات"
            },
            new()
            {
                Key = "notify_tower_fault", Group = "notify", Label = "تنبيه خلل الأبراج داخل التطبيق",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "بوّابةُ الجرس لا الكشفَ: يُطفئ القرعَ وعاملُ التلمترية يظلّ يسجّل حالة الأجهزة. " +
                       "المُحدَّدون لكل حدثٍ في شاشة الأبراج، ومَن لم يُحدَّد أحدٌ بقي الأدمن مستلمَه " +
                       "حتى لا يسقط النظام صامتاً عند أول انقطاع.",
                UsedBy = "AlertService ← TowerTelemetryWorker"
            },

            // ===== الأسعارُ والمخزونُ =====
            new()
            {
                Key = "goods_auto_update_on_rate_change", Group = "goods",
                Label = "إعادةُ تقييمِ رفِّ السلعِ عندَ تغييرِ سعرِ الصرفِ",
                Kind = SettingKind.Bool, Default = "false",
                Hint = "مطفأٌ بالأصلِ ولا يُرجى تشغيلُهُ: البطاقةُ لا تخزِنُ ليرةً إطلاقاً " +
                       "(ق١=أ)، فسعرُ الرفِّ بالليرةِ يُحسبُ عندَ القراءةِ من سعرِ اليومِ، والحركاتُ " +
                       "والفواتيرُ تبقى مجمَّدةً بسعرِ يومِها. لذا الطلبُ هنا لا يُنفَّذُ ولا يُتجاهَلُ: " +
                       "متى أُشعِلَ رُفِضَ تسجيلُ سعرٍ جديدٍ برسالةٍ تشرحُ، حتى يُطفَأَ من هنا.",
                UsedBy = "AccountingController — POST /api/accounting/exchange-rates"
            },

            // ===== النسخ إلى Google Drive =====
            new()
            {
                Key = "backup_drive_remote", Group = "backup", Label = "وجهة Google Drive",
                Kind = SettingKind.Text, Default = "", MaxLength = 200,
                Pattern = @"^(?!.*\.\.)[A-Za-z0-9][A-Za-z0-9_.\-]{0,63}:[^/""'`$;|&<>\x00-\x1f\\][^""'`$;|&<>\x00-\x1f\\]{0,127}$",
                PatternError = "الوجهةُ تُكتب كما يراها rclone: اسمُ الاتصال ثم النقطتان ثم المجلد — " +
                               "مثال drive:shamstc-backups. لا «/» في أولها ولا «..» في وسطها.",
                Hint = "تُكتب مرةً واحدة: اسمُ الوجهة هو ما هيّأته على السيرفر (drive افتراضياً) والمجلدُ " +
                       "داخل حسابِ Google. اتركها فارغةً ليظلَّ الرفعُ كما ضبطته متغيّراتُ البيئة؛ " +
                       "ومتى كُتبت هنا سبقَتْها، فلا تحتاج إعادةَ تشغيلٍ ولا تبديلاً في ملفٍ.",
                UsedBy = "EncryptedBackupService — بعد كل نسخةٍ مشفّرة"
            },
            new()
            {
                Key = "backup_drive_enabled", Group = "backup", Label = "رفعٌ دوريٌّ إلى هذه الوجهة",
                Kind = SettingKind.Bool, Default = "true",
                Hint = "لا معنى له والوجهةُ فارغة: بوجهةٍ مكتوبةٍ يُدفع بعد كل نسخةٍ ليليةٍ وبعدَ كل «نسخةٍ الآن»، " +
                       "وبإطفائِه تبقى الوجهةُ محفوظةً بلا رفعٍ — وهو إيقافٌ لا حذفٌ، فلا يُستأنفُ بتوثيقٍ من جديد.",
                UsedBy = "EncryptedBackupService — قرارُ الدفعِ بعد كل نسخة"
            },
        };

        public static IReadOnlyList<SettingDescriptor> All => Descriptors;

        public static SettingDescriptor Find(string key)
            => string.IsNullOrWhiteSpace(key)
                ? null
                : Descriptors.FirstOrDefault(d => string.Equals(d.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));

        public static IReadOnlyList<SettingDescriptor> InGroup(string group)
            => Descriptors.Where(d => string.Equals(d.Group, group, StringComparison.OrdinalIgnoreCase)).ToList();

        /// <summary>القيَم الافتراضية كما لو لم يكن في الجدول أي سطر — القراءة لا تسقط على فراغ.</summary>
        public static string DefaultFor(string key) => Find(key)?.Default ?? "";

        // أرقام الهاتف المسموح بها: digits ورموز الفصل فقط. القبول الفضفاض كان يسمح
        // بسطر كامل من النص الحر يُطبع كما هو في مستند رسمي.
        private static readonly Regex PhonePattern = new(@"^\+?[0-9][0-9 ()\-+.]{4,31}$", RegexOptions.Compiled);
        private static readonly Regex EmailPattern = new(@"^[^@\s]+@[^@\s.]+(\.[^@\s.]+)+$", RegexOptions.Compiled);

        /// <summary>
        /// ينظّف القيمة الخام حسب نوع المفتاح. يعيد false ورسالة عربية حين تُرفض،
        /// فيُمنع الكتابة أصلاً بدل أن تُقرأ القيمة لاحقاً بشكلٍ لا يتوقعه أحد.
        /// </summary>
        public static bool TryClean(SettingDescriptor d, string raw, out string value, out string error)
        {
            value = (raw ?? "").Trim();
            error = null;

            switch (d.Kind)
            {
                case SettingKind.Bool:
                    if (string.IsNullOrEmpty(value))
                    {
                        value = d.Default;
                        return true;
                    }
                    var lowered = value.ToLowerInvariant();
                    var truthy = lowered is "true" or "1" or "on" or "yes" or "نعم" or "مفعّل" or "تفعيل";
                    var falsy = lowered is "false" or "0" or "off" or "no" or "لا" or "معطّل" or "تعطيل";
                    if (!truthy && !falsy)
                    {
                        error = $"قيمة «{d.Label}» يجب أن تكون تفعيلًا أو تعطيلًا.";
                        return false;
                    }
                    value = truthy ? "true" : "false";
                    return true;

                case SettingKind.Int:
                    if (string.IsNullOrEmpty(value))
                    {
                        value = d.Default;
                        return true;
                    }
                    if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
                    {
                        error = $"«{d.Label}» رقمٌ صحيح فقط، بلا نص ولا فاصلة عشرية.";
                        return false;
                    }
                    if ((d.Min.HasValue && n < d.Min.Value) || (d.Max.HasValue && n > d.Max.Value))
                    {
                        var lo = d.Min.HasValue ? d.Min.Value.ToString(CultureInfo.InvariantCulture) : "بلا حدّ أدنى";
                        var hi = d.Max.HasValue ? d.Max.Value.ToString(CultureInfo.InvariantCulture) : "بلا حدّ أقصى";
                        error = $"«{d.Label}» يجب أن يكون بين {lo} و{hi}.";
                        return false;
                    }
                    value = n.ToString(CultureInfo.InvariantCulture);
                    return true;

                case SettingKind.Email:
                    if (value.Length == 0)
                    {
                        if (d.Required) { error = $"«{d.Label}» مطلوب."; return false; }
                        return true;
                    }
                    if (value.Length > d.MaxLength || !EmailPattern.IsMatch(value))
                    {
                        error = $"صيغة «{d.Label}» غير صحيحة (مثال: info@example.com).";
                        return false;
                    }
                    return true;

                case SettingKind.Phone:
                    if (value.Length == 0) return true;
                    if (!PhonePattern.IsMatch(value))
                    {
                        error = $"«{d.Label}» يجب أن يبدأ برقم ويتكون من أرقام ورموز مثل + - ومسافات فقط.";
                        return false;
                    }
                    return true;

                default: // Text / Multiline
                    if (d.Required && value.Length == 0)
                    {
                        error = $"«{d.Label}» مطلوب ولا يمكن تركه فارغاً.";
                        return false;
                    }
                    if (value.Length > d.MaxLength)
                    {
                        error = $"«{d.Label}» أطول من المسموح ({d.MaxLength} حرفاً).";
                        return false;
                    }
                    // اللصق من جدول كان يُدخل سطرًا جديدًا في وسط اسم الشركة، فيطبعه
                    // PDF مقطوعاً؛ الحقل ذو السطر الواحد يُفلَّح، أما المتعدد فتُطوى
                    // فجواته الثلاثة فأسفل لأن المستند لا يحتاج نصاً مفرَّغاً.
                    value = d.Kind == SettingKind.Multiline
                        ? Regex.Replace(value.Replace("\r\n", "\n").Replace('\r', '\n'), @"\n{3,}", "\n\n")
                        : value.Replace('\r', ' ').Replace('\n', ' ');
                    value = Regex.Replace(value, @"[ ]{2,}", " ").Trim();
                    // الفارغُ لا يُقاسُ على الصيغةِ إطلاقاً: من تركَ وجهةَ الرفعِ فارغةً لم
                    // يكتبْ خطأً بل قالَ «لا رأيَ للوحةِ» — فرضُ الصيغةِ هنا كانَ يردُّ
                    // الحفظَ في أوّلِ فتحٍ للوحةٍ قبلَ أن يكتبَ أحدٌ شيئاً.
                    if (value.Length > 0 && !string.IsNullOrEmpty(d.Pattern) && !Regex.IsMatch(value, d.Pattern))
                    {
                        error = $"«{d.Label}» بصيغةٍ أخرى: {(string.IsNullOrEmpty(d.PatternError) ? "تحقّق من القيمة." : d.PatternError)}";
                        return false;
                    }
                    return true;
            }
        }

        /// <summary>تحويل التخزين إلى ما يعرضه الحقل في الواجهة.</summary>
        public static string ForDisplay(SettingDescriptor d, string stored)
        {
            if (stored == null) return d.Default ?? "";
            if (d.Kind == SettingKind.Bool)
            {
                var lowered = stored.Trim().ToLowerInvariant();
                return lowered is "true" or "1" or "on" or "yes" ? "true" : "false";
            }
            return stored;
        }
    }
}
