#nullable disable
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;


namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/clients")]
    [Authorize(Policy = "Staff")]
    public class ClientsController : ControllerBase
    {
        private readonly UserService _userService;
        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly RadiusService _radius;
        private readonly SubscriptionService _subscriptionService;
        private readonly PasswordService _password;
        private readonly MikroTikService _mikroTik;
        private readonly CashBoxService _cashBoxes;
        private readonly AuthSecurityService _auth;
        private readonly BranchScopeService _branches;
        private readonly MessagingService _messaging;
        // التراجعُ عن تجديدٍ بالخطأِ لا يُمحو شيئاً بخمّنٍ: كلُّ رجوعٍ يمشي على لقطةِ
        // ذلكِ التجديدِ — فاتورتُهُ ودفعَتُهُ وحركَتُهُ وتاريخُهُ السابقُ.
        private readonly SubscriptionRenewalService _renewals;
        private readonly ILogger<ClientsController> _logger;

        public ClientsController(
            UserService userService,
            AppDbContext context,
            AuditService audit,
            RadiusService radius,
            SubscriptionService subscriptionService,
            PasswordService password,
            MikroTikService mikroTik,
            CashBoxService cashBoxes,
            AuthSecurityService auth,
            BranchScopeService branches,
            MessagingService messaging,
            SubscriptionRenewalService renewals,
            ILogger<ClientsController> logger)
        {
            _userService = userService;
            _context = context;
            _audit = audit;
            _radius = radius;
            _subscriptionService = subscriptionService;
            _password = password;
            _mikroTik = mikroTik;
            _cashBoxes = cashBoxes;
            _auth = auth;
            _branches = branches;
            _messaging = messaging;
            _renewals = renewals;
            _logger = logger;
        }

        /// <summary>
        /// تحميل عميل مع حارس المركز. البديل كان شرطاً يضاف تحت كل نقطة: اثنا عشر
        /// موضعاً تُنسى واحدة فيها فيصير التسرّب صامتاً (قائمة فارغة لا خطأ).
        /// </summary>
        private async Task<(Client client, IActionResult denial)> ScopedClientAsync(int id)
        {
            var client = await _context.Clients.FindAsync(id);
            if (client == null)
                return (null, NotFound(ApiResponse<string>.Fail("العميل غير موجود")));

            var scope = await _branches.ResolveAsync(User);
            if (!scope.Sees(client.BranchId))
                return (null, new ObjectResult(new
                {
                    success = false,
                    message = "هذا العميل ليس ضمن مراكزك المصرّح بها"
                }) { StatusCode = 403 });

            return (client, null);
        }

        // 📋 الحصول على جميع العملاء
        [HttpGet]
        [HasPermission("clients.view")]
        public async Task<IActionResult> GetAll([FromQuery] ClientQuery query)
        {
            if (query.Page <= 0) query.Page = 1;
            if (query.PageSize <= 0) query.PageSize = 10;
            // بلا سقف كان ?pageSize=100000 يجلب جدول العملاء كله في طلب واحد.
            if (query.PageSize > 200) query.PageSize = 200;

            var scope = await _branches.ResolveAsync(User);
            var clientsQuery = _branches.Filter(_context.Clients.AsNoTracking(), scope, c => c.BranchId);

            if (!string.IsNullOrEmpty(query.Search))
            {
                var search = query.Search.Trim();
                clientsQuery = clientsQuery.Where(c =>
                    c.Username.Contains(search) ||
                    c.FullName.Contains(search) ||
                    c.Phone.Contains(search) ||
                    (c.NationalId != null && c.NationalId.Contains(search)));
            }

            if (!string.IsNullOrEmpty(query.Status))
                clientsQuery = clientsQuery.Where(c => c.Status == query.Status);
            else if (!query.IncludeMerged)
                // المدموج شاهدٌ لا مشترك: بقاؤه في القائمة يجعل العدّاد يقرأ
                // «12 عميلاً» لعشرة أسماء، ويغري الموظف ببيع باقة لاسم ميت.
                // الحصر يسقط فور الطلب بحالة Merged صراحةً.
                clientsQuery = clientsQuery.Where(c => c.Status == null || c.Status != "Merged");

            var verification = (query.Verification ?? "").Trim();
            if (verification.Length > 0)
            {
                var wanted = verification.ToLowerInvariant() switch
                {
                    "verified" => "Verified",
                    "rejected" => "Rejected",
                    "unverified" => "Unverified",
                    _ => null,
                };
                if (wanted == null)
                    return BadRequest(ApiResponse<string>.Fail(
                        "فلتر التوثيق أحد ثلاثة: Verified أو Rejected أو Unverified"));
                clientsQuery = clientsQuery.Where(c => c.VerificationStatus == wanted);
            }

            // مطابقة كاملة بعد Trim: السؤال هنا «هل هذا الرقم مسجّل لغيره؟»
            // والبحث الحرّ.Contains وحده يُغرق الجواب بأرقامٍ تشبهه.
            var nationalId = (query.NationalId ?? "").Trim();
            if (nationalId.Length > 0)
                clientsQuery = clientsQuery.Where(c => c.NationalId != null && c.NationalId.Trim() == nationalId);

            if (query.BranchId.HasValue && query.BranchId.Value > 0)
            {
                // فرعٌ خارج النطاق يُرفض لا يُرد فارغاً: الواجهة التي تُظهر «لا عملاء»
                // لموظّف طلب مركزاً ليس له تُرسله ليُدخل العميل من جديد.
                var denied = _branches.Deny(scope, query.BranchId, "هذا الفرع");
                if (denied != null) return denied;
                clientsQuery = clientsQuery.Where(c => c.BranchId == query.BranchId.Value);
            }
            else if (query.BranchId == 0)
            {
                // صفرٌ = «بلا مركز»: بطاقةٌ لم يُسند أصحابُها لمالك، واللافتةُ أن تُعرض
                // لا أن تُترجم إلى جدولٍ فارغ. للمُقيَّدٍ رفضٌ صريح، فهي ليست في دفتره.
                var denied = _branches.Deny(scope, 0, "العملاء بلا مركز");
                if (denied != null) return denied;
                clientsQuery = clientsQuery.Where(c => c.BranchId == null);
            }

            // TRIM() يُترجم إلى MySQL، فالحارس على نصٍّ كُتب « دمشق » يفلتر في القاعدة
            // قبل الترقيم بدل أن يقصّ صفحة من ألف صف.
            if (!string.IsNullOrWhiteSpace(query.City))
            {
                var wantCity = query.City.Trim();
                clientsQuery = clientsQuery.Where(c => c.City != null && c.City.Trim() == wantCity);
            }

            // ===== فلترةُ الاشتراكِ والباقةِ: في القاعدةِ قبلَ الترقيمِ =====
            // العدّادُ الذي يفلترُ بعدَ سحبِ الصفحةِ يقولُ «3 من 500» لعشرةِ أسماءَ،
            // والموظفُ الذي يظنُّ أنَّ نصفَ مركزِهِ منتهيٌ لأنَّ صفحتَهُ الأولى كذلكَ
            // يرفعُ تقريراً لا يصدّقُهُ أحدٌ.
            var subscriptionState = (query.Subscription ?? "").Trim().ToLowerInvariant();
            if (subscriptionState.Length > 0)
            {
                var now = DateTime.Now;
                switch (subscriptionState)
                {
                    case "active":
                        clientsQuery = clientsQuery.Where(c => c.Subscriptions.Any(s => s.IsActive && s.EndDate >= now));
                        break;
                    case "expired":
                        // منتهٍ عندنا مَن لَهُ بطاقةٌ ولا بطاقةَ ساريةَ لهُ: الموقوفُ يدويّاً
                        // وانتهاءُ التاريخِ سواءٌ على الشاشةِ، والفصلُ بينهما كذبٌ على الموظفِ.
                        clientsQuery = clientsQuery.Where(c => c.Subscriptions.Any()
                            && !c.Subscriptions.Any(s => s.IsActive && s.EndDate >= now));
                        break;
                    case "none":
                        clientsQuery = clientsQuery.Where(c => !c.Subscriptions.Any());
                        break;
                    default:
                        return BadRequest(ApiResponse<string>.Fail(
                            "فلتر الاشتراك أحد ثلاثة: Active أو Expired أو None"));
                }
            }

            if (query.PlanId.HasValue && query.PlanId.Value > 0)
            {
                var wantedPlan = query.PlanId.Value;
                // باقةٌ لا في الدفترِ سؤالٌ لا يُجابُ بجدولٍ فارغٍ: «لا عملاءَ على الباقةِ 97»
                // تقنعُ الموظفَ أنَّ باقتَهُ خلتْ من الناسِ، وهي لم تكنْ باقةً قطَّ.
                var planExists = await _context.Plans.AsNoTracking().AnyAsync(p => p.Id == wantedPlan);
                if (!planExists)
                    return BadRequest(ApiResponse<string>.Fail($"الباقة {wantedPlan} غير موجودة في الدفتر"));

                // الاشتراكُ الحاكمُ هو ما في العمودِ الذي يراهُ الموظفُ: النشطةُ أبعدُ
                // تاريخاً، فلا تُعدُّ بطاقةٌ قديمةٌ صاحبَها ضمنَ أهلِ باقةٍ غادرَها.
                clientsQuery = clientsQuery.Where(c =>
                    c.Subscriptions.OrderByDescending(s => s.IsActive)
                        .ThenByDescending(s => s.EndDate)
                        .Select(s => s.PlanId)
                        .FirstOrDefault() == wantedPlan);
            }

            // ===== مدى تاريخ التفعيل والانتهاء =====
            // التاريخُ الحاكمُ هو تاريخُ العمودِ الذي يراهُ الموظفُ (الاشتراكُ النشطُ
            // ثمَّ الأبعدُ تاريخاً)، لا أيُّ بطاقةٍ قديمةٍ: البحثُ عن «فُعِّلوا في
            // تشرين» لا يُعيدُ مَن فعّلَ عامَ 2019 وبطاقتُهُ الحاليةُ من 2021.
            // القيمةُ تُقصُّ يوماً كاملاً: شاشةُ التاريخِ ترسلُ منتصفَ الليلِ، وقصرُ
            // النهايةِ عليها يُسقطُ كلَّ مَن وقعَ حدثُهُ في ذلكَ اليومِ بعدَ الصفرِ.
            if (query.ActivatedFrom.HasValue)
            {
                var from = query.ActivatedFrom.Value.Date;
                clientsQuery = clientsQuery.Where(c => c.Subscriptions.Any() &&
                    c.Subscriptions.OrderByDescending(s => s.IsActive)
                        .ThenByDescending(s => s.EndDate)
                        .Select(s => s.StartDate).FirstOrDefault() >= from);
            }
            if (query.ActivatedTo.HasValue)
            {
                var to = query.ActivatedTo.Value.Date.AddDays(1).AddTicks(-1);
                clientsQuery = clientsQuery.Where(c => c.Subscriptions.Any() &&
                    c.Subscriptions.OrderByDescending(s => s.IsActive)
                        .ThenByDescending(s => s.EndDate)
                        .Select(s => s.StartDate).FirstOrDefault() <= to);
            }
            if (query.ExpiresFrom.HasValue)
            {
                var from = query.ExpiresFrom.Value.Date;
                clientsQuery = clientsQuery.Where(c => c.Subscriptions.Any() &&
                    c.Subscriptions.OrderByDescending(s => s.IsActive)
                        .ThenByDescending(s => s.EndDate)
                        .Select(s => s.EndDate).FirstOrDefault() >= from);
            }
            if (query.ExpiresTo.HasValue)
            {
                var to = query.ExpiresTo.Value.Date.AddDays(1).AddTicks(-1);
                clientsQuery = clientsQuery.Where(c => c.Subscriptions.Any() &&
                    c.Subscriptions.OrderByDescending(s => s.IsActive)
                        .ThenByDescending(s => s.EndDate)
                        .Select(s => s.EndDate).FirstOrDefault() <= to);
            }

            // القراءتانِ الحيّتانِ تُسحبانِ هنا لا بعدَ الصفحةِ: فلترُ الاتصالِ يحتاجُ
            // الجلساتِ كلَّها، والجدولُ نفسُهُ كانَ يدفعُ ثمنَهُما في كلِّ طلبٍ من قبلُ.
            var radiusRead = await _radius.GetOnlineUsersWithReadFlagAsync();
            var onlineUsers = radiusRead.Sessions;
            var mikroTikSnapshot = await _mikroTik.GetCachedActiveUsersSnapshotAsync();

            var connectionState = (query.Connection ?? "").Trim().ToLowerInvariant();
            List<int> connectionPageIds = null;
            int? connectionTotal = null;
            if (connectionState.Length > 0)
            {
                if (connectionState != "online" && connectionState != "offline" && connectionState != "unread")
                    return BadRequest(ApiResponse<string>.Fail(
                        "فلتر الاتصال أحد ثلاثة: Online أو Offline أو Unread"));

                // الاتصالُ لا عمودَ في الجدولِ يُفلترُ به، فالحصرُ يكونُ على أسماءِ
                // الدفترِ كلِّهِ لا على صفحتِهِ: ثلاثةُ أعمدةٍ خفيفةٍ بألفَي صفٍّ أهونُ
                // من عدٍّ كاذبٍ وصفحةٍ تنقصُها الأسماءُ المتصلةُ.
                var lightRows = await clientsQuery
                    .OrderByDescending(c => c.CreatedAt)
                    .ThenByDescending(c => c.Id)
                    .Select(c => new { c.Id, c.Username, c.MikroTikServerId })
                    .ToListAsync();

                var matched = lightRows
                    .Where(r => ConnectionVerdict(r.Username, r.MikroTikServerId, onlineUsers,
                        mikroTikSnapshot, radiusRead.WasRead).State == connectionState)
                    .Select(r => r.Id)
                    .ToList();

                connectionTotal = matched.Count;
                connectionPageIds = matched
                    .Skip(Paging.Offset(query.Page, query.PageSize))
                    .Take(query.PageSize)
                    .ToList();
                clientsQuery = clientsQuery.Where(c => connectionPageIds.Contains(c.Id));
            }

            var total = connectionTotal ?? await clientsQuery.CountAsync();

            // إسقاط الأعمدة داخل الاستعلام، لا بعد ToListAsync: أعمدة الصور أربع
            // LONGTEXT تحمل base64 (نصف إلى ثلاث ميغابايت للصورة) كانت تُسحب مع كل
            // صف رغم أن الجدول لا يعرض منها شيئاً.
            var projected = clientsQuery
                .OrderByDescending(c => c.CreatedAt)
                .ThenByDescending(c => c.Id)
                .Select(c => new
                {
                    c.Id,
                    c.Username,
                    c.FullName,
                    c.Phone,
                    c.Email,
                    c.MacAddress,
                    c.IpAddress,
                    c.Status,
                    c.CreatedAt,
                    c.NationalId,
                    c.Address,
                    c.City,
                    c.Area,
                    c.FatherName,
                    c.MotherName,
                    c.Notes,
                    c.PaymentStatus,
                    c.SecondaryPhone,
                    c.MikroTikServerId,
                    c.BranchId,
                    branchName = c.Branch != null ? c.Branch.Name : null,
                    c.VerificationStatus,
                    c.VerifiedAt,
                    c.VerifiedById,
                    c.VerificationNote,
                    c.MergedIntoId
                });

            // حصرُ المعرّفاتِ ترقيمٌ بنفسِهِ: Skip فوقَهُ يُسقطُ نصفَ أسماءِ الصفحةِ
            // الثانيةِ لأنَّ القائمةَ صارتْ عشرةً لا ألفاً.
            var clients = connectionPageIds != null
                ? await projected.ToListAsync()
                : await projected.Skip(Paging.Offset(query.Page, query.PageSize)).Take(query.PageSize).ToListAsync();

            var clientIds = clients.Select(c => c.Id).ToList();

            // اسم الموثِّق لا كيان الموظّف: VerifiedById بلا خاصّية تنقّل عمداً، لأن
            // Include كانت تسرّب كيان الموظّف بحلقاته في كل صفّ من جدول العملاء.
            var verifierIds = clients.Where(c => c.VerifiedById.HasValue)
                .Select(c => c.VerifiedById.Value).Distinct().ToList();
            var verifierNames = verifierIds.Count == 0
                ? new Dictionary<int, string>()
                : await _context.Users.AsNoTracking()
                    .Where(u => verifierIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.FullName, u.Username })
                    .ToDictionaryAsync(u => u.Id, u => u.FullName ?? u.Username);

            // الاشتراكات النشطة مع الباقة
            var activeSubs = await _context.Subscriptions
                .Include(s => s.Plan)
                .Where(s => clientIds.Contains(s.ClientId) && s.IsActive)
                .GroupBy(s => s.ClientId)
                .Select(g => g.OrderByDescending(s => s.EndDate).FirstOrDefault())
                .ToListAsync();

            var subDict = activeSubs
                .Where(s => s != null)
                .ToDictionary(s => s.ClientId);

            // حالة PPP الفعلية هي المصدر الأساسي. اللقطة قُرئتْ أعلى، قبل الترقيم،
            // لأن فلتر الاتصال يحتاجها لكل الدفتر لا لصفحة واحدة.

            var data = clients.Select(c =>
            {
                subDict.TryGetValue(c.Id, out var sub);
                var connection = ConnectionVerdict(c.Username, c.MikroTikServerId,
                    onlineUsers, mikroTikSnapshot, radiusRead.WasRead);
                var mikroTikSession = connection.MikroTikSession;
                var radiusSession = connection.RadiusSession;
                var isOnline = connection.Online;
                var onlineSource = connection.Source;

                string verifierName = null;
                if (c.VerifiedById.HasValue)
                    verifierNames.TryGetValue(c.VerifiedById.Value, out verifierName);

                return new
                {
                    c.Id,
                    c.Username,
                    c.FullName,
                    c.Phone,
                    c.Email,
                    c.MacAddress,
                    c.IpAddress,
                    c.Status,
                    c.CreatedAt,
                    c.NationalId,
                    c.Address,
                    c.City,
                    c.Area,
                    c.FatherName,
                    c.MotherName,
                    c.Notes,
                    c.PaymentStatus,
                    c.SecondaryPhone,
                    c.BranchId,
                    c.branchName,
                    c.VerificationStatus,
                    c.VerifiedAt,
                    c.VerificationNote,
                    VerifiedByName = verifierName,
                    c.MergedIntoId,
                    IsOnline = isOnline,
                    ConnectionState = connection.State,
                    OnlineIp = mikroTikSession?.Address ?? radiusSession?.FramedIp,
                    OnlineMac = radiusSession?.MacAddress ?? mikroTikSession?.CallerId,
                    OnlineSince = radiusSession?.StartTime,
                    OnlineSource = onlineSource,
                    OnlineRouterId = mikroTikSession?.MikroTikDeviceId,
                    OnlineRouterName = mikroTikSession?.MikroTikDeviceName,
                    DataUsed = "Bytes 0",
                    ActiveSubscription = sub == null ? null : new
                    {
                        sub.Id,
                        PlanId = sub.PlanId,
                        PlanName = sub.Plan?.Name ?? "باقة غير معروفة",
                        PlanSpeed = sub.Plan?.Speed,
                        sub.StartDate,
                        sub.EndDate,
                        sub.IsActive,
                        sub.TempDaysGranted,
                        TempRenewalDays = SubscriptionService.RenewalDays(sub.Plan != null ? sub.Plan.DurationDays : 30, sub.TempDaysGranted),
                        DaysRemaining = (sub.EndDate - DateTime.Now).Days
                    }
                };
            }).ToList();

            return Ok(ApiResponse<object>.Ok(new
            {
                total,
                page = query.Page,
                pageSize = query.PageSize,
                data
            }));
        }

        /// <summary>
        /// حكمُ الاتصالِ في مكانٍ واحدٍ، تقرأُ منهُ الصفحةُ والفلاترُ معاً: لو بنى
        /// كلٌّ منهُما نفسَهُ لقالَ الفلترُ «متصلون أحدَ عشرَ» وعَدَّ العمودُ اثنيَ عشرَ.
        ///
        /// الجلسةُ الحيّةُ في الراوترِ تُقدَّمُ على بطاقةِ radacct المفتوحةِ، لأنَّ
        /// السجلَّ قد يبقى مفتوحاً بعدَ قطعٍ مفاجئٍ. ومتى لم يستجبِ الراوترُ ولم تُقرأْ
        /// radacct نفسُها فالحكمُ «لم تُقرأ» لا «غيرُ متصلٍ»: الصفرُ ادّعاءٌ والجهلُ
        /// اعترافٌ، وأولُ ما يضيءُ على شاشةِ المركزِ أنَّ أحداً لم يسألْ أحداً.
        /// </summary>
        private (bool Online, string Source, string State,
            OnlineSessionInfo RadiusSession, ActiveUser MikroTikSession) ConnectionVerdict(
                string username, int? deviceId,
                Dictionary<string, OnlineSessionInfo> onlineUsers,
                MikroTikActiveUsersSnapshot snapshot, bool radiusWasRead)
        {
            OnlineSessionInfo radiusSession = null;
            if (!string.IsNullOrWhiteSpace(username))
                _radius.TryFindOnlineSession(onlineUsers, username, out radiusSession);

            // يقيّد العميل المرتبط بجهاز معيّن إلى ذلك الجهاز فقط. أما
            // العملاء القدامى بلا تعيين فيُبحث عنهم في كل الأجهزة المفعّلة.
            var mikroTikSession = _mikroTik.FindActiveUser(snapshot.Users, username, deviceId)
                ?? _mikroTik.FindActiveUser(snapshot.Users, username);
            var routerWasChecked = mikroTikSession != null || snapshot.WasRouterChecked(deviceId);

            var isOnline = mikroTikSession != null || (!routerWasChecked && radiusSession != null);
            var source = mikroTikSession != null
                ? "mikrotik"
                : (!routerWasChecked && radiusSession != null ? "radius-unverified" : null);

            string state;
            if (isOnline)
                state = "online";
            else if (routerWasChecked || radiusWasRead)
                state = "offline";
            else
                state = "unread";

            return (isOnline, source, state, radiusSession, mikroTikSession);
        }

        /// <summary>
        /// منتقى للعملاء: معرّف وأربع خانات نصّ فقط، لكل الدفتر بلا ترقيم.
        /// منفذ /api/clients يثري كل صفّ بحالة الاتصال من الراوتر والراديو وباشتراك
        /// العميل، وسقفه 200 صفاً في الطلب الواحد — فمنتقيات التذاكر والفواتير والمبيعات
        /// كانت تعرض مئتَي عميل وتظنّ أن لا غير، فيحسب الموظف أن العميل غير مسجَّل
        /// ويُنشئ مثيلاً له. القوائم الخفيفة لا تُجبر على دفع ثقل جدول كامل.
        /// </summary>
        [HttpGet("options")]
        public async Task<IActionResult> GetOptions()
        {
            // المنتقى لا يعرض المدموج: اختيار شاهدٍ في فاتورة أو تذكرة يعني عملاً
            // على اسم لا يدخل به أحد، وهو الطريق نفسه الذي صُنِع فيه المكرَّر أصلاً.
            var scope = await _branches.ResolveAsync(User);
            var rows = await _branches.Filter(_context.Clients, scope, c => c.BranchId)
                .AsNoTracking()
                .Where(c => c.Status == null || c.Status != "Merged")
                .OrderBy(c => c.FullName)
                .ThenBy(c => c.Username)
                .Select(c => new
                {
                    c.Id,
                    c.FullName,
                    c.Username,
                    c.Phone
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(rows));
        }

        // 🔍 الحصول على عميل محدد
        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(int id)
        {
            var client = await _context.Clients.AsNoTracking()
                .Include(c => c.Branch)
                .Include(c => c.DistributionPoint)
                .FirstOrDefaultAsync(c => c.Id == id);
            if (client == null)
                return NotFound(ApiResponse<string>.Fail("العميل غير موجود"));

            // البطاقة الكاملة أخطر من القائمة: فيها العقد وصور الهوية، لذلك تُفحص نطاق المركز قبل إرجاعها.
            var cardScope = await _branches.ResolveAsync(User);
            if (!cardScope.Sees(client.BranchId))
                return new ObjectResult(new
                {
                    success = false,
                    message = "هذا العميل ليس ضمن مراكزك المصرّح بها"
                }) { StatusCode = 403 };

            var sub = await _context.Subscriptions
                .Include(s => s.Plan)
                .Where(s => s.ClientId == id)
                .OrderByDescending(s => s.EndDate)
                .FirstOrDefaultAsync();

            // استخدم نفس القاعدة المعتمدة في القائمة: جلسة PPP الفعلية أولاً،
            // ولا نلجأ إلى radacct إلا عند تعذر فحص الراوتر المعني.
            // الحكْمُ نفسه لا مثيلٌ لهُ هنا، وإلا قالتِ النافذةُ «غيرُ متصلٍ» لما
            // قالَ الجدولُ «لم تُقرأ»، والاسمُ الواحدُ لا يحتملُ حكماً في مكانينِ.
            var radiusRead = await _radius.GetOnlineUsersWithReadFlagAsync();
            var mikroTikSnapshot = await _mikroTik.GetCachedActiveUsersSnapshotAsync();
            var connection = ConnectionVerdict(client.Username, client.MikroTikServerId,
                radiusRead.Sessions, mikroTikSnapshot, radiusRead.WasRead);
            var mikroTikSession = connection.MikroTikSession;
            var radiusSession = connection.RadiusSession;
            var isOnline = connection.Online;
            var onlineIp = mikroTikSession?.Address ?? radiusSession?.FramedIp;

            string verifiedByName = null;
            if (client.VerifiedById.HasValue)
                verifiedByName = await _context.Users.AsNoTracking()
                    .Where(u => u.Id == client.VerifiedById.Value)
                    .Select(u => u.FullName ?? u.Username)
                    .FirstOrDefaultAsync();

            // صفّ المدموج بلا هذا لا يشرح نفسه: الشاشة تعرض مشتركاً «Merged» لا تعرف
            // إلى أي اسم ذهب، فيعاد تسجيله من جديد بدل الانتقال إلى الباقي.
            string mergedIntoName = null;
            if (client.MergedIntoId.HasValue)
                mergedIntoName = await _context.Clients.AsNoTracking()
                    .Where(c => c.Id == client.MergedIntoId.Value)
                    .Select(c => c.Username)
                    .FirstOrDefaultAsync();

            // سياسةُ الجلسة على البطاقة: الحدُّ المكتوب في radcheck وكم خطّاً مفتوحٌ
            // الآن. الموظفُ الذي يُسأل «كيف يعمل عندي خطّان» يحتاج الرقمين معاً،
            // لا «متصل/غير متصل» وحدها التي تُخفي الثاني.
            var sessionLimit = await _radius.GetSessionLimitAsync(client.Username);
            var openSessions = await _radius.CountOpenSessionsAsync(client.Username);

            return Ok(ApiResponse<object>.Ok(new
            {
                client.Id,
                client.Username,
                client.FullName,
                client.FirstName,
                client.LastName,
                client.DisplayName,
                client.Title,
                client.Phone,
                client.SecondaryPhone,
                client.Email,
                client.NationalId,
                client.Status,
                client.CreatedAt,
                client.LastLogin,
                client.MacAddress,
                client.IpAddress,
                client.Address,
                client.City,
                client.Area,
                client.Street,
                client.Apartment,
                client.FatherName,
                client.MotherName,
                client.Gender,
                client.BirthDate,
                client.BirthPlace,
                client.ContractNumber,
                client.Notes,
                client.PaymentStatus,
                client.HasFreeSubscription,
                client.FreeSpeed,
                client.IdFrontImage,
                client.IdBackImage,
                client.ContractFrontImage,
                client.ContractBackImage,
                client.BranchId,
                branchName = client.Branch?.Name,
                client.MikroTikServerId,
                // نقطةُ الاستقبال على البطاقة: بلا هذه لا تعرف النافذةُ ما تحفظه،
                // فتُظهر «غير محدد» لمشتركٍ مسجَّلٍ صحنُه من أول يوم.
                client.ReceiveType,
                client.DishIp,
                client.BoxNumber,
                client.DistributionPointId,
                distributionPointName = client.DistributionPoint?.Name,
                client.VerificationStatus,
                client.VerifiedAt,
                client.VerificationNote,
                VerifiedByName = verifiedByName,
                client.MergedIntoId,
                MergedIntoName = mergedIntoName,
                IsOnline = isOnline,
                ConnectionState = connection.State,
                OnlineIp = onlineIp,
                OnlineSource = connection.Source,
                OnlineRouterId = mikroTikSession?.MikroTikDeviceId,
                OnlineRouterName = mikroTikSession?.MikroTikDeviceName,
                sessionLimit,
                openSessions,
                ActiveSubscription = sub == null ? null : new
                {
                    sub.Id,
                    PlanId = sub.PlanId,
                    PlanName = sub.Plan?.Name,
                    PlanSpeed = sub.Plan?.Speed,
                    PlanPrice = sub.Plan?.Price,
                    sub.StartDate,
                    sub.EndDate,
                    sub.IsActive,
                    sub.Status,
                    sub.PaidAmount,
                    sub.TempDaysGranted,
                    TempRenewalDays = SubscriptionService.RenewalDays(sub.Plan != null ? sub.Plan.DurationDays : 30, sub.TempDaysGranted),
                    DaysRemaining = (sub.EndDate - DateTime.Now).Days
                }
            }));
        }

        /// <summary>
        /// الحصول على اسم المستخدم التالي ورقم العقد التالي لرقم وطني معيّن
        /// مثال: 03310011711 → 03310011711-2@sham.net إن وُجد -1 مسبقاً
        /// لا يُرشَّح على المركز: اسمُ المستخدم فريدٌ على مستوى الشركة كلِّها، ومنعُ
        /// الموظّف من رؤية اللواحق المستخدمة في مركزٍ جارٍ يُنتج «اسماً تالياً» يرفضه
        /// POST /api/clients بعد لحظات — تسريبٌ للمزيدٍ من اللواحق مقابل لا شيء.
        /// </summary>
        [HttpGet("next-identifiers")]
        [HasPermission("clients.identifiers.view")]
        public async Task<IActionResult> GetNextIdentifiers([FromQuery] string nationalId)
        {
            try
            {
                var data = await _userService.GetNextClientIdentifiers(nationalId);
                return Ok(ApiResponse<object>.Ok(data));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// نقاطُ التوزيع للنافذة: الاسمُ وحدَه ما يحتاجه الموظف ليكتب «من أي علبة؟».
        /// إدارتُها في شاشة «نقاط التوزيع» بصلاحيات الفني، وهذا المسار قراءةٌ فقط
        /// حتى يعمل منتقيُ بطاقة المشترك بصلاحيات الموظف لا بصلاحيات الشبكة.
        /// </summary>
        [HttpGet("distribution-points/options")]
        public async Task<IActionResult> GetDistributionPointOptions()
        {
            var rows = await _context.DistributionPoints.AsNoTracking()
                .Where(p => p.IsActive)
                .OrderBy(p => p.Name)
                .Select(p => new
                {
                    p.Id, p.Name, p.Region, p.BoxCount,
                    towerSiteId = p.TowerSiteId,
                    towerName = p.TowerSite != null ? p.TowerSite.Name : null
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(rows));
        }

        // ➕ إضافة عميل جديد
        [HttpPost]
        [HasPermission("clients.create")]
        public async Task<IActionResult> Create([FromBody] CreateClientDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات العميل غير صالحة"));

            if (!ModelState.IsValid)
            {
                var errors = ModelState
                    .Where(x => x.Value?.Errors.Count > 0)
                    .SelectMany(x => x.Value!.Errors.Select(e => e.ErrorMessage))
                    .ToList();
                return BadRequest(ApiResponse<string>.Fail(string.Join(" | ", errors)));
            }

            try
            {
                // المركز لا يُترك للواجهة: موظّف مركزٍ واحد لا يسأل، والعميل يُولد في
                // مركزه. ومن يختار فرعاً خارج نطاقه يُرفض قبل أي كتابة في RADIUS.
                var createScope = await _branches.ResolveAsync(User);
                if (!createScope.Unrestricted)
                {
                    if (dto.BranchId == null || dto.BranchId.Value <= 0)
                        dto.BranchId = createScope.HomeBranchId
                            ?? (createScope.BranchIds.Count == 1 ? createScope.BranchIds[0] : (int?)null);
                    if (dto.BranchId == null)
                        return BadRequest(ApiResponse<string>.Fail("لم يُسند لك مركز بعد — اطلب من المدير تحديد مراكزك"));

                    var denied = _branches.Deny(createScope, dto.BranchId, "المركز المطلوب");
                    if (denied != null) return denied;
                }

                var (client, radiusApplied) = await _userService.CreateClient(dto);
                if (!radiusApplied)
                    _logger.LogWarning(
                        "إنشاء {User}: أُضيفَ الصفُّ إلى Clients ولم تُكتَبْ بطاقةُ RADIUS — لن يدخلَ الشبكةَ حتى يُفعَّلَ أو يُجدَّدَ بعدَ إصلاحِ وصولِ التطبيقِ إلى قاعدةِ RADIUS.",
                        client.Username);

                // الترحيبُ بعد الحفظ لا قبله: رسالةٌ تذهب إلى مشتركٍ لم يُخلق تعدُّ على فراغ.
                // الرابطُ الذي يحمل كلمة المرور يُمنح لهذا الردّ مرةً واحدة — السطرُ المحفوظ
                // يظلّ مموّهاً، لأن شاشة الرسائل يقرؤها كلُّ من له حقُّ الرسائل.
                var welcome = await _messaging.EnqueueWelcomeAsync(client.Id, client.Password, ActorId);

                return Ok(ApiResponse<object>.Ok(new
                {
                    client = new
                    {
                        client.Id,
                        client.Username,
                        client.FullName,
                        client.Phone,
                        client.Email,
                        client.MacAddress,
                        client.IpAddress,
                        client.NationalId,
                        client.ContractNumber,
                        client.City,
                        client.MikroTikServerId,
                        client.Status,
                        Password = client.Password // تُعرض مرة واحدة فقط (نص عادي)
                    },
                    welcomeWhatsappLink = welcome?.WhatsappLink,
                    radiusApplied,
                    message = radiusApplied
                        ? "تم إنشاء العميل بنجاح وإضافته إلى RADIUS"
                        : "تم إنشاء العميل في النظام، لكن بطاقةَ RADIUS لم تُكتَبْ — لن يدخلَ الشبكةَ " +
                          "حتى تُصلَحَ البطاقةُ بالتفعيلِ أو التجديدِ بعدَ إصلاحِ وصولِ التطبيقِ إلى قاعدةِ RADIUS"
                }));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Create client failed");
                return BadRequest(ApiResponse<string>.Fail("تعذّر إنشاء العميل — تحقق من البيانات وحاول مرة أخرى"));
            }
        }

        private static string? OptionalText(string? value)
            => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        // 🔄 تحديث بيانات العميل
        [HttpPut("{id}")]
        [Authorize(Roles = "Admin,Employee")]
        [HasPermission("clients.edit")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateClientDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("البيانات المرسلة فارغة"));

            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            if (dto.Status != null && !string.Equals(client.Status, dto.Status.Trim(), StringComparison.OrdinalIgnoreCase))
                return BadRequest(ApiResponse<string>.Fail("تغيير حالة العميل يتم من زر التفعيل أو الإيقاف لمزامنة RADIUS"));
            if (dto.NationalId != null && (dto.NationalId.Length != 11 || !dto.NationalId.All(char.IsDigit)))
                return BadRequest(ApiResponse<string>.Fail("الرقم الوطني يجب أن يكون 11 خانة رقمية"));
            if (dto.FirstName != null && string.IsNullOrWhiteSpace(dto.FirstName))
                return BadRequest(ApiResponse<string>.Fail("الاسم الأول مطلوب"));
            if (dto.LastName != null && string.IsNullOrWhiteSpace(dto.LastName))
                return BadRequest(ApiResponse<string>.Fail("الاسم الأخير مطلوب"));
            if (dto.Phone != null && string.IsNullOrWhiteSpace(dto.Phone))
                return BadRequest(ApiResponse<string>.Fail("رقم الهاتف مطلوب"));
            if (dto.ClearBirthDate && dto.BirthDate.HasValue)
                return BadRequest(ApiResponse<string>.Fail("لا يمكن إرسال تاريخ ميلاد ومسحه في الطلب نفسه"));

            var networkError = UserService.ValidateNetworkFields(dto.MacAddress, dto.IpAddress);
            if (networkError != null) return BadRequest(ApiResponse<string>.Fail(networkError));

            string newUsername = null;
            if (dto.Username != null)
            {
                newUsername = dto.Username.Trim();
                var usernameError = RadiusService.ValidateUsernamePolicy(newUsername);
                if (usernameError != null) return BadRequest(ApiResponse<string>.Fail(usernameError));
                if (string.Equals(newUsername, client.Username, StringComparison.Ordinal))
                    newUsername = null;
            }

            if (newUsername != null)
            {
                // نقلُ الاسم في RADIUS ومعاملةُ البطاقةِ في القاعدة نفسِها: لو اختلفتا
                // صار الاسمُ الجديدُ بطاقةً بلا عميلٍ أو عميلاً بلا بطاقة.
                if (!_radius.SharesDatabase(_context.Database.GetConnectionString()))
                    return BadRequest(ApiResponse<string>.Fail(
                        "تعذّر تغيير اسم المستخدم: قاعدةُ RADIUS ليست القاعدةَ نفسَها، فلا يمكن نقلُ الحسابِ في معاملةٍ واحدةٍ"));

                // الفحص بالهوية لا بالعمود: «user» و«user@sham.net» شخصٌ واحد عند الراوتر.
                var newBare = RadiusService.IdentityKey(newUsername);
                var takenByOther = await _context.Clients.AnyAsync(c => c.Id != id && c.Username != null &&
                    (c.Username == newUsername || c.Username == newBare ||
                     c.Username.StartsWith(newBare + "@")));
                if (takenByOther)
                    return BadRequest(ApiResponse<string>.Fail("اسم المستخدم الجديد مستخدمٌ لعميلٍ آخر"));
            }

            if (dto.FullName != null) client.FullName = dto.FullName.Trim();
            if (dto.FirstName != null) client.FirstName = dto.FirstName.Trim();
            if (dto.LastName != null) client.LastName = dto.LastName.Trim();
            if (dto.DisplayName != null) client.DisplayName = OptionalText(dto.DisplayName);
            if (dto.Title != null) client.Title = OptionalText(dto.Title);
            if (dto.Phone != null) client.Phone = dto.Phone.Trim();
            if (dto.SecondaryPhone != null) client.SecondaryPhone = OptionalText(dto.SecondaryPhone);
            if (dto.Email != null) client.Email = OptionalText(dto.Email);
            if (dto.Address != null) client.Address = OptionalText(dto.Address);
            if (dto.MacAddress != null)
                client.MacAddress = string.IsNullOrWhiteSpace(dto.MacAddress) ? null : dto.MacAddress.Trim();
            if (dto.IpAddress != null)
                client.IpAddress = string.IsNullOrWhiteSpace(dto.IpAddress) ? null : dto.IpAddress.Trim();
            if (dto.FatherName != null) client.FatherName = OptionalText(dto.FatherName);
            if (dto.MotherName != null) client.MotherName = OptionalText(dto.MotherName);
            if (dto.Gender != null) client.Gender = OptionalText(dto.Gender);
            if (dto.ClearBirthDate) client.BirthDate = null;
            else if (dto.BirthDate.HasValue) client.BirthDate = dto.BirthDate;
            if (dto.BirthPlace != null) client.BirthPlace = OptionalText(dto.BirthPlace);
            if (dto.City != null) client.City = OptionalText(dto.City);
            if (dto.Area != null) client.Area = OptionalText(dto.Area);
            if (dto.Street != null) client.Street = OptionalText(dto.Street);
            if (dto.Apartment != null) client.Apartment = OptionalText(dto.Apartment);
            if (dto.ContractNumber != null) client.ContractNumber = OptionalText(dto.ContractNumber);
            if (dto.Notes != null) client.Notes = OptionalText(dto.Notes);
            if (dto.PaymentStatus != null) client.PaymentStatus = dto.PaymentStatus;
            if (dto.NationalId != null && dto.NationalId.Length == 11)
                client.NationalId = dto.NationalId;
            if (dto.IdFrontImage != null) client.IdFrontImage = OptionalText(dto.IdFrontImage);
            if (dto.IdBackImage != null) client.IdBackImage = OptionalText(dto.IdBackImage);
            if (dto.ContractFrontImage != null) client.ContractFrontImage = OptionalText(dto.ContractFrontImage);
            if (dto.ContractBackImage != null) client.ContractBackImage = OptionalText(dto.ContractBackImage);

            // الفرع وجودٌ حقيقي لا رقمٌ مكتوب: تعيين فرعٍ محذوف يترك العميل معلّقاً
            // على معرّف لا يصفه شيء، فيظهر في التقارير بلا فرع ولا خطأ.
            if (dto.BranchId.HasValue)
            {
                if (dto.BranchId.Value <= 0)
                {
                    if (client.BranchId.HasValue && !(await _branches.ResolveAsync(User)).Unrestricted)
                        return new ObjectResult(new
                        {
                            success = false,
                            message = "نقل العميل بين المراكز من صلاحية المالك"
                        }) { StatusCode = 403 };
                    client.BranchId = null;
                }
                else
                {
                    if (!await _context.Branches.AnyAsync(b => b.Id == dto.BranchId.Value))
                        return BadRequest(ApiResponse<string>.Fail("الفرع المحدد غير موجود"));

                    // إبقاء العميل في فرعه ليس نقلاً؛ الموظف يستطيع تعديل بطاقته
                    // من دون أن يُمنع لأن النموذج أعاد إرسال الفرع الحالي.
                    if (client.BranchId != dto.BranchId && !(await _branches.ResolveAsync(User)).Unrestricted)
                        return new ObjectResult(new
                        {
                            success = false,
                            message = "نقل العميل بين المراكز من صلاحية المالك"
                        }) { StatusCode = 403 };
                    client.BranchId = dto.BranchId;
                }
            }

            if (dto.MikroTikServerId.HasValue)
            {
                if (dto.MikroTikServerId.Value <= 0)
                    client.MikroTikServerId = null;
                else if (!await _context.MikroTikDevices.AnyAsync(d => d.Id == dto.MikroTikServerId.Value))
                    return BadRequest(ApiResponse<string>.Fail("الراوتر المحدد غير موجود"));
                else
                    client.MikroTikServerId = dto.MikroTikServerId;
            }

            // نقطةُ الاستقبال تُقرأ كتلةً واحدة: نوعٌ تبدّل يمسح حقول النوع القديم،
            // وإلا بقي عنوانُ صحنٍ على بطاقةٍ صارت علبةً، فيظهر في تقريرٍ لا يخصّه.
            if (dto.ReceiveType != null || dto.DishIp != null
                || dto.DistributionPointId.HasValue || dto.BoxNumber != null)
            {
                if (dto.ReceiveType != null && ReceivePoint.IsUnknownType(dto.ReceiveType))
                    return BadRequest(ApiResponse<string>.Fail("نوع الاستقبال غير معروف — اختر صحنًا أو علبة"));

                var type = dto.ReceiveType != null
                    ? ReceivePoint.NormalizeType(dto.ReceiveType)
                    : client.ReceiveType;
                var dishIp = dto.DishIp != null ? dto.DishIp.Trim() : client.DishIp;
                var boxNumber = dto.BoxNumber != null ? dto.BoxNumber.Trim() : client.BoxNumber;
                var pointId = dto.DistributionPointId.HasValue
                    ? (dto.DistributionPointId.Value > 0 ? dto.DistributionPointId : null)
                    : client.DistributionPointId;

                var receiveError = ReceivePoint.Validate(type, dishIp, pointId, boxNumber);
                if (receiveError != null) return BadRequest(ApiResponse<string>.Fail(receiveError));

                if (type == ReceivePoint.Box && !await _context.DistributionPoints.AnyAsync(p => p.Id == pointId.Value))
                    return BadRequest(ApiResponse<string>.Fail("نقطة التوزيع غير موجودة — أضفها من شاشة «نقاط التوزيع»"));

                client.ReceiveType = type;
                client.DishIp = type == ReceivePoint.Dish ? dishIp : null;
                client.DistributionPointId = type == ReceivePoint.Box ? pointId : null;
                client.BoxNumber = type == ReceivePoint.Box ? boxNumber : null;
            }

            // مزامنة الاسم الكامل من الأول+الأخير إن وُجدا
            if (!string.IsNullOrWhiteSpace(client.FirstName) || !string.IsNullOrWhiteSpace(client.LastName))
            {
                var built = $"{client.FirstName} {client.LastName}".Trim();
                if (!string.IsNullOrWhiteSpace(built))
                    client.FullName = built;
            }

            var oldUsername = client.Username;
            if (newUsername != null)
            {
                await _context.Database.OpenConnectionAsync();
                await using (var transaction = await _context.Database.BeginTransactionAsync())
                {
                    try
                    {
                        var connection = (MySqlConnection)_context.Database.GetDbConnection();
                        var dbTransaction = (MySqlTransaction)transaction.GetDbTransaction();
                        var rename = await _radius.RenameIdentityInTransactionAsync(
                            connection, dbTransaction, oldUsername, newUsername);
                        if (!rename.Renamed)
                        {
                            await transaction.RollbackAsync();
                            // لا تُترك الكياناتُ المعدَّلةُ معلَّقةً في السياق: سجلُّ التدقيق
                            // يحفظ على السياق نفسِه فيُسرّب تعديلاً لم تقبلهُ RADIUS.
                            _context.ChangeTracker.Clear();
                            await _audit.Log("Update", "Client", id,
                                $"رُفض تغيير اسم المستخدم من {oldUsername} إلى {newUsername}: {rename.Error}", "Denied");
                            return BadRequest(ApiResponse<string>.Fail(rename.Error));
                        }

                        client.Username = newUsername;

                        // سجلُّ الاستيراد يحمل الاسم الذي كُتب به الحساب؛ إبقاؤه على القديم
                        // يجعل تراجعَ الدفعةِ يبحث عن هويةٍ لم تبقَ لها أسطر.
                        var oldBare = RadiusService.IdentityKey(oldUsername);
                        var importRecords = await _context.SubscriberImportRecords
                            .Where(r => r.ClientId == id).ToListAsync();
                        foreach (var record in importRecords)
                        {
                            var applied = record.AppliedUsername ?? "";
                            if (string.Equals(applied, oldUsername, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(applied, oldBare, StringComparison.OrdinalIgnoreCase)
                                || applied.StartsWith(oldBare + "@", StringComparison.OrdinalIgnoreCase))
                                record.AppliedUsername = newUsername;
                        }

                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();
                    }
                    catch (Exception ex)
                    {
                        try { await transaction.RollbackAsync(); }
                        catch (Exception rollbackError)
                        {
                            _logger.LogWarning(rollbackError, "Update client {Id}: تعذّر التراجعُ عن معاملةِ نقلِ الاسم.", id);
                        }
                        _context.ChangeTracker.Clear();
                        _logger.LogError(ex, "Update client {Id}: فشل نقلُ اسم المستخدم في RADIUS، وأُلغي التعديل.", id);
                        return BadRequest(ApiResponse<string>.Fail(
                            "تعذّر تغيير اسم المستخدم فأُلغي التعديلُ كلُّه — لم يُحفَظ شيءٌ في النظامِ ولا في RADIUS"));
                    }
                }

                // الجلسةُ الحيّةُ على الراوتر تحملُ الاسمَ القديمَ بعد النقل، فلا بدَّ من
                // فصلها به وإلا بقيتْ تعملُ حتى انتهاءِ حدِّها القديم.
                var session = await KickClientSession(client, oldUsername);
                await _audit.Log("Update", "Client", id,
                    $"تغيير اسم المستخدم: {oldUsername} → {newUsername}");
                var message = $"تم تحديث بيانات العميل وتغيير اسم المستخدم إلى «{newUsername}» — " +
                    "حدّث اسم المستخدم في جهاز العميل ليُكمل الاتصال. " + SessionClause(session);
                return Ok(ApiResponse<object>.Ok(new
                {
                    client.Id,
                    client.Username,
                    client.FullName,
                    usernameChanged = true,
                    oldUsername
                }, message));
            }

            await _context.SaveChangesAsync();
            await _audit.Log("Update", "Client", id);

            return Ok(ApiResponse<object>.Ok(new { client.Id, client.Username, client.FullName }, "تم تحديث بيانات العميل بنجاح"));
        }

        // ⛔ إيقاف العميل
        [HttpPost("{id}/suspend")]
        // كانتْ قائمةُ الإيقافِ النصّيّةُ «Admin,Support,Employee» و«clients.suspend» لا
        // يحملُها إلا الدعمُ، فالثانيّةُ («clients.activate») هي يدُ النافذةِ التي كانتْ
        // في القائمةِ القديمةِ: الرمزَانِ معاً يُبقيانِ الأيدي هي هي ولا يمنحانِ أحداً
        // وقفاً لم يكنْ لهُ.
        [HasPermission("clients.suspend", "clients.activate")]
        public async Task<IActionResult> Suspend(int id)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            if (client.Status == "Suspended")
                return BadRequest(ApiResponse<string>.Fail("العميل موقوف بالفعل"));

            client.Status = "Suspended";
            await _context.SaveChangesAsync();

            // 1) تعطيل في RADIUS
            var radiusOk = await _radius.DisableUser(client.Username);

            // 2) إغلاق جلسة المحاسبة — تعطيلُ radcheck جرى في السطرِ السابقِ وفُحصَ،
            // فلا تُعادُ كتابتُهُ هنا بصمتٍ ولا يُترَكُ سطرُ radacct مفتوحاً بلا سامعٍ.
            bool radacctClosed = false;
            try { radacctClosed = await _radius.DisconnectUser(client.Username, disableUser: false); }
            catch (Exception ex) { _logger.LogWarning(ex, "DisconnectUser for {User}", client.Username); }
            if (!radacctClosed)
                _logger.LogWarning("إيقافُ {User}: البابُ أُغلقَ في radcheck وبقِيَ سطرُ radacct مفتوحاً — الجلسةُ تُحصى حيّةً واللوحةُ تقولُ موقوفاً.", client.Username);

            // 3) فصل الجلسة الفعلية من المايكروتيك فوراً
            var session = await KickClientSession(client);
            bool kicked = session == PppSessionState.Dropped;
            if (session == PppSessionState.Survived)
                _logger.LogWarning("إيقافُ {User}: كُتِبَ الرفضُ في RADIUS وبقِيَتِ الجلسةُ على الراوترِ حيّةً — اللوحةُ تقولُ موقوفاً وهو داخلٌ بالحدِّ القديمِ.", client.Username);

            await _audit.Log("Suspend", "Client", id);

            return Ok(ApiResponse<object>.Ok(new
            {
                clientId = id,
                status = "Suspended",
                radiusDisabled = radiusOk,
                radacctClosed,
                sessionKicked = kicked,
                sessionState = session.ToString(),
                message = (session == PppSessionState.Dropped
                    ? "تم إيقاف العميل وفصل جلسته من الشبكة"
                    : $"أُوقِفَ العميلُ {SessionClause(session)}")
                    + (radiusOk ? "" : " — ولم تُغلَقْ بطاقةُ RADIUS، فأعِدِ الإيقافَ قبلَ أن يعيدَ المشتركُ الاتصالَ")
                    + (radacctClosed ? "" : " — وبقِيَ سطرُ الجلسةِ في radacct مفتوحاً، تُحصى حيّةً واللوحةُ تقولُ موقوفاً")
            }));
        }

        // ▶️ تفعيل العميل
        [HttpPost("{id}/activate")]
        // «Admin,Support,Employee» نصّاً كانتْ، و«clients.activate» ممنوحٌ للموظفِ
        // والدعمِ فقط — فتجاوزُ الإدارةِ يُبقي الثلاثةَ ولا يضيفُ رابعاً.
        [HasPermission("clients.activate")]
        public async Task<IActionResult> Activate(int id)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            if (client.Status == "Active")
                return BadRequest(ApiResponse<string>.Fail("العميل مفعّل بالفعل"));

            var activeSubId = await _context.Subscriptions.AsNoTracking()
                .Where(s => s.ClientId == id && s.IsActive && s.EndDate > DateTime.Now)
                .OrderByDescending(s => s.EndDate)
                .Select(s => (int?)s.Id)
                .FirstOrDefaultAsync();

            if (!activeSubId.HasValue)
                return BadRequest(ApiResponse<string>.Fail("لا يمكن تفعيل العميل لأنه لا يملك اشتراكاً نشطاً"));

            client.Status = "Active";
            await _context.SaveChangesAsync();

            var radiusOk = await _radius.EnableUser(client.Username);
            if (!radiusOk)
                _logger.LogWarning("تفعيل {User}: لم يُمحَ Auth-Type Reject — اللوحةُ تقولُ مفعّلٌ والبطاقةُ ترفضُ الدخولَ.", client.Username);
            await _audit.Log("Activate", "Client", id);
            await _messaging.EnqueueActivationAsync(activeSubId.Value, ActorId);

            return Ok(ApiResponse<object>.Ok(new
            {
                clientId = id,
                status = "Active",
                radiusEnabled = radiusOk,
                message = "تم تفعيل العميل بنجاح"
                    + (radiusOk
                        ? ""
                        : " — لكن بطاقةَ RADIUS بقِيَت مرفوضةً، فأعِدِ التفعيلَ قبلَ أن يتصلَ المشتركُ")
            }));
        }

        // 🔄 تجديد الاشتراك — اختيار باقة (سرعة) + إضافة المبلغ لصندوق التفعيل
        [HttpPost("{id}/renew")]
        [HasPermission("clients.renew")]
        public async Task<IActionResult> Renew(int id, [FromBody] RenewClientDto dto = null)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            try
            {
                int? planId = dto?.PlanId;
                // اللقطةُ تُلتقَطُ داخلَ حفظَةِ التجديدِ نفسِها: لا بطاقةٌ مُجدَّدةٌ بلا
                // خريطةِ رجوعٍ، ولا خريطةٌ تشيرُ إلى تجديدٍ لم يقعْ.
                var (sub, renewalSnapshot) = await _subscriptionService.RenewWithSnapshotAsync(id, planId);
                if (renewalSnapshot != null)
                    renewalSnapshot.PerformedBy = ActorName;

                // تحديث تاريخ الانتهاء في RADIUS + تفعيل المستخدم
                // الصمتُ هنا مالٌ يذهبُ: الحدُّ يُعلَنُ فشلُهُ أسفَلَ، والتاريخُ والتفعيلُ
                // كانا يُتركانِ — «تمَّ التجديدُ» والبطاقةُ مرفوضةٌ أو حزامُها ميّتٌ.
                var radiusDateApplied = await _radius.UpdateExpiration(client.Username, sub.EndDate);
                if (!radiusDateApplied)
                    _logger.LogWarning("تجديد {User}: سطرُ Expirationِ لم يصلْ إلى RADIUS — بقِيَ تاريخُ البطاقةِ كما هو، فالتجديدُ في اللوحةِ لا في الشبكةِ.",
                        client.Username);
                var radiusEnabled = await _radius.EnableUser(client.Username);
                if (!radiusEnabled)
                    _logger.LogWarning("تجديد {User}: لم يُمحَ Auth-Type Reject — البطاقةُ ترفضُ الدخولَ رغمَ الاشتراكِ الحيِّ.",
                        client.Username);

                // سرعة الباقة المختارة
                if (sub.Plan != null && !string.IsNullOrWhiteSpace(sub.Plan.Speed))
                {
                    // الفشلُ هنا يُقالُ بصوتٍ عالٍ: الاشتراكُ تجددَ والمالُ دخلَ، فإن بقيَ
                    // الحدُّ القديمَ في radreply قرأَ الموظفُ «ناجِحٌ» ومشترِكُهُ على غيرِ باقتِهِ.
                    if (!await _radius.UpdateSpeed(client.Username, sub.Plan.Speed))
                        _logger.LogWarning(
                            "تجديد {User}: الحدُّ {Speed} لم يصلْ إلى RADIUS — بقِيَ على السقفِ القديمِ حتى يُعادَ التطبيقُ.",
                            client.Username, sub.Plan.Speed);
                }
                else
                {
                    _logger.LogWarning(
                        "تجديد {User}: لا سرعةَ مكتوبةٌ في الباقةِ «{Plan}» — بقِيَ الحدُّ كما هو.",
                        client.Username, sub.Plan?.Name ?? "(بلا باقة)");
                }
                // السقفُ والبياناتُ وجهانِ لباقةٍ واحدة: حدٌّ يُكتَبُ وحصةٌ تُترَكُ في
                // اللوحةِ يَعِدُ بمقطوعٍ لا يقطَعُهُ شيءٌ حتى دورةِ الرقيب.
                if (sub.Plan != null &&
                    !await _radius.UpdateQuota(client.Username, QuotaGuardService.QuotaBytes(sub.Plan.QuotaGB)))
                {
                    _logger.LogWarning(
                        "تجديد {User}: حصةُ الباقةِ «{Plan}» ({Quota} GB) لم تصلْ إلى RADIUS — لا سقفاً لبياناتِهِ على الشبكةِ.",
                        client.Username, sub.Plan.Name, sub.Plan.QuotaGB);
                }
                // الفصلُ بعدَ كتابةِ الحدِّ لا اختيارٌ: بلاهُ يبقى المشتركُ على سقفِهِ القديمِ
                // والشاشةُ تقولَ «تجدَّدَ». لم تعدِ النتيجةُ تُرمى في فراغٍ ولا تُكتَفى بصمتِ «لا جلسة».
                var renewedSession = await KickClientSession(client);
                if (renewedSession == PppSessionState.Survived)
                    _logger.LogWarning("تجديد {User}: حُدِّثَتِ البطاقةُ وبقِيَتِ الجلسةُ على الراوترِ حيّةً — السقفُ في اللوحةِ جديدٌ وفي الشارعِ قديمٌ.", client.Username);
                else if (renewedSession == PppSessionState.Unknown)
                    _logger.LogWarning("تجديد {User}: لم تُقرَأْ قائمةُ الجلساتِ — لا تَعُدَّه متصلٌ بالحدِّ الجديدِ قبلَ التحققِ.", client.Username);

                // فاتورة + دفعة + صندوق القبض (التفعيلات ACT ما لم يُطلب صندوقٌ أو عملة)
                decimal amount = sub.Plan?.Price ?? 0;
                Payment payment = null;
                CashBox receiptBox = null;
                int? invoiceId = null;
                // الفاتورة ثم الدفعة ثم حركة الصندوق ثم حالة العميل: كانت أربع حفظات
                // متتالية، فانقطاع في الوسط يترك فاتورة «مدفوعة» بلا قبض في الصندوق،
                // أو — الأسوأ — دفعة بلا حركة صندوق لأن غياب ACT كان يُتخطى بصمت.
                using var tx = await _context.Database.BeginTransactionAsync();
                if (amount > 0)
                {
                    var renewalSupervisor = await HttpContext.MayOverrideCustodyAsync(ActorId);
                    receiptBox = await _cashBoxes.PickReceiptBoxAsync(
                        dto?.CashBoxId, client.BranchId, dto?.SettlementCurrency, null, "ACT",
                        actorUserId: ActorId, actorIsSupervisor: renewalSupervisor);
                    if (receiptBox.BranchId.HasValue)
                        _branches.EnsureVisible(await _branches.CurrentAsync(), receiptBox.BranchId, "الصندوق");

                    var invoice = new Invoice
                    {
                        InvoiceNumber = await InvoiceService.NextNumber(_context, "INV-RNW", client.Id),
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
                        // التجديدُ قرارُ موظفٍ لا قرارُ المؤقّت: يدهُ هي المسمّى، فتُعرَفُ
                        // فاتورتُهُ في «فواتير الاشتراك» من بين فواتيرِ مركزِه.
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
                        Notes = $"تجديد اشتراك — {sub.Plan?.Name} — {sub.Plan?.Speed}",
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
                        "Renewal",
                        sub.Id,
                        $"تجديد اشتراك — {client.FullName ?? client.Username} — {sub.Plan?.Name} ({sub.Plan?.Speed})",
                        ActorId,
                        payment.Date,
                        dto?.SettlementRate,
                        renewalSupervisor);
                    payment.SettlementCurrency = settled.Currency;
                    payment.SettlementRate = settled.SettlementRate;
                    payment.SettlementAmount = settled.Amount;

                    // معرّفاتُ هذا التجديدِ وحدَهُ تُربطُ باللّقطةِ: عكسٌ بمرجعِ
                    // ("Renewal", subId) يعكسُ كلَّ تجديدٍ سبقَ لهذا الاشتراكِ فيمسحُ
                    // قبوضَ سنواتٍ بيدٍ واحدة. التراجعُ يمشي على هذهِ الثلاثةِ لا على اسمٍ.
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
                await _audit.Log("Renew", "Client", id);
                // «جُدِّد» لا «فُعِّل»، ثم فاتورةُ التجديد برقمها ورابطها — بعد الالتزام
                // لا قبله، فرسالةٌ عن مالٍ لم يُقبَض كذبٌ يقرؤه المشترك.
                await _messaging.EnqueueRenewalAsync(sub.Id, ActorId);
                if (invoiceId.HasValue)
                    await _messaging.EnqueueInvoiceAsync(invoiceId.Value, ActorId);

                return Ok(ApiResponse<object>.Ok(new
                {
                    message = (amount > 0
                        ? $"تم تجديد الاشتراك وقُبِض المبلغ في {receiptBox.Name}"
                        : "تم تجديد الاشتراك (باقة بلا ثمن)")
                        + (radiusDateApplied && radiusEnabled
                            ? ""
                            : " — لكن بطاقةَ RADIUS لم تُحدَّثْ بالكامل، فأعِدِ التفعيلَ من شاشةِ المشتركِ قبلَ أن يعودَ إلى البيتِ")
                        // الجملةُ تقرأُ ما قرأهُ السجلِّ: «تجدَّدَ» وحدَها تقولُ للموظفِ إنَّ
                        // سقفَ الجلسةِ الحيّةِ تغيَّرَ، وهو لم يتغيَّرَ حتى يُعادَ الاتصالَ.
                        + (renewedSession is PppSessionState.None ? "" : " " + SessionClause(renewedSession)),
                    newEndDate = sub.EndDate,
                    radiusDateApplied = radiusDateApplied,
                    radiusEnabled = radiusEnabled,
                    sessionState = renewedSession.ToString(),
                    // المدةُ المحسوبةُ لا المسطورة: أيامُ التفعيلِ المجانيِّ المعلَّقةُ
                    // قُصَّتْ من هذهِ الدورةِ، فالشاشةُ التي تقولُ «30 يوماً» وقد أُضيفَ
                    // 28 تكذبُ على الموظفِ في أولِ شكوى.
                    daysAdded = SubscriptionService.RenewalDays(
                        sub.Plan != null ? sub.Plan.DurationDays : 30,
                        renewalSnapshot?.OldTempDaysGranted ?? 0),
                    tempDaysDeducted = renewalSnapshot?.OldTempDaysGranted ?? 0,
                    planId = sub.PlanId,
                    planName = sub.Plan?.Name,
                    planSpeed = sub.Plan?.Speed,
                    amount = amount,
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
                // والتجديدُ المدفوعُ بابُ مالٍ: عهدَةُ الزميلِ 403 وسعرٌ لا سجلَّ لهُ 409،
                // ولا يُعادُ الطلبُ ظنَّاً أنَّ المبلغَ هو المخطئُ.
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// «تفعيل 24 ساعة»: يومٌ واحدٌ واقعيٌّ على البطاقةِ الآن، بلا قبضٍ ولا فاتورة.
        /// ليس هديةً مكرّرة: كلُّ تفعيلٍ يزيدُ عدّادَ TempDaysGranted يوماً، والتجديدُ
        /// المدفوعُ التالي يخصمُهُ من مدّةِ الباقةِ ثمَّ يصفّرُهُ — فيبقى اليومُ المجانيُّ
        /// ديناً على الدورةِ القادمةِ، ومن استهلكَ عشرةَ أيامٍ مجاناً قبضَ دورةً أقصرَ.
        /// </summary>
        [HttpPost("{id}/activate-24h")]
        [HasPermission("clients.renew")]
        public async Task<IActionResult> Activate24h(int id)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            try
            {
                var sub = await _context.Subscriptions
                    .Include(s => s.Plan)
                    .Where(s => s.ClientId == id)
                    .OrderByDescending(s => s.EndDate)
                    .FirstOrDefaultAsync();
                if (sub == null)
                    return BadRequest(ApiResponse<string>.Fail(
                        "لا اشتراكَ لهذا العميلِ لتفعيلِهِ — أنشئ باقةً له أولاً ثمَّ فعّلْ 24 ساعة"));

                // يومٌ مجانيٌّ على بطاقةِ زميلٍ كتابةٌ لا خدمةٌ: المقياسُ مقياسُ
                // الدفترِ، ومن لا يرى البطاقةَ في دفترِهِ لا يُطيلُ عمرَها برقمِ عميلٍ في مسارِ الـAPI.
                await _subscriptionService.EnsureVisibleAsync(sub);

                sub.EndDate = SubscriptionService.ExtendEndAtNoon(sub.EndDate, 1);
                sub.IsActive = true;
                sub.Status = "Active";
                sub.RenewedAt = DateTime.Now;
                sub.TempDaysGranted += 1;
                // البطاقةُ الموقوفةُ لا تُترَكُ موقوفةً والاشتراكُ سارٍ: العمودُ في القائمةِ
                // يُقرأُ من حالةِ العميلِ لا من الاشتراكِ، وإلا قال «موقوف» عن يومٍ مدفوعٍ.
                if (client.Status != "Active") client.Status = "Active";

                // الشبكةُ لا تُترَكُ خلفَ اللوحةِ: يومٌ في الدفترِ وبطاقةٌ مرفوضةٌ في
                // RADIUS هي «فعَّلْتُهُ» تقرأُها الشاشةُ ويكذّبُها الراوترُ عند أولِ دخول.
                var radiusDateApplied = await _radius.UpdateExpiration(client.Username, sub.EndDate);
                var radiusEnabled = await _radius.EnableUser(client.Username);
                var sessionState = await KickClientSession(client);

                await _context.SaveChangesAsync();
                await _audit.Log("Activate24h", "Client", id,
                    $"تفعيل 24 ساعة: حتى {sub.EndDate:yyyy-MM-dd HH:mm} — أيامٌ مجانيةٌ معلَّقةٌ: {sub.TempDaysGranted}");

                return Ok(ApiResponse<object>.Ok(new
                {
                    message = "فُعِّلَ العميلُ 24 ساعة"
                        + (sub.Plan != null
                            ? $" — أيامٌ مجانيةٌ معلَّقةٌ للخصمِ من التجديدِ القادم: {sub.TempDaysGranted}"
                            : "")
                        + (radiusDateApplied && radiusEnabled
                            ? ""
                            : " — لكن بطاقةَ RADIUS لم تُحدَّثْ بالكامل، فأعِدِ التفعيلَ من شاشةِ المشتركِ"),
                    newEndDate = sub.EndDate,
                    tempDaysGranted = sub.TempDaysGranted,
                    radiusDateApplied = radiusDateApplied,
                    radiusEnabled = radiusEnabled,
                    sessionState = sessionState.ToString()
                }));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        public class BulkBranchDto
        {
            public List<int> ClientIds { get; set; }

            /// <summary>صفرٌ أو null = سحبُ المركز (بلا مركز).</summary>
            public int? BranchId { get; set; }
        }

        /// <summary>
        /// إسنادُ مركزٍ لمجموعةٍ مختارة: مدرسةٌ أو حيٌّ يُنقل بكاملِهِ لا اسماً اسماً.
        /// النقلُ بين المراكز قرارُ مالكٍ في هذا النظام (كما في تعديلِ البطاقةِ الواحدة)،
        /// فلا يمرّ من موظّفٍ مُقيَّدٍ بمركزٍ واحد. والمركزُ المطلوبُ يُتحقَّق من وجوده
        /// قبل الكتابة، والمركزُ نفسه لا يُعاد كتابتُه على من هو فيه سلفاً.
        /// </summary>
        [HttpPost("bulk-branch")]
        [HasPermission("clients.branch.assign")]
        public async Task<IActionResult> BulkAssignBranch([FromBody] BulkBranchDto dto)
        {
            if (dto?.ClientIds == null || dto.ClientIds.Count == 0)
                return BadRequest(ApiResponse<string>.Fail("حدّد عميلاً واحداً على الأقل"));

            var scope = await _branches.ResolveAsync(User);
            if (!scope.Unrestricted)
                return new ObjectResult(new
                {
                    success = false,
                    message = "نقل العملاء بين المراكز من صلاحية المالك"
                }) { StatusCode = 403 };

            int? target = dto.BranchId.HasValue && dto.BranchId.Value > 0 ? dto.BranchId : null;
            string branchName = null;
            if (target.HasValue)
            {
                var branch = await _context.Branches.AsNoTracking()
                    .FirstOrDefaultAsync(b => b.Id == target.Value);
                if (branch == null)
                    return BadRequest(ApiResponse<string>.Fail("المركز المحدد غير موجود"));
                branchName = branch.Name;
            }

            var ids = dto.ClientIds.Distinct().ToList();
            // القائمةُ قد تحمل معرّفاً حُذف بين النقر والإرسال: يُنقلُ الموجودُ
            // ويُقال بوضوحٍ كم وُجِد، لا تفشلُ الدفعةُ كلُّها لأجل صفٍّ واحدٍ ذهب.
            var clients = await _context.Clients.Where(c => ids.Contains(c.Id)).ToListAsync();
            if (clients.Count == 0)
                return BadRequest(ApiResponse<string>.Fail("لا عميل من القائمة المرسلة موجود في الدفتر"));

            var moved = clients.Count(c => c.BranchId != target);
            foreach (var c in clients) c.BranchId = target;
            await _context.SaveChangesAsync();

            await _audit.Log("BulkBranch", "Client", target ?? 0,
                $"نُقل {moved} عميلاً إلى {branchName ?? "بلا مركز"} (طُلب {ids.Count}، ووُجد {clients.Count})");

            return Ok(ApiResponse<object>.Ok(new
            {
                requested = ids.Count,
                found = clients.Count,
                moved,
                branchId = target,
                branchName
            }, moved == 0
                ? "كل العملاء المختارين في هذا المركز سلفاً"
                : $"نُقل {moved} عميلاً إلى {branchName ?? "بلا مركز"}"));
        }

        // ==================== التراجعُ عن تجديدٍ بالخطأِ ====================

        /// <summary>
        /// لقطاتُ تجديداتِ هذا العميلِ وحكمُ الرجوعِ في كلٍّ منها: التاريخُ الذي يرجعُ
        /// إليهِ، والباقةُ، والفاتورةُ والدفعَةُ وحركةُ الصندوقِ، وما يمنعُ الرجوعَ ولماذا.
        /// القراءةُ بحقِّ التجديدِ أو بحقِّ الرجوعِ أيِّهما كانَ: من يُسنَدُ إليهِ التراجعُ
        /// وحدَهُ — وهو قرارٌ ماليٌّ يُمنحُ صراحةً من شاشةِ الصلاحياتِ — يجبُ أن يرى
        /// اللقطاتِ ليختارَ أيَّ تجديدٍ يرجعُ، وإلا صارَ الحقُّ حبراً على قائمةٍ مُغلَقة.
        /// </summary>
        [HttpGet("{id:int}/renewals")]
        [HasPermission("clients.renew", "clients.renew.undo")]
        public async Task<IActionResult> RenewalSnapshots(int id, [FromQuery] int take = 20)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            var rows = await _renewals.ListForClientAsync(client.Id, take);
            return Ok(ApiResponse<object>.Ok(new { items = rows, total = rows.Count },
                rows.Count == 0
                    ? "لا لقطةَ تجديدٍ محفوظةً لهذا العميلِ: التراجعُ يمشي على اللقطةِ، فبلاهُ يبقى تخمينَ تاريخٍ."
                    : "لقطاتُ التجديدِ"));
        }

        /// <summary>
        /// رجوعٌ عن تجديدٍ واحدٍ بعينِهِ. apply=false وهو الافتراضُ: معاينةٌ لا تلمسُ شيئاً.
        /// التنفيذُ يحتاجُ سبباً مكتوباً لأنّ فيهِ محوَ فاتورةٍ وردَّ قبضٍ في الصندوقِ،
        /// والحواجزُ تُقرأُ في الخادمِ قبلَ أيِّ كتابةٍ — نقرَةُ زرٍّ لا تحكي صدقاً عن مالٍ.
        /// </summary>
        [HttpPost("renewals/{renewalId:int}/undo")]
        [HasPermission("clients.renew.undo")]
        public async Task<IActionResult> UndoRenewal(int renewalId, [FromBody] UndoRenewalDto dto)
        {
            dto ??= new UndoRenewalDto();

            SubscriptionRenewalRow preview;
            try
            {
                preview = await _renewals.PreviewAsync(renewalId);
            }
            catch (RenewalUndoException ex)
            {
                return NotFound(ApiResponse<string>.Fail(ex.Message));
            }
            catch (BranchScopeException)
            {
                // المعاينةُ تُسمّي العميلَ والمبلغَ والفاتورةَ والجيبَ، فهي بابُ قراءةٍ
                // كصفحةِ الدفترِ: تُرفَضُ ٤٠٣ بلا جسدٍ يحملُ رقماً، ويُبقى شاهدٌ في
                // السجلِّ على يدٍ سألتْ مالَ غيرِها.
                await _audit.Log("UndoRenewal", "RenewalSnapshot", renewalId,
                    $"رُفضتْ معاينةُ لقطةِ التجديدِ #{renewalId} خارجَ نطاقِ ({ActorName ?? "بلا هويّة"})", "Warning");
                throw;
            }

            // الحارسُ على صاحبِ اللقطةِ لا على رقمِها: مركزٌ لا يرى هذا المشتركَ لا
            // يراجعُ مالَهُ ولو عرَفَ الرقمَ.
            var (client, outsideScope) = await ScopedClientAsync(preview.ClientId);
            if (outsideScope != null) return outsideScope;

            if (!dto.Apply)
                return Ok(ApiResponse<SubscriptionRenewalRow>.Ok(preview,
                    preview.CanUndo
                        ? "معاينةٌ بلا تنفيذٍ: أعدِ الطلبَ بـ apply=true وسببٍ مكتوبٍ ليرجعَ ما كسرَهُ التجديدُ."
                        : "لا يمكنُ الرجوعُ عن هذا التجديدِ."));

            if (string.IsNullOrWhiteSpace(dto.Reason))
                return BadRequest(ApiResponse<string>.Fail(
                    "التراجعُ عن تجديدٍ يحذفُ فاتورةً ويردُّ قبضاً في الصندوقِ — اكتبْ سبباً يُقرأُ في السجلِّ."));

            try
            {
                var row = await _renewals.UndoAsync(renewalId, ActorId, ActorName, dto.Reason);
                return Ok(ApiResponse<SubscriptionRenewalRow>.Ok(row,
                    row.Warnings.Count > 0
                        ? "رَجَعَ التجديدُ في الدفاترِ، لكنِ الشبكةَ لم تكتملْ: " + string.Join("؛ ", row.Warnings)
                        : "رَجَعَ التجديدُ: البطاقةُ بتاريخِها القديمِ والباقةُ والفاتورةُ والقبضُ وأسطرُ الراديوس."));
            }
            catch (RenewalUndoException ex)
            {
                // المحاولةُ المرفوضةُ أثرٌ إداريٌ: من حاولَ محوَ مالٍ بحاجزٍ يحتاجُ شاهداً.
                await _audit.Log("UndoRenewal", "Client", client.Id,
                    $"رُفضَ الطلبُ ({ActorName ?? "بلا هويّة"}) على لقطةِ التجديدِ #{renewalId}: {ex.Message}", "Failure");
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (BranchScopeException)
            {
                // رفضُ النطاقِ لا يُختَمُ بـ٥٠٠ ولا يذوبُ في «تعذّرَ التراجعُ»: هو جوابٌ
                // مختلفٌ («هذا مالُ غيرِكَ») يحتاجُ شاهداً في السجلِّ كما يحتاجُهُ الحاجزُ.
                await _audit.Log("UndoRenewal", "Client", client.Id,
                    $"رُفضَ التراجعُ عن لقطةِ التجديدِ #{renewalId} خارجَ نطاقِ ({ActorName ?? "بلا هويّة"})", "Warning");
                throw;
            }
            catch (Exception ex) when (Rejection.StatusOf(ex) is int refused)
            {
                // والعهدةُ والمركزُ رفضٌ موسومٌ بيدِ الخدمةِ: عكسُ قبضٍ في جيبِ زميلٍ
                // 403 لا 500 «تعذّرَ التراجعُ»، فالمحاولةُ لن تنجحَ بإعادةِ الطلبِ.
                await _audit.Log("UndoRenewal", "Client", client.Id,
                    $"رُفضَ التراجعُ عن لقطةِ التجديدِ #{renewalId} ({ActorName ?? "بلا هويّة"}): {ex.Message}",
                    refused == 403 ? "Denied" : "Failure");
                return StatusCode(refused, ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر التراجعُ ورجعتِ المعاملةُ كلُّها: " + ex.Message));
            }
        }

        // تغييرُ السرعةِ بإسنادِ باقةٍ مسجَّلةٍ: البطاقةُ تحملُ اسمَ السقفِ الجديدِ، فالتجديدُ
        // والتحصيلُ يقرَآنِ نفسَ القيمةِ التي رأتها اليدُ بدلَ أن يعودَ الدفترُ ويكتبَ فوقَها.
        [HttpPut("{id}/speed")]
        [Authorize(Roles = "Admin")]
        [HasPermission("clients.speed")]
        public async Task<IActionResult> UpdateSpeed(int id, [FromBody] UpdateSpeedDto dto)
        {
            var planId = dto?.PlanId ?? 0;
            if (planId <= 0)
                return BadRequest(ApiResponse<string>.Fail(
                    "اخترْ باقةً من الباقاتِ المسجَّلةِ — السرعةُ لا تُكتبُ رقماً حرّاً"));

            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            var plan = await _context.Plans.FirstOrDefaultAsync(p => p.Id == planId);
            if (plan == null)
                return BadRequest(ApiResponse<string>.Fail(
                    $"لا باقةَ برقمِ {planId} في الدفترِ: اخترْ باقةً موجودةً قبلَ أن تُبدَّلَ السقوفُ"));
            if (string.IsNullOrWhiteSpace(plan.Speed))
                return BadRequest(ApiResponse<string>.Fail(
                    $"الباقةُ «{plan.Name}» بلا سرعةٍ مكتوبةٍ في الدفترِ: سجِّلْ سرعتَها من شاشةِ الباقاتِ أولاً."));

            // الحاكمُ هو ما تراهُ البطاقةُ لا آخرُ سطرٍ في الجدولِ، كما في توحيدِ الباقاتِ.
            var governing = await _context.Subscriptions
                .Where(s => s.ClientId == id)
                .OrderByDescending(s => s.IsActive)
                .ThenByDescending(s => s.EndDate)
                .FirstOrDefaultAsync();
            var relabeled = governing != null && governing.PlanId != plan.Id;
            if (relabeled)
            {
                // تواريخُ الدفترِ لا تُمَسُّ: هذا إجراءُ سقفٍ لا تجديدٌ، فلا فاتورةَ ولا قبضَ.
                governing.PlanId = plan.Id;
                await _context.SaveChangesAsync();
            }

            if (!await _radius.UpdateSpeed(client.Username, plan.Speed))
            {
                var ledger = relabeled
                    ? $"أُسنِدَتِ الباقةُ «{plan.Name}» في الدفترِ،"
                    : governing == null
                        ? "لا اشتراكَ حاكماً في الدفترِ،"
                        : "";
                return BadRequest(ApiResponse<string>.Fail(
                    $"{ledger} ولم يُكتَبِ الحدُّ «{plan.Speed}» في RADIUS — بقِيَ المشترَكُ على سقفِهِ القديمِ، " +
                    "فأعِدِ المحاولةَ أو صحِّحْ سرعةَ الباقةِ."));
            }

            var appliedRate = await _radius.GetRateLimit(client.Username);
            if (string.IsNullOrWhiteSpace(appliedRate))
                return StatusCode(500, ApiResponse<string>.Fail("لم يتم حفظ حد السرعة في RADIUS"));

            // لا يتبدل حد Mikrotik-Rate-Limit في جلسة PPP الموجودة. افصل
            // الجلسة من الراوتر الصحيح كي يعيد العميل المصادقة بالحد الجديد.
            var session = await KickClientSession(client);
            bool kicked = session == PppSessionState.Dropped;
            if (session == PppSessionState.Survived)
                _logger.LogWarning("سرعةُ {User}: كُتِبَ الحدُّ في RADIUS وبقِيَتِ الجلسةُ على الراوترِ حيّةً — السقفُ في اللوحةِ جديدٌ وفي الشارعِ قديمٌ.", client.Username);

            var ledgerSentence = relabeled
                ? $"أُسنِدَتِ البطاقةُ إلى «{plan.Name}» ({appliedRate}) وتبقَّى تاريخُ الانتهاءِ كما هو"
                : governing == null
                    ? "لا اشتراكَ حاكماً في الدفترِ لهذا العميلِ: دُفِعَ السقفُ إلى RADIUS ولا باقةَ تُسنَدُ"
                    : $"البطاقةُ كانت على «{plan.Name}» سلفاً، والسقفُ كُتِبَ ({appliedRate})";

            await _audit.Log("UpdateSpeed", "Client", id,
                $"{ledgerSentence} | الجلسةُ: {SessionClause(session)}");

            return Ok(ApiResponse<object>.Ok(new
            {
                message = ledgerSentence + "؛ " + (kicked
                    ? "وفُصلتِ الجلسةُ الحيّةُ — سيُعادُ اتصالُ العميلِ بالسرعةِ الجديدةِ"
                    : $"حُدِّثَ حدُّ السرعةِ في RADIUSِ {SessionClause(session)}")
                    + (session == PppSessionState.None ? " ويُطبَّقُ الحدُّ عند أولِ اتصالٍ" : ""),
                username = client.Username,
                planId = plan.Id,
                planName = plan.Name,
                appliedRate,
                planRelabeled = relabeled,
                sessionKicked = kicked,
                sessionState = session.ToString()
            }));
        }

        // 🔑 إعادة تعيين كلمة المرور (وعرضها مرة واحدة)

        /// <summary>إحصاءات حية: استهلاك، IP، سرعات، عدد أجهزة تقريبي</summary>
        [HttpGet("{id}/live-stats")]
        // كانَ البابُ مفتوحاً لكلِّ توكنِ موظفٍ، فصارَ ثلاثةَ رموزٍ تُسمّي ثلاثَ طرقٍ
        // إلى البطاقةِ: «clients.status» للنافذةِ والدعمِ، و«clients.view» للمحاسبِ الذي
        // يصلُها من دفترِ العملاءِ، و«network.monitor» للفنيِّ الذي يفتحُها من بطاقةِ
        // الجهازِ (DeviceDrawer). لا يدٍ تمرُّ اليومَ من طريقٍ لها شاشةٌ تُغلَقُ، واليدُ
        // الوحيدةُ التي خرجَتْ هي التي لا شاشةَ لها على البطاقةِ أصلاً: موظفُ المبيعاتِ.
        [HasPermission("clients.status", "clients.view", "network.monitor")]
        public async Task<IActionResult> GetLiveStats(int id)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            var usage = await _radius.GetUserUsage(client.Username);
            var rateLimit = await _radius.GetRateLimit(client.Username);

            var sub = await _context.Subscriptions
                .Include(s => s.Plan)
                .Where(s => s.ClientId == id)
                .OrderByDescending(s => s.EndDate)
                .FirstOrDefaultAsync();

            string onlineIp = null;
            bool isOnline = false;
            long sessIn = 0, sessOut = 0;
            string uptime = null, callerId = null;
            long rxBps = 0, txBps = 0;
            string trafficIface = null;
            // الصفرُ واللامعرفةِ شيءٌ واحدٌ إن ابتلعَ القارئُ الخطأ: كلاهما يُبقي السؤالَ
            // مفتوحاً هنا حتى تسمّيَ الشاشةُ عدَّ الأجهزةِ وقياسَ الرابطِ «لم يُقرَأْ».
            int? arpCount = null;
            bool trafficRead = false;
            // «خارجٌ» و«لم نقرأْ» حقيقتانِ مختلفتانِ: الأولى سببُها أنَّ لا سطرَ جلسةٍ،
            // والثانيةُ سببُها أنَّ أحداً لم يُجِبْ — والثانيةُ تُخطِّطُ الصيانةَ الخاطئةَ.
            bool routerChecked = false, accountingChecked = false;

            try
            {
                var snapshot = await GetActiveSnapshotForClient(client);
                // القائمةُ الفارغةُ من بابِ MikroTik:Enabled المطفأِ ليستْ «لا جلسةَ»:
                // WasRouterChecked تفرزُ السؤالَ عنَ الصمتِ قبلَ أن تُفسَّرَ النتيجةُ.
                routerChecked = snapshot.WasRouterChecked(client.MikroTikServerId);
                var u = _mikroTik.FindActiveUser(snapshot.Users, client.Username);
                if (u != null)
                {
                    isOnline = true;
                    onlineIp = u.Address;
                    sessIn = u.BytesIn;
                    sessOut = u.BytesOut;
                    uptime = u.Uptime;
                    callerId = u.CallerId;
                    // الجلسةُ تحملُ راوترَها: عدُّ ARPِ وقياسُ الرابطِ يُطلَبانِ منهُ هو،
                    // فالبطاقةُ الافتراضيةُ برجٌ آخرُ قد لا يعرفُ عنوانَ هذا المشترك.
                    var sessionDevice = u.MikroTikDeviceId ?? client.MikroTikServerId;
                    arpCount = await _mikroTik.CountArpNearAsync(u.Address, sessionDevice);
                    var mon = await _mikroTik.TryMonitorTrafficAsync(client.Username, sessionDevice);
                    rxBps = mon.rxBps;
                    txBps = mon.txBps;
                    trafficIface = mon.iface;
                    trafficRead = mon.trafficRead;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "live-stats {User}: لم تُقرَأْ قائمةُ الجلساتِ من المايكروتيك — تُجرَّبُ radacct.", client.Username);
            }

            // إن لم يظهر من API → radacct
            if (!isOnline)
            {
                try
                {
                    var onlineMap = await _radius.GetOnlineUsers();
                    accountingChecked = true;
                    if (_radius.TryFindOnlineSession(onlineMap, client.Username, out var sess) && sess != null)
                    {
                        isOnline = true;
                        onlineIp = sess.FramedIp;
                        callerId = sess.MacAddress;
                        if (sess.StartTime.HasValue)
                        {
                            var span = DateTime.Now - sess.StartTime.Value;
                            uptime = $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}";
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "live-stats {User}: لم تُقرَأْ radacct — لا دليلَ عندنا على أنَّ لا جلسةَ لهُ.", client.Username);
                }
            }

            // تنسيق سرعات البت إلى نص مقروء
            string FmtBps(long bps)
            {
                double v = bps;
                string[] u = { "bps", "Kbps", "Mbps", "Gbps" };
                int i = 0;
                while (v >= 1000 && i < u.Length - 1) { v /= 1000; i++; }
                return $"{v:0.##} {u[i]}";
            }

            string FmtBytes(long b)
            {
                double v = b;
                string[] u = { "B", "KB", "MB", "GB", "TB" };
                int i = 0;
                while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
                return $"{v:0.##} {u[i]}";
            }

            // استهلاك الجلسة: MikroTik أولاً، ثم RADIUS accounting
            long radSessionIn = 0, radSessionOut = 0, radTotalIn = 0, radTotalOut = 0;
            bool radUsageRead = false;
            try
            {
                // usage object من GetUserUsage
                var usageType = usage.GetType();
                radSessionIn = Convert.ToInt64(usageType.GetProperty("sessionInputBytes")?.GetValue(usage) ?? 0);
                radSessionOut = Convert.ToInt64(usageType.GetProperty("sessionOutputBytes")?.GetValue(usage) ?? 0);
                radTotalIn = Convert.ToInt64(usageType.GetProperty("totalInputBytes")?.GetValue(usage) ?? 0);
                radTotalOut = Convert.ToInt64(usageType.GetProperty("totalOutputBytes")?.GetValue(usage) ?? 0);
                radUsageRead = true;
            }
            catch (Exception ex)
            {
                // الصفرُ هنا ليسَ قياساً: بلا أرقامِ radacct تصيرُ «٠ B» على الشاشةِ
                // شهادةَ نظافةٍ لمشتركٍ قد يكونَ استهلكَ حصَّتَهُ كلها.
                _logger.LogWarning(ex,
                    "live-stats {User}: لم تُقرَأْ أرقامُ الاستهلاكِ من radacct — الإجمالياتُ تُقالُ «لم تُقرَأْ» لا صفرًا.",
                    client.Username);
            }

            long liveIn = sessIn > 0 ? sessIn : radSessionIn;
            long liveOut = sessOut > 0 ? sessOut : radSessionOut;
            long liveTotal = liveIn + liveOut;

            long grandIn = radTotalIn > 0 ? radTotalIn : liveIn;
            long grandOut = radTotalOut > 0 ? radTotalOut : liveOut;
            long grandTotal = grandIn + grandOut;
            // إن كان الإجمالي أقل من الجلسة (بيانات ناقصة) استخدم الجلسة
            if (grandTotal < liveTotal)
                grandTotal = liveTotal;

            // الحصةُ تُعرَضُ وإن بقيَتِ الرقابةُ مطفأةً: من لا يرى رقمَهُ لا يصدّقُ قطعَهُ،
            // والقياسُ المجهولُ يبقى مجهولاً (null) لا صِفرَ «نظيفٍ» يبرّئُ مسروقاً.
            var quotaLimit = QuotaGuardService.QuotaBytes(sub?.Plan?.QuotaGB);
            long? quotaUsed = quotaLimit.GetValueOrDefault() > 0 && sub != null
                ? await _radius.GetPeriodBytesAsync(client.Username,
                    QuotaGuardService.WindowStart(sub.StartDate, sub.RenewedAt), DateTime.Now)
                : (long?)null;

            return Ok(ApiResponse<object>.Ok(new
            {
                clientId = id,
                username = client.Username,
                isOnline,
                // لم تُقرَأْ قناةٌ كلُّها ولم تُوجَدْ جلسةٌ: الشاشةُ تسمّيها «لا يُعلَمُ»،
                // لأنَّ «غيرُ متصلٍ» هنا تبرئةٌ للراوترِ بغيرِ دليلٍ.
                onlineUnknown = !isOnline && !routerChecked && !accountingChecked,
                routerChecked,
                accountingChecked,
                onlineNote = OnlineSentence(isOnline, routerChecked, accountingChecked),
                onlineIp,
                uptime,
                callerId,
                downloadBps = rxBps,
                uploadBps = txBps,
                downloadSpeed = FmtBps(rxBps),
                uploadSpeed = FmtBps(txBps),
                trafficInterface = trafficIface,
                configuredRate = rateLimit ?? sub?.Plan?.Speed,
                planSpeed = sub?.Plan?.Speed,
                // استهلاك الجلسة الحالية
                sessionBytesIn = liveIn,
                sessionBytesOut = liveOut,
                sessionBytesTotal = liveTotal,
                sessionUsageHuman = FmtBytes(liveTotal),
                sessionDownloadHuman = FmtBytes(liveIn),
                sessionUploadHuman = FmtBytes(liveOut),
                // الاستهلاك الكلي
                totalBytes = grandTotal,
                totalUsageHuman = FmtBytes(grandTotal),
                totalDownloadHuman = FmtBytes(grandIn),
                totalUploadHuman = FmtBytes(grandOut),
                usage,
                // «٠ B» قياسٌ أم عدمُ معرفةٍ؟ الشاشةُ تفرّقُهما الآنَ لأنها تُسألُ.
                radUsageRead,
                mikrotikBytesIn = sessIn,
                mikrotikBytesOut = sessOut,
                connectedDevicesEstimate = isOnline ? Math.Max(arpCount ?? 1, 1) : 0,
                // عدٌّ من راوترٍ لم يُجِبْ ليس «جهازاً واحداً»: الشاشةُ تفرزُ الآنَ
                // «لم نقرأْ ARP» عن «قرأنا فنرجّحُ جهازاً واحداً».
                devicesEstimateRead = arpCount.HasValue,
                trafficRead,
                // الحصةُ بأرقامِها لا بحُكمِها: الشاشةُ تقولُ كم أُكِلَ وكم بقيَ ومتى قُطِع،
                // وهي تفرّقُ «غيرُ محدودةٍ» عن «لم تُقرَأِ الدورةُ» عن «صفرٌ مقروء».
                quotaLimitBytes = quotaLimit,
                quotaUsedBytes = quotaUsed,
                quotaUnlimited = quotaLimit == null,
                quotaHuman = quotaLimit.GetValueOrDefault() > 0 && quotaUsed.HasValue
                    ? $"{FmtBytes(quotaUsed.Value)} / {FmtBytes(quotaLimit.Value)}"
                    : (quotaLimit.GetValueOrDefault() > 0 ? "لم تُقرَأِ الدورةُ" : "غير محدودة"),
                quotaPercent = quotaLimit.GetValueOrDefault() > 0 && quotaUsed.HasValue
                    ? (int)Math.Round(quotaUsed.Value * 100.0 / quotaLimit.Value)
                    : (int?)null,
                quotaCutAt = sub?.QuotaCutAt,
                quotaCheckedAt = sub?.QuotaCheckedAt,
                subscription = sub == null ? null : new
                {
                    sub.Id,
                    sub.StartDate,
                    sub.EndDate,
                    sub.IsActive,
                    PlanName = sub.Plan?.Name,
                    PlanSpeed = sub.Plan?.Speed
                }
            }));
        }

        /// <summary>Ping لراوتر/IP العميل عبر المايكروتيك</summary>
        [HttpPost("{id}/ping")]
        public async Task<IActionResult> PingClient(int id, [FromQuery] int count = 4)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            string ip = null;
            bool activeRead = false, accountingChecked = false;
            try
            {
                var active = await _mikroTik.GetActiveUsers();
                var u = _mikroTik.FindActiveUser(active, client.Username);
                ip = u?.Address;
                activeRead = true;
            }
            catch (Exception ex)
            {
                // الصمتُ هنا كانَ يقرّرُ نتيجةَ الفحصِ: بلا قائمةٍ من الراوترِ يُسألُ
                // radacctُ وحدَهُ، فإذا لم يجدْهُ قالَ «لا عنوانَ» كأنَّ المشتركَ خارجٌ.
                _logger.LogWarning(ex,
                    "ping {User}: لم تُقرَأْ قائمةُ الجلساتِ من المايكروتيك — يُجرَّبُ radacct، " +
                    "فالعنوانُ الذي لا يَظهرُ قد يكونُ عندَ راوترٍ صامتٍ لا عندَ مشتركٍ خارجٍ.",
                    client.Username);
            }

            if (string.IsNullOrEmpty(ip))
            {
                try
                {
                    var online = await _radius.GetOnlineUsers();
                    if (online.TryGetValue(client.Username, out var s))
                        ip = s.FramedIp;
                    accountingChecked = true;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "ping {User}: لم تُقرَأْ radacctُ بعدَ صمتِ الراوترِ — لا عنوانَ عندنا ولا دليلَ على الخروجِ.",
                        client.Username);
                }
            }

            if (string.IsNullOrEmpty(ip))
                return BadRequest(ApiResponse<string>.Fail(
                    "لا عنوانَ لهُ يُجرَّبُ عليهِ الـ Ping — " + OnlineSentence(false, activeRead, accountingChecked)));

            try
            {
                var result = await _mikroTik.PingAsync(ip, count);
                return Ok(ApiResponse<object>.Ok(result));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail($"فشل الـ Ping: {ex.Message}"));
            }
        }

        /// <summary>تعديل تاريخ بداية ونهاية الاشتراك</summary>
        [HttpPut("{id}/subscription-dates")]
        [HasPermission("clients.subscription.dates")]
        public async Task<IActionResult> UpdateSubscriptionDates(int id, [FromBody] UpdateSubscriptionDatesDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("البيانات فارغة"));

            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            var sub = await _context.Subscriptions
                .Include(s => s.Plan)
                .Where(s => s.ClientId == id)
                .OrderByDescending(s => s.EndDate)
                .FirstOrDefaultAsync();

            if (sub == null)
                return BadRequest(ApiResponse<string>.Fail("لا يوجد اشتراك لهذا العميل"));

            // هذا البابُ يكتبُ تواريخِ البطاقةِ وحالتَها مباشرةً، فبلا مقياسِ الدفترِ
            // صارَ رقمُ العميلِ في المسارِ مفتاحاً لبطاقةِ زميلٍ لا يراها صاحبُهُ.
            await _subscriptionService.EnsureVisibleAsync(sub);

            if (dto.StartDate.HasValue)
                sub.StartDate = dto.StartDate.Value;
            if (dto.EndDate.HasValue)
                // مُنتقيُ التاريخِ يعطي يوماً بلا ساعةٍ، فيكونُ الصفرُ منتصفَ الليلِ
                // وتقطعُ الحلقةُ المشتركَ قبلَ يومِهِ بيومٍ كاملٍ — القطعُ على الظهرِ.
                sub.EndDate = SubscriptionService.AtNoon(dto.EndDate.Value);

            if (sub.EndDate < sub.StartDate)
                return BadRequest(ApiResponse<string>.Fail("تاريخ الانتهاء يجب أن يكون بعد تاريخ البداية"));

            sub.IsActive = sub.EndDate > DateTime.Now;
            sub.Status = sub.IsActive ? "Active" : "Expired";

            await _context.SaveChangesAsync();
            if (sub.IsActive)
                await _messaging.EnqueueActivationAsync(sub.Id, ActorId);

            // مزامنة RADIUS
            // هذا المسارُ هو العلاجُ المسمّى في فحوصِ preflight لحزامٍ ميّتٍ، فإن هوَ
            // صمتَ على الفشلِ بقيَ المريضُ على حالِهِ والشاشةُ تقولُ «تمَّ التحديثُ».
            bool sessionKicked = false;
            var session = PppSessionState.None;
            var radiusDateApplied = await _radius.UpdateExpiration(client.Username, sub.EndDate);
            if (!radiusDateApplied)
                _logger.LogWarning("تواريخُ {User}: سطرُ Expirationِ لم يصلْ إلى RADIUS — بقِيَ تاريخُ البطاقةِ كما هو، فاللوحةُ حيّةٌ والشبكةُ لا تعرفُ.",
                    client.Username);
            if (sub.IsActive)
            {
                var radiusEnabled = await _radius.EnableUser(client.Username);
                if (!radiusEnabled)
                    _logger.LogWarning("تواريخُ {User}: لم يُمحَ Auth-Type Reject — البطاقةُ ترفضُ الدخولَ رغمَ الاشتراكِ الحيِّ.",
                        client.Username);
                if (client.Status != "Active")
                {
                    client.Status = "Active";
                    await _context.SaveChangesAsync();
                }
            }
            else
            {
                var radiusDisabled = await _radius.DisableUser(client.Username);
                if (!radiusDisabled)
                    _logger.LogWarning("تواريخُ {User}: لم يُكتَبْ Auth-Type Reject — الاشتراكُ انتهى في اللوحةِ والبطاقةُ تقبلُ الدخولَ.",
                        client.Username);
                // الحلقةُ المؤتمتةُ تُغلق radacct عندَ كلِّ فصلٍ، وهذا المسارُ اليدويُ لا
                // يفعل: بقيَ السطرُ مفتوحاً رغمَ أن الحزمةَ الأصليةَ تُحصيهِ جلسةً حيّة،
                // فلما رُمِّمَ الاشتراكُ رُدَّ الدخولُ بـ Access-Reject والبطاقةُ تقولُ
                // «Active». الإغلاقُ هُنا يجعلُ التوقيعَ اليدويَ مساوياً للحلقةِ لا أخفَّ.
                bool radacctClosed = false;
                try { radacctClosed = await _radius.DisconnectUser(client.Username, disableUser: false); }
                catch (Exception ex) { _logger.LogWarning(ex, "Close sessions after dates for {User}", client.Username); }
                if (!radacctClosed)
                    _logger.LogWarning("تواريخُ {User}: كُتِبَ الرفضُ وبقِيَ سطرُ radacct مفتوحاً — الجلسةُ تُحصى حيّةً بعدَ التوقفِ.", client.Username);
                session = await KickClientSession(client);
                sessionKicked = session == PppSessionState.Dropped;
                if (session == PppSessionState.Survived)
                    _logger.LogWarning("تواريخُ {User}: انتهى الاشتراكُ في اللوحةِ وبقِيَتِ الجلسةُ على الراوترِ حيّةً — هو داخلٌ رغمَ التاريخِ.", client.Username);
                client.Status = "Suspended";
                await _context.SaveChangesAsync();
            }

            await _audit.Log("UpdateSubscriptionDates", "Client", id);

            return Ok(ApiResponse<object>.Ok(new
            {
                message = "تم تحديث تواريخ الاشتراك"
                    + (sub.IsActive ? "" : " " + SessionClause(session))
                    + (radiusDateApplied ? "" : " — لكن سطرَ التاريخِ في RADIUS لم يُكتَبْ، فأعِدِ المحاولةَ أو افصلْهُ من البطاقةِ"),
                startDate = sub.StartDate,
                endDate = sub.EndDate,
                isActive = sub.IsActive,
                radiusDateApplied,
                sessionKicked,
                sessionState = session.ToString()
            }));
        }


        /// <summary>عرض كلمة مرور العميل من RADIUS (Cleartext-Password) — للأدمن فقط</summary>
        [HttpGet("{id}/password")]
        // حاجزَانِ لا واحدٌ: الرمزُ أوسعُ من البابِ (الموظفُ والدعمُ يملِكانُ «clients.
        // password.view» لقائمةِ الصلاحياتِ)، والقائمةُ النصّيّةُ «Admin» هي الضيّقةُ،
        // فالتلاقي يُبقي الكشفَ للإدارةِ وحدَها ويُخرجُ الرمزَ من عدادِ اليتامى.
        [Authorize(Roles = "Admin")]
        [HasPermission("clients.password.view")]
        public async Task<IActionResult> GetPassword(int id)
        {
            // الجوابُ كلمةُ مرورٍ نصّاً صريحاً، فلا مكانَ لها في ذاكرةِ المتصفحِ ولا في
            // أثرِ الوسيطِ: بلا هذهِ الترويسةِ يكفي أن يفتحَها الأدمنُ مرّةً لتبقى في تاريخِ الجلسةِ.
            Response.Headers["Cache-Control"] = "no-store, max-age=0";
            Response.Headers["Pragma"] = "no-cache";

            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            var clear = await _radius.GetCleartextPassword(client.Username);
            if (string.IsNullOrEmpty(clear))
                return NotFound(ApiResponse<string>.Fail("لم يتم العثور على كلمة مرور في RADIUS لهذا المستخدم"));

            // الطولُ والمصدرُ لا القيمةُ: بلا هذا السطرِ يبقى كشفُ كلمةِ مرورِ مشتركٍ بلا شاهدٍ
            // في السجلِّ، بينما كلُّ كشفٍ آخرَ في اللوحةِ يعدُّ محارفَهُ.
            // والصياغةُ بلا «Password:» عمداً — صاحي السجلِّ يبتلعُ الرقمَ خلفَ هذا الاسمِ فيصيرُ الطولُ نقاطاً.
            await _audit.Log("ViewPassword", "Client", id,
                $"من سطرِ Cleartext في radcheck: {clear.Length} محرفاً");

            return Ok(ApiResponse<object>.Ok(new
            {
                clientId = id,
                username = client.Username,
                password = clear
            }));
        }

        [HttpPost("{id}/reset-password")]
        [HasPermission("clients.password.issue")]
        public async Task<IActionResult> ResetPassword(int id)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            // المسار المشترك نفسه الذي يمرّ منه منفذ /api/auth/reset-password: هاشٌ في
            // القاعدة ومثله في RADIUS وسطرٌ باسم الفاعل — لا نسخةٌ ثانية تنسى واحداً منها.
            var reset = await _auth.ResetClientPasswordAsync(id, "شاشة العملاء");
            if (reset == null)
                return NotFound(ApiResponse<string>.Fail("العميل غير موجود"));

            return Ok(ApiResponse<object>.Ok(new
            {
                message = "تم إعادة تعيين كلمة المرور بنجاح",
                username = reset.Username,
                password = reset.NewPassword, // تظهر مرة واحدة فقط
                radiusUpdated = reset.RadiusSynced,
                // يُقال للموظف أن الباب كان مقفلاً وفتحته هذه الكلمة الجديدة،
                // وإلا بقي يتوهّم أن عليه فكّ القفل منفصلاً.
                wasLocked = reset.WasLocked,
                clearedAttempts = reset.ClearedAttempts
            }, reset.WasLocked
                ? "تم إعادة تعيين كلمة المرور — وكان الحساب مقفلاً بفعل المحاولات الخاطئة ففُكّ قفله"
                : "تم إعادة تعيين كلمة المرور — وهي كلمة البوابة والإنترنت معاً"));
        }

        /// <summary>
        /// ضبطُ كلمةِ مرورِ مشتركٍ بالقيمةِ المكتوبةِ في الطلبِ — لا بمولَّدةٍ عشوائيّةٍ.
        /// منفذُ إعادةِ التعيينِ لا يصلحُ للمزامنةِ من مصدرٍ خارجيٍّ لأنَّهُ يخترعُ كلمةً
        /// جديدةً كلَّ مرةٍ فيبدّلُ السرَّ ولا يردُّهُ إلى ما في دفترِ المشتركِ، والمشتركُ
        /// يبقى على شكواهِ ويُحسَبُ تعديلاً لم يطلبْهُ أحد. الكتابةُ تمرُّ بالكاتبِ الواحدِ
        /// (بصمةٌ في القاعدةِ + سطرُ Cleartextَ في radcheck) ولا ترجعُ القيمةَ في الجوابِ ولا في السجلِ.
        /// </summary>
        [HttpPut("{id}/password")]
        [HasPermission("clients.password.set")]
        public async Task<IActionResult> SetPassword(int id, [FromBody] SetClientPasswordDto dto)
        {
            // الجوابُ لا يحملُ السرَّ، والطلبُ هو وحدَهُ موضعُ كتابتِهِ: ترويسةُ منعِ
            // التخزينِ هنا تحرسُ الوسيطَ من أثرِ هذا المسارِ لا من ردٍّ صريحٍ.
            Response.Headers["Cache-Control"] = "no-store, max-age=0";
            Response.Headers["Pragma"] = "no-cache";

            if (dto == null || string.IsNullOrWhiteSpace(dto.Password))
                return BadRequest(ApiResponse<string>.Fail("كلمة المرور مطلوبة"));

            var value = dto.Password.Trim();
            if (value.Length < 4 || value.Length > 64)
                return BadRequest(ApiResponse<string>.Fail("كلمة المرور يجب أن تكون بين 4 و64 محرفاً"));

            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            var set = await _auth.SetClientPasswordAsync(id, value, "ضبط يدوي/مزامنة");
            if (set == null)
                return NotFound(ApiResponse<string>.Fail("العميل غير موجود"));

            // لا «تمَّ» بلا بلوغِ RADIUS: كلمةٌ في البوابةِ لا تفتحُ إنترنتَ صاحبِها،
            // ومن قالَ للموظفِ «نُجِحَ الطلبُ» فقد قالَ نصفَ الحقيقةِ وأطفأَ النصفَ.
            return Ok(ApiResponse<object>.Ok(new
            {
                clientId = id,
                username = set.Username,
                radiusUpdated = set.RadiusSynced,
                wasLocked = set.WasLocked,
                clearedAttempts = set.ClearedAttempts
            }, set.RadiusSynced
                ? "تم ضبط كلمة المرور في البوابة وفي RADIUS معاً"
                : "تم ضبط كلمة المرور في البوابة — لكن سطر RADIUS لم يُكتَبْ، فالإنترنت ما زال على الكلمة القديمة"));
        }

        // ===== روابط التفعيل (بند 14 من مخطط Sam) =====

        /// <summary>
        /// رابطٌ لمرة واحدة يضع به الزبون كلمته بنفسه. بديلٌ عن تمرير كلمة مرور نصّية
        /// عبر الموزّع أو الواتساب: لا شيء يُخزَّن صريحاً، والرابط يمضي بعدسته أو بعد
        /// مدّته، وكل إصدارٍ منه مكتوبٌ في السجل باسم من أصدره.
        /// </summary>
        [HttpPost("{id}/activation-link")]
        [HasPermission("clients.password.reset")]
        // الجسم اختياري بالفعل (المدةُ لها افتراضي)، وبلا قيمةٍ افتراضية يردّ الإطار
        // «A non-empty request body is required» إن خلا الطلب — إنكليزية تصل مستعرباً.
        public async Task<IActionResult> CreateActivationLink(int id, [FromBody] ActivationLinkDto dto = null)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            // حسابٌ موقوف لا يفتح به بوابة: الرابط هنا يُصدر لمن سيُفعَّل لا لمن أُوقف عمداً
            if (!string.Equals(client.Status, "Active", StringComparison.OrdinalIgnoreCase))
                return BadRequest(ApiResponse<string>.Fail(
                    "الحساب غير نشط — فعّله أولاً، ثم أرسل رابط التفعيل"));

            var (link, token) = await _auth.CreateLinkAsync(
                "client", client.Id, client.Username, "portal",
                dto?.Hours ?? AuthSecurityService.DefaultLinkHours,
                ActorId, ActorName, dto?.Notes);

            await _audit.Log("ActivationLinkCreate", "Client", id,
                $"إصدار رابط تفعيل #{link.Id} للحساب {client.Username} — صالح حتى " +
                $"{link.ExpiresAt:yyyy-MM-dd HH:mm}");

            // العنوان المطلق تُكوّنه الواجهة من أصلها: القاعدة نفسها تخدم الإدارة
            // والبوابة، ومنفذ الـ API يحمل مضيفاً آخر في التطوير.
            return Ok(ApiResponse<object>.Ok(new
            {
                id = link.Id,
                path = $"/activate#token={token}",
                username = client.Username,
                fullName = client.FullName,
                expiresAt = link.ExpiresAt,
                hours = Math.Round((link.ExpiresAt - link.CreatedAt).TotalHours)
            }, "أُصدر رابط التفعيل — هو مرة واحدة وله هذه المدة"));
        }

        /// <summary>سجلّ الروابط: من أصدر، ولمن، وهل استُهلك أو انتهت صلاحيته أو سُحب.</summary>
        [HttpGet("activation-links")]
        [HasPermission("clients.password.reset")]
        public async Task<IActionResult> GetActivationLinks(
            int? clientId, string status = null, int page = 1, int pageSize = 25)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 100) pageSize = 25;

            // سجلُّ الروابط بطاقاتُ مشتركين: اسمُ صاحبِ الرابط ومَن أصدرَه ومتى فُتح —
            // بيدِ دعمٍ في مركزٍ واحد كان قائمةَ هوياتٍ بلا حدود. والعدّاداتُ تُحسَب
            // بعد الترشيح لا قبله، وإلا قال «٤٠ رابطاً» وأظهر ثلاثة.
            var query = _branches.FilterByClient(
                _context.ActivationLinks.AsNoTracking()
                    .Where(l => l.AccountType == "client"),
                await _branches.CurrentAsync(), l => l.AccountId);

            if (clientId.HasValue) query = query.Where(l => l.AccountId == clientId.Value);

            // الحالة محسوبةٌ لا مخزّنة («منتهٍ» يتغيّر وحده مع الوقت)، فلا بدّ من
            // حسابها قبل الفلترة بها — والصفحة الأخيرة إذن تُقطع من آخر 500 رابط.
            var rows = await query.OrderByDescending(l => l.Id).Take(500).ToListAsync();

            var now = DateTime.Now;
            var withStatus = rows
                .Select(l => new
                {
                    l.Id, l.AccountId, l.Username, l.Purpose, l.CreatedAt, l.ExpiresAt,
                    l.UsedAt, l.UsedIp, l.RevokedAt, l.CreatedByName, l.Notes,
                    status = AuthSecurityService.StatusOf(l, now)
                })
                .ToList();

            var filtered = string.IsNullOrWhiteSpace(status)
                ? withStatus
                : withStatus.Where(r => r.status == status.Trim().ToLowerInvariant()).ToList();

            var counts = withStatus.GroupBy(r => r.status)
                .ToDictionary(g => g.Key, g => g.Count());

            return Ok(ApiResponse<object>.Ok(new
            {
                items = filtered.Skip(Paging.Offset(page, pageSize)).Take(pageSize).ToList(),
                total = filtered.Count,
                page,
                pageSize,
                counts
            }));
        }

        /// <summary>سحب رابطٍ قبل استخدامه: أُرسل إلى رقمٍ خاطئ أو انتهى الغرض منه.</summary>
        [HttpDelete("activation-links/{linkId:int}")]
        [HasPermission("clients.password.reset")]
        public async Task<IActionResult> RevokeActivationLink(int linkId)
        {
            // المركزُ يُقرأ من السطرِ المخزَّن قبل أي كتابة: السحبُ لا يملك عميلاً في
            // الطلب، ولو حُرّرت البطاقةُ ثم سُحب الرابطُ لأصبح الرفضُ ندماً بعد فوات.
            var owner = await _context.ActivationLinks.AsNoTracking()
                .Where(l => l.Id == linkId)
                .Select(l => (int?)l.AccountId)
                .FirstOrDefaultAsync();
            if (owner == null)
                return BadRequest(ApiResponse<string>.Fail("الرابط غير موجود"));

            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), owner, "رابط التفعيل");

            var link = await _auth.RevokeAsync(linkId);
            if (link == null)
                return BadRequest(ApiResponse<string>.Fail("الرابط غير موجود أو استُهلك أو سُحب من قبل"));

            await _audit.Log("ActivationLinkRevoke", "Client", link.AccountId,
                $"سحب رابط تفعيل #{link.Id} للحساب {link.Username}");

            return Ok(ApiResponse<string>.Ok("", "تم سحب الرابط — لم يعد يفتح شيئاً"));
        }

        private int? ActorId
        {
            get
            {
                var raw = User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                return int.TryParse(raw, out var id) ? id : (int?)null;
            }
        }

        // لا يدَ مُختلَقةً في الدفترِ: «موظف» اسمٌ عامٌّ يقرأُهُ المديرُ فيُصدِّقُ أنَّ
        // إنساناً فعَلَ، والحالُ أنَّ التوكنَ لم يقلْ شيئاً. بلا اسمٍ أصدقُ من بديلٍ.
        private string ActorName => User?.Identity?.Name;

        // ❌ حذف بسيط (من قاعدة البيانات فقط)
        [HttpDelete("{id}")]
        [HasPermission("clients.delete")]
        public async Task<IActionResult> Delete(int id)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            // بلا هذا الحاجز يقع الحذف استثناءً خاماً من MySQL (مفتاح أجنبي بلا cascade)
            // وتُظهر اللوحة «فشل» بلا سبب: من اشترى فاتورةً لا يُحذف بزرّ.
            var blocking = await BlockingRecordsAsync(id);
            if (blocking.Count > 0)
                return BadRequest(ApiResponse<string>.Fail(BlockedMessage(blocking)));

            // فواتير الاشتراك تنتهي بصفتها cascade من العميل، لكن دفعاتها مرتبطة بها
            // بمفتاح NO ACTION — فالحذف العادي يفجّرها من منتصف السلسلة (HTTP 500).
            // الحذف النهائي هو المسار الوحيد الذي يرتّب الكنس، فلا يُترك هنا بلا سبب.
            var subInvoices = await _context.Invoices.AsNoTracking().CountAsync(i => i.ClientId == id);
            var subPayments = await _context.Payments.AsNoTracking().CountAsync(p => p.ClientId == id);
            if (subInvoices > 0 || subPayments > 0)
                return BadRequest(ApiResponse<string>.Fail(
                    $"لا يمكن الحذف العادي: له {subInvoices} فاتورة اشتراك و{subPayments} دفعة، وحذفها يُمحو أثراً مالياً." +
                    " عطّل العميل من بطاقته لإبقاء تاريخه، أو استخدم «حذف نهائي» إن كنت تريد محو اشتراكاته وفواتيره."));

            // حذفُ العميلِ وبطاقَتُهُ حيّةٌ يتركُ بطاقةً لا صاحبَ لها: لا شاشةَ تُمسكُها ولا
            // فاتورةَ تُحصيها، وهيَ تقبلُ الدخولَ حتى يُمحَ سطرُها يدوياً. فالحاجزُ حيثُ تُعلَمُ
            // البطاقةُ، وتنبيهٌ حيثُ لا تُعلَمُ، ولا كتابةَ حيثُ لا سطرَ — فسطرُ Rejectٍ لاسمٍ
            // بلا بطاقةٍ يتيمٌ هو نفسُهُ في radcheck.
            var (cardKnown, cardExists) = await _radius.HasAccountAsync(client.Username);
            if (!cardKnown)
                _logger.LogWarning("حذف {User}: لا تُقرَأُ بطاقةُ RADIUS، فإن كانَ لها سطرٌ بقِيَ مفتوحاً بلا صاحبٍ بعدَ الحذفِ.",
                    client.Username);
            else if (cardExists && !await _radius.DisableUser(client.Username))
                return BadRequest(ApiResponse<string>.Fail(
                    "لم تُغلَقْ بطاقةُ RADIUS لهذا العميلِ، فالحذفُ يتركوها حيّةً لا سبيلَ إلى إقفالِها من اللوحةِ. " +
                    "أصلحْ وصولَ التطبيقِ إلى قاعدةِ RADIUS ثمَّ أعدِ الحذفَ."));

            // فصلُ العميلِ عن دفعةِ الاستيرادِ بدلَ ردِّ الحذفِ: السجلُّ الباقي يشيرُ
            // إلى عميلٍ مذكورٍ فيُوقف تراجعَ الدفعةِ كلِّها، والعميلُ المحذوفُ يبقى
            // «صفّاً مفقوداً» عند أولِ تراجعٍ. الفصلُ يُزيلُ سجلَّهُ ويُخفضُ العدّادَ
            // في الحفظةِ نفسِها التي تحذفُهُ — فتبقى بقيّةُ الدفعةِ قابلةً للتراجعِ.
            var detached = DetachFromAppliedImports(id);
            _context.Clients.Remove(client);
            await _context.SaveChangesAsync();
            await _audit.Log("Delete", "Client", id,
                detached > 0
                    ? $"فُصِلَ عن {detached} سجلِّ استيرادٍ قبلَ الحذفِ وبقيتِ الدفعةُ قابلةً للتراجعِ عن سواه"
                    : null);

            return Ok(ApiResponse<string>.Ok("تم حذف العميل بنجاح"));
        }

        /// <summary>
        /// يُزيلُ سجلَّ هذا العميلِ من دفعاتِ الاستيرادِ المطبَّقةِ ويُخفضُ عدّادَ كلِّ
        /// دفعةٍ بعددِ سجلاتِها المفصولة. التغييرُ في الكيانِ لا يُحفَظُ هنا: الحذفُ
        /// الذي يستدعيهِ يحفظُ الاثنينِ في معاملةٍ واحدةٍ فلا يبقى فصلٌ بلا حذفٍ.
        /// </summary>
        private int DetachFromAppliedImports(int clientId)
        {
            var records = _context.SubscriberImportRecords
                .Include(r => r.Batch)
                .Where(r => r.ClientId == clientId && r.Batch.Status == "Applied")
                .ToList();
            if (records.Count == 0) return 0;

            foreach (var group in records.GroupBy(r => r.Batch))
                group.Key.RecordCount = Math.Max(0, group.Key.RecordCount - group.Count());

            _context.SubscriberImportRecords.RemoveRange(records);
            return records.Count;
        }

        /// <summary>
        /// ما يمنع حذف العميل: صفوف مرتبطة به بمفتاح أجنبي بلا cascade، وحذفها يعني
        /// محو أثر محاسبي أو أصول مسجّلة باسمه. ثلاثة عدّات، لا كنس جداول.
        /// </summary>
        private async Task<List<string>> BlockingRecordsAsync(int clientId)
        {
            var blocks = new List<string>();

            var invoices = await _context.SalesInvoices.AsNoTracking().CountAsync(i => i.ClientId == clientId);
            if (invoices > 0) blocks.Add($"{invoices} فاتورة بيع");

            var sales = await _context.Sales.AsNoTracking().CountAsync(s => s.ClientId == clientId);
            if (sales > 0) blocks.Add($"{sales} حركة بيع");

            var cpes = await _context.SubscriberCpes.AsNoTracking().CountAsync(c => c.ClientId == clientId);
            if (cpes > 0) blocks.Add($"{cpes} جهاز CPE مسجّل");

            return blocks;
        }

        private static string BlockedMessage(List<string> blocking) =>
            "لا يمكن حذف العميل: له " + string.Join("، ", blocking) +
            " وحذفها يُمحو أثراً محاسبياً أو أصولاً مسجّلة باسمه —" +
            " عطّل العميل من بطاقته بدل الحذف، أو صفيّ فواتير البيع وأجهزة CPE لديه أولاً";

        // 🗑️ حذف نهائي (من النظام + RADIUS + كل السجلات المرتبطة)
        [HttpDelete("{id}/permanent")]
        // الحذفُ النهائيُّ من RADIUS كانَ «Admin» نصّاً، ولا دورَ في الكتالوجِ يملِكُ
        // «clients.delete.permanent»: البابُ كما كانَ للإدارةِ وحدَها، والرمزُ يُمنحُ
        // لاحقاً بيدِ المالكِ لا بتوسيعِ القائمةِ.
        [HasPermission("clients.delete.permanent")]
        public async Task<IActionResult> DeletePermanent(int id)
        {
            var (client, outsideScope) = await ScopedClientAsync(id);
            if (outsideScope != null) return outsideScope;

            // الفحص قبل لمس RADIUS: الحذف النهائي لا رجعة فيه، والرفض يجب أن يسبق أي أثر
            var blockingRows = await BlockingRecordsAsync(id);
            if (blockingRows.Count > 0)
            {
                await _audit.LogSecurity("DeletePermanent", "Denied",
                    $"حذف نهائي مرفوض للعميل {client.Username}: {string.Join("، ", blockingRows)}", "Client", id);
                return BadRequest(ApiResponse<string>.Fail(BlockedMessage(blockingRows)));
            }

            var username = client.Username;

            using var transaction = await _context.Database.BeginTransactionAsync();
            // بطاقةُ RADIUS تُمحى على اتصالٍ آخرَ لا في هذهِ المعاملةِ، فليسَ لكلِّ
            // فشلٍ «إلغاءٌ» واحدٌ: إن كانت قد مَحَت قبلَ أن يسقطَ الحذفُ عادَ الصفُّ
            // من الجدولِ وبقيتِ البطاقةُ ذاهبةً، والرسالةُ يجبُ أن تقولَ هذا لا أكثر.
            var radiusGone = false;
            try
            {
                // 1. حذف من RADIUS نهائياً
                var radiusDeleted = await _radius.DeleteUser(username);
                radiusGone = radiusDeleted;
                // الصفُّ من Clients والسطرُ من radcheck لا يمشيانِ في معاملةٍ واحدةٍ (اتصالانِ)،
                // فالباقُ منهما إن نجحَ الأولُ وحدهُ بطاقةٌ مفتوحةٌ بلا صاحبٍ: تدخلُ الشبكةَ،
                // لا شاشةَ تُمسكُها ولا فاتورةَ تُحصيها، وتُعدُّها §9 يتيماءً فشلاً.
                if (!radiusDeleted)
                {
                    await transaction.RollbackAsync();
                    await _audit.LogSecurity("DeletePermanent", "Denied",
                        $"حذف نهائي موقوف للعميل {username}: لم تُمحَ بطاقتُهُ من RADIUS، فأُلغيَ الحذفُ كلُّهُ.", "Client", id);
                    return BadRequest(ApiResponse<string>.Fail(
                        "لم تُمحَ بطاقةُ RADIUS لهذا العميل، فأُلغيَ الحذفُ كلُّه — حذفُ الصفِّ وإبقاءُ السطرِ " +
                        "يتركانِ بطاقةً حيّةً لا سبيلَ إلى إقفالِها من اللوحةِ. أصلحْ وصولَ التطبيقِ إلى قاعدةِ RADIUS ثمَّ أعدِ الحذفَ."));
                }

                // 2. حذف كل السجلات المرتبطة (حسب ترتيب الاعتماديات)
                var payments = _context.Payments.Where(p => p.ClientId == id);
                _context.Payments.RemoveRange(payments);

                var invoices = _context.Invoices.Where(i => i.ClientId == id);
                _context.Invoices.RemoveRange(invoices);

                var subscriptions = _context.Subscriptions.Where(s => s.ClientId == id);
                _context.Subscriptions.RemoveRange(subscriptions);

                // إذا كان لديك جداول أخرى مرتبطة (Tickets / Devices) أضفها هنا:
                // var tickets = _context.Tickets.Where(t => t.ClientId == id);
                // _context.Tickets.RemoveRange(tickets);

                // 3. فصل العميل عن دفعة الاستيراد ثم حذفه — الاثنان في حفظةٍ واحدةٍ
                // داخل المعاملة: فصلٌ بلا حذفٍ يُبقي الدفعةَ ناقصةً، وحذفٌ بلا فصلٍ
                // يُوقف تراجعَها كلَّها بسبب عميلٍ واحدٍ اختفى.
                var detached = DetachFromAppliedImports(id);

                _context.Clients.Remove(client);
                await _context.SaveChangesAsync();

                await transaction.CommitAsync();
                await _audit.Log("DeletePermanent", "Client", id,
                    detached > 0
                        ? $"فُصِلَ عن {detached} سجلِّ استيرادٍ قبلَ الحذفِ وبقيتِ الدفعةُ قابلةً للتراجعِ عن سواه"
                        : null);

                return Ok(ApiResponse<object>.Ok(new
                {
                    message = "تم حذف العميل نهائياً من النظام وRADIUS",
                    radiusDeleted
                }));
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                // نص MySQL الخام يحمل أسماء جداول وأعمدة — لا يُعرض في اللوحةِ، ولا يُمحى
                // في stdout: فالسجلُّ هو الشاهدُ الوحيدُ لمن يأتي بعدَ ساعاتٍ من العطلِ.
                _logger.LogError(ex, "DeletePermanent client {Id}: أُلغيَ الحذفُ النهائيُّ بعدَ خطواتٍ نُفِّذَت.", id);
                if (radiusGone)
                {
                    await _audit.LogSecurity("DeletePermanent", "Warning",
                        $"حذف نهائي أُرجِعت صفوفُهُ للعميل {username}، وبطاقتُهُ في RADIUS مُمحوضةٌ — إعادةُ بناءِها بتعيينِ كلمةِ مرورٍ جديدةٍ.",
                        "Client", id);
                    return BadRequest(ApiResponse<string>.Fail(
                        "تعذّر الحذف النهائي، فأُرجِعت صفوفُ العميلِ إلى النظامِ — لكنَّ بطاقةَ RADIUS تُمحى على اتصالٍ " +
                        "آخرَ لا يلغى، وهي الآن مُمحوضةٌ. العميلُ باقٍ في اللوحةِ ولا يدخلُ الشبكةَ: عيّنْ كلمةَ مرورِهِ " +
                        "من بطاقتِهِ لتُبنى البطاقةُ من جديدٍ، ثمَّ أعدِ الحذفَ."));
                }
                return BadRequest(ApiResponse<string>.Fail(
                    "تعذّر الحذف النهائي، وأُلغي كل ما نُفِّذ منه لا غيرُ — لا شيءَ مُمحى في RADIUS. أبلغِ المديرَ برسمةِ الصفحةِ."));
            }
        }

        /// <summary>
        /// فصلُ جلسةِ العميل مع حالتِها. «صوابٌ/خطأٌ» القديمةُ كانتْ تجمعُ ثلاثَ حقائقَ في
        /// واحدةٍ: لا جلسةَ، أو جلسةٌ بقيتْ لم تُقفَلْ، أو راوترٌ لم يُجِبْ — والثالثةُ ليستْ
        /// «خارجٌ»، والثانيةُ تُبقي صاحبَها على حدِّهِ القديمِ وهو يظنُّ أنَّ اللوحةَ عدَّلَتْهُ.
        /// </summary>
        private async Task<PppSessionState> KickClientSession(Client client, string username = null)
        {
            var target = !string.IsNullOrWhiteSpace(username) ? username : client?.Username;
            if (client == null || string.IsNullOrWhiteSpace(target))
                return PppSessionState.None;
            try
            {
                var fromAssigned = PppSessionState.None;
                if (client.MikroTikServerId.HasValue && client.MikroTikServerId.Value > 0)
                {
                    fromAssigned = await _mikroTik.KickActiveUserByDeviceIdAndCheck(
                        target,
                        client.MikroTikServerId.Value);
                    if (fromAssigned == PppSessionState.Dropped)
                        return PppSessionState.Dropped;
                }

                // العميل القديم أو ذو الربط الخاطئ: حدّد جلسة PPP أولاً ثم افصلها
                // من الراوتر الذي توجد عليه، بدلاً من افتراض الراوتر الافتراضي.
                var across = await _mikroTik.KickActiveUserAcrossDevicesAndCheck(target);
                if (across == PppSessionState.Dropped)
                    return PppSessionState.Dropped;

                // بقيةُ الراوتراتِ لا تمحو ما رُئِيَ على المرتبطِ: جلسةٌ بقيتْ هناك
                // تُعدُّ باقيةً، وراوترٌ لم يُجِبْ يبقى «لا ندري» لا «لا جلسةَ».
                return fromAssigned == PppSessionState.Survived || across == PppSessionState.Survived
                    ? PppSessionState.Survived
                    : fromAssigned == PppSessionState.Unknown || across == PppSessionState.Unknown
                        ? PppSessionState.Unknown
                        : PppSessionState.None;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "فصلُ جلسةِ {User}: لم تُقرَأْ قائمةُ الجلساتِ من الراوترِ", target);
                return PppSessionState.Unknown;
            }
        }

        /// <summary>
        /// ذيلُ الجملةِ التي تقرأُها الشاشةُ بعدَ فصلٍ مُفترَضٍ: مايكروتيك لا يمسُّ جلسةً
        /// حيّةً بتعطيلٍ في radcheck ولا بتغييرِ حدٍّ، فـ«فُصلت» قولٌ يحتاج دليلاً.
        /// </summary>
        internal static string SessionClause(PppSessionState session) => session switch
        {
            PppSessionState.Dropped => "وفُصلت الجلسةُ الحيّةُ",
            PppSessionState.Survived =>
                "لكنَّ جلسةَهُ الحيّةَ باقيةٌ لم تُفصلْ: الراوترُ لا يقطعُ اتصالاً حياً " +
                "فأعِدِ الفصلَ من شاشةِ الجلساتِ وإلا بقِيَ على حدِّه القديمِ",
            PppSessionState.Unknown =>
                "ولم تُقرَأْ قائمةُ الجلساتِ من الراوترِ — لا تَعُدَّه خارجاً قبلَ أن تتحققَ من اتصالِهِ",
            _ => "ولا جلسةَ حيّةً له على الراوترِ",
        };

        /// <summary>
        /// «غيرُ متصلٍ» ليستْ حقيقةً تُقرأُ من قاعدةٍ، بل نتيجةُ سؤالٍ لم يُطرَحْ أحياناً:
        /// راوترٌ صامتٌ وradacctٌ مقفولٌ معاً لا يعطيانِ دليلاً على خروجٍ، فالشاشةُ التي
        /// تُسمّي ذلك «خارجٌ» تكذبُ على الموظفِ الذي يمشي إلى البرجِ بسببِها.
        /// </summary>
        internal static string OnlineSentence(bool isOnline, bool routerChecked, bool accountingChecked)
        {
            if (isOnline)
                return "جلسةٌ حيّةٌ مقروءةٌ من الراوترِ";
            if (routerChecked || accountingChecked)
                return "لا جلسةَ في القناةِ التي قُرِئَتْ"
                    + (routerChecked ? " (الراوترُ قالَ قائمةً فارغةً)" : " (radacct لم يورِدْ اتصالاً قائماً)");
            return "لم تُقرَأْ قناةٌ: لا قائمةُ جلساتٍ من راوترٍ ولا radacct — " +
                "فـ«غيرُ متصلٍ» قولٌ بلا دليلٍ، قد يكونُ داخلًا وأجهزتُنا صامتةٌ";
        }

        /// <summary>جلب النشطين من راوتر العميل أو كل الأجهزة عند الحاجة.</summary>
        private async Task<MikroTikActiveUsersSnapshot> GetActiveSnapshotForClient(Client client)
        {
            // تُستخدم خصائص MikroTikDeviceId في ActiveUser لاختيار الراوتر
            // للعمليات اللاحقة؛ وتُعاد القائمة الكاملة لاكتشاف العملاء القدامى
            // أو ذوي الربط المخزّن الخاطئ. اللقطةُ نفسها تحملُ «مَن أُجيبَ منهُ»،
            // فبلاها تصبحُ القائمةُ الفارغةُ برهاناً على الخروجِ لا على الصمتِ.
            return await _mikroTik.GetCachedActiveUsersSnapshotAsync();
        }

    }
}