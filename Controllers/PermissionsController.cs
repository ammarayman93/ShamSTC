using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/permissions")]
    [Authorize]
    public class PermissionsController : ControllerBase
    {
        private readonly PermissionService _permissions;
        private readonly BranchScopeService _branches;
        private readonly AuditService _audit;

        public PermissionsController(PermissionService permissions, BranchScopeService branches, AuditService audit)
        {
            _permissions = permissions;
            _branches = branches;
            _audit = audit;
        }

        private int? CurrentUserId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        /// <summary>قائمة كل الصلاحيات المعرّفة في النظام</summary>
        [HttpGet]
        [HasPermission("users.manage", "users.view")]
        public async Task<IActionResult> GetAll()
        {
            var list = await _permissions.GetAllPermissionsAsync();
            var grouped = list
                .GroupBy(p => p.Group)
                .Select(g => new
                {
                    group = g.Key,
                    permissions = g.Select(p => new
                    {
                        p.Id,
                        p.Code,
                        p.Name,
                        p.Description,
                        p.SortOrder
                    })
                });
            return Ok(ApiResponse<object>.Ok(grouped));
        }

        /// <summary>صلاحياتي الحالية (بعد تسجيل الدخول)</summary>
        [HttpGet("me")]
        public async Task<IActionResult> MyPermissions()
        {
            if (!CurrentUserId.HasValue)
                return Unauthorized(ApiResponse<string>.Fail("غير مصرح"));

            var role = User.FindFirstValue(ClaimTypes.Role);

            // معرّف العميل في NameIdentifier يسكن نفس الفضاء الرقمي لمعرّف الموظف،
            // فتمريره كمفتاح موظف قد يعيد صلاحيات موظف آخر إلى العميل.
            var accountType = User.FindFirstValue("Type");
            if (string.Equals(accountType, "client", StringComparison.OrdinalIgnoreCase))
            {
                return Ok(ApiResponse<object>.Ok(new
                {
                    role,
                    isAdmin = false,
                    isClient = true,
                    permissions = Array.Empty<string>()
                }));
            }

            var codes = await _permissions.GetEffectivePermissionsAsync(CurrentUserId.Value);
            return Ok(ApiResponse<object>.Ok(new
            {
                role,
                isAdmin = PermissionService.IsAdminRole(role),
                permissions = codes.OrderBy(c => c).ToList()
            }));
        }

        /// <summary>تفاصيل صلاحيات مستخدم (دور + تخصيصات + الفعلي)</summary>
        [HttpGet("user/{userId}")]
        [HasPermission("users.manage")]
        // خريطةُ وصولِ موظفٍ في مركزٍ جارٍ ليست من شأن الحارس: الدورُ وتخصيصاتُه وما
        // يملكه فعلاً ثلاثةُ قوائمَ تُقرأ من المخزن، والمعرّفُ وحده يصل إليها.
        public async Task<IActionResult> GetUserPermissions(int userId)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureVisible(scope, await _branches.StaffBranchAsync(userId), "صلاحيات الموظف");

            var detail = await _permissions.GetUserPermissionsDetailAsync(userId);
            if (detail == null)
                return NotFound(ApiResponse<string>.Fail("المستخدم غير موجود"));
            return Ok(ApiResponse<object>.Ok(detail));
        }

        /// <summary>تعيين تخصيصات صلاحيات لمستخدم</summary>
        [HttpPut("user/{userId}")]
        [HasPermission("users.manage")]
        // منح الصلاحيات هو أداة الاستحواذ نفسها: موظف بصلاحية users.manage كان يستطيع
        // أن يمنح نفسه أي كود. قراءة التخصيصات بقيت كما هي، والكتابة صارت للمدير.
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> SetUserPermissions(int userId, [FromBody] SetUserPermissionsDto dto)
        {
            try
            {
                var items = (dto?.Permissions ?? new List<UserPermissionItemDto>())
                    .Select(p => new UserPermissionItem
                    {
                        Code = p.Code,
                        IsGranted = p.IsGranted
                    });

                await _permissions.SetUserPermissionsAsync(userId, items);
                var detail = await _permissions.GetUserPermissionsDetailAsync(userId);
                return Ok(ApiResponse<object>.Ok(detail, "تم تحديث صلاحيات المستخدم"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>صلاحيات دور (قالب)</summary>
        [HttpGet("roles/{role}")]
        [HasPermission("users.manage", "users.view")]
        public async Task<IActionResult> GetRolePermissions(string role)
        {
            var codes = await _permissions.GetRolePermissionCodesAsync(role);
            return Ok(ApiResponse<object>.Ok(new { role, permissions = codes }));
        }

        /// <summary>
        /// تحريرُ قالبِ دورٍ في الكتالوجِ: الكتابةُ بيدِ الإدارةِ وحدَها، بالحاجزَينِ معاً.
        ///
        /// لماذا لا يُترَكُ لحاملِ «users.manage»؟ لأنَّ قالبَ الدورِ يسريَ على كلِّ من
        /// يحملُهُ لا على صاحبِهِ وحدَهُ: موظفٌ بالرمزِ كانَ يستطيعُ أن يكتبَ لنفسِهِ دوراً
        /// فيه «users.manage» فيصيرَ مانحاً ثم مديراً في طلبينِ — يدٌ يمنحُ الصلاحياتِ
        /// بيدٍ يحملُها، وهوَ السببُ نفسُهُ الذي حَصَرَ كتابةَ تخصيصاتِ الموظفِ بالإدارةِ
        /// في «SetUserPermissions» أعلاه. القراءةُ بقيَتْ كما هي لأنَّ لا شيءَ يتبدَّلُ فيها.
        ///
        /// السطرُ الذي لا يُترَكُ بصمتٍ: كلُّ كتابةٍ تُنسَبُ في سجلِّ الأمانِ مع قائمتِها
        /// وعددِ الأيدي التي أُسقِطَتْ قوائمُها، فمن نزَعَ صلاحيةً ثم أنكرَ يجبُ أن يوجدَ
        /// سطرٌ يقولُ متى ومَن وبكم.
        /// </summary>
        [HttpPut("roles/{role}")]
        [HasPermission("users.manage")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> SetRolePermissions(string role, [FromBody] SetRolePermissionsDto dto)
        {
            try
            {
                var dropped = await _permissions.SetRoleTemplateAsync(role, dto?.Permissions);
                var stored = await _permissions.GetRolePermissionCodesAsync(role);

                await _audit.LogSecurity("RoleTemplateWrite", "Success",
                    $"دور={role} عدد={stored.Count} أُلغيت={dropped} رموز={string.Join(",", stored.OrderBy(c => c, StringComparer.Ordinal))}",
                    entity: "RolePermissions");

                return Ok(ApiResponse<object>.Ok(new { role, permissions = stored, invalidatedUsers = dropped },
                    "سَرَى القالبُ في الطلبِ التالي"));
            }
            catch (InvalidOperationException ex)
            {
                // «LogRejection» لا «LogSecurity»: الرفضُ قد يقعُ بعدَ كتابةٍ على المتتبِّعِ،
                // وحفظُ السطرِ حينَها يُعيدُ إدراجَ ما رُفِض — سطرُ تدقيقٍ بريءٍ وصلاحياتٌ شبحية.
                await _audit.LogRejection("RoleTemplateWrite", "RolePermissions", 0,
                    $"دور={role} رفضٌ: {ex.Message}");
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }

    public class SetRolePermissionsDto
    {
        /// <summary>قائمةُ الرمزِ الكاملةِ بعدَ التحريرِ، لا الفرقَ: فارغةٌ = لا منحَ للدورِ.</summary>
        public List<string> Permissions { get; set; }
    }

    public class SetUserPermissionsDto
    {
        public List<UserPermissionItemDto> Permissions { get; set; }
    }

    public class UserPermissionItemDto
    {
        public string Code { get; set; }
        public bool IsGranted { get; set; } = true;
    }
}
