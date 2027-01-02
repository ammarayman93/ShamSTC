using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Services;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/dashboard")]
    [Authorize(Policy = "Staff")]
    public class DashboardController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly MikroTikService _mikroTik;
        private readonly RadiusService _radius;
        private readonly BranchScopeService _branches;
        private readonly ActorScopeService _actors;
        private readonly SystemSettingService _settings;
        private readonly AlertService _alerts;
        private readonly ILogger<DashboardController> _logger;

        public DashboardController(AppDbContext context, MikroTikService mikroTik, RadiusService radius,
            BranchScopeService branches, ActorScopeService actors, SystemSettingService settings,
            AlertService alerts, ILogger<DashboardController> logger)
        {
            _context = context;
            _mikroTik = mikroTik;
            _radius = radius;
            _branches = branches;
            _actors = actors;
            _settings = settings;
            _alerts = alerts;
            _logger = logger;
        }

        [HttpGet]
        [HasPermission("dashboard.view")]
        public async Task<IActionResult> GetDashboard(bool mine = false)
        {
            try
            {
                var now = DateTime.Now;
                var today = now.Date;
                var tomorrow = today.AddDays(1);
                var monthStart = new DateTime(now.Year, now.Month, 1);
                var monthEnd = monthStart.AddMonths(1);
                // نافذة «تنتهي قريباً» رقمٌ في الإعدادات لا في الكود: كانت ثلاثة أيام
                // ثابتةً في كل شاشة، فلا يديرها أحد. وطرفُها منتصفُ اليوم عند اللوحة
                // والجرس معاً — لا الساعة، وإلا رقمت الشاشةُ معنى واحداً برقمين.
                var expiryDays = await _settings.ExpiryWarningDaysAsync();
                var expiringWindowEnd = SystemSettingService.ExpiryWindowEnd(now, expiryDays);
                var scope = await _branches.CurrentAsync();

                // «عملي أنا» محوَرٌ عرضٍ لا صلاحيةٌ: لا يوسّعُ سطراً واحداً، بل يشتدُّ فوقَ
                // ما يملِكُهُ صاحبُ الجلسةِ أصلاً. وبلا هويّةِ موظفٍ لا معنى لهُ، فإما أن
                // يُجابَ عن سؤالٍ حقيقيٍّ أو يُرفَضَ صراحةً — لا أن تُعرَضَ أرقامُ المركزِ
                // بعنوانِ «يدِي» فيظنَّ القارئُ أنَّ لا عملَ لهُ.
                if (mine && scope.UserId == null)
                    return BadRequest(ApiResponse<string>.Fail(
                        "محوَرُ «عملي أنا» يطلبُ هويّةَ موظفٍ في الطلبِ، وهذا الطلبُ لا يحملُها"));

                // 1. عدد المتصلين: جلسات PPP الفعلية من كل الراوترات. لا
                // تُضاف حسابات radacct إلا عند تعذر الوصول إلى كل الراوترات.
                var onlineNames = new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
                var mikroTikSnapshot = await _mikroTik.GetCachedActiveUsersSnapshotAsync();
                foreach (var user in mikroTikSnapshot.Users)
                {
                    if (!string.IsNullOrWhiteSpace(user.Name))
                        onlineNames.Add(user.Name);
                }

                if (!mikroTikSnapshot.WasRouterChecked(null))
                {
                    var radOnline = await _radius.GetOnlineUsers();
                    foreach (var username in radOnline.Keys)
                        onlineNames.Add(username);
                }

                // الجلسة تُنسَب لصاحب الحساب لا للراوتر: المُقيَّد يعدّ مَن في مراكزه.
                // أسماءُ مراكزِه تُحمَّل مرةً واحدة وتُقابل في الذاكرة — لا قائمةَ
                // أسماءٍ مضمَّنة في نصّ الاستعلام يُبطل الخطة.
                // وهي خارجَ محوَرِ «عملي أنا» أيضاً: العلبةُ تُوقّعُ جلستَها لا الموظفُ،
                // فلا يدَ مُعلَنةً لسطرِ radacct يُنسَبُ إليها، فلو تحرّكَ هذا الرقمُ مع
                // المفتاحِ لكانَ تحرّكَ بلا صاحب.
                var onlineClients = onlineNames.Count;
                if (!scope.Unrestricted && onlineNames.Count > 0)
                {
                    var ids = scope.BranchIds;
                    var mineUsernames = new System.Collections.Generic.HashSet<string>(
                        await _context.Clients.AsNoTracking()
                            .Where(c => c.BranchId != null && ids.Contains(c.BranchId.Value))
                            .Select(c => c.Username).ToListAsync(),
                        System.StringComparer.OrdinalIgnoreCase);
                    onlineClients = onlineNames.Count(n => mineUsernames.Contains(n));
                }

                // 2. إحصائيات العملاء
                var totalClients = await _branches.Filter(_context.Clients, scope, c => c.BranchId).CountAsync();

                var subs = _branches.FilterByClient(_context.Subscriptions.AsNoTracking(), scope, s => s.ClientId);

                // محورُ «عملي أنا» شرطٌ على ما لهُ يدٌ معروفةٌ: البطاقةُ تحملُ «مَن فعّلَ»،
                // وأمّا إجماليُّ العملاءِ والمتصلونَ فلا فاعلَ مُعلَناً لهُما (Client.CreatedBy
                // لا يوسمُهُ مسارُ إنشاءٍ، والجلسةُ تصنعُها العلبةُ لا موظفٌ)، فيبقَيانِ على
                // المركزِ لا يتحرّكانِ بينَ قيمتَي المفتاحِ — والفرقُ بينَ «لا فاعلَ» و«فاعِلٌ
                // لم يُحمَلْ» هو ما يمنعُ رقماً يتبدّلُ بلا سبب.
                if (mine) subs = _actors.NarrowToHands(subs, scope.UserId, s => s.ActivatedByUserId);

                // أرقامُ الاشتراكاتِ الأربعةُ من قراءةٍ واحدةٍ لا أربع: كلُّ رقمٍ كانَ
                // يمسحُ الجدولَ نفسَهُ بشرطٍ، فيدفعُ الموظّفُ ثمنَ أربعةِ أسئلةٍ في كلِّ
                // فتحِ شاشةٍ مع أنَّ الخادمَ يستطيعُ أن يَعُدَّ الشروطَ في مسحٍ واحد.
                // عددُ العملاءِ الحيّينَ يبقى سؤالاً مستقلّاً لأنَّهُ Distinct على عمودٍ
                // غيرِ ما تعدُّهُ الشروطُ الأخرى، ودمجُهُ يعني حساباً في الذاكرةِ على
                // جدولِ الاشتراكاتِ كلِّهِ.
                var subStats = await subs
                    .GroupBy(_ => 1)
                    .Select(g => new
                    {
                        ExpiringToday = g.Count(s => s.IsActive && s.EndDate >= today && s.EndDate < tomorrow),
                        ExpiringSoon = g.Count(s => s.IsActive && s.EndDate > now && s.EndDate <= expiringWindowEnd),
                        Expired = g.Count(s => !s.IsActive && s.EndDate < now)
                    })
                    .FirstOrDefaultAsync();

                var activeClients = await subs
                    .Where(s => s.IsActive && s.EndDate > now)
                    .Select(s => s.ClientId)
                    .Distinct()
                    .CountAsync();

                var expiringToday = subStats?.ExpiringToday ?? 0;
                var expiringSoon = subStats?.ExpiringSoon ?? 0;
                var expiredClients = subStats?.Expired ?? 0;

                // 3. الباقات: الباقةُ نفسها مشتركة بين المراكز، لكن عددَ مشتركِيها ليس
                // كذلك — فيُعدّ من اشتراكات النطاق لا من جدول الباقات.
                var plansStats = await subs
                    .Where(s => s.IsActive && s.Plan != null)
                    .GroupBy(s => s.Plan.Name)
                    .Select(g => new PlanStatDto { Name = g.Key, Count = g.Count() })
                    .OrderByDescending(x => x.Count)
                    .ToListAsync();

                // 4. الماليةُ: رقمُ اللوحةِ من دفترِ الدفعاتِ الذي تفتحُهُ القائمةُ لا من
                // جدولِ الدفعاتِ كلِّه — بطاقةٌ عليا تجمعُ تحصيلَ زميلٍ في المركزِ نفسِهِ
                // تُقرأُ قراراً مالياً، والصفُّ المحجوبُ في /api/payments لا يسقطُ من
                // المجموعِ إلا بمحورِهِ لا بمركزِهِ. أمّا عدّاداتُ الاشتراكاتِ فبقيَت على
                // نطاقِ المركزِ لأنَّ البطاقةَ حالةُ خدمةٍ حيّةٍ لا سطرٌ في دفترٍ (قرارٌ
                // مكتوبٌ في «ملخّصِ المشتركِ» ومقيّدٌ بالحارسِ).
                var pays = await _actors.NarrowByActorAsync(
                    _branches.FilterByClient(_context.Payments.AsNoTracking(), scope, p => p.ClientId),
                    scope, ActorScopeService.PaymentsAll, p => p.CreatedByUserId);
                if (mine) pays = _actors.NarrowToHands(pays, scope.UserId, p => p.CreatedByUserId);

                // الشهرُ نطاقٌ لا دالةٌ على العمود: MONTH(Date)=6 يمنعُ MySQL من استعمالِ
                // فهرسِ التاريخِ، والنطاقُ [أولُ الشهرِ، أولُ التالي) سؤالٌ على الفهرس،
                // والمتساويانِ يُجمَعانِ في قراءةٍ واحدةٍ لأنَّ «اليومَ» جزءٌ من «الشهرِ».
                var revenue = await pays
                    .Where(p => p.Status == "Completed" && p.Date >= monthStart && p.Date < monthEnd)
                    .GroupBy(_ => 1)
                    .Select(g => new
                    {
                        Month = g.Sum(p => p.Amount),
                        Today = g.Sum(p => p.Date >= today && p.Date < tomorrow ? p.Amount : 0m)
                    })
                    .FirstOrDefaultAsync();

                var todayRevenue = revenue?.Today ?? 0m;
                var monthRevenue = revenue?.Month ?? 0m;

                // المصروفاتُ خارجَ المحوَرِ كلَيهِ: سطرُ الصرفِ يحملُ يدَ مُدخِلِهِ فعلاً
                // («Expense.CreatedBy» في Services/ExpenseService.cs:89)، لكن لا رمزَ اتساعٍ
                // لهُ في الكتالوجِ — لا «expenses.view.all» — فحصرُها بيدٍ بلا واسطةِ صلاحيةٍ
                // يبتدعُ محوراً لا يُراجَعُ، وبابُ السندِ محروسٌ برمزِ الكتالوجِ ودورَينِ.
                var monthExpenses = await _branches.Filter(_context.Expenses.AsNoTracking(), scope, e => e.BranchId)
                    .Where(e => e.Date >= monthStart && e.Date < monthEnd)
                    .SumAsync(e => (decimal?)(e.BaseAmount ?? e.Amount)) ?? 0m;

                // 5. الفواتير: الثلاثةُ أرقامُها من مسحٍ واحدٍ لجدولٍ واحد — كانَ كلُّ
                // رقمٍ يسألُ عن «غيرِ المدفوعةِ» من جديد — ومن دفترِ الفواتيرِ بمحورِهِ:
                // عدٌّ على سطرٍ يحجبُهُ /api/invoices يقرَعُ جرساً على صفحةٍ لا تُفتَح.
                var invoices = await _actors.NarrowByActorAsync(
                    _branches.FilterByClient(_context.Invoices.AsNoTracking(), scope, i => i.ClientId),
                    scope, ActorScopeService.InvoicesAll, i => i.CreatedByUserId);
                if (mine) invoices = _actors.NarrowToHands(invoices, scope.UserId, i => i.CreatedByUserId);

                var invoiceStats = await invoices
                    .Where(i => !i.IsPaid)
                    .GroupBy(_ => 1)
                    .Select(g => new
                    {
                        Pending = g.Count(i => i.DueDate >= now),
                        Overdue = g.Count(i => i.DueDate < now),
                        OverdueAmount = g.Sum(i => i.DueDate < now ? i.Total : 0m)
                    })
                    .FirstOrDefaultAsync();

                var pendingInvoices = invoiceStats?.Pending ?? 0;
                var overdueInvoices = invoiceStats?.Overdue ?? 0;
                var overdueAmount = invoiceStats?.OverdueAmount ?? 0m;

                // 6. قوائم
                // «مَن فعَّلَ» بندٌ في اللائحةِ لا سؤالٌ بعدها: اسمُ الفاعلِ يُقرَأُ من صفٍّ
                // محصورٍ سلفاً — من «subs» الخارجةِ من واسطةِ المركزِ — داخلَ الاستعلامِ
                // نفسِهِ، فلا رحلةٌ ثانيةٌ تكسرُ السقفَ المقيسَ ولا جدولُ المستخدمينَ يُفتَحُ
                // بسؤالٍ مستقلٍّ عنهُ. والفاقدُ (NULL قبلَ العمودِ أو من المؤقّتِ)
                // يُترَكُ فارغاً لا «النظامُ»: فراغٌ صادقٌ خيرٌ من نسبةٍ لم تُعلَم.
                var expiredList = await subs
                    .Include(s => s.Client)
                    .Include(s => s.Plan)
                    .Where(s => !s.IsActive && s.EndDate < now)
                    .OrderByDescending(s => s.EndDate)
                    .Take(5)
                    .Select(s => new ExpiredClientDto
                    {
                        FullName = s.Client != null ? s.Client.FullName : "",
                        Username = s.Client != null ? s.Client.Username : "",
                        Phone = s.Client != null ? s.Client.Phone : "",
                        PlanName = s.Plan != null ? s.Plan.Name : "",
                        EndDate = s.EndDate,
                        ActivatedBy = s.ActivatedByUserId == null ? null
                            : _context.Users.Where(u => u.Id == s.ActivatedByUserId)
                                .Select(u => u.FullName != "" && u.FullName != null ? u.FullName : u.Username)
                                .FirstOrDefault()
                    })
                    .ToListAsync();

                var expiringRaw = await subs
                    .Include(s => s.Client)
                    .Include(s => s.Plan)
                    .Where(s => s.IsActive && s.EndDate > now && s.EndDate <= expiringWindowEnd)
                    .OrderBy(s => s.EndDate)
                    .Take(5)
                    .Select(s => new
                    {
                        FullName = s.Client != null ? s.Client.FullName : "",
                        Username = s.Client != null ? s.Client.Username : "",
                        Phone = s.Client != null ? s.Client.Phone : "",
                        PlanName = s.Plan != null ? s.Plan.Name : "",
                        EndDate = s.EndDate,
                        ActivatedBy = s.ActivatedByUserId == null ? null
                            : _context.Users.Where(u => u.Id == s.ActivatedByUserId)
                                .Select(u => u.FullName != "" && u.FullName != null ? u.FullName : u.Username)
                                .FirstOrDefault()
                    })
                    .ToListAsync();

                // حساب الأيام المتبقية في الذاكرة (EF لا يترجم DateTime - DateTime بشكل موثوق)
                var expiringList = expiringRaw.Select(s => new ExpiringClientDto
                {
                    FullName = s.FullName,
                    Username = s.Username,
                    Phone = s.Phone,
                    PlanName = s.PlanName,
                    EndDate = s.EndDate,
                    DaysRemaining = (int)Math.Ceiling((s.EndDate - now).TotalDays),
                    ActivatedBy = s.ActivatedBy
                }).ToList();

                return Ok(ApiResponse<object>.Ok(new
                {
                    // الجوابُ يسمّي محوَرَهُ: لوحةٌ تُعرَضُ تحتَ عنوانٍ رقمٌ لا يُعرَفُ من أيِّ
                    // يدٍ جُمِعَ هي الشاشةُ نفسُها التي يثقُلُ عليها التصحيحُ لاحقاً.
                    axis = mine ? "mine" : "branch",
                    clients = new
                    {
                        total = totalClients,
                        active = activeClients,
                        online = onlineClients,
                        expiringToday,
                        expiringSoon,
                        // العدُّ من نافذةٍ يديرُها المديرُ، والشاشةُ كانت تسمّي ثلاثةً
                        // ثابتةً: فلو صارتِ النافذةُ سبعةً قالَتِ اللوحةُ «٣ أيامٍ» لرقمٍ
                        // عُدَّ من سبعةٍ. اللفظُ من Days() التي يلفظُ بها الجرسُ، فمعنىً
                        // واحدٌ لا يتثنّى بصيغتَينِ في شاشةٍ واحدةٍ.
                        expiringSoonWindow = Days(expiryDays),
                        expired = expiredClients
                    },
                    plans = plansStats,
                    financial = new
                    {
                        todayRevenue,
                        monthRevenue,
                        monthExpenses,
                        // فائضٌ نقديٌّ لا ربحٌ: تحصيلٌ في دفترِ الدفعاتِ ناقصَ مصروفاتٍ،
                        // وثمنُ ما خرجَ من الرفوفِ ليس في هذينِ الرقمينِ — فمن سمّاهُ
                        // ربحاً في اللوحةِ أضافَ ربحاً لا شاهدَ لهُ في ميزانٍ يقرَأُهُ صاحبُهُ.
                        monthCashSurplus = monthRevenue - monthExpenses,
                        pendingInvoices,
                        overdueInvoices,
                        overdueAmount
                    },
                    recent = new
                    {
                        expiredClientsList = expiredList,
                        expiringSoonList = expiringList
                    }
                }));
            }
            catch (Exception ex)
            {
                // الخطأُ المرميُّ في stdout لا يراهُ أحدٌ في حاويةٍ: يبقى الموظفُ أمامَ
                // شاشةٍ فارغةٍ والعطلُ في مكانٍ آخرَ. والسببُ الخامُ — أسماءُ جداولَ
                // وأعمدةٍ — لا يُعرضُ في اللوحةِ، يُذكرُ في السجلِّ وحدَه.
                _logger.LogError(ex, "لوحةُ التحكمِ: تعذّرَ إتمامُ الإحصائياتِ المعروضةِ.");
                return StatusCode(500, ApiResponse<string>.Fail(
                    "تعذّرَ حسابُ لوحةِ التحكمِ — سُجِّلَ السببُ في السجلِّ"));
            }
        }

        // 📈 الحصول على الإحصائيات العامة والنسب المئوية للتحويل المالي
        // إجمالياتُ العمرِ كلِّهِ — إيرادٌ ومصروفٌ وربحٌ — أرقامُ تقريرٍ ماليٍّ لا
        // مؤشِّرُ يومٍ في لوحةٍ: حارسُ الكتالوجِ هنا هو reports.financial، وإلّا قرأَ
        // كلُّ موظفٍ مركزُه في اللوحةِ ما لا يقرؤُهُ في صفحةِ التقارير.
        [HttpGet("stats")]
        [HasPermission("reports.financial")]
        public async Task<IActionResult> GetStats()
        {
            var scope = await _branches.CurrentAsync();

            // مجموعٌ بلا صفوفٍ لا يُرجع صفراً بل NULL في MySQL، فالتحويل إلى decimal
            // يرفع استثناءً ويقلب اللوحة 500 لأول موظفٍ مركزُه فارغ.
            // والإيرادُ العمرِيُّ من دفترِ الدفعاتِ بمحورِهِ لا من جدولِها: هذا رقمُ
            // «reports.financial» لكنَّهُ يبقى مجموعَ ما يراهُ صاحبُ الشاشةِ في صفحتِهِ،
            // فلا يُفتَحُ بابُ التقريرِ بما حجبَهُ بابُ القائمةِ.
            var payRows = await _actors.NarrowByActorAsync(
                _branches.FilterByClient(_context.Payments.AsNoTracking().Where(p => p.Status == "Completed"),
                    scope, p => p.ClientId),
                scope, ActorScopeService.PaymentsAll, p => p.CreatedByUserId);

            var totalRevenue = await payRows.SumAsync(p => (decimal?)p.Amount) ?? 0m;

            // الليرةُ وحدها ما يُجمع: سندٌ من صندوقٍ دولاريٍّ رقمُه «50» يعني خمسَين
            // وعشرين ألف ليرة، وجمعُه كما هو يُنقص المصروفاتَ ويكذبُ على الربح.
            var totalExpenses = await _branches
                .Filter(_context.Expenses.AsNoTracking(), scope, e => e.BranchId)
                .GroupBy(e => 1)
                .Select(g => g.Sum(e => e.BaseAmount ?? e.Amount))
                .FirstOrDefaultAsync();

            var subs = _branches.FilterByClient(_context.Subscriptions.AsNoTracking(), scope, s => s.ClientId);
            // عدّادانِ على جدولٍ واحدٍ في سؤالٍ واحد: لا معنىً في أن يمسحَ المُقيَّدُ
            // اشتراكاتِ مركزِهِ مرّتينِ ليعرفَ كم منها وكم منها حيّ.
            var subCounts = await subs
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    Total = g.Count(),
                    Active = g.Count(s => s.IsActive)
                })
                .FirstOrDefaultAsync();

            var totalSubscriptions = subCounts?.Total ?? 0;
            var activeSubscriptions = subCounts?.Active ?? 0;

            return Ok(ApiResponse<object>.Ok(new
            {
                totalRevenue,
                totalExpenses,
                // عمرُ الدفترِ كلِّهِ: فائضٌ نقديٌّ لا ربحٌ — لا ثمنَ بضاعةٍ داخلَهُ ولا
                // اشتراكٌ غيرُ محصَّلٍ، والاسمُ يقولُ ذلكَ لا يُترَكُ للقارئِ يخمِّنُهُ.
                totalCashSurplus = totalRevenue - totalExpenses,
                totalSubscriptions,
                activeSubscriptions,
                conversionRate = totalSubscriptions > 0 ? (double)activeSubscriptions / totalSubscriptions * 100 : 0
            }));
        }

        // 🔔 جلب تنبيهات لوحة القيادة الفورية (الاشتراكات، الفواتير، النواقص)
        // أرقامٌ على مستوى المركزِ والدفترِ → لليدِ الممنوحةِ رمزَ الجرسِ، لا لسمةِ دورٍ
        // تُقارَنُ نصّاً: بلا الرمزِ رفضٌ (٤٠٣) لا جرسٌ فارغٌ يوهمُ صاحبَهُ أن لا شيءَ
        // لديهِ، وتوكنُ بوابةِ العميلِ يسقطُ عندَ سياسةِ «Staff» قبلَ هذا البابِ.
        [HttpGet("notifications")]
        [HasPermission("dashboard.notifications")]
        public async Task<IActionResult> GetNotifications()
        {
            var now = DateTime.Now;
            var scope = await _branches.CurrentAsync();

            // الجرسُ يقرّع بما على صاحبه أن يفعل: تنبيهٌ بفواتيرَ لا يراها المُقيَّد
            // رقمٌ على شاشةٍ لا يفتحها. والنافذة والحدّ والمفعّل من لوحة الإعدادات،
            // فلا يُحسب بندٌ ثم يُرمى — الحساب نفسه يُتخطّى حين أُوقف.
            // وعدُّ المتأخراتِ من دفترِ الفواتيرِ بمحورِهِ: جرسٌ يعدُّ سندَ زميلٍ في
            // المركزِ يدعُو الموظفَ إلى صفحةٍ لا تُعطِيهِ سطرَها، فتصبحُ الإحالةُ كذبَها.
            var expiryDays = await _settings.ExpiryWarningDaysAsync();
            var lowStockAt = await _settings.LowStockThresholdAsync();
            var showExpiring = await _settings.GetBoolAsync("notify_expiring");
            var showOverdue = await _settings.GetBoolAsync("notify_overdue");
            var showLowStock = await _settings.GetBoolAsync("notify_low_stock");

            // طرفُ النافذة محسوبٌ هنا مرّةً واحدةً خارج الاستعلام: EF لا يترجم دالةً
            // داخل شرطٍ، واللوحةُ تعدّ من منتصف اليوم فالجرسُ يعدّ من منتصف اليوم.
            var bellWindowEnd = SystemSettingService.ExpiryWindowEnd(now, expiryDays);
            var expiringSoon = showExpiring
                ? await _branches
                    .FilterByClient(_context.Subscriptions.AsNoTracking(), scope, s => s.ClientId)
                    .CountAsync(s => s.IsActive && s.EndDate <= bellWindowEnd && s.EndDate > now)
                : 0;

            // الاشتراكاتُ في الجرسِ حالةُ خدمةٍ لا دفترُ مالٍ: تُعَدُّ من مركزِهِ كما في
            // اللوحةِ، أمّا سندُ الفاتورةِ فسطرُ دفترٍ بمحورِهِ.
            var overdueInvoices = showOverdue
                ? await (await _actors.NarrowByActorAsync(
                    _branches.FilterByClient(_context.Invoices.AsNoTracking(), scope, i => i.ClientId),
                    scope, ActorScopeService.InvoicesAll, i => i.CreatedByUserId))
                    .CountAsync(i => !i.IsPaid && i.DueDate < now)
                : 0;

            // المخزون رقمُ الشركة لا المركز: بطاقةُ المادة واحدةٌ ورفوفُها لم تُقسَّم بعد
            // (#117) — قياساً: رفٌّ واحدٌ في القاعدةِ بلا مركزٍ وعليهِ كلُّ الأرصدةِ،
            // فعدٌّ على رفوفِ النطاقِ يُنذِرُ بانتهاءٍ لا وجودَ لهُ. والمالكُ نفى عن
            // صفحةِ الموظفِ المقيَّدِ أيَّ تجميعٍ عامٍّ على مستوى النظامِ كلِّهِ، فلا
            // يُعرَضُ لهُ رقمٌ ليس رقمَ مركزِه ولا يُختَرَعُ لهُ رقمٌ آخر: البندُ يخرجُ
            // من جرسِ المُقيَّدِ غيرِ المشرفِ حتى تُقسَّم الرفوفُ، ويبقى كما هو للمحاسبِ
            // والمديرِ لأنَّ العهدةَ عليهما.
            var stockBellForMe = showLowStock
                && (scope.Unrestricted || BranchScopeService.IsSupervisorRole(scope.Role));
            var lowStockProducts = stockBellForMe
                ? await _context.Products.CountAsync(p => p.Quantity <= lowStockAt)
                : 0;

            var notifications = new List<object>();
            var timeStr = now.ToString("HH:mm");

            if (expiringSoon > 0)
            {
                notifications.Add(new
                {
                    id = "expiring-" + now.ToString("yyyyMMdd"),
                    title = "اشتراكات تنتهي قريباً",
                    message = $"{expiringSoon} اشتراك سينتهي خلال {Days(expiryDays)}",
                    type = "warning",
                    time = timeStr,
                    count = expiringSoon
                });
            }

            if (overdueInvoices > 0)
            {
                notifications.Add(new
                {
                    id = "overdue-" + now.ToString("yyyyMMdd"),
                    title = "فواتير متأخرة",
                    message = $"{overdueInvoices} فاتورة متأخرة الدفع",
                    type = "danger",
                    time = timeStr,
                    count = overdueInvoices
                });
            }

            if (lowStockProducts > 0)
            {
                notifications.Add(new
                {
                    id = "lowstock-" + now.ToString("yyyyMMdd"),
                    title = "مخزون منخفض",
                    message = $"{lowStockProducts} منتج وصل إلى {lowStockAt} أو أقل",
                    type = "info",
                    time = timeStr,
                    count = lowStockProducts
                });
            }

            // تنبيهاتُ الأبراج تُقرن أمام العدّادات: انقطاعٌ واقعٌ الآن خبرٌ، والعدّادُ رقم.
            // الأسطرُ من سجلّ صاحبها لا من حالة متصفّحه، فـ«مَن قرأ» يبقى جواباً في
            // القاعدة — جرسُ جهازٍ جديدٍ لا يُعلِن أن صاحبه لم يرَ شيئاً.
            var me = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 0;
            var towerRows = me > 0
                ? (await _alerts.UnreadForBellAsync(me, 8)).Select(a => (object)new
                {
                    id = "alert-" + a.Id,
                    title = a.Title,
                    message = a.Body,
                    type = a.Severity,
                    time = a.CreatedAt.ToString(a.CreatedAt.Date == now.Date ? "HH:mm" : "dd/MM HH:mm"),
                    link = a.Link
                })
                : Enumerable.Empty<object>();

            return Ok(ApiResponse<object>.Ok(towerRows.Concat(notifications).ToList()));
        }

        // صيغة العدد العربية ليست إنجليزية: كان النصّ الثابت يكتب «خلال 3 أيام» حتى
        // حين تجعل اللوحة النافذة يوماً واحداً، فيخرج «خلال 1 أيام». وهي صيغةُ العدّادِ
        // نفسه لا الجرسِ وحدَه — تُرسَلُ في `expiringSoonWindow` فلا تكتبُ الشاشةُ رقماً
        // لم تَرَهُ، ولا تُعرِّبُ العددَ من جديدٍ بصيغةٍ ثانيةٍ تنفردُ بها.
        private static string Days(int n) => n switch
        {
            <= 0 => "اليوم",
            1 => "يومٍ واحد",
            2 => "يومين",
            <= 10 => $"{n} أيام",
            _ => $"{n} يوماً"
        };
    }

    // 🗂️ تعاريف الـ DTOs المطلوبة للـ Strongly-Typed Mapping
    public class PlanStatDto
    {
        public string Name { get; set; }
        public int Count { get; set; }
    }

    public class ExpiredClientDto
    {
        public string FullName { get; set; }
        public string Username { get; set; }
        public string Phone { get; set; }
        public string PlanName { get; set; }
        public DateTime EndDate { get; set; }
        public string ActivatedBy { get; set; }
    }

    public class ExpiringClientDto
    {
        public string FullName { get; set; }
        public string Username { get; set; }
        public string Phone { get; set; }
        public string PlanName { get; set; }
        public DateTime EndDate { get; set; }
        public int DaysRemaining { get; set; }
        public string ActivatedBy { get; set; }
    }
}