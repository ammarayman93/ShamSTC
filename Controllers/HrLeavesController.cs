using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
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
    /// إجازات الموظفين. الطلب يبقى «قيد المراجعة» ولا يلمس الدوام حتى يُعتمد،
    /// فرواتب شهرٍ لم تُبتَّ إجازاته بعد لا تتغيّر بمراجعة مؤجَّلة.
    /// </summary>
    [ApiController]
    [Route("api/hr/leaves")]
    [Authorize(Policy = "Staff")]
    [HasPermission("hr.leaves.view")]
    public class HrLeavesController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly HrService _hr;

        public HrLeavesController(AppDbContext context, HrService hr)
        {
            _context = context;
            _hr = hr;
        }

        private int? UserId =>
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (int?)null;

        [HttpGet]
        public async Task<IActionResult> GetLeaves([FromQuery] int? employeeId, [FromQuery] string status,
            [FromQuery] string type, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
            [FromQuery] string search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 200) pageSize = 25;

            var q = _context.LeaveRequests.Include(l => l.Employee).AsNoTracking().AsQueryable();

            if (employeeId.HasValue) q = q.Where(l => l.EmployeeId == employeeId.Value);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(l => l.Status == status);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(l => l.Type == type);
            // المدى يقطع الطلب التي تنتهي قبل البداية والتي تبدأ بعد النهاية،
            // لأن «إجازة من 25 إلى 5» تهمّ شاشة شهر واحد لا شهرين.
            if (from.HasValue) { var f = from.Value.Date; q = q.Where(l => l.EndDate >= f); }
            if (to.HasValue) { var t = to.Value.Date; q = q.Where(l => l.StartDate <= t); }
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(l => l.Employee.FullName.Contains(s));
            }

            var total = await q.CountAsync();
            var rows = await q.OrderByDescending(l => l.StartDate).ThenByDescending(l => l.Id)
                .Skip(Paging.Offset(page, pageSize)).Take(pageSize)
                .Select(l => new LeaveRow
                {
                    Id = l.Id,
                    EmployeeId = l.EmployeeId,
                    EmployeeName = l.Employee.FullName,
                    EmployeeStatus = l.Employee.Status,
                    AnnualLeaveDays = l.Employee.AnnualLeaveDays,
                    Type = l.Type,
                    StartDate = l.StartDate,
                    EndDate = l.EndDate,
                    Days = l.Days,
                    Status = l.Status,
                    Reason = l.Reason,
                    DecisionNote = l.DecisionNote,
                    DecidedBy = l.DecidedBy,
                    DecidedAt = l.DecidedAt,
                    CreatedAt = l.CreatedAt
                })
                .ToListAsync();

            var names = await UserNames(rows.Select(r => r.DecidedBy).ToList());
            return Ok(ApiResponse<object>.Ok(new { items = rows.Select(r => Shape(r, names)).ToList(), total, page, pageSize }));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetLeave(int id)
        {
            var l = await _context.LeaveRequests.Include(x => x.Employee).ThenInclude(e => e.Shift)
                .AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (l == null) return NotFound(ApiResponse<string>.Fail("طلب الإجازة غير موجود"));

            var names = await UserNames(new List<int?> { l.DecidedBy, l.CreatedBy });
            var rows = new[] { l };
            var calendar = (l.EndDate.Date - l.StartDate.Date).Days + 1;

            // الأيام المكتوبة فعلاً: «خمسة أيام طلبت، أربعة كُتبت» فرقٌ يجب أن يرى سببه
            var days = await _context.AttendanceRecords.AsNoTracking()
                .Where(a => a.LeaveRequestId == id)
                .OrderBy(a => a.CheckDate)
                .Select(a => new { a.CheckDate, a.Status, a.Source, a.Notes })
                .ToListAsync();

            // الأرقام نفسها التي يحاسبها القرار، لا تقدير الواجهة: بلا «مستهلك» لا تعرف
            // الشاشة أن «رغم الرصيد» لازم، فيفاجئ المدير برسالة رفض بعد الضغط.
            decimal? annualUsed = null;
            decimal? annualPending = null;
            if (l.Type == "Annual")
            {
                var balance = await _hr.AnnualBalanceAsync(l.EmployeeId, l.StartDate.Year);
                annualUsed = l.Status == "Approved" ? balance.Used - l.Days : balance.Used;
                annualPending = l.Status == "Pending" ? balance.Pending - l.Days : balance.Pending;
            }

            return Ok(ApiResponse<object>.Ok(new
            {
                l.Id,
                l.EmployeeId,
                employeeName = l.Employee.FullName,
                employeeShift = l.Employee.Shift?.Name,
                workDays = l.Employee.Shift?.WorkDays,
                annualLeaveDays = l.Employee.AnnualLeaveDays,
                l.Type,
                typeLabel = HrService.LeaveTypeLabel(l.Type),
                l.StartDate,
                l.EndDate,
                calendarDays = calendar,
                l.Days,
                l.Status,
                statusLabel = HrService.LeaveStatusLabel(l.Status),
                l.Reason,
                l.DecisionNote,
                l.DecidedBy,
                decidedByName = names.GetValueOrDefault(l.DecidedBy ?? 0),
                l.DecidedAt,
                l.CreatedAt,
                createdByName = names.GetValueOrDefault(l.CreatedBy ?? 0),
                // «days» للمكتوبة و«Days» للمطلوبة تتصادمان بعد ترميز camelCase
                // فيرفض المُسلسِل الاستجابة كلها (500 على تفاصيل الطلب).
                writtenDays = days
            }));
        }

        /// <summary>
        /// رصيد كل موظف نشط في سنة. الجدول هو الجواب عن «كم بقي لمحمد؟» و«من استنفد
        /// سنويته؟» في شاشة واحدة، بدل عدّ الطلبات يدوياً لكل موظف.
        /// </summary>
        [HttpGet("balances")]
        public async Task<IActionResult> GetBalances([FromQuery] int year = 0, [FromQuery] int? departmentId = null)
        {
            if (year <= 0) year = DateTime.Today.Year;

            var q = _context.Employees.Include(e => e.Shift).AsNoTracking()
                .Where(e => e.Status == "Active");
            if (departmentId.HasValue) q = q.Where(e => e.DepartmentId == departmentId.Value);

            var employees = await q.OrderBy(e => e.FullName)
                .Select(e => new
                {
                    e.Id,
                    e.FullName,
                    e.JobTitle,
                    e.DepartmentId,
                    departmentName = e.DepartmentRef != null ? e.DepartmentRef.Name : e.Department,
                    e.AnnualLeaveDays,
                    workDays = e.Shift != null ? e.Shift.WorkDays : null,
                    shiftName = e.Shift != null ? e.Shift.Name : null
                })
                .ToListAsync();

            var from = new DateTime(year, 1, 1);
            var to = from.AddYears(1);
            var today = DateTime.Today;
            var ids = employees.Select(e => e.Id).ToList();

            var leaves = await _context.LeaveRequests.AsNoTracking()
                .Where(l => ids.Contains(l.EmployeeId) && l.StartDate >= from && l.StartDate < to)
                .Select(l => new { l.EmployeeId, l.Type, l.Status, l.Days, l.StartDate, l.EndDate })
                .ToListAsync();

            var rows = employees.Select(e =>
            {
                var mine = leaves.Where(l => l.EmployeeId == e.Id).ToList();
                var used = mine.Where(l => l.Type == "Annual" && l.Status == "Approved").Sum(l => l.Days);
                var pending = mine.Where(l => l.Type == "Annual" && l.Status == "Pending").Sum(l => l.Days);
                return new
                {
                    e.Id,
                    e.FullName,
                    e.JobTitle,
                    e.DepartmentId,
                    e.departmentName,
                    // الوردية تُقرأ هنا لا من نص القسم: «كم يوماً يخصم غيابه؟» سؤالٌ عن أيام عمله.
                    e.shiftName,
                    e.workDays,
                    entitled = e.AnnualLeaveDays,
                    used,
                    pending,
                    remaining = e.AnnualLeaveDays - used,
                    sick = mine.Where(l => l.Type == "Sick" && l.Status == "Approved").Sum(l => l.Days),
                    unpaid = mine.Where(l => l.Type == "Unpaid" && l.Status == "Approved").Sum(l => l.Days),
                    onLeaveToday = mine.Any(l => l.Status == "Approved" && l.StartDate <= today && l.EndDate >= today),
                    requests = mine.Count
                };
            }).ToList();

            return Ok(ApiResponse<object>.Ok(new
            {
                year,
                items = rows,
                onLeaveCount = rows.Count(r => r.onLeaveToday),
                pendingCount = leaves.Count(l => l.Status == "Pending")
            }));
        }

        [HttpPost]
        [HasPermission("hr.leaves.manage")]
        public async Task<IActionResult> Create([FromBody] CreateLeaveDto dto)
        {
            try
            {
                var leave = await _hr.CreateLeaveAsync(dto, UserId);
                return Ok(ApiResponse<object>.Ok(new
                {
                    leave.Id,
                    leave.Days,
                    statusLabel = HrService.LeaveStatusLabel(leave.Status)
                }, $"سُجِّل الطلب ({leave.Days:0.##} يوم عمل) وهو {HrService.LeaveStatusLabel(leave.Status)}"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/approve")]
        [HasPermission("hr.leaves.approve")]
        public async Task<IActionResult> Approve(int id, [FromBody] LeaveDecisionDto dto)
        {
            try
            {
                var (leave, written, skipped) = await _hr.DecideLeaveAsync(id, "Approved", dto, UserId);
                var message = $"تم اعتماد الإجازة — كُتب {written} يوم في الدوام";
                if (skipped > 0) message += $"، وتُجاوز {skipped} يوم فيها بصمة أو تصحيح";
                return Ok(ApiResponse<object>.Ok(new { leave.Id, leave.Days, written, skipped }, message));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/reject")]
        [HasPermission("hr.leaves.approve")]
        public async Task<IActionResult> Reject(int id, [FromBody] LeaveDecisionDto dto) =>
            await Decide(id, "Rejected", dto);

        [HttpPost("{id}/cancel")]
        [HasPermission("hr.leaves.approve")]
        public async Task<IActionResult> Cancel(int id, [FromBody] LeaveDecisionDto dto) =>
            await Decide(id, "Cancelled", dto);

        private async Task<IActionResult> Decide(int id, string decision, LeaveDecisionDto dto)
        {
            try
            {
                var (leave, _, _) = await _hr.DecideLeaveAsync(id, decision, dto, UserId);
                return Ok(ApiResponse<object>.Ok(new { leave.Id, leave.Status },
                    $"أصبحت الإجازة {HrService.LeaveStatusLabel(leave.Status)}"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("{id}")]
        [HasPermission("hr.leaves.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                await _hr.DeleteLeaveAsync(id);
                return Ok(ApiResponse<string>.Ok(null, "تم حذف الطلب"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>عدد الطلبات المعلّقة — للجرس في القائمة الجانبية.</summary>
        [HttpGet("pending-count")]
        public async Task<IActionResult> PendingCount()
        {
            var pending = await _context.LeaveRequests.AsNoTracking().CountAsync(l => l.Status == "Pending");
            var today = DateTime.Today;
            var onLeave = await _context.LeaveRequests.AsNoTracking().CountAsync(l =>
                l.Status == "Approved" && l.StartDate <= today && l.EndDate >= today);

            return Ok(ApiResponse<object>.Ok(new { pending, onLeave }));
        }

        private async Task<Dictionary<int, string>> UserNames(List<int?> ids)
        {
            var wanted = ids.Where(x => x.HasValue).Select(x => x.Value).Distinct().ToList();
            if (wanted.Count == 0) return new Dictionary<int, string>();

            return (await _context.Users.AsNoTracking()
                    .Where(u => wanted.Contains(u.Id))
                    .Select(u => new { u.Id, u.Username }).ToListAsync())
                .ToDictionary(u => u.Id, u => u.Username);
        }

        private static object Shape(LeaveRow r, Dictionary<int, string> names) => new
        {
            r.Id,
            r.EmployeeId,
            r.EmployeeName,
            r.EmployeeStatus,
            r.AnnualLeaveDays,
            r.Type,
            typeLabel = HrService.LeaveTypeLabel(r.Type),
            r.StartDate,
            r.EndDate,
            calendarDays = (r.EndDate.Date - r.StartDate.Date).Days + 1,
            r.Days,
            r.Status,
            statusLabel = HrService.LeaveStatusLabel(r.Status),
            r.Reason,
            r.DecisionNote,
            r.DecidedBy,
            decidedByName = names.GetValueOrDefault(r.DecidedBy ?? 0),
            r.DecidedAt,
            r.CreatedAt
        };

        /// <summary>سطح الجدول: اسم الموظف وحده لا يكفي، والأيام التقويمية تُفهم الفرق عن أيام العمل.</summary>
        private sealed class LeaveRow
        {
            public int Id { get; set; }
            public int EmployeeId { get; set; }
            public string EmployeeName { get; set; }
            public string EmployeeStatus { get; set; }
            public int AnnualLeaveDays { get; set; }
            public string Type { get; set; }
            public DateTime StartDate { get; set; }
            public DateTime EndDate { get; set; }
            public decimal Days { get; set; }
            public string Status { get; set; }
            public string Reason { get; set; }
            public string DecisionNote { get; set; }
            public int? DecidedBy { get; set; }
            public DateTime? DecidedAt { get; set; }
            public DateTime CreatedAt { get; set; }
        }
    }
}
