using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/subscriber-import")]
    [Authorize(Roles = "Admin")]
    public class SubscriberImportController : ControllerBase
    {
        private const long MaxBytes = 20L * 1024 * 1024;
        private readonly SubscriberImportService _import;
        private readonly ILogger<SubscriberImportController> _logger;

        public SubscriberImportController(SubscriberImportService import, ILogger<SubscriberImportController> logger)
        {
            _import = import;
            _logger = logger;
        }

        private string UserName => User.Identity?.Name ?? "unknown";

        [HttpPost("preview")]
        public async Task<IActionResult> Preview(IFormFile file, [FromQuery] string batch)
        {
            var failure = ValidateFile(file);
            if (failure != null) return failure;
            try
            {
                var document = SubscriberImportParser.Parse(await ReadAsync(file));
                var plan = await _import.AnalyzeAsync(document, batch);
                return Ok(ApiResponse<SubscriberImportPlan>.Ok(plan,
                    plan.CanApply ? "المعاينة سليمة — لم تُكتب أي بيانات." : "المعاينة وجدت موانع قبل أي كتابة."));
            }
            catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException)
            {
                return BadRequest(ApiResponse<string>.Fail("تعذّر قراءة ملف الاستيراد: " + ex.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Subscriber import preview failed");
                return StatusCode(500, ApiResponse<string>.Fail("فشلت المعاينة؛ لم تُكتب أي بيانات."));
            }
        }

        [HttpPost("apply")]
        public async Task<IActionResult> Apply(IFormFile file, [FromQuery] string batch, [FromQuery] bool confirm = false)
        {
            if (!confirm)
                return BadRequest(ApiResponse<string>.Fail("التطبيق يحتاج confirm=true لأنه ينشئ عملاء وحسابات RADIUS حقيقية."));
            var failure = ValidateFile(file);
            if (failure != null) return failure;
            try
            {
                var document = SubscriberImportParser.Parse(await ReadAsync(file));
                var result = await _import.ApplyAsync(document, batch, UserName);
                var message = result.AlreadyApplied
                    ? "الدفعة مطبّقة مسبقاً بالملف نفسه؛ لم يُضف شيء."
                    : $"استُورد {result.CreatedClients} عميلاً و{result.CreatedSubscriptions} اشتراكاً و{result.CreatedRadiusAccounts} حساب RADIUS.";
                return Ok(ApiResponse<SubscriberImportResult>.Ok(result, message));
            }
            catch (SubscriberImportException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException)
            {
                return BadRequest(ApiResponse<string>.Fail("تعذّر قراءة ملف الاستيراد: " + ex.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Subscriber import apply failed");
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر إكمال الاستيراد؛ راجع قائمة الدفعات قبل إعادة المحاولة."));
            }
        }

        [HttpPost("undo")]
        public async Task<IActionResult> Undo([FromQuery] string batch, [FromQuery] bool confirm = false)
        {
            if (!confirm)
                return BadRequest(ApiResponse<string>.Fail("التراجع يحتاج confirm=true لأنه يحذف عملاء وحسابات RADIUS تابعة للدفعة."));
            try
            {
                var result = await _import.UndoAsync(batch, UserName);
                return Ok(ApiResponse<SubscriberImportResult>.Ok(result,
                    result.DeletedClients == 0
                        ? "الدفعة متراجعة مسبقاً أو لا تحتوي عملاء."
                        : $"تُراجعت الدفعة: حُذف {result.DeletedClients} عميلاً و{result.DeletedRadiusAccounts} حساب RADIUS."));
            }
            catch (SubscriberImportException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Subscriber import undo failed");
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر إكمال التراجع؛ راجع حالة الدفعة قبل إعادة المحاولة."));
            }
        }

        [HttpGet("batches")]
        public async Task<IActionResult> Batches()
        {
            var batches = await _import.GetBatchesAsync();
            return Ok(ApiResponse<System.Collections.Generic.List<SubscriberImportBatchSummary>>.Ok(batches));
        }

        [HttpGet("template")]
        public IActionResult Template()
        {
            const string json = """
                {
                  "schemaVersion": 1,
                  "source": "legacy-radius",
                  "exportedAt": "2026-11-29T00:00:00",
                  "activeCount": 1,
                  "archivedCount": 0,
                  "rowCount": 1,
                  "clients": [
                    {
                      "portalId": "sample-001",
                      "name": "عميل نموذجي",
                      "phone": "0900000000",
                      "expireDate": "2027-11-29T00:00",
                      "username": "sample.user",
                      "password": "change-this-password",
                      "rate": "4M/4M",
                      "maxSimUse": "1",
                      "dueAmount": 0,
                      "currency": "SYP",
                      "sourceActive": true,
                      "sourceStopped": false,
                      "sourceExpired": false,
                      "status": "Active",
                      "accessAllowed": true,
                      "balance": 0,
                      "balanceRaw": "0.00",
                      "due": 0,
                      "dueRaw": "0.00",
                      "speed": "4M/4M",
                      "sourceRow": 1,
                      "matchMethod": "manual",
                      "sourceMetadata": []
                    }
                  ]
                }
                """;
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(json)).ToArray();
            return File(bytes, "application/json; charset=utf-8", "subscriber-import-template.json");
        }

        private IActionResult ValidateFile(IFormFile file)
        {
            if (file == null || file.Length == 0)
                return BadRequest(ApiResponse<string>.Fail("ملف JSON غير موجود أو فارغ."));
            if (file.Length > MaxBytes)
                return BadRequest(ApiResponse<string>.Fail("حجم الملف يتجاوز 20 ميغابايت؛ قسّمه على دفعات."));
            if (!string.Equals(Path.GetExtension(file.FileName ?? ""), ".json", StringComparison.OrdinalIgnoreCase))
                return BadRequest(ApiResponse<string>.Fail("صيغة الاستيراد المقبولة هي JSON فقط."));
            return null;
        }

        private static async Task<byte[]> ReadAsync(IFormFile file)
        {
            using var stream = new MemoryStream((int)file.Length);
            await file.CopyToAsync(stream);
            return stream.ToArray();
        }
    }
}
