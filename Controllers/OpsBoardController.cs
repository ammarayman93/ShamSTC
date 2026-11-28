using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;

namespace ISPSystem.backend.Controllers
{
    /// <summary>
    /// غرفة العمليات — اليوم: قراءات مجمّعة فقط، بلا كتابة وبلا لمس أجهزة.
    /// تُفتح لمن يملك أياً من أكواد الطلبات/التذاكر/اللوحة، و«عملي اليوم»
    /// (mine=true) تحصر القوائم فيما مسند لهذا المستخدم نفسه.
    /// </summary>
    [ApiController]
    [Route("api/ops")]
    [Authorize(Policy = "Staff")]
    public class OpsBoardController : ControllerBase
    {
        private readonly OpsBoardService _board;

        public OpsBoardController(OpsBoardService board)
        {
            _board = board;
        }

        private int? StaffId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        [HttpGet("today")]
        [HasPermission("requests.view", "tickets.view", "dashboard.view")]
        public async Task<IActionResult> GetToday([FromQuery] bool mine = false)
        {
            try
            {
                var staffId = StaffId;
                if (mine && staffId == null)
                    return BadRequest(ApiResponse<string>.Fail("جلسة غير معروفة — سجّل الدخول من جديد"));

                var data = await _board.GetToday(staffId, mine && staffId != null);
                return Ok(ApiResponse<OpsBoardDto>.Ok(data));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
