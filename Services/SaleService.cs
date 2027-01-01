using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    public class SaleService
    {
        private readonly AppDbContext _context;
        private readonly StockService _stock;
        private readonly BranchScopeService _branches;

        public SaleService(AppDbContext context, StockService stock, BranchScopeService branches)
        {
            _context = context;
            _stock = stock;
            _branches = branches;
        }

        /// <summary>
        /// سطرُ البيع له صاحبان لا واحد: عميلٌ إن كان للمشترى بطاقة، ورفٌّ يُصرف منه.
        /// بيعٌ لعميلٍ في مركزٍ جارٍ يُخفى، وبيعٌ خرج من رفٍّ جارٍ يُخفى؛ أما وقفةُ
        /// السوق بلا بطاقةٍ فتُحاسَب على الرفّ وحده — لا عميلَ هناك ليُخفى اسمُه.
        /// </summary>
        private async Task<IQueryable<Sale>> ScopedAsync(BranchScope scope)
        {
            var q = _branches.FilterOptionalClient(_context.Sales.AsNoTracking(), scope,
                s => s.ClientId);
            if (scope == null || scope.Unrestricted) return q;

            var myShelves = await _branches.VisibleWarehouseIdsAsync(scope);
            if (myShelves != null)
                q = q.Where(s => s.WarehouseId == null || myShelves.Contains(s.WarehouseId.Value));
            return q;
        }

        public async Task<object> GetAll(int page = 1, int pageSize = 20)
        {
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 20);

            var scope = await _branches.CurrentAsync();
            var query = await ScopedAsync(scope);

            var total = await query.CountAsync();
            var data = await query
                .OrderByDescending(s => s.Date)
                .ThenByDescending(s => s.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .Select(s => new
                {
                    s.Id,
                    s.ProductId,
                    ProductName = s.ProductName ?? s.Product.Name,
                    ModelNumber = s.ModelNumber ?? s.Product.ModelNumber,
                    s.Quantity,
                    s.UnitSellPrice,
                    s.Total,
                    s.ClientId,
                    ClientName = s.ClientName ?? (s.Client != null ? s.Client.FullName : null),
                    s.SerialNumber,
                    s.Date,
                    Currency = s.Currency == null || s.Currency == "" ? InvoiceCurrency.Base : s.Currency,
                    s.Notes,
                    s.WarehouseId
                })
                .ToListAsync();

            return new { total, page, pageSize, data };
        }

        public async Task<Sale> Sell(CreateSaleDto dto, int? userId = null)
        {
            if (dto.Quantity <= 0)
                throw new Exception("كمية البيع يجب أن تكون أكبر من صفر");

            var scope = await _branches.CurrentAsync();
            // وقفةُ السوق بلا بطاقةٍ بيعٌ مشروع، فلا يُطلب له عميل: الحارس هنا على
            // العميل المسمّى وحده، والرفّ هو من يقرّر ما إذا كان هذا البيع في مركزه.
            if (dto.ClientId.HasValue && dto.ClientId.Value > 0)
                await _branches.EnsureClientVisible(scope, dto.ClientId, "عملية البيع");
            var clientBranch = await _branches.ClientBranchAsync(dto.ClientId);
            dto.WarehouseId = await _branches.PickWarehouseAsync(scope, dto.WarehouseId, clientBranch);

            var product = await _context.Products.FindAsync(dto.ProductId);
            if (product == null) throw new Exception("المنتج غير موجود");
            if (!product.IsActive) throw new Exception("المنتج غير نشط");
            if (product.Quantity < dto.Quantity)
                throw new Exception($"الكمية المتوفرة غير كافية (المتوفر: {product.Quantity})");

            var unitPrice = dto.UnitSellPrice ?? product.SellPrice;
            var total = unitPrice * dto.Quantity;
            string clientName = dto.ClientName;

            if (dto.ClientId.HasValue)
            {
                var client = await _context.Clients.FindAsync(dto.ClientId.Value);
                if (client != null) clientName = client.FullName;
            }

            var sale = new Sale
            {
                ProductId = product.Id,
                ProductName = product.Name,
                ModelNumber = product.ModelNumber,
                Quantity = dto.Quantity,
                UnitSellPrice = unitPrice,
                Total = total,
                ClientId = dto.ClientId,
                ClientName = clientName,
                SerialNumber = dto.SerialNumber,
                Date = DateTime.Now,
                // رقمٌ بلا عملةٍ في هذا السجل يُقرأ ليرة، فتُجمع أرقامٌ لا تُجمع في
                // تقرير المشتريات: السطر يحمل عملةَ بطاقته.
                Currency = GoodsPricing.Effective(product.PriceCurrency),
                Notes = dto.Notes,
                WarehouseId = dto.WarehouseId,
                CreatedBy = userId
            };

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                _context.Sales.Add(sale);
                await _context.SaveChangesAsync();

                // الرفّ هو من يُحاسَب: بيعٌ من مستودعٍ فارغ يُرفض برسالةٍ عربية تقول أيّ
                // رفٍّ نقص، بدل خطأٍ عام لا يفرّق بين رفٍّ ممتلئ وبطاقةٍ صفر.
                await _stock.PostAsync(new StockPosting
                {
                    Product = product,
                    WarehouseId = dto.WarehouseId,
                    Direction = "Out",
                    Quantity = dto.Quantity,
                    ReferenceType = "Sale",
                    ReferenceId = sale.Id,
                    // ثمنُ الوحدةِ ما دفعَهُ البائعُ لا ما أخذَهُ: من كتبَ سعرَ المبيعِ في
                    // عمودِ التكلفةِ قرأَ رفّاً خرجَ بثمنِ شرائِهِ ربْحاً، فأرباحُ الفترةِ
                    // صارت هامشاً مكرَّراً وقيمةُ المخزونِ تُقيَمُ بسوقٍ لا برفٍّ. والبطاقةُ
                    // التي ثمنُها لم يُسجَّلْ تُترَكُ بلا رقمٍ، فلا يُملَأُ جهلٌ بصفرٍ.
                    UnitCost = product.CostPrice > 0m ? product.CostPrice : (decimal?)null,
                    CostCurrency = GoodsPricing.Effective(product.PriceCurrency),
                    Notes = $"بيع مباشر {(string.IsNullOrWhiteSpace(clientName) ? "" : $"إلى {clientName}")}",
                    UserId = userId,
                    EnforceAvailability = true,
                });
                await _context.SaveChangesAsync();

                await tx.CommitAsync();
                return sale;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }
    }
}