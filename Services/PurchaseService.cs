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
    public class PurchaseService
    {
        private readonly AppDbContext _context;
        private readonly StockService _stock;
        private readonly BranchScopeService _branches;
        private readonly CostProvenanceService _cost;

        public PurchaseService(AppDbContext context, StockService stock, BranchScopeService branches,
            CostProvenanceService cost)
        {
            _context = context;
            _stock = stock;
            _branches = branches;
            _cost = cost;
        }


        /// <summary>
        /// الشراء لا يملك عميلاً، صاحبه الرفُّ الذي استلم البضاعة: فاتورةٌ نزلت في رفٍّ
        /// لمركزٍ جارٍ مالٌ ومخزونٌ ليسا في يد هذا الموظّف، فلا تُعرض ولا تُعكس.
        /// الرفّ المشترك (الرئيسي) للجميع حتى تُقسم الأصول في #117.
        /// </summary>
        private async Task<IQueryable<Purchase>> ScopedAsync(BranchScope scope)
        {
            var q = _context.Purchases.AsNoTracking();
            if (scope == null || scope.Unrestricted) return q;

            var myShelves = await _branches.VisibleWarehouseIdsAsync(scope);
            if (myShelves != null)
                q = q.Where(p => p.WarehouseId == null || myShelves.Contains(p.WarehouseId.Value));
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
                .OrderByDescending(p => p.Date)
                .ThenByDescending(p => p.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .Select(p => new
                {
                    p.Id,
                    p.ProductId,
                    ProductName = p.ProductName ?? (p.Product != null ? p.Product.Name : ""),
                    ModelNumber = p.ModelNumber ?? (p.Product != null ? p.Product.ModelNumber : null),
                    p.Quantity,
                    p.CostPerUnit,
                    p.Total,
                    p.Supplier,
                    p.InvoiceNumber,
                    p.Date,
                    Currency = p.Currency == null || p.Currency == "" ? InvoiceCurrency.Base : p.Currency,
                    p.Notes,
                    p.WarehouseId
                })
                .ToListAsync();

            return new { total, page, pageSize, data };
        }

        public async Task<Purchase> Create(CreatePurchaseDto dto, int? userId = null)
        {
            if (dto.Quantity <= 0)
                throw new Exception("الكمية يجب أن تكون أكبر من صفر");

            if (dto.CostPerUnit < 0)
                throw new Exception("سعر الوحدة غير صالح");

            var scope = await _branches.CurrentAsync();
            dto.WarehouseId = await _branches.PickWarehouseAsync(scope, dto.WarehouseId, null);

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                Product product;
                var createdNewProduct = !dto.ProductId.HasValue || dto.ProductId.Value <= 0;

                if (!createdNewProduct)
                {
                    product = await _context.Products.FindAsync(dto.ProductId.Value);
                    if (product == null)
                        throw new Exception("المنتج غير موجود");
                }
                else
                {
                    // إنشاء منتج جديد إذا لم يُحدد ProductId
                    if (string.IsNullOrWhiteSpace(dto.ProductName))
                        throw new Exception("يجب تحديد منتج موجود أو إدخال اسم منتج جديد");

                    product = new Product
                    {
                        Name = dto.ProductName.Trim(),
                        ModelNumber = dto.ModelNumber?.Trim(),
                        CostPrice = dto.CostPerUnit,
                        SellPrice = dto.CostPerUnit * 1.3m,
                        // وُلدت البطاقة من عملية شراء: التكلفة والبيع يكتبهما الموظّف
                        // بالدولار، لا بليرةٍ تُقرأ لاحقاً على أنها دولار.
                        PriceCurrency = GoodsPricing.Default,
                        Quantity = 0,
                        IsActive = true,
                        CreatedAt = DateTime.Now
                    };

                    _context.Products.Add(product);
                    await _context.SaveChangesAsync();
                }

                var total = dto.CostPerUnit * dto.Quantity;

                var purchase = new Purchase
                {
                    ProductId = product.Id,
                    ProductName = product.Name,
                    ModelNumber = product.ModelNumber,
                    Quantity = dto.Quantity,
                    CostPerUnit = dto.CostPerUnit,
                    Total = total,
                    Supplier = dto.Supplier?.Trim(),
                    InvoiceNumber = dto.InvoiceNumber?.Trim(),
                    Date = DateTime.Now,
                    Currency = GoodsPricing.Effective(product.PriceCurrency),
                    Notes = dto.Notes,
                    WarehouseId = dto.WarehouseId,
                    CreatedBy = userId
                };

                // متوسط المرجّح لا سعر آخر فاتورة: يُحسب قبل زيادة الكمية لأن
                // product.Quantity هو الوزن القديم، وبعدها يصير الجمع مضاعفاً.
                // وهذهِ الشاشةُ لا تسألُ عن عملةٍ: رقمُها بعملةِ البطاقةِ التي وُسِمَ بها
                // السجلُّ أسفَلَهُ، فلا ترجمةَ لرقمٍ هو هو ولا سوقَ يُسأَلُ لهُ.
                if (dto.UpdateProductCostPrice)
                {
                    var costBefore = product.CostPrice;
                    var costBasis = AccountingService.ApplyReceiptCost(product, dto.Quantity, dto.CostPerUnit,
                        product.PriceCurrency, 1m);
                    // شاشةٌ لا تُلزِمُ برقمِ فاتورةٍ: اليقينُ دعوى ورقةٍ مسمّاةٍ لا دعوى
                    // مورِّدٍ معروفٍ، فاسمُ المورِّدِ يُذكَرُ شاهدَ سياقٍ وبلا رقمِ فاتورةٍ
                    // يبقى الرقمُ تقديريًّا يعملُ عليهِ الدفترُ ولا يُبنى عليهِ ربحٌ نهائيٌّ.
                    if (costBasis != CostWriteBasis.Rejected)
                    {
                        var document = string.IsNullOrWhiteSpace(dto.InvoiceNumber)
                            ? null : dto.InvoiceNumber.Trim();
                        var reference = CostProvenanceService.FirstNonBlank(document, dto.Supplier);
                        await _cost.RecordAsync(product, costBefore,
                            document == null ? CostConfidence.Estimated : CostConfidence.Confirmed,
                            "Purchase", reference, costBasis, userId,
                            note: $"شراءُ شاشةِ البطاقةِ {dto.Quantity:0.00###} من «{product.Name}»");
                    }
                }
                else if (createdNewProduct && product.CostPrice > 0m)
                {
                    // بطاقةٌ وُلدتْ من هذا الشراءِ ثمنُها رقمُ السطرِ، ولو لم يُمَسَّ
                    // الوعاءُ: «لا تُحدِّثِ التكلفةَ» على شاشةِ شراءٍ مادةً جديدةً تعني
                    // «الثمنُ هو ثمنُ الشراءِ»، وبلا شاهدٍ هنا تُقرَأُ البطاقةُ مجهولةً
                    // بينما مستندُها في نفسِ الطلبِ.
                    var document = string.IsNullOrWhiteSpace(dto.InvoiceNumber)
                        ? null : dto.InvoiceNumber.Trim();
                    var reference = CostProvenanceService.FirstNonBlank(document, dto.Supplier);
                    await _cost.RecordAsync(product, null,
                        document == null ? CostConfidence.Estimated : CostConfidence.Confirmed,
                        "Purchase", reference, CostWriteBasis.Direct, userId,
                        note: $"بطاقةٌ وُلدتْ من شراءٍ {dto.Quantity:0.00###} من «{product.Name}»");
                }

                _context.Purchases.Add(purchase);
                await _context.SaveChangesAsync();

                // الشراء يدخل من منفذين: البطاقة والسجل معاً بحركة واحدة، فلا يسبق
                // أحدهما الآخر ويظهر صدعٌ في لوحة الأرصدة.
                await _stock.PostAsync(new StockPosting
                {
                    Product = product,
                    WarehouseId = dto.WarehouseId,
                    Direction = "In",
                    Quantity = dto.Quantity,
                    ReferenceType = "Purchase",
                    ReferenceId = purchase.Id,
                    UnitCost = dto.CostPerUnit,
                    // سجلُّ المشترياتِ يسمّي عملةَ رقمِهِ: السطرُ وُلِدَ من بطاقةٍ عملتُها
                    // في «Currency»، والثمنُ المكتوبُ بها لا بسواها.
                    CostCurrency = purchase.Currency,
                    Notes = $"مشتريات من {(string.IsNullOrWhiteSpace(dto.Supplier) ? "مورّد غير مسمّى" : dto.Supplier.Trim())}",
                    UserId = userId,
                    EnforceAvailability = false,
                });
                await _context.SaveChangesAsync();

                await tx.CommitAsync();
                return purchase;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        public async Task<bool> Delete(int id, int? userId = null)
        {
            var purchase = await _context.Purchases
                .Include(p => p.Product)
                .FirstOrDefaultAsync(p => p.Id == id);

            if (purchase == null)
                return false;

            var scope = await _branches.CurrentAsync();
            if (purchase.WarehouseId.HasValue)
            {
                var shelfBranch = await _context.Warehouses.AsNoTracking()
                    .Where(w => w.Id == purchase.WarehouseId)
                    .Select(w => w.BranchId)
                    .FirstOrDefaultAsync();
                _branches.EnsureAssetVisible(scope, shelfBranch, "مستودع الشراء");
            }

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                decimal removed = 0;
                if (purchase.Product != null)
                {
                    // الحذف يعكس الحركة بحركةٍ مقابلة، ولا يمحُو سطر الوارد: السجل
                    // يروي أن الشراء ولى ثم لُغي، كما يُعكَس حركة الصندوق.
                    // الصادر قد لا يجد بضاعته في الرفّ الأصلي — مشتريات قديمة بيعت —
                    // فيُصرَف من المتاح، لأن البطاقة يجب أن تنقص بالقدر نفسه.
                    var created = await _stock.PostAsync(new StockPosting
                    {
                        Product = purchase.Product,
                        WarehouseId = purchase.WarehouseId,
                        Direction = "Out",
                        Quantity = purchase.Quantity,
                        ReferenceType = "PurchaseCancel",
                        ReferenceId = purchase.Id,
                        UnitCost = purchase.CostPerUnit,
                        // والعكسُ بعملةِ الأصلِ لا بعملةِ بطاقةٍ أُعيدَ تسعيرُها بعدَهُ.
                        CostCurrency = purchase.Currency,
                        Notes = $"إلغاء مشتريات {(string.IsNullOrWhiteSpace(purchase.Supplier) ? "" : purchase.Supplier)}",
                        UserId = userId,
                        EnforceAvailability = false,
                        DrainAnyWarehouse = true,
                    });
                    removed = StockService.QtyMoved(created);
                    // السجلُّ يحملُ عملتَهُ التي قُوِّمَ بها، والبطاقةُ قد تكونُ انتقلتْ
                    // إليها بعدَهُ: الليرةُ تُترجَمُ بسوقِ تاريخِ الشراءِ لا بسوقِ اليومِ،
                    // ولا يُطرَحُ رقمٌ غريبُ العملةِ في وعاءٍ لا يعلمُ ما يساويهِ.
                    if (removed > 0)
                    {
                        var liraPerUnit = await AccountingService.TranslationRateAsync(_context,
                            purchase.Currency, purchase.Product.PriceCurrency, null, purchase.Date);
                        var costBefore = purchase.Product.CostPrice;
                        var costBasis = AccountingService.ApplyRemovalCost(purchase.Product, removed, purchase.CostPerUnit,
                            purchase.Currency, liraPerUnit);
                        // حذفُ سطرِ شراءٍ يمسُّ البطاقةَ، واللمسُ يُشهَدُ عليهِ كالكتمِ:
                        // أيُّ رقمٍ بقيَ؟ ومَن أمرَ بالعكسِ؟ واليقينُ لا يرقى بالمحوِ.
                        if (costBasis != CostWriteBasis.Rejected)
                            await _cost.RecordAsync(purchase.Product, costBefore,
                                purchase.Product.CostConfidence, "Reversal",
                                CostProvenanceService.FirstNonBlank(purchase.InvoiceNumber, purchase.Supplier),
                                costBasis, userId,
                                note: $"عكسُ مشترياتٍ {removed:0.00###} من «{purchase.ProductName}»");
                    }

                }

                _context.Purchases.Remove(purchase);
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                return true;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }
    }
}
