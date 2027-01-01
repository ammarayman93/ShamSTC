using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ISPSystem.Services
{
    /// <summary>
    /// مِن أين جاءَ هذا النطاق؟ أربعُ حالاتٍ لا حالتانِ «مفتوحةٌ ومغلقةٌ»:
    /// <list type="bullet">
    /// <item><b>System</b> — لا طلبَ الجاري: مؤقّتٌ، ترقيةُ قاعدةٍ، سكريبتٌ. المحاورُ
    /// مفتوحةٌ وإلا ماتَ الجامعُ وهو يسألُ عن كلِّ المراكز، والفاعلُ يبقى null لأنَّ
    /// العملَ لم تنفّذْهُ يدُ إنسانٍ.</item>
    /// <item><b>Staff</b> — توكنُ موظفٍ بمعرّفٍ مقروءٍ: النطاقُ من صفِّ الموظفِ لا منَ
    /// الورقةِ، والفاعلُ هو هو.</item>
    /// <item><b>Portal</b> — توكنُ بوابةِ عميلٍ: صاحبُهُ محدودٌ بحسابِه، فليس موظفاً ولا
    /// يُقرأُ له دفترٌ.</item>
    /// <item><b>Anonymous</b> — طلبٌ داخلَ سياقِ عملٍ بلا هويّةِ موظفٍ أصلاً (لا متصفّحَ
    /// مُصادقاً عليه، أو توكنٌ لا معرّفَ فيه). هذهِ الحالةُ هي الفجوةُ التي كانت تُحسَبُ
    /// «نظاماً» فتُفتَحُ لها الأقسامُ كلها.</item>
    /// </list>
    /// </summary>
    public enum ScopeOrigin
    {
        System,
        Staff,
        Portal,
        Anonymous
    }

    /// <summary>
    /// نطاق فروعٍ يراه موظّفٌ واحد. يُحسَب مرةً واحدة عند أول طلب ثم يُخبَّأ كالصلاحيات.
    /// </summary>
    public class BranchScope
    {
        /// <summary>المالك أو موظّف «All»: يرى كل المراكز ولا يُفصَّل على واحد.</summary>
        public bool Unrestricted { get; set; }

        /// <summary>المراكز المسموحة — الفرع الأمّ + المفوَّض. فارغة حين Unrestricted.</summary>
        public List<int> BranchIds { get; set; } = new();

        /// <summary>فرع الموظّف نفسه: الافتراضي لوسم مستنداته عند التفويض الواسع.</summary>
        public int? HomeBranchId { get; set; }

        public int? UserId { get; set; }
        public string Username { get; set; }
        public string Role { get; set; }

        /// <summary>
        /// مصدرُ النطاقِ: بلا هذا الوسمِ يتساوى «عاملٌ في الخلفيةِ لا سؤالَ له» و«طلبٌ
        /// موظفُهُ مجهولٌ»، فيُفتَحُ ما يجبُ أن يُغلَق. الوسمُ لا يمسُّ محورَ المراكزِ
        /// ليُبقيَ كلَّ بابٍ يعملُ كما كان، بل يمنحُ محورَ الفاعلِ سبباً لا فراغاً.
        /// </summary>
        public ScopeOrigin Origin { get; set; } = ScopeOrigin.System;

        /// <summary>
        /// هل يُسمَحُ لهذا السياقِ أن يسألَ دفاترَ الموظفينَ (الفواتيرُ والدفعاتُ
        /// والاشتراكاتُ)؟ النظامُ والموظفُ نعم، والبوابةَ والمجهولُ لا. هو القرارُ نفسه
        /// الذي يسألُهُ «ActorScopeService» عندَ بابٍ بلا هويّةِ موظفٍ، فلا يُنقَشُ
        /// الشرطُ في موضعينِ لينفصلَ أحدهما عنِ الآخرِ عندَ حالةٍ خامسةٍ.
        /// </summary>
        public bool StaffAxisAllowed =>
            Origin == ScopeOrigin.System || Origin == ScopeOrigin.Staff;

        /// <summary>
        /// لا مركز له على الإطلاق: موظّفٌ مُقيَّد ولم يُسند إليه فرع بعد.
        /// الفرق عن Unrestricted حياةٌ أو موت — هذا يرى صفراً في كل قائمة، فإما أن
        /// يُسند إليه فرع أو يُترك All، ولا يجوز أن يمرّ كأنه «كل المراكز الفارغة».
        /// </summary>
        public bool Empty => !Unrestricted && BranchIds.Count == 0;

        public bool Sees(int? branchId) =>
            Unrestricted || (branchId.HasValue && BranchIds.Contains(branchId.Value));

        /// <summary>
        /// الفرع الذي تُفتَح عليه الواجهة: لا شيء حين يرى الكل (فلترةٌ اختيارية)،
        /// وفرعه الوحيد حين لا يملك إلا واحداً (لا معنى لمنتقي بخيارٍ واحد).
        /// </summary>
        public int? DefaultBranchId =>
            Unrestricted ? null : (HomeBranchId ?? (BranchIds.Count == 1 ? BranchIds[0] : (int?)null));
    }

    /// <summary>
    /// نطاق البيانات لكل مركز: من يرى ماذا، وأي فرعٍ توضع على مستند جديد.
    ///
    /// لِمَ طبقةٌ مستقلة لا شرطٌ في كل كنترولر؟ لأن السؤال واحد («هل هذا الصف لي؟»)
    /// ويجيب عنه أشكال مختلفة: عميلٌ له فرع، وفاتورة بيع لها فرع، وصندوق له فرع،
    /// وفاتورةُ اشتراك لا فرع لها بل فرع عميلها. الطبقة تحفظ القاعدة واحدة، والكنترولر
    /// يختار العمود.
    ///
    /// القاعدة التي لا تُستنتج من الكود: <b>Unrestricted هو الوضع الافتراضي</b>.
    /// قاعدةٌ قائمة فيها عشرون موظّفاً بلا إسناد فرع لو فُسّر الفراغ على أنه «لا مراكز»
    /// لأصبحت كل قوائمهم فارغة بعد الترقية، ولبدت المنصة معطلة لا مُعاد تنظيمها.
    /// التقييد إذن قرارٌ صريح لكل موظّف على حدة، لا حالة افتراضية.
    /// </summary>
    public class BranchScopeService
    {
        private readonly AppDbContext _context;
        private readonly IMemoryCache _cache;
        private readonly IHttpContextAccessor _http;
        private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

        public BranchScopeService(AppDbContext context, IMemoryCache cache, IHttpContextAccessor http)
        {
            _context = context;
            _cache = cache;
            _http = http;
        }

        /// <summary>نفس مفتاح تخزين PermissionService: تعديل مستخدم يُسقط الاثنين معاً.</summary>
        public static string CacheKey(int userId) => $"branch:user:{userId}";

        public static string RoleOf(ClaimsPrincipal user) => user?.FindFirst(ClaimTypes.Role)?.Value;

        public static int? UserIdOf(ClaimsPrincipal user)
        {
            // توكن العميل يحمل NameIdentifier = معرّف العميل: لا يُقرأ هنا أبداً،
            // فبوابة العميل محدودةٌ بعميلٍ واحد أصلاً ولا فروع لها.
            var type = user?.FindFirst("Type")?.Value;
            if (string.Equals(type, "client", StringComparison.OrdinalIgnoreCase)) return null;
            var v = user?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            return int.TryParse(v, out var id) ? id : (int?)null;
        }

        public async Task<BranchScope> ResolveAsync(ClaimsPrincipal principal)
        {
            var id = UserIdOf(principal);
            var role = principal?.FindFirst(ClaimTypes.Role)?.Value;
            // الورقةُ هي التي تُخبِرُ عن صاحبِها: توكنُ البوابةِ يحملُ Type=client،
            // ومَن لا معرّفَ موظفٍ فيه ولا صفةَ عميلٍ يبقى مجهولاً لا نظاماً.
            var origin = id != null ? ScopeOrigin.Staff
                : IsClientToken(principal) ? ScopeOrigin.Portal
                : ScopeOrigin.Anonymous;
            return await ResolveAsync(id, role, origin);
        }

        public static bool IsClientToken(ClaimsPrincipal principal) =>
            string.Equals(principal?.FindFirst("Type")?.Value, "client",
                StringComparison.OrdinalIgnoreCase);

        public Task<BranchScope> ResolveAsync(int? userId, string role) =>
            ResolveAsync(userId, role, userId == null ? ScopeOrigin.System : ScopeOrigin.Staff);

        public async Task<BranchScope> ResolveAsync(int? userId, string role, ScopeOrigin origin)
        {
            var scope = new BranchScope { UserId = userId, Role = role, Origin = origin };
            if (userId == null)
            {
                // بلا هويّةِ موظفٍ: المراكزُ مفتوحةٌ كما كانت (بابُ البوابةِ لا يُسألُ عن
                // فروعٍ، والسياقُ النظاميُّ يسألُ كلها)، لكنَّ الوسمَ يبقى في اليدِ فلا
                // يقرأَ مجهولٌ دفترَ الفواتيرِ لأنَّ سؤالَهُ لم يحملْ رقماً.
                scope.Unrestricted = true;
                return scope;
            }

            if (PermissionService.IsAdminRole(role))
            {
                scope.Unrestricted = true;
                var home = await _context.Users.Where(u => u.Id == userId)
                    .Select(u => u.BranchId).FirstOrDefaultAsync();
                scope.HomeBranchId = home;
                return scope;
            }

            if (_cache.TryGetValue(CacheKey(userId.Value), out BranchScope cached))
                return cached;

            var user = await _context.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.Username, u.BranchId, u.BranchScope, u.Role })
                .FirstOrDefaultAsync();

            if (user == null)
            {
                scope.Unrestricted = true;
                return scope;
            }

            scope.Username = user.Username;
            scope.Role = user.Role ?? role;

            // «All» هي الحالة القديمة: صفٌّ بلا قيمة أو قيمةٌ غير معروفة = غير مُقيَّد.
            // التقييد كلمة صريحة يضعها المدير، لا نتيجة تخمين على NULL.
            if (!string.Equals((user.BranchScope ?? "All").Trim(), "Assigned",
                    StringComparison.OrdinalIgnoreCase))
            {
                scope.Unrestricted = true;
                scope.HomeBranchId = user.BranchId;
                _cache.Set(CacheKey(userId.Value), scope, CacheDuration);
                return scope;
            }

            var extra = await _context.UserBranchAccesses.AsNoTracking()
                .Where(a => a.UserId == userId)
                .Select(a => a.BranchId)
                .ToListAsync();

            var ids = new HashSet<int>(extra);
            if (user.BranchId.HasValue) ids.Add(user.BranchId.Value);

            scope.Unrestricted = false;
            scope.HomeBranchId = user.BranchId;
            scope.BranchIds = ids.OrderBy(x => x).ToList();

            _cache.Set(CacheKey(userId.Value), scope, CacheDuration);
            return scope;
        }

        public void Invalidate(int userId) => _cache.Remove(CacheKey(userId));

        /// <summary>
        /// نطاق الطلب الجاري، للخدمات التي لا تمرّر مستخدماً في توقيعاتها.
        /// بلا HttpContext (عاملٌ في الخلفية، ترقية قاعدة، سكريبت) النطاق مفتوح:
        /// ExpirationService يجب أن يجدّد كل المراكز لا مركزاً واحداً، فـ«لا طلب = لا
        /// تقييد» هو السلوك الصحيح لا ثغرة فيه.
        ///
        /// أمّا الطلبُ الذي لم يُصادَقْ على صاحِبِهِ فليس «لا طلب»: السياقُ هنا سياقُ
        /// HTTP، فلا يُعرَّفُ غيابُ الموظفِ فيه على أنه عاملٌ موثوق. المراكزُ تبقى كما
        /// كانت لألّا تنقلبَ بوابةٌ بعدَ الترقية، ويُدَّخَرُ الوسمُ ليُرفَضَ على محورِ
        /// الفاعلِ رفضاً صريحاً بدلَ أن يُفتَحَ افتراضاً.
        /// </summary>
        public async Task<BranchScope> CurrentAsync()
        {
            var ctx = _http?.HttpContext;
            if (ctx == null)
                return new BranchScope { Unrestricted = true, Origin = ScopeOrigin.System };
            if (ctx.User?.Identity?.IsAuthenticated != true)
                return new BranchScope { Unrestricted = true, Origin = ScopeOrigin.Anonymous };
            return await ResolveAsync(ctx.User);
        }

        /// <summary>معرّف الموظّف الجاري — للوسم وaudit دون إعادة قراءة التوكن.</summary>
        public int? CurrentUserId() => UserIdOf(_http?.HttpContext?.User);

        // ==================== القراءة ====================

        /// <summary>
        /// حصر استعلامٍ على مراكز النطاق. الصفوف بلا فرع (null) لا تظهر لموظّفٍ مُقيَّد:
        /// «عميلٌ بلا مركز» مسؤوليته على المالك لا على أول من يفتح القائمة.
        /// </summary>
        public IQueryable<T> Filter<T>(IQueryable<T> query, BranchScope scope,
            Expression<Func<T, int?>> branchSelector)
        {
            if (scope == null || scope.Unrestricted) return query;
            var ids = scope.BranchIds;
            if (ids.Count == 0) return query.Where(e => false);
            return query.Where(AndNotNull(branchSelector, ids));
        }

        /// <summary>
        /// الفرع الذي اختاره الموظّف من واجهة المالك، محقَّقاً منه. عند Unrestricted
        /// تكون الفلترة اختيارية؛ وعند المُقيَّد طلبُ فرعٍ خارج نطاقه يُرفض 403 لا
        /// يُرد بقائمة فارغة، لأن القائمة الفارغة توحي بأن السجل غير موجود.
        /// </summary>
        public IActionResult Deny(BranchScope scope, int? branchId, string what = "هذا الفرع")
        {
            // null = لم يُطلب فلترٌ أصلاً، لا «طلب مركزاً غير موجود». رفضُها كان
            // يُسقط قائمة السندات كلها لموظّفٍ مُسند يفتح الشاشة بلا اختيار فرع.
            if (branchId == null || scope == null || scope.Sees(branchId)) return null;
            return new ObjectResult(new
            {
                success = false,
                message = $"«{what}» خارج مراكزك المصرّح بها",
                allowed = scope.BranchIds
            }) { StatusCode = 403 };
        }

        // ==================== الوسم ====================

        /// <summary>
        /// أي فرعٍ يُختم به مستندٌ جديد. الترتيب مقصود: ما طلبه المستخدم صراحةً أولاً
        /// (يتحقق من النطاق)، ثم أثرُ ما يرتبط به المستند أصلاً (عميل/صندوق/مستودع)،
        /// ثم فرع الموظّف نفسه. الأخير هو ما يجعل «بيع نقدي سريع» في مركزٍ عملاً
        /// للمركز دون أن يُجبر النافذة على سؤالٍ لم يعد يحتاجه.
        /// </summary>
        public async Task<int?> StampAsync(BranchScope scope, int? requested = null,
            int? clientId = null, int? cashBoxId = null, int? warehouseId = null)
        {
            if (requested.HasValue)
            {
                if (!scope.Sees(requested))
                    throw new BranchScopeException($"الفرع «{requested}» خارج مراكزك المصرّح بها");
                return requested;
            }

            if (clientId.HasValue)
            {
                var b = await _context.Clients.Where(c => c.Id == clientId)
                    .Select(c => c.BranchId).FirstOrDefaultAsync();
                if (b.HasValue)
                {
                    if (!scope.Sees(b))
                        throw new BranchScopeException("هذا العميل ليس ضمن مراكزك");
                    return b;
                }
            }

            if (cashBoxId.HasValue)
            {
                var b = await _context.CashBoxes.Where(x => x.Id == cashBoxId)
                    .Select(x => x.BranchId).FirstOrDefaultAsync();
                if (b.HasValue)
                {
                    if (!scope.Sees(b))
                        throw new BranchScopeException("هذا الصندوق ليس ضمن مراكزك");
                    return b;
                }
            }

            if (warehouseId.HasValue)
            {
                var b = await _context.Warehouses.Where(w => w.Id == warehouseId)
                    .Select(w => w.BranchId).FirstOrDefaultAsync();
                if (b.HasValue)
                    return b;
            }

            if (scope.Unrestricted) return null;

            var home = scope.HomeBranchId ?? (scope.BranchIds.Count == 1 ? scope.BranchIds[0] : (int?)null);
            // المُقيَّد لا يختم بلا مركز: مستندٌ بلا ختمٍ لا يراه صاحبه بعد لحظات في
            // قائمته (التصفية تُخفي null)، فيبدو أنه لم يُحفظ أصلاً. الرفض هنا يقع
            // قبل تحرك أي مبلغ، لا بعد الالتزام حين لا يعود يُستدرك.
            if (home == null)
                throw new BranchScopeException(scope.BranchIds.Count == 0
                    ? "لا مركز مُسند إليك — اطلب من المدير إسنادك إلى مركز قبل تسجيل المستند"
                    : "مراكزك متعددة ولا مركز افتراضي لك — حدّد المركز في المستند");
            return home;
        }

        /// <summary>
        /// الرفّ الذي يُصرف منه أو إليه. ما طلبه الموظّف يُقبل إن كان رفَّ مركزه أو رفّاً
        /// مشتركاً لم يُقسَّم بعد؛ وبلا طلبٍ يُختار رفّ المركز إن كان له واحد. الحجبُ
        /// المطلق كان يُغلق الرفوف جميعاً قبل أن يملك المركز رفّه الخاصّ، فتبدو المنصة
        /// معطّلةً لا مُعاد تنظيمها — التقسيم يُفتح مع #117.
        /// بلا رفّ للمركز يُترك null (الرفّ الرئيسي) — الترميز يبقى على الفاتورة، والمخزون
        /// لم يُقسَّم بعدُ بين المراكز.
        /// </summary>
        public async Task<int?> PickWarehouseAsync(BranchScope scope, int? requested, int? branchId)
        {
            if (requested.HasValue && requested.Value > 0)
            {
                var wh = await _context.Warehouses.AsNoTracking()
                    .Where(w => w.Id == requested)
                    .Select(w => new { w.BranchId, w.Name, w.IsActive })
                    .FirstOrDefaultAsync();
                if (wh == null)
                    throw new BranchScopeException("المستودع المطلوب غير موجود");
                if (!wh.IsActive)
                    throw new BranchScopeException($"المستودع «{wh.Name}» معطّل");
                // SeesAsset لا Sees: الرفّ الذي لا مركز له هو رفّ الشركة كلّه، والمُقيَّد
                // بلا رفٍّ خاصٍّ يصرف من المشترك لا أنه يتعطّل.
                if (!SeesAsset(scope, wh.BranchId))
                    throw new BranchScopeException($"المستودع «{wh.Name}» ليس ضمن مراكزك");
                return requested;
            }

            if (scope == null || scope.Unrestricted || branchId == null) return null;

            return await _context.Warehouses.AsNoTracking()
                .Where(w => w.BranchId == branchId && w.IsActive)
                .OrderByDescending(w => w.IsMain)
                .Select(w => (int?)w.Id)
                .FirstOrDefaultAsync();
        }

        /// <summary>
        /// التحقق من مستندٍ موجود قبل تعديله أو حذفه. يفصل عن StampAsync لأن الحذف
        /// لا يملك فرعاً في الطلب: المصدر هنا هو الفرع المخزَّن لا ما يقوله العميل.
        /// </summary>
        public void EnsureVisible(BranchScope scope, int? branchId, string what = "السجل")
        {
            if (scope != null && !scope.Sees(branchId))
                throw new BranchScopeException($"{what} خارج مراكزك المصرّح بها");
        }

        /// <summary>
        /// فلترٌ اختياري في طلب قراءة: لا قيمة = لا تضييق، وقيمةٌ خارج النطاق = رفضٌ
        /// لا قائمةٌ فارغة (الفراغ يوحي «لا وجود» بينما الحقيقة «لا إذن»). يفصل عن
        /// EnsureVisible لأن هذا يفحص ما طلبه الموظّف وذاك يفحص ما تخفيه الصفحة.
        /// </summary>
        public void EnsureFilter(BranchScope scope, int? branchId, string what = "هذا الفرع")
        {
            if (branchId.HasValue && scope != null && !scope.Sees(branchId))
                throw new BranchScopeException($"«{what}» خارج مراكزك المصرّح بها");
        }

        /// <summary>
        /// معرّفات العملاء داخل نطاق المُقيَّد (وكل العملاء لغيره). تُترك IQueryable لا
        /// قائمةَ أرقام: «IN (SELECT …)» تترجمةُ MySQL، وألفا معرّفٍ ممدودان في نصّ
        /// الاستعلام يُلغيان استخدام الخطة ويُبطئان كل صفحة.
        /// </summary>
        public IQueryable<int> ScopedClientIds(BranchScope scope)
        {
            var q = _context.Clients.AsNoTracking();
            if (scope != null && !scope.Unrestricted)
            {
                var ids = scope.BranchIds;
                q = q.Where(c => c.BranchId != null && ids.Contains(c.BranchId.Value));
            }
            return q.Select(c => c.Id);
        }

        /// <summary>
        /// حصر جدولٍ لا يملك فرعاً بل فرعَ عميلِه (فواتير الاشتراك، التحصيلات،
        /// التذاكر، الاشتراكات). البنية EXISTS مترابطة لا قيمٌ مضمّنة، فتبقى الصفحات
        /// مفهرَسة. الصف بلا عميل (ClientId = 0 أو عميلٌ حُذف) خارج نطاق المُقيَّد:
        /// «سندٌ بلا صاحب» مسألةُ مُسجِّله لا حقّ أول موظف يفتح القائمة.
        /// <paramref name="branchId"/> تضييقٌ فوق النطاق (فلتر الواجهة)، لا توسيع له.
        /// </summary>
        public IQueryable<T> FilterByClient<T>(IQueryable<T> query, BranchScope scope,
            Expression<Func<T, int>> clientSelector, int? branchId = null)
        {
            // اصطلاحُ الواجهة: فرعٌ برقم صفر = «بلا مركز». السجلُّ الذي لا مالكَ له يجب
            // أن يُرى ويُتابَع، لا أن يختفي لأن المنتقي لا يملك خياراً له. والمُقيَّدُ لا
            // يملكه أصلاً — يُجاب بالرفضِ في الأعلى لا بقائمةٍ فارغة هنا.
            if (branchId == 0 && scope != null && !scope.Unrestricted) return query.Where(e => false);

            // الفروع لا الأسماء: العميل المُسند هو صاحب المركز، وحذف العميل لا يمحو
            // تاريخ مركزه.
            if (branchId == 0)
            {
                var homeless = _context.Clients.AsNoTracking().Where(c => c.BranchId == null);
                return WhereClientExists(query, clientSelector, homeless);
            }

            var branches = branchId.HasValue
                ? new List<int> { branchId.Value }
                : (scope == null || scope.Unrestricted ? null : scope.BranchIds);
            if (branches == null) return query;

            var clients = _context.Clients.AsNoTracking();
            clients = branches.Count == 0
                ? clients.Where(c => false)
                : clients.Where(c => c.BranchId != null && branches.Contains(c.BranchId.Value));

            return WhereClientExists(query, clientSelector, clients);
        }

        private static IQueryable<T> WhereClientExists<T>(IQueryable<T> query,
            Expression<Func<T, int>> clientSelector, IQueryable<Client> clients)
        {
            var outer = clientSelector.Parameters[0];
            var c = Expression.Parameter(typeof(Client), "c");
            var inner = Expression.Lambda<Func<Client, bool>>(
                Expression.Equal(Expression.Property(c, nameof(Client.Id)), clientSelector.Body),
                c);

            var exists = Expression.Call(typeof(Queryable), "Any", new[] { typeof(Client) },
                clients.Expression, Expression.Quote(inner));

            return query.Where(Expression.Lambda<Func<T, bool>>(exists, outer));
        }

        /// <summary>
        /// نسخةُ ما له صاحبٌ اختياري: سطرُ بيعٍ وقفةُ سوقٍ بلا بطاقة، وحجزُ عنوانٍ بلا
        /// مشترك. الصف الذي لا عميلَ له لا يُخفى — الحارس على العميل المسمّى وحده —
        /// وإلا اختفى عملُ الموظّف نفسه من قائمته لأنه ترك خانةً اختيارية فارغة.
        /// </summary>
        public IQueryable<T> FilterOptionalClient<T>(IQueryable<T> query, BranchScope scope,
            Expression<Func<T, int?>> clientSelector)
        {
            if (scope == null || scope.Unrestricted) return query;

            var branches = scope.BranchIds;
            var clients = _context.Clients.AsNoTracking()
                .Where(c => c.BranchId != null && branches.Contains(c.BranchId.Value));

            var outer = clientSelector.Parameters[0];
            var body = clientSelector.Body;
            var hasValue = Expression.Property(body, "HasValue");
            var value = Expression.Property(body, "Value");

            var c = Expression.Parameter(typeof(Client), "c");
            var inner = Expression.Lambda<Func<Client, bool>>(
                Expression.Equal(Expression.Property(c, nameof(Client.Id)), value), c);
            var exists = Expression.Call(typeof(Queryable), "Any", new[] { typeof(Client) },
                clients.Expression, Expression.Quote(inner));

            var keep = Expression.OrElse(Expression.Not(hasValue), exists);
            return query.Where(Expression.Lambda<Func<T, bool>>(keep, outer));
        }

        /// <summary>
        /// حصر قائمةٍ محمّلة أصلاً في الذاكرة (تذاكر، عدّادات لوحة) على مراكز النطاق.
        /// نسخةٌ مطابقةٌ لقاعدة Filter لكن بعد التحميل في الذاكرة — تُستخدم حيث لا ينفع
        /// الشرط في SQL (تجميعٌ في الذاكرة أو كيانات مُحمَّلة بـ Include).
        /// </summary>
        public IEnumerable<T> FilterLoaded<T>(IEnumerable<T> items, BranchScope scope,
            Func<T, int?> branchSelector)
        {
            if (scope == null || scope.Unrestricted) return items;
            return items.Where(i => scope.Sees(branchSelector(i))).ToList();
        }

        /// <summary>مركز عميلٍ بعينه — null إن لم يكن له فرع أو لم يُوجد.</summary>
        public async Task<int?> ClientBranchAsync(int? clientId)
        {
            if (clientId == null || clientId.Value <= 0) return null;
            return await _context.Clients.AsNoTracking()
                .Where(x => x.Id == clientId)
                .Select(x => x.BranchId)
                .FirstOrDefaultAsync();
        }

        /// <summary>
        /// معرّف العميل الذي اسمُ مستخدمِه هذا — مساراتُ الراوتر تُعطى الاسمَ نصاً
        /// (_disable_، _kick_، السرعة)، والمركزَ لا يُعرف من الاسم بل من بطاقة العميل.
        /// </summary>
        public async Task<int?> ClientIdByUsernameAsync(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;
            return await _context.Clients.AsNoTracking()
                .Where(x => x.Username == username)
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync();
        }

        public async Task<(int Id, int? MikroTikServerId)?> ClientNetworkByUsernameAsync(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;
            var client = await _context.Clients.AsNoTracking()
                .Where(x => x.Username == username)
                .Select(x => new { x.Id, x.MikroTikServerId })
                .FirstOrDefaultAsync();
            return client == null ? null : (client.Id, client.MikroTikServerId);
        }

        internal static int? AuthorizeSubscriberRouter(
            int? assignedDeviceId, int? requestedDeviceId, string what)
        {
            if (!assignedDeviceId.HasValue || assignedDeviceId.Value <= 0)
                throw new BranchScopeException($"{what} يتطلب ربط العميل براوتر MikroTik أولاً");
            if (requestedDeviceId.HasValue && requestedDeviceId.Value != assignedDeviceId.Value)
                throw new BranchScopeException($"{what} مسموح على راوتر العميل المرتبط فقط");
            return assignedDeviceId;
        }

        /// <summary>
        /// مركز موظفٍ بعينه — null إن لم يُسند أو لم يوجد الحساب. تُقرأ من المخزن لا من
        /// الطلب: شاشات الصلاحيات تُعطى معرّفاً وحده، ومن يعرض صلاحياتِ جارٍ يعرض خريطةَ
        /// وصوله كلها.
        /// </summary>
        public async Task<int?> StaffBranchAsync(int? userId)
        {
            if (userId == null || userId.Value <= 0) return null;
            return await _context.Users.AsNoTracking()
                .Where(x => x.Id == userId)
                .Select(x => x.BranchId)
                .FirstOrDefaultAsync();
        }

        /// <summary>
        /// حارس القراءة/الكتابة لما يصل إلى المركز عبر عميلِه. يُفضَّل على ترشيح
        /// القائمة وحدها: القائمة المرشّحة تمنح نظرةً، والمنفذ بمعرّفٍ مباشر يمنح
        /// تعديلاً — والحارس الواحد يسدّ الاثنين.
        /// </summary>
        public async Task EnsureClientVisible(BranchScope scope, int? clientId, string what = "السجل")
        {
            if (scope == null || scope.Unrestricted) return;
            var branch = await ClientBranchAsync(clientId);
            if (scope.Sees(branch)) return;
            throw new BranchScopeException(clientId == null || clientId.Value <= 0
                ? $"{what} غير مُنسَب إلى عميلٍ معروف المركز"
                : $"{what} لعميلٍ خارج مراكزك المصرّح بها");
        }

        /// <summary>أسماء المراكز لعرضها في ردود الخطأ والتقارير (لا تُحمَّل إلا عند الحاجة).</summary>
        public async Task<Dictionary<int, string>> NamesAsync(IEnumerable<int> ids)
        {
            var list = ids?.Distinct().ToList() ?? new List<int>();
            if (list.Count == 0) return new Dictionary<int, string>();
            return await _context.Branches.AsNoTracking()
                .Where(b => list.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, b => b.Name);
        }

        /// <summary>كل المراكز النشطة — للفلترة الاختيارية عند المالك.</summary>
        public async Task<List<object>> OptionsAsync(BranchScope scope)
        {
            var q = _context.Branches.AsNoTracking().Where(b => b.IsActive);
            if (scope != null && !scope.Unrestricted)
            {
                var ids = scope.BranchIds;
                if (ids.Count == 0) return new List<object>();
                q = q.Where(b => ids.Contains(b.Id));
            }
            return await q.OrderBy(b => b.Name)
                .Select(b => (object)new { b.Id, b.Name, b.Code, b.City })
                .ToListAsync();
        }

        // ==================== الرفوف والصناديق ====================

        /// <summary>
        /// المشرفُ المالي (المدير أو المحاسب) يرى كلَّ عهدةٍ في الشركة بغضّ النظر عن
        /// المركز المسند إليه دوره.
        /// </summary>
        public static bool IsSupervisorRole(string role) =>
            string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "Accountant", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// الرفّ والصندوق حالةٌ مختلفة عن العميل: كثيرٌ منهما لم يُقسَّم بين المراكز بعد
        /// (الرفّ الرئيسي، الصندوق العام)، فيبقى لغير المشرف مقيَّداً بمراكزه المسندة.
        ///
        /// العهدةُ استثناءٌ صريح: صندوقٌ في يدِ موظّفٍ لا يراه إلا حاملُه أو المشرفُ
        /// (المدير أو المحاسب)، ولو كان زميلَه في المركز نفسه. السياق النظامي بلا هوية
        /// موظّف يبقى مفتوحاً للمهام الخلفية.
        ///
        /// «custodyAuthorized» جوابٌ ثانٍ على العهدةِ لا يُشتَرَطُ فيهِ لقبٌ: رمزٌ مكتوبٌ
        /// في الكتالوجِ يمنحُهُ شاشةُ الصلاحياتِ. من يملكُ أن يُخرجَ ليرةً من جيبِ زميلِهِ
        /// لا يُعقَلُ أن يُحجَبَ عن رؤيتِهِ، وإلا كانَ الرمزُ مفتوحاً في البابِ مُغلَقاً
        /// في الخدمةِ، وكانَ الرفضُ يسمّي المركزَ والسببُ العهدةُ. اللقبُ باقٍ للسطرِ
        /// الافتراضيِّ — الشاشةُ القائمةُ — لأنَّ الحركةَ لا تُفتَحُ بلقبٍ بل برمزٍ يُسألُ قبلَها.
        /// </summary>
        public static bool SeesAsset(BranchScope scope, int? branchId, int? custodianId = null,
            bool custodyAuthorized = false)
        {
            if (scope == null) return true;
            if (custodianId != null)
            {
                if (scope.UserId == null) return true;
                if (custodianId.Value == scope.UserId.Value) return true;
                return custodyAuthorized || IsSupervisorRole(scope.Role);
            }
            if (scope.Unrestricted) return true;
            return branchId == null || scope.BranchIds.Contains(branchId.Value);
        }

        public void EnsureAssetVisible(BranchScope scope, int? branchId, string what,
            int? custodianId = null, bool custodyAuthorized = false)
        {
            if (!SeesAsset(scope, branchId, custodianId, custodyAuthorized))
                throw new BranchScopeException($"{what} ليس ضمن مراكزك المصرّح بها");
        }

        /// <summary>
        /// مركزٌ تُدفَعُ منهُ نقودٌ أو تُقبَضُ: سؤالٌ غيرُ سؤالِ الشاشةِ التي تُعرِضُ.
        ///
        /// «All» في عمودِ النطاقِ وعدٌ بالقراءةِ لا وكالةٌ باليدِ: المديرُ يضبطُهُ ليقرأَ
        /// الميزانَ كلَّهُ، فمن قرأَ ميزانَ شركةٍ من عشرينَ مركزاً لم يصِرْ يملكُ أن يُخرجَ
        /// ليرةً من مركزٍ لم يُسنَدْ إليهِ. الاتساعُ هنا إذنٌ مكتوبٌ
        /// (<see cref="MoneyAuthority.WideScopeWrite"/>) لا نتيجةُ ضبطِ صفٍّ،
        /// ولا اسمُ وظيفةٍ في العمودِ: المحاسبُ يمرُّ لأنَّ أحداً منَحَهُ الرمزَ في الشاشةِ
        /// لا لأنَّهُ قرأَ «Accountant».
        ///
        /// ثلاثُ حالاتٍ لا تُسألُ فيها يدٌ عن إذنٍ واسعٍ، لأنَّ لا مركزَ يُتجاوَزُ أصلاً:
        /// لا طلبَ مُدارٌ (سياقُ نظامٍ: مؤقّتٌ وترقيةُ قاعدةٍ)، وصندوقٌ بلا مركزٍ (جيبُ
        /// الشركةِ المشاعُ)، وموظفٌ مُطلَقُ النطاقِ بلا مركزٍ لهُ (يدُ الإدارةِ العامةِ لا
        /// جارٌ لها). ومن كانَ المركزُ من <c>UserBranchAccesses</c> صراحةً مرَّ بلا رمزٍ:
        /// ذلكَ تفويضٌ مكتوبٌ بقدرِ هذا، لا أوسعُ منهُ.
        ///
        /// الموظفُ المُقيَّدُ («Assigned») لا يشمَلُهُ إعفاءُ بلا-مركزٍ: من تُسمّي الشاشةُ
        /// مراكزَهُ سطوراً فقد بطلَ أن يكونَ غيابُ المركزِ الأمِّ دعوةً لكلِّ المراكزِ
        /// الأخرى، وإلا كانَ التقييدُ يحجبُ القراءةَ ويفتحُ الجيبَ — وهوَ الشقُّ الذي
        /// جاءت الجولةُ لتُغلِقَهُ (محورُ الفروعِ لا يُورَثُ من فراغِ صفٍّ).
        /// </summary>
        public void EnsureCenterWritable(BranchScope scope, int? branchId, string what, bool wideAuthorized)
        {
            if (scope == null || scope.UserId == null) return;
            if (branchId == null) return;
            if (branchId.Value == scope.HomeBranchId) return;
            if (scope.BranchIds != null && scope.BranchIds.Contains(branchId.Value)) return;
            if (scope.HomeBranchId == null && scope.Unrestricted) return;

            if (!scope.Unrestricted)
                throw new BranchScopeException($"{what} في مركزٍ {branchId} ليس من مراكزكَ المسندة");

            if (!wideAuthorized)
                throw new BranchScopeException(
                    $"{what} في مركزٍ غيرِ مركزِكَ (مركزُكَ {scope.HomeBranchId}، والصندوقُ في {branchId}): " +
                    "النطاقُ الشاملُ قراءةٌ، والكتابةُ النقديةُ عبرَ المراكزِ تحتاجُ رمزَ «" +
                    MoneyAuthority.WideScopeWrite + "»");
        }

        /// <summary>
        /// معرّفات الرفوف التي تُعرض — null تعني «لا تضييق»، فتبقى الخطة الاستعلامية
        /// للمالك بلا شرطٍ زائد. تُقرأ الأرففُ كلها (عشراتٌ لا آلاف) بدل شرطٍ مركّب.
        /// </summary>
        public async Task<List<int>> VisibleWarehouseIdsAsync(BranchScope scope)
        {
            if (scope == null || scope.Unrestricted) return null;
            var rows = await _context.Warehouses.AsNoTracking()
                .Select(w => new { w.Id, w.BranchId }).ToListAsync();
            return rows.Where(w => SeesAsset(scope, w.BranchId)).Select(w => w.Id).ToList();
        }

        /// <summary>معرّفات الصناديق المرئية: للمشرف والنظام بلا تضييق، وللموظف صندوقه وعهدته فقط.</summary>
        public async Task<List<int>> VisibleCashBoxIdsAsync(BranchScope scope)
        {
            if (scope == null || scope.UserId == null) return null;
            if (scope.Unrestricted && IsSupervisorRole(scope.Role)) return null;
            var rows = await _context.CashBoxes.AsNoTracking()
                .Select(b => new { b.Id, b.BranchId, b.CustodianUserId }).ToListAsync();
            return rows.Where(b => SeesAsset(scope, b.BranchId, b.CustodianUserId)).Select(b => b.Id).ToList();
        }

        // ---- التعبير المركَّب: e => e.X != null && ids.Contains(e.X.Value) ----
        // .Value وحدها تكفي منطقياً (NULL لا يطابق IN)، لكن إبقاء الحارس يترك الترجمة
        // إلى SQL مؤكّدة عند كل مزوّد، ويمنع EF من تحويل الشرط إلى تقييم في الذاكرة.
        private static Expression<Func<T, bool>> AndNotNull<T>(Expression<Func<T, int?>> selector, List<int> ids)
        {
            var param = selector.Parameters[0];
            var member = selector.Body;

            var notNull = Expression.NotEqual(member, Expression.Constant((int?)null, typeof(int?)));

            var idsConst = Expression.Constant(ids, typeof(List<int>));
            var valueProp = Expression.Property(member, typeof(int?).GetProperty("Value"));
            var contains = Expression.Call(idsConst,
                typeof(List<int>).GetMethod("Contains", new[] { typeof(int) }), valueProp);

            var body = Expression.AndAlso(notNull, contains);
            return Expression.Lambda<Func<T, bool>>(body, param);
        }
    }

    /// <summary>
    /// رفضٌ بسبب نطاق الفروع. يُرمى لا يُعاد منه IActionResult لأن الخدمات (لا فقط
    /// الكنترولرات) تتحقق من النطاق؛ الاستثناء يوصل الرفض عبر طبقات العمل دون أن
    /// يتحول كل فحص إلى قيمة إرجاع في منتصف معاملة.
    /// </summary>
    public class BranchScopeException : Exception
    {
        public BranchScopeException(string message) : base(message) { }
    }
}
