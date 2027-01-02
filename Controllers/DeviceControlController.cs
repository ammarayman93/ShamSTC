using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// تحكم مباشر بالأجهزة: فصل جلسات CoA، تغيير سرعة مع فصل فوري، أوامر SSH.
    /// كل شيء هنا Admin فقط — فصل الجلسات وأوامر SSH أدوات قوة عالية.
    /// </summary>
    [ApiController]
    [Route("api/device-control")]
    [Authorize(Policy = "Staff")]
    // ثلاثُ غرفٍ خلفَ بابٍ واحدٍ: فصلُ جلسةٍ حيّةٍ بـCoA، وتغييرُ السرعةِ بفصلٍ فوريٍّ،
    // وأمرُ SSH على الجهازِ. كانتْ نصَّ «Admin» وحدَهُ فصارَ رمزاً لا يملِكُهُ قالبٌ —
    // من يُعطِهِ لا يُعطِي غيرَ ما كانتْ تعطيهِ الإدارةُ، واليدُ تُرى في شاشةِ الصلاحياتِ
    // بدلَ أن تكونَ اسمَ دورٍ. أدواتُ قوّةٍ عاليةٍ: فصلٌ يقطعُ خدمةً حيّةً وSSHٌ يكتبُ في
    // الجهازِ ما لا يقيدهُ RouterOS API، فلا يُمنَحُ على اتّساعِهِ لأحدٍ بغيرِ قرارِ المالكِ.
    [HasPermission("mikrotik.device.control")]
    public class DeviceControlController : ControllerBase
    {
        private readonly DeviceControlService _control;
        private readonly AppDbContext _context;
        private readonly AuditService _audit;

        public DeviceControlController(DeviceControlService control, AppDbContext context, AuditService audit)
        {
            _control = control;
            _context = context;
            _audit = audit;
        }

        /// <summary>فصل جلسة PPPoE حية عبر CoA (UDP:3799) — فوري وبدون تعطيل المستخدم</summary>
        [HttpPost("disconnect")]
        public async Task<IActionResult> DisconnectUser([FromBody] DisconnectRequest req)
        {
            try
            {
                var result = await _control.DisconnectUserAsync(req.Username, req.MikroTikDeviceId);
                await AuditByUser(req.Username, "DisconnectUser/CoA");
                return Ok(ApiResponse<object>.Ok(result, "تم إرسال فصل الجلسة"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>تغيير بروفايل السرعة + فصل فوري لإعادة الربط بالسرعة الجديدة</summary>
        [HttpPost("change-speed")]
        public async Task<IActionResult> ChangeSpeed([FromBody] ChangeSpeedRequest req)
        {
            try
            {
                var result = await _control.ChangeSpeedAsync(req.Username, req.Profile,
                    req.MikroTikDeviceId, req.ApplyNow);
                await AuditByUser(req.Username, "ChangeSpeed",
                    $"باقة: {req.Profile} | تطبيق فوري: {req.ApplyNow} | جهاز: "
                    + (req.MikroTikDeviceId?.ToString() ?? "راوتر الجلسة الحية"));
                return Ok(ApiResponse<object>.Ok(result, "تم تغيير السرعة"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>تنفيذ أمر SSH على جهاز — للعمليات التي لا يغطيها RouterOS API</summary>
        [HttpPost("ssh")]
        public async Task<IActionResult> RunSsh([FromBody] SshRequest req)
        {
            try
            {
                var result = await _control.RunSshAsync(req.DeviceId, req.Command);
                // نص الأمر نفسه داخل السجل: «من شغّل ماذا وعلى أي جهاز» هو سؤال ما بعد الحادثة
                await _audit.Log("SshCommand", "MikroTikDevice", req.DeviceId,
                    $"جهاز #{req.DeviceId} ← {Summarize(req.Command)}");
                return Ok(ApiResponse<object>.Ok(result));
            }
            catch (Exception ex)
            {
                await _audit.Log("SshCommand", "MikroTikDevice", req.DeviceId,
                    $"جهاز #{req.DeviceId} ← {Summarize(req?.Command)} — فشل: {ex.Message}", "Failed");
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        private static string Summarize(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return "(بلا أمر)";
            var one = AuditService.Redact(command.Replace('\r', ' ').Replace('\n', ' ')).Trim();
            return one.Length <= 400 ? one : one.Substring(0, 400) + "…";
        }

        private async Task AuditByUser(string username, string action, string details = null)
        {
            var clientId = await _context.Clients
                .Where(c => c.Username == username)
                .Select(c => (int?)c.Id)
                .FirstOrDefaultAsync();
            if (clientId != null)
                await _audit.Log(action, "Client", clientId.Value, details ?? $"المستخدم: {username}");
        }
    }

    public class DisconnectRequest
    {
        public string Username { get; set; }
        public int? MikroTikDeviceId { get; set; }
    }

    public class ChangeSpeedRequest
    {
        public string Username { get; set; }
        public string Profile { get; set; }

        // لا صفرَ هنا يعني «الجهازَ الافتراضيَّ»: رقمٌ غائبٌ في البطاقةِ مشترِكٌ لا ربطَ
        // لهُ، والراوترَ الذي يسحبُ لهُ البياناتِ تعرفُهُ جلسةُ radacct لا هذا الحقلُ.
        public int? MikroTikDeviceId { get; set; }
        public bool ApplyNow { get; set; } = true;
    }

    public class SshRequest
    {
        public int DeviceId { get; set; }
        public string Command { get; set; }
    }
}
