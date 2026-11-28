using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// لوحة المهام الموحّدة فوق طابوري العمل الموجودين أصلاً: تذاكر الدعم وطلبات التركيب.
    /// لا كيان ثالث — «مهمة» عامة كانت ستعني أن الفني يكتب عمله في مكانين، وأن كل إحصاء
    /// في التقارير سيحتاج يسأل جدولاً جديداً لا يعرفه أحد.
    ///
    /// الأعمدة أربعة مراحل، والمرحلة تُترجم لكل نوع إلى حالته الخاصة، فلا يُطلب من
    /// المتصفح أن يعرف أن «Scheduled» تركيبٌ مقابل «InProgress» تذكرة.
    /// </summary>
    public class TaskBoardService
    {
        public static readonly string[] StageKeys = { "new", "doing", "done", "closed" };

        private static readonly Dictionary<string, string> StageLabels = new()
        {
            ["new"] = "جديد",
            ["doing"] = "قيد العمل",
            ["done"] = "أُنجز",
            ["closed"] = "مغلق / ملغى",
        };

        private static readonly Dictionary<string, string> TicketStage = new()
        {
            ["Open"] = "new",
            ["InProgress"] = "doing",
            ["Resolved"] = "done",
            ["Closed"] = "closed",
        };

        private static readonly Dictionary<string, string> InstallStage = new()
        {
            ["New"] = "new",
            ["Scheduled"] = "doing",
            ["Done"] = "done",
            ["Cancelled"] = "closed",
        };

        private static readonly Dictionary<string, string> TicketOfStage = new()
        {
            ["new"] = "Open",
            ["doing"] = "InProgress",
            ["done"] = "Resolved",
            ["closed"] = "Closed",
        };

        private static readonly Dictionary<string, string> InstallOfStage = new()
        {
            ["new"] = "New",
            ["doing"] = "Scheduled",
            ["done"] = "Done",
            ["closed"] = "Cancelled",
        };

        private static readonly string[] ClosedStatuses = { "Resolved", "Closed", "Done", "Cancelled" };

        private static readonly string[] KnownTicketStatuses = { "Open", "InProgress", "Resolved", "Closed" };
        private static readonly string[] KnownInstallStatuses = { "New", "Scheduled", "Done", "Cancelled" };

        /// <summary>سقف البطاقات لكل رحلة قراءة: اللوحة تعرض العمود لا-archive.</summary>
        private const int Cap = 150;

        private readonly AppDbContext _db;
        private readonly AuditService _audit;
        private readonly InstallationRequestService _installations;
        private readonly BranchScopeService _branches;

        public TaskBoardService(AppDbContext db, AuditService audit, InstallationRequestService installations,
            BranchScopeService branches)
        {
            _db = db;
            _audit = audit;
            _installations = installations;
            _branches = branches;
        }

        private class Filter
        {
            public DateTime From;
            public string Kind = "all";
            public int? TechId;
            public int? BranchId;
            public BranchScope Scope = new BranchScope { Unrestricted = true };
        }

        public async Task<TaskBoardDto> GetBoard(string kind, int? techId, int? branchId, int days, int? staffId, bool mineOnly)
        {
            kind = (kind ?? "all").Trim().ToLowerInvariant();
            if (kind != "ticket" && kind != "install") kind = "all";

            var now = DateTime.Now;
            days = Math.Min(365, Math.Max(1, days));
            // اللوحة شاشة عمل يومية لموظّف المركز: بطاقاته وعدّاداته وحمولة فنّيه
            // وفرقُ مراكزه — كلّها تُقرأ من نطاقه، لا من قاعدة المالك.
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "الفرع المطلوب");
            var f = new Filter
            {
                From = now.AddDays(-days),
                Kind = kind,
                TechId = mineOnly ? staffId : techId,
                BranchId = branchId,
                Scope = scope,
            };

            var board = new TaskBoardDto
            {
                GeneratedAt = now,
                Days = days,
                Kind = kind,
                TechId = f.TechId,
                BranchId = branchId,
                MineOnly = mineOnly,
                StaffId = staffId,
            };

            var today = now.Date;
            var tomorrow = today.AddDays(1);

            var cards = new List<TaskCardDto>();
            var trimmed = false;

            if (kind != "install")
            {
                var tq = _branches.FilterByClient(_db.Tickets.AsNoTracking(), scope, t => t.ClientId)
                    .Where(t => t.CreatedAt >= f.From || !ClosedStatuses.Contains(t.Status));
                if (f.TechId.HasValue) tq = tq.Where(t => t.AssignedTo == f.TechId.Value);
                if (f.BranchId.HasValue) tq = tq.Where(t => t.Client != null && t.Client.BranchId == f.BranchId.Value);

                // البطاقات مقصوصةٌ بالسقف، فالحيّ يجب أن يسبق المؤرشف وإلا اختفت
                // بطاقةٌ جديدةٌ خلف مئتي تذكرةٍ أُغلقت قبل شهر.
                var rows = await tq.OrderBy(t => t.Status != "Open" && t.Status != "InProgress")
                    .ThenBy(t => t.CreatedAt).Take(Cap + 1).Select(t => new TaskCardDto
                {
                    Kind = "ticket",
                    Id = t.Id,
                    Status = t.Status,
                    Title = string.IsNullOrWhiteSpace(t.Title) ? "(بلا عنوان)" : t.Title,
                    ClientId = t.ClientId,
                    ClientName = t.Client != null ? (t.Client.FullName ?? t.Client.Username) : null,
                    Phone = t.Client != null ? t.Client.Phone : null,
                    Priority = t.Priority,
                    Category = t.Category,
                    BranchId = t.Client != null ? t.Client.BranchId : null,
                    BranchName = t.Client != null && t.Client.Branch != null ? t.Client.Branch.Name : null,
                    AssignedTo = t.AssignedTo,
                    AssignedName = t.AssignedUser != null ? t.AssignedUser.FullName : null,
                    CreatedAt = t.CreatedAt,
                    Replies = t.Replies.Count,
                }).ToListAsync();

                if (rows.Count > Cap) { trimmed = true; rows = rows.Take(Cap).ToList(); }
                cards.AddRange(rows);
            }

            if (kind != "ticket")
            {
                var iq = _branches.FilterByClient(_db.InstallationRequests.AsNoTracking(), scope, r => r.ClientId)
                    .Where(r => r.CreatedAt >= f.From || !ClosedStatuses.Contains(r.Status));
                if (f.TechId.HasValue) iq = iq.Where(r => r.AssignedTo == f.TechId.Value);
                if (f.BranchId.HasValue) iq = iq.Where(r => r.Client != null && r.Client.BranchId == f.BranchId.Value);

                var rows = await iq.OrderBy(r => r.Status != "New" && r.Status != "Scheduled")
                    .ThenBy(r => r.CreatedAt).Take(Cap + 1).Select(r => new TaskCardDto
                {
                    Kind = "install",
                    Id = r.Id,
                    Status = r.Status,
                    RequestNumber = r.RequestNumber,
                    Title = string.IsNullOrWhiteSpace(r.Description) ? $"تركيب — {r.Address}" : r.Description,
                    ClientId = r.ClientId,
                    ClientName = r.Client != null ? (r.Client.FullName ?? r.Client.Username) : null,
                    Phone = r.Phone,
                    Address = r.Address,
                    BranchId = r.Client != null ? r.Client.BranchId : null,
                    BranchName = r.Client != null && r.Client.Branch != null ? r.Client.Branch.Name : null,
                    AssignedTo = r.AssignedTo,
                    AssignedName = r.AssignedUser != null ? r.AssignedUser.FullName : null,
                    CreatedAt = r.CreatedAt,
                    ScheduledDate = r.ScheduledDate,
                }).ToListAsync();

                if (rows.Count > Cap) { trimmed = true; rows = rows.Take(Cap).ToList(); }
                cards.AddRange(rows);
            }

            foreach (var c in cards)
            {
                c.Stage = StageOf(c);
                c.AgeHours = Math.Round(Math.Max(0, (now - c.CreatedAt).TotalHours), 1);
                c.Unassigned = c.AssignedTo == null;
                if (c.Kind == "install" && c.ScheduledDate.HasValue && !ClosedStatuses.Contains(c.Status))
                {
                    var when = c.ScheduledDate.Value;
                    c.Overdue = when < now;
                    c.IsToday = when >= today && when < tomorrow;
                }
            }

            // حالة مجهولة من كتابة قديمة: لا تُرمى في عمودٍ عشوائي ولا تختفي — تُعرض
            // في «جديد» مع أن أصلها يبقى ظاهراً في البطاقة.
            foreach (var c in cards.Where(c => c.Stage == null)) c.Stage = "new";
            var order = new[] { "Urgent", "High", "Medium", "Low" };
            board.Stages = StageKeys.Select(k =>
            {
                var inStage = cards.Where(c => c.Stage == k).ToList();
                return new TaskStageDto
                {
                    Key = k,
                    Label = StageLabels[k],
                    Count = CountOf(k, f),
                    Unassigned = inStage.Count(c => c.Unassigned),
                    Overdue = inStage.Count(c => c.Overdue),
                    Cards = inStage
                        .OrderByDescending(c => c.Kind == "ticket" && c.Priority == "Urgent")
                        .ThenByDescending(c => c.IsToday)
                        .ThenByDescending(c => c.Overdue)
                        .ThenBy(c => order.Contains(c.Priority) ? Array.IndexOf(order, c.Priority) : 9)
                        .ThenBy(c => c.CreatedAt)
                        .ToList(),
                };
            }).ToList();

            board.Trimmed = trimmed;
            board.TotalMatched = cards.Count;
            board.Branches = await _branches
                .Filter(_db.Branches.AsNoTracking(), scope, b => b.Id)
                .Where(b => b.IsActive)
                .OrderBy(b => b.Name)
                .Select(b => new BranchOptionDto { Id = b.Id, Name = b.Name })
                .ToListAsync();
            board.Techs = await LoadTechLoad(f);

            return board;
        }

        private static string StageOf(TaskCardDto c) =>
            c.Kind == "ticket"
                ? (TicketStage.TryGetValue(c.Status ?? "", out var ts) ? ts : null)
                : (InstallStage.TryGetValue(c.Status ?? "", out var is2) ? is2 : null);

        /// <summary>
        /// عدّاد العمود من الجدول كلّه: البطاقات مقصوصةٌ بسقف العرض، فلو حُسب العدّاد
        /// منها لقال العمود «١٥٠» وهو يحمل ألفاً. العدّاد يطابق نافذة اللوحة ونوعها
        /// وإلا بقي رقمٌ لا يوصف ما يُعرض تحته بعد كل فلترة. وكل حالةٍ خارج المفردات
        /// تُعدّ حيث تُعرض («جديد») لا حيث تُجهل، فالرقم الذي يخالف قائمته كذبة.
        /// </summary>
        private int CountOf(string stage, Filter f)
        {
            var n = 0;
            if (f.Kind != "install")
            {
                var tStatus = TicketOfStage[stage];
                var tq = _branches.FilterByClient(_db.Tickets.AsNoTracking(), f.Scope, t => t.ClientId)
                    .Where(t =>
                    t.Status == tStatus || (stage == "new" && (t.Status == null || !KnownTicketStatuses.Contains(t.Status))));
                tq = tq.Where(t => t.CreatedAt >= f.From || !ClosedStatuses.Contains(t.Status));
                if (f.TechId.HasValue) tq = tq.Where(t => t.AssignedTo == f.TechId.Value);
                if (f.BranchId.HasValue) tq = tq.Where(t => t.Client != null && t.Client.BranchId == f.BranchId.Value);
                n += tq.Count();
            }
            if (f.Kind != "ticket")
            {
                var iStatus = InstallOfStage[stage];
                var iq = _branches.FilterByClient(_db.InstallationRequests.AsNoTracking(), f.Scope, r => r.ClientId)
                    .Where(r =>
                    r.Status == iStatus || (stage == "new" && (r.Status == null || !KnownInstallStatuses.Contains(r.Status))));
                iq = iq.Where(r => r.CreatedAt >= f.From || !ClosedStatuses.Contains(r.Status));
                if (f.TechId.HasValue) iq = iq.Where(r => r.AssignedTo == f.TechId.Value);
                if (f.BranchId.HasValue) iq = iq.Where(r => r.Client != null && r.Client.BranchId == f.BranchId.Value);
                n += iq.Count();
            }
            return n;
        }

        /// <summary>
        /// حمولة الفنيين تُقرأ من النوع المعروض: لوحة «التركيبات فقط» لا يجب أن تصفّ
        /// الفنيين بأعمالٍ ليست على الشاشة.
        /// </summary>
        private async Task<List<TaskTechDto>> LoadTechLoad(Filter f)
        {
            var showTickets = f.Kind != "install";
            var showInstalls = f.Kind != "ticket";

            var ids = new List<int>();
            if (showTickets) ids.AddRange(await _branches
                .FilterByClient(_db.Tickets.AsNoTracking(), f.Scope, t => t.ClientId)
                .Where(t => t.AssignedTo != null).Select(t => t.AssignedTo.Value).Distinct().ToListAsync());
            if (showInstalls) ids.AddRange(await _branches
                .FilterByClient(_db.InstallationRequests.AsNoTracking(), f.Scope, r => r.ClientId)
                .Where(r => r.AssignedTo != null).Select(r => r.AssignedTo.Value).Distinct().ToListAsync());
            ids = ids.Distinct().ToList();
            if (ids.Count == 0) return new List<TaskTechDto>();

            var today = DateTime.Now.Date;
            var tomorrow = today.AddDays(1);

            var byTech = await _db.Users.AsNoTracking()
                .Where(u => ids.Contains(u.Id))
                .Select(u => new TaskTechDto { Id = u.Id, Name = string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName, Role = u.Role })
                .ToListAsync();

            var tMap = new Dictionary<int, int>();
            if (showTickets)
                foreach (var g in await _branches
                    .FilterByClient(_db.Tickets.AsNoTracking(), f.Scope, t => t.ClientId)
                    .Where(t => t.AssignedTo != null && (t.Status == "Open" || t.Status == "InProgress"))
                    .Where(t => f.BranchId == null || (t.Client != null && t.Client.BranchId == f.BranchId))
                    .GroupBy(t => t.AssignedTo.Value)
                    .Select(g => new { Id = g.Key, Active = g.Count() })
                    .ToListAsync()) tMap[g.Id] = g.Active;

            var iMap = new Dictionary<int, (int Active, int DueToday, int Overdue)>();
            if (showInstalls)
                foreach (var g in await _branches
                    .FilterByClient(_db.InstallationRequests.AsNoTracking(), f.Scope, r => r.ClientId)
                    .Where(r => r.AssignedTo != null && (r.Status == "New" || r.Status == "Scheduled"))
                    .Where(r => f.BranchId == null || (r.Client != null && r.Client.BranchId == f.BranchId))
                    .GroupBy(r => r.AssignedTo.Value)
                    .Select(g => new
                    {
                        Id = g.Key,
                        Active = g.Count(),
                        DueToday = g.Count(x => x.ScheduledDate != null && x.ScheduledDate >= today && x.ScheduledDate < tomorrow),
                        Overdue = g.Count(x => x.ScheduledDate != null && x.ScheduledDate < today),
                    })
                    .ToListAsync()) iMap[g.Id] = (g.Active, g.DueToday, g.Overdue);

            foreach (var tech in byTech)
            {
                tech.Active = (tMap.TryGetValue(tech.Id, out var a) ? a : 0)
                            + (iMap.TryGetValue(tech.Id, out var i) ? i.Active : 0);
                tech.DueToday = iMap.TryGetValue(tech.Id, out var v) ? v.DueToday : 0;
                tech.Overdue = iMap.TryGetValue(tech.Id, out var o) ? o.Overdue : 0;
            }

            return byTech
                .Where(t => t.Active + t.DueToday + t.Overdue > 0)
                .OrderByDescending(t => t.DueToday)
                .ThenByDescending(t => t.Active)
                .Take(25)
                .ToList();
        }

        public async Task<InstallationConflictDto> CheckConflicts(int techId, DateTime date, int? exceptId)
        {
            var local = date.Kind == DateTimeKind.Utc ? date.ToLocalTime() : date;
            var day = local.Date;
            var next = day.AddDays(1);

            var rows = await _branches.FilterByClient(_db.InstallationRequests.AsNoTracking(),
                    await _branches.CurrentAsync(), r => r.ClientId)
                .Where(r => r.AssignedTo == techId && r.Id != (exceptId ?? -1)
                    && (r.Status == "New" || r.Status == "Scheduled")
                    && r.ScheduledDate != null && r.ScheduledDate >= day && r.ScheduledDate < next)
                .OrderBy(r => r.ScheduledDate)
                .Select(r => new InstallationSlotDto
                {
                    Id = r.Id,
                    RequestNumber = r.RequestNumber,
                    ScheduledDate = r.ScheduledDate,
                    ClientName = r.Client != null ? (r.Client.FullName ?? r.Client.Username) : null,
                    Address = r.Address,
                })
                .ToListAsync();

            var hour = rows.Count(r => r.ScheduledDate.HasValue
                && r.ScheduledDate.Value.Date == local.Date && r.ScheduledDate.Value.Hour == local.Hour);

            return new InstallationConflictDto
            {
                TechId = techId,
                Date = day,
                SameDay = rows.Count,
                SameHour = hour,
                Slots = rows,
                Busy = rows.Count >= 4,
            };
        }

        public async Task<(bool ok, string message, object card)> Move(MoveTaskDto dto, int? actorId, bool canWriteTickets)
        {
            if (dto == null) return (false, "بيانات غير صالحة", null);

            var kind = (dto.Kind ?? "").Trim().ToLowerInvariant();
            var stage = (dto.Stage ?? "").Trim().ToLowerInvariant();
            if (kind != "ticket" && kind != "install") return (false, "نوع المهمة غير معروف", null);
            if (!StageLabels.ContainsKey(stage)) return (false, "مرحلة غير معروفة", null);
            if (dto.Id <= 0) return (false, "معرّف غير صحيح", null);
            if (kind == "ticket" && !canWriteTickets) return (false, "تحريك التذاكر مقصور على الإدارة والدعم", null);

            if (dto.AssignTo.HasValue && dto.Unassign)
                return (false, "لا يمكن الإسناد وفكّه معاً", null);

            if (dto.AssignTo.HasValue && !await _db.Users.AnyAsync(u => u.Id == dto.AssignTo.Value))
                return (false, "الفني المحدّد غير موجود", null);

            return kind == "ticket" ? await MoveTicket(dto, stage, actorId) : await MoveInstall(dto, stage);
        }

        private async Task<(bool, string, object)> MoveTicket(MoveTaskDto dto, string stage, int? actorId)
        {
            var t = await _db.Tickets.FirstOrDefaultAsync(x => x.Id == dto.Id);
            if (t == null) return (false, "التذكرة غير موجودة", null);

            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), t.ClientId, "التذكرة");

            var target = TicketOfStage[stage];
            var from = t.Status;

            if (dto.AssignTo.HasValue) t.AssignedTo = dto.AssignTo;
            else if (dto.Unassign) t.AssignedTo = null;

            if (t.Status != target)
            {
                t.Status = target;
                // ResolvedAt شهادة إغلاق: من أعاد البطاقة إلى العمل يجب أن تفنى شهادته،
                // وإلا عدّت التقارير التذكرة مغلقةً وهي في عميد قيد العمل.
                t.ResolvedAt = target == "Resolved" || target == "Closed" ? DateTime.Now : (DateTime?)null;
            }

            await _db.SaveChangesAsync();
            await _audit.Log("TaskBoard", "Ticket", t.Id,
                $"{from ?? "-"} → {target}" + (dto.AssignTo.HasValue || dto.Unassign ? $" | إسناد {(t.AssignedTo?.ToString() ?? "بلا")}" : "")
                + (string.IsNullOrWhiteSpace(dto.Note) ? "" : $" | {dto.Note}"));

            return (true, "تم التحريك", new { kind = "ticket", id = t.Id, status = t.Status, assignedTo = t.AssignedTo });
        }

        private async Task<(bool, string, object)> MoveInstall(MoveTaskDto dto, string stage)
        {
            var existing = await _db.InstallationRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == dto.Id);
            if (existing == null) return (false, "طلب التركيب غير موجود", null);

            var when = dto.ScheduledDate;
            if (when == null && stage == "doing") when = existing.ScheduledDate ?? DateTime.Now.Date.AddHours(10);

            var updated = await _installations.Update(dto.Id, new UpdateInstallationDto
            {
                Status = InstallOfStage[stage],
                ScheduledDate = when,
                AssignedTo = dto.AssignTo,
                Unassign = dto.Unassign,
                StaffNotes = dto.Note,
            }, null);

            if (updated == null) return (false, "طلب التركيب غير موجود", null);
            return (true, "تم التحريك", updated);
        }
    }
}
