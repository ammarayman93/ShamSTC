using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// إشعارٌ داخل التطبيق كُتب باسم صاحبه: خللُ برجٍ، أو عودته بعد زواله.
    ///
    /// لماذا سطرٌ لكل مستخدمٍ لا حدثٌ واحدٌ يقرؤه الجميع؟ لأن «لمن يصل التنبيه» قرارٌ
    /// بشري: مسؤولُ البرج في دمشق لا يعنيه انقطاعُ برجٍ في السويداء، والموظفُ الذي
    /// لا يملك شاشة الأبراج لا يُفترض أن يرنّ جرسه لما لا يستطيع أن يفعل فيه شيئاً.
    /// التوزيعُ إذن عند الكتابة لا عند القراءة — والجرسُ يقرّع بما على صاحبه أن يفعل.
    ///
    /// لقطةُ الاسم والمكان مقصودة كلقطة الرسائل: البرجُ يُعاد تسميته أو يُحذف،
    /// والإشعار الذي قرأه الموظفُ ساعةَ انقطاعه يجب أن يبقى كما هو لا أن يتبدّل بعده.
    /// </summary>
    public class AppNotification
    {
        public int Id { get; set; }

        /// <summary>TowerFault | TowerRecovered — ما الذي استدعى الإشعار.</summary>
        public string Type { get; set; } = "TowerFault";

        /// <summary>صاحبُ الإشعار. القراءةُ محصورةٌ به، فإشعارُ غيرك ليس لك ولو كان عن نفس البرج.</summary>
        public int UserId { get; set; }
        public User User { get; set; }

        public string Title { get; set; }
        public string Body { get; set; }

        /// <summary>danger | warning | info — لونُ الشارة في الجرس وتلاونُ النغمة في التطبيق.</summary>
        public string Severity { get; set; } = "danger";

        /// <summary>وجهةُ النقر داخل التطبيق، كـ /towers?site=3 — بلا واجهتين تُطالعان نفس الخبر.</summary>
        public string Link { get; set; }

        // ==== اللقطَة: الإشعار شاهدٌ على لحظةٍ لا مرجعٌ إلى صفٍّ قد يتغيّر ====
        public int? TowerSiteId { get; set; }
        public string TowerName { get; set; }

        /// <summary>NasRouter | AccessPoint — أيُّ جهازٍ على البرج هو الذي سقط.</summary>
        public string DeviceType { get; set; }
        public int? DeviceId { get; set; }
        public string DeviceName { get; set; }

        /// <summary>
        /// بصمةُ المنع من التكرار: دورةُ التلمترية تدقّ كل بضع ثوانٍ، فالانتقالُ نفسه
        /// (من حيٍّ إلى ميتٍ في هذه الدقيقة) يجب أن يُولد إشعاراً واحداً لكل مستخدم لا
        /// ألفاً. مفتاحٌ فريدٌ في القاعدة هو الحاجز، لا حارسٌ في الذاكرة يسقط بإعادة التشغيل.
        /// </summary>
        public string DedupeKey { get; set; }

        public bool IsRead { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? ReadAt { get; set; }
    }

    /// <summary>
    /// «مَن المُحدَّد له هذا التنبيه؟» — سطرٌ لكل مستخدمٍ ونوعِ حدث.
    ///
    /// TowerSiteId صفرٌ يعني كل الأبراج: الصفرُ لا null، لأن المفتاح الفريد على null
    /// يسمح بالسطر مرتين للرجلِ والحدثِ نفسيهما، فلا يُعرف أيُّ السطرين يسري حين يختلفان.
    /// لا علاقةَ ForeignKey هنا عمداً: البرجُ يُحذف، والمُحدَّدون لحدثٍ عام يجب ألّا
    /// يتبخّروا مع صفٍ طيرُه موظفٌ من شاشة الأبراج.
    /// </summary>
    public class AlertSubscription
    {
        public int Id { get; set; }

        public int UserId { get; set; }
        public User User { get; set; }

        /// <summary>TowerFault | TowerRecovered</summary>
        public string EventType { get; set; } = "TowerFault";

        /// <summary>0 = كل الأبراج، غيرُ ذلك: هذا البرجُ وحده.</summary>
        public int TowerSiteId { get; set; }

        public bool IsEnabled { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
