using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>رفضٌ مسموعٌ: لا تراجعَ نصفَ تراجعٍ ولا بصمتٍ.</summary>
    public class RenewalUndoException : Exception
    {
        public RenewalUndoException(string message) : base(message) { }
    }

    /// <summary>
    /// صفحةُ التراجعِ كما تُقرأُ في الشاشةِ: ما كانَ قبلَ التجديدِ، وما هو الآنَ، وهل
    /// يُمكنُ الرجوعُ ولماذا لا يمكن. Blockers حواجزُ عربيةٌ كاملةُ الجملةِ لا رموزَ
    /// آلةٍ، لأنَّ الموظفَ الذي يقرأُ «لا» يحتاجُ سبباً يمشي بهِ إلى صاحبِ المالِ.
    /// </summary>
    public class SubscriptionRenewalRow
    {
        public int RenewalId { get; set; }
        public int SubscriptionId { get; set; }
        public int ClientId { get; set; }
        public string Username { get; set; }
        public string ClientName { get; set; }

        public DateTime RenewedAt { get; set; }
        public string PerformedBy { get; set; }
        public string Status { get; set; }
        public DateTime? UndoneAt { get; set; }
        public string UndoneBy { get; set; }

        /// <summary>التاريخُ على البطاقةِ الآنَ، والتاريخُ الذي يرجعُ إليهِ التراجعُ.</summary>
        public DateTime CurrentEndDate { get; set; }
        public DateTime? RestoredEndDate { get; set; }

        public string CurrentPlanName { get; set; }
        public string RestoredPlanName { get; set; }
        public int? RestoredPlanId { get; set; }
        public int? CurrentPlanId { get; set; }

        public decimal Amount { get; set; }
        public string Currency { get; set; }
        public string CashBoxName { get; set; }
        public string InvoiceNumber { get; set; }
        public int? InvoiceId { get; set; }
        public int? PaymentId { get; set; }
        public int? CashTransactionId { get; set; }

        /// <summary>أيُّ حقبةٍ أضافَها هذا التجديدُ بالأيامِ — للعرضِ لا للحسابِ.</summary>
        public int DaysAdded { get; set; }

        /// <summary>نُفِّذَ التراجعُ أم لا (false في المعاينةِ).</summary>
        public bool Applied { get; set; }
        public bool CanUndo { get; set; }
        public List<string> Blockers { get; } = new();
        public List<string> Notes { get; } = new();
        public List<string> Warnings { get; } = new();
    }

    /// <summary>
    /// التراجعُ عن تجديدٍ تمّ بالخطأِ. التجديدُ يمسّ تسعةَ أشياءَ في خمسةِ مواضعَ —
    /// البطاقةُ وأسطرُ RADIUS والجلسةِ والفاتورةُ والدفعةِ وحركةُ الصندوقِ وقيدُهُ وحالةُ
    /// العميلِ ورسالةُ التفعيلِ — فالتراجعُ عنها جميعاً بالخمّنِ أخطرُ من بقائِها. هنا
    /// يمشي كلُّ شيءٍ على لقطةِ التجديدِ نفسِها: رقمُ الفاتورةِ، رقمُ الحركةِ، التاريخُ
    /// السابقُ. وما لا لقطةَ لهُ يُرفضُ بصوتٍ عالٍ، لأنَّ «لا أعرفُ» أصدقُ من «رجّعتُ».
    /// </summary>
    public class SubscriptionRenewalService
    {
        private readonly AppDbContext _context;
        private readonly CashBoxService _cashBoxes;
        private readonly SubscriptionProvisioningService _provisioning;
        private readonly AuditService _audit;
        private readonly ActorScopeService _actors;
        private readonly ILogger<SubscriptionRenewalService> _logger;

        public SubscriptionRenewalService(
            AppDbContext context,
            CashBoxService cashBoxes,
            SubscriptionProvisioningService provisioning,
            AuditService audit,
            ActorScopeService actors,
            ILogger<SubscriptionRenewalService> logger)
        {
            _context = context;
            _cashBoxes = cashBoxes;
            _provisioning = provisioning;
            _audit = audit;
            _actors = actors;
            _logger = logger;
        }

        /// <summary>آخرُ تجديداتِ هذا العميلِ — اللقطاتُ لا كلُّ سطرٍ في الاشتراكاتِ.</summary>
        public async Task<List<SubscriptionRenewalRow>> ListForClientAsync(int clientId, int take = 50)
        {
            if (clientId <= 0) return new List<SubscriptionRenewalRow>();
            var snaps = await _context.SubscriptionRenewals.AsNoTracking()
                .Where(r => r.ClientId == clientId)
                .OrderByDescending(r => r.Id)
                .Take(Math.Clamp(take, 1, 200))
                .ToListAsync();

            // اللقطاتُ دفترٌ ماليٌّ كالفواتيرِ: سطرٌ يسمّي فاتورةً وقبضاً واسمَ جيبٍ،
            // فلا يُعرَضُ على يدٍ لا تملِكُ البطاقةَ التي وُلِدَ منها. والحذفُ هنا سطرٌ
            // من القائمةِ لا رفضُ الصفحةِ: لوحةُ العميلِ تظلُّ تفتحُ لصاحبِها.
            var hidden = await HiddenByActorAsync(snaps);
            if (hidden.Count > 0)
                snaps = snaps.Where(r => !hidden.Contains(r.Id)).ToList();

            return await DescribeManyAsync(snaps);
        }

        /// <summary>
        /// أيُّ لقطةٍ على بطاقةٍ لا يراها صاحبُ الطلبِ؟ السؤالُ على البطاقةِ لا على
        /// «PerformedBy»: اسمُ الزرِّ نصٌّ حرٌّ، واليدُ المرقومةُ في الاشتراكِ هي العقدُ
        /// الذي تُقاسُ بهِ القائمةُ والسطرُ معاً.
        /// </summary>
        private async Task<HashSet<int>> HiddenByActorAsync(List<SubscriptionRenewal> snaps)
        {
            var hidden = new HashSet<int>();
            if (snaps.Count == 0) return hidden;

            var scope = await _actors.CurrentScopeAsync();
            if (await _actors.SeesAllAsync(scope, ActorScopeService.SubscriptionsAll)) return hidden;

            var subIds = snaps.Select(s => s.SubscriptionId).Distinct().ToList();
            var owners = await _context.Subscriptions.AsNoTracking()
                .Where(s => subIds.Contains(s.Id))
                .Select(s => new { s.Id, s.ActivatedByUserId })
                .ToDictionaryAsync(s => s.Id, s => s.ActivatedByUserId);

            foreach (var snap in snaps)
            {
                // بطاقةٌ مُحِيَت: لا يدَ تُسألُ، فيبقى السطرُ ليُقرَأَ سببُ المنعِ لا
                // ليختفيَ صفٌّ كانَ مالاً.
                if (!owners.TryGetValue(snap.SubscriptionId, out var owner)) continue;
                if (!await _actors.IsVisibleAsync(scope, owner, ActorScopeService.SubscriptionsAll))
                    hidden.Add(snap.Id);
            }

            return hidden;
        }

        public async Task<SubscriptionRenewalRow> PreviewAsync(int renewalId)
        {
            var snap = await _context.SubscriptionRenewals.AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == renewalId);
            if (snap == null) throw new RenewalUndoException("لا لقطةَ تجديدٍ بهذا الرقمِ.");

            // المعاينةُ تُسمّي العميلَ والمبلغَ ورقمَ الفاتورةِ واسمَ الصندوقِ، فهي
            // قراءةُ دفترٍ لا استعلامُ حالةٍ: رقمُ اللقطةِ في مسارِ الـAPI لا يفتحُ ما
            // حجبتهُ القائمةُ، والرفضُ يسبقُ أيَّ سطرٍ لأنَّ فشلَ التحققِ لا يُكشفُ فيهِ
            // مالُ غيرِهِ.
            var owner = await _context.Subscriptions.AsNoTracking()
                .Where(s => s.Id == snap.SubscriptionId)
                .Select(s => s.ActivatedByUserId)
                .FirstOrDefaultAsync();
            if (owner.HasValue)
                await _actors.EnsureVisibleForCurrentAsync(owner,
                    ActorScopeService.SubscriptionsAll, "لقطةُ التجديدِ هذهِ");

            return (await DescribeManyAsync(new List<SubscriptionRenewal> { snap }))[0];
        }

        /// <summary>
        /// رجوعٌ كاملٌ لتجديدٍ واحدٍ: البطاقةُ إلى تاريخِها وباقتِها، والمالُ إلى ما قبلَ
        /// القبضِ، والشبكةُ إلى حكمِ الحالةِ القديمةِ. الحواجزُ تُقرأُ قبلَ أيِّ كتابةٍ،
        /// والفشلُ في أيِّ سطرٍ يرجعُ بالمعاملةِ كلِّها لا يترُكُ نصفَ تراجعٍ في الدفاترِ.
        /// </summary>
        public async Task<SubscriptionRenewalRow> UndoAsync(int renewalId, int? userId, string actor, string reason = null)
        {
            var preview = await PreviewAsync(renewalId);
            if (!preview.CanUndo)
                throw new RenewalUndoException(string.Join("؛ ", preview.Blockers));

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                // القفلُ بالصفِّ لا بالقراءةِ: يدٌ ثانيةٌ تراجِعُ التجديدَ نفسِهِ في
                // اللحظةِ نفسِها يجبُ أن ترى اللقطةَ وقد صارتْ Undone، لا أن تعكسَ المالَ مرتين.
                var snap = await _context.SubscriptionRenewals
                    .FromSqlInterpolated($"SELECT * FROM SubscriptionRenewals WHERE Id = {renewalId} LIMIT 1 FOR UPDATE")
                    .FirstOrDefaultAsync();
                if (snap == null) throw new RenewalUndoException("لا لقطةَ تجديدٍ بهذا الرقمِ.");
                if (snap.Status == "Undone")
                    throw new RenewalUndoException($"تراجِعَ هذا التجديدُ سابقاً{(string.IsNullOrWhiteSpace(snap.UndoneBy) ? "" : $" على يدِ {snap.UndoneBy}")}.");

                var sub = await _context.Subscriptions
                    .FromSqlInterpolated($"SELECT * FROM Subscriptions WHERE Id = {snap.SubscriptionId} LIMIT 1 FOR UPDATE")
                    .FirstOrDefaultAsync();
                if (sub == null)
                    throw new RenewalUndoException("الاشتراكُ الذي جدّدهُ هذا السطرُ لم يعدْ موجوداً — لا شيءَ يُرجَعُ إليهِ.");

                // إذنُ الرجوعِ كإذنِ اللمسِ: البطاقةُ تُراجَعُ بمقياسِ صاحبِها لا برقمِ
                // اللقطةِ، فلو مرَّ التراجعُ بمعرّفٍ وحدهُ لكانَ «Undo» بابَ كتابةٍ
                // مفتوحاً على ما حجبتهُ القائمةُ.
                await _actors.EnsureVisibleForCurrentAsync(sub.ActivatedByUserId,
                    ActorScopeService.SubscriptionsAll, "الاشتراكُ المتراجَعُ عن تجديدِهِ");

                await EnsureStillTheLatestAsync(snap);
                EnsureUntouched(sub, snap);

                var client = await _context.Clients.FirstOrDefaultAsync(c => c.Id == snap.ClientId)
                    ?? await _context.Clients.FirstOrDefaultAsync(c => c.Id == sub.ClientId);
                if (client == null)
                    throw new RenewalUndoException("بطاقةُ العميلِ لم تعدْ في السجلِّ — التراجعُ يحتاجُ صاحبَها ليقطعَ بطاقَتَهُ في RADIUS.");

                // ===== الحالةُ القديمةُ ترجعُ كما كُتبتْ، لا كما تُشتَقُّ =====
                sub.EndDate = snap.OldEndDate ?? sub.EndDate;
                if (snap.OldPlanId.HasValue) sub.PlanId = snap.OldPlanId.Value;
                sub.PaidAmount = snap.OldPaidAmount;
                sub.IsActive = snap.OldIsActive ?? false;
                sub.Status = snap.OldStatus ?? (sub.IsActive == true ? "Active" : "Expired");
                sub.RenewedAt = snap.OldRenewedAt;
                sub.QuotaUsedBytes = snap.OldQuotaUsedBytes;
                sub.QuotaCutAt = snap.OldQuotaCutAt;
                sub.QuotaCheckedAt = snap.OldQuotaCheckedAt;
                // الدينُ المجانيُّ يعودُ كما كان: التجديدُ صفّرهُ بعدَ القصِّ، والرجوعُ
                // يمحو القصَّ كلَّهُ فلا يبقى اليومُ الممنوحُ ضائعاً في تجديدٍ أُلغي.
                sub.TempDaysGranted = snap.OldTempDaysGranted;

                // الحالةُ تُرجَعُ إن كانتْ يدٌ أخرى لم تغيّرْها بعدَ التجديدِ: كتابةُ
                // «الموقوفِ» على عميلٍ أوقفَهُ اليومَ سببٌ آخرُ تمحوهُ اللوحةُ بصمتٍ.
                if (!string.IsNullOrWhiteSpace(snap.OldClientStatus) && client.Status == "Active")
                    client.Status = snap.OldClientStatus;
                if (!string.IsNullOrWhiteSpace(snap.OldClientPaymentStatus) && client.PaymentStatus == "Paid")
                    client.PaymentStatus = snap.OldClientPaymentStatus;

                await DropDocumentsAsync(snap, userId);
                await SkipPendingActivationAsync(snap);

                await _context.SaveChangesAsync();

                var restoredPlan = snap.OldPlanId.HasValue
                    ? await _context.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == snap.OldPlanId.Value)
                    : null;

                // الشبكةُ بعدَ المالِ لا قبلَهُ: لو انقلبتِ المعاملةُ لم تبقَ بطاقةٌ مقطوعةٌ
                // بغيرِ سببٍ في الدفاترِ. الحكمُ للحالةِ المرجوعةِ لا للرغبةِ — دورةٌ مضتْ
                // تُغلِقُ البابَ وتفصلُ الجلسةَ، ودورةٌ حيّةٌ تعيدُ الحدَّ والحصةَ.
                var warnings = sub.EndDate > DateTime.Now
                    ? await _provisioning.ApplyActiveAsync(client, restoredPlan, sub.EndDate, "تراجعُ تجديدٍ")
                    : await _provisioning.ApplyExpiredAsync(client, sub.EndDate, "تراجعُ تجديدٍ");

                snap.Status = "Undone";
                snap.UndoneAt = DateTime.Now;
                snap.UndoneBy = string.IsNullOrWhiteSpace(actor) ? null : actor;
                snap.UndoNotes = Truncate(
                    (string.IsNullOrWhiteSpace(reason) ? "" : $"سببٌ: {reason}؛ ") + string.Join("؛ ", warnings), 600);
                await _context.SaveChangesAsync();

                await tx.CommitAsync();

                await _audit.Log("UndoRenewal", "Subscription", sub.Id,
                    $"{client.Username}: رجوعُ التجديدِ #{snap.Id} من {snap.NewEndDate:yyyy-MM-dd} إلى {sub.EndDate:yyyy-MM-dd}" +
                    (string.IsNullOrWhiteSpace(reason) ? "" : $" — سببٌ: {reason}") +
                    (warnings.Count > 0 ? " — " + string.Join("؛ ", warnings) : ""),
                    warnings.Count > 0 ? "Warning" : "Success");

                preview.Applied = true;
                preview.Warnings.AddRange(warnings);
                preview.UndoneAt = snap.UndoneAt;
                preview.UndoneBy = snap.UndoneBy;
                preview.Status = "Undone";
                return preview;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        // ===== الحواجزُ =====

        /// <summary>
        /// تجيدٌ لاحقٌ لم يُتراجَعْ عنهُ يملكُ البطاقةَ: الرجوعُ إلى ما قبلَ الأسبقِ يمحو
        /// ما بنَاهُ اللاحقُ، فيبقى الصفُّ اللاحقُ شاهدًا على حالةٍ لم تعدْ موجودةً.
        /// </summary>
        private async Task EnsureStillTheLatestAsync(SubscriptionRenewal snap)
        {
            var later = await _context.SubscriptionRenewals.AsNoTracking()
                .Where(r => r.SubscriptionId == snap.SubscriptionId && r.Id > snap.Id && r.Status == "Applied")
                .OrderByDescending(r => r.Id)
                .Select(r => new { r.Id, r.NewEndDate })
                .FirstOrDefaultAsync();
            if (later != null)
                throw new RenewalUndoException(
                    $"بعدَ هذا التجديدِ تجديدٌ آخرُ حيٌّ (رقمُ {later.Id} إلى {later.NewEndDate:yyyy-MM-dd}) — " +
                    "ارجعِ الأحدثَ أولاً، وإلا مُحِيَ عملُ غيرِكَ.");
        }

        /// <summary>
        /// بصمةُ ما بعدَ اللمسِ تُقارَنُ قبلَ أيِّ كتابةٍ: تحرّكَ التاريخُ أو الباقةُ يدوياً
        /// أو بتحصيلٍ آخرَ فاللقطةُ لم تعدْ وصفاً للواقعِ، والتراجعُ على وصفٍ قديمٍ كذبٌ
        /// في الدفاترِ لا رجوعٌ عن خطأٍ.
        /// </summary>
        private void EnsureUntouched(Subscription sub, SubscriptionRenewal snap)
        {
            if (snap.NewEndDate != default && sub.EndDate != snap.NewEndDate)
                throw new RenewalUndoException(
                    $"تحرّكَ تاريخُ البطاقةِ بعدَ هذا التجديدِ: هو {sub.EndDate:yyyy-MM-dd HH:mm} " +
                    $"وكانَ عندَهُ {snap.NewEndDate:yyyy-MM-dd HH:mm} — لا تُرجَعُ بطاقةٌ لا تعرفُ اللقطةُ آخرَ ما كُتِبَ عليها.");
            if (snap.NewPlanId.HasValue && sub.PlanId != snap.NewPlanId.Value)
                throw new RenewalUndoException("بدّلتْ يدٌ أخرى باقةَ الاشتراكِ بعدَ هذا التجديدِ — ارجعِ التغييرَ الأحدثَ أولاً.");
        }

        // ===== المالُ: هذا التجديدُ وحدَهُ =====

        private async Task DropDocumentsAsync(SubscriptionRenewal snap, int? userId)
        {
            // المالُ يُقرَؤُ ويُحكَسُ قبلَ أيِّ حركةٍ على الصندوقِ: يدٌ لا تملكُ سطرَ
            // الفاتورةِ لا يمشي نصفَ معاملةٍ ثم تُوقِفُها الصلاحياتُ — الحواجزُ
            // تُقرأُ قبلَ أيِّ كتابةٍ، وهو عقدُ هذهِ الصفحةِ لا استثناءٌ فيه.
            Payment payment = null;
            if (snap.PaymentId.HasValue)
                payment = await _context.Payments.FirstOrDefaultAsync(p => p.Id == snap.PaymentId.Value);
            if (payment != null)
                await _actors.EnsureVisibleForCurrentAsync(payment.CreatedByUserId,
                    ActorScopeService.PaymentsAll, "الدفعةُ المرادُ محوُها");

            Invoice invoice = null;
            if (snap.InvoiceId.HasValue)
                invoice = await _context.Invoices.FirstOrDefaultAsync(i => i.Id == snap.InvoiceId.Value);
            if (invoice != null)
                await _actors.EnsureVisibleForCurrentAsync(invoice.CreatedByUserId,
                    ActorScopeService.InvoicesAll, "الفاتورةُ المرادُ محوُها");

            if (snap.CashTransactionId.HasValue)
            {
                var alreadyReversed = await _context.CashBoxTransactions
                    .AnyAsync(t => t.ReversesTransactionId == snap.CashTransactionId.Value);
                if (!alreadyReversed)
                {
                    var reversed = await _cashBoxes.ReverseTransactionAsync(
                        snap.CashTransactionId.Value, userId, $"تراجعُ تجديدِ اشتراكِ {snap.Username}");
                    if (!reversed)
                        throw new RenewalUndoException("حركةُ الصندوقِ التي قبضَها هذا التجديدُ لم تعدْ في السجلِّ — لا يُمحى مالٌ بما لا يُعرفُ.");
                }
            }

            if (payment != null) _context.Payments.Remove(payment);

            if (invoice != null)
            {
                var others = await _context.Payments.AnyAsync(p =>
                    p.InvoiceId == invoice.Id && (!snap.PaymentId.HasValue || p.Id != snap.PaymentId.Value));
                if (others)
                    throw new RenewalUndoException(
                        $"فاتورةُ هذا التجديدِ {invoice.InvoiceNumber} عليها دفعاتٌ غيرُ دفعَتِهِ — لا تُمحى بغيرِ مالِها.");
                if (await _context.InvoiceItems.AnyAsync(i => i.InvoiceId == invoice.Id))
                    throw new RenewalUndoException(
                        $"فاتورةُ هذا التجديدِ {invoice.InvoiceNumber} فيها بنودٌ — هذا ليسَ سندَ تجديدٍ صافٍ.");
                _context.Invoices.Remove(invoice);
            }
        }

        /// <summary>
        /// رسالةُ التفعيلِ المعلّقةُ تحملُ التاريخَ الذي مُحِيَ: إرسالُها بعدَ التراجعِ
        /// يَعِدُ صاحبَ البيتِ بوقتٍ لم يعدْ موجوداً، فيبقى Pending بلا سببٍ ولا ذهابٍ.
        /// </summary>
        private async Task SkipPendingActivationAsync(SubscriptionRenewal snap)
        {
            var pending = await _context.OutboxMessages
                .Where(m => m.SubscriptionId == snap.SubscriptionId
                            && m.Kind == MessagingService.KindActivation
                            && m.Status == "Pending"
                            && m.CreatedAt >= snap.CreatedAt)
                .ToListAsync();
            foreach (var message in pending)
            {
                message.Status = MessagingService.StatusSkipped;
                message.Error = Truncate($"تراجِعَ التجديدُ #{snap.Id} قبلَ الإرسالِ.", 500);
            }
        }

        // ===== الوصفُ المشتركُ بينَ القائمةِ والمعاينةِ =====

        private async Task<List<SubscriptionRenewalRow>> DescribeManyAsync(List<SubscriptionRenewal> snaps)
        {
            if (snaps.Count == 0) return new List<SubscriptionRenewalRow>();

            var subIds = snaps.Select(r => r.SubscriptionId).Distinct().ToList();
            var clientIds = snaps.Select(r => r.ClientId).Distinct().ToList();
            var planIds = snaps.SelectMany(r => new[] { r.OldPlanId, r.NewPlanId })
                .Where(id => id.HasValue).Select(id => id.Value).Distinct().ToList();
            var invoiceIds = snaps.Where(r => r.InvoiceId.HasValue).Select(r => r.InvoiceId.Value).Distinct().ToList();
            var paymentIds = snaps.Where(r => r.PaymentId.HasValue).Select(r => r.PaymentId.Value).Distinct().ToList();
            var trxIds = snaps.Where(r => r.CashTransactionId.HasValue).Select(r => r.CashTransactionId.Value).Distinct().ToList();

            var subs = await _context.Subscriptions.AsNoTracking()
                .Where(s => subIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id);
            var clients = await _context.Clients.AsNoTracking()
                .Where(c => clientIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
            var plans = await _context.Plans.AsNoTracking()
                .Where(p => planIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
            var invoices = await _context.Invoices.AsNoTracking()
                .Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
            var payments = await _context.Payments.AsNoTracking()
                .Where(p => paymentIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
            var movements = await _context.CashBoxTransactions.AsNoTracking()
                .Where(t => trxIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id);

            var reversedIds = await _context.CashBoxTransactions.AsNoTracking()
                .Where(t => t.ReversesTransactionId != null && trxIds.Contains(t.ReversesTransactionId.Value))
                .Select(t => t.ReversesTransactionId.Value)
                .ToListAsync();
            var reversedSet = new HashSet<int>(reversedIds);

            var boxIds = movements.Values.Select(t => t.CashBoxId).Distinct().ToList();
            var boxes = await _context.CashBoxes.AsNoTracking()
                .Where(b => boxIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id);

            var crowdedInvoices = await _context.Payments.AsNoTracking()
                .Where(p => p.InvoiceId != null && invoiceIds.Contains(p.InvoiceId.Value))
                .GroupBy(p => p.InvoiceId.Value)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);
            var invoicedItems = (await _context.InvoiceItems.AsNoTracking()
                .Where(i => invoiceIds.Contains(i.InvoiceId))
                .Select(i => i.InvoiceId).Distinct().ToListAsync()).ToHashSet();

            // أيُّ لقطةٍ أسبقَ ما زالتْ حيّةً؟ الأحدثُ يملكُ البطاقةَ وحدَهُ.
            var alive = await _context.SubscriptionRenewals.AsNoTracking()
                .Where(r => subIds.Contains(r.SubscriptionId) && r.Status == "Applied")
                .GroupBy(r => r.SubscriptionId)
                .Select(g => new { g.Key, MaxId = g.Max(x => x.Id) })
                .ToDictionaryAsync(x => x.Key, x => x.MaxId);

            var rows = new List<SubscriptionRenewalRow>();
            foreach (var snap in snaps)
            {
                subs.TryGetValue(snap.SubscriptionId, out var sub);
                clients.TryGetValue(snap.ClientId, out var client);
                plans.TryGetValue(snap.OldPlanId ?? 0, out var oldPlan);
                plans.TryGetValue(snap.NewPlanId ?? 0, out var newPlan);

                var row = new SubscriptionRenewalRow
                {
                    RenewalId = snap.Id,
                    SubscriptionId = snap.SubscriptionId,
                    ClientId = snap.ClientId,
                    Username = snap.Username ?? client?.Username,
                    ClientName = client?.FullName ?? client?.Username ?? snap.Username,
                    RenewedAt = snap.CreatedAt,
                    PerformedBy = snap.PerformedBy,
                    Status = snap.Status,
                    UndoneAt = snap.UndoneAt,
                    UndoneBy = snap.UndoneBy,
                    CurrentEndDate = sub?.EndDate ?? snap.NewEndDate,
                    RestoredEndDate = snap.OldEndDate,
                    CurrentPlanId = sub?.PlanId,
                    CurrentPlanName = newPlan?.Name ?? snap.NewPlanName,
                    RestoredPlanId = snap.OldPlanId,
                    RestoredPlanName = oldPlan?.Name,
                    Amount = snap.Amount,
                    Currency = snap.Currency,
                    InvoiceId = snap.InvoiceId,
                    PaymentId = snap.PaymentId,
                    CashTransactionId = snap.CashTransactionId,
                    InvoiceNumber = snap.InvoiceId.HasValue && invoices.TryGetValue(snap.InvoiceId.Value, out var inv)
                        ? inv.InvoiceNumber : null,
                    CashBoxName = snap.CashTransactionId.HasValue && movements.TryGetValue(snap.CashTransactionId.Value, out var mv)
                                   && boxes.TryGetValue(mv.CashBoxId, out var box) ? box.Name : null,
                    DaysAdded = snap.OldEndDate.HasValue
                        ? Math.Max(0, (int)Math.Round((snap.NewEndDate - snap.OldEndDate.Value).TotalDays))
                        : 0
                };

                if (snap.Status == "Undone")
                    row.Blockers.Add(string.IsNullOrWhiteSpace(snap.UndoneBy)
                        ? "تراجِعَ هذا التجديدُ سابقاً."
                        : $"تراجِعَ هذا التجديدُ سابقاً على يدِ {snap.UndoneBy}.");

                if (sub == null)
                    row.Blockers.Add("الاشتراكُ الذي جدّدهُ هذا السطرُ لم يعدْ موجوداً — لا شيءَ يُرجَعُ إليهِ.");
                else
                {
                    if (alive.TryGetValue(sub.Id, out var maxId) && maxId > snap.Id && snap.Status == "Applied")
                        row.Blockers.Add($"بعدَ هذا التجديدِ تجديدٌ آخرُ حيٌّ (رقمُ {maxId}) — ارجعِ الأحدثَ أولاً.");
                    if (snap.Status == "Applied" && sub.EndDate != snap.NewEndDate)
                        row.Blockers.Add($"تحرّكَ تاريخُ البطاقةِ بعدَ هذا التجديدِ: هو {sub.EndDate:yyyy-MM-dd HH:mm} وكانَ عندَهُ {snap.NewEndDate:yyyy-MM-dd HH:mm}.");
                    if (snap.Status == "Applied" && snap.NewPlanId.HasValue && sub.PlanId != snap.NewPlanId.Value)
                        row.Blockers.Add("بدّلتْ يدٌ أخرى باقةَ الاشتراكِ بعدَ هذا التجديدِ.");
                }

                if (snap.CashTransactionId.HasValue)
                {
                    if (!movements.TryGetValue(snap.CashTransactionId.Value, out var movement))
                        row.Blockers.Add("حركةُ الصندوقِ التي قبضَها هذا التجديدُ لم تعدْ في السجلِّ — لا يُمحى مالٌ بما لا يُعرفُ.");
                    else if (reversedSet.Contains(movement.Id))
                        row.Notes.Add("عُكِسَ قبضُ هذهِ الحركةِ سابقاً فلا يُعكَسُ مرتين.");
                    else
                        row.Notes.Add($"يُردُّ {FormatMoney(movement)} من {row.CashBoxName ?? "الصندوقِ"} بقيدٍ معاكسٍ بسعرِ يومِ القبضِ.");
                }

                if (snap.InvoiceId.HasValue)
                {
                    if (!invoices.TryGetValue(snap.InvoiceId.Value, out var invoice))
                        row.Notes.Add("فاتورةُ هذا التجديدِ مُحِيَت سابقاً فلا تُمحى مرةً ثانيةً.");
                    else
                    {
                        if (invoicedItems.Contains(invoice.Id))
                            row.Blockers.Add($"فاتورةُ هذا التجديدِ {invoice.InvoiceNumber} فيها بنودٌ — هذا ليسَ سندَ تجديدٍ صافٍ.");
                        else if (crowdedInvoices.TryGetValue(invoice.Id, out var count) && count > 1)
                            row.Blockers.Add($"فاتورةُ هذا التجديدِ {invoice.InvoiceNumber} عليها دفعاتٌ غيرُ دفعَتِهِ.");
                        else
                            row.Notes.Add($"تُمحى فاتورةُ {invoice.InvoiceNumber} ودفعَتُها، ويبقى القيدُ المعاكسُ شاهداً في اليوميةِ.");
                    }
                }

                if (row.RestoredEndDate.HasValue && row.CanUndoDates(out var cutNote))
                    row.Notes.Add(cutNote);
                if (!string.IsNullOrWhiteSpace(snap.RestoredPlanHint(row)))
                    row.Notes.Add(snap.RestoredPlanHint(row));

                row.CanUndo = row.Blockers.Count == 0;
                rows.Add(row);
            }

            return rows;
        }

        private static string FormatMoney(CashBoxTransaction t)
        {
            var currency = InvoiceCurrency.Label(InvoiceCurrency.Normalize(t.Currency ?? t.SourceCurrency));
            return $"{t.Amount:N2} {currency}";
        }

        private static string Truncate(string value, int max) =>
            string.IsNullOrEmpty(value) || value.Length <= max ? value : value.Substring(0, max);
    }

    internal static class SubscriptionRenewalRowExtensions
    {
        /// <summary>حكمُ الشبكةِ الذي يترتّبُ على الرجوعِ: بابٌ يُفتَحُ أو بابٌ يُغلَقُ.</summary>
        public static bool CanUndoDates(this SubscriptionRenewalRow row, out string note)
        {
            if (!row.RestoredEndDate.HasValue)
            {
                note = null;
                return false;
            }
            var moving = row.RestoredEndDate.Value.ToString("yyyy-MM-dd");
            note = row.RestoredEndDate.Value > DateTime.Now
                ? $"يرجعُ القطعُ إلى {moving} وتُطبَّقُ الباقةُ القديمةُ على الشبكةِ."
                : $"يرجعُ القطعُ إلى {moving} وقد مضى: يُغلَقُ البابُ في RADIUS وتُفصَلُ الجلسةُ.";
            return true;
        }

        public static string RestoredPlanHint(this SubscriptionRenewal snap, SubscriptionRenewalRow row)
        {
            if (!snap.OldPlanId.HasValue || snap.OldPlanId == snap.NewPlanId) return null;
            var from = row.CurrentPlanName ?? "غيرِها";
            var to = row.RestoredPlanName ?? "باقَتِها القديمةِ";
            return $"ترجعُ الباقةُ من {from} إلى {to} — الحدُّ والحصةُ كُتِبا على الشبكةِ وقتَ الرجوعِ.";
        }
    }
}
