using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ISPSystem.Models;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using ISPSystem.Data;

namespace ISPSystem.backend.Controllers
{
    [ApiController]
    [Route("api/subscriptions")]
    [Authorize(Policy = "Staff")]
    public class SubscriptionsController : ControllerBase
    {
        private readonly SubscriptionService _service;
        private readonly AppDbContext _context;
        private readonly RadiusService _radius;
        private readonly MikroTikService _mikroTik;
        private readonly CashBoxService _cashBoxes;
        private readonly AuditService _audit;
        private readonly BranchScopeService _branches;
        private readonly MessagingService _messaging;
        private readonly ILogger<SubscriptionsController> _logger;

        public SubscriptionsController(
            SubscriptionService service,
            AppDbContext context,
            RadiusService radius,
            MikroTikService mikroTik,
            CashBoxService cashBoxes,
            AuditService audit,
            BranchScopeService branches,
            MessagingService messaging,
            ILogger<SubscriptionsController> logger)
        {
            _service = service;
            _context = context;
            _radius = radius;
            _mikroTik = mikroTik;
            _cashBoxes = cashBoxes;
            _audit = audit;
            _branches = branches;
            _messaging = messaging;
            _logger = logger;
        }

        private int? ActorId
        {
            get
            {
                var raw = User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                return int.TryParse(raw, out var id) ? id : (int?)null;
            }
        }

        /// <summary>
        /// تفعيل / تجديد اشتراك: اختيار الباقة (السرعة) + إضافة المبلغ لصندوق التفعيل
        /// </summary>
        [HttpPost]
        [Authorize(Roles = "Admin,Support,SalesPerson,Employee")]
        public async Task<IActionResult> Create([FromBody] CreateSubscriptionDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات طلب الاشتراك غير صالحة"));

            try
            {
                var client = await _context.Clients.FindAsync(dto.UserId);
                if (client == null)
                    return NotFound(ApiResponse<string>.Fail("العميل غير موجود"));

                // التفعيل مالٌ في صندوق + دورة اشتراك: لا يُفتح على عميلٍ خارج مراكز
                // الموظّف، والحارس قبل Renew لأن التجديد يمسّ الاشتراك نفسه.
                _branches.EnsureVisible(await _branches.CurrentAsync(), client.BranchId, "العميل");

                var plan = await _context.Plans.FindAsync(dto.PlanId);
                if (plan == null)
                    return BadRequest(ApiResponse<string>.Fail("الباقة غير موجودة"));

                // تجديد أو إنشاء مع الباقة المختارة
                var sub = await _service.Renew(dto.UserId, dto.PlanId);

                // إن طُلبت أيام مخصصة
                if (dto.Days.HasValue && dto.Days.Value > 0)
                {
                    sub.EndDate = SubscriptionService.EndAtNoon(DateTime.Now, dto.Days.Value);
                    await _context.SaveChangesAsync();
                }

                // صندوقُ القبض — التفعيلات افتراضياً، وعملةُ الدفع إن طُولبت
                decimal amount = plan.Price;
                Payment payment = null;
                CashBox receiptBox = null;
                // الذرّيةُ أولاً: الماليةُ داخلَ معاملةٍ، ثمَّ RADIUS بعدَ النجاحِ.
                // لو قُلبَتِ المعاملةُ لم يُكتَبْ سطرُ راديوٍ فيبقى الشبكةُ كما هي؛
                // ولو فشلَ RADIUS بعدَ القبضِ فالسجلُّ الماليُّ صحيحٌ ويُبلَّغُ يدوياً.
                using var tx = await _context.Database.BeginTransactionAsync();
                if (amount > 0)
                {
                    receiptBox = await _cashBoxes.PickReceiptBoxAsync(
                        dto.CashBoxId, client.BranchId, dto.SettlementCurrency, null, "ACT");
                    if (receiptBox.BranchId.HasValue)
                        _branches.EnsureVisible(await _branches.CurrentAsync(), receiptBox.BranchId, "الصندوق");

                    var invoice = new Invoice
                    {
                        InvoiceNumber = await InvoiceService.NextNumber(_context, "INV-ACT", client.Id),
                        ClientId = client.Id,
                        SubscriptionId = sub.Id,
                        SubTotal = amount,
                        Tax = 0,
                        Discount = 0,
                        Total = amount,
                        Date = DateTime.Now,
                        DueDate = DateTime.Now,
                        IsPaid = true,
                        PaidAt = DateTime.Now,
                        Status = "Paid"
                    };
                    _context.Invoices.Add(invoice);
                    await _context.SaveChangesAsync();

                    payment = new Payment
                    {
                        ClientId = client.Id,
                        SubscriptionId = sub.Id,
                        InvoiceId = invoice.Id,
                        Amount = amount,
                        Date = DateTime.Now,
                        PaymentMethod = "Cash",
                        Status = "Completed",
                        Notes = $"تفعيل/تجديد — {plan.Name} — {plan.Speed}",
                        CashBoxId = receiptBox.Id
                    };
                    _context.Payments.Add(payment);
                    await _context.SaveChangesAsync();

                    var revenueAccount = await _context.Accounts
                        .FirstOrDefaultAsync(a => a.Code == "4103" && a.IsActive);
                    var settled = await _cashBoxes.PostLiraReceiptAsync(
                        receiptBox.Id,
                        amount,
                        revenueAccount?.Id ?? receiptBox.AccountId,
                        "Activation",
                        sub.Id,
                        $"تفعيل اشتراك — {client.FullName ?? client.Username} — {plan.Name} ({plan.Speed})",
                        null,
                        payment.Date,
                        dto.SettlementRate);
                    payment.SettlementCurrency = settled.Currency;
                    payment.SettlementRate = settled.SettlementRate;
                    payment.SettlementAmount = settled.Amount;
                }

                client.Status = "Active";
                client.PaymentStatus = amount > 0 ? "Paid" : client.PaymentStatus;
                await _context.SaveChangesAsync();
                tx.Commit();

                // RADIUS بعدَ نجاحِ الماليةِ: لو فشلَ القبضُ لم يُكتَبْ سطرُ راديوٍ،
                // ولو فشلَ RADIUS بعدَ القبضِ فالسجلُّ الماليُّ صحيحٌ ويُبلَّغُ.
                if (!await _radius.UpdateExpiration(client.Username, sub.EndDate))
                    _logger.LogWarning("تفعيل {User}: سطرُ Expirationِ لم يصلْ إلى RADIUS — بقِيَ تاريخُ البطاقةِ كما هو، فالتجديدُ في اللوحةِ لا في الشبكةِ.",
                        client.Username);
                if (!await _radius.EnableUser(client.Username))
                    _logger.LogWarning("تفعيل {User}: لم يُمحَ Auth-Type Reject — البطاقةُ ترفضُ الدخولَ رغمَ الاشتراكِ الحيِّ.",
                        client.Username);
                if (string.IsNullOrWhiteSpace(plan.Speed))
                {
                    _logger.LogWarning("تفعيل {User}: لا سرعةَ مكتوبةٌ في الباقةِ «{Plan}» — بقِيَ الحدُّ كما هو.",
                        client.Username, plan.Name);
                }
                else if (!await _radius.UpdateSpeed(client.Username, plan.Speed))
                {
                    _logger.LogWarning("تفعيل {User}: الحدُّ {Speed} لم يصلْ إلى RADIUS — بقِيَ على السقفِ القديمِ.",
                        client.Username, plan.Speed);
                }
                // الحصةُ تُكتَبُ معَ الحدِّ: باقةٌ محدودةٌ بلا سطرٍ في radreply تعني أنَّ
                // السقفَ في اللوحةِ وحدَها، ومن يسألُ RADIUSَ يدخلُ بلا سقفٍ حتى دورةِ الرقيب.
                if (!await _radius.UpdateQuota(client.Username, QuotaGuardService.QuotaBytes(plan.QuotaGB)))
                    _logger.LogWarning(
                        "تفعيل {User}: حصةُ الباقةِ «{Plan}» ({Quota} GB) لم تصلْ إلى RADIUS — لا سقفاً لبياناتِهِ على الشبكةِ.",
                        client.Username, plan.Name, plan.QuotaGB);
                try
                {
                    var session = PppSessionState.None;
                    if (client.MikroTikServerId.HasValue && client.MikroTikServerId.Value > 0)
                    {
                        session = await _mikroTik.KickActiveUserByDeviceIdAndCheck(
                            client.Username,
                            client.MikroTikServerId.Value);
                    }
                    if (session != PppSessionState.Dropped &&
                        await _mikroTik.KickActiveUserAcrossDevices(client.Username))
                    {
                        session = PppSessionState.Dropped;
                    }
                    if (session == PppSessionState.Survived)
                        _logger.LogWarning(
                            "تفعيل {User}: السطرُ كُتبَ في RADIUS والجلسةُ على الراوترِ قائمةٌ — بقِيَ على الحدِّ القديمِ حتى تُفصلَ من شاشةِ الجلساتِ.",
                            client.Username);
                }
                catch (Exception kex)
                {
                    _logger.LogWarning(kex, "تفعيل {User}: لم تُقرَأْ جلساتُ الراوترِ", client.Username);
                }

                await _audit.Log("Activate/Renew", "Subscription", sub.Id);
                await _messaging.EnqueueActivationAsync(sub.Id, ActorId);

                return Ok(ApiResponse<object>.Ok(new
                {
                    message = amount > 0
                        ? $"تم تفعيل/تجديد الاشتراك وقُبِض المبلغ في {receiptBox.Name}"
                        : "تم تفعيل/تجديد الاشتراك (باقة بلا ثمن)",
                    subscription = sub,
                    newEndDate = sub.EndDate,
                    planName = plan.Name,
                    planSpeed = plan.Speed,
                    amount,
                    paymentId = payment?.Id,
                    cashBox = receiptBox?.Name,
                    cashBoxCode = receiptBox?.Code,
                    settlementCurrency = payment?.SettlementCurrency,
                    settlementRate = payment?.SettlementRate,
                    settlementAmount = payment?.SettlementAmount
                }));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet]
        [Authorize(Roles = "Admin,Support,Accountant")]
        public async Task<IActionResult> GetAll()
        {
            var scope = await _branches.CurrentAsync();
            var subscriptions = await _service.GetAll(scope);
            return Ok(ApiResponse<IEnumerable<Subscription>>.Ok(subscriptions));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(int id)
        {
            var sub = await _service.GetById(id);
            if (sub == null)
                return NotFound(ApiResponse<string>.Fail("الاشتراك المطلوب غير موجود في النظام"));

            // الاشتراك يكشف صاحبَه وعناوينه وجلساته: مركز العميل هو الحارس.
            _branches.EnsureVisible(await _branches.CurrentAsync(), sub.Client?.BranchId, "الاشتراك");

            return Ok(ApiResponse<Subscription>.Ok(sub));
        }

        [HttpPut("{id}")]
        [Authorize(Roles = "Admin,Support")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateSubscriptionDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات التحديث المرسلة فارغة"));

            var scope = await _branches.CurrentAsync();
            var existing = await _context.Subscriptions.AsNoTracking()
                .Where(s => s.Id == id)
                .Select(s => new { s.ClientId }).FirstOrDefaultAsync();
            if (existing == null)
                return NotFound(ApiResponse<string>.Fail("الاشتراك المطلوب غير موجود لتحديثه"));

            // الحارسان معاً: الاشتراك الحالي يجب أن يكون في مراكزه، والعميل الذي
            // يُنقل إليه كذلك — وإلا صار التحديث تهريب سجلٍّ من مركز إلى آخر.
            await _branches.EnsureClientVisible(scope, existing.ClientId, "الاشتراك");
            if (dto.UserId > 0 && dto.UserId != existing.ClientId)
                await _branches.EnsureClientVisible(scope, dto.UserId, "العميل المنقول إليه");

            try
            {
                var sub = await _service.Update(id, dto);
                if (sub == null)
                    return NotFound(ApiResponse<string>.Fail("الاشتراك المطلوب غير موجود لتحديثه"));

                return Ok(ApiResponse<Subscription>.Ok(sub));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
