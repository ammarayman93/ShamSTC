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
    // م٨ من #422: ستةُ أبوابٍ تحتَ حاجزٍ واحدٍ كانَ «Admin» — معاينةٌ وتطبيقٌ وتراجعٌ
    // ودفعاتٌ وقالبٌ وتصديرٌ. رمزٌ بلا قالبٍ، لأنَّ الاستيرادَ بالآلةِ يكتبُ مشتركينَ
    // ويدخلُ RADIUSَ باسمِهِم؛ ومن يُعطِهِ يُعطِهِ باسمِهِ لا باسمِ دورِهِ.
    [Authorize(Policy = "Staff")]
    [HasPermission("clients.import")]
    public class SubscriberImportController : ControllerBase
    {
        private const long MaxBytes = 20L * 1024 * 1024;
        private static readonly string[] AllowedExtensions = { ".json", ".csv", ".tsv", ".txt", ".xlsx" };
        private readonly SubscriberImportService _import;
        private readonly AuditService _audit;
        private readonly ILogger<SubscriberImportController> _logger;

        public SubscriberImportController(
            SubscriberImportService import,
            AuditService audit,
            ILogger<SubscriberImportController> logger)
        {
            _import = import;
            _audit = audit;
            _logger = logger;
        }

        private string UserName => User.Identity?.Name ?? "unknown";

        [HttpPost("preview")]
        public async Task<IActionResult> Preview(IFormFile file, [FromQuery] string batch, [FromQuery] string source)
        {
            var failure = ValidateFile(file);
            if (failure != null) return failure;
            try
            {
                var bytes = await ReadAsync(file);
                var document = ReadDocument(file.FileName, bytes, source);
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
        public async Task<IActionResult> Apply(IFormFile file, [FromQuery] string batch, [FromQuery] string source, [FromQuery] bool confirm = false)
        {
            if (!confirm)
                return BadRequest(ApiResponse<string>.Fail("التطبيق يحتاج confirm=true لأنه ينشئ عملاء وحسابات RADIUS حقيقية."));
            var failure = ValidateFile(file);
            if (failure != null) return failure;
            try
            {
                var bytes = await ReadAsync(file);
                var document = ReadDocument(file.FileName, bytes, source);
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
        public IActionResult Template(string format = "json")
        {
            var key = (format ?? "json").Trim().ToLowerInvariant();
            var sample = new[] { SubscriberImportTabularWriter.TemplateRow() };
            switch (key)
            {
                case "csv":
                case "tsv":
                {
                    var bytes = SubscriberImportTabularWriter.Csv(sample);
                    return File(bytes, SubscriberImportTabularWriter.CsvContentType, "subscriber-import-template.csv");
                }
                case "xlsx":
                {
                    var bytes = SubscriberImportTabularWriter.Xlsx(sample, "Clients");
                    return File(bytes, SubscriberImportTabularWriter.XlsxContentType, "subscriber-import-template.xlsx");
                }
                case "json":
                    break;
                default:
                    return BadRequest(ApiResponse<string>.Fail("صيغة قالب غير معروفة: " + format + " — المطلوب json أو csv أو xlsx."));
            }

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
            var jsonBytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(json)).ToArray();
            return File(jsonBytes, "application/json; charset=utf-8", "subscriber-import-template.json");
        }

        /// <summary>
        /// تصديرُ المشتركينَ بصيغةٍ تُقرَأُ على المستوردِ نفسِه. الملفُّ لا يحوي كلمةَ مرورٍ
        /// (اللوحةُ تخزُنُ hash لا النصَّ)، والقيدُ الختاميُّ في اسمِه لا في داخلِه: مَن يفتحُهُ
        /// بعدَ شهرٍ يجبُ أن يرى أيَّ تصفيةٍ صُدِّرَ بها، لا أن يحسبَ نصفَ اللوحةِ كلَّها.
        /// </summary>
        [HttpGet("export")]
        public async Task<IActionResult> Export(string format = "csv", string batch = null, string status = null)
        {
            var key = (format ?? "csv").Trim().ToLowerInvariant();
            if (key != "csv" && key != "xlsx")
                return BadRequest(ApiResponse<string>.Fail("صيغة تصدير غير معروفة: " + format + " — المطلوب csv أو xlsx."));
            try
            {
                var rows = await _import.ExportRowsAsync(batch, status);
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm");
                // اسمُ الملفِ asciiٌّ محسوبٌ: تصفيةٌ تقرأُها من اسمِه بعدَ شهرٍ، لا وسومُ
                // غيرِ asciiٍّ تكسرُ ترويسةَ Content-Disposition عندَ بعضِ المتصفحات.
                var scope = Slug(batch, "batch") + Slug(status, "status");
                if (key == "xlsx")
                {
                    var bytes = SubscriberImportTabularWriter.Xlsx(rows, "Clients");
                    await _audit.Log("SubscriberExport", "SubscriberImportBatch", 0,
                        $"تصديرُ مشترِكينَ إلى xlsx{scope}: {rows.Count} صفاً، {bytes.Length} بايتاً، بلا كلمات مرور.");
                    return File(bytes, SubscriberImportTabularWriter.XlsxContentType, $"subscribers-{stamp}.xlsx");
                }
                var csv = SubscriberImportTabularWriter.Csv(rows);
                await _audit.Log("SubscriberExport", "SubscriberImportBatch", 0,
                    $"تصديرُ مشترِكينَ إلى csv{scope}: {rows.Count} صفاً، {csv.Length} بايتاً، بلا كلمات مرور.");
                return File(csv, SubscriberImportTabularWriter.CsvContentType, $"subscribers-{stamp}.csv");
            }
            catch (SubscriberImportException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Subscriber export failed");
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر بناء ملف التصدير؛ لم يُنزَّل شيء."));
            }
        }

        /// <summary>
        /// JSONُ يقرؤهُ محللُه، والجدولُ يقرؤهُ قارئُه — ولا تخمينٍ بمحتوىً بلا امتداد:
        /// ملفٌ يُبلَعُ في قارئٍ خاطئٍ يردُّ صفرَ أخطاءٍ على بياناتٍ خاطئة.
        /// </summary>
        private static SubscriberImportDocument ReadDocument(string fileName, byte[] bytes, string source)
        {
            var ext = Path.GetExtension(fileName ?? "").Trim().ToLowerInvariant();
            return ext == ".json"
                ? SubscriberImportParser.Parse(bytes)
                : SubscriberImportTabularParser.Parse(fileName, bytes, source);
        }

        /// <summary>وسمُ تصفيةٍ في اسمِ الملفِ: أحرفٌ لاتينيةٌ وأرقامٌ وحدَها، بطولٍ لا يتجاوزَ 24.</summary>
        private static string Slug(string value, string label)
        {
            var text = (value ?? "").Trim();
            if (string.IsNullOrEmpty(text) || text.Equals("all", StringComparison.OrdinalIgnoreCase)) return "";
            var kept = new string(text.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_').ToArray());
            if (kept.Length > 24) kept = kept[..24];
            return kept.Length == 0 ? "" : $"-{label}-{kept}";
        }

        private IActionResult ValidateFile(IFormFile file)
        {
            if (file == null || file.Length == 0)
                return BadRequest(ApiResponse<string>.Fail("ملف الاستيراد غير موجود أو فارغ."));
            if (file.Length > MaxBytes)
                return BadRequest(ApiResponse<string>.Fail("حجم الملف يتجاوز 20 ميغابايت؛ قسّمه على دفعات."));
            var ext = Path.GetExtension(file.FileName ?? "").Trim().ToLowerInvariant();
            if (ext == ".xls")
                return BadRequest(ApiResponse<string>.Fail("صيغة .xls القديمة غير مدعومة؛ احفظ الملف xlsx أو csv."));
            if (!AllowedExtensions.Contains(ext))
                return BadRequest(ApiResponse<string>.Fail(
                    "صيغة غير مدعومة" + (string.IsNullOrEmpty(ext) ? "" : ": " + ext) +
                    " — المدعوم json أو csv أو tsv أو xlsx. نزّل القالب من /subscriber-import/template?format=csv."));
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
