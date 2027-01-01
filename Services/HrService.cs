using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// منطق شؤون الموظفين: احتساب يوميات الدوام من سجلات الحضور، وتوليد مسير
    /// الرواتب، ودفعه عبر صندوق (ثم ينعكس تلقائياً على دفتر القيد المزدوج).
    /// </summary>
    public class HrService
    {
        /// <summary>عدد الأيام التي يُقسم عليها الراتب الشهري (المتعارف عليه: 30 يوماً).</summary>
        public const int SalaryDaysPerMonth = 30;

        private const string PayrollExpenseCode = "5301";

        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly CashBoxService _cashBoxes;

        public HrService(AppDbContext context, AuditService audit, CashBoxService cashBoxes)
        {
            _context = context;
            _audit = audit;
            _cashBoxes = cashBoxes;
        }

        // ===================== الدوام =====================

        /// <summary>
        /// يبني يوم عمل واحداً لموظف من بصماته في ذلك اليوم: أول بصمة دخول وآخر خروج.
        /// البصمات والسجل الحالي يُمرَّران جاهزين، فلا يسأل أحدٌ القاعدة عن يوم واحد.
        /// يعيد السجل الجديد أو المحدَّث، أو null إذا لم توجد بصمات أو كان تصحيحاً يدوياً.
        /// </summary>
        public AttendanceRecord BuildDay(Employee employee, DateTime date, Shift shift,
            List<AttendanceLog> punches, AttendanceRecord record)
        {
            var dayStart = date.Date;

            if (punches == null || punches.Count == 0) return null;

            var checkIn = punches.Min(p => p.PunchTime);
            var checkOut = punches.Count > 1 ? punches.Max(p => p.PunchTime) : (DateTime?)null;

            // تصحيح يدوي (نسيت ختم الخروج) لا يجوز أن يمسحه أي سحب جديد للبصمات
            if (record != null && record.Source == "Manual") return null;

            if (record == null)
            {
                record = new AttendanceRecord
                {
                    EmployeeId = employee.Id,
                    CheckDate = dayStart,
                    CreatedAt = DateTime.Now
                };
                _context.AttendanceRecords.Add(record);
            }

            record.FirstCheckIn = checkIn;
            record.LastCheckOut = checkOut;
            record.WorkedMinutes = checkOut.HasValue
                ? Math.Max(0, (int)(checkOut.Value - checkIn).TotalMinutes)
                : 0;
            record.DeviceId = punches.Last().DeviceId;
            record.Source = "Device";

            ApplyShiftRules(record, shift, checkIn, checkOut);
            // اليوم الذي فيه بصمة صار يوم عمل، فلم تعد الإجازة صاحبة هذا السجل —
            // وإلا محاه إلغاء الإجازة لاحقاً مع أنه حضور حقيقي.
            record.LeaveRequestId = null;
            record.UpdatedAt = DateTime.Now;

            return record;
        }

        /// <summary>تأخير/انصراف مبكر/إضافي بحسب الوردية. وردية بلا إعداد = بلا خصومات.</summary>
        public static void ApplyShiftRules(AttendanceRecord record, Shift shift, DateTime? checkIn, DateTime? checkOut)
        {
            if (shift == null)
            {
                record.LateMinutes = 0;
                record.EarlyLeaveMinutes = 0;
                record.OvertimeMinutes = 0;
                record.Status = "Present";
                return;
            }

            if (checkIn.HasValue)
            {
                var startAt = checkIn.Value.Date + shift.StartTime;
                record.LateMinutes = Math.Max(0, (int)(checkIn.Value - startAt).TotalMinutes - shift.GraceMinutes);
            }

            if (checkOut.HasValue)
            {
                var endAt = checkOut.Value.Date + shift.EndTime;
                if (shift.EndTime < shift.StartTime) endAt = endAt.AddDays(1);
                record.EarlyLeaveMinutes = Math.Max(0, (int)(endAt - checkOut.Value).TotalMinutes);
            }

            var scheduledMinutes = ScheduledDayMinutes(shift);
            record.OvertimeMinutes = checkOut.HasValue && scheduledMinutes > 0 && record.WorkedMinutes > scheduledMinutes
                ? record.WorkedMinutes - scheduledMinutes
                : 0;

            record.Status = record.LateMinutes > 0 ? "Late" : "Present";
        }

        public static int ScheduledDayMinutes(Shift shift)
        {
            if (shift == null) return 0;
            var minutes = (int)(shift.EndTime - shift.StartTime).TotalMinutes;
            return minutes <= 0 ? 0 : minutes;
        }

        /// <summary>هل هذا يوم عمل بحسب الوردية؟ WorkDays سبعة أرقام الأحد→السبت.</summary>
        public static bool IsWorkDay(Shift shift, DateTime date)
        {
            if (shift?.WorkDays == null || shift.WorkDays.Length != 7) return false;
            return shift.WorkDays[(int)date.DayOfWeek] == '1';
        }

        /// <summary>
        /// يحوّل البصمات الخام إلى أيام عمل للفترة المطلوبة. الأيام التي بلا بصمة تُترك
        /// كما هي ما لم يُطلب تسجيلها غياباً صراحةً، حتى لا يُخصم راتب موظف نسي ختم وقت الخروج.
        /// </summary>
        public async Task<(int Days, int AbsentDays)> RebuildAttendanceAsync(DateTime from, DateTime to,
            int? employeeId, bool markMissingDaysAbsent = false)
        {
            if (to < from) throw new Exception("تاريخ النهاية قبل البداية");
            if ((to - from).TotalDays > 62) throw new Exception("إعادة الاحتساب لفترة أطول من شهرين — قسّمها على فترات");

            var start = from.Date;
            var periodEnd = to.Date.AddDays(1);

            var query = _context.Employees.Include(e => e.Shift).Where(e => e.Status == "Active");
            if (employeeId.HasValue) query = query.Where(e => e.Id == employeeId.Value);
            var employees = await query.ToListAsync();
            if (employees.Count == 0) throw new Exception("لا يوجد موظف نشط");

            var employeeIds = employees.Select(e => e.Id).ToList();

            var punchDays = await _context.AttendanceLogs.AsNoTracking()
                .Where(l => l.EmployeeId != null
                            && employeeIds.Contains(l.EmployeeId.Value)
                            && l.PunchTime >= start && l.PunchTime < periodEnd)
                .Select(l => new { l.EmployeeId, Day = l.PunchTime.Date })
                .Distinct()
                .ToListAsync();

            if (punchDays.Count == 0) return (0, 0);

            // بصمات الفترة كلها برحلة واحدة وسجلاتها برحلة ثانية: الوجه القديم كان
            // يسأل القاعدة مرتين لكل (موظف × يوم)، فشهرٌ لخمسين موظفاً نحو ألفَي رحلة.
            var punchesByDay = (await _context.AttendanceLogs.AsNoTracking()
                .Where(l => l.EmployeeId != null
                            && employeeIds.Contains(l.EmployeeId.Value)
                            && l.PunchTime >= start && l.PunchTime < periodEnd)
                .ToListAsync())
                .GroupBy(l => (l.EmployeeId.Value, l.PunchTime.Date))
                .ToDictionary(g => g.Key, g => g.OrderBy(l => l.PunchTime).ToList());

            // بغير تتبّع يضيع التعديل، فهذه تُحمَّل متتبَّعة كما كانت تُحمَّل الواحدة واحدة.
            var recordsByDay = (await _context.AttendanceRecords
                .Where(a => employeeIds.Contains(a.EmployeeId)
                            && a.CheckDate >= start && a.CheckDate < periodEnd)
                .ToListAsync())
                .GroupBy(a => (a.EmployeeId, a.CheckDate))
                .ToDictionary(g => g.Key, g => g.First());

            var built = 0;
            var punchedByEmployee = new Dictionary<int, HashSet<DateTime>>();
            foreach (var group in punchDays.GroupBy(x => x.EmployeeId.Value))
            {
                var employee = employees.First(e => e.Id == group.Key);
                var days = group.Select(x => x.Day).Distinct().OrderBy(d => d).ToList();
                punchedByEmployee[employee.Id] = days.ToHashSet();
                foreach (var day in days)
                {
                    var record = BuildDay(employee, day, employee.Shift,
                        punchesByDay.GetValueOrDefault((employee.Id, day.Date)),
                        recordsByDay.GetValueOrDefault((employee.Id, day.Date)));
                    if (record != null) built++;
                }
            }

            var absentDays = markMissingDaysAbsent
                ? await MarkMissingWorkDaysAbsentAsync(employees, start, to.Date, punchedByEmployee)
                : 0;

            await _context.AttendanceLogs
                .Where(l => l.EmployeeId != null
                            && employeeIds.Contains(l.EmployeeId.Value)
                            && l.PunchTime >= start && l.PunchTime < periodEnd)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.IsProcessed, true));

            await _context.SaveChangesAsync();

            await _audit.Log("RebuildAttendance", "AttendanceRecord", 0,
                $"{start:yyyy-MM-dd} ← {to:yyyy-MM-dd} | {built} يوم دوام + {absentDays} غياب من {employees.Count} موظف");

            return (built, absentDays);
        }

        /// <summary>
        /// يضمن تسجيل الجمعة «حاضراً» — راحةً أسبوعية مدفوعة — لكل موظف نشط، من تاريخ تعيينه
        /// حتى اليوم. لا يلمس يوماً فيه سجل سابق بأي مصدر ولا يوماً فيه بصمة، والقيد الفريد
        /// (الموظف، اليوم) يحمي من التكرار حتى لو تزامنت دورتان. يعيد المُنشأ وعدد المشمولين.
        /// </summary>
        public async Task<(int Created, int Employees)> EnsurePaidFridaysAsync(DateTime through)
        {
            var end = through.Date;

            var employees = await _context.Employees.AsNoTracking()
                .Where(e => e.Status == "Active" && e.HireDate <= end)
                .Select(e => new { e.Id, e.HireDate })
                .ToListAsync();
            if (employees.Count == 0) return (0, 0);

            var ids = employees.Select(e => e.Id).ToList();
            var start = employees.Min(e => e.HireDate.Date);

            var booked = (await _context.AttendanceRecords.AsNoTracking()
                    .Where(a => ids.Contains(a.EmployeeId) && a.CheckDate >= start && a.CheckDate <= end)
                    .Select(a => new { a.EmployeeId, a.CheckDate })
                    .ToListAsync())
                .Select(a => (a.EmployeeId, a.CheckDate.Date))
                .ToHashSet();

            // البصمة يومُ حضور حقيقي: إعادةُ الاحتساب تكتبه من الجهاز، فلا نضع فوقه راحةً.
            foreach (var punch in await _context.AttendanceLogs.AsNoTracking()
                         .Where(l => l.EmployeeId != null && ids.Contains(l.EmployeeId.Value)
                                     && l.PunchTime >= start && l.PunchTime < end.AddDays(1))
                         .Select(l => new { l.EmployeeId, l.PunchTime })
                         .ToListAsync())
                booked.Add((punch.EmployeeId.Value, punch.PunchTime.Date));

            var now = DateTime.Now;
            var months = new HashSet<(int Year, int Month)>();
            var created = 0;

            foreach (var employee in employees)
            {
                for (var day = employee.HireDate.Date; day <= end; day = day.AddDays(1))
                {
                    if (day.DayOfWeek != DayOfWeek.Friday) continue;
                    if (!booked.Add((employee.Id, day))) continue;

                    _context.AttendanceRecords.Add(new AttendanceRecord
                    {
                        EmployeeId = employee.Id,
                        CheckDate = day,
                        FirstCheckIn = day.AddHours(8),
                        LastCheckOut = null,
                        WorkedMinutes = 0,
                        Status = "Present",
                        Source = "Friday",
                        Notes = "راحة أسبوعية مدفوعة — تلقائي",
                        CreatedAt = now
                    });
                    months.Add((day.Year, day.Month));
                    created++;
                }
            }

            if (created == 0) return (0, employees.Count);

            await _context.SaveChangesAsync();

            await _audit.Log("FridayGrant", "AttendanceRecord", 0,
                $"{created} يوم جمعة «حاضر» راحةً مدفوعة لـ{employees.Count} موظف حتى {end:yyyy-MM-dd}");

            // مسودة الرواتب على شهرٍ مُسَّ تغيّرت أيامُ حضورها، فتُعاد من نفس أرقام الحضور.
            foreach (var (year, month) in months)
            {
                var drafts = await _context.PayrollRuns
                    .Where(r => r.Status == "Draft" && r.Year == year && r.Month == month)
                    .Select(r => r.Id)
                    .ToListAsync();
                foreach (var runId in drafts) await RecalcRunAsync(runId);
            }

            return (created, employees.Count);
        }

        /// <summary>
        /// غياب تلقائي لأيام العمل التي لا بصمة فيها — ولموظف ختم مرة واحدة على الأقل في الفترة،
        /// حتى لا يتحوّل موظف بلا جهاز بصمة إلى غائب طوال الشهر.
        /// </summary>
        private async Task<int> MarkMissingWorkDaysAbsentAsync(List<Employee> employees, DateTime start,
            DateTime inclusiveEnd, Dictionary<int, HashSet<DateTime>> daysWithPunches)
        {
            if (inclusiveEnd > DateTime.Today) inclusiveEnd = DateTime.Today;
            if (inclusiveEnd < start) return 0;

            var ids = employees.Select(e => e.Id).ToList();
            var existing = await _context.AttendanceRecords.AsNoTracking()
                .Where(a => ids.Contains(a.EmployeeId) && a.CheckDate >= start && a.CheckDate <= inclusiveEnd)
                .Select(a => new { a.EmployeeId, a.CheckDate })
                .ToListAsync();
            var booked = existing.Select(x => (x.EmployeeId, x.CheckDate.Date)).ToHashSet();
            // أيام البصمة في هذه الجولة سجلاتٌ في الحفظ لم تُكتب بعد، فسؤال القاعدة
            // عنها وحده يرى اليوم شاغراً فيكتب فوقها غياباً مضاعفاً يكسر قيد
            // (الموظف، التاريخ) ويسقط إعادة الاحتساب كلها بخطأ حفظ.
            foreach (var (employeeId, days) in daysWithPunches)
                foreach (var day in days) booked.Add((employeeId, day.Date));

            var created = 0;
            for (var day = start; day <= inclusiveEnd; day = day.AddDays(1))
            {
                foreach (var employee in employees)
                {
                    if (!daysWithPunches.ContainsKey(employee.Id)) continue;
                    if (!IsWorkDay(employee.Shift, day)) continue;
                    if (day < employee.HireDate.Date) continue;
                    if (!booked.Add((employee.Id, day))) continue;

                    _context.AttendanceRecords.Add(new AttendanceRecord
                    {
                        EmployeeId = employee.Id,
                        CheckDate = day,
                        Status = "Absent",
                        Source = "Auto",
                        CreatedAt = DateTime.Now
                    });
                    created++;
                }
            }

            return created;
        }

        /// <summary>
        /// إدخال بصمات خام (من جهاز أو من ملف يصدّره برنامج الجهاز). التكرار يُتجاهل عبر
        /// SourceLogId، والـ PIN يطابق الموظف بـ FingerprintPin. البصمة التي لا تطابق
        /// موظفاً تُحفظ مع ذلك، حتى لا تضيع وليُربط صاحبها لاحقاً.
        /// </summary>
        public async Task<(int Saved, int Skipped, int Unmatched)> SavePunchesAsync(int? deviceId, IEnumerable<PunchDto> punches)
        {
            if (punches == null) throw new Exception("لا توجد بصمات مرسلة");

            var list = punches.Where(p => p != null).ToList();
            var pins = list.Where(p => !string.IsNullOrWhiteSpace(p.Pin))
                .Select(p => p.Pin.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var byPin = (await _context.Employees.AsNoTracking()
                    .Where(e => e.FingerprintPin != null && pins.Contains(e.FingerprintPin))
                    .ToListAsync())
                .GroupBy(e => e.FingerprintPin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (deviceId.HasValue)
            {
                var existing = await _context.AttendanceLogs.AsNoTracking()
                    .Where(l => l.DeviceId == deviceId.Value && l.SourceLogId != null)
                    .Select(l => l.SourceLogId)
                    .ToListAsync();
                foreach (var id in existing) seen.Add(id.Trim());
            }

            int saved = 0, skipped = 0, unmatched = 0;

            foreach (var punch in list)
            {
                if (string.IsNullOrWhiteSpace(punch.Pin) || punch.Time == default)
                {
                    skipped++;
                    continue;
                }

                var pin = punch.Pin.Trim();
                var externalId = string.IsNullOrWhiteSpace(punch.ExternalId) ? null : punch.ExternalId.Trim();

                if (externalId != null && !seen.Add(externalId))
                {
                    skipped++;
                    continue;
                }

                byPin.TryGetValue(pin, out var employee);
                if (employee == null) unmatched++;

                _context.AttendanceLogs.Add(new AttendanceLog
                {
                    DeviceId = deviceId,
                    EmployeeId = employee?.Id,
                    Pin = pin,
                    PunchTime = punch.Time,
                    PunchType = NormalizePunchType(punch.Type),
                    SourceLogId = externalId,
                    IsProcessed = false,
                    CreatedAt = DateTime.Now
                });
                saved++;
            }

            if (saved > 0) await _context.SaveChangesAsync();

            await _audit.Log("IngestPunches", "AttendanceLog", deviceId ?? 0,
                $"{saved} بصمة محفوظة | {skipped} مكرر | {unmatched} بلا موظف مطابق");

            return (saved, skipped, unmatched);
        }

        private static string NormalizePunchType(string type) => (type ?? "").Trim().ToLowerInvariant() switch
        {
            "in" or "i" or "1" or "checkin" => "In",
            "out" or "o" or "2" or "checkout" => "Out",
            _ => "Unknown"
        };

        // ===================== الإجازات =====================

        public static readonly string[] LeaveTypes = { "Annual", "Sick", "Emergency", "Unpaid", "Official" };

        public static string LeaveTypeLabel(string type) => type switch
        {
            "Annual" => "سنوية",
            "Sick" => "مرضية",
            "Emergency" => "طارئة",
            "Unpaid" => "بدون أجر",
            "Official" => "رسمية",
            _ => type ?? ""
        };

        public static string LeaveStatusLabel(string status) => status switch
        {
            "Pending" => "قيد المراجعة",
            "Approved" => "معتمدة",
            "Rejected" => "مرفوضة",
            "Cancelled" => "ملغاة",
            _ => status ?? ""
        };

        /// <summary>
        /// أيام العمل الواقعة في المدى. وردية بلا أيام عمل معرَّفة = كل أيام التقويم:
        /// موظفٌ بلا وردية لا يمكن سؤاله «هل الخميس عمل؟»، وما يُكتب على الورقة هو المدى كله.
        /// </summary>
        public static List<DateTime> WorkDaysIn(Shift shift, DateTime from, DateTime toInclusive)
        {
            var days = new List<DateTime>();
            if (toInclusive.Date < from.Date) return days;

            var week = shift?.WorkDays;
            var hasWeek = week != null && week.Length == 7;

            for (var d = from.Date; d <= toInclusive.Date; d = d.AddDays(1))
            {
                if (!hasWeek || week[(int)d.DayOfWeek] == '1') days.Add(d.Date);
            }
            return days;
        }

        /// <summary>
        /// رصيد السنوية لسنة. الرصيد مشتقّ لا جدول مستقل: لا شيء يُبقي «المتبقي» صحيحاً
        /// بعد حذف طلب أو التراجع عن اعتماد، بينما يبقى المجموع دائماً بقايا الطلبات نفسها.
        /// </summary>
        public async Task<(decimal Entitled, decimal Used, decimal Pending)> AnnualBalanceAsync(int employeeId, int year)
        {
            var employee = await _context.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId)
                ?? throw new Exception("الموظف غير موجود");

            var from = new DateTime(year, 1, 1);
            var to = from.AddYears(1);

            var rows = await _context.LeaveRequests.AsNoTracking()
                .Where(l => l.EmployeeId == employeeId && l.Type == "Annual"
                            && l.StartDate >= from && l.StartDate < to)
                .Select(l => new { l.Status, l.Days })
                .ToListAsync();

            return (employee.AnnualLeaveDays,
                rows.Where(r => r.Status == "Approved").Sum(r => r.Days),
                rows.Where(r => r.Status == "Pending").Sum(r => r.Days));
        }

        public async Task<LeaveRequest> CreateLeaveAsync(CreateLeaveDto dto, int? userId)
        {
            var employee = await _context.Employees.Include(e => e.Shift).AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == dto.EmployeeId)
                ?? throw new Exception("الموظف غير موجود");

            var from = dto.StartDate.Date;
            var to = dto.EndDate.Date;
            if (to < from) throw new Exception("تاريخ نهاية الإجازة قبل بدايتها");
            if ((to - from).TotalDays > 366) throw new Exception("مدة الإجازة أطول من سنة — قسّمها على طلبين");
            if (from < employee.HireDate.Date)
                throw new Exception($"الإجازة قبل تعيين {employee.FullName} ({employee.HireDate:yyyy-MM-dd})");

            var workDays = WorkDaysIn(employee.Shift, from, to);
            if (workDays.Count == 0)
                throw new Exception("لا أيام عمل في هذه الفترة عند وردية الموظف، فلا شيء يُخصم من الرصيد");

            // طلبان متداخلان = رصيدٌ يُخصم مرّة وأيامٌ تُكتب مرّتين
            var overlap = await _context.LeaveRequests.AsNoTracking().AnyAsync(l => l.EmployeeId == employee.Id
                && (l.Status == "Pending" || l.Status == "Approved")
                && l.StartDate <= to && l.EndDate >= from);
            if (overlap) throw new Exception("لهذا الموظف طلب إجازة يغطي جزءاً من هذه الفترة");

            var leave = new LeaveRequest
            {
                EmployeeId = employee.Id,
                Type = string.IsNullOrWhiteSpace(dto.Type) ? "Annual" : dto.Type.Trim(),
                StartDate = from,
                EndDate = to,
                Days = workDays.Count,
                Status = "Pending",
                Reason = string.IsNullOrWhiteSpace(dto.Reason) ? null : dto.Reason.Trim(),
                CreatedBy = userId,
                CreatedAt = DateTime.Now
            };
            _context.LeaveRequests.Add(leave);
            await _context.SaveChangesAsync();

            await _audit.Log("CreateLeave", "LeaveRequest", leave.Id,
                $"{employee.FullName} | {LeaveTypeLabel(leave.Type)} | {from:yyyy-MM-dd} ← {to:yyyy-MM-dd} | {leave.Days:0.##} يوم");

            return leave;
        }

        /// <summary>
        /// قرار في طلب: Approved أو Rejected أو Cancelled. الاعتماد يكتب أيام الإجازة في
        /// الدوام — فمنها يُحتسب الراتب، والخصم لا يقع على يوم إجازته معتمدة. الإجازة بلا
        /// أجر تُكتب غياباً لتلتقطها مسير الرواتب كما يلتقط أي غياب آخر.
        /// يعيد (الطلب، ما كُتب، ما تجاوزته لأن فيه بصمة أو تصحيحاً يدوياً).
        /// </summary>
        public async Task<(LeaveRequest Leave, int Written, int Skipped)> DecideLeaveAsync(int id,
            string decision, LeaveDecisionDto dto, int? userId)
        {
            var leave = await _context.LeaveRequests.FirstOrDefaultAsync(l => l.Id == id)
                ?? throw new Exception("طلب الإجازة غير موجود");

            var employee = await _context.Employees.Include(e => e.Shift).AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == leave.EmployeeId)
                ?? throw new Exception("الموظف غير موجود");

            if (leave.Status == decision)
                throw new Exception($"الطلب {LeaveStatusLabel(leave.Status)} أصلاً");
            if (decision != "Approved" && decision != "Rejected" && decision != "Cancelled")
                throw new Exception("القرار يجب أن يكون اعتماداً أو رفضاً أو إلغاءً");

            var from = leave.StartDate.Date;
            var to = leave.EndDate.Date;
            var window = await RunsInWindowAsync(from, to);
            if (window.Any(r => r.Status == "Approved" || r.Status == "Paid"))
                throw new Exception("مسير أحد أشهر هذه الفترة معتمد أو مدفوع — ألغِ المسير أولاً ثم عدّل الإجازة");

            var written = 0;
            var skipped = 0;

            if (decision == "Approved")
            {
                var clash = await _context.LeaveRequests.AsNoTracking().AnyAsync(l => l.Id != leave.Id
                    && l.EmployeeId == leave.EmployeeId && l.Status == "Approved"
                    && l.StartDate <= to && l.EndDate >= from);
                if (clash) throw new Exception("لهذا الموظف إجازة معتمدة تغطي جزءاً من هذه الفترة");

                if (leave.Type == "Annual" && dto?.Force != true)
                {
                    var (entitled, used, _) = await AnnualBalanceAsync(leave.EmployeeId, from.Year);
                    var shortfall = used + leave.Days - entitled;
                    if (entitled > 0 && shortfall > 0)
                        throw new Exception($"رصيد {employee.FullName} السنوي {entitled:0.#} يوم، استهلك منه {used:0.##} " +
                                           $"وهذا الطلب {leave.Days:0.##} — العجز {shortfall:0.##} يوم. " +
                                           "اعتمده صراحةً رغم الرصيد إن كان القرار متعمَّداً");
                }

                var result = await WriteLeaveDaysAsync(leave, employee);
                written = result.written;
                skipped = result.skipped;
            }
            else
            {
                // كان معتمَداً فيُكنس ما كتبه، وإلا فلا أيام له أصلاً
                if (leave.Status == "Approved")
                    await RemoveLeaveDaysAsync(leave.Id);
            }

            leave.Status = decision;
            leave.DecidedBy = userId;
            leave.DecidedAt = DateTime.Now;
            leave.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto?.Note)) leave.DecisionNote = dto.Note.Trim();

            await _context.SaveChangesAsync();

            foreach (var run in window.Where(r => r.Status == "Draft"))
                await RecalcRunAsync(run.Id);

            await _audit.Log(decision == "Approved" ? "ApproveLeave" : decision == "Rejected" ? "RejectLeave" : "CancelLeave",
                "LeaveRequest", leave.Id,
                $"{employee.FullName} | {LeaveTypeLabel(leave.Type)} | {from:yyyy-MM-dd} ← {to:yyyy-MM-dd} | {leave.Days:0.##} يوم" +
                (decision == "Approved" ? $" | كُتب {written} يوم" + (skipped > 0 ? $" (تجاوز {skipped})" : "") : ""));

            return (leave, written, skipped);
        }

        public async Task DeleteLeaveAsync(int id)
        {
            var leave = await _context.LeaveRequests.FirstOrDefaultAsync(l => l.Id == id)
                ?? throw new Exception("طلب الإجازة غير موجود");

            var window = await RunsInWindowAsync(leave.StartDate, leave.EndDate);
            if (window.Any(r => r.Status == "Approved" || r.Status == "Paid"))
                throw new Exception("مسير أحد أشهر هذه الفترة معتمد أو مدفوع — لا يُحذف ما غيّر راتباً سابقاً");

            await RemoveLeaveDaysAsync(leave.Id);
            _context.LeaveRequests.Remove(leave);
            await _context.SaveChangesAsync();

            foreach (var run in window.Where(r => r.Status == "Draft"))
                await RecalcRunAsync(run.Id);

            await _audit.Log("DeleteLeave", "LeaveRequest", id,
                $"{leave.StartDate:yyyy-MM-dd} ← {leave.EndDate:yyyy-MM-dd} | {LeaveTypeLabel(leave.Type)}");
        }

        /// <summary>
        /// يكتب «إجازة» في أيام العمل الفارغة فقط. يوماً فيه بصمة أو تصحيح يدوي حضورٌ
        /// حقيقي، فمسحه بقرار إجازة أسوأ من يومٍ لم تُحدَّث حالته.
        /// </summary>
        private async Task<(int written, int skipped)> WriteLeaveDaysAsync(LeaveRequest leave, Employee employee)
        {
            var from = leave.StartDate.Date;
            var to = leave.EndDate.Date;
            var status = leave.Type == "Unpaid" ? "Absent" : "Leave";
            var note = $"{LeaveTypeLabel(leave.Type)} رقم {leave.Id}";

            var booked = (await _context.AttendanceRecords
                .Where(a => a.EmployeeId == employee.Id && a.CheckDate >= from && a.CheckDate <= to)
                .ToListAsync())
                .GroupBy(a => a.CheckDate.Date)
                .ToDictionary(g => g.Key, g => g.First());

            var written = 0;
            var skipped = 0;

            foreach (var day in WorkDaysIn(employee.Shift, from, to))
            {
                if (booked.TryGetValue(day, out var record))
                {
                    if (record.LeaveRequestId != leave.Id)
                    {
                        skipped++;
                        continue;
                    }
                    record.Status = status;
                    record.Notes = note;
                    record.UpdatedAt = DateTime.Now;
                }
                else
                {
                    record = new AttendanceRecord
                    {
                        EmployeeId = employee.Id,
                        CheckDate = day,
                        Status = status,
                        Source = "Leave",
                        LeaveRequestId = leave.Id,
                        Notes = note,
                        CreatedAt = DateTime.Now
                    };
                    _context.AttendanceRecords.Add(record);
                    booked[day] = record;
                }
                written++;
            }

            return (written, skipped);
        }

        /// <summary>
        /// يحذف أيام الإجازة التي كتبتها هي فقط. حارس Source يبقى احتياطاً: البصمة
        /// والتصحيح اليدوي يفكّان الربط، لكن سجلًا قديماً بلا فكّ ربط لا يُمحى معه حضور.
        /// </summary>
        private async Task<int> RemoveLeaveDaysAsync(int leaveId) =>
            await _context.AttendanceRecords
                .Where(a => a.LeaveRequestId == leaveId && a.Source == "Leave")
                .ExecuteDeleteAsync();

        /// <summary>المسيرات التي تلامس أشهر المدى (بداية من أول شهر إلى آخر شهر فيه يوم).</summary>
        private async Task<List<PayrollRun>> RunsInWindowAsync(DateTime from, DateTime to)
        {
            var lo = new DateTime(from.Year, from.Month, 1);
            var hi = new DateTime(to.Year, to.Month, 1);
            var loKey = lo.Year * 12 + lo.Month;
            var hiKey = hi.Year * 12 + hi.Month;

            var runs = await _context.PayrollRuns.AsNoTracking()
                .Where(r => r.Year >= lo.Year && r.Year <= hi.Year)
                .ToListAsync();

            return runs.Where(r =>
            {
                var key = r.Year * 12 + r.Month;
                return key >= loKey && key <= hiKey;
            }).OrderBy(r => r.Year).ThenBy(r => r.Month).ToList();
        }

        // ===================== مسير الرواتب =====================

        /// <summary>
        /// ينشئ (أو يعيد توليد) مسير شهر كامل. الراتب والأسطر تُجمَّد لحظة التوليد،
        /// والتوليد مسموح على المسودة فقط حتى لا تتغيّر رواتب معتمدة أو مدفوعة.
        /// </summary>
        public async Task<PayrollRun> GenerateRunAsync(int year, int month, GeneratePayrollOptions options, int? userId)
        {
            if (month < 1 || month > 12) throw new Exception("شهر غير صحيح");
            options ??= new GeneratePayrollOptions();

            var from = new DateTime(year, month, 1);
            var to = from.AddMonths(1);
            var monthName = MonthNameAr(month);

            var run = await _context.PayrollRuns.FirstOrDefaultAsync(r => r.Year == year && r.Month == month);

            // المسير الملغى يعود مسودة ويُعاد بناؤه: لا يوجد سطر ثانٍ لنفس الشهر (فهرس فريد)،
            // ولو بقي ممنوعاً لتعذّر توليد رواتب أي شهر أُلغي بالخطأ إلى الأبد.
            if (run != null && run.Status == "Cancelled")
            {
                run.Status = "Draft";
                run.ApprovedAt = null;
            }

            if (run != null && run.Status != "Draft")
                throw new Exception($"مسير {monthName} {year} أصبح {StatusLabel(run.Status)} ولا يمكن إعادة توليده");

            var employees = await _context.Employees
                .Include(e => e.Shift)
                .Where(e => e.Status == "Active" && e.HireDate < to)
                .OrderBy(e => e.FullName)
                .ToListAsync();

            if (employees.Count == 0)
                throw new Exception("لا يوجد موظف نشط — أضف الموظفين أولاً");

            var employeeIds = employees.Select(e => e.Id).ToList();

            var attendance = await _context.AttendanceRecords.AsNoTracking()
                .Where(a => employeeIds.Contains(a.EmployeeId) && a.CheckDate >= from && a.CheckDate < to)
                .ToListAsync();

            // الحركات اليدوية غير الموزّعة على مسير سابق فقط، حتى لا تُحسب في مسيرين.
            // حركات البرنامج لا تُستعاد أبداً: هذا التوليد يُنشئها من الحضور من جديد.
            var pending = await _context.SalaryAdjustments.AsNoTracking()
                .Where(a => employeeIds.Contains(a.EmployeeId)
                            && !a.IsAuto
                            && a.PayrollRunId == null
                            && a.Date >= from && a.Date < to)
                .ToListAsync();

            // عملةُ المسير تُختام مع أسطره: موظفٌ على ليرةٍ وموظفٌ على دولارٍ صافٍ واحدٌ
            // لا يقرؤه صندوقٌ ولا ميزان، فالخلطُ رفضٌ هنا لا جمعٌ على العمود.
            var currency = SalaryPricing.ResolveRunCurrency(employees.Select(e => e.SalaryCurrency));

            using var tx = await _context.Database.BeginTransactionAsync();

            if (run == null)
            {
                run = new PayrollRun
                {
                    Year = year,
                    Month = month,
                    Status = "Draft",
                    Currency = currency,
                    CreatedBy = userId,
                    CreatedAt = DateTime.Now
                };
                _context.PayrollRuns.Add(run);
            }
            else
            {
                run.Currency = currency;

                await _context.PayrollItems.Where(i => i.PayrollRunId == run.Id).ExecuteDeleteAsync();

                // حركات الغياب/التأخير/الإضافي تُعاد توليدتها؛ الحركات اليدوية تبقى في مكانها.
                // يُكنَس أيضاً كل حركة توليدية يتيمة من هذا الشهر (من مسير أُلغي سابقاً)،
                // وإلا التقطها التوليد التالي وحسب المبلغ مرتين.
                await _context.SalaryAdjustments
                    .Where(a => a.IsAuto && (a.PayrollRunId == run.Id
                        || (a.PayrollRunId == null && employeeIds.Contains(a.EmployeeId)
                            && a.Date >= from && a.Date < to)))
                    .ExecuteDeleteAsync();
            }

            await _context.SaveChangesAsync();

            if (pending.Count > 0)
            {
                var pendingIds = pending.Select(a => a.Id).ToList();
                await _context.SalaryAdjustments
                    .Where(a => pendingIds.Contains(a.Id))
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.PayrollRunId, run.Id));
            }

            foreach (var employee in employees)
            {
                _context.PayrollItems.Add(new PayrollItem
                {
                    PayrollRunId = run.Id,
                    EmployeeId = employee.Id,
                    BaseSalary = employee.BaseSalary
                });

                var mine = attendance.Where(a => a.EmployeeId == employee.Id).ToList();
                var absentDays = mine.Count(a => a.Status == "Absent");
                var lateMinutes = mine.Sum(a => a.LateMinutes);
                var overtimeMinutes = mine.Sum(a => a.OvertimeMinutes ?? 0);

                // الخصم من الحضور يُكتب حركة ظاهرة قابلة للتعديل، لا رقماً مخفياً داخل السطر
                if (options.DeductForAbsence && absentDays > 0)
                    AddAutoAdjustment(employee, run.Id, "Deduction", "Absence",
                        Round2(DailyRate(employee.BaseSalary) * absentDays),
                        $"{absentDays} يوم غياب × {Format(DailyRate(employee.BaseSalary))}",
                        to.AddDays(-1), userId);

                if (options.DeductForLate && lateMinutes > 0)
                    AddAutoAdjustment(employee, run.Id, "Deduction", "Late",
                        Round2(HourlyRate(employee.BaseSalary) * lateMinutes / 60m),
                        $"{lateMinutes} دقيقة تأخير", to.AddDays(-1), userId);

                if (options.PayOvertime && overtimeMinutes > 0)
                    AddAutoAdjustment(employee, run.Id, "Addition", "Overtime",
                        Round2(HourlyRate(employee.BaseSalary) * overtimeMinutes / 60m * options.OvertimeMultiplier),
                        $"{overtimeMinutes} دقيقة إضافية × {options.OvertimeMultiplier:0.##}",
                        to.AddDays(-1), userId);
            }

            await _context.SaveChangesAsync();

            await RecalcAsync(run, from, to);
            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            await _audit.Log("GeneratePayroll", "PayrollRun", run.Id,
                $"{year}-{month:00} | {run.EmployeeCount} موظف | صافي {Format(run.NetTotal)} {SalaryPricing.Label(currency)}");

            return run;
        }

        private void AddAutoAdjustment(Employee employee, int runId, string type, string category,
            decimal amount, string reason, DateTime date, int? userId)
        {
            if (amount <= 0) return;

            _context.SalaryAdjustments.Add(new SalaryAdjustment
            {
                EmployeeId = employee.Id,
                PayrollRunId = runId,
                Type = type,
                Category = category,
                Amount = amount,
                Reason = reason,
                Date = date,
                IsAuto = true,
                CreatedBy = userId,
                CreatedAt = DateTime.Now
            });
        }

        /// <summary>
        /// يعيد حساب أسطر المسير وإجمالياته من الحضور ومن الحركات المخزّنة، من دون أن يمسّ
        /// الراتب الأساسي المجمَّد ولا ينشئ أي حركة. تُستدعى بعد إضافة أو حذف حركة يدوية.
        /// </summary>
        public async Task<PayrollRun> RecalcRunAsync(int runId)
        {
            var run = await _context.PayrollRuns.FirstOrDefaultAsync(r => r.Id == runId)
                      ?? throw new Exception("المسير غير موجود");
            if (run.Status == "Paid") throw new Exception("مسير مدفوع — أرقامه نهائية");

            var from = new DateTime(run.Year, run.Month, 1);
            await RecalcAsync(run, from, from.AddMonths(1));
            await _context.SaveChangesAsync();
            return run;
        }

        private async Task RecalcAsync(PayrollRun run, DateTime from, DateTime to)
        {
            var items = await _context.PayrollItems.Where(i => i.PayrollRunId == run.Id).ToListAsync();
            if (items.Count == 0)
            {
                run.EmployeeCount = 0;
                run.BaseTotal = run.AdditionsTotal = run.DeductionsTotal = run.NetTotal = 0m;
                return;
            }

            var employeeIds = items.Select(i => i.EmployeeId).ToList();

            var attendance = await _context.AttendanceRecords.AsNoTracking()
                .Where(a => employeeIds.Contains(a.EmployeeId) && a.CheckDate >= from && a.CheckDate < to)
                .ToListAsync();

            var adjustments = await _context.SalaryAdjustments.AsNoTracking()
                .Where(a => a.PayrollRunId == run.Id)
                .ToListAsync();

            foreach (var item in items)
            {
                var mine = attendance.Where(a => a.EmployeeId == item.EmployeeId).ToList();
                var mineAdjustments = adjustments.Where(a => a.EmployeeId == item.EmployeeId).ToList();

                item.PresentDays = mine.Count(a => a.Status == "Present" || a.Status == "Late");
                item.AbsentDays = mine.Count(a => a.Status == "Absent");
                item.LateMinutes = mine.Sum(a => a.LateMinutes);
                item.OvertimeMinutes = mine.Sum(a => a.OvertimeMinutes ?? 0);

                item.Additions = Round2(mineAdjustments.Where(a => a.Type == "Addition").Sum(a => a.Amount));
                item.Deductions = Round2(mineAdjustments.Where(a => a.Type == "Deduction").Sum(a => a.Amount));
                item.Net = Round2(item.BaseSalary + item.Additions - item.Deductions);

                item.Notes = mine.Count == 0
                    ? "لا توجد سجلات حضور لهذا الشهر"
                    : (item.Net < 0 ? "الخصومات تتجاوز الراتب الأساسي" : null);
            }

            run.EmployeeCount = items.Count;
            run.BaseTotal = Round2(items.Sum(i => i.BaseSalary));
            run.AdditionsTotal = Round2(items.Sum(i => i.Additions));
            run.DeductionsTotal = Round2(items.Sum(i => i.Deductions));
            run.NetTotal = Round2(items.Sum(i => i.Net));
        }

        /// <summary>اعتماد المسودة. لا يغيّر الأرقام ولا يلمس الصندوق.</summary>
        public async Task<PayrollRun> ApproveRunAsync(int id)
        {
            var run = await _context.PayrollRuns.FindAsync(id);
            if (run == null) throw new Exception("المسير غير موجود");
            if (run.Status != "Draft") throw new Exception("يمكن اعتماد مسودة فقط");

            run.Status = "Approved";
            run.ApprovedAt = DateTime.Now;
            await _context.SaveChangesAsync();
            await _audit.Log("ApprovePayroll", "PayrollRun", id);
            return run;
        }

        /// <summary>إلغاء المسير. المسير المدفوع لا يُلغى لأنه ترك حركات في الصندوق.</summary>
        public async Task<PayrollRun> CancelRunAsync(int id)
        {
            var run = await _context.PayrollRuns.FindAsync(id);
            if (run == null) throw new Exception("المسير غير موجود");
            if (run.Status == "Paid") throw new Exception("مسير مدفوع — لا يمكن إلغاؤه من هنا");
            if (run.Status == "Cancelled") throw new Exception("المسير ملغى أصلاً");

            // حركات البرنامج تُحذف: لا معنى لغياب مؤقّت بلا مسير، ولو بقيت بلا صاحب
            // لالتقطها التوليد التالي وضاعف المبلغ. اليدوية تعود غير موزّعة.
            await _context.SalaryAdjustments
                .Where(a => a.PayrollRunId == run.Id && a.IsAuto)
                .ExecuteDeleteAsync();

            await _context.SalaryAdjustments
                .Where(a => a.PayrollRunId == run.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.PayrollRunId, (int?)null));

            run.Status = "Cancelled";
            await _context.SaveChangesAsync();
            await _audit.Log("CancelPayroll", "PayrollRun", id);
            return run;
        }

        /// <summary>
        /// صرفُ المسير: حركةٌ واحدةٌ لكل موظفٍ من صندوقِ الصرف، يرحّلها CashBoxService
        /// إلى الدفتر على حساب الرواتب. عملةُ المستند شيءٌ وجيبُ المدفوعِ شيءٌ آخر: راتبٌ
        /// دولاريٌّ يُدفع ليراتٍ فيُخصم من صندوق الليرة بعددِ الليراتِ التي دُفعت فعلاً
        /// بسعرِ الصرفِ لحظةَ الدفع — لا بسعرِ يومِ التوليد ولا بسعرِ الغد. لقطةُ ما خرج
        /// تُحفظ على المسير، لأن من يراجعه بعد سنةٍ يقرأ ما دُفع لا ما يساويه السوق الآن.
        /// فشلُ الرصيد يوقف الصرفَ كله.
        /// </summary>
        public async Task<PayrollRun> PayRunAsync(int id, PayPayrollDto dto, int userId,
            bool actorIsSupervisor = false)
        {
            var run = await _context.PayrollRuns
                .Include(r => r.Items).ThenInclude(i => i.Employee)
                .FirstOrDefaultAsync(r => r.Id == id);

            if (run == null) throw new Exception("المسير غير موجود");
            if (run.Status == "Paid") throw Rejection.Conflict("هذا المسير مدفوع مسبقاً");
            if (run.Status == "Cancelled") throw Rejection.Conflict("مسير ملغى لا يُصرف");
            // الاعتمادُ شرطٌ لا زينةٌ: الشاشةُ لا تعرضُ زرَّ الصرفِ إلا على مسيرٍ
            // «Approved»، فمن أرسلَ الطلبَ بيدِهِ كان يصرفُ مسوّدةً لم يقرأها أحدٌ —
            // «hr.payroll.pay» إذنٌ بالمالِ، و«hr.payroll.manage» إذنٌ بالرقمِ، ولا
            // يجمعُهُما سطرٌ واحدٌ في الدفترِ.
            if (run.Status != "Approved")
                throw Rejection.Conflict(
                    $"لا يُصرفُ مسيرٌ حالَتُهُ «{StatusLabel(run.Status)}» — اعتمدْهُ أولاً من شاشةِ الرواتبِ");
            if (run.Items == null || run.Items.Count == 0) throw Rejection.Conflict("المسير فارغ");

            var currency = SalaryPricing.Effective(run.Currency);
            var askedSettlement = string.IsNullOrWhiteSpace(dto?.SettlementCurrency)
                ? null
                : InvoiceCurrency.Normalize(dto.SettlementCurrency);

            // الصندوقُ باليد هو الجيبُ المدفوعُ منه ولو خالف عملةَ المسير — هذا هو الدفعُ
            // بالسوري. وبلا يدٍ تُلتمس عملةُ الدفعِ المطلوبة، ثم عملةُ المسير نفسِها.
            // بلا صندوقٍ في اليد يُطلب جيبُ الرواتب الطبيعي، لا أولُ صندوقٍ ليرِيٍّ في
            // الجدول: كان ذلك يُخرج المرتّبات من جيبِ التفعيلات.
            var wanted = askedSettlement ?? currency;
            var box = dto?.CashBoxId > 0
                ? await _cashBoxes.PickSettlementBoxAsync(dto.CashBoxId.Value, null, null, null, null,
                    actorUserId: userId, actorIsSupervisor: actorIsSupervisor)
                : await _cashBoxes.PickSettlementBoxAsync(null, null, wanted, null, PreferredBoxCode(wanted),
                    actorUserId: userId, actorIsSupervisor: actorIsSupervisor);
            if (box == null)
                throw new Exception(
                    $"لا صندوقُ صرفٍ نشطٌ بـ{InvoiceCurrency.Label(wanted)} — " +
                    "أنشئ صندوقاً بتلك العملة أو اختر صندوقاً بعينِه");

            var settleCurrency = InvoiceCurrency.Normalize(box.Currency);
            if (askedSettlement != null && askedSettlement != settleCurrency)
                throw new Exception(
                    $"الصندوقُ «{box.Code}» بـ{InvoiceCurrency.Label(settleCurrency)} والدفعُ مطلوبٌ " +
                    $"بـ{InvoiceCurrency.Label(askedSettlement)} — اختر صندوقَ عملتِه أو اترك العملة");

            var monthName = MonthNameAr(run.Month);
            var accountId = await PayrollExpenseAccountIdAsync();
            var paidCount = 0;
            var settledTotal = 0m;
            var baseTotal = 0m;
            decimal? docRate = null, settleRate = null;

            // لحظةُ صرفٍ واحدةٌ للمسير كلّه: سعرُ اليوم يُقرأ مرتين لو أُخذ Now عند
            // كلِّ موظفٍ ثم Now ثانيةً عند القيد، فيفصل بين راتبين في المسير نفسِه
            // فرقُ سعرٍ لا يبرّره شيء أمام المحاسب.
            var paidAt = DateTime.Now;

            using var tx = await _context.Database.BeginTransactionAsync();

            // القفلُ ثمَّ إعادةُ القراءةِ على ما كتبَهُ صاحبُ المعاملةِ السابقة: صرْفانِ
            // متزامنانِ قرآ «Approved» قبلَ أن يُكتبَ أيُّهما، فأنزلا حركةً لكلِّ موظفٍ
            // مرّتينِ من الصندوقِ نفسِهِ. الذمّةُ تُدفَعُ مرّةً أو لا تُدفَع — والحالةُ
            // تُعادُ قراءتُها بعدَ القفلِ لا قبلَهُ.
            await _context.PayrollRuns
                .FromSqlInterpolated($"SELECT * FROM `PayrollRuns` WHERE `Id` = {id} LIMIT 1 FOR UPDATE")
                .FirstOrDefaultAsync();
            await _context.Entry(run).ReloadAsync();
            if (run.Status == "Paid")
                throw Rejection.Conflict("سبقتْ يدٌ أخرى إلى صرفِ هذا المسير في اللحظةِ نفسِها — الثاني لم يُدفَع");
            if (run.Status != "Approved")
                throw Rejection.Conflict(
                    $"لا يُصرفُ مسيرٌ حالَتُهُ «{StatusLabel(run.Status)}» — اعتمدْهُ أولاً من شاشةِ الرواتبِ");

            foreach (var item in run.Items.Where(i => i.Net > 0).OrderBy(i => i.EmployeeId))
            {
                var settled = await _cashBoxes.SettleReferenceAsync(
                    box.Id, "Out", item.Net, currency, settleCurrency, accountId,
                    "Payroll", item.Id,
                    $"راتب {monthName} {run.Year} — {item.Employee?.FullName}",
                    userId, paidAt, dto?.ExchangeRate, dto?.SettlementRate, actorIsSupervisor);

                docRate ??= settled.ExchangeRate;
                settleRate ??= settled.SettlementRate;
                settledTotal += settled.Amount;
                baseTotal += settled.BaseAmount;
                paidCount++;
            }

            run.Status = "Paid";
            run.PaidAt = paidAt;
            run.PaidBy = userId;
            run.CashBoxId = box.Id;
            run.Currency = currency;
            run.ExchangeRate = docRate;
            run.SettlementCurrency = paidCount > 0 ? settleCurrency : null;
            run.SettlementRate = settleRate;
            run.SettlementAmount = paidCount > 0 ? InvoiceCurrency.Round(settledTotal) : null;
            run.NetBase = InvoiceCurrency.Round(baseTotal);
            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            await _audit.Log("PayPayroll", "PayrollRun", id,
                $"صرف {paidCount} موظف من «{box.Code}» | {Format(run.NetTotal)} {SalaryPricing.Label(currency)}" +
                $" = {Format(run.NetBase)} ليرة @{Format(docRate ?? 1m)}");

            return run;
        }

        /// <summary>حساب المصروف الذي يُرحَّل إليه الراتب (5301). null = يقررها CashBoxService.</summary>
        private async Task<int?> PayrollExpenseAccountIdAsync()
        {
            var acc = await _context.Accounts.AsNoTracking()
                .FirstOrDefaultAsync(a => a.Code == PayrollExpenseCode && a.IsActive);
            return acc?.Id;
        }

        /// <summary>جيبُ الرواتب الطبيعي لكل عملة، أو null ليُترك الاختيارُ لأولِ صندوقٍ
        /// نشِطٍ بعملتِه. الصناديقُ المزروعة معروفةُ الرمز، والتفضيلُ رجحانٌ لا شرط:
        /// لا صندوقَ يُرفض لأنه سُمّي لاحقاً.</summary>
        private static string PreferredBoxCode(string currency) => currency switch
        {
            InvoiceCurrency.Base => "CASH",
            "USD" => "USD",
            _ => null
        };

        /// <summary>
        /// عملةُ راتبِ الموظفِ ورقمُه بعد طلبِ تعديل. تغييرُ العملة تحويلٌ لا إعادةُ
        /// قراءة: شاشةُ الموظفين تُعيد رقمَها كما تقرأه، فـ«أُرسل راتبٌ جديد» لا يعني
        /// «كُتب بالعملة الجديدة». بلا سعرٍ صريحٍ أو تصريحٍ بإعادة الكتابة يبقى الرقمُ
        /// ثمانمئةِ ألفِ ليرةٍ نفسه مُعاداً تفسيره ثمانمئةَ ألفِ دولار — تكلفةُ عملٍ
        /// مضاعفةٌ ثلاثينَ ألفَ مرةٍ لا يصرخ فيها أحدٌ حتى يأتي مسيرُ الشهر.
        /// المسيرُ المفتوح حاجزٌ آخر: أسطرُه جُمّدت بعملةٍ، فقلبُ العملة تحتها يترك
        /// صافياً بعملتين، والأصدقُ أن يُلغى المسيرُ أو يُصرف ثم يُعاد توليده.
        /// </summary>
        public async Task<(string Currency, decimal Salary)> ResolveSalaryAsync(
            Employee employee, string askedCurrency, decimal? conversionRate,
            bool? salariesRewritten, decimal askedSalary)
        {
            var current = SalaryPricing.Effective(employee.SalaryCurrency);
            var asked = string.IsNullOrWhiteSpace(askedCurrency)
                ? current
                : SalaryPricing.EnsurePayable(askedCurrency);

            if (asked == current) return (asked, askedSalary);

            var openRun = await _context.PayrollItems.AsNoTracking()
                .Where(i => i.EmployeeId == employee.Id
                            && i.PayrollRun.Status != "Paid" && i.PayrollRun.Status != "Cancelled")
                .Select(i => new { i.PayrollRun.Id, i.PayrollRun.Year, i.PayrollRun.Month, i.PayrollRun.Status })
                .FirstOrDefaultAsync();
            if (openRun != null)
                throw new Exception(
                    $"له سطورٌ في مسير {MonthNameAr(openRun.Month)} {openRun.Year} وهو {StatusLabel(openRun.Status)} — " +
                    "ألغِ المسيرَ أو اصرفه قبل تغيير العملة، ثم أعد توليدَه بها");

            if (salariesRewritten == true) return (asked, askedSalary);

            if (employee.BaseSalary == 0m && askedSalary == 0m) return (asked, askedSalary);

            var rate = conversionRate ?? 0m;
            if (rate <= 0m)
                throw new Exception(
                    $"تحويلُ راتب {employee.FullName} من {SalaryPricing.Label(current)} إلى " +
                    $"{SalaryPricing.Label(asked)} يحتاج سعرَ صرفٍ صريحاً (كم ليرةٌ للدولار) " +
                    "— أو اكتب الراتبَ الجديد بالعملة الجديدة وصرّح به");
            return (asked, SalaryPricing.Convert(askedSalary, current, asked, rate));
        }

        // ===================== أدوات =====================

        public static decimal DailyRate(decimal baseSalary) => baseSalary / SalaryDaysPerMonth;

        public static decimal HourlyRate(decimal baseSalary) => baseSalary / (SalaryDaysPerMonth * 8m);

        private static decimal Round2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

        private static string Format(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        public static string StatusLabel(string status) => status switch
        {
            "Draft" => "مسودة",
            "Approved" => "معتمد",
            "Paid" => "مدفوع",
            "Cancelled" => "ملغى",
            _ => status
        };

        /// <summary>أسماء الأشهر كما يقرأها المستخدم الشامي، مطابقة لـ MONTHS_AR في الواجهة.</summary>
        private static readonly string[] MonthsAr =
        {
            "كانون الثاني", "شباط", "آذار", "نيسان", "أيار", "حزيران",
            "تموز", "آب", "أيلول", "تشرين الأول", "تشرين الثاني", "كانون الأول",
        };

        public static string MonthNameAr(int month) =>
            month >= 1 && month <= 12 ? MonthsAr[month - 1] : month.ToString(CultureInfo.InvariantCulture);
    }
}
