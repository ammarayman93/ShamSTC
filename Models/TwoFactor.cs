using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// بطاقة التوثيق الخطويّ لكلّ موظف: صفٌّ واحدٌ لكلّ مستخدم، لا يوجدُ إلا حين يختارُ
    /// هو أن يفتَحَ البابَ الثاني (opt-in). لا إجبارَ في أيِّ سطرٍ هنا: لوحةٌ بسبعةِ
    /// موظفينَ لا تُقامرُ بإقفالِ نفسِها على نفسها، ومن يرفضْ الخطوةَ يدخلُ بكلمةِ سرِّهِ
    /// كما كانَ بالأمس.
    ///
    /// السرُّ لا يُخزَّنُ نصّاً: يَمُرُّ على <c>SecretProtector</c> كما تمرُّ أسرارُ الأجهزة،
    /// فسرقةُ القاعدةِ لا تُخرجُ مفاتيحَ TOTP حيّة. والثمنُ معلومٌ ومكتوبٌ في
    /// docs/runbooks/security-incident.md: من ضاعت حلقةُ DataProtection لا يُفكُّ سرُّهُ،
    /// بل يُعيدُ التسجيلَ من جديد.
    /// </summary>
    public class UserTwoFactor
    {
        public int Id { get; set; }
        public int UserId { get; set; }

        /// <summary>السرُّ بصيغة Base32 بعدَ تشفيره (بادئة dp:v1:). لا يُقرَأُ ولا يُطرَزُ أبداً.</summary>
        public string SecretCipher { get; set; }

        /// <summary>
        /// مضبوطٌ فقط بعدَ أن يُثبتَ صاحبُ الحسابِ أنهُ يستطيعُ توليدَ رمزٍ من هذا السرّ.
        /// لا «فعّلتُ ولم أختبرْ»، لأنَّ النتيجةَ بابٌ مقفلٌ على صاحبِهِ.
        /// </summary>
        public bool IsEnabled { get; set; }

        public DateTime? EnabledAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime UpdatedAt { get; set; } = DateTime.Now;

        /// <summary>
        /// آخرُ خطوةٍ استُهلكت: الرمزُ الذي استُعملَ لا يُستعملُ مرتين، حتى لو عادَ خصمٌ
        /// به في النافذةِ نفسِها. يُقارَنُ بالمحدَّثِ منه، فالخطوةُ تزيدُ مع الزمنِ وحدها.
        /// </summary>
        public long? LastUsedStep { get; set; }
    }

    /// <summary>
    /// رمزُ استرجاعٍ واحد: يُرى مرّةً واحدةً عندَ التفعيل، ولا يُخزَّنُ إلا بصمتَهُ
    /// (SHA-256) كما تُخزَّنُ بصماتُ روابطِ التفعيل. صفٌّ لكلِّ رمزٍ لأنَّ السؤالَ
    /// «هل بقيَ شيءٌ؟» و«أيُّها استُعملَ ومتى؟» سؤالانِ مختلفانِ، والثاني سجلٌّ أمنيٌّ
    /// لا يُستنتَجُ من عددٍ.
    /// </summary>
    public class TwoFactorRecoveryCode
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public string CodeHash { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        /// <summary>مستهلكٌ حين يُملأ. الاستهلاكُ نهائيٌّ: لا رجوعَ لرمزٍ فُتحَ به الباب.</summary>
        public DateTime? UsedAt { get; set; }
        public string UsedIp { get; set; }
    }

    /// <summary>
    /// طلبُ رمزٍ معلَّقٌ بعدَ كلمةِ سرٍّ صحيحة: بدلَ أن تُصدِرَ المنصّةُ توكناً ناقصَ
    /// الصلاحيّاتِ ينتظرُ التمامَ — وهوَ بابٌ يُفتحُ لكلِّ من قرأَ «FallbackPolicy» —
    /// تُصدِرُ ورقةً قصيرةَ العمرِ لا تفتحُ شيئاً وحدَها. تُستهلكُ مرّةً، وتموتُ بخمسِ
    /// دقائقَ وبخامسةِ رمزٍ خاطئ.
    ///
    /// لا مفتاحَ أجنبيَّ على Users: الصفُّ شاهدٌ على أنَّ أحداً طلبَ رمزاً لاسمٍ معيّنٍ
    /// من عنوانٍ معيّن، وحذفُ الحسابِ لاحقاً لا يُمحى به الأثر.
    /// </summary>
    public class TwoFactorChallenge
    {
        public int Id { get; set; }
        public string TokenHash { get; set; }
        public int UserId { get; set; }
        public string Username { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime ExpiresAt { get; set; }
        public DateTime? UsedAt { get; set; }
        public string UsedIp { get; set; }

        /// <summary>رموزٌ خاطئةٌ على هذه الورقةِ بالذات — سقفُها خمسةٌ فلا تُجَرَّبُ عليها ستٌّ.</summary>
        public int Attempts { get; set; }
    }
}
