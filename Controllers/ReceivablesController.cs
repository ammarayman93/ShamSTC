using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// ذممُ المشتركينَ وسلالُ الاستحقاقِ. لا نقطةَ كتابةٍ هنا: المطالبةُ تُرفَعُ من شاشةِ
    /// العميلِ، والتحصيلُ من شاشةِ المالِ — فلا بابٌ جديدًا في سجلِّ الأبوابِ.
    /// </summary>
    [ApiController]
    [Route("api/receivables")]
    [Authorize(Policy = "Staff")]
    // البوابةُ هي بوابةُ دفترِ الفواتيرِ نفسِهِ: من قرَأَ الفواتيرَ قرَأَ ما بقيَ منها،
    // فلا زرٌّ يُخفَى فوقَ مسارٍ مفتوحٍ.
    [HasPermission("invoices.view")]
    public class ReceivablesController : ControllerBase
    {
        private readonly ReceivablesService _receivables;

        public ReceivablesController(ReceivablesService receivables)
        {
            _receivables = receivables;
        }

        /// <summary>خلاصةٌ + صفوفُ عملاءَ بالسلالِ الخمسِ، ليرةً.</summary>
        [HttpGet("aging")]
        public async Task<IActionResult> Aging([FromQuery] int? branchId = null,
            [FromQuery] string search = null, [FromQuery] int? bucket = null,
            [FromQuery] int top = ReceivablesService.DefaultTop)
        {
            // الحارسُ هنا لا في الخدمةِ: الاستثناءُ هناك لا يُترجَمُ إلا إلى 403 أو 500،
            // وسؤالٌ برقمِ سُلَّةٍ خارجَ السلالِ قرارُ مُدخَلٍ لا قرارُ صلاحيّةٍ — فيردُّ
            // 400 برسالةٍ، لا 500 يوهمُ الموظفَ بعطلٍ فيعيدُ الطلبَ معَ الخطأِ نفسِهِ.
            if (bucket is int b && (b < ReceivablesService.BucketNotDue || b >= ReceivablesService.BucketCount))
                return BadRequest(ApiResponse<string>.Fail(
                    $"رقمُ السُّلَّةِ يجبُ أن يكونَ بين {ReceivablesService.BucketNotDue} و{ReceivablesService.BucketCount - 1}"));

            if (top < ReceivablesService.MinTop || top > ReceivablesService.MaxTop)
                return BadRequest(ApiResponse<string>.Fail(
                    $"حجمُ القائمةِ يجبُ أن يكونَ بين {ReceivablesService.MinTop} و{ReceivablesService.MaxTop}"));

            var aging = await _receivables.AgingAsync(branchId, search, bucket, top);
            return Ok(ApiResponse<ReceivablesAging>.Ok(aging));
        }
    }
}
