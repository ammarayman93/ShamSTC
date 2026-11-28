using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    /// <summary>
    /// قسم في الهيكل التنظيمي. الشجرة هنا لا في أسماء الأقسام: «شبكة» و«الشبكة»
    /// نصّان مختلفان في جدول الموظفين، ولا يجعلانهما قسماً واحداً.
    /// الفرع اختياري — القسم قد يمتدّ على عدة فروع أو يكون مركزياً لا فرع له.
    /// </summary>
    public class Department
    {
        public int Id { get; set; }

        /// <summary>رمز قصير فريد (NET، FIN) يُستخدم في التقارير وعلى الشاشة</summary>
        public string Code { get; set; }

        public string Name { get; set; }

        /// <summary>القسم الأعلى؛ فارغ = قسم رئيسي</summary>
        public int? ParentId { get; set; }

        public int? BranchId { get; set; }

        /// <summary>اسم مسؤول القسم كما يُكتب على اللوحة. ربطه بموظف يتم عبر الموظف نفسه</summary>
        public string ManagerName { get; set; }

        public string Description { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }

        public Department Parent { get; set; }
        public Branch Branch { get; set; }
        public ICollection<Department> Children { get; set; }
        public ICollection<Employee> Employees { get; set; }
    }

    /// <summary>
    /// طلب إجازة لموظف عن فترة كاملة. الموافقة تكتب أيام الدوام المغطّاة «إجازة»
    /// في سجل الحضور، فلا يُخصم راتبُ موظف أجازته معتمدة، وتبقى الإجازة بدون
    /// أجر استثناءً يُحسب غياباً لأن أجرها مستحقّ الغياب أصلاً.
    ///
    /// الأيام تُحسب من وردية الموظف (أيام العمل) لا من التقويم، فأسبوع إجازة
    /// الخميس والجمعة لا يأكل من رصيده يومين.
    /// </summary>
    public class LeaveRequest
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }

        /// <summary>Annual / Sick / Emergency / Unpaid / Official</summary>
        public string Type { get; set; } = "Annual";

        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }

        /// <summary>أيام العمل المشحونة على الرصيد — تُحفظ لحظة الطلب حتى لو تغيّرت الوردية لاحقاً</summary>
        public decimal Days { get; set; }

        /// <summary>Pending / Approved / Rejected / Cancelled</summary>
        public string Status { get; set; } = "Pending";

        public string Reason { get; set; }
        public string DecisionNote { get; set; }

        /// <summary>مستخدم الموظف الذي اعتمد أو رفض (لا يُخزَّن اسم فقط حتى يبقى القرار منسوباً)</summary>
        public int? DecidedBy { get; set; }
        public DateTime? DecidedAt { get; set; }
        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }

        public Employee Employee { get; set; }
    }
}
