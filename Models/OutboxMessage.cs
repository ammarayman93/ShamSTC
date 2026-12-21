using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// رسالةٌ خرجت من النظام إلى مشترك: ترحيبٌ عند إنشاء الحساب، تنبيهٌ قبل انتهاء
    /// الاشتراك، وإشعارٌ عند التفعيل.
    ///
    /// لماذا سطرٌ في القاعدة لا نداءٌ عابر؟ لأنّ الإرسالَ عند الواتساب ليس مضموناً:
    /// لا رقم عند المشترك، أو المزوّد متعثّر، أو الموظّف هو من يفتح الرابط بيده. بلا
    /// سجلٍّ يبقى كلُّ «أرسلنا لك رسالة» زعماً لا يُثبت ولا يُعاد. السطر إذن وعدٌ
    /// بالنصّ نفسه: يُقرأ منه ما قُرّر إرساله، وتقول حالته هل فُعل.
    ///
    /// لقطةُ الاسم والهاتف مقصودة: المشترك يبدّل رقمه، والرسالة التي كان يجب أن
    /// تصله على رقم الأمس تُقرأ اليوم كما كُتبت — وإلا صار السجلُ كاذباً بعد كل تعديل.
    /// </summary>
    public class OutboxMessage
    {
        public int Id { get; set; }

        /// <summary>Welcome | Expiry | Activation — ما الذي استدعى الرسالة.</summary>
        public string Kind { get; set; } = "Welcome";

        /// <summary>المشترك المخاطَب. يبقى null حين تُحذف بطاقته: الرسالة شاهدٌ لا بندٌ في ملَفه.</summary>
        public int? ClientId { get; set; }
        public Client Client { get; set; }

        /// <summary>الاشتراك الذي تُحدّثه رسالةُ انتهاءٍ أو تفعيل؛ للترحيب قد لا يوجد بعد.</summary>
        public int? SubscriptionId { get; set; }
        public Subscription Subscription { get; set; }

        // ==== لقطةُ الإرسال ====
        public string ClientName { get; set; }
        public string Phone { get; set; }

        /// <summary>الهاتف بصيغة واتساب (963… أو مفتاح دولة آخر) — null يعني لا سبيل للإرسال.</summary>
        public string PhoneE164 { get; set; }

        /// <summary>
        /// النصّ كما استقرّ في السجل. كلمة المرور لا تُكتب هنا إطلاقاً: السجلّ يقرأه
        /// كلُ من له حقُّ الرسائل، وكلمةُ مرورٍ فيه تساوي مفتاحَ بيتٍ معلّقاً على الباب.
        /// تُرسل مرةً واحدة في ردِّ الإنشاء أو مباشرةً إلى المزوّد، ويبقى هذا النصّ مموّهاً.
        /// </summary>
        public string Body { get; set; }

        /// <summary>Link = رابط واتساب يفتحه الموظّف. Http = مزوّدٌ يدفع النظام إليه بنفسه.</summary>
        public string Provider { get; set; } = "Link";

        /// <summary>Pending | Sent | Failed | Skipped | Expired — الأخيرةُ انقضتْ صلاحيتُها، لا حُذفتْ.</summary>
        public string Status { get; set; } = "Pending";

        /// <summary>
        /// بصمةُ المنع من التكرار: ترحيبٌ لكل مشترك مرة، وتنبيهٌ لكل دورةِ اشتراك مرة،
        /// وتفعيلٌ لكل تاريخِ انتهاءٍ جديد مرة. الحلقة الخلفية تدقّ كل خمس دقائق،
        /// بلا هذه البصمة لصار كلُّ مشتركٍ يقرأ «باقي لك ثلاثة أيام» ثلتاً وخمسين مرّة.
        /// </summary>
        public string DedupeKey { get; set; }

        public int Attempts { get; set; }

        /// <summary>
        /// أبكرُ لحظةٍ تجوزُ فيها محاولةٌ جديدة، أو null حين لا قادمة: مُرسَلةٌ، أو
        /// مستنفدةُ المحاولاتِ، أو معلّقةٌ على قناةٍ لا تدفعُ نفسَها. بلا هذا العمودِ لا فرق
        /// بين «فشلتْ للتوِّ» و«فشلتْ ولا مُعيدَ لها» — والمسحُ الخلفيُّ يقرأُ المستحقَّ من
        /// الفهرسِ لا من كاملِ الصندوقِ.
        /// </summary>
        public DateTime? NextAttemptAt { get; set; }

        /// <summary>سبب الفشل أو سبب التجاوز — بالعربية، ليُفهم بلا فتح سجلات السيرفر.</summary>
        public string Error { get; set; }

        /// <summary>null حين أنشأتها الحلقةُ الخلفية لا موظّفٌ على شاشة.</summary>
        public int? CreatedByUserId { get; set; }
        public User CreatedByUser { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? SentAt { get; set; }
    }
}
