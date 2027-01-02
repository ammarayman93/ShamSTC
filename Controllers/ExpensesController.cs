using System;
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
    [ApiController]
    [Route("api/expenses")]
    [Authorize(Policy = "Staff")]
    public class ExpensesController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly ExpenseService _expenses;
        private readonly BranchScopeService _branches;

        public ExpensesController(AppDbContext context, ExpenseService expenses, BranchScopeService branches)
        {
            _context = context;
            _expenses = expenses;
            _branches = branches;
        }

        private int? UserId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        // قائمةُ المصروفاتِ قراءةٌ ماليةٌ لا شاشةُ خدمةٍ: كودُ الكتالوجِ expenses.view هو
        // ما يمنحُها، ومن لا يملكُها لا يعدُّ الأسطرَ بالمعرّفِ بعدَ أن منعَتهُ القائمةُ.
        [HttpGet]
        [HasPermission("expenses.view")]
        public async Task<IActionResult> GetAll([FromQuery] int page = 1, [FromQuery] int pageSize = 20,
            [FromQuery] int? branchId = null)
        {
            // لا خدمةَ وسطى هنا فالحارسُ عندَ البابِ: «page=0» كانت OFFSET=(-pageSize) أي
            // سؤالٌ آخرُ غيرُ مفهومٍ لا صفحةٌ أولى، و«pageSize=-5» LIMIT سالبةٌ ف٥٠٠.
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 20);

            // العدّ بعد التصفية: «42 سنداً» لموظّفٍ يرى أربعة منها يموّل زرّ «تصدير
            // الكل» بأرقامٍ لا يملكها.
            var scope = await _branches.ResolveAsync(User);
            var denied = _branches.Deny(scope, branchId, "هذا الفرع");
            if (denied != null) return denied;

            var rows = _branches.Filter(_context.Expenses.AsNoTracking(), scope, e => e.BranchId);
            if (branchId.HasValue) rows = rows.Where(e => e.BranchId == branchId);

            var total = await rows.CountAsync();
            var data = await rows
                .Include(e => e.CashBox)
                .Include(e => e.Account)
                .OrderByDescending(e => e.Date)
                .ThenByDescending(e => e.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .Select(e => new
                {
                    e.Id,
                    e.Amount,
                    // بلا عملةٍ وصندوقٍ يظهر «50» في قائمةٍ واحدة منها ما هو خمسون
                    // دولاراً وما هو خمسون ليرة، فيُقرأ الجدول كأنّه عملةٌ واحدة.
                    e.Currency,
                    e.ExchangeRate,
                    e.BaseAmount,
                    e.Reason,
                    e.Category,
                    e.Date,
                    e.ReferenceNumber,
                    e.Notes,
                    // من أدخل السند؟ المحاسب يسأل هذا حين لا يتوازن الصندوق
                    e.CreatedBy,
                    e.CashBoxId,
                    CashBoxName = e.CashBox != null ? e.CashBox.Name : null,
                    e.AccountId,
                    AccountName = e.Account != null ? e.Account.Name : null,
                    e.BranchId
                })
                .ToListAsync();

            // اسمُ المنفّذ يُقرأ من جدول المستخدمين دفعةً واحدة بدل ربطٍ لكل صف.
            var creatorIds = data.Where(e => e.CreatedBy != null).Select(e => e.CreatedBy.Value).Distinct().ToList();
            var creators = creatorIds.Count == 0
                ? new System.Collections.Generic.Dictionary<int, string>()
                : (await _context.Users.AsNoTracking().Where(u => creatorIds.Contains(u.Id))
                        .Select(u => new { u.Id, u.FullName, u.Username }).ToListAsync())
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName);
            var named = data.Select(e => new
            {
                e.Id, e.Amount, e.Currency, e.ExchangeRate, e.BaseAmount, e.Reason, e.Category,
                e.Date, e.ReferenceNumber, e.Notes, e.CreatedBy,
                CreatedByName = e.CreatedBy != null ? creators.GetValueOrDefault(e.CreatedBy.Value) : null,
                e.CashBoxId, e.CashBoxName, e.AccountId, e.AccountName, e.BranchId
            }).ToList();

            return Ok(ApiResponse<object>.Ok(new { data = named, total, page, pageSize }));
        }

        [HttpPost]
        // مسارَانِ إلى فعلٍ ماليٍّ واحدٍ: هذا البابُ و«/api/financial/expense» يناديانِ
        // «ExpenseService.Create» نفسَهُ، فالعمليةُ واحدةٌ ورمزُها واحدٌ — من سُحِبَ منهُ
        // «expenses.create» في شاشةِ الأدوارِ انغلقَ عليهِ الطريقانِ معًا، ولا يبقى بابٌ
        // مفتوحًا لأنَّ الشاشةَ تقرَعُ سواهُ (الحارسُ في «ExpenseWriteDoorDbTests»).
        [HasPermission("expenses.create")]
        // اليدُ الثالثةُ التي سمتها القائمةُ النصيَّةُ «Admin,Accountant,Employee» لم تكنْ
        // شاشةً بل مسارًا خلفيًّا، فبقيَ لهُ اسمٌ مستقلٌّ يُسحَبُ وحدَهُ: سِمةٌ ثانيةٌ فوقَ
        // البابِ تعني «العمليَّةُ وهذا المسارُ معًا»، فسحبُها يُضيِّقُ ولا يُوسِّعُ.
        [HasPermission("expenses.voucher.create")]
        public async Task<IActionResult> Add([FromBody] CreateExpenseDto dto)
        {
            try
            {
                var expense = await _expenses.Create(dto, UserId,
                    await HttpContext.MayOverrideCustodyAsync(UserId));
                return Ok(ApiResponse<object>.Ok(expense, "تم تسجيل المصروف وخصمه من الصندوق"));
            }
            // رفض النطاق 403 لا خطأ إدخال: إعادة رفعه تصل بالرسالة العربية وبالكود
            // الصحيح، ولفّها في 400 توحي للموظّف أن يقلّل المبلغ لا أن يطلب تفويضاً.
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                // وعهدَةُ الزميلِ 403 كذلكَ وسعرٌ لا سجلَّ لهُ 409: لا يُعادُ إرسالُ
                // سندٍ ظنَّاً أنَّ المبلغَ هو المخطئُ.
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("{id}")]
        // التسجيلُ كانَ بيدِ النافذةِ مع المحاسبِ، أمَّا تصحيحُ السطرِ وحذفُهُ فسندٌ في
        // الدفترِ: «expenses.manage» يسمّي يديِ البابِ كما كانَ النصُّ يسمّيهما.
        [HasPermission("expenses.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateExpenseDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("البيانات المرسلة فارغة"));

            try
            {
                var expense = await _expenses.Update(id, dto.Amount, dto.Reason, dto.Category);
                if (expense == null)
                    return NotFound(ApiResponse<string>.Fail("المصروف المطلوب غير موجود"));

                return Ok(ApiResponse<object>.Ok(expense,
                    "تم تعديل السند — ما خُصم من الصندوق لا يتغيّر، ولتصحيح المبلغ احذف السند وأعد إدخاله"));
            }
            // رفض النطاق 403 لا خطأ إدخال: إعادة رفعه تصل بالرسالة العربية وبالكود
            // الصحيح، ولفّها في 400 توحي للموظّف أن يقلّل المبلغ لا أن يطلب تفويضاً.
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("{id}")]
        [HasPermission("expenses.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            if (!await _expenses.Delete(id))
                return NotFound(ApiResponse<string>.Fail("غير موجود"));

            return Ok(ApiResponse<string>.Ok("تم الحذف", "تم حذف السند — حركة الصندوق لا تُعكس تلقائياً"));
        }
    }
}
