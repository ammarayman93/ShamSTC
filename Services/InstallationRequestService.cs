using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Helpers;

namespace ISPSystem.Services
{
    /// <summary>
    /// طلبات التركيب الواردة من بوابة العميل. لا تُنسج على التذاكر: هذا المسار يحتاج
    /// تاريخاً وفنياً وعنوان موقع، لا نصّ محادثة.
    /// </summary>
    public class InstallationRequestService
    {
        private static readonly string[] OpenStatuses = { "New", "Scheduled" };
        private static readonly string[] Statuses = { "New", "Scheduled", "Done", "Cancelled" };

        // طلبات التركيب نادرة ومكلفة، والحدّ يمنع البوابة أن تتحوّل قوائم انتظار مكرّرة
        private const int MaxOpenPerClient = 5;

        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly BranchScopeService _branches;

        public InstallationRequestService(AppDbContext context, AuditService audit, BranchScopeService branches)
        {
            _context = context;
            _audit = audit;
            _branches = branches;
        }

        public async Task<InstallationDetailDto> Create(int clientId, CreateInstallationDto dto)
        {
            if (dto == null) throw new Exception("بيانات الطلب غير صالحة");

            var phone = (dto.Phone ?? "").Trim();
            var address = (dto.Address ?? "").Trim();
            var description = (dto.Description ?? "").Trim();

            if (phone.Length < 6) throw new Exception("رقم الهاتف قصير — اكتب رقماً يمكن الاتصال به");
            if (address.Length < 5) throw new Exception("اكتب عنوان الموقع كاملاً (الحيّ/الشارع/العلامة)");
            if (description.Length < 10) throw new Exception("اكتب وصفاً لا يقل عن عشرة أحرف");

            var open = await _context.InstallationRequests
                .CountAsync(r => r.ClientId == clientId && OpenStatuses.Contains(r.Status));
            if (open >= MaxOpenPerClient)
                throw new Exception($"لديك {open} طلب تركيب قيد التنفيذ — راجعها قبل طلب جديد");

            var preferred = LocalOf(dto.PreferredDate)?.Date;
            if (preferred.HasValue)
            {
                var today = DateTime.Now.Date;
                if (preferred.Value < today)
                    throw new Exception("التاريخ المطلوب في الماضي — اختر تاريخاً قادماً");
                if (preferred.Value > today.AddYears(1))
                    throw new Exception("التاريخ بعيد أكثر من سنة");
            }

            var client = await _context.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == clientId);

            var request = new InstallationRequest
            {
                RequestNumber = await GenerateNumber(),
                ClientId = clientId,
                Status = "New",
                ContactName = Cut((dto.ContactName ?? client?.FullName)?.Trim(), 120),
                Phone = Cut(phone, 40),
                Address = Cut(address, 300),
                PreferredDate = preferred,
                Description = Cut(description, 1500),
                CreatedAt = DateTime.Now,
            };

            _context.InstallationRequests.Add(request);
            await _context.SaveChangesAsync();

            await _audit.Log("CreateInstallation", "InstallationRequest", request.Id,
                $"{request.RequestNumber} للعميل {client?.Username ?? clientId.ToString()} — {request.Address}");
            return await GetForStaff(request.Id);
        }

        /// <summary>
        /// تركيبٌ يسجّله الطاقم (هاتفٌ أو زيارة نافذة). نفس الأعمدة ومحرّك الترقيم،
        /// بلا سقف الخمسة الطلبات: ذلك السقف يحرس البوابة من طلباتٍ مكرّرة، ومن يضغط
        /// الزرّ هنا موظفٌ يرى الشاشة أمامه. يُمنع التكرار بوصفه: عنوانٌ مفتوح مماثل
        /// لعميلٍ نفسه — لأنه الخطأ الذي يتكرّر فعلاً.
        /// </summary>
        public async Task<InstallationDetailDto> CreateByStaff(int clientId, StaffCreateInstallationDto dto, int? actorId)
        {
            if (dto == null) throw new Exception("بيانات الطلب غير صالحة");

            var client = await _context.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == clientId);
            if (client == null) throw new Exception("العميل غير موجود");

            // عنوان الموقع واسم العميل بيانات مركزه: لا يُفتح طلب تركيبٍ على جار.
            _branches.EnsureVisible(await _branches.CurrentAsync(), client.BranchId, "العميل");

            var phone = (dto.Phone ?? "").Trim();
            var address = (dto.Address ?? "").Trim();
            var description = (dto.Description ?? "").Trim();

            if (phone.Length < 6) throw new Exception("رقم الهاتف قصير — اكتب رقماً يمكن الاتصال به");
            if (address.Length < 5) throw new Exception("اكتب عنوان الموقع كاملاً (الحيّ/الشارع/العلامة)");
            if (description.Length < 5) throw new Exception("اكتب وصفاً للموقع أو للعمل المطلوب");

            var duplicate = await _context.InstallationRequests.AsNoTracking()
                .AnyAsync(r => r.ClientId == clientId && OpenStatuses.Contains(r.Status) && r.Address == address);
            if (duplicate) throw new Exception("لهذا العميل طلب تركيب مفتوح بالعنوان نفسه — حرّكه من لوحة المهام بدل تكراره");

            var scheduled = LocalOf(dto.ScheduledDate);
            if (scheduled.HasValue && scheduled.Value < DateTime.Now.AddDays(-31))
                throw new Exception("الموعد قديم بأكثر من شهر — إن كان التركيب تمّ فحرّك بطاقته إلى «أُنجز»");

            int? assigned = dto.AssignedTo;
            if (assigned.HasValue && !await _context.Users.AsNoTracking().AnyAsync(u => u.Id == assigned.Value))
                throw new Exception("الفني المحدّد غير موجود في المستخدمين");

            // إسنادٌ بلا موعد لا يُسمّى مجدولاً: الموعد هو ما يسأل عنه العميل.
            var when = scheduled;
            if (assigned.HasValue && when == null) when = DateTime.Now.Date.AddHours(10);
            var isScheduled = assigned.HasValue || scheduled.HasValue;

            var request = new InstallationRequest
            {
                RequestNumber = await GenerateNumber(),
                ClientId = clientId,
                Status = isScheduled ? "Scheduled" : "New",
                ContactName = Cut((dto.ContactName ?? client.FullName ?? client.Username)?.Trim(), 120),
                Phone = Cut(phone, 40),
                Address = Cut(address, 300),
                PreferredDate = LocalOf(dto.PreferredDate)?.Date,
                ScheduledDate = isScheduled ? when : null,
                Description = Cut(description, 1500),
                AssignedTo = assigned,
                CreatedAt = DateTime.Now,
            };

            _context.InstallationRequests.Add(request);
            await _context.SaveChangesAsync();

            await _audit.Log("CreateInstallation", "InstallationRequest", request.Id,
                $"{request.RequestNumber} للعميل {client.Username} — {request.Address}"
                + (actorId.HasValue ? $" (بواسطة {actorId})" : ""));

            return await GetForStaff(request.Id);
        }

        public async Task<List<InstallationSummaryDto>> ListForClient(int clientId)
        {
            return await _context.InstallationRequests.AsNoTracking()
                .Where(r => r.ClientId == clientId)
                .OrderByDescending(r => r.CreatedAt)
                .Take(50)
                .Select(r => new InstallationSummaryDto
                {
                    Id = r.Id,
                    RequestNumber = r.RequestNumber,
                    Status = r.Status,
                    ContactName = r.ContactName,
                    Phone = r.Phone,
                    Address = r.Address,
                    CreatedAt = r.CreatedAt,
                    ScheduledDate = r.ScheduledDate,
                    PreferredDate = r.PreferredDate,
                    AssignedName = r.AssignedUser != null ? r.AssignedUser.FullName : null,
                })
                .ToListAsync();
        }

        public async Task<InstallationDetailDto> GetForClient(int id, int clientId)
        {
            var owns = await _context.InstallationRequests.AsNoTracking()
                .AnyAsync(r => r.Id == id && r.ClientId == clientId);
            return owns ? await GetForStaff(id) : null;
        }

        public async Task<InstallationDetailDto> CancelByClient(int id, int clientId)
        {
            var r = await _context.InstallationRequests
                .FirstOrDefaultAsync(x => x.Id == id && x.ClientId == clientId);
            if (r == null) return null;

            if (r.Status == "Done") throw new Exception("التركيب تمّ — لا يمكن إلغاء الطلب");
            if (r.Status == "Cancelled") return await GetForStaff(id);

            r.Status = "Cancelled";
            r.ClosedAt = DateTime.Now;
            r.StaffNotes = "ألغاه العميل من بوابته";
            await _context.SaveChangesAsync();

            await _audit.Log("CancelInstallation", "InstallationRequest", r.Id, r.RequestNumber);
            return await GetForStaff(id);
        }

        public async Task<object> ListForStaff(string status, string search, int page, int pageSize)
        {
            // موقع العميل وعنوانه عنوانُ مركزه: القائمة والعدّادات معاً على نطاقه.
            var scope = await _branches.CurrentAsync();
            var q = _branches.FilterByClient(_context.InstallationRequests.AsNoTracking(), scope, r => r.ClientId);

            if (!string.IsNullOrWhiteSpace(status) && Statuses.Contains(status))
                q = q.Where(r => r.Status == status);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(r => r.RequestNumber.Contains(s) || r.Phone.Contains(s)
                    || r.Address.Contains(s) || r.ContactName.Contains(s)
                    || (r.Client != null && (r.Client.FullName.Contains(s) || r.Client.Username.Contains(s))));
            }

            var total = await q.CountAsync();
            var rows = await q
                .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
                .Skip(Paging.Offset(page, pageSize)).Take(pageSize)
                .Select(r => new InstallationSummaryDto
                {
                    Id = r.Id,
                    RequestNumber = r.RequestNumber,
                    Status = r.Status,
                    ContactName = r.ContactName,
                    Phone = r.Phone,
                    Address = r.Address,
                    CreatedAt = r.CreatedAt,
                    ScheduledDate = r.ScheduledDate,
                    PreferredDate = r.PreferredDate,
                    AssignedName = r.AssignedUser != null ? r.AssignedUser.FullName : null,
                })
                .ToListAsync();

            var counts = await _branches
                .FilterByClient(_context.InstallationRequests.AsNoTracking(), scope, r => r.ClientId)
                .GroupBy(r => r.Status)
                .Select(g => new { status = g.Key, count = g.Count() }).ToListAsync();

            return new { data = rows, total, page, pageSize, counts };
        }

        public async Task<InstallationDetailDto> GetForStaff(int id)
        {
            var r = await _context.InstallationRequests.AsNoTracking()
                .Include(x => x.Client)
                .Include(x => x.AssignedUser)
                .FirstOrDefaultAsync(x => x.Id == id);
            if (r == null) return null;

            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), r.ClientId, "طلب التركيب");

            return new InstallationDetailDto
            {
                Id = r.Id,
                RequestNumber = r.RequestNumber,
                Status = r.Status,
                ContactName = r.ContactName,
                Phone = r.Phone,
                Address = r.Address,
                PreferredDate = r.PreferredDate,
                ScheduledDate = r.ScheduledDate,
                CreatedAt = r.CreatedAt,
                ClosedAt = r.ClosedAt,
                ClientId = r.ClientId,
                ClientName = r.Client?.FullName ?? r.Client?.Username,
                Description = r.Description,
                StaffNotes = r.StaffNotes,
                AssignedTo = r.AssignedTo,
                AssignedName = r.AssignedUser?.FullName,
            };
        }

        public async Task<InstallationDetailDto> Update(int id, UpdateInstallationDto dto, int? userId)
        {
            var r = await _context.InstallationRequests.FirstOrDefaultAsync(x => x.Id == id);
            if (r == null) return null;
            if (dto == null) throw new Exception("بيانات غير صالحة");

            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), r.ClientId, "طلب التركيب");

            var next = (dto.Status ?? "").Trim();
            if (!Statuses.Contains(next)) throw new Exception("حالة غير معروفة");

            if (next == "Scheduled")
            {
                var when = LocalOf(dto.ScheduledDate) ?? r.ScheduledDate;
                if (when == null) throw new Exception("حدّد تاريخ الموعد قبل الجدولة");
                r.ScheduledDate = when.Value.Date + when.Value.TimeOfDay;
            }
            else if (next == "New")
            {
                r.ScheduledDate = null;
            }

            if (dto.AssignedTo.HasValue)
            {
                var exists = await _context.Users.AsNoTracking().AnyAsync(u => u.Id == dto.AssignedTo.Value);
                if (!exists) throw new Exception("الفني المحدّد غير موجود في المستخدمين");
                r.AssignedTo = dto.AssignedTo;
            }
            else if (dto.Unassign)
            {
                r.AssignedTo = null;
                if (r.Status == "Scheduled") r.ScheduledDate = null;
            }

            if (dto.StaffNotes != null) r.StaffNotes = Cut(dto.StaffNotes.Trim(), 1000);

            r.Status = next;
            if (next == "Done" || next == "Cancelled") r.ClosedAt = DateTime.Now;
            if (next == "Scheduled" || next == "New") r.ClosedAt = null;

            await _context.SaveChangesAsync();
            await _audit.Log("InstallationStatus", "InstallationRequest", r.Id,
                $"{r.RequestNumber} → {next}" + (r.ScheduledDate.HasValue ? $" في {r.ScheduledDate:yyyy-MM-dd}" : ""));
            return await GetForStaff(id);
        }

        /// <summary>
        /// المواعيد تُحفظ كلها بتوقيت السيرفر المحلي وتُقارن بـ DateTime.Now. عميل API يرسل
        /// «…Z» بالتوقيت العالمي كان يُخزَّن رقماً مجرّداً، فيقع الموعد خارج يومه بمقدار فرق التوقيت.
        /// </summary>
        private static DateTime? LocalOf(DateTime? d) =>
            d != null && d.Value.Kind == DateTimeKind.Utc ? d.Value.ToLocalTime() : d;

        private static string Cut(string s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            return s.Length <= max ? s : s.Substring(0, max);
        }

        private async Task<string> GenerateNumber()
        {
            var prefix = $"IN-{DateTime.Now.Year}-";
            var last = await _context.InstallationRequests
                .Where(r => r.RequestNumber.StartsWith(prefix))
                .OrderByDescending(r => r.RequestNumber)
                .Select(r => r.RequestNumber).FirstOrDefaultAsync();

            int seq = 1;
            if (last != null && int.TryParse(last.Substring(prefix.Length), out var n)) seq = n + 1;
            return $"{prefix}{seq:D5}";
        }
    }
}
