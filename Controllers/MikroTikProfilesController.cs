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
    /// <summary>
    /// قوالب ضبط المايكروتيك: أوامرُ RouterOS تُكتب مرةً وتُدفع لجهازٍ جديد.
    /// القالبُ نصٌّ يُعرض كما كُتب — لا سرّ فيه ولا يُفترض أن يكون فيه سرّ،
    /// فلو خرجت كلمة مرورٍ في سطرِ قالبٍ لصارت في كل شاشةٍ يفتحها موظف.
    /// </summary>
    [ApiController]
    [Route("api/mikrotik-profiles")]
    [Authorize(Policy = "Staff")]
    public class MikroTikProfilesController : ControllerBase
    {
        private readonly MikroTikProvisionService _profiles;

        public MikroTikProfilesController(MikroTikProvisionService profiles)
        {
            _profiles = profiles;
        }

        [HttpGet]
        public async Task<IActionResult> List()
        {
            var list = await _profiles.ListAsync();
            return Ok(ApiResponse<object>.Ok(list.Select(p => new
            {
                p.Id,
                p.Name,
                p.Description,
                p.Commands,
                lineCount = CountLines(p.Commands),
                p.IsDefault,
                p.IsActive,
                p.CreatedAt,
                p.UpdatedAt,
                p.LastAppliedAt,
                p.LastAppliedBy
            })));
        }

        /// <summary>هل يُترجَم القالب؟ يُنقّط قبل الضغط على تطبيق، لا بعده على جهازٍ حيّ.</summary>
        [HttpPost("validate")]
        public IActionResult Validate([FromBody] UpsertProvisionProfileRequest dto)
        {
            try
            {
                var sentences = MikroTikProvisionService.Compile(dto?.Commands);
                return Ok(ApiResponse<object>.Ok(new { commands = sentences.Count },
                    $"{sentences.Count} أمراً صالحة"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost]
        [HasPermission("mikrotik.profile.save")]
        public async Task<IActionResult> Save([FromBody] UpsertProvisionProfileRequest dto)
        {
            try
            {
                var profile = await _profiles.SaveAsync(dto.Id, dto.Name, dto.Description,
                    dto.Commands, dto.IsDefault ?? false, dto.IsActive ?? true);
                return Ok(ApiResponse<object>.Ok(new { profile.Id, profile.Name }, "حُفظ القالب"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("{id}")]
        [HasPermission("mikrotik.profile.delete")]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                if (!await _profiles.DeleteAsync(id))
                    return NotFound(ApiResponse<string>.Fail("القالب غير موجود"));
                return Ok(ApiResponse<string>.Ok(null, "حُذف القالب"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// تطبيقُ قالب. الهدفُ بطاقةٌ مسجّلة أو عنواناً باعتمادياتٍ تُكتب الآن؛
        /// لا شيءَ من هذا يُخزَّن، والنتيجةُ سطرٌ سطرٌ لأن «تم» لا تكفي.
        /// </summary>
        [HttpPost("apply")]
        [HasPermission("mikrotik.profile.apply")]
        public async Task<IActionResult> Apply([FromBody] ApplyProvisionRequest dto)
        {
            try
            {
                var outcomes = dto.DeviceId is > 0
                    ? await _profiles.ApplyToDeviceAsync(dto.DeviceId.Value, dto.ProfileId)
                    : await _profiles.ApplyToAddressAsync(dto.Address, dto.Port ?? 8728,
                        dto.Username, dto.Password, dto.ProfileId);

                var result = ApplyProvisionResponse.From(outcomes);
                return Ok(ApiResponse<object>.Ok(result, result.Failed == 0
                    ? $"نُفِّذت {result.Succeeded} أمراً"
                    : $"نجح {result.Succeeded} وفشل {result.Failed}"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        private static int CountLines(string commands)
            => string.IsNullOrWhiteSpace(commands)
                ? 0
                : commands.Replace("\r", "").Split('\n')
                    .Count(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("#"));
    }
}
