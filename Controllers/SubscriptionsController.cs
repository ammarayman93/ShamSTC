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
        private readonly SubscriptionProvisioningService _provisioning;
        private readonly CashBoxService _cashBoxes;
        private readonly AuditService _audit;
        private readonly BranchScopeService _branches;
        private readonly MessagingService _messaging;

        public SubscriptionsController(
            SubscriptionService service,
            AppDbContext context,
            SubscriptionProvisioningService provisioning,
            CashBoxService cashBoxes,
            AuditService audit,
            BranchScopeService branches,
            MessagingService messaging)
        {
            _service = service;
            _context = context;
            _provisioning = provisioning;
            _cashBoxes = cashBoxes;
            _audit = audit;
            _branches = branches;
            _messaging = messaging;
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
        [HasPermission("subscriptions.create")]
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

                // تجديد أو إنشاء مع الباقة المختارة — واللقطةُ تُحفظُ مع الحفظَةِ نفسِها
                var (sub, renewalSnapshot) = await _service.RenewWithSnapshotAsync(dto.UserId, dto.PlanId);
                if (renewalSnapshot != null)
                    // لا «موظفٌ» عامٌّ في خانةِ اليدِ: الاسمُ من التوكنِ أو يبقى السطرُ
                    // بلا اسمٍ، فاسمُ الزرِّ ليس دليلاً على مَن ضغطَهُ.
                    renewalSnapshot.PerformedBy = User?.Identity?.Name;

                // إن طُلبت أيام مخصصة
                if (dto.Days.HasValue && dto.Days.Value > 0)
                {
                    sub.EndDate = SubscriptionService.EndAtNoon(DateTime.Now, dto.Days.Value);
                    // البصمةُ تُواكبُ آخرَ كتابةٍ: لقطةٌ بغيرِ ما على البطاقةِ ترفضُ
                    // تراجعاً صحيحاً بحجّةٍ كاذبة.
                    if (renewalSnapshot != null) renewalSnapshot.NewEndDate = sub.EndDate;
                    await _context.SaveChangesAsync();
                }

                // صندوقُ القبض — التفعيلات افتراضياً، وعملةُ الدفع إن طُولبت
                decimal amount = plan.Price;
                Payment payment = null;
                CashBox receiptBox = null;
                int? invoiceId = null;
                // الذرّيةُ أولاً: الماليةُ داخلَ معاملةٍ، ثمَّ RADIUS بعدَ النجاحِ.
                // لو قُلبَتِ المعاملةُ لم يُكتَبْ سطرُ راديوٍ فيبقى الشبكةُ كما هي؛
                // ولو فشلَ RADIUS بعدَ القبضِ فالسجلُّ الماليُّ صحيحٌ ويُبلَّغُ يدوياً.
                using var tx = await _context.Database.BeginTransactionAsync();
                if (amount > 0)
                {
                    var actSupervisor = User.IsInRole("Admin") || User.IsInRole("Accountant");
                    receiptBox = await _cashBoxes.PickReceiptBoxAsync(
                        dto.CashBoxId, client.BranchId, dto.SettlementCurrency, null, "ACT",
                        actorUserId: ActorId, actorIsSupervisor: actSupervisor);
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
                        Status = "Paid",
                        // التفعيلُ من هذه الشاشةِ بيدِ الموظفِ الذي ظهرَ اسمُهُ في سطرِ
                        // التجديدِ، فالوسمُ هنا يسمّي الرجلَ نفسه لا الدورَ ولا المركزَ.
                        CreatedByUserId = ActorId
                    };
                    _context.Invoices.Add(invoice);
                    await _context.SaveChangesAsync();
                    invoiceId = invoice.Id;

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
                        CashBoxId = receiptBox.Id,
                        CreatedByUserId = ActorId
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
                        ActorId,
                        payment.Date,
                        dto.SettlementRate,
                        actSupervisor);
                    payment.SettlementCurrency = settled.Currency;
                    payment.SettlementRate = settled.SettlementRate;
                    payment.SettlementAmount = settled.Amount;

                    // معرّفاتُ هذهِ الخطوةِ وحدَها تُربطُ باللّقطةِ: الرجوعُ يمشي عليها،
                    // لا على مرجعٍ عامٍّ يجمعُ كلَّ ما وُسِمَ باسمِ الاشتراكِ منذُ وُجِدَ.
                    if (renewalSnapshot != null)
                    {
                        renewalSnapshot.InvoiceId = invoice.Id;
                        renewalSnapshot.PaymentId = payment.Id;
                        renewalSnapshot.CashTransactionId = settled.Id;
                        renewalSnapshot.CashBoxId = receiptBox.Id;
                        renewalSnapshot.Amount = settled.Amount;
                        renewalSnapshot.Currency = settled.Currency;
                    }
                }

                client.Status = "Active";
                client.PaymentStatus = amount > 0 ? "Paid" : client.PaymentStatus;
                await _context.SaveChangesAsync();
                tx.Commit();

                // RADIUS بعدَ نجاحِ الماليةِ: لو فشلَ القبضُ لم يُكتَبْ سطرُ راديوٍ.
                // الأسطرُ الأربعةُ وفصلُ الجلسةِ كلُّها من كاتبٍ واحدٍ، والنتيجةُ ترجعُ
                // معَ الردِّ لا إلى السجلِّ وحدَهُ — فالشاشةُ التي تقولُ «تمّ» وتتركُ
                // البطاقةَ موصدةً تبيعُ نجاحاً لم يحدُثْ على الشبكةِ.
                var radiusWarnings = await _provisioning.ApplyActiveAsync(client, plan, sub.EndDate, "تفعيل");

                await _audit.Log("Activate/Renew", "Subscription", sub.Id,
                    radiusWarnings.Count > 0 ? string.Join("؛ ", radiusWarnings) : null,
                    radiusWarnings.Count > 0 ? "Warning" : "Success");
                // اللقطةُ غيرُ الفارغة تعني «كان للعميل اشتراكٌ فجُدِّد»، والفارغةُ تعني
                // «أولُ اشتراك». الرسالتان مختلفتان عمداً، والقاعدةُ هنا لا في اسم الشاشة.
                if (renewalSnapshot != null)
                    await _messaging.EnqueueRenewalAsync(sub.Id, ActorId);
                else
                    await _messaging.EnqueueActivationAsync(sub.Id, ActorId);
                if (invoiceId.HasValue)
                    await _messaging.EnqueueInvoiceAsync(invoiceId.Value, ActorId);

                var done = amount > 0
                    ? $"تم تفعيل/تجديد الاشتراك وقُبِض المبلغ في {receiptBox.Name}"
                    : "تم تفعيل/تجديد الاشتراك (باقة بلا ثمن)";

                return Ok(ApiResponse<object>.Ok(new
                {
                    message = radiusWarnings.Count > 0
                        ? done + " — لكنَّ الشبكةَ لم تكتمل: " + string.Join("؛ ", radiusWarnings)
                        : done,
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
                    settlementAmount = payment?.SettlementAmount,
                    radiusWarnings
                }));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// توحيدُ لحظةِ القطعِ على 12:00 ظهراً في السطورِ التي كُتبت بتاريخٍ بلا ساعةٍ:
        /// مُنتقيُ التاريخِ في الشاشةِ وملفُ الاستيرادِ يعطيان صفرَ الساعةِ، أي الفجرَ،
        /// فتقطعُ الحلقةُ المشتركَ قبلَ يومِهِ المرسومِ على البطاقةِ. معاينةٌ افتراضياً:
        /// تحريكُ نهايةٍ لم يحنْ وقتُها مدٌّ للخدمةِ اثنتا عشرةَ ساعةٍ، فلا يكونُ أثَرَ
        /// طلبٍ عابرٍ. ومن مضى وقتُ قطعِهِ لا يُحرَّكُ تاريخُهُ — الشهادةُ على متى قُطعَ
        /// تبقى كما وقعتْ، وإعادةُ الاتصالِ عملٌ صريحٌ بالتجديدِ لا بتحريكِ رقمٍ.
        /// </summary>
        [HttpPost("normalize-expiry-time")]
        [Authorize(Roles = "Admin")]
        [HasPermission("subscriptions.edit")]
        public async Task<IActionResult> NormalizeExpiryTime([FromQuery] bool apply = false, [FromQuery] int take = 2000)
        {
            if (take < 1 || take > 5000) take = 2000;

            var now = DateTime.Now;
            var midnight = SubscriptionService.EndsAtExactMidnight;

            // «لم يحنْ وقتُهُ» شرطٌ على اللحظةِ نفسها لا على الحالةِ: سطرٌ منتصفُ
            // ليلتِهِ مضى وقتهُ قُطعَ فعلاً، فتجديدهُ رقمٌ في شهادةِ مَن انقطعَ.
            var ahead = _context.Subscriptions.Where(midnight).Where(s => s.EndDate > now);
            var aheadTotal = await ahead.CountAsync();
            var pastTotal = await _context.Subscriptions.Where(midnight).Where(s => s.EndDate <= now).CountAsync();

            var page = await ahead
                .OrderBy(s => s.EndDate)
                .Take(take)
                .Select(s => new { s.Id, s.EndDate, Username = s.Client.Username })
                .ToListAsync();

            var moved = 0;
            var radiusFailures = new List<string>();

            if (apply && page.Count > 0)
            {
                var ids = page.Select(p => p.Id).ToList();
                var rows = await _context.Subscriptions.Where(s => ids.Contains(s.Id)).ToListAsync();

                using var tx = await _context.Database.BeginTransactionAsync();
                foreach (var row in rows)
                    row.EndDate = SubscriptionService.AtNoon(row.EndDate);
                await _context.SaveChangesAsync();
                tx.Commit();
                moved = rows.Count;

                // البابُ الثاني بعدَ الحفظِ: اللوحةُ تقولُ ظهراً والراديوسُ يردُّ فجراً،
                // فالسطرُ يُعادُ كتابتُهُ لكلِّ اسمٍ، والفشلُ يُسمّى لا يُمحى في السجلِ.
                foreach (var p in page)
                {
                    if (string.IsNullOrWhiteSpace(p.Username))
                    {
                        radiusFailures.Add($"اشتراكٌ بلا اسمِ مستخدمٍ (معرّف {p.Id})");
                        continue;
                    }
                    if (!await _provisioning.ApplyExpirationAsync(p.Username, SubscriptionService.AtNoon(p.EndDate)))
                        radiusFailures.Add(p.Username);
                }

                await _audit.Log("NormalizeExpiryNoon", "Subscription", 0,
                    $"{moved} اشتراكاً إلى 12:00 ظهراً — بقِيَ {pastTotal} سطراً ماضياً بلا تحريك" +
                    (radiusFailures.Count > 0 ? $" — RADIUS لم يصلْ لـ{radiusFailures.Count}" : ""),
                    radiusFailures.Count > 0 ? "Warning" : "Success");
            }

            var outcome = apply
                ? moved == 0
                    ? "لم يكنْ سطرٌ قابلاً للتحريكِ، فلا كتابةَ ولا رسالةَ نجاحٍ."
                    : radiusFailures.Count > 0
                        ? $"وُحِّدَ وقتُ قطعِ {moved} اشتراكاً على 12:00 ظهراً، لكنَّ سطرَ Expirationِ لم يصلْ إلى RADIUS لـ{radiusFailures.Count}: {string.Join("، ", radiusFailures)} — الشبكةُ تقطعُ هؤلاءِ على الفجرِ حتى يُعادَ الطلبُ."
                        : $"وُحِّدَ وقتُ قطعِ {moved} اشتراكاً على 12:00 ظهراً وأُبلِغَ RADIUSُ تاريخَهُ الجديدَ."
                : $"معاينةٌ: {aheadTotal} اشتراكاً ينتهي وقتُها فجراً ولم يحنْ بعدُ، و{pastTotal} سطراً مضى وقتُهُ فبقيَ شاهداً كما وقعَ — لم يُكتبْ شيءٌ.";

            return Ok(ApiResponse<object>.Ok(new
            {
                applied = apply,
                midnightAhead = aheadTotal,
                leftPast = pastTotal,
                moved,
                shown = page.Count,
                radiusFailures,
                sample = page.Take(10).Select(p => new
                {
                    p.Id,
                    p.Username,
                    from = p.EndDate,
                    to = SubscriptionService.AtNoon(p.EndDate)
                }),
                message = outcome
            }));
        }

        [HttpGet]
        [Authorize(Roles = "Admin,Support,Accountant")]
        [HasPermission("subscriptions.view")]
        public async Task<IActionResult> GetAll()
        {
            var scope = await _branches.CurrentAsync();
            var subscriptions = await _service.GetAll(scope);
            return Ok(ApiResponse<IEnumerable<Subscription>>.Ok(subscriptions));
        }

        [HttpGet("{id}")]
        [HasPermission("subscriptions.view")]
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
        [HasPermission("subscriptions.edit")]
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
