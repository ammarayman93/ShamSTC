using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    public class ProductService
    {
        private readonly AppDbContext _context;
        private readonly StockService _stock;
        // شاشةُ المنتجاتِ القديمةُ تكتبُ في نفسِ البطاقةِ التي تكتبُ فيها شاشةُ الموادِ،
        // فبابُ الشاهدِ واحدٌ: رقمٌ يُبدَّلُ من هنا يُذكَرُ أنَّ يدًا كتبَتْهُ ولا مستندَ.
        private readonly CostProvenanceService _cost;

        public ProductService(AppDbContext context, StockService stock, CostProvenanceService cost)
        {
            _context = context;
            _stock = stock;
            _cost = cost;
        }

        public async Task<object> GetAll(string search = null, int page = 1, int pageSize = 20)
        {
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 20);

            var query = _context.Products.AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(p =>
                    p.Name.Contains(search) ||
                    p.ModelNumber.Contains(search) ||
                    (p.SerialNumber != null && p.SerialNumber.Contains(search)));
            }

            var total = await query.CountAsync();

            var data = await query
                .OrderByDescending(p => p.CreatedAt)
                .ThenByDescending(p => p.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .Select(p => new
                {
                    p.Id,
                    p.Name,
                    p.ModelNumber,
                    p.SerialNumber,
                    p.CostPrice,
                    // اليقينُ يُقرَأُ كما هوَ: الفراغُ مجهولٌ لا مؤكدةٌ، والشاشةُ لا
                    // تُختَرعُ لبطاقةٍ قديمةٍ يقيناً لم تدّعیهِ.
                    CostConfidence = p.CostConfidence == "Confirmed" || p.CostConfidence == "Estimated" ? p.CostConfidence : "Unknown",
                    p.CostBasis,
                    p.SellPrice,
                    // لا عملةً محفوظة = سعرٌ قديم بالليرة (عبارةٌ تُرجم في SQL).
                    PriceCurrency = p.PriceCurrency == null || p.PriceCurrency == "" ? InvoiceCurrency.Base : p.PriceCurrency,
                    // الشاشةُ لا تُسعِّرُ ليرةً، لكنَّ وسمَ بطاقةِ الموادِ يخبرُها أنَّ
                    // الليرةَ المعروضةَ يدٌ كتبَتها لا السوقُ.
                    p.PriceManualOverride,
                    p.Quantity,
                    p.Description,
                    p.MinStockAlert,
                    p.IsActive,
                    p.CreatedAt,
                    // الصورة نفسها لا تُسحب في القائمة (انظر MaterialDto.HasImage):
                    // تُطلب لكل صفّ من /api/materials/{id}/image عند ظهوره على الشاشة.
                    HasImage = p.Image != null && p.Image != "",
                    IsLowStock = p.Quantity <= (p.MinStockAlert ?? 5)
                })
                .ToListAsync();

            return new { total, page, pageSize, data };
        }

        public async Task<Product> GetById(int id)
        {
            return await _context.Products.FindAsync(id);
        }

        public async Task<Product> Create(CreateProductDto dto, int? userId = null)
        {
            if (string.IsNullOrWhiteSpace(dto.Name))
                throw new Exception("اسم المنتج مطلوب");

            var product = new Product
            {
                Name = dto.Name.Trim(),
                ModelNumber = dto.ModelNumber?.Trim(),
                SerialNumber = dto.SerialNumber?.Trim(),
                CostPrice = dto.CostPrice,
                SellPrice = dto.SellPrice,
                // شاشةُ المنتجات القديمة تكتب في نفس البطاقة التي تكتبها شاشة المواد:
                // عملةُ السعر واحدةٌ في المسارين، وإلا قرأ كلُّ شاشةٍ الرقم بلغة.
                PriceCurrency = GoodsPricing.Default,
                Quantity = dto.Quantity,
                Description = dto.Description,
                MinStockAlert = dto.MinStockAlert ?? 5,
                IsActive = true,
                CreatedAt = DateTime.Now
            };

            _context.Products.Add(product);
            await _context.SaveChangesAsync();

            // رقمٌ كُتِبَ على شاشةٍ لا تسألُ عن مستندٍ: يدٌ شهدتْ لهُ لا ورقةٌ، فهوَ
            // تقديرٌ يُعمَلُ عليهِ ولا يُبنى عليهِ ربحٌ نهائيٌّ. صفرُ البطاقةِ لا يُسمّى
            // تكلفةً إطلاقاً — الجهلُ يُعلَنُ ولا يُمَّلُ رقماً.
            if (product.CostPrice > 0m)
                await _cost.RecordAsync(product, null, CostConfidence.Estimated, "Manual", null,
                    CostWriteBasis.Direct, userId, note: "بطاقةُ منتجٍ جديدةٌ من شاشةِ المنتجاتِ");

            // شاشة المنتجات القديمة تكتب الكمية في البطاقة: التوزيع يُبنى لها حركةٌ
            // افتتاحية بدل أن يبقى الرقم بلا مصدر، فتصدُق القاعدة في المسارين.
            await _stock.AlignToAsync(product, null, "Opening", "رصيد افتتاحي عند إنشاء البطاقة", null);
            await _context.SaveChangesAsync();
            return product;
        }

        public async Task<Product> Update(int id, UpdateProductDto dto, int? userId = null)
        {
            var product = await _context.Products.FindAsync(id);
            if (product == null)
                throw new Exception("المنتج غير موجود");

            if (!string.IsNullOrWhiteSpace(dto.Name))
                product.Name = dto.Name.Trim();

            if (dto.ModelNumber != null)
                product.ModelNumber = dto.ModelNumber.Trim();

            if (dto.SerialNumber != null)
                product.SerialNumber = dto.SerialNumber.Trim();

            // هذه الشاشةُ لا تسألُ عن الليرةِ ولا تكتبُها: رقمُها بعملةِ البطاقةِ. فلو
            // بقي وسمُ شاشةِ الموادِ بعدَ عددٍ جديدٍ لقرأتِ البطاقةُ يدًا لم تكتبْها هنا،
            // والوسمُ خبرٌ عن أصلِ الرقمِ لا زينةٌ على الشاشةِ.
            var repriced = (dto.CostPrice.HasValue && dto.CostPrice.Value != product.CostPrice) ||
                dto.SellPrice != product.SellPrice;

            var costBefore = product.CostPrice;
            if (dto.CostPrice.HasValue)
                product.CostPrice = dto.CostPrice.Value;

            product.SellPrice = dto.SellPrice;
            if (repriced) product.PriceManualOverride = false;
            product.Description = dto.Description ?? product.Description;

            if (dto.MinStockAlert.HasValue)
                product.MinStockAlert = dto.MinStockAlert;

            if (dto.IsActive.HasValue)
                product.IsActive = dto.IsActive.Value;

            // شاشةٌ لا تسألُ عن ورقةٍ: رقمٌ تبدَّلَ من هنا لا يرثُ يقينَ ما قبلَهُ، لأنَّ
            // اليقينَ صفةُ المستندِ لا صفةُ الشاشةِ — فتُحدُّهُ القاعدةُ إلى التقديرِ.
            if (product.CostPrice != costBefore)
                await _cost.RecordAsync(product, costBefore, product.CostConfidence, "Manual", null,
                    CostWriteBasis.Direct, userId, note: "تعديلُ شاشةِ المنتجاتِ");

            product.UpdatedAt = DateTime.Now;

            await _context.SaveChangesAsync();
            return product;
        }

        public async Task<bool> Delete(int id)
        {
            var product = await _context.Products.FindAsync(id);
            if (product == null) return false;

            // منع الحذف إذا كان عليه حركات
            // السجل لا يُمحى بفعل جانبي (Restrict)، فمادةٌ لها حركة تُعطَّل بدل حذفٍ
            // كانسينتهي بحاجز مفتاح أجنبي على شاشة الموظف. وسجلُّ ثمنِ الشراءِ وخطُّ
            // الجردِ مقيَّدانِ بنفسِ الحاجزِ في المخططِ: الشاهدُ لا يُمحى لأنَّ البطاقةَ أُغلقت.
            var hasPurchases = await _context.Purchases.AnyAsync(p => p.ProductId == id);
            var hasSales = await _context.Sales.AnyAsync(s => s.ProductId == id);
            var hasMoves = await _context.MaterialMovements.AnyAsync(m => m.ProductId == id);
            var hasWitness = await _context.CostChangeEntries.AnyAsync(e => e.ProductId == id)
                             || await _context.StockCountLines.AnyAsync(l => l.ProductId == id);

            if (hasPurchases || hasSales || hasMoves || hasWitness)
            {
                // بدلاً من الحذف نعطله
                product.IsActive = false;
                product.UpdatedAt = DateTime.Now;
                await _context.SaveChangesAsync();
                return true;
            }

            _context.Products.Remove(product);
            await _context.SaveChangesAsync();
            return true;
        }
    }
}