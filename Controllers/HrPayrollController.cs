using System;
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
    /// مسير الرواتب والإضافات والخصومات. الصرف يخرج من صندوق محدد حركةً لكل موظف،
    /// ثم يرحّله CashBoxService إلى دفتر القيد المزدوج على حساب الرواتب.
    /// </summary>
    [ApiController]
    [Route("api/hr/payroll")]
    [Authorize(Policy = "Staff")]
    [HasPermission("hr.payroll.view")]
    public class HrPayrollController : ControllerBase
    {
        private static readonly string[] AdjustmentTypes = { "Addition", "Deduction" };
        private static readonly string[] AdjustmentCategories =
        {
            "Bonus", "Overtime", "Incentive", "Absence", "Late", "Penalty", "Loan", "Advance", "Other"
        };

        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly HrService _hr;
        private readonly BranchScopeService _branches;

        public HrPayrollController(AppDbContext context, AuditService audit, HrService hr,
            BranchScopeService branches)
        {
            _context = context;
            _audit = audit;
            _hr = hr;
            _branches = branches;
        }

        private int? UserId =>
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (int?)null;

        // ===================== المسيرات =====================

        [HttpGet]
        public async Task<IActionResult> GetRuns([FromQuery] int? year, [FromQuery] int pageSize = 24)
        {
            if (pageSize < 1 || pageSize > 120) pageSize = 24;

            var q = _context.PayrollRuns.AsNoTracking().AsQueryable();
            if (year.HasValue) q = q.Where(r => r.Year == year.Value);

            var rows = await q.OrderByDescending(r => r.Year).ThenByDescending(r => r.Month).Take(pageSize)
                .Select(r => new
                {
                    r.Id,
                    r.Year,
                    r.Month,
                    r.Status,
                    r.EmployeeCount,
                    r.BaseTotal,
                    r.AdditionsTotal,
                    r.DeductionsTotal,
                    r.NetTotal,
                    r.CashBoxId,
                    // الأعمدةُ تُقرأ هنا كما هي: فراغُ Currency مسيرٌ قديمٌ بالليرة،
                    // والقيمةُ بالليرة محفوظةٌ في NetBase ولا تُستعاد من سعرِ اليوم.
                    r.Currency,
                    r.ExchangeRate,
                    r.NetBase,
                    r.SettlementCurrency,
                    r.SettlementAmount,
                    r.CreatedAt,
                    r.ApprovedAt,
                    r.PaidAt,
                    r.Notes
                })
                .ToListAsync();

            var boxIds = rows.Where(r => r.CashBoxId.HasValue).Select(r => r.CashBoxId.Value).Distinct().ToList();
            var visible = await _branches.VisibleCashBoxIdsAsync(await _branches.CurrentAsync());
            var boxQuery = _context.CashBoxes.AsNoTracking().Where(c => boxIds.Contains(c.Id));
            if (visible != null)
            {
                var ids = visible;
                boxQuery = boxQuery.Where(c => ids.Contains(c.Id));
            }
            var boxNames = await boxQuery.ToDictionaryAsync(c => c.Id, c => c.Name);

            var runs = rows.Select(r => new
            {
                r.Id, r.Year, r.Month, r.Status, r.EmployeeCount,
                r.BaseTotal, r.AdditionsTotal, r.DeductionsTotal, r.NetTotal,
                r.CashBoxId,
                r.Currency, r.ExchangeRate, r.NetBase, r.SettlementCurrency, r.SettlementAmount,
                CurrencyLabel = SalaryPricing.Label(r.Currency),
                SettlementCurrencyLabel = r.SettlementCurrency == null ? null : InvoiceCurrency.Label(r.SettlementCurrency),
                CashBoxName = r.CashBoxId.HasValue && boxNames.TryGetValue(r.CashBoxId.Value, out var name) ? name : null,
                r.CreatedAt, r.ApprovedAt, r.PaidAt, r.Notes
            }).ToList();

            return Ok(ApiResponse<object>.Ok(runs));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetRun(int id)
        {
            var run = await _context.PayrollRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
            if (run == null)
                return NotFound(ApiResponse<string>.Fail("المسير غير موجود"));

            var items = await _context.PayrollItems.AsNoTracking()
                .Where(i => i.PayrollRunId == id)
                .OrderBy(i => i.Employee.FullName)
                .Select(i => new
                {
                    i.Id,
                    i.EmployeeId,
                    EmployeeName = i.Employee.FullName,
                    JobTitle = i.Employee.JobTitle,
                    i.BaseSalary,
                    i.Additions,
                    i.Deductions,
                    i.Net,
                    i.PresentDays,
                    i.AbsentDays,
                    i.LateMinutes,
                    i.OvertimeMinutes,
                    i.Notes
                })
                .ToListAsync();

            var adjustments = await _context.SalaryAdjustments.AsNoTracking()
                .Where(a => a.PayrollRunId == id)
                .OrderBy(a => a.Employee.FullName).ThenBy(a => a.Type)
                .Select(a => new
                {
                    a.Id,
                    a.EmployeeId,
                    EmployeeName = a.Employee.FullName,
                    a.Type,
                    a.Category,
                    a.Amount,
                    a.Reason,
                    a.Date,
                    a.IsAuto
                })
                .ToListAsync();

            string cashBoxName = null;
            if (run.CashBoxId.HasValue)
            {
                var visible = await _branches.VisibleCashBoxIdsAsync(await _branches.CurrentAsync());
                var boxQuery = _context.CashBoxes.AsNoTracking().Where(c => c.Id == run.CashBoxId.Value);
                if (visible != null)
                {
                    var ids = visible;
                    boxQuery = boxQuery.Where(c => ids.Contains(c.Id));
                }
                cashBoxName = await boxQuery.Select(c => c.Name).FirstOrDefaultAsync();
            }

            return Ok(ApiResponse<object>.Ok(new
            {
                run.Id,
                run.Year,
                run.Month,
                Status = run.Status,
                StatusLabel = HrService.StatusLabel(run.Status),
                run.EmployeeCount,
                run.BaseTotal,
                run.AdditionsTotal,
                run.DeductionsTotal,
                run.NetTotal,
                // عملةُ المسير وسعرُ لحظتِه: الأرقامُ أعلاه بعملة الرواتب، وما يقرؤه
                // الدفترُ هو NetBase وحده — ومن يقرأ NetTotal بلا عملةٍ يقرأ خُدعةً لا مبلغاً.
                run.Currency,
                CurrencyLabel = SalaryPricing.Label(run.Currency),
                run.ExchangeRate,
                run.NetBase,
                run.SettlementCurrency,
                // عملةُ الجيب قد تكون يوروً أو تركيةً، فقياسُها قائمةُ InvoiceCurrency
                // لا قياسُ الراتب الذي لا يعرف إلا دولاراً وليرة.
                SettlementCurrencyLabel = run.SettlementCurrency == null
                    ? null : InvoiceCurrency.Label(run.SettlementCurrency),
                run.SettlementRate,
                run.SettlementAmount,
                run.CashBoxId,
                CashBoxName = cashBoxName,
                run.CreatedAt,
                run.ApprovedAt,
                run.PaidAt,
                run.Notes,
                items,
                adjustments
            }));
        }

        /// <summary>توليد المسير أو إعادة توليدته وهو مسودة.</summary>
        [HttpPost("generate")]
        [HasPermission("hr.payroll.manage")]
        public async Task<IActionResult> Generate([FromBody] GeneratePayrollDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("أرسل السنة والشهر"));

            try
            {
                var run = await _hr.GenerateRunAsync(dto.Year, dto.Month, dto, UserId);
                var monthName = HrService.MonthNameAr(dto.Month);
                return Ok(ApiResponse<object>.Ok(new
                {
                    run.Id,
                    run.EmployeeCount,
                    run.BaseTotal,
                    run.AdditionsTotal,
                    run.DeductionsTotal,
                    run.NetTotal,
                    // الصافي بلا عملةٍ رقمٌ يتّفق مرّتين: أربعُ مئةِ دولارٍ وأربعُ مئةِ ليرة.
                    run.Currency,
                    CurrencyLabel = SalaryPricing.Label(run.Currency)
                }, $"تم توليد مسير {monthName} {dto.Year} — {run.EmployeeCount} موظف"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/approve")]
        [HasPermission("hr.payroll.manage")]
        public async Task<IActionResult> Approve(int id)
        {
            try
            {
                var run = await _hr.ApproveRunAsync(id);
                return Ok(ApiResponse<string>.Ok(null,
                    $"تم اعتماد المسير — صافي {run.NetTotal.ToString("#,##0.##", CultureInfo.InvariantCulture)}"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/pay")]
        [HasPermission("hr.payroll.pay")]
        public async Task<IActionResult> Pay(int id, [FromBody] PayPayrollDto dto)
        {
            try
            {
                // لا صندوقَ مطلقاً: المسيرُ يُدفع من صندوق عمله، ومن يريد «الدفع بالسوري»
                // يختار صندوق الليرة ويُرفق سعرَ اللحظة.
                // واليدُ التي تملكُ جيبَ غيرِها رمزٌ لا «true»: «hr.payroll.pay» بابُ
                // الصرفِ، أما الوكالةُ في عُهَدِ الموظفينَ فرمزٌ تسمّيهِ شاشةُ الأدوارِ.
                var run = await _hr.PayRunAsync(id, dto, UserId ?? 0,
                    actorIsSupervisor: await HttpContext.MayOverrideCustodyAsync(UserId));
                return Ok(ApiResponse<object>.Ok(new
                {
                    run.Id,
                    run.Status,
                    run.NetTotal,
                    run.Currency,
                    CurrencyLabel = SalaryPricing.Label(run.Currency),
                    run.ExchangeRate,
                    run.NetBase,
                    run.SettlementCurrency,
                    SettlementCurrencyLabel = run.SettlementCurrency == null
                        ? null : InvoiceCurrency.Label(run.SettlementCurrency),
                    run.SettlementRate,
                    run.SettlementAmount,
                    run.CashBoxId
                }, "تم صرف الرواتب وتسجيلها في الصندوق والدفتر العام"));
            }
            // رفضُ النطاقِ قرارٌ لا عطلٌ: يُترَكُ للموسِطةِ رمزُ 403، فالشاشةُ تُسمّي
            // المانعَ بدلَ أن ترمِيَ نصَّ القاعدةِ أمامَ الموظفِ.
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/cancel")]
        [HasPermission("hr.payroll.manage")]
        public async Task<IActionResult> Cancel(int id)
        {
            try
            {
                await _hr.CancelRunAsync(id);
                return Ok(ApiResponse<string>.Ok(null, "تم إلغاء المسير وأُعيدت حركاته إلى غير موزّعة"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// الصناديق المتاحة للصرف مع أرصدتها. العملةُ تُعرض هنا لأنها القرار:
        /// مسيرٌ دولاريٌّ يُدفع من صندوق ليرةٍ بسعرِ اللحظة، وصندوقٌ فارغٌ لا يُفيده الاسم.
        /// </summary>
        [HttpGet("cashboxes")]
        public async Task<IActionResult> CashBoxes()
        {
            // عهدةُ الزميل لا تظهر في قائمة صرف الرواتب: القائمة ترشَّح كرؤية الصندوق.
            var visible = await _branches.VisibleCashBoxIdsAsync(await _branches.CurrentAsync());
            var q = _context.CashBoxes.AsNoTracking().Where(c => c.IsActive);
            if (visible != null)
            {
                var ids = visible;
                q = q.Where(c => ids.Contains(c.Id));
            }
            var boxes = await q
                .OrderBy(c => c.Name)
                .Select(c => new { c.Id, c.Code, c.Name, c.Balance, c.Currency, c.BranchId })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(boxes.Select(b => new
            {
                b.Id, b.Code, b.Name, b.Balance,
                // صندوقٌ بلا عملةٍ محفوظة صندوقٌ ليرِيّ، ولا يُترك العُرضة للتفسير.
                Currency = InvoiceCurrency.Normalize(b.Currency),
                CurrencyLabel = InvoiceCurrency.Label(b.Currency),
                b.BranchId
            }).ToList()));
        }

        // ===================== الإضافات والخصومات =====================

        [HttpGet("adjustments")]
        public async Task<IActionResult> GetAdjustments([FromQuery] int? employeeId, [FromQuery] string type,
            [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int? payrollRunId,
            [FromQuery] bool unassigned = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 500) pageSize = 50;

            var q = _context.SalaryAdjustments.Include(a => a.Employee).AsNoTracking().AsQueryable();

            if (employeeId.HasValue) q = q.Where(a => a.EmployeeId == employeeId.Value);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(a => a.Type == type);
            if (payrollRunId.HasValue) q = q.Where(a => a.PayrollRunId == payrollRunId.Value);
            if (unassigned) q = q.Where(a => a.PayrollRunId == null);
            if (from.HasValue) q = q.Where(a => a.Date >= BusinessDates.Local(from.Value).Date);
            if (to.HasValue) q = q.Where(a => a.Date < BusinessDates.Local(to.Value).Date.AddDays(1));

            var total = await q.CountAsync();

            // المجاميع على كامل الفلتر، لا على الصفحة المعروضة فقط
            var additions = await q.Where(a => a.Type == "Addition").SumAsync(a => (decimal?)a.Amount) ?? 0m;
            var deductions = await q.Where(a => a.Type == "Deduction").SumAsync(a => (decimal?)a.Amount) ?? 0m;

            var items = await q.OrderByDescending(a => a.Date).ThenByDescending(a => a.Id)
                .Skip(Paging.Offset(page, pageSize)).Take(pageSize)
                .Select(a => new
                {
                    a.Id,
                    a.EmployeeId,
                    EmployeeName = a.Employee.FullName,
                    a.Type,
                    a.Category,
                    a.Amount,
                    a.Reason,
                    a.Date,
                    a.PayrollRunId,
                    a.CreatedAt
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                items,
                total,
                page,
                pageSize,
                sums = new { additions, deductions }
            }));
        }

        [HttpPost("adjustments")]
        [HasPermission("hr.payroll.manage")]
        public async Task<IActionResult> CreateAdjustment([FromBody] CreateAdjustmentDto dto)
        {
            var error = await ValidateAdjustmentAsync(dto?.EmployeeId, dto?.Type, dto?.Category,
                dto == null ? 0m : dto.Amount, dto?.Reason);
            if (error != null) return error;

            var run = await DraftRunForMonthAsync(dto.Date == default ? DateTime.Today : dto.Date);

            var adjustment = new SalaryAdjustment
            {
                EmployeeId = dto.EmployeeId,
                PayrollRunId = run?.Id,
                Type = dto.Type.Trim(),
                Category = string.IsNullOrWhiteSpace(dto.Category) ? "Other" : dto.Category.Trim(),
                Amount = dto.Amount,
                Reason = dto.Reason.Trim(),
                Date = (dto.Date == default ? DateTime.Today : dto.Date).Date,
                CreatedBy = UserId,
                CreatedAt = DateTime.Now
            };

            _context.SalaryAdjustments.Add(adjustment);
            await _context.SaveChangesAsync();

            if (run != null) await _hr.RecalcRunAsync(run.Id);

            await _audit.Log("Create", "SalaryAdjustment", adjustment.Id,
                $"{TypeLabel(adjustment.Type)} {adjustment.Category} | {adjustment.Amount:0.##}");
            return Ok(ApiResponse<object>.Ok(new { adjustment.Id, adjustment.PayrollRunId },
                run == null ? "تمت الإضافة — تدخل في مسير الشهر عند توليده" : "تمت الإضافة وتحديث مسير المسودة"));
        }

        [HttpPut("adjustments/{id}")]
        [HasPermission("hr.payroll.manage")]
        public async Task<IActionResult> UpdateAdjustment(int id, [FromBody] CreateAdjustmentDto dto)
        {
            var adjustment = await _context.SalaryAdjustments.FirstOrDefaultAsync(a => a.Id == id);
            if (adjustment == null)
                return NotFound(ApiResponse<string>.Fail("الحركة غير موجودة"));

            if (adjustment.PayrollRunId.HasValue)
            {
                var status = await _context.PayrollRuns.Where(r => r.Id == adjustment.PayrollRunId.Value)
                    .Select(r => r.Status).FirstOrDefaultAsync();
                if (status == "Paid")
                    return BadRequest(ApiResponse<string>.Fail("حركة ضمن مسير مدفوع — لا يمكن تعديلها"));
            }

            var error = await ValidateAdjustmentAsync(dto?.EmployeeId, dto?.Type, dto?.Category,
                dto == null ? 0m : dto.Amount, dto?.Reason);
            if (error != null) return error;

            adjustment.EmployeeId = dto.EmployeeId;
            adjustment.Type = dto.Type.Trim();
            adjustment.Category = string.IsNullOrWhiteSpace(dto.Category) ? "Other" : dto.Category.Trim();
            adjustment.Amount = dto.Amount;
            adjustment.Reason = dto.Reason.Trim();
            if (dto.Date != default) adjustment.Date = dto.Date.Date;

            await _context.SaveChangesAsync();
            await RecalcAffectedAsync(adjustment.PayrollRunId);

            await _audit.Log("Update", "SalaryAdjustment", id, adjustment.Reason);
            return Ok(ApiResponse<string>.Ok(null, "تم تحديث الحركة"));
        }

        [HttpDelete("adjustments/{id}")]
        [HasPermission("hr.payroll.manage")]
        public async Task<IActionResult> DeleteAdjustment(int id)
        {
            var adjustment = await _context.SalaryAdjustments.FirstOrDefaultAsync(a => a.Id == id);
            if (adjustment == null)
                return NotFound(ApiResponse<string>.Fail("الحركة غير موجودة"));

            if (adjustment.PayrollRunId.HasValue)
            {
                var status = await _context.PayrollRuns.Where(r => r.Id == adjustment.PayrollRunId.Value)
                    .Select(r => r.Status).FirstOrDefaultAsync();
                if (status == "Paid")
                    return BadRequest(ApiResponse<string>.Fail("حركة ضمن مسير مدفوع — لا يمكن حذفها"));
            }

            var runId = adjustment.PayrollRunId;
            _context.SalaryAdjustments.Remove(adjustment);
            await _context.SaveChangesAsync();

            await RecalcAffectedAsync(runId);

            await _audit.Log("Delete", "SalaryAdjustment", id, adjustment.Reason);
            return Ok(ApiResponse<string>.Ok(null, "تم حذف الحركة"));
        }

        // ===================== أدوات =====================

        private async Task<IActionResult> ValidateAdjustmentAsync(int? employeeId, string type,
            string category, decimal amount, string reason)
        {
            if (employeeId == null || employeeId <= 0)
                return BadRequest(ApiResponse<string>.Fail("اختر الموظف"));
            if (!await _context.Employees.AnyAsync(e => e.Id == employeeId.Value))
                return BadRequest(ApiResponse<string>.Fail("الموظف غير موجود"));
            if (string.IsNullOrWhiteSpace(type) || !AdjustmentTypes.Contains(type.Trim()))
                return BadRequest(ApiResponse<string>.Fail("النوع يجب أن يكون Addition أو Deduction"));
            if (!string.IsNullOrWhiteSpace(category) && !AdjustmentCategories.Contains(category.Trim()))
                return BadRequest(ApiResponse<string>.Fail("تصنيف غير معروف: " + category));
            if (amount <= 0)
                return BadRequest(ApiResponse<string>.Fail("المبلغ يجب أن يكون أكبر من صفر"));
            if (string.IsNullOrWhiteSpace(reason))
                return BadRequest(ApiResponse<string>.Fail("السبب مطلوب — الخصم والإضافي بلا سبب مرفوضان"));

            return null;
        }

        private async Task<PayrollRun> DraftRunForMonthAsync(DateTime date)
        {
            var year = date.Year;
            var month = date.Month;
            return await _context.PayrollRuns
                .FirstOrDefaultAsync(r => r.Year == year && r.Month == month && r.Status == "Draft");
        }

        private async Task RecalcAffectedAsync(int? runId)
        {
            // المسير المدفوع مرفوض قبل الوصول هنا، فلا يبقى سوى مسودة أو معتمد غير مدفوع
            if (runId.HasValue)
                await _hr.RecalcRunAsync(runId.Value);
        }

        private static string TypeLabel(string type) => type == "Deduction" ? "خصم" : "إضافة";
    }
}
