using System;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// قالبُ ضبط: مجموعةُ أوامر RouterOS كُتبت مرّة وتُطبَّق على كل جهازٍ جديد.
    ///
    /// الأوامر نصٌّ خام لأن البديل كان قائمةَ حقول لكل أمر — وهو إما أن يتأخر عن
    /// RouterOS أو يُخفي ما لا تعرفه الشاشة. القالبُ لا يحمل عنواناً ولا كلمة مرور:
    /// من يملك الإعدادات لا يملك الوصول، والوصولُ يُدفع في الطلب لا في السجل.
    /// </summary>
    public class MikroTikProvisionProfile
    {
        public int Id { get; set; }

        [MaxLength(120)]
        public string Name { get; set; }

        [MaxLength(400)]
        public string Description { get; set; }

        /// <summary>سطرٌ لكل أمر كامل، كما يُكتب في التيرمنال: ‎/ip address add address=… interface=…</summary>
        public string Commands { get; set; }

        /// <summary>القالب المعروض افتراضاً عند تسجيل جهازٍ جديد — واحدٌ فقط في القاعدة.</summary>
        public bool IsDefault { get; set; }

        public bool IsActive { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }

        /// <summary>آخر تطبيقٍ ناجح جزئياً كان أو كلياً — للعرض لا للمنطق: التكرارُ مسموح.</summary>
        public DateTime? LastAppliedAt { get; set; }
        public string LastAppliedBy { get; set; }
    }
}
