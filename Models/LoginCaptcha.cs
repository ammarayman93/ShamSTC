using System;
using System.ComponentModel.DataAnnotations.Schema;

namespace ISPSystem.Models
{
    /// <summary>
    /// ورقةُ تحديٍ حسابيٍّ تُطلَبُ من اسمٍ تعثّرَ في كلمةِ سرِّه: لا صورةٌ تُحمَلُ من
    /// الخارجِ ولا مفتاحُ طرفٍ ثالثٍ — المستودعُ يسألُ سؤالاً حسابيّاً صغيراً ويرسمُهُ
    /// بنفسِهِ، فمنعه للتخمينِ الآليِ لا جدارٌ أمامَ بشرٍ.
    ///
    /// لا سرَّ في الصفِّ: العامِلاّنِ والعمليةُ مكشوفانِ لأنَّ السؤالَ كلَّهُ يُعرَضُ على
    /// الشاشةِ أصلاً، والجوابُ يُحسَبُ عندَ التحققِ منهما؛ وما يبقى سرّاً هو رقمُ الورقةِ
    /// وحدَهُ، فيُحفَظُ مبثّقاً (SHA-256) كما تُحفَظُ أوراقُ الرمزِ وروابطُ التفعيلِ قبلَها.
    /// الورقةُ مربوطةٌ بالنساجِ والاسمِ: من حلَّ ورقةَ اسمٍ لا يفتحُ بها اسمَ جارِهِ.
    /// </summary>
    public class LoginCaptcha
    {
        public int Id { get; set; }
        public string TokenHash { get; set; }
        public string AccountType { get; set; }
        public string Username { get; set; }

        /// <summary>
        /// عاملّا السؤالِ. اسمَاهُما مركّبانِ لأنَّ Left/Right كلمتانِ محجوزتانِ في MySQL،
        /// وعمودٌ باسمٍ محجوزٍ لا يُقرَأُ من يدٍ بشريةٍ إلا بينَ شرطةٍ عكسيةٍ.
        /// </summary>
        public int OperandLeft { get; set; }
        public int OperandRight { get; set; }

        /// <summary>نسيجُ العمليةِ وحدَهُ: «+» أو «-» أو «×» (لا قسمةَ، فلا صفرَ قسمةٍ).</summary>
        public string Op { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime ExpiresAt { get; set; }

        /// <summary>مستهلكةٌ حين تفتحُ البابَ أو حين تتجاوزُ سقفَ المحاولةِ عليها.</summary>
        public DateTime? UsedAt { get; set; }
        public string UsedIp { get; set; }

        /// <summary>أجوبةٌ خاطئةٌ على هذهِ الورقةِ وحدَها — تُقتلُ بخامسِها فلا تُجرَّبُ عليها ستٌّ.</summary>
        public int Attempts { get; set; }

        /// <summary>الجوابُ الصحيحُ محسوبٌ من عامِلَيِ السؤالِ لا محفوظٌ: سطرٌ واحدٌ يمنعُ أيَّ انحرافٍ بين العرضِ والفحصِ.</summary>
        [NotMapped]
        public int Answer
        {
            get
            {
                var op = Op ?? "+";
                return op == "-" ? OperandLeft - OperandRight
                     : op == "×" ? OperandLeft * OperandRight
                     : OperandLeft + OperandRight;
            }
        }
    }
}
