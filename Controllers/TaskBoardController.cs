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
    /// لوحة المهام الموحّدة. تُفتح لمن يرى الطلبات أو التذاكر — لا كود صلاحية جديد هنا:
    /// كودٌ رابع كان سيتطلب backfill للأدوار قبل أن يعمل، وهو نفس الدرس الذي دفعته
    /// شاشةُ الصلاحيات في مرحلة الراديو والبصمة.
    /// </summary>
    [ApiController]
    [Route("api/tasks")]
    [Authorize(Policy = "Staff")]
    public class TaskBoardController : ControllerBase
    {
        private readonly TaskBoardService _board;

        public TaskBoardController(TaskBoardService board)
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

        [HttpGet("board")]
        [HasPermission("requests.view", "tickets.view")]
        public async Task<IActionResult> GetBoard([FromQuery] string kind = "all",
            [FromQuery] int? tech = null, [FromQuery] int? branch = null,
            [FromQuery] int days = 30, [FromQuery] bool mine = false)
        {
            try
            {
                if (mine && StaffId == null)
                    return BadRequest(ApiResponse<string>.Fail("جلسة غير معروفة — سجّل الدخول من جديد"));

                var data = await _board.GetBoard(kind, tech, branch, days, StaffId, mine && StaffId != null);
                return Ok(ApiResponse<TaskBoardDto>.Ok(data));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("board/move")]
        [HasPermission("requests.manage", "tickets.manage")]
        public async Task<IActionResult> Move([FromBody] MoveTaskDto dto)
        {
            try
            {
                // التذاكر مقفولة على Admin/Support بالدور (TicketsController:UpdateStatus)، فلو
                // مرّت من اللوحة بأي كود صلاحية لكانت اللوحة باباً خلفياً يتجاوز البوابة.
                var canWriteTickets = User.IsInRole("Admin") || User.IsInRole("Support");
                var (ok, message, card) = await _board.Move(dto, StaffId, canWriteTickets);
                if (!ok)
                {
                    return canWriteTickets
                        ? BadRequest(ApiResponse<string>.Fail(message))
                        : StatusCode(403, ApiResponse<string>.Fail(message));
                }
                return Ok(ApiResponse<object>.Ok(card, message));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
