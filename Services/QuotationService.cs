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
    /// عروض الأسعار: وعاء أسطر ثابتة السعر لا يمسّ المخزون ولا الدفاتر، يتحوّل فاتورة
    /// بيع عبر SalesInvoiceService نفسه — فلا مسار ثانٍ للإنقاص ولا قيد يختلف عن فاتورة
    /// تُكتب يدوياً.
    /// </summary>
    public class QuotationService
    {
        public const int MaxLines = 50;

        private static readonly string[] ListStatuses = { "Draft", "Sent", "Accepted", "Rejected", "Converted" };

        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly BranchScopeService _branches;

        public QuotationService(AppDbContext context, AuditService audit, BranchScopeService branches)
        {
            _context = context;
            _audit = audit;
            _branches = branches;
        }

        public async Task<object> List(string status, string search, int page, int pageSize,
            int? branchId = null)
        {
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 20);
            // بابُ القوائمِ يسقّفُ الأعلى وحدَهُ («Math.Min(pageSize, 100)»)، فـ«0» و«-5»
            // تعبرانِهِ كما هما: السقفُ عندَ البابِ لا يُغني عن حاجزٍ عندَ القراءةِ.

            // لا Include: الإسقاط يحوّل q.Items.Count إلى استعلام فرعي، والـ Include فوقه
            // يحمّل أسطر كل عرض في الذاكرة لصفحة من عشرين عرضاً.
            var scope = await _branches.CurrentAsync();
            // فلتر المالك «مركز كذا» طلبٌ لا أمر: فراغٌ خارج النطاق أخطر من رفض.
            _branches.EnsureFilter(scope, branchId, "الفرع المطلوب");
            var q = _branches.Filter(_context.Quotations.AsNoTracking(), scope, x => x.BranchId);
            if (branchId.HasValue) q = q.Where(x => x.BranchId == branchId.Value);

            if (!string.IsNullOrWhiteSpace(status) && ListStatuses.Contains(status))
                q = q.Where(x => x.Status == status);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(x => x.Number.Contains(s)
                    || (x.ClientName != null && x.ClientName.Contains(s))
                    || (x.Client != null && (x.Client.FullName.Contains(s) || x.Client.Phone.Contains(s))));
            }

            var total = await q.CountAsync();
            var rows = await q.OrderByDescending(x => x.Date).ThenByDescending(x => x.Id)
                .Skip(Paging.Offset(page, pageSize)).Take(pageSize)
                .Select(x => new QuotationListDto
                {
                    Id = x.Id,
                    Number = x.Number,
                    ClientName = x.ClientName,
                    Date = x.Date,
                    ValidUntil = x.ValidUntil,
                    Total = x.Total,
                    // عبارةٌ تُترجم في SQL: لا عملةً محفوظة = عرضٌ قديم بالليرة.
                    Currency = x.Currency == null || x.Currency == "" ? InvoiceCurrency.Base : x.Currency,
                    Status = x.Status,
                    ItemsCount = x.Items.Count,
                    InvoiceNumber = x.SalesInvoice != null ? x.SalesInvoice.InvoiceNumber : null,
                })
                .ToListAsync();

            var counts = await _branches
                .Filter(_context.Quotations.AsNoTracking(), scope, x => x.BranchId)
                .GroupBy(x => x.Status)
                .Select(g => new { status = g.Key, count = g.Count() }).ToListAsync();

            return new { data = rows, total, page, pageSize, counts };
        }

        public async Task<QuotationDetailDto> Get(int id)
        {
            // السطر يحمل اسمه ورمزه لحظة الحفظ، فلا يُجرَّر Product: صورته base64 تُضاف
            // إلى ردّ العرض كاملةً بلا أن يقرأها أحد.
            var q = await _context.Quotations.AsNoTracking()
                .Include(x => x.Items)
                .Include(x => x.Client)
                .Include(x => x.SalesInvoice)
                .Include(x => x.CreatedUser)
                .FirstOrDefaultAsync(x => x.Id == id);
            if (q == null) return null;

            _branches.EnsureVisible(await _branches.CurrentAsync(), q.BranchId, "عرض السعر");

            var ids = q.Items.Where(i => i.ProductId.HasValue).Select(i => i.ProductId.Value).ToList();
            var stock = ids.Count == 0
                ? new Dictionary<int, decimal>()
                : await _context.Products.AsNoTracking()
                    .Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Quantity);

            return Map(q, stock);
        }

        public async Task<QuotationDetailDto> Create(CreateQuotationDto dto, int? userId)
        {
            if (dto?.Items == null) throw new Exception("بيانات عرض السعر غير صالحة");

            var scope = await _branches.CurrentAsync();
            var lines = dto.Items.Where(l => l != null && l.ProductId > 0)
                .GroupBy(l => l.ProductId)
                .Select(g => new
                {
                    ProductId = g.Key,
                    Quantity = g.Sum(l => l.Quantity),
                    // تكرار المادة بنفس السطر بسعرين قرار موظف لا حساب آلي: يُقبل أعلى سعر
                    // حتى لا يصمت النظام عن فرق يُحصَّل لاحقاً في الفاتورة.
                    UnitPrice = g.Max(l => l.UnitPrice),
                })
                .ToList();

            if (lines.Count == 0) throw new Exception("اختر مادة واحدة على الأقل");
            if (lines.Count > MaxLines) throw new Exception($"عرض السعر حتى {MaxLines} مادة");
            if (lines.Any(l => l.Quantity <= 0)) throw new Exception("الكمية يجب أن تكون أكبر من صفر");
            if (lines.Any(l => l.UnitPrice < 0)) throw new Exception("السعر لا يكون سالباً");

            // الختم قبل أي عمل: عرضٌ يُكتب لمركزٍ ثم يُرفض هو سطرٌ في دفترٍ خطأ.
            var branchId = await _branches.StampAsync(scope, clientId: dto.ClientId);

            var ids = lines.Select(l => l.ProductId).ToList();
            var products = (await _context.Products.AsNoTracking()
                    .Where(p => ids.Contains(p.Id)).ToListAsync()).ToDictionary(p => p.Id);

            string clientName = Trim(dto.ClientName, 200);
            if (dto.ClientId.HasValue)
            {
                var client = await _context.Clients.AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == dto.ClientId.Value);
                if (client == null) throw new Exception("العميل غير موجود");
                clientName = client.FullName ?? client.Username;
            }
            else if (string.IsNullOrWhiteSpace(clientName))
            {
                throw new Exception("اختر عميلاً أو اكتب اسم صاحب العرض");
            }

            var items = new List<QuotationItem>();
            decimal subTotal = 0;
            var priceCurrencies = new List<string>();
            foreach (var line in lines)
            {
                if (!products.TryGetValue(line.ProductId, out var p))
                    throw new Exception($"المادة رقم {line.ProductId} غير موجودة");

                // العرضُ وعدٌ بسعر البطاقة: عملتُه تُقرأ من موادها لا من جهاز الكاتب،
                // وإلا تحوّل إلى فاتورةٍ تجمع ليراتٍ ودولاراتٍ في رقمٍ واحد.
                priceCurrencies.Add(p.PriceCurrency);

                var lineTotal = Math.Round(line.Quantity * line.UnitPrice, 2);
                subTotal += lineTotal;
                items.Add(new QuotationItem
                {
                    ProductId = p.Id,
                    ProductName = p.Name,
                    ProductCode = p.Code,
                    Quantity = line.Quantity,
                    UnitPrice = line.UnitPrice,
                    LineTotal = lineTotal,
                });
            }

            if (dto.Tax < 0 || dto.Discount < 0) throw new Exception("الضريبة والخصم لا يكونان سالبيْن");

            var quotation = new Quotation
            {
                Number = await GenerateNumber(),
                ClientId = dto.ClientId,
                ClientName = clientName,
                Date = dto.Date ?? DateTime.Now,
                ValidUntil = dto.ValidUntil,
                BranchId = branchId,
                SubTotal = Math.Round(subTotal, 2),
                Tax = Math.Round(dto.Tax, 2),
                Discount = Math.Round(dto.Discount, 2),
                Currency = GoodsPricing.ResolveDocumentCurrency(priceCurrencies),
                Notes = Trim(dto.Notes, 1000),
                SourceOrderId = dto.SourceOrderId,
                CreatedBy = userId,
                CreatedAt = DateTime.Now,
                Status = "Draft",
                Items = items,
            };
            quotation.Total = Math.Round(quotation.SubTotal + quotation.Tax - quotation.Discount, 2);
            if (quotation.Total < 0) throw new Exception("الخصم أكبر من الإجمالي");

            if (quotation.ValidUntil.HasValue && quotation.ValidUntil.Value.Date < quotation.Date.Date)
                throw new Exception("تاريخ الصلاحية يسبق تاريخ العرض");

            _context.Quotations.Add(quotation);
            await _context.SaveChangesAsync();

            await _audit.Log("CreateQuotation", "Quotation", quotation.Id,
                $"{quotation.Number}: {items.Count} مادة بإجمالي {quotation.Total:0.##} " +
                $"{GoodsPricing.Label(quotation.Currency)}");

            return await Get(quotation.Id);
        }

        public async Task<QuotationDetailDto> SetStatus(int id, UpdateQuotationStatusDto dto)
        {
            var q = await _context.Quotations.FirstOrDefaultAsync(x => x.Id == id);
            if (q == null) return null;

            _branches.EnsureVisible(await _branches.CurrentAsync(), q.BranchId, "عرض السعر");

            var next = (dto?.Status ?? "").Trim();
            if (next == "Converted")
                throw new Exception("التحويل إلى فاتورة له إجراء مستقلّ يحمل رقم الفاتورة");
            if (!ListStatuses.Contains(next)) throw new Exception("حالة غير معروفة");
            if (q.Status == "Converted") throw new Exception("العرض تحوّل فاتورة — عالج الفاتورة نفسها");

            q.Status = next;
            q.HandledAt = DateTime.Now;
            if (dto?.Notes != null) q.Notes = Trim(dto.Notes, 1000);
            await _context.SaveChangesAsync();

            await _audit.Log("QuotationStatus", "Quotation", q.Id, $"{q.Number} → {next}");
            return await Get(id);
        }

        /// <summary>
        /// تحويل العرض فاتورةَ بيع بأسعاره المنسوخة لا بأسعار اليوم. لا معاملة واحدة تشمل
        /// الاثنين: SalesInvoiceService.Create يفتح معاملته الخاصة، لذلك تُحفظ الفاتورة أولاً
        /// ثم يُوسَم العرض؛ ولو فشل الوسم بقي رقم الفاتورة في الرسالة والتحويل يُرفض بالتكرار.
        /// </summary>
        public async Task<SalesInvoiceDetailDto> ConvertToInvoice(int id, ConvertQuotationDto dto,
            int? userId, SalesInvoiceService invoices, bool actorIsSupervisor = false)
        {
            var q = await _context.Quotations.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id);
            if (q == null) return null;

            _branches.EnsureVisible(await _branches.CurrentAsync(), q.BranchId, "عرض السعر");

            if (q.Status == "Converted")
                throw new Exception("هذا العرض محوَّل مسبقاً" +
                    (q.SalesInvoiceId.HasValue ? $" (فاتورة #{q.SalesInvoiceId})" : " — راجع فواتير المبيعات"));
            if (q.Status == "Rejected")
                throw new Exception("العرض مرفوض — أعده إلى «مرسل» أولاً إن كان قراراً خاطئاً");
            if (q.ValidUntil.HasValue && q.ValidUntil.Value.Date < DateTime.Today)
                throw new Exception($"انتهت صلاحية العرض في {q.ValidUntil.Value:yyyy-MM-dd} — أعد إصداره بأسعار جديدة");

            var guard = await _context.SalesInvoices.AsNoTracking()
                .Where(i => i.Notes != null && i.Notes.Contains(q.Number))
                .Select(i => i.InvoiceNumber).FirstOrDefaultAsync();
            if (guard != null)
                throw new Exception($"تحويل سابق موجود بالفاتورة {guard} — لم تُنشأ فاتورة ثانية");

            var lines = q.Items.ToList();
            if (lines.Count == 0) throw new Exception("العرض بلا مواد");
            if (lines.Any(l => !l.ProductId.HasValue))
                throw new Exception("إحدى مواد العرض حُذفت من بطاقة المادة — أنشئ عرضاً جديداً");

            var invoice = await invoices.Create(new CreateSalesInvoiceDto
            {
                ClientId = q.ClientId,
                ClientName = q.ClientName,
                // الفاتورة تُكمل العرض في مركزه، لا في مركزٍ يخمّنه الصندوق
                BranchId = q.BranchId,
                Date = DateTime.Now,
                Tax = q.Tax,
                Discount = q.Discount,
                PaymentStatus = string.IsNullOrWhiteSpace(dto?.PaymentStatus) ? "Paid" : dto.PaymentStatus,
                PaidAmount = dto?.PaidAmount,
                CashBoxId = dto?.CashBoxId,
                // عرضُ اليوم عملتُه من بطاقاته، وما يختاره الموظّف جيبُ المال:
                // الفاتورة تُختم بعملة المواد، وعملةُ dto تُمرَّر عملةَ تسويةٍ لا سِعر.
                ExchangeRate = dto?.ExchangeRate ?? 0m,
                SettlementCurrency = dto?.Currency,
                PaymentChannel = dto?.PaymentChannel,
                Notes = $"عرض سعر {q.Number}" +
                        (string.IsNullOrWhiteSpace(dto?.Notes) ? "" : $" — {dto.Notes.Trim()}"),
                Items = lines.Select(l => new SalesInvoiceItemDto
                {
                    ProductId = l.ProductId.Value,
                    Quantity = l.Quantity,
                    UnitPrice = l.UnitPrice,
                }).ToList(),
            }, userId, actorIsSupervisor);

            q.Status = "Converted";
            q.SalesInvoiceId = invoice.Id;
            q.HandledAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto?.Notes)) q.Notes = Trim(dto.Notes, 1000);

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                await _audit.Log("QuotationConvertUnlinked", "Quotation", q.Id,
                    $"الفاتورة {invoice.InvoiceNumber} كُتبت ولم تُربط بالعرض {q.Number}: {ex.Message}", "Failed");
                throw new Exception($"أُنشئت الفاتورة {invoice.InvoiceNumber} لكن تعذّر وسم العرض — أكّد التحويل من شاشة الفواتير");
            }

            await _audit.Log("ConvertQuotation", "Quotation", q.Id,
                $"{q.Number} → فاتورة {invoice.InvoiceNumber} بمبلغ {invoice.Total:0.##} " +
                $"{GoodsPricing.Label(invoice.Currency)}");
            return invoice;
        }

        /// <summary>الحذف مسموح ما لم يتحوّل: بعد التحويل صار له أثر محاسبي.</summary>
        public async Task<bool> Delete(int id)
        {
            var q = await _context.Quotations.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id);
            if (q == null) return false;

            _branches.EnsureVisible(await _branches.CurrentAsync(), q.BranchId, "عرض السعر");
            if (q.Status == "Converted")
                throw new Exception("العرض تحوّل فاتورة — احذف الفاتورة وأبقِ العرض كتاريخ");

            _context.Quotations.Remove(q);
            await _context.SaveChangesAsync();
            await _audit.Log("DeleteQuotation", "Quotation", q.Id, $"{q.Number} ({q.Status})");
            return true;
        }

        private QuotationDetailDto Map(Quotation q, Dictionary<int, decimal> stock)
        {
            return new QuotationDetailDto
            {
                Id = q.Id,
                Number = q.Number,
                ClientId = q.ClientId,
                ClientName = q.ClientName,
                ClientPhone = q.Client?.Phone,
                Date = q.Date,
                ValidUntil = q.ValidUntil,
                SubTotal = q.SubTotal,
                Tax = q.Tax,
                Discount = q.Discount,
                Total = q.Total,
                Currency = GoodsPricing.Effective(q.Currency),
                Status = q.Status,
                Notes = q.Notes,
                SourceOrderId = q.SourceOrderId,
                SalesInvoiceId = q.SalesInvoiceId,
                // null هنا تعني «الفاتورة حُذفت» لا «لم تُنشأ»: الحالة تحكي الفرق
                InvoiceNumber = q.SalesInvoice?.InvoiceNumber,
                CreatedAt = q.CreatedAt,
                HandledAt = q.HandledAt,
                CreatedByName = q.CreatedUser?.FullName,
                Items = q.Items.Select(i => new QuotationItemViewDto
                {
                    ProductId = i.ProductId ?? 0,
                    ProductName = i.ProductName,
                    ProductCode = i.ProductCode,
                    Quantity = i.Quantity,
                    UnitPrice = i.UnitPrice,
                    LineTotal = i.LineTotal,
                    Available = i.ProductId.HasValue ? stock.GetValueOrDefault(i.ProductId.Value) : (decimal?)null,
                }).ToList(),
            };
        }

        private static string Trim(string s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            return s.Length <= max ? s : s.Substring(0, max);
        }

        /// <summary>QT-2026-00001 على هيئة CO للفواتير؛ العمود فريد فالتكرار يُرفض في القاعدة.</summary>
        private async Task<string> GenerateNumber()
        {
            var prefix = $"QT-{DateTime.Now.Year}-";
            var last = await _context.Quotations
                .Where(x => x.Number.StartsWith(prefix))
                .OrderByDescending(x => x.Number)
                .Select(x => x.Number).FirstOrDefaultAsync();

            int seq = 1;
            if (last != null && int.TryParse(last.Substring(prefix.Length), out var n)) seq = n + 1;
            return $"{prefix}{seq:D5}";
        }
    }
}
