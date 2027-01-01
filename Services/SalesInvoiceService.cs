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
        private readonly AuditService _audit;

        public SalesInvoiceService(AppDbContext context, CashBoxService cashBoxes,
            StockService stock, AccountingService accounting, ILogger<SalesInvoiceService> logger,
            BranchScopeService branches, AuditService audit)
        {
            _context = context;
            _cashBoxes = cashBoxes;
            _stock = stock;
            _accounting = accounting;
            _logger = logger;
            _branches = branches;
            _audit = audit;
        }

        public async Task<object> GetAll(string search = null, int page = 1, int pageSize = 20, int? branchId = null)
        {
            // نفسُ عقدِ الشراءِ: السالبُ لا يعبرُ إلى LIMIT، والصفرُ لا يُقرأ صفحةً فارغةً،
            // والرقمُ السليمُ (٧ مثلاً) لا يُقلَّمُ — الحارسُ يردُّ المتطرّفَ لا العاملَ.
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 20);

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
                .Skip(Paging.Offset(page, pageSize))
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
                    SettlementCurrency = i.SettlementCurrency,
                    SettlementRate = i.SettlementRate,
                    SettlementAmount = i.SettlementAmount,
                    PaymentChannel = i.PaymentChannel,
                    CashBoxName = i.CashBox != null ? i.CashBox.Name : null,
                    BranchId = i.BranchId,
                    ItemsCount = i.Items.Count
                })
                .ToListAsync();

            // أيُّ فاتورةٍ على الدفترِ يُعرَفُ قبلَ الضغطَةِ لا بعدَ الرفضِ: شاشةٌ تسألُ
            // «حذفُ الفاتورةِ؟» ثم تُخبِرُ أنَّ الحذفَ ممتنعٌ وعدَتْ بسحبِها، والموظّفُ
            // الذي يُفاجَأُ بالعلّةِ بعدَ الموافقةِ يظنُّ أنَّ النظامَ معطوبٌ فيعيدُ الكرّة.
            var stamped = await InvoiceDeletionGuard.StampedAsync(_context, InvoiceDeletionGuard.Sales,
                data.Select(d => d.Id).ToList());
            foreach (var row in data) row.HasLedgerEffect = stamped.Contains(row.Id);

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

        public async Task<SalesInvoiceDetailDto> Create(CreateSalesInvoiceDto dto, int? userId,
            bool actorIsSupervisor = false)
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
                var priceCurrencies = new List<string>();
                decimal subTotal = 0;
                var products = await LoadProductsAsync(dto.Items.Select(l => l.ProductId));
                var issued = new List<MaterialMovement>();
                // سطرٌ وحركاتُهُ: الفهرسُ على السطرِ لا على الرأسِ هو ما يمنعُ تكرارَ
                // الحركةِ في قاعدةِ البياناتِ، ومعرّفُ السطرِ لا وُجِدَ قبلَ الحفظِ.
                var issuedByLine = new List<(SalesInvoiceItem Item, List<MaterialMovement> Movements)>();

                foreach (var line in dto.Items)
                {
                    if (!products.TryGetValue(line.ProductId, out var product))
                        throw new Exception($"المادة رقم {line.ProductId} غير موجودة");
                    // مادة معطّلة لا تُباع: بقيت في فاتورة بعد تعطيلها فقد طُبعت بسعر
                    // ملغى ونُقِص مخزون لا يُستبدل، والعميل يرى بنداً لم يعد موجوداً.
                    if (!product.IsActive)
                        throw new Exception($"المادة «{product.Name}» معطّلة — أعِد تفعيلها من بطاقة المادة إن كنت تقصد بيعها");

                    // عملةُ السعر من البطاقة لا من الخانة: رقمٌ ليرٌ في فاتورةٍ دولارية
                    // يُقوَّم بعشرات الأضعاف بصمت.
                    priceCurrencies.Add(product.PriceCurrency);

                    // الكميةُ تُقرَّبُ إلى اتّساعِ العمودِ لا إلى صحاحٍ: من قُرِّبتْ هنا
                    // غيرَ ما على السطرِ كُتِبَ الإيرادُ رقماً والصادرُ رقماً آخر.
                    var qty = Math.Round(line.Quantity, 3);
                    if (product.Quantity < qty)
                        throw new Exception($"الكمية غير كافية للمادة: {product.Name} (المتوفر {product.Quantity})");

                    var lineTotal = Math.Round(qty * line.UnitPrice, 2);
                    subTotal += lineTotal;

                    var item = new SalesInvoiceItem
                    {
                        ProductId = product.Id,
                        ProductName = product.Name,
                        ProductCode = product.Code,
                        Quantity = qty,
                        UnitPrice = line.UnitPrice,
                        LineTotal = lineTotal
                    };
                    items.Add(item);

                    if (qty > 0)
                    {
                        // الصادر من الرفّ المُسمّى لا من سواه: لو نُقصت بطاقةٌ صحيحة
                        // وبقي الرفّ ممتلئاً لكذب أحدهما على الجرد القادم.
                        // والثمنُ لا يُلصَقُ هنا: البطاقةُ قد تتغيَّرُ قبلَ أنْ يُختمَ
                        // المستندُ، فلقطةُ السطرِ أدناه هي مالكةُ الرقمِ الوحيدَةُ.
                        var movements = await _stock.PostAsync(new StockPosting
                        {
                            Product = product,
                            WarehouseId = warehouseId,
                            Direction = "Out",
                            Quantity = qty,
                            ReferenceType = "SalesInvoice",
                            Notes = $"بند فاتورة مبيعات {clientName}",
                            UserId = userId,
                            EnforceAvailability = true,
                        });
                        issued.AddRange(movements);
                        issuedByLine.Add((item, movements));
                    }

                    // توافق مع جدول Sales القديم
                    _context.Sales.Add(new Sale
                    {
                        ProductId = product.Id,
                        ProductName = product.Name,
                        ModelNumber = product.ModelNumber,
                        SerialNumber = product.SerialNumber,
                        Quantity = qty,
                        UnitSellPrice = line.UnitPrice,
                        Total = lineTotal,
                        Currency = GoodsPricing.Effective(product.PriceCurrency),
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

                // عملةُ المستند تُقرأ من موادّه لا من خانةٍ في الطلب: البضاعة تُسعَّر
                // بالدولار، وما لم تُحوَّل بطاقةٌ صراحةً يبقى سعرُها ليرياً كما كُتب يومَ
                // كُتب. والسعرُ محفوظٌ لا مستعاد — الفاتورة تُقرأ بما قُوّمت به حين
                // وُقّعت، لا بما يساويه الدولار اليوم.
                var currency = GoodsPricing.ResolveDocumentCurrency(priceCurrencies);
                if (!string.IsNullOrWhiteSpace(dto.Currency) &&
                    InvoiceCurrency.Normalize(dto.Currency) != currency)
                    throw new Exception(
                        $"أسعار مواد هذه الفاتورة بـ{InvoiceCurrency.Label(currency)} فلا تُختم بعملة {InvoiceCurrency.Label(dto.Currency)} — " +
                        "حوّل سعر المادة من بطاقتها أو اجعل لكل عملةٍ فاتورتها");

                var channel = InvoiceCurrency.NormalizeChannel(dto.PaymentChannel);
                var moment = dto.Date ?? DateTime.Now;
                // السعرُ من بابٍ واحدٍ: من كتبَهُ في الطلبِ لا يملِكُهُ إلا برمزٍ صريحٍ،
                // ومن تركَهُ مُفارغاً أخَذَ سعرَ الدفترِ — والفاتورةُ تُقيَّمُ بسعرِ ما
                // دُفِعَ لا بسعرِ ما شاءَ القابضُ.
                var rate = await _cashBoxes.BookedRateAsync(currency, moment,
                    dto.ExchangeRate > 0 ? dto.ExchangeRate : (decimal?)null, userId);
                if (InvoiceCurrency.IsForeign(currency) && rate <= 0m)
                    throw new Exception(
                        $"لا سعر صرفٍ مسجَّل لـ{InvoiceCurrency.Label(currency)} بتاريخ {moment:yyyy-MM-dd} — " +
                        "سجّله من شاشة أسعار الصرف ثم احفظ الفاتورة");
                var money = CurrencyConverter.ToBase(total, currency, rate);

                // لقطةُ كلِّ سطرٍ من سعرِ المستندِ نفسِهِ: رأسٌ وسطورُهُ رقماً واحداً يومَ
                // التوقيعِ، فلو أُعيدَ حسابُ السطرِ عندَ القراءةِ لتحرَّكَ ما وُقِّعَ بمجرَّدِ
                // دخولِ سعرِ صباحٍ جديدٍ، وقرأَ الميزانُ فاتورةً لم يرها أحدٌ.
                var issuedFor = issuedByLine.GroupBy(x => x.Item)
                    .ToDictionary(g => g.Key, g => g.SelectMany(x => x.Movements).ToList());
                foreach (var signed in items)
                {
                    signed.ExchangeRate = money.Rate;
                    signed.PriceSyp = GoodsPricing.ToBase(signed.UnitPrice, currency, rate);

                    // التكلفةُ تُجمَّدُ معَ السعرِ لا بعدَهُ: بطاقةٌ تُسعَّرُ صباحَ الغدِ لا
                    // تُبدِّلُ ما خرجَ من الرفِّ اليومَ، وقيدُ 5101 الذي يقرَأُ البطاقةَ
                    // الحيّةَ يعيدُ كتابةَ ربحِ ماضٍ لم يره أحدٌ. صفْرُ البطاقةِ «غيرُ
                    // مدوَّنٍ» لا «مجاناً»، فيُترَكُ فارغاً ويُعلَنُ لا يُمَّلُ رقماً.
                    var card = products[signed.ProductId];
                    if (card.CostPrice > 0m)
                    {
                        signed.UnitCostSyp = GoodsPricing.ToBase(card.CostPrice,
                            GoodsPricing.Effective(card.PriceCurrency), rate);
                        signed.CostSource = "Card";
                        // رقمٌ مُجمَّدٌ بيقينٍ مُجمَّدٍ: البطاقةُ تُوقَّعُ أو تُنسَخُ غداً،
                        // وربحُ هذا السطرِ يُقرأُ بما كانَ عليهِ اليقينُ يومَ خرجَ الرفُّ،
                        // لا بما صارَ عليهِ بعدَ أن طُبِعَت الفاتورةُ وُقِّعَت.
                        signed.UnitCostConfidence = CostConfidence.Read(card.CostConfidence);
                    }
                    else
                    {
                        signed.UnitCostSyp = null;
                        signed.CostSource = "Unpriced";
                        signed.UnitCostConfidence = null;
                    }

                    // وسجلُّ الرفِّ نفسِهِ يحملُ اللقطةَ لا البطاقةَ: من قرَأَ الحركةَ بعدَ
                    // شهرٍ يجبُ أنْ يجدَ ثمنَ يومِ الخروجِ لا ثمنَ بطاقةٍ أُعيدَ تسعيرُها،
                    // والصادرُ المجهولُ يبقى مجهولاً في السجلِّ لا صِفراً يُقرأُ ثمنَ شراءٍ.
                    if (issuedFor.TryGetValue(signed, out var lineMovements))
                    {
                        // الحركةُ بعملةِ البطاقةِ، واللقطةُ الليريّةُ مأخوذةٌ من هذا الرقمِ
                        // بعينِهِ بسعرِ المستندِ: ردُّهُ إلى الليرةِ ثمَّ عودتُهُ قرصٌ بينَ
                        // رقمَيْنِ لا يسألُ عنهُما أحدٌ، والمجهولُ يبقى مجهولاً في السجلِّ.
                        var movementCost = card.CostPrice > 0m ? card.CostPrice : (decimal?)null;
                        foreach (var movement in lineMovements)
                        {
                            movement.UnitCost = movementCost;
                            // الرقمُ من البطاقةِ فعملةُ البطاقةِ تُكتَبُ معَهُ: سطرٌ بثمنٍ
                            // بلا عملةٍ يقرَأُهُ الميزانُ ليرةً ولو كانتْ بطاقتُهُ دولاراً.
                            movement.CostCurrency = movementCost.HasValue
                                ? GoodsPricing.Effective(card.PriceCurrency) : null;
                        }
                    }
                }

                var status = string.IsNullOrWhiteSpace(dto.PaymentStatus) ? "Paid" : dto.PaymentStatus;
                var paid = status == "Paid" ? total
                    : status == "Unpaid" ? 0
                    : Math.Min(dto.PaidAmount ?? 0, total);

                // عملةُ المستند شيءٌ وجيبُ المال شيءٌ آخر: فاتورةٌ دولارية تُقبَض ليرةً
                // تدخل خزنة الليرة بعدد الليرات التي دُفعت فعلاً بسعر يومِها، لا بعدد
                // الدولارات المكتوبة على السطور.
                var askedSettle = string.IsNullOrWhiteSpace(dto.SettlementCurrency)
                    ? null
                    : InvoiceCurrency.Normalize(dto.SettlementCurrency);
                var box = (paid > 0 || dto.CashBoxId.HasValue)
                    ? await _cashBoxes.PickSettlementBoxAsync(dto.CashBoxId, branchId,
                        askedSettle ?? currency, channel, "SALES",
                        actorUserId: userId, actorIsSupervisor: actorIsSupervisor, preferCustody: true)
                    : null;
                if (box != null && dto.CashBoxId.HasValue)
                    _branches.EnsureVisible(scope, box.BranchId, "صندوق التحصيل");

                var settleCurrency = InvoiceCurrency.Normalize(box?.Currency ?? askedSettle ?? currency);
                var settleRate = settleCurrency == money.Currency
                    ? money.Rate
                    : await _cashBoxes.BookedRateAsync(settleCurrency, moment,
                        dto.SettlementRate, userId);
                var settleAmount = paid > 0
                    ? CurrencyConverter.Convert(paid, money.Currency, money.Rate, settleCurrency, settleRate)
                    : 0m;

                // لا صندوقَ بعملةِ المال: المالُ في حسابِ الدفتر لا في يدِ الموظف، كما كان
                // قبل فصل صناديقِ العملات — ورفضُ البيع لأن إعدادَ صندوقٍ لم يكتمل عقابٌ على ترقية.
                var viaLedgerAccount = box == null;

                var invoice = new SalesInvoice
                {
                    InvoiceNumber = invoiceNumber,
                    ClientId = dto.ClientId,
                    ClientName = clientName,
                    ClientPhone = clientPhone,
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

                _context.SalesInvoices.Add(invoice);
                await _context.SaveChangesAsync();

                // الصادر كُتب قبل أن وُلد رقم الفاتورة: المرجع يُلحَق الآن فتُربَط
                // الحركة بوثيقتها، ويُعكَس أثرها بها عند الإلغاء.
                if (issued.Count > 0)
                {
                    StockService.StampReference(issued, invoice.Id);
                    foreach (var (item, movements) in issuedByLine)
                        StockService.StampSourceLine(movements, item.Id);
                    await _context.SaveChangesAsync();
                }

                if (paid > 0)
                {
                    var note = $"فاتورة مبيعات {invoice.InvoiceNumber} — {invoice.ClientName}"
                        + (string.IsNullOrWhiteSpace(invoice.PaymentReference)
                            ? $" ({InvoiceCurrency.ChannelLabel(channel, settleCurrency)})"
                            : $" ({InvoiceCurrency.ChannelLabel(channel, settleCurrency)} — {invoice.PaymentReference})");

                    if (box != null)
                    {
                        // لقطةُ التسوية من الحركة نفسها لا من الطلب: ما كُتب في الصندوق
                        // هو ما دُفع، ومن يعكس الفاتورة لاحقاً يعكس هذا الرقم لا سعرَ اليوم.
                        var settled = await _cashBoxes.SettleReferenceAsync(
                            box.Id, "In", paid, money.Currency, settleCurrency, null,
                            "SalesInvoice", invoice.Id, note, userId, invoice.Date,
                            money.Rate, settleRate, actorIsSupervisor);
                        invoice.SettlementCurrency = settled.Currency;
                        invoice.SettlementRate = settled.SettlementRate;
                        invoice.SettlementAmount = settled.Amount;
                        await _context.SaveChangesAsync();
                    }
                    else if (viaLedgerAccount)
                        await _cashBoxes.PostForeignAsync(
                            InvoiceCurrency.LedgerAccountFor(settleCurrency, channel),
                            settleCurrency, settleAmount, settleRate, "In",
                            "SalesInvoice", invoice.Id, "4101", note, invoice.Date);
                }

                // تكلفة البضاعة المباعة: مدين 5101 | دائن 1201، من لقطةِ السطرِ لا من
                // البطاقةِ الحيّةِ — ما خرجَ من الرفِّ كُتِبَ مرّةً واحدةً.
                var costedLines = items.Count(i => i.UnitCostSyp.HasValue);
                var unpricedLines = items.Count - costedLines;
                invoice.CostingStatus = unpricedLines > 0 ? "CostPending" : "Confirmed";
                try
                {
                    var cogsReference = $"AUTO-COGS-{invoice.Id}";
                    if (!await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == cogsReference))
                    {
                        // السطرُ بلا لقطةٍ لا يدخلُ القيدَ: صفرٌ مكتوبٌ مكانَ مجهولٍ يُنقصُ
                        // التكلفةَ ويُعلي ربحاً لا شاهدَ لهُ، والفرجُ في تسويةٍ تُدخِلُ
                        // ثمنَ الشراءِ لا في اختراعِهِ هُنا. والتقريبُ قاعدةُ المالِ الواحدةِ
                        // (نصفُ القرشِ إلى الأعلى) لا قاعدةُ .NET الافتراضيةُ إلى الزوجي،
                        // ففرقُ قرشٍ بينَ السطرِ والدفترِ يسألُهُ الميزانُ ولا يشرحُهُ أحدٌ.
                        var cogs = InvoiceCurrency.Round(items
                            .Where(i => i.UnitCostSyp.HasValue)
                            .Sum(i => i.Quantity * i.UnitCostSyp.Value));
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
                    // الفاتورةُ صحيحةٌ فلا تُلغى لأنَّ الدفترَ تعذَّرَ، لكنَّ الشاهدَ لا
                    // يُكتبُ بيدِ الطلبِ: إدخالٌ مباشرٌ بلا سببٍ ولا حالةٍ لا يعدُّهُ
                    // عدّادُ الفشلِ في شاشةِ السجلِّ، ولو أخطأَ لكانَ أجهضَ الفاتورةَ (#279).
                    // والحالةُ تُخبَرُ لا تُكتَمُ: «نجحتِ الفاتورةُ» مع قيدٍ لم يُرحَّلْ
                    // مالٌ خرجَ من الرفِّ بلا دفترٍ، وهي أوّلُ ما يسألُهُ الميزانُ.
                    invoice.CostingStatus = "JournalPending";
                    await _audit.Log("JournalMirrorFailed", "SalesInvoiceCOGS", invoice.Id,
                        $"تكلفةُ مبيعاتِ الفاتورةِ لم تُرحَّلْ إلى دفترِ القيدِ: {ex.Message}", "Failed");
                }
                await _context.SaveChangesAsync();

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

        public async Task<bool> Delete(int id, int? userId = null, string reason = null)
        {
            var scope = await _branches.CurrentAsync();
            var invoice = await _context.SalesInvoices
                .Include(i => i.Items)
                .FirstOrDefaultAsync(i => i.Id == id);
            if (invoice == null) return false;
            // الحذف أولًا قبل المرجوع: إلغاءُ فاتورةِ مركزٍ آخر يُنقص مخزناً ويزيد
            // رصيداً في خزنة لا يملكها الموظّف — أثرٌ ماليٌّ كامل بلا رؤية.
            _branches.EnsureVisible(scope, invoice.BranchId, "فاتورة البيع");

            // الحارسُ قبلَ المعاملةِ لا داخلَها: من فتحَ معاملةً ثم رفضَ تركَ في المتتبِّعِ
            // حركاتٍ تنتظرُ يدًا تحفظُها، والرافضُ الحقُّ أن يخرجَ ولم يمسَّ رقماً.
            // والمسوداتُ لا تُمنَعُ: التي لم تُخرجْ رفًّا ولم تُرحِّلْ قيداً تذهبُ بيدٍ
            // واحدةٍ، لأنَّ محوَها لا يُفقِدُ الدفترَ شاهداً.
            var footprint = await InvoiceDeletionGuard.ProbeAsync(_context, InvoiceDeletionGuard.Sales, invoice.Id);
            var stated = InvoiceDeletionGuard.NormalizeReason(reason);
            if (stated == null && !footprint.IsClean)
            {
                await _audit.LogRejection("InvoiceDeleteRefused", "SalesInvoice", invoice.Id,
                    $"رُفضَ حذفُ فاتورةِ بيعٍ «{invoice.InvoiceNumber}»: {footprint.Arabic()} في الدفترِ، والسببُ لم يُسمَّ.");
                throw InvoiceDeletionGuard.Refusal(invoice.InvoiceNumber, footprint);
            }

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var products = await LoadProductsAsync(invoice.Items.Select(l => l.ProductId));
                foreach (var line in invoice.Items)
                {
                    if (products.TryGetValue(line.ProductId, out var product))
                    {
                        var q = Math.Round(line.Quantity, 3);
                        if (q <= 0) continue;

                        // البضاعة ترجع إلى الرفّ الذي خرجت منه بحركةٍ معاكسة، لا بتعديل
                        // الرقم في البطاقة: الفاتورة الملغاة تبقى مقروءة في السجل.
                        // والعائدُ بثمنِ ما خرجَ لا بثمنِ البطاقةِ اليومَ: لو رجعتِ المِتراتُ
                        // بتكلفةٍ أُعيدَ تسعيرُها بعدَ البيعِ عادَ الرفُّ برقمٍ لا يساوي ما
                        // نُقِصَ منهُ، فبقيَ في وعاءِ المتوسطِ فارقٌ لا يشرحُهُ مستندٌ.
                        // ومن لا لقطةَ لسطرِهِ (قديمٌ قبلَ الأعمدةِ، أو بطاقةٌ بلا ثمنٍ)
                        // يبقى مجهولاً في السجلِّ: بطاقةُ اليومِ رقمٌ آخرُ لا شاهدَ لهُ هنا.
                        await _stock.PostAsync(new StockPosting
                        {
                            Product = product,
                            WarehouseId = invoice.WarehouseId,
                            Direction = "In",
                            Quantity = q,
                            ReferenceType = "SalesInvoiceCancel",
                            ReferenceId = invoice.Id,
                            UnitCost = line.UnitCostSyp.HasValue
                                ? GoodsPricing.PriceFromLira(line.UnitCostSyp.Value,
                                    GoodsPricing.Effective(product.PriceCurrency), invoice.ExchangeRate)
                                : (decimal?)null,
                            // اللقطةُ الليريّةُ حُوِّلَت إلى عملةِ البطاقةِ في السطرِ السابقِ:
                            // فتسميتُها عملةَ البطاقةِ شهادةٌ لا قرينٌ، وتركُها فارغةً يُقرَأُ ليرةً.
                            CostCurrency = line.UnitCostSyp.HasValue
                                ? GoodsPricing.Effective(product.PriceCurrency) : null,
                            Notes = InvoiceDeletionGuard.MovementNote(
                                $"إلغاء فاتورة مبيعات {invoice.InvoiceNumber}", stated),
                            UserId = userId,
                            EnforceAvailability = false,
                        });
                    }
                }

                // الإلغاء يُبطل الأثر المالي بقسطين معاكسين لا بمحوه: المقبوض يبقى في
                // الصندوق سنداً يحكي أنه قُبض ثم لُغي، وقيد التكلفة (AUTO-COGS) يُردّ
                // وإلا بقي 5101 مديناً بتكلفة بضاعة رجعت للرفّ.
                await _cashBoxes.ReverseSettlementAsync("SalesInvoice", invoice.Id, userId,
                    $"فاتورة مبيعات {invoice.InvoiceNumber}");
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
                    // الرفُّ رجعَ والقيدُ لم ينعكِس: 5101 يبقى مديناً بتكلفةٍ على الرفِّ،
                    // والشاشةُ التي لا تسألُ إلا البطاقةَ تراه ربحاً ناقصاً بلا سببٍ.
                    await _audit.Log("JournalMirrorFailed", "SalesInvoiceCOGS", invoice.Id,
                        $"عكسُ قيدِ تكلفةِ الفاتورةِ لم يُرحَّلْ إلى دفترِ القيدِ: {ex.Message}", "Failed");
                }

                _context.SalesInvoices.Remove(invoice);
                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                // الشاهدُ بعدَ الالتزامِ: سطرُ تدقيقٍ يُكتبُ ثم يرجعُ معَ المعاملةِ ليس
                // شاهداً على شيءٍ حدثَ. والمسودَةُ التي لا سببَ لها لا تُشهَدُ: لم يمحُ
                // أحدٌ رقماً كانَ يقرؤُهُ الدفترُ.
                if (stated != null)
                    await _audit.Log("InvoiceDeleteOverridden", "SalesInvoice", invoice.Id,
                        InvoiceDeletionGuard.DeletionWitness(invoice.InvoiceNumber, footprint, stated));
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
            // المقبوضُ بالليرة من لقطةِ التسوية حيث وُجدت: ضربُ الدولار بسعرِ المستند
            // يعطي قيمةً صحيحةً للمستند لكنه لا يقول كم دخل الجيب فعلاً.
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
            CostingStatus = i.CostingStatus,
            CreatedAt = i.CreatedAt,
            Items = i.Items?.Select(x => new SalesInvoiceItemDetailDto
            {
                Id = x.Id,
                ProductId = x.ProductId,
                ProductName = x.ProductName,
                ProductCode = x.ProductCode,
                Quantity = x.Quantity,
                UnitPrice = x.UnitPrice,
                LineTotal = x.LineTotal,
                ExchangeRate = x.ExchangeRate,
                PriceSyp = x.PriceSyp,
                UnitCostSyp = x.UnitCostSyp,
                CostSource = x.CostSource,
                UnitCostConfidence = x.UnitCostConfidence
            }).ToList() ?? new List<SalesInvoiceItemDetailDto>()
        };
    }
}
