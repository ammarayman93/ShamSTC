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

        public PermissionsController(PermissionService permissions, BranchScopeService branches)
        {
            _permissions = permissions;
            _branches = branches;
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
