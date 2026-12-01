using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    /// <summary>
    /// ملف الموظف. يبقى جدول Users مسؤولاً عن الدخول والصلاحيات،
    /// وهذا الجدول يحمل بيانات الدوام والراتب فقط، مربوطاً اختيارياً بحساب مستخدم.
    /// </summary>
    public class Employee
    {
        public int Id { get; set; }
        public int? UserId { get; set; }
        public string FullName { get; set; }
        public string NationalId { get; set; }
        public string Phone { get; set; }
        public string JobTitle { get; set; }
        public string Department { get; set; }

        /// <summary>
        /// القسم في الهيكل التنظيمي. العمود النصي «Department» يبقى للشريط السريع
        /// والأرقام القديمة، وهذا الربط هو ما يجعل «كم موظفاً في قسم الشبكة؟» سؤالاً
        /// له جواب واحد.
        /// </summary>
        public int? DepartmentId { get; set; }

        /// <summary>المدير المباشر — موظف آخر، لتظهر سلسلة الاعتماد في الشجرة</summary>
        public int? ManagerId { get; set; }

        /// <summary>رصيد الإجازة السنوية المستحقّة في السنة. صفر = لا سنوية لهذا الموظف</summary>
        public int AnnualLeaveDays { get; set; } = 21;

        public DateTime HireDate { get; set; } = DateTime.Today;
        public decimal BaseSalary { get; set; }

        /// <summary>
        /// عملةُ الراتب. الفراغُ راتبٌ قديمٌ بالليرة لا يُعاد تفسيره، والجديدةُ دولارٌ.
        /// عملةُ الراتب ليست عملةَ الجيب: الصرفُ قد يقع ليراتٍ بسعرِ لحظته.
        /// </summary>
        public string SalaryCurrency { get; set; }

        public int? ShiftId { get; set; }

        /// <summary>الرقم/المعرّف الذي يُخزّنه جهاز البصمة للإصبع نفسه على كل الأجهزة.</summary>
        public string FingerprintPin { get; set; }

        /// <summary>Active أو Inactive — الموظف غير النشط لا يدخل في مسير الرواتب.</summary>
        public string Status { get; set; } = "Active";
        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }

        public User User { get; set; }
        public Shift Shift { get; set; }
        public Department DepartmentRef { get; set; }
        public Employee Manager { get; set; }
        public ICollection<Employee> Subordinates { get; set; }
        public ICollection<AttendanceRecord> AttendanceRecords { get; set; }
        public ICollection<SalaryAdjustment> Adjustments { get; set; }
        public ICollection<LeaveRequest> Leaves { get; set; }
    }

    /// <summary>وردية عمل: بداية ونهاية ومهلة tolerance وأيام العمل.</summary>
    public class Shift
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public TimeSpan StartTime { get; set; }
        public TimeSpan EndTime { get; set; }

        /// <summary>دقائق بعد StartTime لا تُحسب تأخيراً.</summary>
        public int GraceMinutes { get; set; } = 10;

        /// <summary>سبعة أرقام من الأحد إلى السبت، 1 = يوم عمل. مثال: 1111100</summary>
        public string WorkDays { get; set; } = "1111100";

        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public ICollection<Employee> Employees { get; set; }
    }

    /// <summary>سجل يوم واحد لموظف واحد. قيد وحيد لكل (موظف، يوم).</summary>
    public class AttendanceRecord
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public DateTime CheckDate { get; set; }
        public DateTime? FirstCheckIn { get; set; }
        public DateTime? LastCheckOut { get; set; }
        public int WorkedMinutes { get; set; }
        public int LateMinutes { get; set; }
        public int EarlyLeaveMinutes { get; set; }

        /// <summary>Present / Late / Absent / Leave / Holiday / Off</summary>
        public string Status { get; set; } = "Present";

        /// <summary>Device من جهاز البصمة، Manual بإدخال موظف، Auto غياب حُسب لأن لا بصمة في يوم عمل.</summary>
        public string Source { get; set; } = "Manual";

        public int? DeviceId { get; set; }

        /// <summary>الإجازة المعتمدة التي كتبت هذا اليوم. إلغاؤها يحذف اليوم، لا بصمة موظف</summary>
        public int? LeaveRequestId { get; set; }

        public int? OvertimeMinutes { get; set; }
        public string Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }

        public Employee Employee { get; set; }
    }

    /// <summary>
    /// جهاز بصمة موصول على السيرفر. كلمة مرور الجهاز تُخزَّن مشفّرة ولا تخرج في أي رد.
    /// </summary>
    public class FingerprintDevice
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Location { get; set; }
        public string Model { get; set; }

        /// <summary>Push يستقبل من الجهاز عبر /api/attendance/push، Pull يسحب منه البرنامج.</summary>
        public string Protocol { get; set; } = "Pull";

        public string IpAddress { get; set; }
        public int Port { get; set; } = 4370;
        public string ApiUsername { get; set; }
        public string ApiPassword { get; set; }
        public string SerialNumber { get; set; }
        public bool IsActive { get; set; } = true;
        public bool IsOnline { get; set; }
        public DateTime? LastSeenAt { get; set; }
        public string LastError { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public ICollection<AttendanceLog> AttendanceLogs { get; set; }
    }

    /// <summary>البصمة الخام كما وصلت من الجهاز، قبل تحويلها إلى سجل يومي.</summary>
    public class AttendanceLog
    {
        public int Id { get; set; }
        public int? DeviceId { get; set; }
        public int? EmployeeId { get; set; }
        public string Pin { get; set; }
        public DateTime PunchTime { get; set; }

        /// <summary>In / Out / Unknown</summary>
        public string PunchType { get; set; } = "Unknown";

        /// <summary>معرّف السجل كما يبعثه الجهاز، لمنع تكرار نفس البصمة عند إعادة السحب.</summary>
        public string SourceLogId { get; set; }

        public bool IsProcessed { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public FingerprintDevice Device { get; set; }
        public Employee Employee { get; set; }
    }

    /// <summary>إضافة أو خصم يُحلَّل مع مسير شهر معين.</summary>
    public class SalaryAdjustment
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public int? PayrollRunId { get; set; }

        /// <summary>Addition أو Deduction</summary>
        public string Type { get; set; } = "Addition";

        /// <summary>Bonus / Overtime / Incentive / Absence / Late / Penalty / Loan / Advance / Other</summary>
        public string Category { get; set; } = "Other";

        /// <summary>
        /// الحركة من توليد البرنامج (غياب/تأخير/إضافي). تُحذف ويُعاد توليدها مع المسير،
        /// بعكس حركة يدوية كتبها موظف بنفس التصنيف فتبقى.
        /// </summary>
        public bool IsAuto { get; set; }

        public decimal Amount { get; set; }
        public string Reason { get; set; }
        public DateTime Date { get; set; } = DateTime.Today;
        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public Employee Employee { get; set; }
        public PayrollRun PayrollRun { get; set; }
    }

    /// <summary>مسير رواتب شهر واحد. فريد لكل (سنة، شهر).</summary>
    public class PayrollRun
    {
        public int Id { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }

        /// <summary>Draft ثم Approved ثم Paid، أو Cancelled.</summary>
        public string Status { get; set; } = "Draft";

        public int EmployeeCount { get; set; }
        public decimal BaseTotal { get; set; }
        public decimal AdditionsTotal { get; set; }
        public decimal DeductionsTotal { get; set; }
        public decimal NetTotal { get; set; }

        /// <summary>
        /// عملةُ المسير، تُختام مع أسطره لحظةَ التوليد. لا يُمزج دولارٌ وليرةٌ في صافٍ
        /// واحد، والفراغُ مسيرٌ قديمٌ بالليرة.
        /// </summary>
        public string Currency { get; set; }

        /// <summary>سعرُ عملةِ المستند إلى الليرة لحظةَ الصرف، محفوظٌ لا مستعاد.</summary>
        public decimal? ExchangeRate { get; set; }

        /// <summary>قيمةُ الصافي بالليرة — ما يقرؤه الدفترُ والميزان.</summary>
        public decimal NetBase { get; set; }

        /// <summary>لقطةُ التسوية: العملةُ والعددُ اللذان خرجا من الصندوق فعلاً.</summary>
        public string SettlementCurrency { get; set; }
        public decimal? SettlementRate { get; set; }
        public decimal? SettlementAmount { get; set; }

        public string Notes { get; set; }
        public int? CreatedBy { get; set; }
        public int? PaidBy { get; set; }
        public int? CashBoxId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? ApprovedAt { get; set; }
        public DateTime? PaidAt { get; set; }

        public ICollection<PayrollItem> Items { get; set; }
    }

    /// <summary>سطر موظف واحد داخل المسير. الأرقام مجمّدة لحظة التوليد.</summary>
    public class PayrollItem
    {
        public int Id { get; set; }
        public int PayrollRunId { get; set; }
        public int EmployeeId { get; set; }
        public decimal BaseSalary { get; set; }
        public decimal Additions { get; set; }
        public decimal Deductions { get; set; }
        public decimal Net { get; set; }
        public int PresentDays { get; set; }
        public int AbsentDays { get; set; }
        public int LateMinutes { get; set; }
        public int OvertimeMinutes { get; set; }
        public string Notes { get; set; }

        public PayrollRun PayrollRun { get; set; }
        public Employee Employee { get; set; }
    }
}
