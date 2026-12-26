using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    public class SubscriptionService
    {
        private readonly AppDbContext _context;
        private readonly ActorScopeService _actors;

        public SubscriptionService(AppDbContext context, ActorScopeService actors)
        {
            _context = context;
            _actors = actors;
        }

        /// <summary>
        /// نهاية الاشتراك دائماً الساعة 12:00 ظهراً في يوم الانتهاء
        /// </summary>
        public static DateTime EndAtNoon(DateTime from, int days)
        {
            if (days < 1) days = 1;
            // من تاريخ اليوم + الأيام، الساعة 12 ظهراً
            return from.Date.AddDays(days).AddHours(12);
        }

        public static DateTime ExtendEndAtNoon(DateTime currentEnd, int days)
        {
            if (days < 1) days = 1;
            var baseDate = currentEnd > DateTime.Now ? currentEnd.Date : DateTime.Now.Date;
            return baseDate.AddDays(days).AddHours(12);
        }

        /// <summary>
        /// مدّةُ التجديدِ المدفوعِ بعدَ خصمِ أيامِ «تفعيل 24 ساعة» المعلَّقة: اليومُ
        /// المجانيُّ دينٌ يُقتَصُّ من الدورةِ القادمة ثم يُصفَّرُ العدّاد. ويومٌ واحدٌ
        /// يبقى مدفوعاً دائماً، فلو جاوزتِ الأيامُ المجانيةُ مدّةَ الباقةِ لا يخرجُ
        /// التجديدُ بلا يومٍ ولا يُغلقُ اشتراكاً قبضَ ثمنَهُ للتوّ.
        /// </summary>
        public static int RenewalDays(int planDays, int tempGranted)
        {
            if (planDays < 1) planDays = 30;
            if (tempGranted < 0) tempGranted = 0;
            return Math.Max(1, planDays - tempGranted);
        }

        /// <summary>
        /// لحظةُ القطعِ ظهراً لا فجراً: يومُ الانتهاءِ نفسه، لكنْ على 12:00 لا على 00:00.
        /// مُنتقيُ التاريخِ في الشاشةِ يعطي يوماً بلا ساعةٍ، فيصلُ الصفرُ وتُغلقُ البوابةُ
        /// قبل أن يستيقظَ صاحبُ البيتِ بساعةِ قطعٍ كاملة. ساعةٌ كُتبت عمداً لا تُمَسُّ:
        /// صفرُ الساعةِ والدقيقةِ والثانيةِ وحدَهُ علامةُ «يومٌ بلا ساعةٍ».
        /// </summary>
        public static DateTime AtNoon(DateTime when) =>
            when.TimeOfDay == TimeSpan.Zero ? when.Date.AddHours(12) : when;

        /// <summary>
        /// مرشّحُ السطورِ المرقّمةِ عند الفجرِ في رحلةٍ واحدةٍ إلى القاعدة، ويُترجمُ إلى
        /// SQL فلا يُسحبُ جدولُ الاشتراكاتِ كلُّه إلى الذاكرة. تعريفُهُ حرفيّاً تعريفُ
        /// <see cref="AtNoon"/>: صفرُ ساعةٍ وصفرُ دقيقةٍ وصفرُ ثانيةٍ.
        /// </summary>
        public static Expression<Func<Subscription, bool>> EndsAtExactMidnight =>
            s => s.EndDate.Hour == 0 && s.EndDate.Minute == 0 && s.EndDate.Second == 0;

        // إنشاء اشتراك جديد
        public async Task<Subscription> Subscribe(int clientId, int planId, int? customDays = null)
        {
            var client = await _context.Clients.FindAsync(clientId);
            if (client == null)
                throw new Exception("Client not found");

            var plan = await _context.Plans.FindAsync(planId);
            if (plan == null)
                throw new Exception("Plan not found");

            var days = customDays ?? plan.DurationDays;
            if (days < 1) days = 1;

            var sub = new Subscription
            {
                ClientId = clientId,
                PlanId = planId,
                StartDate = DateTime.Now,
                EndDate = EndAtNoon(DateTime.Now, days),
                IsActive = true,
                Status = "Active",
                PaidAmount = plan.Price,
                // البطاقةُ تُولَدُ بيدٍ، فتُعرَفُ تلك اليدُ في لحظةِ ولادتِها لا في شاشةٍ
                // تُرسِلُها: المتصفحُ يقولُ ما يشاءُ والتوكنُ هو الشهيدُ الوحيدُ على مَن
                // فعّلَ. التجديدُ لا يُمسُّ هنا — يدٌ جديدةٌ على بطاقةٍ قائمةٍ سجلٌ مالِيٌّ
                // (فاتورةٌ ودفعَةٌ ولقطةُ تجديدٍ) يسمّيها، لا محوُ اسمِ مَن فتحَ البطاقةَ.
                ActivatedByUserId = _actors.ActorId
            };

            _context.Subscriptions.Add(sub);
            await _context.SaveChangesAsync();

            await _context.Entry(sub).Reference(s => s.Plan).LoadAsync();
            return sub;
        }

        /// <summary>
        /// قائمة الاشتراكات. النطاق يُمرَّر من واجهة الموظّف: مركز الاشتراك هو مركز
        /// عميلِه (لا فرع في جدول الاشتراكات)، والمُقيَّد لا يرى اشتراك جاره.
        ///
        /// المركزُ وحدَهُ لا يفصلُ بين زميلينِ في المكتبِ نفسِه، فتُضافُ يدُ مَن فعَّلَ
        /// فوقَها — والرقمُ الذي تراهُ الشاشةُ هو ما تراهُ نفسُها لا عدّاً خفيّاً.
        /// </summary>
        public async Task<List<Subscription>> GetAll(BranchScope scope = null)
        {
            IQueryable<Subscription> q = _context.Subscriptions
                .AsNoTracking()
                .Include(s => s.Client)
                .Include(s => s.Plan);

            if (scope == null)
                scope = await _actors.CurrentScopeAsync();

            if (!scope.Unrestricted)
            {
                var ids = scope.BranchIds;
                q = q.Where(s => s.Client.BranchId != null && ids.Contains(s.Client.BranchId.Value));
            }

            q = await _actors.NarrowByActorAsync(q, scope,
                ActorScopeService.SubscriptionsAll, s => s.ActivatedByUserId);

            return await q.ToListAsync();
        }

        /// <summary>
        /// هل يراهُ الطالبُ في دفترِهِ؟ العقدُ كلُّهُ في <see cref="ActorScopeService"/>:
        /// المشرفُ وصاحبُ «subscriptions.view.all» والسياقُ بلا هويّةٍ يقرَؤونَ الكلّ،
        /// والباقي يقرَأُ بطاقاتِهِ وبطاقاتِ ما قبلَ العمودِ (NULL ظاهرٌ).
        /// </summary>
        public async Task EnsureVisibleAsync(Subscription sub)
        {
            if (sub == null) return;
            await _actors.EnsureActorVisibleAsync(await _actors.CurrentScopeAsync(),
                sub.ActivatedByUserId, ActorScopeService.SubscriptionsAll, "الاشتراك");
        }

        /// <summary>
        /// تجديد الاشتراك مع إمكانية اختيار باقة (سرعة) جديدة.
        /// نهاية الاشتراك تُضبط على الساعة 12:00 ظهراً.
        /// </summary>
        public async Task<Subscription> Renew(int clientId, int? newPlanId = null)
        {
            var (sub, _) = await RenewWithSnapshotAsync(clientId, newPlanId);
            return sub;
        }

        /// <summary>
        /// تجديدٌ يتركُ خلفَهُ خريطةَ رجوعٍ: اللقطةُ تُلتقَطُ قبلَ اللمسِ وتُحفظُ في
        /// الحفظَةِ نفسِها التي تكتبُ التاريخَ الجديدَ، فإما صفّانِ وإما لا شيءَ — لا
        /// بطاقةٌ مُجدَّدةٌ بلا شاهدٍ يُقالُ لهُ «ارجعْ». اللقطةُ null حين لم يكن هناك
        /// اشتراكٌ أصلاً: ذلكَ إنشاءٌ لا تجديدٌ، وتراجعُهُ بابٌ آخرَ (حذفُ المشتركِ).
        /// </summary>
        public async Task<(Subscription Subscription, SubscriptionRenewal Snapshot)> RenewWithSnapshotAsync(
            int clientId, int? newPlanId = null)
        {
            var sub = await _context.Subscriptions
                .Include(x => x.Plan)
                .Where(x => x.ClientId == clientId)
                .OrderByDescending(x => x.EndDate)
                .FirstOrDefaultAsync();

            if (sub == null)
            {
                // لا يوجد اشتراك سابق — إنشاءٌ جديدٌ لا لمسُ بطاقةِ غيرِهِ، فاليدُ هنا
                // هي اليدُ التي تُوقِّعُ السطرَ ولا شيءَ يُحجَبُ عنها.
                if (!newPlanId.HasValue || newPlanId.Value <= 0)
                    throw new Exception("لا يوجد اشتراك سابق — يجب اختيار باقة للتفعيل");

                return (await Subscribe(clientId, newPlanId.Value), null);
            }

            // التجديدُ لمسةٌ على بطاقةٍ لا قراءةٌ، فبابُهُ عقدُ القائمةِ نفسِهِ: مَن
            // لا يراهُ في دفترِهِ لا يمدُّ يدَهُ إلى تاريخِهِ وحصتِهِ من خلالِ رقمِ
            // العميلِ في مسارِ الـAPI — الفجوةُ ذاتُها التي أُغلقتْ في Update.
            await EnsureVisibleAsync(sub);

            var snapshot = new SubscriptionRenewal
            {
                SubscriptionId = sub.Id,
                ClientId = sub.ClientId,
                Status = "Applied",
                CreatedAt = DateTime.Now,
                OldEndDate = sub.EndDate,
                OldPlanId = sub.PlanId,
                OldPaidAmount = sub.PaidAmount,
                OldIsActive = sub.IsActive,
                OldStatus = sub.Status,
                OldRenewedAt = sub.RenewedAt,
                OldQuotaUsedBytes = sub.QuotaUsedBytes,
                OldQuotaCutAt = sub.QuotaCutAt,
                OldQuotaCheckedAt = sub.QuotaCheckedAt,
                OldTempDaysGranted = sub.TempDaysGranted
            };
            // اسمُ صاحبِ البطاقةِ وحالتُهُ تُقرَآنِ الآنَ لا بعدَ التراجعِ: التجديدُ يقلبُ
            // «Status» إلى Active، فالقراءةُ من الصفحةِ المحفوظةِ تُعطي حالةَ ما بعدَ القرارِ
            // لا ما قبلَهُ، ويعودُ العميلُ «نشطاً» كانَ قبلَهُ موقوفاً.
            var owner = await _context.Clients.AsNoTracking()
                .Where(c => c.Id == sub.ClientId)
                .Select(c => new { c.Username, c.Status, c.PaymentStatus })
                .FirstOrDefaultAsync();
            if (owner != null)
            {
                snapshot.Username = owner.Username;
                snapshot.OldClientStatus = owner.Status;
                snapshot.OldClientPaymentStatus = owner.PaymentStatus;
            }

            // تغيير الباقة إن طُلب
            if (newPlanId.HasValue && newPlanId.Value > 0 && newPlanId.Value != sub.PlanId)
            {
                var newPlan = await _context.Plans.FindAsync(newPlanId.Value);
                if (newPlan == null)
                    throw new Exception("الباقة الجديدة غير موجودة");

                sub.PlanId = newPlan.Id;
                sub.Plan = newPlan;
            }

            if (sub.Plan == null)
                await _context.Entry(sub).Reference(s => s.Plan).LoadAsync();

            var planDays = sub.Plan?.DurationDays ?? 30;
            if (planDays < 1) planDays = 30;
            // الدورةُ المدفوعةُ تدفعُ ثمنَ ما أُعطيَ مجاناً: تُخصَمُ أيامُ التفعيلِ
            // المعلَّقةُ من مدّةِ الباقة، ثم يُصفَّرُ العدّادُ لتبدأَ دورةٌ نظيفة.
            var duration = RenewalDays(planDays, sub.TempDaysGranted);

            sub.EndDate = ExtendEndAtNoon(sub.EndDate, duration);
            sub.IsActive = true;
            sub.Status = "Active";
            sub.RenewedAt = DateTime.Now;
            sub.TempDaysGranted = 0;
            // دورةٌ تُفتَحُ من جديد: العدُّ يبدأُ من هنا لا من أولِ اشتراك، والبابُ الذي
            // أغلقَتْهُ الحصةُ السابقةُ يعودُ مفتوحاً حين يُمحى الرفضُ من radcheck في
            // مسارِ التجديدِ بعدَ هذهِ الحفظَةِ.
            sub.QuotaCutAt = null;
            sub.QuotaUsedBytes = null;
            sub.QuotaCheckedAt = null;
            if (sub.Plan != null)
                sub.PaidAmount = sub.Plan.Price;

            // بصمةُ ما بعدَ اللمسِ: إن تحرّكتِ البطاقةُ بعدَ هذهِ اللحظةِ فصفٌّ لاحقٌ يملكُ
            // الحالةَ، والتراجعُ هنا يمحو عملَ غيرِهِ — الحارسُ يقارنُ لا يخمّنُ.
            snapshot.NewEndDate = sub.EndDate;
            snapshot.NewPlanId = sub.PlanId;
            snapshot.NewPaidAmount = sub.PaidAmount;
            snapshot.NewIsActive = sub.IsActive;
            snapshot.NewStatus = sub.Status;
            snapshot.NewPlanName = sub.Plan?.Name;
            _context.SubscriptionRenewals.Add(snapshot);

            await _context.SaveChangesAsync();
            await _context.Entry(sub).Reference(s => s.Plan).LoadAsync();
            return (sub, snapshot);
        }

        public async Task<Subscription> GetById(int id)
        {
            var sub = await _context.Subscriptions
                .AsNoTracking()
                .Include(s => s.Client)
                .Include(s => s.Plan)
                .FirstOrDefaultAsync(s => s.Id == id);

            // القائمةُ محروسةٌ والسطرُ وحدَهُ لا يُفتَحُ بمعرّفٍ في شريطِ العنوانِ:
            // الحارسُ واحدٌ على الطريقينِ وإلا صارَ رقمُ البطاقةِ تذكرةَ مرورٍ.
            await EnsureVisibleAsync(sub);
            return sub;
        }

        public async Task<Subscription> Update(int id, UpdateSubscriptionDto dto)
        {
            var sub = await _context.Subscriptions.FindAsync(id);
            if (sub == null)
                return null;

            // التعديلُ إعادةُ دورةٍ لا قراءةٌ، فبابُهُ أخطرُ من القائمةِ: فبلا الحاجزِ
            // صارَ رقمُ البطاقةِ في مسارِ الـAPI تذكرةَ مرورٍ لضبطِ بطاقةِ زميلٍ
            // وإعادةِ عدِّ حصتِها — والعقدُ واحدٌ على الطريقينِ.
            await EnsureVisibleAsync(sub);

            sub.PlanId = dto.PlanId;
            sub.ClientId = dto.UserId;
            sub.StartDate = DateTime.Now;
            sub.EndDate = EndAtNoon(DateTime.Now, dto.Days > 0 ? dto.Days : 30);
            sub.IsActive = true;
            // الحالةُ تُكتَبُ مع العلمِ لا قبلَه: اشتراكٌ IsActive=true وStatus="Expired"
            // يحملُ حُكمينِ في صفٍّ واحدٍ — شاشةٌ تراه عامِلًا وأخرى تعدُّه منتهياً.
            sub.Status = "Active";
            // دورةٌ جديدةٌ كالتجديدِ تماماً: عدٌّ من الصفرِ وحصةٌ لا تُحصَى مرتين.
            sub.QuotaCutAt = null;
            sub.QuotaUsedBytes = null;
            sub.QuotaCheckedAt = null;

            await _context.SaveChangesAsync();
            return sub;
        }
    }
}
