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
    public class SalesInvoiceService
    {
        private readonly AppDbContext _context;
        private readonly CashBoxService _cashBoxes;
        private readonly StockService _stock;
        private readonly AccountingService _accounting;
        private readonly ILogger<SalesInvoiceService> _logger;
        private readonly BranchScopeService _branches;

        public SalesInvoiceService(AppDbContext context, CashBoxService cashBoxes,
            StockService stock, AccountingService accounting, ILogger<SalesInvoiceService> logger,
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
            var q = _branches.Filter(_context.SalesInvoices, scope, i => i.BranchId)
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
                    (i.ClientName != null && i.ClientName.Contains(search)));
            }

            var total = await q.CountAsync();
            var data = await q
                .OrderByDescending(i => i.Date)
                .ThenByDescending(i => i.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(i => new SalesInvoiceListDto
                {
                    Id = i.Id,
                    InvoiceNumber = i.InvoiceNumber,
                    ClientName = i.ClientName,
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

        public async Task<SalesInvoiceDetailDto> GetById(int id)
        {
            var scope = await _branches.CurrentAsync();
            var i = await _context.SalesInvoices
                .Include(x => x.CashBox)
                .Include(x => x.Warehouse)
                .Include(x => x.Items)
                .FirstOrDefaultAsync(x => x.Id == id);
            if (i == null) return null;
            _branches.EnsureVisible(scope, i.BranchId, "فاتورة البيع");
            return MapDetail(i);
        }

        public async Task<SalesInvoiceDetailDto> Create(CreateSalesInvoiceDto dto, int? userId)
        {
            if (dto.Items == null || dto.Items.Count == 0)
                throw new Exception("يجب إضافة بند واحد على الأقل");

            var scope = await _branches.CurrentAsync();

            // المركز قبل أي سطر: الفاتورة بلا ختمٍ لا تُعرَف في ميزان أحد، ولو خُتمت
            // لاحقاً باسم المستودع لقرأها المركز الذي استلم البضاعة لا الذي باعها.
            int? branchId = await _branches.StampAsync(scope, dto.BranchId, dto.ClientId,
                cashBoxId: dto.CashBoxId, warehouseId: dto.WarehouseId);
            // المستودع قبل الوسم: «المركز يبيع مما عنده» يعني أن الرفّ الذي يُخصم منه
            // رفّ المركز لا الرفّ الرئيسي. طلبٌ بصريح مستودعٍ آخر يُترك (تحويلٌ مقصود)،
            // وبلا طلب يُختار مستودع المركز إن كان له واحد.
            var warehouseId = await _branches.PickWarehouseAsync(scope, dto.WarehouseId, branchId);

            // معرّف الفاتورة المحفوظة يُقرأ بعد التزام المعاملة لا داخلها.
            int savedId;

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var invoiceNumber = string.IsNullOrWhiteSpace(dto.InvoiceNumber)
                    ? await GenerateNumber()
                    : dto.InvoiceNumber.Trim();

                if (await _context.SalesInvoices.AnyAsync(x => x.InvoiceNumber == invoiceNumber))
                    throw new Exception("رقم الفاتورة موجود مسبقاً");

                string clientName = dto.ClientName;
                string clientPhone = dto.ClientPhone;
                if (dto.ClientId.HasValue)
                {
                    var client = await _context.Clients.FindAsync(dto.ClientId.Value);
                    if (client == null)
                        throw new Exception("العميل غير موجود");
                    if (string.IsNullOrWhiteSpace(clientName))
                        clientName = client.FullName;
                    if (string.IsNullOrWhiteSpace(clientPhone))
                        clientPhone = client.Phone;
                }

                var items = new List<SalesInvoiceItem>();
                decimal subTotal = 0;
                var products = await LoadProductsAsync(dto.Items.Select(l => l.ProductId));
                var issued = new List<MaterialMovement>();

                foreach (var line in dto.Items)
                {
                    if (!products.TryGetValue(line.ProductId, out var product))
                        throw new Exception($"المادة رقم {line.ProductId} غير موجودة");
                    // مادة معطّلة لا تُباع: بقيت في فاتورة بعد تعطيلها فقد طُبعت بسعر
                    // ملغى ونُقِص مخزون لا يُستبدل، والعميل يرى بنداً لم يعد موجوداً.
                    if (!product.IsActive)
                        throw new Exception($"المادة «{product.Name}» معطّلة — أعِد تفعيلها من بطاقة المادة إن كنت تقصد بيعها");

                    var qtyInt = (int)Math.Round(line.Quantity);
                    if (product.Quantity < qtyInt)
                        throw new Exception($"الكمية غير كافية للمادة: {product.Name} (المتوفر {product.Quantity})");

                    var lineTotal = Math.Round(line.Quantity * line.UnitPrice, 2);
                    subTotal += lineTotal;

                    items.Add(new SalesInvoiceItem
                    {
                        ProductId = product.Id,
                        ProductName = product.Name,
                        ProductCode = product.Code,
                        Quantity = line.Quantity,
                        UnitPrice = line.UnitPrice,
                        LineTotal = lineTotal
                    });

                    if (qtyInt > 0)
                    {
                        // الصادر من الرفّ المُسمّى لا من سواه: لو نُقصت بطاقةٌ صحيحة
                        // وبقي الرفّ ممتلئاً لكذب أحدهما على الجرد القادم.
                        issued.AddRange(await _stock.PostAsync(new StockPosting
                        {
                            Product = product,
                            WarehouseId = warehouseId,
                            Direction = "Out",
                            Quantity = qtyInt,
                            ReferenceType = "SalesInvoice",
                            UnitCost = product.CostPrice,
                            Notes = $"بند فاتورة مبيعات {clientName}",
                            UserId = userId,
                            EnforceAvailability = true,
                        }));
                    }

                    // توافق مع جدول Sales القديم
                    _context.Sales.Add(new Sale
                    {
                        ProductId = product.Id,
                        ProductName = product.Name,
                        ModelNumber = product.ModelNumber,
                        SerialNumber = product.SerialNumber,
                        Quantity = qtyInt,
                        UnitSellPrice = line.UnitPrice,
                        Total = lineTotal,
                        ClientId = dto.ClientId,
                        ClientName = clientName,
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

                // عملةُ المستند تُقرَّر قبل المال: أسعارُ السطور مكتوبةٌ بها، والدفترُ
                // يقرأ ليرتها وحدها. سعرٌ محفوظٌ لا مستعاد — السعرُ الجاري يتغيّر
                // والفاتورة يجب أن تُقرأ بما قُوّمت به يوم وقّعت.
                var currency = InvoiceCurrency.Normalize(dto.Currency);
                var channel = InvoiceCurrency.NormalizeChannel(dto.PaymentChannel);
                var rate = dto.ExchangeRate > 0 ? dto.ExchangeRate : await _accounting.LatestRateAsync(currency);
                var money = CurrencyConverter.ToBase(total, currency, rate);
                var wallet = channel == InvoiceCurrency.ShamCash;

                var status = string.IsNullOrWhiteSpace(dto.PaymentStatus) ? "Paid" : dto.PaymentStatus;
                var paid = status == "Paid" ? total
                    : status == "Unpaid" ? 0
                    : Math.Min(dto.PaidAmount ?? 0, total);

                // المحفظةُ الإلكترونية وصندوقُ العملات ليسا صناديقَ في الجدول: النقدُ
                // فيهما رصيدٌ في حسابٍ بالدفتر لا في يد الموظّف، فلا حركةَ صندوقٍ تُضاف
                // إليهما. صندوقٌ صريحٍ مع الليرة يُكرَّم كما كان.
                var viaLedgerAccount = money.IsForeign || (wallet && dto.CashBoxId == null);

                int? cashBoxId = dto.CashBoxId;
                if (cashBoxId == null && paid > 0 && !viaLedgerAccount)
                {
                    // صندوق المركز أولًا: البيع في حمص يدخل خزنة حمص، وإلا تدفّق المال
                    // إلى الرئيسي ثم يُصفَّى — حركةٌ إضافية تُبطَل بمخالفة واحدة.
                    // بلا صندوقٍ للمركز يبقى SALES: رفضُ البيع لأن الحساب لم يُنشَأ بعد
                    // عقابٌ على ترقيةٍ لم يكتمل إعدادها.
                    cashBoxId = branchId.HasValue
                        ? await _context.CashBoxes
                            .Where(c => c.BranchId == branchId && c.IsActive)
                            .Select(c => (int?)c.Id).FirstOrDefaultAsync()
                        : null;
                    if (cashBoxId == null)
                    {
                        var salesBox = await _context.CashBoxes.FirstOrDefaultAsync(c => c.Code == "SALES" && c.IsActive);
                        cashBoxId = salesBox?.Id;
                    }
                }

                if (cashBoxId.HasValue && dto.CashBoxId.HasValue)
                {
                    var box = await _context.CashBoxes.Where(c => c.Id == cashBoxId)
                        .Select(c => new { c.BranchId, c.Code }).FirstOrDefaultAsync();
                    _branches.EnsureVisible(scope, box?.BranchId, "صندوق التحصيل");
                    InvoiceCurrency.EnsureWalletBoxMatches(box?.Code, currency);
                }

                var invoice = new SalesInvoice
                {
                    InvoiceNumber = invoiceNumber,
                    ClientId = dto.ClientId,
                    ClientName = clientName,
                    ClientPhone = clientPhone,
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

                _context.SalesInvoices.Add(invoice);
                await _context.SaveChangesAsync();

                // الصادر كُتب قبل أن وُلد رقم الفاتورة: المرجع يُلحَق الآن فتُربَط
                // الحركة بوثيقتها، ويُعكَس أثرها بها عند الإلغاء.
                if (issued.Count > 0)
                {
                    StockService.StampReference(issued, invoice.Id);
                    await _context.SaveChangesAsync();
                }

                if (paid > 0)
                {
                    var note = $"فاتورة مبيعات {invoice.InvoiceNumber} — {invoice.ClientName}"
                        + (string.IsNullOrWhiteSpace(invoice.PaymentReference)
                            ? $" ({InvoiceCurrency.ChannelLabel(channel, currency)})"
                            : $" ({InvoiceCurrency.ChannelLabel(channel, currency)} — {invoice.PaymentReference})");

                    if (viaLedgerAccount)
                        await _cashBoxes.PostForeignAsync(
                            InvoiceCurrency.LedgerAccountFor(currency, channel),
                            money.Currency, paid, money.Rate, "In",
                            "SalesInvoice", invoice.Id, "4101", note, invoice.Date);
                    else if (cashBoxId.HasValue)
                        await _cashBoxes.PostReference(
                            cashBoxId.Value, "In", paid, null,
                            "SalesInvoice", invoice.Id, note, userId);
                }

                // تكلفة البضاعة المباعة: مدين 5101 | دائن 1201، بسعر تكلفة كل صنف الحالي
                try
                {
                    var cogsReference = $"AUTO-COGS-{invoice.Id}";
                    if (!await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == cogsReference))
                    {
                        var productIds = items.Select(i => i.ProductId).Distinct().ToList();
                        var costs = await _context.Products
                            .Where(p => productIds.Contains(p.Id))
                            .ToDictionaryAsync(p => p.Id, p => p.CostPrice);
                        var cogs = Math.Round(items.Sum(i => i.Quantity * costs.GetValueOrDefault(i.ProductId)), 2);
                        if (cogs > 0)
                        {
                            await _accounting.PostJournalEntryAsync(
                                $"تكلفة مبيعات {invoice.InvoiceNumber} — {invoice.ClientName}",
                                new Dictionary<string, decimal> { { "5101", cogs } },
                                new Dictionary<string, decimal> { { "1201", cogs } },
                                invoice.Date, "auto:sales", cogsReference);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "فشل ترحيل تكلفة المبيعات للفاتورة {InvoiceId}", invoice.Id);
                    _context.AuditLogs.Add(new AuditLog
                    {
                        Action = "JournalMirrorFailed",
                        Entity = "SalesInvoiceCOGS",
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

            // القراءة بعد الالتزام: لو سقطت داخل try لظهر الحفظ الناجح «فشلاً» —
            // والموظّف الذي يرى رسالة خطأ على فاتورةٍ مدفوعة يعيد الكرّة، فتُقسى
            // فاتورةٌ مكرّرة وصندوقٌ مقطوب (قياساً على: "Already committed or rolled back").
            return await GetById(savedId);
        }

        public async Task<bool> Delete(int id, int? userId = null)
        {
            var scope = await _branches.CurrentAsync();
            var invoice = await _context.SalesInvoices
                .Include(i => i.Items)
                .FirstOrDefaultAsync(i => i.Id == id);
            if (invoice == null) return false;
            // الحذف أولًا قبل المرجوع: إلغاءُ فاتورةِ مركزٍ آخر يُنقص مخزناً ويزيد
            // رصيداً في خزنة لا يملكها الموظّف — أثرٌ ماليٌّ كامل بلا رؤية.
            _branches.EnsureVisible(scope, invoice.BranchId, "فاتورة البيع");

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var products = await LoadProductsAsync(invoice.Items.Select(l => l.ProductId));
                foreach (var line in invoice.Items)
                {
                    if (products.TryGetValue(line.ProductId, out var product))
                    {
                        var q = (int)Math.Round(line.Quantity);
                        if (q <= 0) continue;

                        // البضاعة ترجع إلى الرفّ الذي خرجت منه بحركةٍ معاكسة، لا بتعديل
                        // الرقم في البطاقة: الفاتورة الملغاة تبقى مقروءة في السجل.
                        await _stock.PostAsync(new StockPosting
                        {
                            Product = product,
                            WarehouseId = invoice.WarehouseId,
                            Direction = "In",
                            Quantity = q,
                            ReferenceType = "SalesInvoiceCancel",
                            ReferenceId = invoice.Id,
                            UnitCost = product.CostPrice,
                            Notes = $"إلغاء فاتورة مبيعات {invoice.InvoiceNumber}",
                            UserId = userId,
                            EnforceAvailability = false,
                        });
                    }
                }

                // الإلغاء يُبطل الأثر المالي بقسطين معاكسين لا بمحوه: المقبوض يبقى في
                // الصندوق سنداً يحكي أنه قُبض ثم لُغي، وقيد التكلفة (AUTO-COGS) يُردّ
                // وإلا بقي 5101 مديناً بتكلفة بضاعة رجعت للرفّ.
                await _cashBoxes.ReverseReferenceAsync("SalesInvoice", invoice.Id, userId,
                    $"فاتورة مبيعات {invoice.InvoiceNumber}");

                // والمحفظةُ أو صندوقُ العملة لا حركةَ صندوقٍ لهما، فلهما عكسٌ مستقلٌّ
                // بقيدِهِ. الاستدعاءان معاً آمنان: كلٌّ منهما لا يفعل شيئاً إن كان
                // أثرُ الآخر هو الوحيد المسجَّل لهذه الفاتورة.
                await _cashBoxes.ReverseForeignAsync("SalesInvoice", invoice.Id, userId,
                    $"فاتورة مبيعات {invoice.InvoiceNumber}");

                try
                {
                    await _accounting.ReverseEntryAsync($"AUTO-COGS-{invoice.Id}",
                        $"عكس تكلفة مبيعات {invoice.InvoiceNumber}", "auto:sales-reverse");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "فشل عكس قيد تكلفة الفاتورة {InvoiceId}", invoice.Id);
                }

                _context.SalesInvoices.Remove(invoice);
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

        // تُحمَّل متتبَّعة لأن الحلقة تُنقص المخزون وتحفظه، ودفعة واحدة بدل
        // رحلة عن كل سطر: فاتورة بأربعين مادة كانت أربعين رحلة.
        private async Task<Dictionary<int, Product>> LoadProductsAsync(IEnumerable<int> productIds)
        {
            var ids = productIds.Distinct().ToList();
            return (await _context.Products.Where(p => ids.Contains(p.Id)).ToListAsync())
                .ToDictionary(p => p.Id);
        }

        private async Task<string> GenerateNumber()
        {
            var year = DateTime.Now.Year;
            var prefix = $"SI-{year}-";
            var last = await _context.SalesInvoices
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

        private static SalesInvoiceDetailDto MapDetail(SalesInvoice i) => new()
        {
            Id = i.Id,
            InvoiceNumber = i.InvoiceNumber,
            ClientId = i.ClientId,
            ClientName = i.ClientName,
            ClientPhone = i.ClientPhone,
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
            Items = i.Items?.Select(x => new SalesInvoiceItemDetailDto
            {
                Id = x.Id,
                ProductId = x.ProductId,
                ProductName = x.ProductName,
                ProductCode = x.ProductCode,
                Quantity = x.Quantity,
                UnitPrice = x.UnitPrice,
                LineTotal = x.LineTotal
            }).ToList() ?? new List<SalesInvoiceItemDetailDto>()
        };
    }
}
