using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// ملف الموظفين والورديات. جدول Users يبقى صاحب الدخول والصلاحيات،
    /// وهنا فقط بيانات الدوام والراتب.
    /// </summary>
    [ApiController]
    [Route("api/hr")]
    [Authorize(Policy = "Staff")]
    [HasPermission("hr.employees.view")]
    public class HrEmployeesController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly HrService _hr;

        public HrEmployeesController(AppDbContext context, AuditService audit, HrService hr)
        {
            _context = context;
            _audit = audit;
            _hr = hr;
        }

        // ===================== الموظفون =====================

        [HttpGet("employees")]
        public async Task<IActionResult> GetEmployees([FromQuery] string search, [FromQuery] string status,
            [FromQuery] int? shiftId, [FromQuery] int page = 1, [FromQuery] int pageSize = 25)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 200) pageSize = 25;

            var q = _context.Employees.Include(e => e.Shift).AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(status))
                q = q.Where(e => e.Status == status);
            if (shiftId.HasValue)
                q = q.Where(e => e.ShiftId == shiftId.Value);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(e => e.FullName.Contains(s)
                                 || (e.Phone != null && e.Phone.Contains(s))
                                 || (e.JobTitle != null && e.JobTitle.Contains(s))
                                 || (e.Department != null && e.Department.Contains(s))
                                 || (e.DepartmentRef != null && e.DepartmentRef.Name.Contains(s))
                                 || (e.FingerprintPin != null && e.FingerprintPin.Contains(s)));
            }

            var total = await q.CountAsync();
            var items = await q.OrderBy(e => e.FullName).ThenBy(e => e.Id)
                .Skip(Paging.Offset(page, pageSize)).Take(pageSize)
                .Select(e => new
                {
                    e.Id,
                    e.FullName,
                    e.Phone,
                    e.JobTitle,
                    e.Department,
                    e.DepartmentId,
                    DepartmentName = e.DepartmentRef != null ? e.DepartmentRef.Name : e.Department,
                    e.ManagerId,
                    ManagerName = e.Manager != null ? e.Manager.FullName : null,
                    e.AnnualLeaveDays,
                    e.HireDate,
                    e.BaseSalary,
                    DailySalary = e.BaseSalary / HrService.SalaryDaysPerMonth,
                    // الشرطُ هنا لا دالةٌ سي#: الإسقاطُ يُترجَم في القاعدة، ودعوتُ
                    // SalaryPricing من داخله كانت تسحبُ جدولَ الموظفين كاملاً إلى الذاكرة.
                    SalaryCurrency = e.SalaryCurrency == "USD" ? "USD" : "SYP",
                    SalaryCurrencyLabel = e.SalaryCurrency == "USD" ? "دولار" : "ليرة",
                    e.Status,
                    e.ShiftId,
                    ShiftName = e.Shift != null ? e.Shift.Name : null,
                    e.FingerprintPin,
                    e.UserId,
                    Username = e.User != null ? e.User.Username : null
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new { items, total, page, pageSize }));
        }

        [HttpGet("employees/{id}")]
        public async Task<IActionResult> GetEmployee(int id)
        {
            var e = await _context.Employees.Include(x => x.Shift).Include(x => x.User)
                .Include(x => x.DepartmentRef).Include(x => x.Manager)
                .AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (e == null)
                return NotFound(ApiResponse<string>.Fail("الموظف غير موجود"));

            var from = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

            var attendance = await _context.AttendanceRecords.AsNoTracking()
                .Where(a => a.EmployeeId == id && a.CheckDate >= from)
                .GroupBy(a => a.Status)
                .Select(g => new { status = g.Key, days = g.Count() })
                .ToListAsync();

            var adjustments = await _context.SalaryAdjustments.AsNoTracking()
                .Where(a => a.EmployeeId == id)
                .OrderByDescending(a => a.Date).ThenByDescending(a => a.Id)
                .Take(20)
                .Select(a => new { a.Id, a.Type, a.Category, a.Amount, a.Reason, a.Date, a.PayrollRunId })
                .ToListAsync();

            var leaves = await _context.LeaveRequests.AsNoTracking()
                .Where(l => l.EmployeeId == id)
                .OrderByDescending(l => l.StartDate).ThenByDescending(l => l.Id)
                .Take(20)
                .Select(l => new
                {
                    l.Id,
                    l.Type,
                    l.StartDate,
                    l.EndDate,
                    l.Days,
                    l.Status,
                    l.Reason
                })
                .ToListAsync();

            var balance = await _hr.AnnualBalanceAsync(id, DateTime.Today.Year);

            return Ok(ApiResponse<object>.Ok(new
            {
                e.Id,
                e.FullName,
                e.NationalId,
                e.Phone,
                e.JobTitle,
                e.Department,
                e.DepartmentId,
                DepartmentName = e.DepartmentRef != null ? e.DepartmentRef.Name : e.Department,
                e.ManagerId,
                ManagerName = e.Manager != null ? e.Manager.FullName : null,
                e.AnnualLeaveDays,
                e.HireDate,
                e.BaseSalary,
                DailySalary = e.BaseSalary / HrService.SalaryDaysPerMonth,
                SalaryCurrency = SalaryPricing.Effective(e.SalaryCurrency),
                SalaryCurrencyLabel = SalaryPricing.Label(e.SalaryCurrency),
                e.Status,
                e.ShiftId,
                ShiftName = e.Shift != null ? e.Shift.Name : null,
                e.FingerprintPin,
                e.UserId,
                Username = e.User != null ? e.User.Username : null,
                e.Notes,
                e.CreatedAt,
                e.UpdatedAt,
                thisMonth = attendance,
                adjustments,
                leaves,
                leaveBalance = new { entitled = balance.Entitled, used = balance.Used, pending = balance.Pending }
            }));
        }

        [HttpPost("employees")]
        [HasPermission("hr.employees.manage")]
        public async Task<IActionResult> Create([FromBody] CreateEmployeeDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.FullName))
                return BadRequest(ApiResponse<string>.Fail("اسم الموظف مطلوب"));

            var error = await ValidateAsync(null, dto.Phone, dto.NationalId, dto.FingerprintPin,
                dto.ShiftId, dto.UserId, dto.Status, dto.DepartmentId, dto.ManagerId, dto.AnnualLeaveDays);
            if (error != null) return error;

            string salaryCurrency;
            try
            {
                salaryCurrency = string.IsNullOrWhiteSpace(dto.SalaryCurrency)
                    ? SalaryPricing.Default
                    : SalaryPricing.EnsurePayable(dto.SalaryCurrency);
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }

            var employee = new Employee
            {
                FullName = dto.FullName.Trim(),
                NationalId = Trim(dto.NationalId),
                Phone = Trim(dto.Phone),
                JobTitle = Trim(dto.JobTitle),
                Department = Trim(dto.Department),
                DepartmentId = dto.DepartmentId,
                ManagerId = dto.ManagerId,
                AnnualLeaveDays = Math.Max(0, dto.AnnualLeaveDays ?? 21),
                HireDate = dto.HireDate == default ? DateTime.Today : dto.HireDate.Date,
                BaseSalary = dto.BaseSalary,
                // ملفٌّ جديدٌ على دولار: الرواتبُ كلُها بالدولار، والليرةُ استثناءٌ يُصرَّح به.
                SalaryCurrency = salaryCurrency,
                ShiftId = dto.ShiftId,
                UserId = dto.UserId,
                FingerprintPin = Trim(dto.FingerprintPin),
                Status = string.IsNullOrWhiteSpace(dto.Status) ? "Active" : dto.Status.Trim(),
                Notes = Trim(dto.Notes),
                CreatedAt = DateTime.Now
            };

            _context.Employees.Add(employee);
            await _context.SaveChangesAsync();

            await _audit.Log("Create", "Employee", employee.Id, employee.FullName);
            return Ok(ApiResponse<object>.Ok(new { employee.Id, employee.FullName }, "تم إضافة الموظف"));
        }

        [HttpPut("employees/{id}")]
        [HasPermission("hr.employees.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateEmployeeDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.FullName))
                return BadRequest(ApiResponse<string>.Fail("اسم الموظف مطلوب"));

            var employee = await _context.Employees.FirstOrDefaultAsync(e => e.Id == id);
            if (employee == null)
                return NotFound(ApiResponse<string>.Fail("الموظف غير موجود"));

            var error = await ValidateAsync(id, dto.Phone, dto.NationalId, dto.FingerprintPin,
                dto.ShiftId, dto.UserId, dto.Status, dto.DepartmentId, dto.ManagerId, dto.AnnualLeaveDays);
            if (error != null) return error;

            // الراتبُ وعملته يُحسمان معاً قبل أي كتابة: تحويلٌ بلا سعرٍ رفضٌ لا تقدير.
            string salaryCurrency;
            decimal salary;
            try
            {
                var resolved = await _hr.ResolveSalaryAsync(employee, dto.SalaryCurrency,
                    dto.SalaryConversionRate, dto.SalariesRewritten, dto.BaseSalary);
                salaryCurrency = resolved.Currency;
                salary = resolved.Salary;
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }

            employee.FullName = dto.FullName.Trim();
            employee.NationalId = Trim(dto.NationalId);
            employee.Phone = Trim(dto.Phone);
            employee.JobTitle = Trim(dto.JobTitle);
            employee.Department = Trim(dto.Department);
            employee.DepartmentId = dto.DepartmentId;
            employee.ManagerId = dto.ManagerId;
            if (dto.AnnualLeaveDays.HasValue) employee.AnnualLeaveDays = Math.Max(0, dto.AnnualLeaveDays.Value);
            employee.HireDate = dto.HireDate == default ? employee.HireDate : dto.HireDate.Date;
            employee.BaseSalary = salary;
            employee.SalaryCurrency = salaryCurrency;
            employee.ShiftId = dto.ShiftId;
            employee.UserId = dto.UserId;
            employee.FingerprintPin = Trim(dto.FingerprintPin);
            employee.Status = string.IsNullOrWhiteSpace(dto.Status) ? employee.Status : dto.Status.Trim();
            employee.Notes = Trim(dto.Notes);
            employee.UpdatedAt = DateTime.Now;

            await _context.SaveChangesAsync();

            await _audit.Log("Update", "Employee", id,
                $"{employee.FullName} | {employee.BaseSalary:0.##} {SalaryPricing.Label(employee.SalaryCurrency)}");
            return Ok(ApiResponse<string>.Ok(null, "تم تحديث بيانات الموظف"));
        }

        [HttpDelete("employees/{id}")]
        [HasPermission("hr.employees.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            var employee = await _context.Employees.FirstOrDefaultAsync(e => e.Id == id);
            if (employee == null)
                return NotFound(ApiResponse<string>.Fail("الموظف غير موجود"));

            // مسير صرف أو وُظِّف فيه: السجل المالي لا يُمس بحذف ملف موظف
            if (await _context.PayrollItems.AnyAsync(i => i.EmployeeId == id))
                return BadRequest(ApiResponse<string>.Fail("لهذا الموظف أسطر في مسير رواتب — لا يمكن حذفه. اجعله غير نشط بدل ذلك."));

            var punches = await _context.AttendanceLogs.CountAsync(l => l.EmployeeId == id);
            if (punches > 0)
                return BadRequest(ApiResponse<string>.Fail($"له {punches} بصمة خام مسجّلة باسمه — احذف البصمات أو ألغِ ربطها أولاً."));

            _context.Employees.Remove(employee);
            await _context.SaveChangesAsync();

            await _audit.Log("Delete", "Employee", id, employee.FullName);
            return Ok(ApiResponse<string>.Ok(null, "تم حذف الموظف"));
        }

        // ===================== الورديات =====================

        [HttpGet("shifts")]
        public async Task<IActionResult> GetShifts()
        {
            // بصمة الوقت تُقرأ هنا بعد الحفظ: MySQL لا يترجم TimeSpan.ToString،
            // وتركها داخل الاستعلام يرمي استثناء عند التنفيذ.
            var shifts = await _context.Shifts.AsNoTracking().Include(s => s.Employees)
                .OrderBy(s => s.StartTime)
                .ToListAsync();

            var rows = shifts.Select(s => new
            {
                s.Id,
                s.Name,
                StartTime = s.StartTime.ToString(@"hh\:mm"),
                EndTime = s.EndTime.ToString(@"hh\:mm"),
                s.GraceMinutes,
                s.WorkDays,
                s.IsActive,
                ScheduledMinutes = s.EndTime > s.StartTime
                    ? (int)(s.EndTime - s.StartTime).TotalMinutes : 0,
                EmployeeCount = s.Employees.Count(e => e.Status == "Active")
            }).ToList();

            return Ok(ApiResponse<object>.Ok(rows));
        }

        [HttpPost("shifts")]
        [HasPermission("hr.employees.manage")]
        public async Task<IActionResult> CreateShift([FromBody] SaveShiftDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Name))
                return BadRequest(ApiResponse<string>.Fail("اسم الوردية مطلوب"));

            if (!TimeSpan.TryParse(dto.StartTime, out var start) || !TimeSpan.TryParse(dto.EndTime, out var end))
                return BadRequest(ApiResponse<string>.Fail("وقت البداية أو النهاية غير صحيح — الصيغة 08:00"));

            if (start == end)
                return BadRequest(ApiResponse<string>.Fail("بداية ونهاية الوردية لا يمكن أن تتساويا"));

            if (await _context.Shifts.AnyAsync(s => s.Name == dto.Name.Trim()))
                return BadRequest(ApiResponse<string>.Fail("يوجد وردية بهذا الاسم مسبقاً"));

            var shift = new Shift
            {
                Name = dto.Name.Trim(),
                StartTime = start,
                EndTime = end,
                GraceMinutes = dto.GraceMinutes < 0 ? 0 : dto.GraceMinutes,
                WorkDays = string.IsNullOrWhiteSpace(dto.WorkDays) ? "1111100" : dto.WorkDays,
                IsActive = dto.IsActive,
                CreatedAt = DateTime.Now
            };

            _context.Shifts.Add(shift);
            await _context.SaveChangesAsync();

            await _audit.Log("Create", "Shift", shift.Id, shift.Name);
            return Ok(ApiResponse<object>.Ok(new { shift.Id, shift.Name }, "تم إضافة الوردية"));
        }

        [HttpPut("shifts/{id}")]
        [HasPermission("hr.employees.manage")]
        public async Task<IActionResult> UpdateShift(int id, [FromBody] SaveShiftDto dto)
        {
            var shift = await _context.Shifts.FirstOrDefaultAsync(s => s.Id == id);
            if (shift == null)
                return NotFound(ApiResponse<string>.Fail("الوردية غير موجودة"));

            if (dto == null || string.IsNullOrWhiteSpace(dto.Name))
                return BadRequest(ApiResponse<string>.Fail("اسم الوردية مطلوب"));
            if (!TimeSpan.TryParse(dto.StartTime, out var start) || !TimeSpan.TryParse(dto.EndTime, out var end))
                return BadRequest(ApiResponse<string>.Fail("وقت البداية أو النهاية غير صحيح — الصيغة 08:00"));
            if (start == end)
                return BadRequest(ApiResponse<string>.Fail("بداية ونهاية الوردية لا يمكن أن تتساويا"));
            if (await _context.Shifts.AnyAsync(s => s.Name == dto.Name.Trim() && s.Id != id))
                return BadRequest(ApiResponse<string>.Fail("يوجد وردية بهذا الاسم مسبقاً"));

            shift.Name = dto.Name.Trim();
            shift.StartTime = start;
            shift.EndTime = end;
            shift.GraceMinutes = dto.GraceMinutes < 0 ? 0 : dto.GraceMinutes;
            shift.WorkDays = string.IsNullOrWhiteSpace(dto.WorkDays) ? shift.WorkDays : dto.WorkDays;
            shift.IsActive = dto.IsActive;

            await _context.SaveChangesAsync();

            await _audit.Log("Update", "Shift", id, shift.Name);
            return Ok(ApiResponse<string>.Ok(null, "تم تحديث الوردية"));
        }

        [HttpDelete("shifts/{id}")]
        [HasPermission("hr.employees.manage")]
        public async Task<IActionResult> DeleteShift(int id)
        {
            var shift = await _context.Shifts.FirstOrDefaultAsync(s => s.Id == id);
            if (shift == null)
                return NotFound(ApiResponse<string>.Fail("الوردية غير موجودة"));

            // حذف الوردية كان يترك الموظفين بلا وردية بصمت (SetNull) فتحتسب أيامهم بلا تأخير
            if (await _context.Employees.AnyAsync(e => e.ShiftId == id))
                return BadRequest(ApiResponse<string>.Fail("أربط الموظفين بهذه الوردية بوردية أخرى قبل حذفها."));

            _context.Shifts.Remove(shift);
            await _context.SaveChangesAsync();

            await _audit.Log("Delete", "Shift", id, shift.Name);
            return Ok(ApiResponse<string>.Ok(null, "تم حذف الوردية"));
        }

        // ===================== تحقّق =====================

        private async Task<IActionResult> ValidateAsync(int? employeeId, string phone, string nationalId,
            string pin, int? shiftId, int? userId, string status, int? departmentId, int? managerId,
            int? annualLeaveDays)
        {
            if (phone != null && phone.Trim().Length > 0 && phone.Trim().Length < 7)
                return BadRequest(ApiResponse<string>.Fail("رقم الهاتف قصير جداً"));

            if (!string.IsNullOrWhiteSpace(nationalId) && nationalId.Trim().Length > 20)
                return BadRequest(ApiResponse<string>.Fail("رقم الهوية يجب ألا يتجاوز 20 خانة"));

            if (!string.IsNullOrWhiteSpace(pin))
            {
                var p = pin.Trim();
                if (await _context.Employees.AnyAsync(e => e.FingerprintPin == p && (employeeId == null || e.Id != employeeId)))
                    return BadRequest(ApiResponse<string>.Fail($"رقم البصمة {p} مستخدم لموظف آخر — البصمة الواحدة لا تُنسب لاثنين"));
            }

            if (shiftId.HasValue && !await _context.Shifts.AnyAsync(s => s.Id == shiftId.Value))
                return BadRequest(ApiResponse<string>.Fail("الوردية المختارة غير موجودة"));

            if (userId.HasValue)
            {
                if (!await _context.Users.AnyAsync(u => u.Id == userId.Value))
                    return BadRequest(ApiResponse<string>.Fail("حساب المستخدم المرتبط غير موجود"));
                if (await _context.Employees.AnyAsync(e => e.UserId == userId.Value && (employeeId == null || e.Id != employeeId)))
                    return BadRequest(ApiResponse<string>.Fail("هذا حساب المستخدم مرتبط بموظف آخر"));
            }

            if (!string.IsNullOrWhiteSpace(status) && status.Trim() != "Active" && status.Trim() != "Inactive")
                return BadRequest(ApiResponse<string>.Fail("الحالة يجب أن تكون Active أو Inactive"));

            if (departmentId.HasValue && !await _context.Departments.AnyAsync(d => d.Id == departmentId.Value))
                return BadRequest(ApiResponse<string>.Fail("القسم المحدد غير موجود"));

            if (managerId.HasValue)
            {
                if (employeeId.HasValue && managerId.Value == employeeId.Value)
                    return BadRequest(ApiResponse<string>.Fail("الموظف لا يكون مديرًا لنفسه"));
                if (!await _context.Employees.AnyAsync(e => e.Id == managerId.Value))
                    return BadRequest(ApiResponse<string>.Fail("المدير المحدد غير موجود"));
            }

            return null;
        }

        private static string Trim(string v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }
}
