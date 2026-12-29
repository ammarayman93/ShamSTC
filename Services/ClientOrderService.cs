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
    /// <summary>
    /// طلبات شراء بوابة العميل: إنشاؤها بأسعار منسوخة، معالجتها من شاشة الموظف،
    /// وتحويلها فاتورة بيع عبر SalesInvoiceService نفسه — فلا مسار ثانٍ للمخزون
    /// ولا قيد تكلفة يختلف عن فاتورة تُكتب يدوياً.
    /// </summary>
    public class ClientOrderService
    {
        public const int MaxLines = 50;

        // العميل الذي يملك عشرات الطلبات المفتوحة يستخدم البوابة كسلة مهملات؛ الحدّ
        // هنا يُبقي شاشة الموظف مقروءة بلا منع الطلب المشروع.
        private const int MaxOpenPerClient = 10;

        private static readonly string[] OpenStatuses = { "New", "Accepted" };
        private static readonly string[] StaffStatuses = { "New", "Accepted", "Rejected", "Cancelled", "Converted" };

        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly BranchScopeService _branches;

        public ClientOrderService(AppDbContext context, AuditService audit, BranchScopeService branches)
        {
            _context = context;
            _audit = audit;
            _branches = branches;
        }

        public async Task<ClientOrderDetailDto> Create(int clientId, CreateClientOrderDto dto)
        {
            if (dto == null) throw new Exception("بيانات الطلب غير صالحة");

            var lines = (dto.Items ?? new List<ClientOrderLineDto>())
                .Where(l => l != null && l.ProductId > 0)
                .GroupBy(l => l.ProductId)
                .Select(g => new { ProductId = g.Key, Quantity = g.Sum(l => l.Quantity) })
                .ToList();

            if (lines.Count == 0) throw new Exception("اختر مادة واحدة على الأقل");
            if (lines.Count > MaxLines) throw new Exception($"الطلب حتى {MaxLines} مادة");

            var open = await _context.ClientOrders
                .CountAsync(o => o.ClientId == clientId && OpenStatuses.Contains(o.Status));
            if (open >= MaxOpenPerClient)
                throw new Exception($"لديك {open} طلباً قيد المعالجة — انتظر ردها أو ألغِ ما لا تريده");

            var ids = lines.Select(l => l.ProductId).ToList();
            var products = (await _context.Products.AsNoTracking()
                    .Where(p => ids.Contains(p.Id)).ToListAsync())
                .ToDictionary(p => p.Id);

            var items = new List<ClientOrderItem>();
            var priceCurrencies = new List<string>();
            decimal subTotal = 0;

            foreach (var line in lines)
            {
                if (line.Quantity <= 0) throw new Exception("الكمية يجب أن تكون أكبر من صفر");

                if (!products.TryGetValue(line.ProductId, out var p))
                    throw new Exception("إحدى المواد غير موجودة في المتجر");

                // مادة معطّلة أو بلا سعر ليست للبيع، والرفض بالاسم لأن العميل لا يرى المعرّفات
                if (!p.IsActive) throw new Exception($"المادة «{p.Name}» لم تعد متاحة");
                if (p.SellPrice <= 0)
                    throw new Exception($"المادة «{p.Name}» بلا سعر محدد — راجع الإدارة لتعبئة سعرها");

                // الطلب وعد بالشراء لا حجز للمخزون: التحويل هو الذي يُنقص الكمية. لكن
                // قبول طلب بكمية غير موجودة أصلاً يولّد طلباً لا يمكن تنفيذه أبداً.
                if (line.Quantity > p.Quantity)
                    throw new Exception($"المتوفر من «{p.Name}» {p.Quantity} فقط، وطلبت {line.Quantity:0.###}");

                var lineTotal = Math.Round(line.Quantity * p.SellPrice, 2);
                subTotal += lineTotal;

                // الطلبُ وعدٌ بسعر البطاقة: عملتُه تُقرأ من مواده لا من جهاز العميل،
                // وإلا جُمعت ليراتٌ ودولاراتٌ في رقمٍ واحد عند التحويل إلى فاتورة.
                priceCurrencies.Add(p.PriceCurrency);

                items.Add(new ClientOrderItem
                {
                    ProductId = p.Id,
                    ProductName = p.Name,
                    Quantity = line.Quantity,
                    UnitPrice = p.SellPrice,
                    LineTotal = lineTotal,
                });
            }

            var order = new ClientOrder
            {
                OrderNumber = await GenerateNumber(),
                ClientId = clientId,
                Status = "New",
                SubTotal = Math.Round(subTotal, 2),
                Total = Math.Round(subTotal, 2),
                Currency = GoodsPricing.ResolveDocumentCurrency(priceCurrencies),
                Notes = Trim(dto.Notes, 1000),
                CreatedAt = DateTime.Now,
                Items = items,
            };

            _context.ClientOrders.Add(order);
            await _context.SaveChangesAsync();

            await _audit.Log("CreateOrder", "ClientOrder", order.Id,
                $"{order.OrderNumber}: {items.Count} مادة بإجمالي {order.Total:0.##}");

            return await GetForStaff(order.Id);
        }

        public async Task<List<ClientOrderSummaryDto>> ListForClient(int clientId)
        {
            return await _context.ClientOrders.AsNoTracking()
                .Where(o => o.ClientId == clientId)
                .OrderByDescending(o => o.CreatedAt)
                .Take(100)
                .Select(o => new ClientOrderSummaryDto
                {
                    Id = o.Id,
                    OrderNumber = o.OrderNumber,
                    Status = o.Status,
                    Total = o.Total,
                    // عبارةٌ تُترجم في SQL: لا عملةً محفوظة = طلبٌ قديم بالليرة.
                    Currency = o.Currency == null || o.Currency == "" ? InvoiceCurrency.Base : o.Currency,
                    ItemsCount = o.Items.Count,
                    CreatedAt = o.CreatedAt,
                    HandledAt = o.HandledAt,
                    InvoiceNumber = o.SalesInvoice != null ? o.SalesInvoice.InvoiceNumber : null,
                })
                .ToListAsync();
        }

        public async Task<ClientOrderDetailDto> GetForClient(int id, int clientId)
        {
            var exists = await _context.ClientOrders.AsNoTracking()
                .AnyAsync(o => o.Id == id && o.ClientId == clientId);
            return exists ? await GetForStaff(id) : null;
        }

        /// <summary>
        /// إلغاء العميل طلبه. مسموح ما دام لم يتحوّل فاتورة: بعد التحويل صار له أثر
        /// محاسبي، وإلا أُلغيت فاتورة بالضغط على زر في بوابة العميل.
        /// </summary>
        public async Task<ClientOrderDetailDto> CancelByClient(int id, int clientId, string reason)
        {
            var order = await _context.ClientOrders
                .FirstOrDefaultAsync(o => o.Id == id && o.ClientId == clientId);
            if (order == null) return null;

            if (!OpenStatuses.Contains(order.Status))
                throw new Exception(order.Status == "Converted"
                    ? "الطلب تحوّل فاتورة — لا يُلغى من البوابة، راجع الإدارة"
                    : "الطلب مُعالَج بالفعل ولا يمكن إلغاؤه");

            order.Status = "Cancelled";
            order.HandledAt = DateTime.Now;
            order.StaffNotes = string.IsNullOrWhiteSpace(reason) ? "ألغاه العميل من بوابته" : Trim(reason, 1000);
            await _context.SaveChangesAsync();

            await _audit.Log("CancelOrder", "ClientOrder", order.Id,
                $"{order.OrderNumber}: إلغاء من بوابة العميل");
            return await GetForStaff(order.Id);
        }

        public async Task<object> ListForStaff(string status, string search, int page, int pageSize)
        {
            // لا Include: الإسقاط يحوّل o.Items.Count إلى استعلام فرعي، والـ Include
            // فوقه يحمّل أسطر الطلب كلها في الذاكرة لصفحة من عشرين طلباً.
            var scope = await _branches.CurrentAsync();
            var q = _branches.FilterByClient(_context.ClientOrders.AsNoTracking(), scope, o => o.ClientId);

            if (!string.IsNullOrWhiteSpace(status) && StaffStatuses.Contains(status))
                q = q.Where(o => o.Status == status);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(o => o.OrderNumber.Contains(s)
                    || (o.Client != null && (o.Client.FullName.Contains(s) || o.Client.Username.Contains(s)
                        || o.Client.Phone.Contains(s))));
            }

            var total = await q.CountAsync();
            var rows = await q.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id)
                .Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize)
                .Select(o => new ClientOrderSummaryDto
                {
                    Id = o.Id,
                    OrderNumber = o.OrderNumber,
                    Status = o.Status,
                    Total = o.Total,
                    Currency = o.Currency == null || o.Currency == "" ? InvoiceCurrency.Base : o.Currency,
                    ItemsCount = o.Items.Count,
                    CreatedAt = o.CreatedAt,
                    HandledAt = o.HandledAt,
                    InvoiceNumber = o.SalesInvoice != null ? o.SalesInvoice.InvoiceNumber : null,
                })
                .ToListAsync();

            // العدّادات على نفس النطاق: «۱۲ طلباً جديداً» لمراكز الجار تُدار كعملٍ ناقص.
            var counts = await _branches
                .FilterByClient(_context.ClientOrders.AsNoTracking(), scope, o => o.ClientId)
                .GroupBy(o => o.Status)
                .Select(g => new { status = g.Key, count = g.Count() }).ToListAsync();

            return new { data = rows, total, page, pageSize, counts };
        }

        public async Task<ClientOrderDetailDto> GetForStaff(int id)
        {
            // كبقية المستندات: السطر يحتفظ باسمه ورمزه، ولا حاجة لجرّ Product بصورته.
            var o = await _context.ClientOrders.AsNoTracking()
                .Include(x => x.Items)
                .Include(x => x.Client)
                .Include(x => x.SalesInvoice)
                .Include(x => x.HandledUser)
                .FirstOrDefaultAsync(x => x.Id == id);
            if (o == null) return null;

            // الاسم والهاتف والمواد كلها في شاشة الموظف: المعرّف المباشر لا يمرّ بالقائمة.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), o.ClientId, "الطلب");

            var productIds = o.Items.Where(i => i.ProductId.HasValue).Select(i => i.ProductId.Value).ToList();
            var stock = productIds.Count == 0
                ? new Dictionary<int, decimal>()
                : await _context.Products.AsNoTracking()
                    .Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Quantity);

            return new ClientOrderDetailDto
            {
                Id = o.Id,
                OrderNumber = o.OrderNumber,
                Status = o.Status,
                SubTotal = o.SubTotal,
                Total = o.Total,
                // رقمٌ بلا عملته في شاشةٍ تجمع الليرة بالدولار يُقارَن بلا معنى.
                Currency = GoodsPricing.Effective(o.Currency),
                Notes = o.Notes,
                StaffNotes = o.StaffNotes,
                CreatedAt = o.CreatedAt,
                HandledAt = o.HandledAt,
                ClientId = o.ClientId,
                ClientName = o.Client?.FullName ?? o.Client?.Username,
                ClientPhone = o.Client?.Phone,
                HandledByName = o.HandledUser?.FullName,
                SalesInvoiceId = o.SalesInvoiceId,
                // null هنا تعني «الفاتورة حُذفت» لا «لم تُنشأ»: الحالة تحكي الفرق
                InvoiceNumber = o.SalesInvoice?.InvoiceNumber,
                Items = o.Items.Select(i => new ClientOrderLineViewDto
                {
                    ProductId = i.ProductId ?? 0,
                    ProductName = i.ProductName,
                    Quantity = i.Quantity,
                    UnitPrice = i.UnitPrice,
                    LineTotal = i.LineTotal,
                    Available = i.ProductId.HasValue ? stock.GetValueOrDefault(i.ProductId.Value) : (decimal?)null,
                }).ToList(),
            };
        }

        public async Task<ClientOrderDetailDto> SetStatus(int id, UpdateOrderStatusDto dto, int? userId)
        {
            var order = await _context.ClientOrders.FirstOrDefaultAsync(o => o.Id == id);
            if (order == null) return null;

            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), order.ClientId, "الطلب");

            var next = (dto?.Status ?? "").Trim();
            if (next == "Converted")
                throw new Exception("التحويل إلى فاتورة له إجراء مستقلّ يحمل رقم الفاتورة");
            if (next != "Accepted" && next != "Rejected" && next != "Cancelled" && next != "New")
                throw new Exception("حالة غير معروفة");
            if (order.Status == "Converted")
                throw new Exception("الطلب تحوّل فاتورة — عالج الفاتورة نفسها");

            order.Status = next;
            order.HandledAt = DateTime.Now;
            order.HandledBy = userId;
            if (dto?.StaffNotes != null) order.StaffNotes = Trim(dto.StaffNotes, 1000);
            await _context.SaveChangesAsync();

            await _audit.Log("OrderStatus", "ClientOrder", order.Id,
                $"{order.OrderNumber} → {next}" + (string.IsNullOrWhiteSpace(order.StaffNotes) ? "" : $" — {order.StaffNotes}"));
            return await GetForStaff(id);
        }

        /// <summary>
        /// تحويل الطلب فاتورةَ بيع. لا معاملة واحدة تشمل الاثنين: SalesInvoiceService.Create
        /// يفتح معاملته الخاصة، وتداخلها مع معاملة أبطلُ من أن يُصلَّح في الطلب نفسه.
        /// لذلك تُحفظ الفاتورة أولاً ثم يُوسَم الطلب؛ ولو فشل الوسم بقيت الرسالة تحمل رقم
        /// الفاتورة، والتحويل يُرفض عند التكرار بحالة الطلب وببحث احتياطي في ملاحظات الفواتير.
        /// </summary>
        public async Task<SalesInvoiceDetailDto> ConvertToInvoice(int id, ConvertOrderDto dto,
            int? userId, SalesInvoiceService invoices, bool actorIsSupervisor = false)
        {
            var order = await _context.ClientOrders
                .Include(o => o.Items)
                .FirstOrDefaultAsync(o => o.Id == id);
            if (order == null) return null;

            // التحويل فاتورةٌ ومخزونٌ وصندوق: الحارس هنا لا في Create وحده، حتى لا
            // يُقرأ طلب الجار ويُرفض بعد أن تُحسب مواده.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), order.ClientId, "الطلب");

            if (order.Status == "Converted")
                throw new Exception("هذا الطلب محوَّل مسبقاً" +
                    (order.SalesInvoiceId.HasValue ? $" (فاتورة #{order.SalesInvoiceId})" : " — راجع فواتير المبيعات"));
            if (order.Status == "Cancelled" || order.Status == "Rejected")
                throw new Exception("الطلب مرفوض أو ملغى — أعده إلى «جديد» أولاً إن كان قراراً خاطئاً");

            var guard = await _context.SalesInvoices.AsNoTracking()
                .Where(i => i.Notes != null && i.Notes.Contains(order.OrderNumber))
                .Select(i => i.InvoiceNumber).FirstOrDefaultAsync();
            if (guard != null)
                throw new Exception($"تحويل سابق موجود بالفاتورة {guard} — لم تُنشأ فاتورة ثانية");

            var lines = order.Items.ToList();
            if (lines.Count == 0) throw new Exception("الطلب بلا مواد");
            if (lines.Any(l => !l.ProductId.HasValue))
                throw new Exception("إحدى مواد الطلب حُذفت من بطاقة المادة — عدّل الطلب ثم حوّله");

            // عملةُ الطلب كُتبت مع مواده: أسعارُ السطور بها، فلا تُقسم على سعرٍ لتصل
            // إلى الفاتورة. ما يقرّره الموظّف الآن جيبُ المال لا قيمةُ البضاعة.
            var currency = GoodsPricing.Effective(order.Currency);

            var invoice = await invoices.Create(new CreateSalesInvoiceDto
            {
                ClientId = order.ClientId,
                Date = DateTime.Now,
                Tax = dto?.Tax ?? 0,
                Discount = dto?.Discount ?? 0,
                PaymentStatus = string.IsNullOrWhiteSpace(dto?.PaymentStatus) ? "Paid" : dto.PaymentStatus,
                PaidAmount = dto?.PaidAmount,
                Currency = currency,
                ExchangeRate = dto?.ExchangeRate ?? 0,
                SettlementCurrency = dto?.Currency,
                PaymentChannel = dto?.PaymentChannel,
                PaymentReference = dto?.PaymentReference,
                CashBoxId = dto?.CashBoxId,
                Notes = $"طلب شراء {order.OrderNumber}" +
                        (string.IsNullOrWhiteSpace(dto?.Notes) ? "" : $" — {dto.Notes.Trim()}"),
                Items = lines.Select(l => new SalesInvoiceItemDto
                {
                    ProductId = l.ProductId.Value,
                    Quantity = l.Quantity,
                    UnitPrice = l.UnitPrice,
                }).ToList(),
            }, userId, actorIsSupervisor);

            order.Status = "Converted";
            order.SalesInvoiceId = invoice.Id;
            order.HandledAt = DateTime.Now;
            order.HandledBy = userId;
            if (!string.IsNullOrWhiteSpace(dto?.Notes)) order.StaffNotes = Trim(dto.Notes, 1000);

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                await _audit.Log("OrderConvertUnlinked", "ClientOrder", order.Id,
                    $"الفاتورة {invoice.InvoiceNumber} كُتبت ولم تُربط بالطلب {order.OrderNumber}: {ex.Message}", "Failed");
                throw new Exception($"أُنشئت الفاتورة {invoice.InvoiceNumber} لكن تعذّر وسم الطلب — أكّد التحويل من شاشة الفواتير");
            }

            await _audit.Log("ConvertOrder", "ClientOrder", order.Id,
                $"{order.OrderNumber} → فاتورة {invoice.InvoiceNumber} بمبلغ {invoice.Total:0.##}");
            return invoice;
        }

        private static string Trim(string s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            return s.Length <= max ? s : s.Substring(0, max);
        }

        /// <summary>
        /// ترقيم CO-2026-00001 على نفس هيئة SI للمبيعات. القراءة بأحدث رقم نصياً تكفي هنا:
        /// بوابة العميل واجهة واحدة لموزّع واحد، والحلقة المفقودة تظهر برقم موجود مسبقاً
        /// فيُعاد المحاولة، لأن العمود فريد في المخطط.
        /// </summary>
        private async Task<string> GenerateNumber()
        {
            var prefix = $"CO-{DateTime.Now.Year}-";
            var last = await _context.ClientOrders
                .Where(o => o.OrderNumber.StartsWith(prefix))
                .OrderByDescending(o => o.OrderNumber)
                .Select(o => o.OrderNumber).FirstOrDefaultAsync();

            int seq = 1;
            if (last != null && int.TryParse(last.Substring(prefix.Length), out var n)) seq = n + 1;
            return $"{prefix}{seq:D5}";
        }
    }
}
