using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/accounts")]
    [Authorize(Policy = "Staff")]
    // دفترُ الحساباتِ كلُّه أرقامٌ شركةٌ لا مركزية: بصلاحيته (accounts.view) يقرأُ شجرةً
    // فيها أرصدةُ الصناديقِ والبنوكِ والذممُ، و«Staff» وحدها كانت تفتحُ ذلك لنافذةِ البيع.
    // الكتابةُ كما هي مقيدةٌ بالأدوارِ أدناه، فلا صفحةَ شجرةِ الحساباتِ تأثّرت.
    [HasPermission("accounts.view")]
    public class AccountsController : ControllerBase
    {
        private readonly AccountService _service;

        public AccountsController(AccountService service)
        {
            _service = service;
        }

        private string UserName => User.Identity?.Name ?? "unknown";

        /// <summary>شجرة الحسابات الكاملة</summary>
        [HttpGet("tree")]
        public async Task<IActionResult> GetTree()
        {
            var tree = await _service.GetTree();
            return Ok(ApiResponse<object>.Ok(tree));
        }

        /// <summary>قائمة مسطحة</summary>
        [HttpGet]
        public async Task<IActionResult> GetAll()
        {
            var list = await _service.GetAllFlat();
            // الكيان فيه Parent + Children، وكل الحسابات متتبَّعة معاً → System.Text.Json يقع
            // في دور ويخرج 500، فتسقط صفحة شجرة الحسابات كلها مع أن /tree سليمة.
            return Ok(ApiResponse<object>.Ok(list.Select(a => new
            {
                a.Id, a.Code, a.Name, a.Type, a.ParentId, a.IsPostable, a.IsActive,
                a.OpeningBalance, a.CurrentBalance, a.Level, a.SortOrder
            })));
        }

        /// <summary>حسابات قابلة للتقييد (للقوائم المنسدلة)</summary>
        [HttpGet("postable")]
        public async Task<IActionResult> GetPostable([FromQuery] string type = null)
        {
            var list = await _service.GetPostable(type);
            return Ok(ApiResponse<object>.Ok(list.Select(a => new
            {
                a.Id, a.Code, a.Name, a.Type, a.ParentId, a.IsPostable, a.IsActive,
                a.OpeningBalance, a.CurrentBalance, a.Level, a.SortOrder
            })));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(int id)
        {
            var account = await _service.GetById(id);
            if (account == null)
                return NotFound(ApiResponse<string>.Fail("الحساب غير موجود"));
            return Ok(ApiResponse<object>.Ok(account));
        }

        // كانتْ قائمةُ الإنشاءِ والتعديلِ النصّيّةَ «Admin,Accountant»: المحاسبُ هو
        // حاملُ «accounts.manage» وحدهُ، فالرمزُ يُبقي اليدَيْنِ ولا يفتحُ ثالثةً.
        [HttpPost]
        [HasPermission("accounts.manage")]
        public async Task<IActionResult> Create([FromBody] CreateAccountDto dto)
        {
            try
            {
                var account = await _service.Create(dto, UserName);
                return Ok(ApiResponse<object>.Ok(account, "تم إنشاء الحساب"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("{id}")]
        [HasPermission("accounts.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateAccountDto dto)
        {
            try
            {
                var account = await _service.Update(id, dto, UserName);
                if (account == null)
                    return NotFound(ApiResponse<string>.Fail("الحساب غير موجود"));
                return Ok(ApiResponse<object>.Ok(account, "تم التحديث"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("{id}")]
        // التعديلُ على الشجرةِ للمحاسبِ، وقلعُ عقدةٍ منها كانَ «Admin» وحدَهُ لأنَّ تحتهَ
        // قيودًا جرتْ: اسمٌ لا قالبَ لهُ يُبقي القرارَ كما كانَ بلا توسيعٍ ولا تضييقٍ.
        [HasPermission("accounts.delete")]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                var ok = await _service.Delete(id);
                if (!ok)
                    return NotFound(ApiResponse<string>.Fail("الحساب غير موجود"));
                return Ok(ApiResponse<string>.Ok("تم الحذف"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
