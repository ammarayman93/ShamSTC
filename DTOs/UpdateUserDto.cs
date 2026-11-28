using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    public class UpdateUserDto
    {
        [Required]
        [StringLength(100)]
        public string FullName { get; set; }

        [Phone]
        public string Phone { get; set; }

        [EmailAddress]
        public string Email { get; set; }

        public string Role { get; set; }

        /// <summary>Active / Inactive / Suspended</summary>
        public string Status { get; set; }

        /// <summary>اختياري — إذا أُرسل يتم تغيير كلمة المرور</summary>
        [MinLength(4)]
        public string Password { get; set; }

        /// <summary>
        /// تخصيص صلاحيات (اختياري).
        /// إن أُرسلت تُستبدل تخصيصات المستخدم.
        /// Admin يتجاهل التخصيص.
        /// </summary>
        public List<UserPermissionInputDto> Permissions { get; set; }

        /// <summary>فرع الموظّف (مركزه الأصلي الذي تُوسم به مستنداته).</summary>
        public int? BranchId { get; set; }

        /// <summary>All = كل المراكز؛ Assigned = المحدّدون في BranchIds فقط.</summary>
        public string BranchScope { get; set; }

        /// <summary>
        /// مراكز مفوّضة إضافةً إلى فرع الموظّف. null = لا تغيير، وقائمة فارغة = إلغاء
        /// كل تفويض: التفويض قرارٌ صريح فلا يُلغى بصيغة الغائب.
        /// </summary>
        public List<int> BranchIds { get; set; }
    }

    public class UserPermissionInputDto
    {
        public string Code { get; set; }
        public bool IsGranted { get; set; } = true;
    }
}
