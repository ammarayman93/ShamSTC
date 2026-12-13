using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    // ===================== الموظفون =====================

    public class CreateEmployeeDto
    {
        [Required(ErrorMessage = "اسم الموظف مطلوب")]
        [MaxLength(150)]
        public string FullName { get; set; }

        [MaxLength(20)]
        public string NationalId { get; set; }

        [MaxLength(30)]
        public string Phone { get; set; }

        [MaxLength(100)]
        public string JobTitle { get; set; }

        [MaxLength(80)]
        public string Department { get; set; }

        /// <summary>القسم في الهيكل التنظيمي (اختياري، يبقي العمود النصي للشريط السريع).</summary>
        public int? DepartmentId { get; set; }

        /// <summary>المدير المباشر من جدول الموظفين.</summary>
        public int? ManagerId { get; set; }

        /// <summary>رصيد السنوية المستحقّ في السنة. 21 يوماً هو الافتراضي المتعارف عليه.</summary>
        [Range(0, 366)]
        public int? AnnualLeaveDays { get; set; } = 21;

        public DateTime HireDate { get; set; } = DateTime.Today;

        [Range(0, 999999999)]
        public decimal BaseSalary { get; set; }

        /// <summary>عملةُ الراتب: فراغُه دولارٌ للملف الجديد. الليرةُ تُقبل راتباً قديماً
        /// أو صراحةً، ولا تُقبل عملةٌ سادسة تُجمَع مع الدفاتر في خانةٍ واحدة.</summary>
        [MaxLength(8)]
        public string SalaryCurrency { get; set; }

        public int? ShiftId { get; set; }

        /// <summary>معرّف المستخدم المرتبط بحساب الدخول (اختياري).</summary>
        public int? UserId { get; set; }

        [MaxLength(50)]
        public string FingerprintPin { get; set; }

        [MaxLength(20)]
        public string Status { get; set; } = "Active";

        [MaxLength(500)]
        public string Notes { get; set; }
    }

    public class UpdateEmployeeDto
    {
        [Required(ErrorMessage = "اسم الموظف مطلوب")]
        [MaxLength(150)]
        public string FullName { get; set; }

        [MaxLength(20)]
        public string NationalId { get; set; }

        [MaxLength(30)]
        public string Phone { get; set; }

        [MaxLength(100)]
        public string JobTitle { get; set; }

        [MaxLength(80)]
        public string Department { get; set; }

        public int? DepartmentId { get; set; }

        public int? ManagerId { get; set; }

        /// <summary>null في التعديل = إبقاء الرصيد المحفوظ، فحقل منسي لا يصفّر رصيد موظف.</summary>
        [Range(0, 366)]
        public int? AnnualLeaveDays { get; set; }

        public DateTime HireDate { get; set; } = DateTime.Today;

        [Range(0, 999999999)]
        public decimal BaseSalary { get; set; }

        /// <summary>تغييرُ عملة الراتب. رقمٌ ليرِيٌّ يُقرأ دولارياً بلا سعرٍ يُحوّله
        /// يرفع الراتبَ عشراتِ المرّات بصمت، فلا يُقبل التغييرُ إلا مع
        /// SalaryConversionRate أو مع SalariesRewritten تصريحاً بأن الراتبَ المرسَل
        /// مكتوبٌ بالعملة الجديدة.</summary>
        [MaxLength(8)]
        public string SalaryCurrency { get; set; }

        /// <summary>كم تبلغ الليرةُ الدولارَ الواحد، لتحويل الراتب عند تغيير العملة.</summary>
        public decimal? SalaryConversionRate { get; set; }

        /// <summary>تصريحُ المُدخِل بأن الراتبَ المرسَل كُتب أصلاً بالعملة الجديدة.</summary>
        public bool? SalariesRewritten { get; set; }

        public int? ShiftId { get; set; }
        public int? UserId { get; set; }

        [MaxLength(50)]
        public string FingerprintPin { get; set; }

        [MaxLength(20)]
        public string Status { get; set; } = "Active";

        [MaxLength(500)]
        public string Notes { get; set; }
    }

    // ===================== الورديات =====================

    public class SaveShiftDto
    {
        [Required(ErrorMessage = "اسم الوردية مطلوب")]
        [MaxLength(80)]
        public string Name { get; set; }

        /// <summary>"08:00" — يُقرأ أيضاً من الوقت بصيغة HH:mm:ss</summary>
        [Required(ErrorMessage = "بداية الدوام مطلوبة")]
        public string StartTime { get; set; }

        [Required(ErrorMessage = "نهاية الدوام مطلوبة")]
        public string EndTime { get; set; }

        [Range(0, 240)]
        public int GraceMinutes { get; set; } = 10;

        /// <summary>سبعة أرقام الأحد→السبت، 1 = يوم عمل</summary>
        [RegularExpression("^[01]{7}$", ErrorMessage = "أيام العمل يجب أن تكون 7 أرقام (0 أو 1)")]
        public string WorkDays { get; set; } = "1111100";

        public bool IsActive { get; set; } = true;
    }

    // ===================== الحضور =====================

    public class SaveAttendanceDto
    {
        [Required]
        public int EmployeeId { get; set; }

        [Required]
        public DateTime Date { get; set; }

        /// <summary>"08:05" أو وقت كامل. null = بلا دخول.</summary>
        public string CheckIn { get; set; }

        public string CheckOut { get; set; }

        [MaxLength(20)]
        public string Status { get; set; }

        [Range(0, 600)]
        public int? OvertimeMinutes { get; set; }

        [MaxLength(300)]
        public string Notes { get; set; }
    }

    /// <summary>توليد أيام الحضور تلقائياً من البصمات الخام لفترة معينة.</summary>
    public class RebuildAttendanceDto
    {
        [Required]
        public DateTime From { get; set; }

        [Required]
        public DateTime To { get; set; }

        /// <summary>null = كل الموظفين النشطين.</summary>
        public int? EmployeeId { get; set; }

        /// <summary>
        /// true = كل يوم عمل بلا بصمة يُسجَّل غياباً. افتراضياً false، لأن نسيان ختم
        /// الخروج يومياً سيحوّل الموظف إلى غائب ويخصم راتبه بلا مراجعة.
        /// </summary>
        public bool MarkMissingDaysAbsent { get; set; } = false;
    }

    // ===================== الإضافات والخصومات =====================

    public class CreateAdjustmentDto
    {
        [Required]
        public int EmployeeId { get; set; }

        [Required(ErrorMessage = "النوع مطلوب (Addition أو Deduction)")]
        [MaxLength(10)]
        public string Type { get; set; }

        [Required]
        [MaxLength(40)]
        public string Category { get; set; } = "Other";

        [Range(0.01, 999999999, ErrorMessage = "المبلغ يجب أن يكون أكبر من صفر")]
        public decimal Amount { get; set; }

        [Required(ErrorMessage = "السبب مطلوب")]
        [MaxLength(250)]
        public string Reason { get; set; }

        public DateTime Date { get; set; } = DateTime.Today;
    }

    // ===================== الهيكل التنظيمي =====================

    public class SaveDepartmentDto
    {
        [Required(ErrorMessage = "اسم القسم مطلوب")]
        [MaxLength(120)]
        public string Name { get; set; }

        /// <summary>رمز قصير فريد (NET، FIN). blank = بلا رمز.</summary>
        [MaxLength(30)]
        public string Code { get; set; }

        public int? ParentId { get; set; }
        public int? BranchId { get; set; }

        [MaxLength(120)]
        public string ManagerName { get; set; }

        [MaxLength(300)]
        public string Description { get; set; }

        public bool IsActive { get; set; } = true;
    }

    // ===================== الإجازات =====================

    public class CreateLeaveDto
    {
        [Required]
        public int EmployeeId { get; set; }

        [Required(ErrorMessage = "نوع الإجازة مطلوب")]
        [RegularExpression("^(Annual|Sick|Emergency|Unpaid|Official)$", ErrorMessage = "نوع الإجازة غير معروف")]
        public string Type { get; set; } = "Annual";

        [Required]
        public DateTime StartDate { get; set; }

        [Required]
        public DateTime EndDate { get; set; }

        [MaxLength(300)]
        public string Reason { get; set; }
    }

    public class LeaveDecisionDto
    {
        [MaxLength(300)]
        public string Note { get; set; }

        /// <summary>
        /// اعتماد يتجاوز الرصيد المتبقي. بلا هذه العلامة يُرفض الطلب برسالة تحسب العجز:
        /// الرصيد قرار مالي، فلا يُتجاوَز بنقرة عابرة.
        /// </summary>
        public bool Force { get; set; }
    }

    // ===================== مسير الرواتب =====================

    public class GeneratePayrollOptions
    {
        public bool DeductForAbsence { get; set; } = true;
        public bool DeductForLate { get; set; } = false;
        public bool PayOvertime { get; set; } = false;

        [Range(1, 3)]
        public decimal OvertimeMultiplier { get; set; } = 1.25m;
    }

    public class GeneratePayrollDto : GeneratePayrollOptions
    {
        [Range(2000, 2999)]
        public int Year { get; set; } = DateTime.Today.Year;

        [Range(1, 12)]
        public int Month { get; set; } = DateTime.Today.Month;
    }

    public class PayPayrollDto
    {
        /// <summary>صندوقُ الصرف. فراغُه = صندوقٌ نشطٌ بعملةِ المسير (أو بـSettlementCurrency).
        /// اختيارُ صندوقِ الليرة لمسيرةٍ دولاريٍّ ليس خطأً بل هو «الدفع بالسوري» نفسه.</summary>
        public int? CashBoxId { get; set; }

        /// <summary>عملةُ الدفع المطلوبة حين لا يُختار صندوقٌ بعينِه.</summary>
        [MaxLength(8)]
        public string SettlementCurrency { get; set; }

        /// <summary>كم ليرةً للدولار لحظةَ الصرف. فراغُه = آخرُ سعرٍ مسجَّل، وبلا سجلٍ
        /// يُرفض الصرفُ بدل أن يُقيَّم الراتبُ بليرةٍ واحدة.</summary>
        public decimal? ExchangeRate { get; set; }

        /// <summary>سعرُ عملةِ صندوقِ الدفع نفسِه، إن كان صندوقَ عملةٍ أجنبية.</summary>
        public decimal? SettlementRate { get; set; }
    }

    /// <summary>بصمة خام واحدة كما تصل من الجهاز أو من ملف مُصدَّر منه.</summary>
    public class PunchDto
    {
        [Required(ErrorMessage = "رقم الموظف على الجهاز مطلوب")]
        [MaxLength(50)]
        public string Pin { get; set; }

        [Required(ErrorMessage = "وقت البصمة مطلوب")]
        public DateTime Time { get; set; }

        /// <summary>In / Out، وأي قيمة أخرى تُسجَّل Unknown.</summary>
        [MaxLength(10)]
        public string Type { get; set; }

        /// <summary>معرّف السجل عند الجهاز، يمنع تكرار البصمة عند إعادة السحب.</summary>
        [MaxLength(100)]
        public string ExternalId { get; set; }
    }

    public class SaveIngestPunchesDto
    {
        public int? DeviceId { get; set; }

        [Required(ErrorMessage = "أرسل قائمة البصمات")]
        public List<PunchDto> Punches { get; set; }
    }

    /// <summary>بلاغُ عاملِ السحب عن دورةِ اتصالٍ بجهاز: نجحت أم لا، وبأيِّ سببٍ مختصر.</summary>
    public class IngestDeviceStatusDto
    {
        [Required]
        public int DeviceId { get; set; }

        public bool Ok { get; set; }

        [MaxLength(300)]
        public string Message { get; set; }
    }

    // ===================== أجهزة البصمة =====================

    public class SaveFingerprintDeviceDto
    {
        [Required(ErrorMessage = "اسم الجهاز مطلوب")]
        [MaxLength(100)]
        public string Name { get; set; }

        [MaxLength(150)]
        public string Location { get; set; }

        [MaxLength(80)]
        public string Model { get; set; }

        /// <summary>Pull = البرنامج يسحب البصمات، Push = الجهاز يدفعها لمنفذ الاستقبال.</summary>
        [RegularExpression("^(Pull|Push)$", ErrorMessage = "البروتوكول Pull أو Push")]
        public string Protocol { get; set; } = "Pull";

        [MaxLength(64)]
        public string IpAddress { get; set; }

        [Range(1, 65535)]
        public int Port { get; set; } = 4370;

        [MaxLength(100)]
        public string ApiUsername { get; set; }

        /// <summary>null في التعديل = إبقاء الكلمة المحفوظة. لا تُعاد أبداً في أي رد.</summary>
        [MaxLength(100)]
        public string ApiPassword { get; set; }

        [MaxLength(100)]
        public string SerialNumber { get; set; }

        public bool IsActive { get; set; } = true;
    }
}
