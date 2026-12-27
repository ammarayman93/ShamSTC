using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ISPSystem.Services;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;

namespace ISPSystem.backend.Controllers
{
    [ApiController]
    [Route("api/users")]
    [Authorize(Policy = "Staff")]
    // الصلاحيات التفصيلية عبر HasPermission — Admin يتجاوزها دائماً
    public class UsersController : ControllerBase
    {
        private readonly UserService _service;
        private readonly BranchScopeService _branches;


        public UsersController(UserService service, BranchScopeService branches)
        {
            _service = service;
            _branches = branches;
        }

        // مستخدم يملك users.manage وحده كان يستطيع عبر هذا الملف أن يضبط كلمة مرور
        // أي حساب أو يغيّر دوره أو صلاحياته — أي الاستيلاء على حساب المدير نفسه.
        // لذلك كل ما يمس الامتيازات بقي حكراً على Admin، وتبقّى لـ users.manage
        // تحرير الاسم والهاتف والبريد والحالة لغير حسابات المديرين.
        private bool IsAdmin => PermissionService.IsAdminRole(User.FindFirstValue(ClaimTypes.Role));

        private ObjectResult NotAdmin() => StatusCode(
            StatusCodes.Status403Forbidden,
            ApiResponse<string>.Fail("تغيير الأدوار أو كلمات المرور أو الصلاحيات متاح لمدير النظام فقط"));

        // بطاقةُ الموظف خريطةُ وصولٍ كاملة: اسمٌ وهاتفٌ ودورٌ ومراكزٌ مُسندة إليه.
        // والحارسُ يقرأ المركزَ المخزَّنَ للبطاقةِ لا ما يقوله الطلب، فـ GET و DELETE
        // لا يحملان فرعاً أصلَين — وكتابةٌ على معرّفٍ جارٍ تُعطّل حسابَ موظفٍ في
        // مركزٍ آخر أو تُبدّل بياناته بصمت.
        private async Task GuardStaffCard(User user, string what = "بطاقة الموظف")
        {
            if (user == null) return;
            _branches.EnsureVisible(await _branches.CurrentAsync(), user.BranchId, what);
        }

        // 👥 عرض كل المستخدمين والموظفين في النظام مع دعم الفلترة (Async)
        [HttpGet]
        [HasPermission("users.view", "users.manage")]
        public async Task<IActionResult> GetAll([FromQuery] UserQuery query)
        {
            try
            {
                // تأمين قيم افتراضية لضمان عدم حدوث خطأ تقسيم
                if (query.Page <= 0) query.Page = 1;
                if (query.PageSize <= 0) query.PageSize = 10;
                if (query.PageSize > 200) query.PageSize = 200;

                // استدعاء الدالة بعد تحويلها لـ Async بنجاح
                var result = await _service.GetAll(query);
                return Ok(ApiResponse<object>.Ok(result));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // 🆔 عرض بيانات موظف محدد بواسطة المعرف الخاص به
        // حارسُ الكتالوجِ هو عينُ حارسِ القائمةِ: من لا يرى قائمةَ الموظفين لا يقرأُ
        // بطاقةَ واحدٍ منهم بالمعرّف، وحصرُ المركزِ وحدهُ لا يغني عنها.
        [HttpGet("{id}")]
        [HasPermission("users.view", "users.manage")]
        public async Task<IActionResult> GetById(int id)
        {
            var user = await _service.GetById(id);
            if (user == null)
                return NotFound(ApiResponse<string>.Fail("المستخدم المطلوب غير موجود في النظام"));

            await GuardStaffCard(user);

            return Ok(ApiResponse<User>.Ok(user));
        }

        // ➕ إضافة مستخدم أو موظف جديد إلى النظام (الدعم الفني، المبيعات، المحاسبة)
        [HttpPost]
        [HasPermission("users.manage")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Create([FromBody] CreateUserDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("البيانات المرسلة لإنشاء المستخدم غير صالحة"));

            try
            {
                var user = await _service.Create(dto);
                return Ok(ApiResponse<User>.Ok(user));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // 🔄 تعديل بيانات موظف قائم (تحديث الصلاحيات، الاسم، أو حالة الحساب)
        [HttpPut("{id}")]
        [HasPermission("users.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateUserDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات التحديث المرسلة فارغة"));

            // البطاقةُ تُقرأ من المخزنِ أولاً: الحارسُ لا يسألُ الدورَ ولا الطلب.
            var target = await _service.GetById(id);
            if (target == null)
                return NotFound(ApiResponse<string>.Fail("المستخدم المطلوب غير موجود لتعديله"));
            await GuardStaffCard(target);

            if (!IsAdmin)
            {
                // المقارنةُ بالحقلِ المخزَّنِ لا بوصولِ الطلبِ، وبالرسمِ المعتمدِ لا بالنصِّ
                // الوصلِ: واجهةُ الموظفينَ تُرسِلُ الدورَ مع كلِّ تحريرٍ، فرفضُ أيِّ إرسالٍ
                // يحملُ Role كانَ يمنعُ تغييرَ الاسمِ وحدَهُ — و« admin » و«Admin» دورٌ
                // واحدٌ، والمجهولُ لا يُطابِقُ المخزَّنَ فيبقى الرفضُ 403 لا 400.
                var changesRole = !string.IsNullOrWhiteSpace(dto.Role)
                    && !string.Equals(StaffRoles.Normalize(dto.Role), StaffRoles.Normalize(target.Role),
                        StringComparison.Ordinal);

                var touchesPrivilege = changesRole
                    || !string.IsNullOrWhiteSpace(dto.Password)
                    || dto.Permissions != null;

                if (touchesPrivilege) return NotAdmin();
                if (PermissionService.IsAdminRole(target.Role)) return NotAdmin();
            }

            User updated;
            try
            {
                updated = await _service.Update(id, dto);
            }
            catch (Exception ex)
            {
                // رفضٌ موسومٌ من الخدمةِ قرارٌ يُقالُ لصاحبِهِ برمزِهِ (400 للدورِ
                // غيرِ المعتمدِ)، وغيرُ الموسومِ عطلٌ لا يُعرَضُ نصُّهُ: يبقى لمسارِ
                // الاستثناءاتِ القائمِ فيعودُ 500 بسجلٍّ، لا 400 يُخفي خللاً.
                var status = Rejection.StatusOf(ex);
                if (status == null) throw;
                return StatusCode(status.Value, ApiResponse<string>.Fail(ex.Message));
            }

            if (updated == null)
                return NotFound(ApiResponse<string>.Fail("المستخدم المطلوب غير موجود لتعديله"));

            return Ok(ApiResponse<User>.Ok(updated));
        }

        // ❌ حذف حساب موظف من النظام
        [HttpDelete("{id}")]
        [HasPermission("users.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            var target = await _service.GetById(id);
            if (target == null)
                return NotFound(ApiResponse<string>.Fail("المستخدم المطلوب غير موجود لحذفه"));
            await GuardStaffCard(target, "حساب الموظف");

            if (!IsAdmin && PermissionService.IsAdminRole(target.Role)) return NotAdmin();

            var result = await _service.Delete(id);
            if (!result)
                return NotFound(ApiResponse<string>.Fail("المستخدم المطلوب غير موجود لحذفه"));

            return Ok(ApiResponse<string>.Ok("تم حذف حساب الموظف وتجريده من صلاحيات النظام بنجاح"));
        }
    }
}