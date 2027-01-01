using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// الدوام: سجلات اليوم الواحد + البصمات الخام + إعادة الاحتساب من البصمات.
    /// </summary>
    [ApiController]
    [Route("api/hr")]
    [Authorize(Policy = "Staff")]
    [HasPermission("hr.attendance.view")]
    public class HrAttendanceController : ControllerBase
    {
        private static readonly string[] AllowedStatuses = { "Present", "Late", "Absent", "Leave", "Holiday", "Off" };

        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly HrService _hr;

        public HrAttendanceController(AppDbContext context, AuditService audit, HrService hr)
        {
            _context = context;
            _audit = audit;
            _hr = hr;
        }

        private int? UserId =>
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (int?)null;

        // ===================== سجلات اليوم =====================

        [HttpGet("attendance")]
        public async Task<IActionResult> GetAttendance([FromQuery] int? employeeId, [FromQuery] DateTime? from,
            [FromQuery] DateTime? to, [FromQuery] string status, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 500) pageSize = 50;

            var q = _context.AttendanceRecords.Include(a => a.Employee).AsNoTracking().AsQueryable();

            if (employeeId.HasValue) q = q.Where(a => a.EmployeeId == employeeId.Value);
            if (from.HasValue) q = q.Where(a => a.CheckDate >= BusinessDates.Local(from.Value).Date);
            if (to.HasValue) q = q.Where(a => a.CheckDate < BusinessDates.Local(to.Value).Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(a => a.Status == status);

            var total = await q.CountAsync();
            var items = await q.OrderByDescending(a => a.CheckDate).ThenBy(a => a.Employee.FullName).ThenBy(a => a.Id)
                .Skip(Paging.Offset(page, pageSize)).Take(pageSize)
                .Select(a => new
                {
                    a.Id,
                    a.EmployeeId,
                    EmployeeName = a.Employee.FullName,
                    CheckDate = a.CheckDate.Date,
                    a.FirstCheckIn,
                    a.LastCheckOut,
                    a.WorkedMinutes,
                    a.LateMinutes,
                    a.EarlyLeaveMinutes,
                    a.OvertimeMinutes,
                    a.Status,
                    a.Source,
                    a.DeviceId,
                    a.Notes
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new { items, total, page, pageSize }));
        }

        /// <summary> مصفوفة شهر واحد: موظف × يوم، لعرضها كجدول دوام. </summary>
        [HttpGet("attendance/matrix")]
        public async Task<IActionResult> GetMatrix([FromQuery] int year, [FromQuery] int month)
        {
            if (month < 1 || month > 12 || year < 2000 || year > 2999)
                return BadRequest(ApiResponse<string>.Fail("سنة أو شهر غير صحيح"));

            var from = new DateTime(year, month, 1);
            var to = from.AddMonths(1);

            var employees = await _context.Employees.AsNoTracking()
                .Where(e => e.Status == "Active" && e.HireDate < to)
                .OrderBy(e => e.FullName)
                .Select(e => new { e.Id, e.FullName, e.JobTitle, ShiftName = e.Shift != null ? e.Shift.Name : null })
                .ToListAsync();

            var records = await _context.AttendanceRecords.AsNoTracking()
                .Where(a => a.CheckDate >= from && a.CheckDate < to)
                .ToListAsync();

            var days = Enumerable.Range(1, DateTime.DaysInMonth(year, month))
                .Select(d => new { date = from.AddDays(d - 1).ToString("yyyy-MM-dd"), dow = from.AddDays(d - 1).DayOfWeek.ToString() })
                .ToList();

            var rows = employees.Select(e => new
            {
                employeeId = e.Id,
                fullName = e.FullName,
                jobTitle = e.JobTitle,
                shiftName = e.ShiftName,
                cells = days.Select(day =>
                {
                    var date = DateTime.ParseExact(day.date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    var r = records.FirstOrDefault(x => x.EmployeeId == e.Id && x.CheckDate.Date == date);
                    return new
                    {
                        date = day.date,
                        status = r?.Status,
                        checkIn = r?.FirstCheckIn?.ToString("HH:mm"),
                        checkOut = r?.LastCheckOut?.ToString("HH:mm"),
                        lateMinutes = r?.LateMinutes ?? 0,
                        overtimeMinutes = r?.OvertimeMinutes ?? 0,
                        // الخلية هي كل ما تملكه نافذة التسجيل، فبلا ملاحظة تضيع عند أول تعديل من المصفوفة
                        notes = r?.Notes,
                        source = r?.Source
                    };
                }).ToList(),
                totals = new
                {
                    present = records.Count(x => x.EmployeeId == e.Id && (x.Status == "Present" || x.Status == "Late")),
                    absent = records.Count(x => x.EmployeeId == e.Id && x.Status == "Absent"),
                    leave = records.Count(x => x.EmployeeId == e.Id && x.Status == "Leave"),
                    lateMinutes = records.Where(x => x.EmployeeId == e.Id).Sum(x => x.LateMinutes),
                    overtimeMinutes = records.Where(x => x.EmployeeId == e.Id).Sum(x => x.OvertimeMinutes ?? 0)
                }
            }).ToList();

            return Ok(ApiResponse<object>.Ok(new { year, month, days, rows }));
        }

        [HttpPost("attendance")]
        [HasPermission("hr.attendance.manage")]
        public async Task<IActionResult> Save([FromBody] SaveAttendanceDto dto)
        {
            if (dto == null || dto.EmployeeId <= 0)
                return BadRequest(ApiResponse<string>.Fail("اختر الموظف"));

            var employee = await _context.Employees.Include(e => e.Shift)
                .FirstOrDefaultAsync(e => e.Id == dto.EmployeeId);
            if (employee == null)
                return BadRequest(ApiResponse<string>.Fail("الموظف غير موجود"));

            if (!string.IsNullOrWhiteSpace(dto.Status) && !AllowedStatuses.Contains(dto.Status))
                return BadRequest(ApiResponse<string>.Fail("حالة غير معروفة: " + string.Join("/", AllowedStatuses)));

            var date = dto.Date.Date;
            if (date > DateTime.Today)
                return BadRequest(ApiResponse<string>.Fail("لا يمكن تسجيل دوام ليوم في المستقبل"));
            if (date < employee.HireDate.Date)
                return BadRequest(ApiResponse<string>.Fail($"تاريخ الدوام قبل تاريخ تعيين {employee.FullName}"));

            if (!TryParseMoment(dto.CheckIn, date, out var checkIn, out var timeError))
                return BadRequest(ApiResponse<string>.Fail(timeError));
            if (!TryParseMoment(dto.CheckOut, date, out var checkOut, out timeError))
                return BadRequest(ApiResponse<string>.Fail(timeError));

            if (checkIn.HasValue && checkOut.HasValue && checkOut <= checkIn)
                return BadRequest(ApiResponse<string>.Fail("وقت الخروج يجب أن يكون بعد وقت الدخول"));

            var record = await _context.AttendanceRecords
                .FirstOrDefaultAsync(a => a.EmployeeId == dto.EmployeeId && a.CheckDate == date);
            var isNew = record == null;

            if (isNew)
                record = new AttendanceRecord { EmployeeId = dto.EmployeeId, CheckDate = date, CreatedAt = DateTime.Now };
            if (isNew) _context.AttendanceRecords.Add(record);

            var status = string.IsNullOrWhiteSpace(dto.Status) ? null : dto.Status;

            if (status == "Absent" || status == "Leave" || status == "Holiday" || status == "Off")
            {
                record.FirstCheckIn = null;
                record.LastCheckOut = null;
                record.WorkedMinutes = 0;
                record.LateMinutes = 0;
                record.EarlyLeaveMinutes = 0;
                record.OvertimeMinutes = 0;
                record.Status = status;
            }
            else
            {
                if (!checkIn.HasValue)
                    return BadRequest(ApiResponse<string>.Fail("سجّل وقت الدخول أو اختر حالة غياب/إجازة"));

                record.FirstCheckIn = checkIn;
                record.LastCheckOut = checkOut;
                record.WorkedMinutes = checkOut.HasValue
                    ? Math.Max(0, (int)(checkOut.Value - checkIn.Value).TotalMinutes)
                    : 0;

                HrService.ApplyShiftRules(record, employee.Shift, checkIn, checkOut);
                record.Status = status ?? record.Status;
            }

            if (dto.OvertimeMinutes.HasValue && dto.OvertimeMinutes.Value >= 0)
                record.OvertimeMinutes = dto.OvertimeMinutes.Value;

            record.Notes = string.IsNullOrWhiteSpace(dto.Notes) ? record.Notes : dto.Notes.Trim();
            record.Source = "Manual";
            // تعديل يدوي يمسح ملكية الإجازة للسجل: إلغاؤها لاحقاً تحذف أيامها، لا يوم موظف صحّحه أحدهم
            record.LeaveRequestId = null;
            record.UpdatedAt = DateTime.Now;

            await _context.SaveChangesAsync();

            await _audit.Log(isNew ? "Create" : "Update", "AttendanceRecord", record.Id,
                $"{employee.FullName} | {date:yyyy-MM-dd} | {record.Status}");
            return Ok(ApiResponse<object>.Ok(new { record.Id, record.Status }, "تم حفظ سجل الدوام"));
        }

        [HttpDelete("attendance/{id}")]
        [HasPermission("hr.attendance.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            var record = await _context.AttendanceRecords.FirstOrDefaultAsync(a => a.Id == id);
            if (record == null)
                return NotFound(ApiResponse<string>.Fail("السجل غير موجود"));

            _context.AttendanceRecords.Remove(record);
            await _context.SaveChangesAsync();

            await _audit.Log("Delete", "AttendanceRecord", id, $"يوم {record.CheckDate:yyyy-MM-dd}");
            return Ok(ApiResponse<string>.Ok(null, "تم حذف السجل"));
        }

        /// <summary>توليد أيام الدوام من البصمات الخام للفترة، ثم إعادة حساب أي مسير مسودة عليها.</summary>
        [HttpPost("attendance/rebuild")]
        [HasPermission("hr.attendance.manage")]
        public async Task<IActionResult> Rebuild([FromBody] RebuildAttendanceDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("أرسل الفترة المطلوبة"));

            try
            {
                var (days, absentDays) = await _hr.RebuildAttendanceAsync(
                    dto.From, dto.To, dto.EmployeeId, dto.MarkMissingDaysAbsent);

                // الأيام الجديدة تغيّر الغياب والتأخير: أي مسودة على هذا الشهر يجب أن تتحدّث
                foreach (var run in await AffectedDraftRunsAsync(dto.From, dto.To))
                    await _hr.RecalcRunAsync(run.Id);

                var message = days == 0 && absentDays == 0
                    ? "لا توجد بصمات في هذه الفترة"
                    : $"تم احتساب {days} يوم دوام" + (absentDays > 0 ? $" و{absentDays} يوم غياب" : "");

                return Ok(ApiResponse<object>.Ok(new
                {
                    days,
                    absentDays,
                    recalculated = days > 0 || absentDays > 0
                }, message));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // ===================== البصمات الخام =====================

        [HttpGet("punches")]
        public async Task<IActionResult> GetPunches([FromQuery] int? deviceId, [FromQuery] int? employeeId,
            [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] bool? unassigned,
            [FromQuery] int page = 1, [FromQuery] int pageSize = 100)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 1000) pageSize = 100;

            var q = _context.AttendanceLogs.Include(l => l.Employee).Include(l => l.Device)
                .AsNoTracking().AsQueryable();

            if (deviceId.HasValue) q = q.Where(l => l.DeviceId == deviceId.Value);
            if (employeeId.HasValue) q = q.Where(l => l.EmployeeId == employeeId.Value);
            if (unassigned == true) q = q.Where(l => l.EmployeeId == null);
            if (from.HasValue) q = q.Where(l => l.PunchTime >= BusinessDates.Local(from.Value).Date);
            if (to.HasValue) q = q.Where(l => l.PunchTime < BusinessDates.Local(to.Value).Date.AddDays(1));

            var total = await q.CountAsync();
            var items = await q.OrderByDescending(l => l.PunchTime).ThenByDescending(l => l.Id)
                .Skip(Paging.Offset(page, pageSize)).Take(pageSize)
                .Select(l => new
                {
                    l.Id,
                    l.Pin,
                    l.PunchTime,
                    l.PunchType,
                    l.EmployeeId,
                    EmployeeName = l.Employee != null ? l.Employee.FullName : null,
                    l.DeviceId,
                    DeviceName = l.Device != null ? l.Device.Name : null,
                    l.IsProcessed
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new { items, total, page, pageSize }));
        }

        /// <summary>
        /// إدخال بصمات يدوياً أو بلصقها من برنامج الجهاز، بنفس مسار البصمات القادمة Push.
        /// التكرار يُتجاهل، والبصمة بلا موظف تُحفظ ولا تُرمى.
        /// </summary>
        [HttpPost("punches/import")]
        [HasPermission("hr.attendance.manage")]
        public async Task<IActionResult> ImportPunches([FromBody] SaveIngestPunchesDto dto)
        {
            if (dto?.Punches == null || dto.Punches.Count == 0)
                return BadRequest(ApiResponse<string>.Fail("أرسل قائمة البصمات"));
            if (dto.Punches.Count > 5000)
                return BadRequest(ApiResponse<string>.Fail("الدفعة الواحدة يجب ألا تتجاوز 5000 بصمة — قسّمها"));

            if (dto.DeviceId.HasValue && !await _context.FingerprintDevices.AnyAsync(d => d.Id == dto.DeviceId.Value))
                return BadRequest(ApiResponse<string>.Fail("الجهاز المحدد غير موجود"));

            try
            {
                var (saved, skipped, unmatched) = await _hr.SavePunchesAsync(dto.DeviceId, dto.Punches);
                return Ok(ApiResponse<object>.Ok(new { saved, skipped, unmatched },
                    $"حُفظت {saved} بصمة | {skipped} مكررة | {unmatched} بلا موظف مطابق"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>ربط بصمات غير مسندة بموظف بعد أن تُعرف هوية صاحبها.</summary>
        [HttpPost("punches/{id}/assign")]
        [HasPermission("hr.attendance.manage")]
        public async Task<IActionResult> AssignPunch(int id, [FromQuery] int employeeId)
        {
            var log = await _context.AttendanceLogs.FirstOrDefaultAsync(l => l.Id == id);
            if (log == null)
                return NotFound(ApiResponse<string>.Fail("البصمة غير موجودة"));
            if (!await _context.Employees.AnyAsync(e => e.Id == employeeId))
                return BadRequest(ApiResponse<string>.Fail("الموظف غير موجود"));

            log.EmployeeId = employeeId;
            await _context.SaveChangesAsync();

            await _audit.Log("Assign", "AttendanceLog", id, $"→ موظف #{employeeId}");
            return Ok(ApiResponse<string>.Ok(null, "تم ربط البصمة بالموظف"));
        }

        // ===================== أدوات =====================

        private async Task<List<PayrollRun>> AffectedDraftRunsAsync(DateTime from, DateTime to)
        {
            var first = new DateTime(from.Year, from.Month, 1);
            var lastMonth = new DateTime(to.Year, to.Month, 1);

            var months = new List<DateTime>();
            for (var m = first; m <= lastMonth; m = m.AddMonths(1)) months.Add(m);

            var years = months.Select(m => m.Year).ToList();
            var monthNumbers = months.Select(m => m.Month).ToList();

            return await _context.PayrollRuns
                .Where(r => r.Status == "Draft" && years.Contains(r.Year) && monthNumbers.Contains(r.Month))
                .Select(r => new PayrollRun { Id = r.Id, Year = r.Year, Month = r.Month, Status = r.Status })
                .ToListAsync();
        }

        private static bool TryParseMoment(string raw, DateTime day, out DateTime? moment, out string error)
        {
            moment = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw)) return true;

            var text = raw.Trim();

            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var full) &&
                (text.Contains("-") || text.Contains("/")))
            {
                moment = full;
                return true;
            }

            if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var time))
            {
                if (time < TimeSpan.Zero || time > new TimeSpan(23, 59, 59))
                {
                    error = $"وقت خارج النطاق: {text}";
                    return false;
                }
                moment = day + time;
                return true;
            }

            error = $"وقت غير مفهوم: {text} — الصيغة 08:05 أو 2026-11-20T08:05";
            return false;
        }
    }
}
