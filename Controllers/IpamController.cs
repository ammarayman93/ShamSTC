using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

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
        private readonly ILogger<IpamController> _logger;

        public IpamController(IpamService service, AuditService audit, ILogger<IpamController> logger)
        {
            _service = service;
            _audit = audit;
            _logger = logger;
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

        // ---- الاستيرادُ من MikroTik ----

        /// <summary>
        /// معاينةُ حِزَمِ راوترٍ: العلبةُ تُسألُ، والخطةُ تُعرَضُ، ولا سطرَ يلمسُ IpPools قبلَ أن
        /// يسمّيَ المشغّلُ ما يريدُهُ منها — كما في كلِّ استيرادٍ في النظامِ، القراءةُ منفصلةٌ.
        /// </summary>
        [HttpGet("mikrotik/pools")]
        [HasPermission("ipam.view")]
        public async Task<IActionResult> RouterPools([FromQuery] int? deviceId,
            [FromServices] MikroTikService mikroTik)
        {
            Response.Headers["Cache-Control"] = "no-store";
            List<RouterIpPool> routerPools;
            try
            {
                routerPools = await mikroTik.GetIpPoolsAsync(deviceId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "قراءة /ip/pool من الراوتر {DeviceId} فشلت", deviceId);
                return StatusCode(502, ApiResponse<string>.Fail(
                    "تعذّرت قراءة حِزَمِ العناوينِ من الراوتر — تحقّق من اتصال السيرفر وصلاحية القراءة"));
            }

            var plan = await _service.PlanAsync(routerPools);
            var ready = plan.Count(p => p.Status == IpamService.PlanNew);
            return Ok(ApiResponse<object>.Ok(new
            {
                deviceId,
                pools = routerPools,
                plan,
                ready,
                blocked = plan.Count - ready
            }, $"قرأنا {routerPools.Count} حزمةً من الراوتر — لم تُكتَبْ أيُّ بيانات."));
        }

        /// <summary>
        /// استيرادٌ بما سمّاه المشغّلُ أسماءً فقط: المدى يُعادُ قراءتُهُ من العلبةِ الآنَ، فلا
        /// يجعلُ طلبٌ معدَّلٌ من مجمّعٍ شبكَتانِ في سطرٍ واحدٍ.
        /// </summary>
        [HttpPost("mikrotik/import")]
        [HasPermission("ipam.manage")]
        public async Task<IActionResult> ImportRouterPools([FromBody] ImportRouterPoolsRequest req,
            [FromServices] MikroTikService mikroTik)
        {
            var wanted = new HashSet<string>(
                (req?.Names ?? new List<string>()).Select(n => n?.Trim()).Where(n => !string.IsNullOrEmpty(n)),
                StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0)
                return BadRequest(ApiResponse<string>.Fail("لم تُحدَّد أيُّ حزمةٍ للاستيراد"));

            List<RouterIpPool> chosen;
            try
            {
                chosen = await mikroTik.GetIpPoolsAsync(req.DeviceId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "قراءة /ip/pool للاستيراد من الراوتر {DeviceId} فشلت", req.DeviceId);
                return StatusCode(502, ApiResponse<string>.Fail(
                    "تعذّرت قراءة حِزَمِ العناوينِ من الراوتر — لم يُكتَبْ أيُّ مجمّع"));
            }

            // اسمٌ لم تعدِ العلبةُ تعرفُهُ = الحزمةُ حُذِفَت بعدَ المعاينةِ، لا عنوانٌ يُختَرَعُ لهُ.
            var rows = chosen.Where(r => wanted.Contains(r.Name?.Trim() ?? "")).ToList();
            if (rows.Count == 0)
                return BadRequest(ApiResponse<string>.Fail(
                    "لم يبقَ على هذا الراوترِ شيءٌ ممّا حدَّدتَه — أعدِ المعاينةَ قبلَ الاستيراد"));

            IpPoolImportResult result;
            try
            {
                result = await _service.ImportAsync(rows, req.DeviceId, req.TowerSiteId, req.PoolType);
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }

            foreach (var imported in result.Imported)
                await _audit.Log("IpPoolImport", "IpPool", imported.PoolId,
                    $"استيرادُ مجمّع «{imported.Name}» ({imported.Subnet} · {imported.RangeStart}–{imported.RangeEnd}) من الراوتر {(req.DeviceId?.ToString() ?? "الافتراضي")}");

            var message = result.Imported.Count == 0
                ? $"لم يُنشَأْ أيُّ مجمّع — {result.Skipped.Count} حزمةٌ تجُنِّبَتْ لأسبابِها."
                : $"أُنشئَ {result.Imported.Count} مجمّعاً"
                  + (result.Skipped.Count > 0 ? $"، وجُنِّبَ {result.Skipped.Count}." : ".");
            return Ok(ApiResponse<IpPoolImportResult>.Ok(result, message));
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

    /// <summary>
    /// أسماءٌ فقط: ما عداها يُقرأُ من الراوترِ من جديدٍ، فمتصفّحٌ لا يملي على اللوحةِ عنوانَ
    /// جارٍ ولا شبكةً لم يقلْها أحدٌ.
    /// </summary>
    public class ImportRouterPoolsRequest
    {
        public int? DeviceId { get; set; }
        public List<string> Names { get; set; }
        public int? TowerSiteId { get; set; }
        public string PoolType { get; set; }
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
