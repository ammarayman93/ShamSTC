using System;
using System.Text.Json.Serialization;

namespace ISPSystem.Models
{
    public class User
    {
        public int Id { get; set; }
        public string Username { get; set; }
        [JsonIgnore]
        public string Password { get; set; }
        public string FullName { get; set; }
        public string Phone { get; set; }
        public string Email { get; set; }
        public string Role { get; set; } = "Employee"; // Admin, Accountant, Employee, Support
        public string Status { get; set; } = "Active";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? LastLogin { get; set; }
        public int? CreatedBy { get; set; }

        /// <summary>
        /// الفرع الذي يعمل منه الموظّف يومياً: افتراضي الفلترة، وافتراضي وسم مستنداته.
        /// لا يعني وحده أنه لا يرى غيره — «BranchScope» هو ما يفرّق الموظّف المحدود
        /// عن موظّف يعمل في أكثر من مركز.
        /// </summary>
        public int? BranchId { get; set; }
        public Branch Branch { get; set; }

        /// <summary>
        /// All = يرى كل المراكز (المالك والمحاسب المركزي)، Assigned = مراكزَ معدودة.
        /// الافتراضي All عمداً: مستخدمو قاعدة قائمة بلا إسناد يجدون أنفسهم مقفلين
        /// على فراغ لو كان الافتراض Assigned، والفراغ يبدو خللاً في النظام لا نقصاً في بياناته.
        /// دور Admin يتجاوز هذا الحقل دائماً.
        /// </summary>
        public string BranchScope { get; set; } = "All";

        /// <summary>المراكز الإضافية لموظّفٍ يبيع ويفعّل في أكثر من مركز.</summary>
        public ICollection<UserBranchAccess> BranchAccesses { get; set; }
    }
}