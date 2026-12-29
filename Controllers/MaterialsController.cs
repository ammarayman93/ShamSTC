using System;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/materials")]
    [Authorize(Policy = "Staff")]
    public class MaterialsController : ControllerBase
    {
        private readonly MaterialService _service;
        private readonly PosImportService _posImport;

        public MaterialsController(MaterialService service, PosImportService posImport)
        {
            _service = service;
            _posImport = posImport;
        }

        // سجل الحركة يعرف من فتح الرفّ، لا من افتحه النظام باسمه.
        private int? UserId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        // بطاقةُ المادة رقمٌ واحد للشركة (Products.Quantity)، والرفُّ هو ذو المركز:
        // بلا warehouseId القائمةُ على مستوى الشركة كما كانت، وحين يُطلب رفٌّ بعينه
        // تُقرأ كمياتُها من ProductStocks المرئية — والحارسُ نفسه الذي يحرس لوحة
        // المخزون، فالسؤال «ماذا على رفّ الجار» يُجاب في مكانٍ واحد لا في اثنين.
        // الحركةُ والتسويةُ على الرفِّ محروسةٌ هنا.
        [HttpGet]
        public async Task<IActionResult> GetAll(
            [FromQuery] string search = null,
            [FromQuery] string category = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20,
            [FromQuery] int? warehouseId = null,
            [FromQuery] bool lowOnly = false)
        {
            var result = await _service.GetAll(search, category, page, pageSize, warehouseId, lowOnly);
            return Ok(ApiResponse<object>.Ok(result));
        }

        [HttpGet("low-stock")]
        public async Task<IActionResult> GetLowStock()
        {
            var list = await _service.GetLowStock();
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpGet("categories")]
        public async Task<IActionResult> GetCategories()
        {
            var list = await _service.GetCategories();
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(int id)
        {
            var item = await _service.GetById(id);
            if (item == null)
                return NotFound(ApiResponse<string>.Fail("المادة غير موجودة"));
            return Ok(ApiResponse<object>.Ok(item));
        }

        /// <summary>
        /// بايتات الصورة وحدها للمصغّرات في قوائم المخزون. المسار خلف نفس سياسة
        /// الموظفين، والصورة نفسها تصل كاملة في البطاقة (GET /api/materials/{id}).
        /// البصمة تُرسل مع الجواب: المتصفح الذي يسأل بعد ساعةٍ لا تنزل عليه
        /// البايتات من جديد، ونقطة البيع مفتوحة النهار كلّه تُعيد رسم الرفّ مراراً.
        /// </summary>
        [HttpGet("{id:int}/image")]
        public async Task<IActionResult> GetImage(int id)
        {
            var image = await _service.GetImage(id);
            if (image == null) return NotFound();

            var bytes = image.Value.Bytes;
            var etag = "\"" + Convert.ToHexString(SHA256.HashData(bytes).AsSpan(0, 16)) + "\"";
            Response.Headers["Cache-Control"] = "private, max-age=3600";
            Response.Headers["ETag"] = etag;
            if (Request.Headers.IfNoneMatch == etag) return StatusCode(StatusCodes.Status304NotModified);

            return File(bytes, image.Value.ContentType);
        }

        /// <summary>
        /// باركود المادة: يعيد المسجَّل، ويولّد EAN-13 داخليّاً إن غاب. force=true
        /// يعيد التوليد بعد ضياع الملصقة؛ الرقم مبنيٌّ على معرّف المادة فلا يتغيّر.
        /// </summary>
        [HttpPost("{id:int}/barcode")]
        public async Task<IActionResult> AssignBarcode(int id, [FromQuery] bool force = false)
        {
            try
            {
                var result = await _service.AssignBarcodeAsync(id, force);
                if (result == null)
                    return NotFound(ApiResponse<string>.Fail("المادة غير موجودة"));
                return Ok(ApiResponse<object>.Ok(result));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// مسح الباركود عند البيع: مطابقة تامّة لرقم الباركود أو لرمز المادة.
        /// لا احتواء — ماسحٌ مبتورٌ يضيف بنداً لم يُقصد قبل أن يراه الموظّف.
        /// </summary>
        [HttpGet("by-barcode/{code}")]
        public async Task<IActionResult> ByBarcode(string code)
        {
            var item = await _service.FindByScanAsync(code);
            if (item == null)
                return NotFound(ApiResponse<string>.Fail($"لا مادة بالباركود أو الرمز «{code}»"));
            return Ok(ApiResponse<object>.Ok(item));
        }

        /// <summary>
        /// استيراد المواد من ملف ShamTechPOS (local_pos.db أو نسخة احتياطية منه).
        /// apply=false معاينة فقط: لا تلمس قاعدة لا تعرف شكلها. والتطبيق نفسه لا يمس
        /// المواد الموجودة إلا بصريح updateMatched، لأن الأرقام قد تكون بيعت وشُرِيَت
        /// على المنصة بعد النسخة.
        /// </summary>
        [HttpPost("pos-import")]
        [Authorize(Roles = "Admin,Accountant")]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(PosImportService.MaxFileBytes + 1024 * 1024)]
        [RequestFormLimits(MultipartBodyLengthLimit = PosImportService.MaxFileBytes + 1024 * 1024)]
        public async Task<IActionResult> PosImport(IFormFile file,
            [FromQuery] bool apply = false, [FromQuery] bool updateMatched = false)
        {
            if (file == null || file.Length == 0)
                return BadRequest(ApiResponse<string>.Fail("أرفق ملف قاعدة ShamTechPOS (local_pos.db)"));

            var name = System.IO.Path.GetFileName(file.FileName);
            PosImportResult result;
            await using (var stream = file.OpenReadStream())
                result = await _posImport.ImportAsync(stream, name, apply, updateMatched, UserId);

            if (!result.Ok)
                return BadRequest(ApiResponse<string>.Fail(result.Error));

            if (!apply)
                return Ok(ApiResponse<PosImportResult>.Ok(result,
                    $"معاينة: {result.WillCreate} مادة جديدة، {result.WillUpdate} قابلة للتحديث، {result.Skipped} متجاهَلة"));

            return Ok(ApiResponse<PosImportResult>.Ok(result,
                $"تم الاستيراد: {result.Created} مادة جديدة، {result.Updated} محدّثة، {result.ImagesWritten} صورة"));
        }

        [HttpPost]
        [Authorize(Roles = "Admin,Accountant,Employee")]
        public async Task<IActionResult> Create([FromBody] CreateMaterialDto dto)
        {
            try
            {
                var item = await _service.Create(dto, UserId);
                return Ok(ApiResponse<object>.Ok(item, "تم إنشاء بطاقة المادة"));
            }
            // رفضُ المركزِ 403 «لا إذن» لا 400 «لا فهم»: الواجهةُ تفرّق بينهما.
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("{id}")]
        [Authorize(Roles = "Admin,Accountant")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateMaterialDto dto)
        {
            try
            {
                var item = await _service.Update(id, dto, UserId);
                if (item == null)
                    return NotFound(ApiResponse<string>.Fail("المادة غير موجودة"));
                return Ok(ApiResponse<object>.Ok(item, "تم التحديث"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/adjust-stock")]
        [HasPermission("stock.adjust")]
        public async Task<IActionResult> AdjustStock(int id, [FromBody] AdjustStockDto dto)
        {
            try
            {
                var item = await _service.AdjustStock(id, dto, UserId);
                if (item == null)
                    return NotFound(ApiResponse<string>.Fail("المادة غير موجودة"));
                return Ok(ApiResponse<object>.Ok(item, "تم تعديل الكمية"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Delete(int id)
        {
            var ok = await _service.Delete(id);
            if (!ok)
                return NotFound(ApiResponse<string>.Fail("المادة غير موجودة"));
            return Ok(ApiResponse<string>.Ok("تم الحذف / التعطيل"));
        }
    }
}
