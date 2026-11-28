using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// قراءة سجل التدقيق. النقطة كلها هنا للرقابة الداخلية: من فصَلَ مشتركاً، من رأى
    /// كلمة مرور، من نفّذ أمراً SSH، ومن جرّب دخولاً فاشلاً.
    /// السجل للقراءة فقط ولا يحذفه شيء من هنا — الحذف يبقى قراراً يدوياً صاحبه الأدمن.
    /// </summary>
    [ApiController]
    [Route("api/audit")]
    [Authorize(Policy = "Staff")]
    [HasPermission("audit.view")]
    public class AuditController : ControllerBase
    {
        private const int MaxPageSize = 200;

        private readonly AppDbContext _context;
        private readonly AuthSecurityService _guard;
        private readonly BranchScopeService _branches;

        /// <summary>
        /// أحداث تُنسَب إلى الدخول رغم أنها تُكتب على كيان العميل (كلمة مرور ورابط تفعيل):
        /// Entity وحده لا يكفي لأن صاحب الحدث حينها «Client»، واللوحة تُعنى بالفعل لا بالكيان.
        /// </summary>
        private static readonly string[] AuthActions =
        {
            "Login", "LoginFailed", "LoginBlocked", "LoginLocked", "LoginThrottled",
            "AccountLocked", "AccountUnlocked",
            "ClientLogin", "ClientLoginFailed", "ClientLoginBlocked", "ClientLoginLocked",
            "ClientAccountLocked", "ClientPasswordChange",
            "RegisterBlocked", "UserRegistered",
            "ResetPassword", "ViewPassword",
            "ActivationLinkCreate", "ActivationLinkUse", "ActivationLinkRevoke",
        };

        public AuditController(AppDbContext context, AuthSecurityService guard, BranchScopeService branches)
        {
            _context = context;
            _guard = guard;
            _branches = branches;
        }

        [HttpGet]
        public async Task<IActionResult> Get(
            DateTime? from, DateTime? to, string username, string action, string entity,
            string outcome, string q, int page = 1, int pageSize = 50)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > MaxPageSize) pageSize = 50;

            var query = await ScopedAsync();

            // الحدود تُردّ أولاً لساعة الخادم: حدّ قادم بصيغة Z يُقارن مباشرة بتواريخ
            // مكتوبة Now، فيسقط من السجل ما كُتب بعد تلك اللحظة محلياً.
            if (from.HasValue) query = query.Where(a => a.Date >= BusinessDates.From(from, from.Value));
            if (to.HasValue)
            {
                // «إلى» تعني نهاية ذلك اليوم لا منتصفه
                var end = BusinessDates.Until(to, to.Value);
                query = query.Where(a => a.Date <= end);
            }
            if (!string.IsNullOrWhiteSpace(username))
                query = query.Where(a => a.Username != null && a.Username.Contains(username.Trim()));
            if (!string.IsNullOrWhiteSpace(action))
                query = query.Where(a => a.Action != null && a.Action == action.Trim());
            if (!string.IsNullOrWhiteSpace(entity))
                query = query.Where(a => a.Entity != null && a.Entity == entity.Trim());
            if (!string.IsNullOrWhiteSpace(outcome))
                query = query.Where(a => a.Outcome != null && a.Outcome == outcome.Trim());
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(a =>
                    (a.Details != null && a.Details.Contains(term)) ||
                    (a.Endpoint != null && a.Endpoint.Contains(term)) ||
                    (a.IPAddress != null && a.IPAddress.Contains(term)) ||
                    (a.Username != null && a.Username.Contains(term)));
            }

            var total = await query.CountAsync();
            var rows = await query
                .OrderByDescending(a => a.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(a => new
                {
                    a.Id,
                    a.Date,
                    a.Action,
                    a.Entity,
                    a.EntityId,
                    a.Username,
                    a.UserId,
                    a.Role,
                    a.IPAddress,
                    a.Endpoint,
                    a.Method,
                    a.Outcome,
                    a.Details
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                items = rows,
                total,
                page,
                pageSize,
                actions = await DistinctValuesAsync(a => a.Action),
                entities = await DistinctValuesAsync(a => a.Entity)
            }));
        }

        /// <summary>ملخّص أمني لآخر 24 ساعة: كم محاولة فاشلة، ومن أين، وعلى أي أسماء.</summary>
        [HttpGet("security")]
        public async Task<IActionResult> Security(int hours = 24)
        {
            if (hours < 1 || hours > 24 * 30) hours = 24;
            var since = DateTime.Now.AddHours(-hours);

            var recent = (await ScopedAsync()).Where(a => a.Date >= since);

            var byOutcome = await recent
                .GroupBy(a => a.Outcome)
                .Select(g => new { outcome = g.Key, count = g.Count() })
                .ToListAsync();

            var failedUsers = await recent
                .Where(a => a.Outcome == "Failed" || a.Outcome == "Denied")
                .GroupBy(a => a.Username)
                .Select(g => new { target = g.Key, attempts = g.Count() })
                .OrderByDescending(x => x.attempts)
                .Take(15)
                .ToListAsync();

            var failedIps = await recent
                .Where(a => a.Outcome == "Failed" || a.Outcome == "Denied")
                .GroupBy(a => a.IPAddress)
                .Select(g => new { ip = g.Key, attempts = g.Count() })
                .OrderByDescending(x => x.attempts)
                .Take(15)
                .ToListAsync();

            var lastFailures = await recent
                .Where(a => a.Outcome == "Failed" || a.Outcome == "Denied")
                .OrderByDescending(a => a.Id)
                .Take(25)
                .Select(a => new { a.Date, a.Action, a.Username, a.IPAddress, a.Endpoint, a.Details })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                windowHours = hours,
                byOutcome,
                topTargets = failedUsers,
                topIps = failedIps,
                recentEvents = lastFailures
            }));
        }

        /// <summary>
        /// سجلّ الدخول والتفعيل (بند 14): أحداث الأمان وحدها ضمن نافذةٍ زمنية، مع
        /// القفل الحيّ ومن يستهدف بالتخمين. الفلترة بالتاريخ أولاً لأن الجدول يكبر
        /// مع كل رفض، ولأن «آخر 7 أيام» هو السؤال الوحيد الذي يُسأل فعلاً.
        /// </summary>
        [HttpGet("auth")]
        public async Task<IActionResult> AuthLog(
            int days = 7, string kind = null, string account = null, string q = null,
            int page = 1, int pageSize = 50)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > MaxPageSize) pageSize = 50;
            if (days < 1 || days > 90) days = 7;

            var since = DateTime.Now.AddDays(-days);

            IQueryable<AuditLog> IsAuth(IQueryable<AuditLog> source) =>
                source.Where(a => a.Entity == "Auth" || AuthActions.Contains(a.Action));

            var query = IsAuth((await ScopedAsync()).Where(a => a.Date >= since));

            if (!string.IsNullOrWhiteSpace(kind))
                query = query.Where(a => a.Action == kind.Trim());
            if (!string.IsNullOrWhiteSpace(account))
            {
                var name = account.Trim();
                query = query.Where(a => a.Username != null && a.Username.Contains(name));
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(a =>
                    (a.Details != null && a.Details.Contains(term)) ||
                    (a.IPAddress != null && a.IPAddress.Contains(term)));
            }

            var total = await query.CountAsync();
            var rows = await query
                .OrderByDescending(a => a.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(a => new
                {
                    a.Id, a.Date, a.Action, a.Username, a.Entity, a.EntityId,
                    a.Outcome, a.Role, a.IPAddress, a.Endpoint, a.Details
                })
                .ToListAsync();

            // الملخّص على النافذة كلها لا على الصفحة: الأرقام فوق اللوحة حالةٌ تُقرأ،
            // والصفحة شواهد منها.
            var grouped = await IsAuth((await ScopedAsync()).Where(a => a.Date >= since))
                .GroupBy(a => a.Action)
                .Select(g => new { action = g.Key, count = g.Count() })
                .ToListAsync();
            var byOutcome = await IsAuth((await ScopedAsync()).Where(a => a.Date >= since))
                .GroupBy(a => a.Outcome)
                .Select(g => new { outcome = g.Key, count = g.Count() })
                .ToListAsync();

            var counts = grouped.ToDictionary(g => g.action ?? "-", g => g.count);
            int Sum(params string[] actions) => actions.Sum(a => counts.GetValueOrDefault(a, 0));

            var now = DateTime.Now;
            var lockedRows = await _context.AuthLockouts.AsNoTracking()
                .Where(l => l.LockedUntil != null && l.LockedUntil > now)
                .OrderByDescending(l => l.LockedUntil)
                .Take(50)
                .ToListAsync();

            var atRisk = await _context.AuthLockouts.AsNoTracking()
                .Where(l => (l.LockedUntil == null || l.LockedUntil <= now) && l.FailedAttempts >= 3)
                .OrderByDescending(l => l.FailedAttempts)
                .Take(10)
                .Select(l => new { l.AccountType, l.Username, l.FailedAttempts, l.LastIp, l.LastFailureAt })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                windowDays = days,
                items = rows,
                total,
                page,
                pageSize,
                kinds = grouped.Select(g => g.action).Where(k => !string.IsNullOrWhiteSpace(k)).OrderBy(k => k).ToList(),
                byAction = grouped
                    .Where(g => !string.IsNullOrWhiteSpace(g.action))
                    .OrderByDescending(g => g.count)
                    .Select(g => new { action = g.action, count = g.count })
                    .ToList(),
                summary = new
                {
                    logins = Sum("Login", "ClientLogin"),
                    failures = Sum("LoginFailed", "ClientLoginFailed"),
                    blocked = Sum("LoginBlocked", "ClientLoginBlocked", "RegisterBlocked"),
                    locked = Sum("LoginLocked", "ClientLoginLocked"),
                    locksRaised = Sum("AccountLocked", "ClientAccountLocked"),
                    throttled = Sum("LoginThrottled"),
                    passwordChanges = Sum("ClientPasswordChange", "ResetPassword"),
                    linksCreated = Sum("ActivationLinkCreate"),
                    linksUsed = Sum("ActivationLinkUse"),
                    linksRevoked = Sum("ActivationLinkRevoke")
                },
                byOutcome,
                locks = lockedRows.Select(l => new
                {
                    l.AccountType,
                    l.Username,
                    attempts = l.FailedAttempts,
                    l.LockedUntil,
                    l.LastIp,
                    minutesLeft = (int)Math.Ceiling((l.LockedUntil.Value - now).TotalMinutes)
                }).ToList(),
                atRisk
            }));
        }

        /// <summary>
        /// فكّ قفلٍ يدوي: القفل يزول وحده بعد ربع ساعة، لكن من أغلق بابَه خطأً وهو
        /// في صالة انتظار لا يملك ربع ساعة — والباب خلف هذا الزرّ، لا خلف تعديلٍ في القاعدة.
        /// </summary>
        [HttpPost("auth/unlock")]
        [HasPermission("users.manage", "clients.password.reset")]
        public async Task<IActionResult> Unlock(string accountType = "client", string username = null)
        {
            if (string.IsNullOrWhiteSpace(username))
                return BadRequest(ApiResponse<string>.Fail("اسم الحساب مطلوب"));

            var type = string.Equals(accountType, "user", StringComparison.OrdinalIgnoreCase) ? "user" : "client";
            var removed = await _guard.UnlockAsync(type, username);
            if (removed == 0)
                return BadRequest(ApiResponse<string>.Fail("لا قفل مسجّل لهذا الحساب"));

            return Ok(ApiResponse<string>.Ok("",
                type == "user"
                    ? $"فُكّ قفل حساب الموظف {username.Trim()}"
                    : $"فُكّ قفل حساب العميل {username.Trim()}"));
        }

        /// <summary>عدد الصفوف في الجدول وأحدث/أقدم تاريخ — لليطمأن أن السجل يكتب فعلاً.</summary>
        [HttpGet("stats")]
        public async Task<IActionResult> Stats()
        {
            var view = await ScopedAsync();
            var count = await view.CountAsync();
            var oldest = count == 0 ? (DateTime?)null : await view.MinAsync(a => a.Date);
            var newest = count == 0 ? (DateTime?)null : await view.MaxAsync(a => a.Date);
            return Ok(ApiResponse<object>.Ok(new { count, oldest, newest }));
        }

        /// <summary>
        /// السجلُ دفترُ الشركةِ كلِّها، فصلاحيةُ «عرض سجل التدقيق» وحدها كانت تفتحُ لكلِّ
        /// موظفٍ مُقيَّدٍ بمركزٍ أحداثَ جاره: من فصلَ ومن دفعَ ومن رأى كلمةَ مرور. القاعدةُ
        /// إذن أن يرى المرءُ ما يتنفَّسُ مركزُه — أحداثُ موظّفيه وأحداثُ عملائه — ولا شيءَ غيرَها.
        /// الأدمنُ وصاحبُ «كل المراكز» كما هما: لا مرشِّحَ عليهما.
        /// </summary>
        private async Task<IQueryable<AuditLog>> ScopedAsync()
        {
            var query = _context.AuditLogs.AsNoTracking();
            var scope = await _branches.CurrentAsync();
            if (scope.Unrestricted) return query;
            if (scope.Empty) return query.Where(a => false);

            var branches = scope.BranchIds;
            var staffIds = _context.Users
                .Where(u => u.BranchId != null && branches.Contains(u.BranchId.Value))
                .Select(u => u.Id);
            var clientNames = _context.Clients
                .Where(c => c.BranchId != null && branches.Contains(c.BranchId.Value))
                .Select(c => c.Username);
            var me = scope.UserId;

            return query.Where(a => (a.UserId != null && (staffIds.Contains(a.UserId.Value) || a.UserId == me))
                                 || (a.Username != null && clientNames.Contains(a.Username)));
        }

        /// <summary>
        /// قيم الأعمدة لقوائم الفلترة، من آخر 5000 حدث فقط. الاستعلام يُترك للـ SQL:
        /// تحميل الصفوف كاملة كان يعني 5000 صف (مع Details نصّي طويل) عند كل فتح للصفحة.
        /// </summary>
        private async Task<List<string>> DistinctValuesAsync(Expression<Func<AuditLog, string>> selector)
        {
            var tail = (await ScopedAsync()).OrderByDescending(a => a.Id).Take(5000);
            var values = await tail.Select(selector).Distinct().OrderBy(v => v).Take(80).ToListAsync();
            return values.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
        }
    }
}
