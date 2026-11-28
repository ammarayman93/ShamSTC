using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// مجمّعات العناوين وتخصيصها. البوابة صلاحيات لا أدوار: النافذة التي تُدخل
    /// المشترك تحتاج «هل بقي عنوانٌ فارغ؟»، ومن يحرّر عنواناً غير من ينشئ مجمّعاً.
    /// </summary>
    [ApiController]
    [Route("api/ipam")]
    [Authorize(Policy = "Staff")]
    public class IpamController : ControllerBase
    {
        private readonly IpamService _service;
        private readonly AuditService _audit;

        public IpamController(IpamService service, AuditService audit)
        {
            _service = service;
            _audit = audit;
        }

        private int? CurrentUserId
        {
            get
            {
                var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(id, out var n) ? n : (int?)null;
            }
        }

        // ---- النطاقات ----

        /// <summary>لوحة المجمّعات: كل مجمّع وسعته وأشغاله — للرحلة الواحدة، لا لكل مجمّع رحلة.</summary>
        [HttpGet("pools")]
        [HasPermission("ipam.view")]
        public async Task<IActionResult> GetPools()
            => Ok(ApiResponse<object>.Ok(await _service.GetPoolBoardAsync()));

        [HttpGet("pools/{id}/usage")]
        [HasPermission("ipam.view")]
        public async Task<IActionResult> GetUsage(int id)
        {
            try
            {
                return Ok(ApiResponse<object>.Ok(await _service.GetPoolUsage(id)));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("pools")]
        [HasPermission("ipam.manage")]
        public async Task<IActionResult> CreatePool([FromBody] CreateIpPoolRequest req)
        {
            try
            {
                var pool = await _service.CreatePool(req.Name, req.Subnet, req.Gateway,
                    req.Dns1, req.Dns2, req.VlanId, req.PoolType, req.TowerSiteId, req.Notes);
                await _audit.Log("IpPoolCreate", "IpPool", pool.Id,
                    $"مجمّع «{pool.Name}» على {pool.Subnet}");
                return Ok(ApiResponse<object>.Ok(pool, "تم إنشاء النطاق"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("pools/{id}")]
        [HasPermission("ipam.manage")]
        public async Task<IActionResult> DeletePool(int id)
        {
            try
            {
                // الاسم قبل الحذف لا بعده: السطر المحذوف لا يُقرأ، وسجلٌ يقول «حُذف المجمّع 7»
                // لا يُفيد أحداً حين يريد أحدٌ أن يعرف أي مجمّع ذهب.
                var doomed = await _service.GetPool(id);
                var ok = await _service.DeletePool(id);
                if (!ok) return NotFound(ApiResponse<string>.Fail("النطاق غير موجود"));
                await _audit.Log("IpPoolDelete", "IpPool", id,
                    $"حذف مجمّع «{doomed?.Name}» ({doomed?.Subnet})");
                return Ok(ApiResponse<object>.Ok(null, "تم حذف النطاق"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // ---- التخصيص ----

        [HttpGet("pools/{id}/next-free")]
        [HasPermission("ipam.view")]
        public async Task<IActionResult> NextFree(int id)
        {
            try
            {
                return Ok(ApiResponse<object>.Ok(new { address = await _service.NextFreeAddress(id) }));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("assign")]
        [HasPermission("ipam.manage")]
        public async Task<IActionResult> Assign([FromBody] AssignIpRequest req)
        {
            try
            {
                var assignment = await _service.Assign(req.IpPoolId, req.ClientId,
                    req.MacAddress, req.Purpose, CurrentUserId, req.Address);
                await _audit.Log("IpAssign", "IpPool", assignment.IpPoolId,
                    $"تخصيص {assignment.Address} لـ{(req.ClientId == null ? "حجز يدوي" : $"مشترك رقم {req.ClientId}")}");
                return Ok(ApiResponse<object>.Ok(assignment, "تم تخصيص العنوان"));
            }
            // عنوانُ مشتركٍ في مركزٍ جارٍ رفضُ صلاحية لا خطأ صيغة.
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("assignments/{id}")]
        [HasPermission("ipam.manage")]
        public async Task<IActionResult> Release(int id)
        {
            var released = await _service.Release(id);
            if (released == null) return NotFound(ApiResponse<string>.Fail("العنوان غير موجود"));
            await _audit.Log("IpRelease", "IpPool", released.IpPoolId,
                $"تحرير العنوان {released.Address} من المجمّع {released.IpPoolId}");
            return Ok(ApiResponse<object>.Ok(new { address = released.Address }, "تم تحرير العنوان"));
        }

        [HttpGet("assignments")]
        [HasPermission("ipam.view")]
        public async Task<IActionResult> GetAssignments([FromQuery] int? poolId,
            [FromQuery] string search, [FromQuery] int? clientId,
            [FromQuery] bool onlyAssigned = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 100)
        {
            var list = await _service.GetAssignments(poolId, search, clientId, onlyAssigned, page, pageSize);
            return Ok(ApiResponse<object>.Ok(list.Select(IpAssignmentResponse.From)));
        }

        [HttpGet("clients/{clientId}/addresses")]
        [HasPermission("ipam.view")]
        public async Task<IActionResult> GetClientAddresses(int clientId)
        {
            var list = await _service.GetClientAddresses(clientId);
            return Ok(ApiResponse<object>.Ok(list.Select(IpAssignmentResponse.From)));
        }
    }

    public class CreateIpPoolRequest
    {
        public string Name { get; set; }
        public string Subnet { get; set; }
        public string Gateway { get; set; }
        public string Dns1 { get; set; }
        public string Dns2 { get; set; }
        public int? VlanId { get; set; }
        public string PoolType { get; set; }
        public int? TowerSiteId { get; set; }
        public string Notes { get; set; }
    }

    public class AssignIpRequest
    {
        public int IpPoolId { get; set; }
        public int? ClientId { get; set; }
        public string Address { get; set; }
        public string MacAddress { get; set; }
        public string Purpose { get; set; }
    }

    public static class IpAssignmentResponse
    {
        public static object From(StaticIpAssignment a) => new
        {
            id = a.Id,
            poolId = a.IpPoolId,
            poolName = a.IpPool?.Name,
            address = a.Address,
            clientId = a.ClientId,
            clientUsername = a.Client?.Username,
            clientName = a.Client?.FullName,
            macAddress = a.MacAddress,
            purpose = a.Purpose,
            assignedAt = a.AssignedAt,
            createdAt = a.CreatedAt
        };
    }
}
