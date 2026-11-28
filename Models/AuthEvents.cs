using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// رابط تفعيل لمرة واحدة: بدل أن تُرسَل كلمة مرور نصّية للعميل عبر الموزّع —
    /// وهو قناة لا يملكها النظام — يُرسل رابطٌ قصير العمر يضع هو به كلمته.
    /// لا يُخزَّن التوكن نفسه بل بصمته: سرقة القاعدة لا تسوّي روابط حيّة،
    /// ولا طريق لاستخراج التوكن من الصف فأيَّ تسريب للـ JSON يفتح البوابة.
    /// الصف دليلٌ يبقى بعد مصرف الرابط (أو بعد حذف الحساب) لأنه شاهِد لا مرجع.
    /// </summary>
    public class ActivationLink
    {
        public int Id { get; set; }
        public string TokenHash { get; set; }
        /// <summary>client | user — بوابتا الدخول مساران منفصلان، والرابط لا يُخلط بينهما.</summary>
        public string AccountType { get; set; } = "client";
        public int AccountId { get; set; }
        public string Username { get; set; }
        /// <summary>portal (تفعيل أول دخول) | reset (نسيان كلمة المرور).</summary>
        public string Purpose { get; set; } = "portal";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime ExpiresAt { get; set; }
        public DateTime? UsedAt { get; set; }
        public string UsedIp { get; set; }
        public DateTime? RevokedAt { get; set; }
        public int? CreatedById { get; set; }
        public string CreatedByName { get; set; }
        public string Notes { get; set; }
    }

    /// <summary>
    /// عدّاد محاولات الدخول الفاشلة لكل اسم حساب. مفتاحه الاسم لا المعرّف لأن أكثر
    /// التخمين يقع على أسماء لا وجود لها أصلاً، ولا صفّ لمستخدمٍ مجهول في جدول Users.
    /// القفل مؤقّت وزائل بنفسه: القفل الدائم يجعل من اسم الأدمن العام سلاحاً لإغلاق
    /// باب الإدارة، فنافذةٌ قصيرة مع سجلٍ وفكٍّ بيد الموظف هي التوازن المطلوب.
    /// </summary>
    public class AuthLockout
    {
        public int Id { get; set; }
        public string AccountType { get; set; }
        public string Username { get; set; }
        public int FailedAttempts { get; set; }
        public DateTime? LastFailureAt { get; set; }
        public DateTime? LockedUntil { get; set; }
        public string LastIp { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }
}
