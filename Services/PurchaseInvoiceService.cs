using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    public class PurchaseInvoiceService
    {
        private readonly AppDbContext _context;
        private readonly CashBoxService _cashBoxes;
        private readonly StockService _stock;
        private readonly AccountingService _accounting;
        private readonly ILogger<PurchaseInvoiceService> _logger;
        private readonly BranchScopeService _branches;

        public PurchaseInvoiceService(AppDbContext context, CashBoxService cashBoxes,
            StockService stock, AccountingService accounting, ILogger<PurchaseInvoiceService> logger,
            BranchScopeService branches)
        {
            _context = context;
            _cashBoxes = cashBoxes;
            _stock = stock;
            _accounting = accounting;
            _logger = logger;
            _branches = branches;
        }

        public async Task<object> GetAll(string search = null, int page = 1, int pageSize = 20, int? branchId = null)
        {
            var scope = await _branches.CurrentAsync();
            var q = _branches.Filter(_context.PurchaseInvoices, scope, i => i.BranchId)
                .Include(i => i.CashBox)
                .Include(i => i.Items)
                .AsQueryable();

            if (branchId.HasValue && branchId.Value > 0)
            {
                if (!scope.Sees(branchId))
                    throw new BranchScopeException("هذا الفرع خارج مراكزك المصرّح بها");
                q = q.Where(i => i.BranchId == branchId.Value);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                q = q.Where(i =>
                    i.InvoiceNumber.Contains(search) ||
                    i.SupplierName.Contains(search));
            }

            var total = await q.CountAsync();
            var data = await q
                .OrderByDescending(i => i.Date)
                .ThenByDescending(i => i.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(i => new PurchaseInvoiceListDto
                {
                    Id = i.Id,
                    InvoiceNumber = i.InvoiceNumber,
                    SupplierName = i.SupplierName,
                    Date = i.Date,
                    Total = i.Total,
                    PaidAmount = i.PaidAmount,
                    PaymentStatus = i.PaymentStatus,
                    Currency = i.Currency,
                    ExchangeRate = i.ExchangeRate,
                    TotalBase = i.TotalBase,
                    PaymentChannel = i.PaymentChannel,
                    CashBoxName = i.CashBox != null ? i.CashBox.Name : null,
                    BranchId = i.BranchId,
                    ItemsCount = i.Items.Count
                })
                .ToListAsync();

            return new { data, total, page, pageSize };
        }

        public async Task<PurchaseInvoiceDetailDto> GetById(int id)
        {
            var scope = await _branches.CurrentAsync();
            var i = await _context.PurchaseInvoices
                .Include(x => x.CashBox)
                .Include(x => x.Warehouse)
                .Include(x => x.Items)
                .FirstOrDefaultAsync(x => x.Id == id);
            if (i == null) return null;
            _branches.EnsureVisible(scope, i.BranchId, "فاتورة المشتريات");
            return MapDetail(i);
        }

        public async Task<PurchaseInvoiceDetailDto> Create(CreatePurchaseInvoiceDto dto, int? userId)
        {
            if (dto.Items == null || dto.Items.Count == 0)
                throw new Exception("يجب إضافة بند واحد على الأقل");

            var scope = await _branches.CurrentAsync();
            // الشراء يُختم بفرع الموظّف لا بفرع مورّدٍ لا وجود له في النظام: البضاعة
            // تدخل رفّاً في مركز، والمركز هو من دفع.
            int? branchId = await _branches.StampAsync(scope, dto.BranchId,
                cashBoxId: dto.CashBoxId, warehouseId: dto.WarehouseId);
            var warehouseId = await _branches.PickWarehouseAsync(scope, dto.WarehouseId, branchId);

            // معرّف الفاتورة المحفوظة يُقرأ بعد التزام المعاملة لا داخلها.
            int savedId;

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var invoiceNumber = string.IsNullOrWhiteSpace(dto.InvoiceNumber)
                    ? await GenerateNumber()
                    : dto.InvoiceNumber.Trim();

                if (await _context.PurchaseInvoices.AnyAsync(x => x.InvoiceNumber == invoiceNumber))
                    throw new Exception("رقم الفاتورة موجود مسبقاً");

                var items = new List<PurchaseInvoiceItem>();
                decimal subTotal = 0;
                var products = await LoadProductsAsync(dto.Items.Select(l => l.ProductId));
                var received = new List<MaterialMovement>();

                foreach (var line in dto.Items)
                {
                    if (!products.TryGetValue(line.ProductId, out var product))
                        throw new Exception($"المادة رقم {line.ProductId} غير موجودة");
                    // نفس حاجز المبيعات: الشراء لمادة معطّلة يعني أن التعطيل كان قراراً
                    // خاطئاً أو البند أُدخل بالخطأ — كليهما يُصحَّح بالتفعيل لا بالتجاوز.
                    if (!product.IsActive)
                        throw new Exception($"المادة «{product.Name}» معطّلة — أعِد تفعيلها من بطاقة المادة إن كنت تقصد شراءها");

                    var lineTotal = Math.Round(line.Quantity * line.UnitCost, 2);
                    subTotal += lineTotal;

                    items.Add(new PurchaseInvoiceItem
                    {
                        ProductId = product.Id,
                        ProductName = product.Name,
                        ProductCode = product.Code,
                        Quantity = line.Quantity,
                        UnitCost = line.UnitCost,
                        LineTotal = lineTotal
                    });

                    // زيادة المخزون
                    var qtyInt = (int)Math.Round(line.Quantity);

                    // المتوسط المرجّح يُحسب قبل زيادة الكمية: product.Quantity هو الوزن
                    // القديم، وبعدها يصير الجمع مضاعفاً والوسط مائلاً.
                    AccountingService.ApplyReceiptCost(product, qtyInt, line.UnitCost);

                    received.AddRange(await _stock.PostAsync(new StockPosting
                    {
                        Product = product,
                        WarehouseId = warehouseId,
                        Direction = "In",
                        Quantity = qtyInt,
                        ReferenceType = "PurchaseInvoice",
                        UnitCost = line.UnitCost,
                        Notes = $"بند فاتورة مشتريات {dto.SupplierName?.Trim()}",
                        UserId = userId,
                        EnforceAvailability = false,
                    }));

                    // سجل Purchase القديم للتوافق مع الشاشات القديمة
                    _context.Purchases.Add(new Purchase
                    {
                        ProductId = product.Id,
                        ProductName = product.Name,
                        ModelNumber = product.ModelNumber,
                        Quantity = qtyInt,
                        CostPerUnit = line.UnitCost,
                        Total = lineTotal,
                        Supplier = dto.SupplierName,
                        InvoiceNumber = invoiceNumber,
                        Date = dto.Date ?? DateTime.Now,
                        Notes = dto.Notes,
                        WarehouseId = warehouseId,
                        CreatedBy = userId
                    });
                }

                subTotal = Math.Round(subTotal, 2);
                var tax = Math.Round(dto.Tax, 2);
                var discount = Math.Round(dto.Discount, 2);
                var total = Math.Round(subTotal + tax - discount, 2);
                if (total < 0) total = 0;

                var status = string.IsNullOrWhiteSpace(dto.PaymentStatus) ? "Paid" : dto.PaymentStatus;
                var paid = status == "Paid" ? total
                    : status == "Unpaid" ? 0
                    : Math.Min(dto.PaidAmount ?? 0, total);

                // عملةُ الشراء تُقرَّر قبل المال: الدفعُ بالدولار من صندوقِ العملات لا
                // من خزنة الليرة، والدفترُ يقرأ ليرتها. بلا سعرٍ مسجَّل رفضٌ لا
                // تقييمٌ بواحد — دولارٌ بليرةٍ واحدة مخزونٌ بأقلَّ من كلفته بعشرات المرّات.
                var currency = InvoiceCurrency.Normalize(dto.Currency);
                var channel = InvoiceCurrency.NormalizeChannel(dto.PaymentChannel);
                var rate = dto.ExchangeRate > 0 ? dto.ExchangeRate : await _accounting.LatestRateAsync(currency);
                var money = CurrencyConverter.ToBase(total, currency, rate);
                var wallet = channel == InvoiceCurrency.ShamCash;
                var viaLedgerAccount = money.IsForeign || (wallet && dto.CashBoxId == null);

                // صندوق المشتريات افتراضياً — وصندوق المركز إن كان له واحد يصرف منه
                int? cashBoxId = dto.CashBoxId;
                if (cashBoxId == null && paid > 0 && !viaLedgerAccount)
                {
                    cashBoxId = branchId.HasValue
                        ? await _context.CashBoxes
                            .Where(c => c.BranchId == branchId && c.IsActive)
                            .Select(c => (int?)c.Id).FirstOrDefaultAsync()
                        : null;
                    if (cashBoxId == null)
                    {
                        var purBox = await _context.CashBoxes.FirstOrDefaultAsync(c => c.Code == "PUR" && c.IsActive);
                        cashBoxId = purBox?.Id;
                    }
                }

                if (cashBoxId.HasValue && dto.CashBoxId.HasValue)
                {
                    var box = await _context.CashBoxes.Where(c => c.Id == cashBoxId)
                        .Select(c => new { c.BranchId, c.Code }).FirstOrDefaultAsync();
                    _branches.EnsureVisible(scope, box?.BranchId, "صندوق الدفع");
                    InvoiceCurrency.EnsureWalletBoxMatches(box?.Code, currency);
                }

                var invoice = new PurchaseInvoice
                {
                    InvoiceNumber = invoiceNumber,
                    SupplierName = dto.SupplierName.Trim(),
                    SupplierPhone = dto.SupplierPhone,
                    Date = dto.Date ?? DateTime.Now,
                    SubTotal = subTotal,
                    Tax = tax,
                    Discount = discount,
                    Total = total,
                    PaymentStatus = status,
                    PaidAmount = paid,
                    Currency = money.Currency,
                    ExchangeRate = money.Rate,
                    TotalBase = money.BaseAmount,
                    PaymentChannel = channel,
                    PaymentReference = string.IsNullOrWhiteSpace(dto.PaymentReference) ? null : dto.PaymentReference.Trim(),
                    CashBoxId = cashBoxId,
                    WarehouseId = warehouseId,
                    BranchId = branchId,
                    Notes = dto.Notes,
                    CreatedBy = userId,
                    CreatedAt = DateTime.Now,
                    Items = items
                };

                _context.PurchaseInvoices.Add(invoice);
                await _context.SaveChangesAsync();

                // سطور الوارد كُتبت في الحلقة قبل أن وُلد رقم الفاتورة: المرجع يُلحَق
                // الآن، فتُعرَف الحركة بابنتها ويُلغى أثرها بإلغاء الوثيقة.
                if (received.Count > 0)
                {
                    StockService.StampReference(received, invoice.Id);
                    await _context.SaveChangesAsync();
                }

                // خصم من صندوق المشتريات — أو من حساب المحفظة/صندوق العملات حين كان
                // الدفعُ إلكترونياً أو بعملةٍ أجنبية، فذلك مالٌ لا في خزنةٍ ولا في يَد.
                if (paid > 0)
                {
                    var note = $"فاتورة مشتريات {invoice.InvoiceNumber} — {invoice.SupplierName}"
                        + (string.IsNullOrWhiteSpace(invoice.PaymentReference)
                            ? $" ({InvoiceCurrency.ChannelLabel(channel, currency)})"
                            : $" ({InvoiceCurrency.ChannelLabel(channel, currency)} — {invoice.PaymentReference})");

                    if (viaLedgerAccount)
                        await _cashBoxes.PostForeignAsync(
                            InvoiceCurrency.LedgerAccountFor(currency, channel),
                            money.Currency, paid, money.Rate, "Out",
                            "PurchaseInvoice", invoice.Id, "1201", note, invoice.Date);
                    else if (cashBoxId.HasValue)
                        await _cashBoxes.PostReference(
                            cashBoxId.Value, "Out", paid, null,
                            "PurchaseInvoice", invoice.Id, note, userId);
                }

                // البضاعة دخلت المخزون في الحلقة أعلاه. المدفوع يقابله حركة الصندوق
                // (دائن 1101 | مدين 1201 عبر مرآة CashBox)، لكن الباقي لم يكن له قيد
                // إطلاقاً: فاتورة غير مدفوعة = مخزون زاد في الدفاتر بلا موردٍ يُطالَب.
                // القيد يُكمِل المقابل فقط، فلا يُكرَّر ما سجلته المرآة للمدفوع.
                try
                {
                    var owed = CurrencyConverter.ToBase(Math.Round(total - paid, 2), currency, rate);
                    var reference = $"AUTO-PUR-{invoice.Id}";
                    if (owed.BaseAmount > 0 && !await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == reference))
                    {
                        await _accounting.PostJournalEntryAsync(
                            $"موردون مقابل فاتورة مشتريات {invoice.InvoiceNumber} — {invoice.SupplierName}",
                            new Dictionary<string, decimal> { { "1201", owed.BaseAmount } },
                            new Dictionary<string, decimal> { { "2101", owed.BaseAmount } },
                            invoice.Date, "auto:purchase", reference);
                    }
                }
                catch (Exception ex)
                {
                    // الفاتورة صحيحة تشغيلياً فلا تُلغى لأن الدفتر تعذّر؛ الفجوة تُسجَّل
                    // وتُردم بمنفذ التسوية كما في بقية المرآات.
                    _logger.LogError(ex, "فشل ترحيل مقابض الموردون للفاتورة {InvoiceId}", invoice.Id);
                    _context.AuditLogs.Add(new AuditLog
                    {
                        Action = "JournalMirrorFailed",
                        Entity = "PurchaseInvoicePayable",
                        EntityId = invoice.Id,
                        Username = "system",
                        Date = DateTime.Now
                    });
                    await _context.SaveChangesAsync();
                }

                await tx.CommitAsync();
                savedId = invoice.Id;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            // القراءة بعد الالتزام: فشلُها داخل try كان يحوّل حفظاً ناجحاً إلى رسالة
            // «فشلت»، والموظّف يعيد الكرّة فيُدخل فاتورةً مكرّرة ونفقةً مرتين.
            return await GetById(savedId);
        }

        public async Task<bool> Delete(int id, int? userId = null)
        {
            var scope = await _branches.CurrentAsync();
            var invoice = await _context.PurchaseInvoices
                .Include(i => i.Items)
                .FirstOrDefaultAsync(i => i.Id == id);
            if (invoice == null) return false;
            _branches.EnsureVisible(scope, invoice.BranchId, "فاتورة المشتريات");

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                // عكس المخزون
                var products = await LoadProductsAsync(invoice.Items.Select(l => l.ProductId));
                foreach (var line in invoice.Items)
                {
                    if (products.TryGetValue(line.ProductId, out var product))
                    {
                        var q = (int)Math.Round(line.Quantity);
                        if (q <= 0) continue;

                        // الحركة المعاكسة لا سطرٌ ناقص من البطاقة: ما رجع فعلياً هو ما
                        // يُخرج من الوسيط في المتوسط المرجّح، لا ما فُاتير على الورق.
                        // الصادر قد لا يجد بضاعته في الرفّ الأصلي — صُرِف أو حُوِّل —
                        // فيُجمع من بقية الرفوف كي تنقص البطاقة بالقدر نفسه.
                        var created = await _stock.PostAsync(new StockPosting
                        {
                            Product = product,
                            WarehouseId = invoice.WarehouseId,
                            Direction = "Out",
                            Quantity = q,
                            ReferenceType = "PurchaseInvoiceCancel",
                            ReferenceId = invoice.Id,
                            UnitCost = line.UnitCost,
                            Notes = $"إلغاء فاتورة مشتريات {invoice.InvoiceNumber}",
                            UserId = userId,
                            EnforceAvailability = false,
                            DrainAnyWarehouse = true,
                        });

                        var removed = StockService.QtyMoved(created);
                        // المتوسط يُعاد بعد الخصم: الشراء المحذوف يخرج من الوعاء بما
                        // كلفه فعلاً، فيبقى الباقي بتكلفته الحقيقية لا بسعر الجولة.
                        if (removed > 0)
                            AccountingService.ApplyRemovalCost(product, removed, line.UnitCost);
                    }
                }

                // قيد الموردون (إن طُرِّب للفاتورة) يُعكس بقيد معاكس لا بالحذف: اليومية
                // تبقى مقروءة وتُظهر أن الفاتورة لُغيت، والأرصدة تُصحَّح بالمحرك نفسه.
                await ReversePayableAsync(invoice, userId);

                // المدفوع نقداً كان قد خرج من الصندوق عند الإصدار؛ بلا هذا العكس يبقى
                // الخارج مصروفاً لا سند له (وهو ما ترك الصناديق تتورّم في قاعدة التجربة).
                await _cashBoxes.ReverseReferenceAsync("PurchaseInvoice", invoice.Id, userId,
                    $"فاتورة مشتريات {invoice.InvoiceNumber}");

                // وما خرج من المحفظة الإلكترونية أو صندوق العملات له عكسٌ في طبقة العملة
                // بقيدِهِ. الاستدعاءان معاً آمنان: كلٌّ لا يفعل شيئاً إن كان الأثرُ للآخر.
                await _cashBoxes.ReverseForeignAsync("PurchaseInvoice", invoice.Id, userId,
                    $"فاتورة مشتريات {invoice.InvoiceNumber}");

                await RemoveLegacyRowsAsync(invoice);

                _context.PurchaseInvoices.Remove(invoice);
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

        /// <summary>
        /// سجل Purchases القديم يُكتب عند الإصدار للتوافق مع شاشات قديمة، ولا يُحذف
        /// حالياً: فإلغاء فاتورة يترك مصروفاً وهمياً في تقرير المشتريات. الحذف بالرقم
        /// + المادة معاً، لأن الرقم يتكرّر بعد الحذف وإعادة التوليد.
        /// </summary>
        private async Task RemoveLegacyRowsAsync(PurchaseInvoice invoice)
        {
            var productIds = invoice.Items.Select(i => i.ProductId).Distinct().ToList();
            if (productIds.Count == 0) return;

            var stale = await _context.Purchases
                .Where(p => p.InvoiceNumber == invoice.InvoiceNumber && productIds.Contains(p.ProductId))
                .ToListAsync();
            if (stale.Count > 0) _context.Purchases.RemoveRange(stale);
        }

        private async Task ReversePayableAsync(PurchaseInvoice invoice, int? userId)
        {
            try
            {
                await _accounting.ReverseEntryAsync($"AUTO-PUR-{invoice.Id}",
                    $"عكس موردون لإلغاء فاتورة المشتريات {invoice.InvoiceNumber}",
                    userId?.ToString() ?? "system");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "فشل عكس قيد الموردين للفاتورة {InvoiceId}", invoice.Id);
            }
        }

        // تُحمَّل متتبَّعة لأن الحلقة تزيد المخزون وتخفضه وتحفظه، ودفعة واحدة
        // بدل رحلة عن كل سطر.
        private async Task<Dictionary<int, Product>> LoadProductsAsync(IEnumerable<int> productIds)
        {
            var ids = productIds.Distinct().ToList();
            return (await _context.Products.Where(p => ids.Contains(p.Id)).ToListAsync())
                .ToDictionary(p => p.Id);
        }

        private async Task<string> GenerateNumber()
        {
            var year = DateTime.Now.Year;
            var prefix = $"PI-{year}-";
            var last = await _context.PurchaseInvoices
                .Where(i => i.InvoiceNumber.StartsWith(prefix))
                .OrderByDescending(i => i.InvoiceNumber)
                .Select(i => i.InvoiceNumber)
                .FirstOrDefaultAsync();

            int seq = 1;
            if (last != null)
            {
                var part = last.Replace(prefix, "");
                if (int.TryParse(part, out var n)) seq = n + 1;
            }
            return $"{prefix}{seq:D5}";
        }

        private static PurchaseInvoiceDetailDto MapDetail(PurchaseInvoice i) => new()
        {
            Id = i.Id,
            InvoiceNumber = i.InvoiceNumber,
            SupplierName = i.SupplierName,
            SupplierPhone = i.SupplierPhone,
            Date = i.Date,
            SubTotal = i.SubTotal,
            Tax = i.Tax,
            Discount = i.Discount,
            Total = i.Total,
            PaidAmount = i.PaidAmount,
            PaymentStatus = i.PaymentStatus,
            Currency = i.Currency,
            ExchangeRate = i.ExchangeRate,
            TotalBase = i.TotalBase,
            PaidBase = Math.Round(i.PaidAmount * (i.ExchangeRate > 0 ? i.ExchangeRate : 1m), 2),
            PaymentChannel = i.PaymentChannel,
            PaymentChannelLabel = InvoiceCurrency.ChannelLabel(i.PaymentChannel, i.Currency),
            PaymentReference = i.PaymentReference,
            CashBoxId = i.CashBoxId,
            CashBoxName = i.CashBox?.Name,
            WarehouseId = i.WarehouseId,
            WarehouseName = i.Warehouse?.Name,
            BranchId = i.BranchId,
            Notes = i.Notes,
            CreatedAt = i.CreatedAt,
            Items = i.Items?.Select(x => new PurchaseInvoiceItemDetailDto
            {
                Id = x.Id,
                ProductId = x.ProductId,
                ProductName = x.ProductName,
                ProductCode = x.ProductCode,
                Quantity = x.Quantity,
                UnitCost = x.UnitCost,
                LineTotal = x.LineTotal
            }).ToList() ?? new List<PurchaseInvoiceItemDetailDto>()
        };
    }
}
