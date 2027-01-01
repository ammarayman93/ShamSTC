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

        // والرفضُ يسمّي بابَهُ: من طُرِدَ وهو يُحرِّرُ المراكزَ لا يقرؤُ في الجوابِ «كلمةُ
        // مرورٍ» لم يرسلْها، فيبحثُ في غيرِ ما طُرِدَ عليهِ.
        private ObjectResult NotAxisOwner() => StatusCode(
            StatusCodes.Status403Forbidden,
            ApiResponse<string>.Fail("إسناد المراكز وتوسيع نطاقها متاح لمدير النظام فقط"));

        // بطاقةُ الموظف خريطةُ وصولٍ كاملة: اسمٌ وهاتفٌ ودورٌ ومراكزٌ مُسندة إليه.
        // والحارسُ يقرأ المركزَ المخزَّنَ للبطاقةِ لا ما يقوله الطلب، فـ GET و DELETE
        // لا يحملان فرعاً أصلَين — وكتابةٌ على معرّفٍ جارٍ تُعطّل حسابَ موظفٍ في
        // مركزٍ آخر أو تُبدّل بياناته بصمت.
        private async Task GuardStaffCard(User user, string what = "بطاقة الموظف")
        {
            if (user == null) return;
            _branches.EnsureVisible(await _branches.CurrentAsync(), user.BranchId, what);
        }

        // محورُ المراكزِ امتيازٌ مستقلٌّ لا حقلُ تعريفٍ في البطاقة: بطاقةٌ نُقلتْ إلى مركزٍ
        // صارتْ ترى دفاترَ ذلكَ المركز، ونطاقُ «All» يرفعُ الحصرَ عن كلِّ ما في المنصة،
        // وتفويضٌ واحدٌ زائدٌ يفتحُ باباً أُغلقَ بيدِ المديرِ — وموظفُ «users.manage» الذي
        // يملكُ البابَ كلَّهُ يصنعُ من نفسِهِ مالكاً بلا دورِ Admin.
        //
        // والقياسُ على الفارقِ لا على الوجودِ: شاشةُ الموظفينَ تُرسِلُ branchId وbranchScope
        // وbranchIds مع كلِّ تحريرٍ («Users.tsx»)، فرفضُ الحاملِ كان يقفلُ الاسمَ والهاتفَ
        // والبَريدَ كلّها. الصدىُ كما هو مخزَّنٌ يمرُّ، وما يتحرَّك رداً 403 كما يُرَدُّ الدورُ.
        private async Task<bool> MovesBranchAxis(User target, UpdateUserDto dto)
        {
            // لا يُسألُ عن شيءٍ حين لا يحملُ الطلبُ المحورَ كلَّهُ (عقدُ الاختباراتِ القائمةِ:
            // اسمٌ ودورٌ وحالةٌ فقط).
            if (!dto.BranchId.HasValue && string.IsNullOrWhiteSpace(dto.BranchScope)
                && dto.BranchIds == null)
                return false;

            // الفرعُ الأمُّ كما تكتبُهُ الخدمةُ حرفيّاً: غائبٌ = لا تبديلَ، و0/سالِبٌ = بلا
            // فرعٍ، وإلا الرقمُ نفسُهُ — فالرسائلُ تُقالُ على ما سيُخبَرُ لا على ما كُتبَ.
            if (dto.BranchId.HasValue)
            {
                var home = dto.BranchId.Value <= 0 ? (int?)null : dto.BranchId.Value;
                if (home != target.BranchId) return true;
            }

            if (!string.IsNullOrWhiteSpace(dto.BranchScope)
                && !string.Equals(UserService.NormalizeScope(dto.BranchScope),
                    UserService.NormalizeScope(target.BranchScope), StringComparison.Ordinal))
                return true;

            if (dto.BranchIds == null) return false;

            // القائمةُ تُستبدلُ لا تُضافُ إليهِ، فلا بدَّ من مقارنةِ المجموعةِ كلِّها بما
            // هو مخزَّنٌ: صفٌّ زائدٌ أو ناقصٌ كلاهما تحريكٌ للمحورِ ولو بقيَ الآخرانِ ثابتَينِ.
            var stored = await _service.BranchAccessIdsAsync(target.Id);
            var wanted = new HashSet<int>();
            foreach (var b in dto.BranchIds)
            {
                // ما ليسَ رقماً موجباً لا يُكتبُ أصلاً في التفويضِ، فلا يُعَدُّ تحريكاً.
                if (b <= 0 || !wanted.Add(b)) continue;
                if (!stored.Contains(b)) return true;
            }
            return wanted.Count != stored.Count;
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

                // الحرسُ بعدَ الدورِ مباشرةً وقبلَ الخدمةِ: الرفضُ قرارٌ لا نصفُ تنفيذٍ،
                // فالبطاقةُ لا تُلمَسُ ولا تسقطُ نسخةُ نطاقِها المحفوظةُ لأنَّ الكتابةَ لم تقعْ.
                if (await MovesBranchAxis(target, dto)) return NotAxisOwner();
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