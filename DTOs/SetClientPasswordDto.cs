using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    /// <summary>
    /// كلمةُ مرورٍ يُسمّيها الطالبُ بحرفِها لا يُولّدُها الخادمُ: تُستعملُ لتسويةِ بطاقةٍ
    /// على السرِّ الذي يعرفُهُ المشتركُ فعلاً. لا تُوضعُ خاصيةٌ ثانيةٌ فيها ولا تُطبعُ
    /// في أيِّ جوابٍ — من كتبَها لا يحتاجُ أن يستردَّها من الردِّ.
    /// </summary>
    public class SetClientPasswordDto
    {
        [Required(ErrorMessage = "كلمة المرور مطلوبة")]
        [StringLength(64, MinimumLength = 4, ErrorMessage = "كلمة المرور يجب أن تكون بين 4 و64 محرفاً")]
        public string Password { get; set; }
    }
}
