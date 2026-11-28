using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    /// <summary>
    /// لوحة المهام الموحّدة. البطاقة لا تحمل حالةً واحدة بل حالتين: Stage هو العمود
    /// (أربعة أعمدة يمشي عليها العمل)، وStatus هي حالة الكيان الأصلي في جدولِه —
    /// لأن «Scheduled» عند التركيب تعني قيد العمل بينما «InProgress» في الدعم معناها
    /// نفسه، ومن يحرّك البطاقة يجب أن يرى ماذا سيُكتب في الجدول.
    /// </summary>
    public class TaskCardDto
    {
        /// <summary>ticket | install</summary>
        public string Kind { get; set; }
        public int Id { get; set; }
        public string Stage { get; set; }
        public string Status { get; set; }
        public string Title { get; set; }
        public int? ClientId { get; set; }
        public string ClientName { get; set; }
        public string Phone { get; set; }
        public string Priority { get; set; }
        public string Category { get; set; }
        public int? BranchId { get; set; }
        public string BranchName { get; set; }
        public int? AssignedTo { get; set; }
        public string AssignedName { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? ScheduledDate { get; set; }
        public double AgeHours { get; set; }

        /// <summary>موعدٌ مضى والطلب لم يُغلق.</summary>
        public bool Overdue { get; set; }

        /// <summary>اليوم هو موعدها.</summary>
        public bool IsToday { get; set; }
        public bool Unassigned { get; set; }
        public int Replies { get; set; }
        public string Address { get; set; }
        public string RequestNumber { get; set; }
    }

    public class TaskStageDto
    {
        public string Key { get; set; }
        public string Label { get; set; }

        /// <summary>العدّاد من الجدول كلّه، لا من البطاقات المعروضة بعد السقف.</summary>
        public int Count { get; set; }
        public int Unassigned { get; set; }
        public int Overdue { get; set; }
        public List<TaskCardDto> Cards { get; set; } = new();
    }

    public class TaskTechDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Role { get; set; }
        public int Active { get; set; }
        public int DueToday { get; set; }
        public int Overdue { get; set; }
    }

    public class TaskBoardDto
    {
        public DateTime GeneratedAt { get; set; }
        public int Days { get; set; }
        public string Kind { get; set; }
        public int? TechId { get; set; }
        public int? BranchId { get; set; }
        public bool MineOnly { get; set; }
        public int? StaffId { get; set; }
        public List<TaskStageDto> Stages { get; set; } = new();
        public List<TaskTechDto> Techs { get; set; } = new();
        public List<BranchOptionDto> Branches { get; set; } = new();

        /// <summary>بطاقات مقصوصة بسقف العرض — تُخبر المستخدم أن العمود أضخم مما يرى.</summary>
        public bool Trimmed { get; set; }
        public int TotalMatched { get; set; }
    }

    public class BranchOptionDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }

    public class MoveTaskDto
    {
        [Required]
        public string Kind { get; set; }

        [Range(1, int.MaxValue)]
        public int Id { get; set; }

        /// <summary>new | doing | done | closed</summary>
        [Required]
        public string Stage { get; set; }

        /// <summary>null = لا تغيير في المسند.</summary>
        public int? AssignTo { get; set; }

        /// <summary> true = فكّ الإسناد (لا يكفي AssignTo=null لأن معناها «لا تغيير»).</summary>
        public bool Unassign { get; set; }

        public DateTime? ScheduledDate { get; set; }

        [MaxLength(1000)]
        public string Note { get; set; }
    }
}
