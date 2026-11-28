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
    /// الهيكل التنظيمي. الفرق عن «الفروع»: الفرع مكانٌ جغرافي، والقسم وظيفةٌ تعمل
    /// داخله أو خارجها. الشجرة هنا تُخرج «شبكة» و«الشبكة» قسماً واحداً، بخلاف
    /// العمود النصي في جدول الموظفين الذي يبقى للشريط السريع والأرقام القديمة.
    /// </summary>
    [ApiController]
    [Route("api/hr/departments")]
    [Authorize(Policy = "Staff")]
    [HasPermission("hr.departments.view")]
    public class HrDepartmentsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly AuditService _audit;

        public HrDepartmentsController(AppDbContext context, AuditService audit)
        {
            _context = context;
            _audit = audit;
        }

        [HttpGet]
        public async Task<IActionResult> GetDepartments([FromQuery] string search, [FromQuery] bool activeOnly = false)
        {
            var all = await _context.Departments.AsNoTracking()
                .Include(d => d.Branch)
                .OrderBy(d => d.ParentId ?? 0).ThenBy(d => d.Name)
                .ToListAsync();

            var rows = all;
            if (activeOnly) rows = rows.Where(d => d.IsActive).ToList();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                rows = rows.Where(d =>
                    (d.Name ?? "").Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    (d.Code ?? "").Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    (d.ManagerName ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var ids = all.Select(d => d.Id).ToList();
            var employeeCounts = new Dictionary<int, int>();
            if (ids.Count > 0)
            {
                var counts = await _context.Employees.AsNoTracking()
                    .Where(e => e.DepartmentId != null && ids.Contains(e.DepartmentId.Value))
                    .GroupBy(e => e.DepartmentId)
                    .Select(g => new { deptId = g.Key, n = g.Count() })
                    .ToListAsync();

                foreach (var x in counts) employeeCounts[x.deptId ?? 0] = x.n;
            }

            var shaped = rows.Select(d => new
            {
                d.Id,
                d.Code,
                d.Name,
                d.ParentId,
                parentName = d.ParentId.HasValue ? all.FirstOrDefault(p => p.Id == d.ParentId)?.Name : null,
                d.BranchId,
                branchName = d.Branch?.Name,
                d.ManagerName,
                d.Description,
                d.IsActive,
                d.CreatedAt,
                d.UpdatedAt,
                employeeCount = employeeCounts.TryGetValue(d.Id, out var n) ? n : 0,
                childCount = all.Count(c => c.ParentId == d.Id)
            }).ToList();

            return Ok(ApiResponse<object>.Ok(shaped));
        }

        /// <summary>منتقى خفيف لنموذج الموظف ومنتقى القسم الأعلى.</summary>
        [HttpGet("options")]
        public async Task<IActionResult> GetOptions()
        {
            var rows = await _context.Departments.AsNoTracking()
                .Where(d => d.IsActive)
                .OrderBy(d => d.Name)
                .Select(d => new { d.Id, d.Code, d.Name, d.ParentId, d.BranchId })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(rows));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetDepartment(int id)
        {
            var d = await _context.Departments.AsNoTracking().Include(x => x.Branch)
                .FirstOrDefaultAsync(x => x.Id == id);
            if (d == null) return NotFound(ApiResponse<string>.Fail("القسم غير موجود"));

            var employees = await _context.Employees.AsNoTracking()
                .Where(e => e.DepartmentId == id)
                .OrderBy(e => e.FullName)
                .Select(e => new
                {
                    e.Id,
                    e.FullName,
                    e.JobTitle,
                    e.Status,
                    e.ManagerId,
                    managerName = e.Manager != null ? e.Manager.FullName : null
                })
                .ToListAsync();

            var children = await _context.Departments.AsNoTracking()
                .Where(x => x.ParentId == id).OrderBy(x => x.Name)
                .Select(x => new { x.Id, x.Code, x.Name, x.IsActive }).ToListAsync();

            var parentName = d.ParentId.HasValue
                ? await _context.Departments.Where(p => p.Id == d.ParentId).Select(p => p.Name).FirstOrDefaultAsync()
                : null;

            return Ok(ApiResponse<object>.Ok(new
            {
                d.Id,
                d.Code,
                d.Name,
                d.ParentId,
                parentName,
                d.BranchId,
                branchName = d.Branch?.Name,
                d.ManagerName,
                d.Description,
                d.IsActive,
                d.CreatedAt,
                d.UpdatedAt,
                employees,
                children
            }));
        }

        [HttpPost]
        [HasPermission("hr.departments.manage")]
        public async Task<IActionResult> Create([FromBody] SaveDepartmentDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto?.Name))
                return BadRequest(ApiResponse<string>.Fail("اسم القسم مطلوب"));

            var code = Clean(dto.Code);
            // الرمز اختياري: قفله على null كانت تسأل «هل قسم بلا رمز؟» فتوافق على أول
            // قسمين بلا رمز وتُعلن أن الرمز الفارغ «مستخدم في قسم آخر».
            if (code != null && await _context.Departments.AnyAsync(d => d.Code == code))
                return BadRequest(ApiResponse<string>.Fail($"رمز القسم «{code}» مستخدم في قسم آخر"));

            if (dto.BranchId.HasValue && !await _context.Branches.AnyAsync(b => b.Id == dto.BranchId.Value))
                return BadRequest(ApiResponse<string>.Fail("الفرع المحدد غير موجود"));

            if (dto.ParentId.HasValue && !await _context.Departments.AnyAsync(d => d.Id == dto.ParentId.Value))
                return BadRequest(ApiResponse<string>.Fail("القسم الأعلى المحدد غير موجود"));

            var dept = new Department
            {
                Code = code,
                Name = dto.Name.Trim(),
                ParentId = dto.ParentId,
                BranchId = dto.BranchId,
                ManagerName = Clean(dto.ManagerName),
                Description = Clean(dto.Description),
                IsActive = dto.IsActive,
                CreatedAt = DateTime.Now
            };
            _context.Departments.Add(dept);
            await _context.SaveChangesAsync();

            await _audit.Log("Create", "Department", dept.Id, $"{dept.Name} ({dept.Code ?? "بلا رمز"})");
            return Ok(ApiResponse<object>.Ok(new { dept.Id }, "تم إنشاء القسم"));
        }

        [HttpPut("{id}")]
        [HasPermission("hr.departments.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] SaveDepartmentDto dto)
        {
            var dept = await _context.Departments.FirstOrDefaultAsync(d => d.Id == id);
            if (dept == null) return NotFound(ApiResponse<string>.Fail("القسم غير موجود"));
            if (string.IsNullOrWhiteSpace(dto?.Name))
                return BadRequest(ApiResponse<string>.Fail("اسم القسم مطلوب"));

            var code = Clean(dto.Code);
            if (code != null && await _context.Departments.AnyAsync(d => d.Code == code && d.Id != id))
                return BadRequest(ApiResponse<string>.Fail($"رمز القسم «{code}» مستخدم في قسم آخر"));

            if (dto.BranchId.HasValue && !await _context.Branches.AnyAsync(b => b.Id == dto.BranchId.Value))
                return BadRequest(ApiResponse<string>.Fail("الفرع المحدد غير موجود"));

            if (dto.ParentId.HasValue)
            {
                if (dto.ParentId.Value == id)
                    return BadRequest(ApiResponse<string>.Fail("القسم لا يكون قسمًا أعلى لنفسه"));
                if (!await _context.Departments.AnyAsync(d => d.Id == dto.ParentId.Value))
                    return BadRequest(ApiResponse<string>.Fail("القسم الأعلى المحدد غير موجود"));
                if (await IsDescendantOf(dto.ParentId.Value, id))
                    return BadRequest(ApiResponse<string>.Fail("لا يمكن جعل أحد أقسامه الفرعية قسمًا أعلى له"));
            }

            dept.Code = code;
            dept.Name = dto.Name.Trim();
            dept.ParentId = dto.ParentId;
            dept.BranchId = dto.BranchId;
            dept.ManagerName = Clean(dto.ManagerName);
            dept.Description = Clean(dto.Description);
            dept.IsActive = dto.IsActive;
            dept.UpdatedAt = DateTime.Now;
            await _context.SaveChangesAsync();

            await _audit.Log("Update", "Department", dept.Id, dept.Name);
            return Ok(ApiResponse<object>.Ok(new { dept.Id }, "تم حفظ القسم"));
        }

        /// <summary>
        /// حذف القسم. ممنوع وهو يحمل موظفين، وممنوع وهو أب لأقسام: إعادة التوزيع
        /// الصامتة لموظفين أو لأقسام فرعية قرارٌ تنظيمي لا نتيجةٌ جانبية لحذف صف.
        /// </summary>
        [HttpDelete("{id}")]
        [HasPermission("hr.departments.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            var dept = await _context.Departments.FirstOrDefaultAsync(d => d.Id == id);
            if (dept == null) return NotFound(ApiResponse<string>.Fail("القسم غير موجود"));

            var employees = await _context.Employees.CountAsync(e => e.DepartmentId == id);
            var children = await _context.Departments.CountAsync(d => d.ParentId == id);
            if (employees > 0 || children > 0)
            {
                var parts = new List<string>();
                if (employees > 0) parts.Add($"{employees} موظف");
                if (children > 0) parts.Add($"{children} قسم فرعي");
                return BadRequest(ApiResponse<string>.Fail($"القسم مربوط بـ {string.Join(" و", parts)} — انقلهم أولاً"));
            }

            _context.Departments.Remove(dept);
            await _context.SaveChangesAsync();

            await _audit.Log("Delete", "Department", id, dept.Name);
            return Ok(ApiResponse<string>.Ok(null, "تم حذف القسم"));
        }

        /// <summary>هل candidate من أحفاد ancestor؟ الشجرة صغيرة، فمشيها للأعلى أصرح من استعلام عودي.</summary>
        private async Task<bool> IsDescendantOf(int candidateId, int ancestorId)
        {
            var parents = (await _context.Departments.AsNoTracking()
                    .Select(d => new { d.Id, d.ParentId }).ToListAsync())
                .ToDictionary(d => d.Id, d => d.ParentId);

            var seen = new HashSet<int> { candidateId };
            var current = candidateId;
            while (parents.TryGetValue(current, out var parent) && parent.HasValue)
            {
                if (parent.Value == ancestorId) return true;
                if (!seen.Add(parent.Value)) return false;   // حلقة محفوظة سابقاً: لا حفيد هنا
                current = parent.Value;
            }
            return false;
        }

        private static string Clean(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
