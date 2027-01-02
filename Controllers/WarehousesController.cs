using System;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// بطاقات المستودعات. الرفوف وحدها بلا معنى بلا سجل حركة، لذلك تُقرأ الأرصدة
    /// من /api/stock ولا تُكتب هنا إطلاقاً — لا يوجد «تعديل رصيد» في هذه الشاشة.
    /// </summary>
    [ApiController]
    [Route("api/warehouses")]
    [Authorize(Policy = "Staff")]
    public class WarehousesController : ControllerBase
    {
        private readonly StockService _stock;
        private readonly AuditService _audit;

        public WarehousesController(StockService stock, AuditService audit)
        {
            _stock = stock;
            _audit = audit;
        }

        private int? CurrentUserId
        {
            get
            {
                var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(id, out var n) ? n : null;
            }
        }

        [HttpGet]
        [Authorize(Roles = "Admin,Accountant,Employee,SalesPerson,Support")]
        public async Task<IActionResult> GetAll()
        {
            var list = await _stock.GetWarehousesAsync();
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpPost]
        [HasPermission("warehouses.manage")]
        public async Task<IActionResult> Create([FromBody] CreateWarehouseDto dto)
        {
            try
            {
                var wh = await _stock.CreateWarehouseAsync(dto);
                await _audit.Log("CreateWarehouse", "Warehouse", wh.Id, $"مستودع جديد: {wh.Name} ({wh.Code})");
                return Ok(ApiResponse<WarehouseDto>.Ok(wh, "تم إنشاء المستودع"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("{id}")]
        [HasPermission("warehouses.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateWarehouseDto dto)
        {
            try
            {
                var wh = await _stock.UpdateWarehouseAsync(id, dto);
                if (wh == null)
                    return NotFound(ApiResponse<string>.Fail("المستودع غير موجود"));

                await _audit.Log("UpdateWarehouse", "Warehouse", id,
                    $"تعديل بيانات المستودع «{wh.Name}»" + (wh.IsActive ? "" : " — أُعطِّل"));
                return Ok(ApiResponse<WarehouseDto>.Ok(wh, "تم التحديث"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// الحذف إن لم يترك أثراً، والتعطيل إن كانت له حركة. مستودعٌ لهُ وثائقٌ
        /// تشير إليه لا يُمحى: سجل الحركة لا يُبنى على مرجعٍ مفقود.
        /// </summary>
        [HttpDelete("{id}")]
        [HasPermission("warehouses.delete")]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                var outcome = await _stock.DeleteWarehouseAsync(id);
                if (outcome == null)
                    return NotFound(ApiResponse<string>.Fail("المستودع غير موجود"));

                await _audit.Log(outcome == "deleted" ? "DeleteWarehouse" : "DisableWarehouse",
                    "Warehouse", id, outcome == "deleted" ? "حُذف المستودع" : "عُطِّل المستودع لوجود حركةٍ سابقة");

                return Ok(ApiResponse<string>.Ok(null,
                    outcome == "deleted" ? "تم حذف المستودع" : "المستودع له سجل حركة، فعُطِّل بدل الحذف"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
