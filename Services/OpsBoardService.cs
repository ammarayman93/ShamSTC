using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// «غرفة العمليات — اليوم»: طبقة قراءة فوق الجداول الموجودة أصلاً (طلبات التركيب،
    /// التذاكر، الأبراج، النطاقات، الاشتراكات، التحصيل، المخزون). لا كيانات جديدة ولا
    /// استدلال للأجهزة: كل رقم هنا كان موجوداً، لكنه كان موزّعاً على سبع شاشات.
    /// عدد الرحلات ثابت مهما كبر حجم البيانات.
    ///
    /// الغرفة تُقرأ من مركز، فأسماؤها وأموالها أسماءُ هذا المركز وأموالُه. ما يبقى
    /// على مستوى الشركة عمداً: الأبراج والنطاقات والمواد — لم تُقسَّم بين المراكز
    /// بعد، فعدٌّ لها لمركزٍ واحد يعني أن بقية الشبكة اختفت.
    /// </summary>
    public class OpsBoardService
    {
        private static readonly string[] OpenVisit = { "New", "Scheduled" };
        private static readonly string[] OpenTicket = { "Open", "InProgress" };
        private static readonly string[] HotPriority = { "Urgent", "High" };

        private const int ListCap = 40;
        private const double PoolWarnPercent = 75;

        private readonly AppDbContext _context;
        private readonly TowerReportService _towers;
        private readonly BranchScopeService _branches;

        public OpsBoardService(AppDbContext context, TowerReportService towers, BranchScopeService branches)
        {
            _context = context;
            _towers = towers;
            _branches = branches;
        }

        public async Task<OpsBoardDto> GetToday(int? staffId, bool mineOnly)
        {
            var now = DateTime.Now;
            var today = now.Date;
            var endOfToday = today.AddDays(1);
            var in3days = today.AddDays(3);
            var mine = mineOnly ? staffId : null;
            var scope = await _branches.CurrentAsync();

            // التضييق يُبنى مرة واحدة ويُركَّب قبل كل Take: قائمةٌ تُقصّ ثم تُرشَّح
            // تُظهر أقل مما طُلب، وعدٌّ يُحسب على غير ما يُعرض يكسر الغرفة كلها.
            IQueryable<Models.InstallationRequest> Visits()
                => _branches.FilterByClient(
                    _context.InstallationRequests.AsNoTracking(), scope, r => r.ClientId);

            IQueryable<Models.Ticket> Tickets()
                => _branches.FilterByClient(_context.Tickets.AsNoTracking(), scope, t => t.ClientId);

            IQueryable<Models.Subscription> Subs()
                => _branches.FilterByClient(_context.Subscriptions.AsNoTracking(), scope, s => s.ClientId);

            var board = new OpsBoardDto
            {
                GeneratedAt = now,
                MineOnly = mineOnly,
                StaffId = staffId,
                Counters = new OpsCountersDto(),
            };

            // ── زيارات الميدان: اليوم وما تأخّر عن موعده ──────────────────────────
            var visitRows = await Visits()
                .Where(r => OpenVisit.Contains(r.Status) && r.ScheduledDate != null && r.ScheduledDate < endOfToday)
                .Where(r => mine == null || r.AssignedTo == mine)
                .OrderBy(r => r.ScheduledDate)
                .Take(ListCap)
                .Select(r => new OpsVisitDto
                {
                    Id = r.Id,
                    RequestNumber = r.RequestNumber,
                    Status = r.Status,
                    ClientName = r.Client != null ? (r.Client.FullName ?? r.Client.Username) : null,
                    ContactName = r.ContactName,
                    Phone = r.Phone,
                    Address = r.Address,
                    ScheduledDate = r.ScheduledDate,
                    AssignedTo = r.AssignedTo,
                    AssignedName = r.AssignedUser != null ? r.AssignedUser.FullName : null,
                    CreatedAt = r.CreatedAt,
                })
                .ToListAsync();

            foreach (var v in visitRows)
            {
                var when = v.ScheduledDate!.Value;
                v.OverdueHours = Math.Round((now - when).TotalHours, 1);
                v.IsToday = when >= today && when < endOfToday;
            }

            board.VisitsToday = visitRows.Where(v => v.IsToday).ToList();
            board.VisitsOverdue = visitRows.Where(v => !v.IsToday).OrderBy(v => v.ScheduledDate).ToList();

            // ── التذاكر التي تنتظر عملاً ──────────────────────────────────────────
            var ticketRows = await Tickets()
                .Where(t => OpenTicket.Contains(t.Status))
                .Where(t => mine == null || t.AssignedTo == mine)
                .Where(t => mine != null || HotPriority.Contains(t.Priority) || t.AssignedTo == null)
                .OrderByDescending(t => t.Priority == "Urgent")
                .ThenByDescending(t => t.Priority == "High")
                .ThenBy(t => t.CreatedAt)
                .Take(ListCap)
                .Select(t => new OpsTicketDto
                {
                    Id = t.Id,
                    Title = t.Title,
                    Status = t.Status,
                    Priority = t.Priority,
                    Category = t.Category,
                    ClientName = t.Client != null ? (t.Client.FullName ?? t.Client.Username) : null,
                    AssignedTo = t.AssignedTo,
                    AssignedName = t.AssignedUser != null ? t.AssignedUser.FullName : null,
                    CreatedAt = t.CreatedAt,
                    Unassigned = t.AssignedTo == null,
                })
                .ToListAsync();

            foreach (var t in ticketRows) t.AgeHours = Math.Round((now - t.CreatedAt).TotalHours, 1);
            board.TicketsWaiting = ticketRows;

            // ── حمولة كل فنّي: مسنَد إليه اليوم/مفتوح/أنجز اليوم ──────────────────
            // الحملُ عملٌ في مركز، لا صفةٌ في الموظّف: فنّي يخدم مركزين يظهر في
            // غرفته حملُ مركزه فقط، وإلا قرأ زميلاً مشغولاً وهو فارغ.
            var visitStats = await Visits()
                .Where(r => r.AssignedTo != null)
                .GroupBy(r => r.AssignedTo)
                .Select(g => new
                {
                    UserId = g.Key.Value,
                    Open = g.Count(x => OpenVisit.Contains(x.Status)),
                    Today = g.Count(x => OpenVisit.Contains(x.Status) && x.ScheduledDate != null
                        && x.ScheduledDate >= today && x.ScheduledDate < endOfToday),
                    DoneToday = g.Count(x => x.Status == "Done" && x.ClosedAt != null
                        && x.ClosedAt >= today && x.ClosedAt < endOfToday),
                })
                .ToListAsync();

            var ticketStats = await Tickets()
                .Where(t => t.AssignedTo != null && OpenTicket.Contains(t.Status))
                .GroupBy(t => t.AssignedTo)
                .Select(g => new { UserId = g.Key.Value, Open = g.Count() })
                .ToListAsync();

            var staffIds = visitStats.Select(v => v.UserId).Union(ticketStats.Select(t => t.UserId)).ToList();
            if (mine != null) staffIds = new List<int> { mine.Value };

            var names = await _context.Users.AsNoTracking()
                .Where(u => staffIds.Contains(u.Id) && u.Status == "Active")
                .Select(u => new { u.Id, u.FullName, u.Role })
                .ToListAsync();

            var ticketMap = ticketStats.ToDictionary(x => x.UserId, x => x.Open);
            var visitMap = visitStats.ToDictionary(x => x.UserId, x => x);

            board.Workload = names
                .Select(u =>
                {
                    visitMap.TryGetValue(u.Id, out var vs);
                    ticketMap.TryGetValue(u.Id, out var ts);
                    return new OpsWorkloadDto
                    {
                        UserId = u.Id,
                        Name = string.IsNullOrWhiteSpace(u.FullName) ? u.Role : u.FullName,
                        VisitsToday = vs?.Today ?? 0,
                        VisitsOpen = vs?.Open ?? 0,
                        VisitsDoneToday = vs?.DoneToday ?? 0,
                        TicketsOpen = ts,
                    };
                })
                .Where(w => w.VisitsToday + w.VisitsOpen + w.VisitsDoneToday + w.TicketsOpen > 0)
                .OrderByDescending(w => w.VisitsToday)
                .ThenByDescending(w => w.VisitsOpen + w.TicketsOpen)
                .Take(20)
                .ToList();

            // ── الشبكة التي تحتاج انتباهاً (من لوحة الأبراج الجاهزة) ──────────────
            // اللوحةُ تُجلَبُ من خدمتِها لا من هنا: حاجزُ المركزِ فيها على قاعدةٍ واحدةٍ
            // للعتادِ (برجٌ بلا مركزٍ عهدةُ الشركة كلِّها) وأخرى صارمةٍ للناسِ والمالِ،
            // فأعدادُها هي ما يراهُ هذا الموظفُ في تقريرِ البرجِ لا ما تُخزِنُهُ القاعدةُ.
            var towerRows = await _towers.GetBoard();
            var attn = towerRows.Where(r => r.Tower.IsActive && (
                    r.Status == "Critical" || r.Status == "Offline" || r.LinksDown > 0
                    || r.StaleTelemetry || r.WeakSignals > 0 || r.OpenTickets > 0))
                .ToList();

            board.TowersAttention = attn
                .OrderBy(r => r.Status == "Critical" ? 0 : r.Status == "Offline" ? 1 : 2)
                .Take(12)
                .Select(r => new OpsTowerDto
                {
                    Id = r.Tower.Id,
                    Name = r.Tower.Name,
                    Code = r.Tower.Code,
                    Status = r.Status,
                    RoutersOnline = r.RoutersOnline,
                    RouterCount = r.RouterCount,
                    ApsOnline = r.ApsOnline,
                    ApCount = r.ApCount,
                    LinksDown = r.LinksDown,
                    WeakSignals = r.WeakSignals,
                    OpenTickets = r.OpenTickets,
                    StaleTelemetry = r.StaleTelemetry,
                })
                .ToList();

            // ── نطاقات IP التي تقترب من الامتلاء ─────────────────────────────────
            var assignCounts = await _context.StaticIpAssignments.AsNoTracking()
                .GroupBy(a => a.IpPoolId)
                .Select(g => new { PoolId = g.Key, N = g.Count() })
                .ToListAsync();
            var countMap = assignCounts.ToDictionary(x => x.PoolId, x => x.N);

            var poolRows = await _context.IpPools.AsNoTracking()
                .Where(p => p.IsActive)
                .Select(p => new { p.Id, p.Name, p.Subnet, TowerName = p.TowerSite != null ? p.TowerSite.Name : null })
                .ToListAsync();

            var fullPools = poolRows
                .Select(p =>
                {
                    var usable = TowerReportService.UsableHosts(p.Subnet) ?? 0;
                    var assigned = countMap.TryGetValue(p.Id, out var n) ? n : 0;
                    return new OpsPoolDto
                    {
                        Id = p.Id,
                        Name = p.Name,
                        Subnet = p.Subnet,
                        TowerName = p.TowerName,
                        Usable = usable,
                        Assigned = assigned,
                        UsedPercent = usable > 0 ? Math.Round(assigned * 100.0 / usable, 1) : 0,
                    };
                })
                .Where(p => p.Usable > 0 && p.UsedPercent >= PoolWarnPercent)
                .OrderByDescending(p => p.UsedPercent)
                .ToList();

            board.PoolsNearFull = fullPools.Take(12).ToList();

            // ── اشتراكات تنتهي + من ينتهي اليوم/منتهي ────────────────────────────
            board.ExpiringSoon = await Subs()
                .Where(s => s.IsActive && s.EndDate >= now && s.EndDate < in3days)
                .OrderBy(s => s.EndDate)
                .Take(20)
                .Select(s => new OpsExpiringDto
                {
                    ClientId = s.ClientId,
                    ClientName = s.Client != null ? (s.Client.FullName ?? s.Client.Username) : null,
                    Phone = s.Client != null ? s.Client.Phone : null,
                    PlanName = s.Plan != null ? s.Plan.Name : null,
                    EndDate = s.EndDate,
                })
                .ToListAsync();

            foreach (var e in board.ExpiringSoon) e.DaysLeft = (int)Math.Ceiling((e.EndDate - now).TotalDays);

            // ── المال + المخزون ──────────────────────────────────────────────────
            // (decimal?) ثم ?? 0: التحصيل المرشّح قد يكون صفراً، وSUM() على صفراً
            // تعود NULL فتفجر الغرفة كلها بدل أن تعرض صفراً.
            var collectedToday = await _branches
                .FilterByClient(_context.Payments.AsNoTracking(), scope, p => p.ClientId)
                .Where(p => p.Status == "Completed" && p.Date >= today && p.Date < endOfToday)
                .SumAsync(p => (decimal?)p.Amount) ?? 0m;

            // عدٌّ ومجموعٌ في مسحةٍ واحدةٍ على القاعدةِ المرشَّحة: تحميلُ كلِّ فاتورةٍ متأخرةٍ
            // إلى الذاكرةٍ ثم Ask Count()/Sum() عليها يَدفعُ بايتاتٍ لا تطلبُها الشاشة.
            var overdue = await _branches
                .FilterByClient(_context.Invoices.AsNoTracking(), scope, i => i.ClientId)
                .Where(i => !i.IsPaid && i.DueDate < now)
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    Count = g.Count(),
                    Amount = g.Sum(i => (decimal?)i.Total),
                })
                .FirstOrDefaultAsync();

            // الموادُ رفٌّ واحد للشركة حتى تُقسم المخازن (#117): عدٌّ لمركزٍ وحده
            // يوحي بأن الرفوف الأخرى فارغة.
            var lowStock = await _context.Products.AsNoTracking()
                .Where(p => p.IsActive && p.Quantity <= (p.MinStockAlert ?? 5))
                .OrderBy(p => p.Quantity)
                .Select(p => new OpsStockDto { Id = p.Id, Name = p.Name, Code = p.Code, Quantity = p.Quantity, Unit = p.Unit })
                .ToListAsync();

            var unassignedVisits = await Visits()
                .CountAsync(r => OpenVisit.Contains(r.Status) && r.AssignedTo == null);

            // ثلاثةُ عدّاداتٍ على التذاكرِ كانت ثلاثَ مسحاتٍ للجدولِ نفسِه، وعدّادا الاشتراكاتِ
            // مسحتين: كلُّ مجموعةٍ تُجمَعُ في سطرٍ واحدٍ بقاعدةِ الفرزِ نفسِها، فلا يختلفُ
            // رقمٌ على اللوحةِ عن رقمٍ فيها لأنَّ صفّاً دخلَ بينَ السؤالِ والسؤال.
            var ticketCounts = await Tickets()
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    Waiting = g.Count(t => OpenTicket.Contains(t.Status) && (mine == null || t.AssignedTo == mine)),
                    Urgent = g.Count(t => OpenTicket.Contains(t.Status) && HotPriority.Contains(t.Priority)
                        && (mine == null || t.AssignedTo == mine)),
                    Unassigned = g.Count(t => OpenTicket.Contains(t.Status) && t.AssignedTo == null),
                })
                .FirstOrDefaultAsync();

            var subCounts = await Subs()
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    ExpiringToday = g.Count(s => s.IsActive && s.EndDate >= today && s.EndDate < endOfToday),
                    Expired = g.Count(s => !s.IsActive && s.EndDate < now),
                })
                .FirstOrDefaultAsync();

            board.Counters = new OpsCountersDto
            {
                VisitsToday = board.VisitsToday.Count,
                VisitsOverdue = board.VisitsOverdue.Count,
                VisitsUnassigned = unassignedVisits,
                TicketsWaiting = ticketCounts?.Waiting ?? 0,
                TicketsUrgent = ticketCounts?.Urgent ?? 0,
                TicketsUnassigned = ticketCounts?.Unassigned ?? 0,
                TowersAttn = attn.Count,
                PoolsNearFull = fullPools.Count,
                SubsExpiringToday = subCounts?.ExpiringToday ?? 0,
                SubsExpired = subCounts?.Expired ?? 0,
                LowStock = lowStock.Count,
                CollectedToday = collectedToday,
                OverdueAmount = overdue?.Amount ?? 0m,
                OverdueInvoices = overdue?.Count ?? 0,
            };

            board.LowStock = lowStock.Take(20).ToList();

            return board;
        }
    }
}
