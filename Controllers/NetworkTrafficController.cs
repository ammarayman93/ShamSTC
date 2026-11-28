using System;
using System.Threading.Tasks;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// لوحة المرور والخريطة الجغرافية. قراءةٌ خالصة: لا تكتب في RADIUS ولا تلمس
    /// راوتراً، لذلك بابها صلاحيةُ عرضٍ واحدة لا ثلاث. الأرقام من radacct، وهي
    /// «ما استُهلك» لا «ما يُستهلك الآن» — والفرق مذكورٌ في اللوحة نفسها.
    /// </summary>
    [ApiController]
    [Route("api/network")]
    [Authorize(Policy = "Staff")]
    public class NetworkTrafficController : ControllerBase
    {
        private readonly NetworkTrafficService _traffic;

        public NetworkTrafficController(NetworkTrafficService traffic)
        {
            _traffic = traffic;
        }

        /// <summary>المنحنى الزمني + الراوترات + صحة الوصلات + التنبيهات.</summary>
        [HttpGet("traffic/board")]
        [HasPermission("network.monitor")]
        public async Task<IActionResult> GetBoard(int hours = 24)
        {
            try
            {
                return Ok(ApiResponse<object>.Ok(await _traffic.GetBoardAsync(hours)));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail("تعذّر بناء لوحة المرور: " + ex.Message));
            }
        }

        /// <summary>أثقل المستهلكين في النافذة، بهويتهم وحدّ باقاتهم.</summary>
        [HttpGet("traffic/top")]
        [HasPermission("network.monitor")]
        public async Task<IActionResult> GetTop(int hours = 24, int take = 25)
        {
            try
            {
                return Ok(ApiResponse<object>.Ok(await _traffic.GetTopConsumersAsync(hours, take)));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail("تعذّر قراءة الاستهلاك: " + ex.Message));
            }
        }

        /// <summary>وصلات الشبكة وصحتها — تُعرض وحدها حتى تُقرأ على شاشة الطوبولوجيا.</summary>
        [HttpGet("traffic/links")]
        [HasPermission("network.monitor")]
        public async Task<IActionResult> GetLinks()
            => Ok(ApiResponse<object>.Ok(await _traffic.GetLinkRowsAsync()));

        /// <summary>الأبراج بإحداثياتها وما عليها، والوصلات بينها، ومتصلوها الآن.</summary>
        [HttpGet("map")]
        [HasPermission("network.monitor")]
        public async Task<IActionResult> GetMap()
        {
            try
            {
                return Ok(ApiResponse<object>.Ok(await _traffic.GetMapAsync()));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail("تعذّرت الخريطة: " + ex.Message));
            }
        }
    }
}
