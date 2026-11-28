using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// هوية المشترك: توثيق، كشف تكرار، ودمج.
    ///
    /// مسار منفصل عن ClientsController عمداً: الدمج ينقل صفوفًا في اثني عشر جدولاً
    /// ويستلزم معاينةً صريحة قبل أي كتابة، فخلطه بتحديث بيانات العميل كان يجعل
    /// «PUT /api/clients/{id}» و«دمج» متجاورين في نفس الشاشة والصلاحيات.
    ///
    /// الدمج وتراجعه Admin فقط: clients.merge لا تُمنح لأي دور في PermissionSeed،
    /// والفحص هنا للدقة لا للضرورة — أما التوثيق والكشف فيُمنحان للموظف والدعم.
    /// </summary>
    [ApiController]
    [Route("api/clients")]
    [Authorize(Policy = "Staff")]
    public class ClientIdentityController : ControllerBase
    {
        private readonly ClientDirectoryService _directory;
        private readonly AppDbContext _context;
        private readonly AuditService _audit;

        public ClientIdentityController(
            ClientDirectoryService directory,
            AppDbContext context,
            AuditService audit)
        {
            _directory = directory;
            _context = context;
            _audit = audit;
        }

        private string UserName => User.Identity?.Name ?? "unknown";

        private int? StaffId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : (int?)null;
            }
        }

        // ==================== توثيق الهوية ====================

        /// <summary>
        /// تسجيل قرار التوثيق على عميل واحد. الحالة والاسم والتاريخ معاً: القرار
        /// المنسوب إلى أحدٍ ما هو ما يمنع «وثّقه شخص ما ثم دخل المشترك».
        /// </summary>
        [HttpPost("{id:int}/verification")]
        [HasPermission("clients.verify")]
        public async Task<IActionResult> SetVerification(int id, [FromBody] SetVerificationDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Status))
                return BadRequest(ApiResponse<string>.Fail("حدّد حالة التوثيق"));

            try
            {
                var before = await _context.Clients.AsNoTracking()
                    .Where(c => c.Id == id)
                    .Select(c => new { c.VerificationStatus, c.VerificationNote })
                    .FirstOrDefaultAsync();

                if (before == null)
                    return NotFound(ApiResponse<string>.Fail("العميل غير موجود"));

                var brief = await _directory.SetVerificationAsync(id, dto.Status, dto.Note, StaffId);

                await _audit.LogChanges("Verify", "Client", id, new Dictionary<string, string>
                {
                    ["من"] = before.VerificationStatus,
                    ["إلى"] = brief.VerificationStatus,
                    ["ملاحظة"] = string.IsNullOrWhiteSpace(dto.Note) ? "—" : dto.Note.Trim(),
                });

                return Ok(ApiResponse<ClientBrief>.Ok(brief, "سُجِّل قرار التوثيق"));
            }
            catch (BranchScopeException) { throw; }
            catch (ClientDirectoryException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر حفظ التوثيق: " + ex.Message));
            }
        }

        // ==================== كشف التكرار ====================

        /// <summary>
        /// مجموعات المكرّرين: أربعة أوجه (رقم وطني، هاتف، جذر اسم المستخدم، اسم+منطقة).
        /// لا تظهر الماك هنا لأن فهرساً فريداً في القاعدة يمنع تكرارها أصلاً.
        /// </summary>
        [HttpGet("duplicates")]
        [HasPermission("clients.duplicates")]
        public async Task<IActionResult> Duplicates([FromQuery] int maxGroups = 60)
        {
            try
            {
                var report = await _directory.FindDuplicatesAsync(maxGroups);
                return Ok(ApiResponse<DuplicatesReport>.Ok(report,
                    report.GroupCount == 0
                        ? "لا مكرّرين ظاهرين بالوجوه الأربعة"
                        : $"وُجدت {report.GroupCount} مجموعة تضم {report.ClientsInGroups} عميلاً"));
            }
            catch (ClientDirectoryException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر فحص التكرار: " + ex.Message));
            }
        }

        // ==================== الدمج ====================

        /// <summary>
        /// دمج مكرَّر في العميل الباقي، بمعاينةٍ ثم تطبيق: dryRun=true افتراضياً،
        /// فالطلب الذي يُرسَل بلا جسم صريح يعرض ما سيحدث ولا يلمس شيئاً.
        /// </summary>
        [HttpPost("{loserId:int}/merge-into/{winnerId:int}")]
        [Authorize(Roles = "Admin")]
        [HasPermission("clients.merge")]
        public async Task<IActionResult> MergeInto(int loserId, int winnerId, [FromBody] MergeClientsDto dto)
        {
            dto ??= new MergeClientsDto();

            try
            {
                if (dto.DryRun)
                {
                    var plan = await _directory.BuildPlanAsync(loserId, winnerId);
                    return Ok(ApiResponse<MergePlan>.Ok(plan,
                        plan.RequiresForce
                            ? "المعاينة وجدت حواجز — الدمج يحتاج قراراً صريحاً بسبب"
                            : $"المعاينة سليمة: {plan.TotalRows} صفاً سينتقل"));
                }

                var (merge, appliedPlan) = await _directory.ApplyAsync(
                    loserId, winnerId, dto.Force, dto.Reason, UserName);

                await _audit.LogChanges("MergeClients", "Client", loserId, new Dictionary<string, string>
                {
                    ["المُدمَج"] = merge.LoserUsername,
                    ["إلى"] = merge.WinnerUsername,
                    ["صفوف نُقلت"] = merge.RowsMoved.ToString(),
                    ["تجاوز الحاجز"] = merge.Forced ? (merge.ForceReason ?? "بنعم") : "لا",
                    ["سجل الدمج"] = merge.Id.ToString(),
                });

                return Ok(ApiResponse<object>.Ok(new { merge, plan = appliedPlan },
                    $"دُمج {merge.LoserUsername} في {merge.WinnerUsername} ونُقلت {merge.RowsMoved} صفاً"));
            }
            catch (BranchScopeException) { throw; }
            catch (ClientDirectoryException ex)
            {
                // المحاولة المرفوضة أثرٌ إداري: الدمج القسري بلا سبب هو ما يُسأل عنه لاحقاً.
                await _audit.Log("MergeClients", "Client", loserId,
                    $"رُفض الطلب ({UserName}): {ex.Message}", "Failure");
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse<string>.Fail("فشل الدمج وتراجع كله: " + ex.Message));
            }
        }

        /// <summary>سجل الدمج الأخير — من دمَج مَن، كم صفاً، وهل تراجُع عنه.</summary>
        [HttpGet("merges")]
        [HasPermission("clients.duplicates")]
        public async Task<IActionResult> Merges([FromQuery] int take = 50)
        {
            var rows = await _directory.RecentMergesAsync(take);
            return Ok(ApiResponse<object>.Ok(new { items = rows, total = rows.Count }, "سجل الدمج"));
        }

        /// <summary>
        /// إرجاع كل صف إلى صاحبه وإحياء المغادر. confirm لازم لأن التراجع يعيد عميلاً
        /// إلى القائمة وقد يكون صاحبُه دفع اشتراكه باسم الباقي.
        /// </summary>
        [HttpPost("merges/{mergeId:int}/undo")]
        [Authorize(Roles = "Admin")]
        [HasPermission("clients.merge")]
        public async Task<IActionResult> UndoMerge(int mergeId, [FromQuery] bool confirm = false)
        {
            if (!confirm)
                return BadRequest(ApiResponse<string>.Fail(
                    "التراجع يحتاج confirm=true — سيعيد كل صفوف الدمج إلى صاحبها ويحيي العميل المغادر"));

            try
            {
                var (merge, restored, missing) = await _directory.UndoAsync(mergeId, UserName);

                await _audit.LogChanges("UndoMerge", "ClientMerge", mergeId, new Dictionary<string, string>
                {
                    ["المُدمَج سابقاً"] = merge.LoserUsername,
                    ["إلى"] = merge.WinnerUsername,
                    ["صفوف أُعيدت"] = restored.ToString(),
                    ["صفوف لم تُوجد"] = missing.ToString(),
                });

                var note = missing > 0
                    ? $"أُعيد {restored} صفاً، و{missing} صفاً لم يعد موجوداً (حُذف يدوياً بعد الدمج)"
                    : $"أُعيد {restored} صفاً وأُحيي {merge.LoserUsername}";
                return Ok(ApiResponse<object>.Ok(new { merge, restored, missing }, note));
            }
            catch (BranchScopeException) { throw; }
            catch (ClientDirectoryException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse<string>.Fail("فشل التراجع وتراجع كله: " + ex.Message));
            }
        }
    }
}
