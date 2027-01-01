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
        private readonly AuditService _audit;
        private readonly CostProvenanceService _cost;

        public PurchaseInvoiceService(AppDbContext context, CashBoxService cashBoxes,
            StockService stock, AccountingService accounting, ILogger<PurchaseInvoiceService> logger,
            BranchScopeService branches, AuditService audit, CostProvenanceService cost)
        {
            _context = context;
            _cashBoxes = cashBoxes;
            _stock = stock;
            _accounting = accounting;
            _logger = logger;
            _branches = branches;
            _audit = audit;
            _cost = cost;
        }


        public async Task<object> GetAll(string search = null, int page = 1, int pageSize = 20, int? branchId = null)
        {
            // «page=0» كانت OFFSET سالباً فيريدُ MySQL لا صفحةً فارغةً، و«pageSize=-5» LIMIT
            // سالبةٌ ف٥٠٠ على سؤالٍ خاطئٍ، و«pageSize=10⁷» جدولٌ كاملٌ إلى الذاكرةِ: الحجمُ
            // قرارُ مُدخَلٍ لا قرارُ صلاحيّةٍ، فيُردُّ إلى الافتراضيِّ المكتوبِ في التوقيعِ.
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 20);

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
                .Skip(Paging.Offset(page, pageSize))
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
                    SettlementCurrency = i.SettlementCurrency,
                    SettlementRate = i.SettlementRate,
                    SettlementAmount = i.SettlementAmount,
                    PaymentChannel = i.PaymentChannel,
                    CashBoxName = i.CashBox != null ? i.CashBox.Name : null,
                    BranchId = i.BranchId,
                    ItemsCount = i.Items.Count,
                    CreatedBy = i.CreatedBy
                })
                .ToListAsync();

            var userIds = data.Where(d => d.CreatedBy != null).Select(d => d.CreatedBy.Value).Distinct().ToList();
            if (userIds.Count > 0)
            {
                var names = (await _context.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                        .Select(u => new { u.Id, u.FullName, u.Username }).ToListAsync())
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName);
                foreach (var row in data)
                {
                    if (row.CreatedBy != null)
                        row.CreatedByName = names.GetValueOrDefault(row.CreatedBy.Value);
                }
            }

            // أيُّ فاتورةٍ على الدفترِ يُعرَفُ قبلَ الضغطَةِ لا بعدَ الرفضِ: الشاشةُ التي
            // تعدُ بالنقضِ ثم تسحبُهُ تترُكُ الموظّفَ أمامَ علّةٍ لا يقرأُ سببَها.
            var stamped = await InvoiceDeletionGuard.StampedAsync(_context, InvoiceDeletionGuard.Purchase,
                data.Select(d => d.Id).ToList());
            foreach (var row in data) row.HasLedgerEffect = stamped.Contains(row.Id);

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
            var detail = MapDetail(i);
            if (i.CreatedBy != null)
            {
                detail.CreatedByName = await _context.Users.AsNoTracking()
                    .Where(u => u.Id == i.CreatedBy.Value)
                    .Select(u => string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName)
                    .FirstOrDefaultAsync();
            }
            return detail;
        }

        public async Task<PurchaseInvoiceDetailDto> Create(CreatePurchaseInvoiceDto dto, int? userId,
            bool actorIsSupervisor = false)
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
                var receivedByLine = new List<(PurchaseInvoiceItem Item, List<MaterialMovement> Movements)>();

                // كلُّ سطرٍ يُحمَّلُ اسمُهُ قبلَ أيِّ حسابٍ: مادةٌ مفقودةٌ تُسمّى مفقودةً،
                // لا «لا سعرَ صرفٍ» لأنَّ حاجزَ العملةِ قرأَ ما وُجدَ دونَ ما طُلبَ.
                foreach (var asked in dto.Items)
                {
                    if (!products.TryGetValue(asked.ProductId, out var card))
                        throw new Exception($"المادة رقم {asked.ProductId} غير موجودة");
                    // نفس حاجز المبيعات: الشراء لمادة معطّلة يعني أن التعطيل كان قراراً
                    // خاطئاً أو البند أُدخل بالخطأ — كليهما يُصحَّح بالتفعيل لا بالتجاوز.
                    if (!card.IsActive)
                        throw new Exception($"المادة «{card.Name}» معطّلة — أعِد تفعيلها من بطاقة المادة إن كنت تقصد شراءها");
                }

                // عملةُ المستند تُقرأ من موادّه لا من الخانة: الشراءُ بالدولار لأن
                // البضاعة تُشترى بالدولار، والدفترُ يقرأ ليرتها. بلا سعرٍ مسجَّل
                // رفضٌ لا تقييمٌ بواحد — دولارٌ بليرةٍ واحدة مخزونٌ بأقلَّ من كلفته.
                // والحاجزُ يسبقُ الرفَّ: من رُفِعَ لأجلِ خلطِ العملتينِ لا يتركُ بطاقاتٍ
                // دخلَ متوسطَها رقمٌ ثمَّ فاتورةً لم تُكتبْ.
                var currency = GoodsPricing.ResolveDocumentCurrency(
                    products.Values.Select(p => p.PriceCurrency));
                if (!string.IsNullOrWhiteSpace(dto.Currency) && InvoiceCurrency.Normalize(dto.Currency) != currency)
                    throw new Exception(
                        $"أسعار مواد هذه الفاتورة بـ{InvoiceCurrency.Label(currency)} فلا تُختم بعملة " +
                        $"{InvoiceCurrency.Label(dto.Currency)} — حوّل سعر المادة من بطاقتها أو اجعل لكل عملةٍ فاتورتها");

                var moment = dto.Date ?? DateTime.Now;
                var rate = await _cashBoxes.BookedRateAsync(currency, moment,
                    dto.ExchangeRate > 0 ? dto.ExchangeRate : (decimal?)null, userId);
                if (InvoiceCurrency.IsForeign(currency) && rate <= 0m)
                    throw new Exception(
                        $"لا سعر صرفٍ مسجَّل لـ{InvoiceCurrency.Label(currency)} بتاريخ {moment:yyyy-MM-dd} " +
                        "— سجّله من شاشة أسعار الصرف ثم احفظ الفاتورة");

                foreach (var line in dto.Items)
                {
                    var product = products[line.ProductId];

                    // رقمٌ واحدٌ للكميةِ في السطرِ والإيرادِ والحركةِ، مُقرَّبٌ إلى اتّساعِ
                    // العمودِ: من قُرِّبَ في مكانٍ غيرَ ما قُرِّبَ في آخرِ صارَ بينَ ما
                    // دُفِعَ لهُ وما دخلَ الرفَّ فارقٌ لا يشرحُهُ سطرٌ.
                    var qty = Math.Round(line.Quantity, 3);
                    var lineTotal = Math.Round(qty * line.UnitCost, 2);
                    subTotal += lineTotal;

                    var item = new PurchaseInvoiceItem
                    {
                        ProductId = product.Id,
                        ProductName = product.Name,
                        ProductCode = product.Code,
                        Quantity = qty,
                        UnitCost = line.UnitCost,
                        LineTotal = lineTotal
                    };
                    items.Add(item);

                    // المتوسط المرجّح يُحسب قبل زيادة الكمية: product.Quantity هو الوزن
                    // القديم، وبعدها يصير الجمع مضاعفاً والوسط مائلاً.
                    // والرقمُ بعملةِ البطاقةِ: المستندُ كلُّهُ على عملتِها (حاجزُها أعلاهَ)
                    // وسعرُهُ هو المُجمَّدُ على السطرِ، فوعاءُ المتوسطِ رقمٌ واحدٌ لا رقمَانِ.
                    var costBefore = product.CostPrice;
                    var costBasis = AccountingService.ApplyReceiptCost(product, qty, line.UnitCost, currency, rate);
                    // الشاهدُ معَ الرقمِ لا بعدَهُ: فاتورةٌ كتبتْ بطاقةً ولا سجلَّ يقولُ
                    // مَن ومتى وأيّ مستندٍ شهادةٌ ناقصةٌ، ومن مزجَ وعاءً لا مستندَ لهُ
                    // بمتوسطٍ بقيَ الوعاءُ بأضعفِ رقمَيهِ لا بأقواهما.
                    if (costBasis != CostWriteBasis.Rejected)
                        await _cost.RecordAsync(product, costBefore, CostConfidence.Confirmed,
                            "Purchase", invoiceNumber, costBasis, userId,
                            note: $"سطرُ شراءٍ {qty:0.00###} من «{product.Name}»");


                    var movements = await _stock.PostAsync(new StockPosting
                    {
                        Product = product,
                        WarehouseId = warehouseId,
                        Direction = "In",
                        Quantity = qty,
                        ReferenceType = "PurchaseInvoice",
                        UnitCost = line.UnitCost,
                        // السطرُ دُفِعَ بعملةِ المستندِ لا بعملةِ البطاقةِ: بطاقةٌ دولاريةٌ
                        // اشتُريت ليرياً تكتبُ اليومَ في السجلِّ «دولاراً» لرقمٍ ليرٍ،
                        // فيُقيمُهُ 1201 بأربعةَ عشرَ ضعفِ ما خرجَ من الصندوقِ.
                        CostCurrency = currency,
                        Notes = $"بند فاتورة مشتريات {dto.SupplierName?.Trim()}",
                        UserId = userId,
                        EnforceAvailability = false,
                    });
                    received.AddRange(movements);
                    receivedByLine.Add((item, movements));

                    // سجل Purchase القديم للتوافق مع الشاشات القديمة
                    _context.Purchases.Add(new Purchase
                    {
                        ProductId = product.Id,
                        ProductName = product.Name,
                        ModelNumber = product.ModelNumber,
                        Quantity = qty,
                        CostPerUnit = line.UnitCost,
                        Total = lineTotal,
                        Supplier = dto.SupplierName,
                        InvoiceNumber = invoiceNumber,
                        Date = dto.Date ?? DateTime.Now,
                        Currency = GoodsPricing.Effective(product.PriceCurrency),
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

                var channel = InvoiceCurrency.NormalizeChannel(dto.PaymentChannel);
                // عملةُ المستندِ وسعرُهُ حُسِما قبلَ الحلقةِ: هما شرْطُ السطرِ لا نتيجتُهُ،
                // ومن جُمِعَ رفٌّ ثمَّ رُفِعَ المستندُ بقيَ الرفُّ ناقصاً في الدفاترِ.
                var money = CurrencyConverter.ToBase(total, currency, rate);

                // الشراءُ كالبيعِ: كلُّ سطرٍ يحملُ ليرتَهُ يومَ دُفِعَ، فلا يتحرَّكَ رقمٌ
                // وُقِّعَ بمجرَّدِ دخولِ سعرِ صباحٍ جديدٍ على الشاشةِ.
                foreach (var signed in items)
                {
                    signed.ExchangeRate = money.Rate;
                    signed.PriceSyp = GoodsPricing.ToBase(signed.UnitCost, currency, rate);
                }

                // عملةُ الفاتورة غير عملةِ المال المدفوع: مورّدٌ يُقاد بالدولار يُدفع
                // من خزنة الليرة بسعر اللحظة، فيُحصَّل الفرق في الصندوق لا في الدفتر.
                var askedSettle = string.IsNullOrWhiteSpace(dto.SettlementCurrency)
                    ? null : InvoiceCurrency.Normalize(dto.SettlementCurrency);
                var box = (paid > 0 || dto.CashBoxId.HasValue)
                    ? await _cashBoxes.PickSettlementBoxAsync(dto.CashBoxId, branchId,
                        askedSettle ?? currency, channel, "PUR",
                        actorUserId: userId, actorIsSupervisor: actorIsSupervisor,
                        preferCustody: true)
                    : null;
                if (box != null && dto.CashBoxId.HasValue)
                    _branches.EnsureVisible(scope, box.BranchId, "صندوق الدفع");

                var settleCurrency = InvoiceCurrency.Normalize(box?.Currency ?? askedSettle ?? currency);
                var settleRate = settleCurrency == money.Currency
                    ? money.Rate
                    : await _cashBoxes.BookedRateAsync(settleCurrency, moment,
                        dto.SettlementRate, userId);
                var settleAmount = paid > 0
                    ? CurrencyConverter.Convert(paid, money.Currency, money.Rate, settleCurrency, settleRate)
                    : 0m;
                // لا صندوقَ بعملة المال: المدفوعُ نقداً بلا خزنةٍ مُعَدَّة يذهب إلى حساب
                // الدفتر (1101/1103/1104/1105) لا إلى لا شيء — مالٌ خرج وجيبٌ لا يعلم.
                var viaLedgerAccount = box == null;

                var invoice = new PurchaseInvoice
                {
                    InvoiceNumber = invoiceNumber,
                    SupplierName = dto.SupplierName.Trim(),
                    SupplierPhone = dto.SupplierPhone,
                    Date = moment,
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
                    CashBoxId = box?.Id,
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
                    foreach (var (item, movements) in receivedByLine)
                        StockService.StampSourceLine(movements, item.Id);
                    await _context.SaveChangesAsync();
                }

                // خصمٌ من صندوقِ المشتريات بعملةِ الصندوق، أو من حساب المحفظة/صندوق
                // العملات حين لم يُوجَّه مالٌ إلى خزنةٍ بعينها.
                if (paid > 0)
                {
                    var note = $"فاتورة مشتريات {invoice.InvoiceNumber} — {invoice.SupplierName}"
                        + (string.IsNullOrWhiteSpace(invoice.PaymentReference)
                            ? $" ({InvoiceCurrency.ChannelLabel(channel, settleCurrency)})"
                            : $" ({InvoiceCurrency.ChannelLabel(channel, settleCurrency)} — {invoice.PaymentReference})");

                    if (box != null)
                    {
                        // لقطةُ التسوية من الحركة نفسها: ما خرج من الصندوق هو ما يُرَدّ
                        // عند الإلغاء، لا سعرُ اليوم الذي تحرّك بعده.
                        var settled = await _cashBoxes.SettleReferenceAsync(
                            box.Id, "Out", paid, money.Currency, settleCurrency, null,
                            "PurchaseInvoice", invoice.Id, note, userId, invoice.Date,
                            money.Rate, settleRate, actorIsSupervisor);
                        invoice.SettlementCurrency = settled.Currency;
                        invoice.SettlementRate = settled.SettlementRate;
                        invoice.SettlementAmount = settled.Amount;
                        await _context.SaveChangesAsync();
                    }
                    else if (viaLedgerAccount)
                        await _cashBoxes.PostForeignAsync(
                            InvoiceCurrency.LedgerAccountFor(settleCurrency, channel),
                            settleCurrency, settleAmount, settleRate, "Out",
                            "PurchaseInvoice", invoice.Id, "1201", note, invoice.Date);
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
                    // الشاهدُ من بابِ التدقيقِ لا بإدخالٍ يدويٍّ: السببُ داخلَ السطرِ
                    // والحالةُ «Failed» تُعدُّ في شاشةِ السجلِّ، وخطأُ الكتابةِ لا يُجهضُ
                    // الفاتورةَ لأنَّ البابَ يبتلعُ نفسَهُ (#279).
                    await _audit.Log("JournalMirrorFailed", "PurchaseInvoicePayable", invoice.Id,
                        $"مقابلُ فاتورةِ الشراءِ لم يُرحَّلْ إلى دفترِ القيدِ: {ex.Message}", "Failed");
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

        public async Task<bool> Delete(int id, int? userId = null, string reason = null)
        {
            var scope = await _branches.CurrentAsync();
            var invoice = await _context.PurchaseInvoices
                .Include(i => i.Items)
                .FirstOrDefaultAsync(i => i.Id == id);
            if (invoice == null) return false;
            _branches.EnsureVisible(scope, invoice.BranchId, "فاتورة المشتريات");

            // الحارسُ قبلَ المعاملةِ: الفاتورةُ التي أدخلَتْ بضاعةً ودفعتْ ثمنَها تركَتْ
            // في كلِّ طبقةٍ سطراً، ومحوُ الرأسِ يترُكُها شواهدَ تتدلّى على رقمٍ لا مستندَ لهُ.
            // والمسوداتُ تخرجُ كما كانتْ تخرجُ: لا أثرَ لها في الدفترِ فلا شاهدَ يُفقَدُ.
            var footprint = await InvoiceDeletionGuard.ProbeAsync(_context, InvoiceDeletionGuard.Purchase, invoice.Id);
            var stated = InvoiceDeletionGuard.NormalizeReason(reason);
            if (stated == null && !footprint.IsClean)
            {
                await _audit.LogRejection("InvoiceDeleteRefused", "PurchaseInvoice", invoice.Id,
                    $"رُفضَ حذفُ فاتورةِ مشترياتٍ «{invoice.InvoiceNumber}»: {footprint.Arabic()} في الدفترِ، والسببُ لم يُسمَّ.");
                throw InvoiceDeletionGuard.Refusal(invoice.InvoiceNumber, footprint);
            }

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                // عكس المخزون
                var products = await LoadProductsAsync(invoice.Items.Select(l => l.ProductId));
                foreach (var line in invoice.Items)
                {
                    if (products.TryGetValue(line.ProductId, out var product))
                    {
                        var q = Math.Round(line.Quantity, 3);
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
                            // العكسُ بعملةِ الأصلِ لا بعملةِ بطاقةٍ أُعيدَ تسعيرُها بينَ
                            // الفاتورةِ وإلغائِها: وإلا خرجَ من الرفِّ رقمٌ بلسانٍ آخرَ.
                            CostCurrency = InvoiceCurrency.Normalize(invoice.Currency),
                            Notes = InvoiceDeletionGuard.MovementNote(
                                $"إلغاء فاتورة مشتريات {invoice.InvoiceNumber}", stated),
                            UserId = userId,
                            EnforceAvailability = false,
                            DrainAnyWarehouse = true,
                        });

                        var removed = StockService.QtyMoved(created);
                        // المتوسط يُعاد بعد الخصم: الشراء المحذوف يخرج من الوعاء بما
                        // كلفه فعلاً، فيبقى الباقي بتكلفته الحقيقية لا بسعر الجولة.
                        // و«ما كلَّفَهُ» يُقرَأُ بعملةِ البطاقةِ: بطاقةٌ تحوَّلَتْ إلى
                        // دولارٍ بعدَ أن دُفِعَتْ هذهِ ليرةً لا تُطرَحُ منها ليرةٌ خاماً،
                        // وإلّا سالَ الوعاءُ إلى السالبِ فبقيَ المتوسطُ لا يتحرَّكُ.
                        if (removed > 0)
                        {
                            var liraPerUnit = await AccountingService.TranslationRateAsync(_context,
                                invoice.Currency, product.PriceCurrency, line.ExchangeRate, invoice.Date);
                            var costBefore = product.CostPrice;
                            var costBasis = AccountingService.ApplyRemovalCost(product, removed, line.UnitCost,
                                invoice.Currency, liraPerUnit);
                            // العكسُ كتابةٌ في البطاقةِ له شاهدٌ كالإثباتِ: بطاقةٌ تغيَّرَ
                            // ثمنُها لأنَّ مستنداً لُغِيَ تسألُ أيُّ رقمٍ بقيَ ولماذا —
                            // والعكسُ لا يرقى باليقينِ أبداً، فمحوُ فاتورةٍ ليس إثباتاً.
                            if (costBasis != CostWriteBasis.Rejected)
                                await _cost.RecordAsync(product, costBefore, product.CostConfidence,
                                    "Reversal", invoice.InvoiceNumber, costBasis, userId,
                                    note: $"عكسُ سطرِ شراءٍ {removed:0.00###} من «{product.Name}»");
                        }

                    }
                }

                // قيد الموردون (إن طُرِّب للفاتورة) يُعكس بقيد معاكس لا بالحذف: اليومية
                // تبقى مقروءة وتُظهر أن الفاتورة لُغيت، والأرصدة تُصحَّح بالمحرك نفسه.
                await ReversePayableAsync(invoice, userId);

                // المدفوع نقداً كان قد خرج من الصندوق عند الإصدار؛ بلا هذا العكس يبقى
                // الخارج مصروفاً لا سند له (وهو ما ترك الصناديق تتورّم في قاعدة التجربة).
                await _cashBoxes.ReverseSettlementAsync("PurchaseInvoice", invoice.Id, userId,
                    $"فاتورة مشتريات {invoice.InvoiceNumber}");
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

                // الشاهدُ بعدَ الالتزامِ: سطرٌ يرجعُ معَ المعاملةِ ليس شاهداً على حدثٍ،
                // والنقضُ الذي وقَعَتْ لهُ يدٌ بسببٍ هو الحدثُ الذي يجبُ أن يُقرَأَ بعدَ شهرٍ.
                if (stated != null)
                    await _audit.Log("InvoiceDeleteOverridden", "PurchaseInvoice", invoice.Id,
                        InvoiceDeletionGuard.DeletionWitness(invoice.InvoiceNumber, footprint, stated));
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
            // الليرةُ المدفوعة فعلاً لا الدولار المكتوب: صندوقُ الليرة خرج منه عددٌ
            // من الليرات بسعر يومه، والميزانُ يقرأ ذلك لا قيمةَ السطور.
            PaidBase = i.SettlementAmount.HasValue && i.SettlementRate.HasValue
                ? InvoiceCurrency.Round(i.SettlementAmount.Value * i.SettlementRate.Value)
                : InvoiceCurrency.Round(i.PaidAmount * (i.ExchangeRate > 0 ? i.ExchangeRate : 1m)),
            SettlementCurrency = i.SettlementCurrency,
            SettlementRate = i.SettlementRate,
            SettlementAmount = i.SettlementAmount,
            PaymentChannel = i.PaymentChannel,
            PaymentChannelLabel = InvoiceCurrency.ChannelLabel(i.PaymentChannel, i.Currency),
            PaymentReference = i.PaymentReference,
            CashBoxId = i.CashBoxId,
            CashBoxName = i.CashBox?.Name,
            WarehouseId = i.WarehouseId,
            WarehouseName = i.Warehouse?.Name,
            BranchId = i.BranchId,
            Notes = i.Notes,
            CreatedBy = i.CreatedBy,
            CreatedAt = i.CreatedAt,
            Items = i.Items?.Select(x => new PurchaseInvoiceItemDetailDto
            {
                Id = x.Id,
                ProductId = x.ProductId,
                ProductName = x.ProductName,
                ProductCode = x.ProductCode,
                Quantity = x.Quantity,
                UnitCost = x.UnitCost,
                LineTotal = x.LineTotal,
                ExchangeRate = x.ExchangeRate,
                PriceSyp = x.PriceSyp
            }).ToList() ?? new List<PurchaseInvoiceItemDetailDto>()
        };
    }
}
