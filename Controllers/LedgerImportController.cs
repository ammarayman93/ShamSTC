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
    /// <summary>
    /// جسر استيراد الدفاتر من نظام ShamTechPOS/LocalPOS القديم.
    /// المعاينة والتطبيق منفصلان عمداً: المعاينة لا تكتب شيئاً، والتطبيق لا يعمل إلا بعد
    /// confirm=true لأن محفظة قيد خاطئة تدخل دفتر أستاذ حياً.
    ///
    /// الحارسُ رمزٌ لا اسمُ وظيفةٍ: كانَ الصنفُ كلُّهُ «Admin» نصًّا، فلا شاشةَ صلاحياتٍ
    /// تسمّي البابَ ولا يدَ تُفتَحُ لهُ أو تُغلَقُ عنهُ قرارًا. اليومَ سياسةُ «Staff» تردُّ
    /// توكنَ بوابةِ العميلِ قبلَ الكتالوجِ، و«ledger.import» يحمي المعاينةَ والتطبيقَ
    /// والتنزيلَ و«ledger.import.undo» التراجعَ وحدَهُ — محوُ دفعةٍ من الدفترِ الحيِّ قرارٌ
    /// أوسعُ من إضافةِ سطرٍ، فلا يُمنَحُ بالتبعةِ. لا قالبَ يحملُ الرمزَيْنِ، فالأبوابُ
    /// للإدارةِ وحدَها كما كانتْ حرفيًّا، ومن تُعطِه «ledger.import» فقد أعطيتهُ ما كانتْ
    /// تُعطيه «Admin» وحدَها قبلَهُ (التكافؤُ مقصوصٌ في «RoleListRatchetTests» و
    /// «ConvertedDoorParityTests»)، ومن أرادَ المنحَ لمن ليسَ إدارةً منحَهُ من الشاشةِ.
    /// </summary>
    [ApiController]
    [Route("api/ledger-import")]
    [Authorize(Policy = "Staff")]
    // الحارسُ على كلِّ بابٍ وحدَهُ لا على الصنفِ: التراجعُ يرمزُهُ الخاصُّ، فلو رفعَهُ
    // صنفٌ لكانَ «ledger.import.undo» تبعيَّةً لا قرارًا.
    public class LedgerImportController : ControllerBase
    {
        private const long MaxBytes = 20L * 1024 * 1024;
        private static readonly string[] AllowedExtensions = { ".csv", ".tsv", ".txt", ".xlsx", ".json" };

        private readonly LedgerImportService _import;

        public LedgerImportController(LedgerImportService import)
        {
            _import = import;
        }

        private string UserName => User.Identity?.Name ?? "unknown";

        /// <summary>معاينة بلا كتابة: كم قيداً سيُضاف، وكل خطأ في الملف بسطره.</summary>
        [HttpPost("preview")]
        [HasPermission("ledger.import")]
        public async Task<IActionResult> Preview(IFormFile file, IFormFile accounts,
            [FromQuery] string batch, [FromQuery] bool createMissingAccounts = false)
        {
            var failure = ValidateFile(file);
            if (failure != null) return failure;

            try
            {
                var document = await ReadDocumentAsync(file, accounts);
                var plan = await _import.AnalyzeAsync(document, batch, createMissingAccounts);
                return Ok(ApiResponse<LedgerImportPlan>.Ok(plan,
                    plan.CanApply ? "المعاينة سليمة — جاهز للتطبيق." : "المعاينة وجدت موانع قبل أي كتابة."));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail("تعذّر قراءة الملف: " + ex.Message));
            }
        }

        /// <summary>تطبيق الدفعة: قيود جديدة فقط، وما استُورد سابقاً يُتخطّى.</summary>
        [HttpPost("apply")]
        [HasPermission("ledger.import")]
        public async Task<IActionResult> Apply(IFormFile file, IFormFile accounts,
            [FromQuery] string batch, [FromQuery] bool createMissingAccounts = false,
            [FromQuery] bool confirm = false)
        {
            if (!confirm)
                return BadRequest(ApiResponse<string>.Fail(
                    "التطبيق يحتاج confirm=true — الاستيراد يضيف قيوداً حقيقية ويعيد احتساب أرصدة الدليل."));

            var failure = ValidateFile(file);
            if (failure != null) return failure;

            try
            {
                var document = await ReadDocumentAsync(file, accounts);
                var result = await _import.ApplyAsync(document, batch, createMissingAccounts, UserName);
                return Ok(ApiResponse<LedgerImportResult>.Ok(result,
                    $"استُورد {result.CreatedEntries} قيداً ({result.CreatedLines} سطراً) وتُخطّي {result.SkippedExisting}."));
            }
            catch (LedgerImportException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse<string>.Fail("فشل الاستيراد وتراجع كله: " + ex.Message));
            }
        }

        /// <summary>تراجع دفعة كاملة بمعرّفها، ثم إعادة احتساب الأرصدة.</summary>
        [HttpPost("undo")]
        [HasPermission("ledger.import.undo")]
        public async Task<IActionResult> Undo([FromQuery] string batch, [FromQuery] bool confirm = false)
        {
            if (!confirm)
                return BadRequest(ApiResponse<string>.Fail(
                    "التراجع يحتاج confirm=true — سيحذف كل قيود هذه الدفعة من دفتر الأستاذ."));

            try
            {
                var result = await _import.UndoAsync(batch, UserName);
                if (result.DeletedEntries == 0)
                    return Ok(ApiResponse<LedgerImportResult>.Ok(result, "لا قيود لهذه الدفعة — لم يُحذف شيء."));
                return Ok(ApiResponse<LedgerImportResult>.Ok(result,
                    $"حُذفت {result.DeletedEntries} قيداً من دفعة {batch} وأُعيد احتساب الأرصدة."));
            }
            catch (LedgerImportException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse<string>.Fail("فشل التراجع وتراجع كله: " + ex.Message));
            }
        }

        /// <summary>ملف نموذج يشرح الصيغة بأربعة قيود متوازنة، منه ما يُرفع مباشرة للتجربة.</summary>
        [HttpGet("template")]
        [HasPermission("ledger.import")]
        public IActionResult Template()
        {
            var csv = new StringBuilder();
            csv.AppendLine("ref,date,description,account,debit,credit");
            csv.AppendLine("OPEN-001,2026-01-01,أرصدة افتتاحية,1101,250000,0");
            csv.AppendLine("OPEN-001,2026-01-01,أرصدة افتتاحية,3101,0,250000");
            csv.AppendLine("INV-1001,2026-01-05,فاتورة اشتراك,1401,22000,0");
            csv.AppendLine("INV-1001,2026-01-05,فاتورة اشتراك,4103,0,22000");
            csv.AppendLine("PAY-2001,2026-01-07,تحصيل نقدي,1101,22000,0");
            csv.AppendLine("PAY-2001,2026-01-07,تحصيل نقدي,1401,0,22000");
            csv.AppendLine("EXP-3001,2026-01-09,إيجار مركز,5201,60000,0");
            csv.AppendLine("EXP-3001,2026-01-09,إيجار مركز,1101,0,60000");

            // BOM لازم: بدونها يفتح Excel العربي على أنها cp1256 فيعيد تصديره محروفاً.
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
            return File(bytes, "text/csv; charset=utf-8", "ledger-import-template.csv");
        }

        // ============================ مساعدات ============================

        private IActionResult ValidateFile(IFormFile file)
        {
            if (file == null || file.Length == 0)
                return BadRequest(ApiResponse<string>.Fail("الملف غير موجود أو فارغ"));
            if (file.Length > MaxBytes)
                return BadRequest(ApiResponse<string>.Fail(
                    $"حجم الملف {file.Length / 1024 / 1024} ميغابايت، والسقف 20 — قسّم الدفاتر على دفعات."));

            var ext = Path.GetExtension(file.FileName ?? "").ToLowerInvariant();
            if (!AllowedExtensions.Contains(ext))
                return BadRequest(ApiResponse<string>.Fail(
                    "صيغة غير مدعومة: " + ext + " — المدعوم csv أو tsv أو xlsx أو json."));
            return null;
        }

        private static async Task<LedgerImportDocument> ReadDocumentAsync(IFormFile file, IFormFile accounts)
        {
            var document = LedgerImportParser.Parse(file.FileName, await ReadAsync(file));
            if (accounts != null && accounts.Length > 0)
            {
                using var accountStream = await ReadAsync(accounts);
                document.Accounts.AddRange(LedgerImportParser.ParseAccounts(accounts.FileName, accountStream));
            }
            document.IndexAccounts();
            return document;
        }

        private static async Task<MemoryStream> ReadAsync(IFormFile file)
        {
            var stream = new MemoryStream((int)Math.Min(file.Length, MaxBytes));
            // IFormFile غير قابلة للتفكيك غير المتزامن، والملكية تبقى لـ MVC: النسخ فقط.
            await file.CopyToAsync(stream);
            stream.Position = 0;
            return stream;
        }
    }
}
