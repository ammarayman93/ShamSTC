using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ISPSystem.Services
{
    public class PermissionService
    {
        private readonly AppDbContext _context;
        private readonly IMemoryCache _cache;
        private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

        public PermissionService(AppDbContext context, IMemoryCache cache)
        {
            _context = context;
            _cache = cache;
        }

        /// <summary>Admin يتجاوز كل الصلاحيات دائماً</summary>
        /// <remarks>
        /// التسويةُ عندَ التعريفِ لا عندَ مواضعِ النداءِ: تسعةٌ من ثلاثةَ عشرَ موضعاً تقرأُ العمودَ من
        /// صفٍّ لا من ورقةٍ — «AuthController» يصدِرُ علمَ المديريةِ في جوابِ الدخولِ، وهذهِ
        /// الفئةُ تحسبُ بهِ القالبَ والسترَ وجوابَ الشاشةِ، و«BranchScopeService» يفتحُ بهِ
        /// النطاقَ. فمن خُزِّنَ « ADMIN\t» قرأتِ الورقةُ الموقَّعةُ «Admin» ففُتِحَت لهُ أبوابُ
        /// المديرِ كلِّها، وبقيَ عندَ التسويةِ الخامَةِ غيرَ مديرٍ: جوابُ دخولِهِ يقولُ لا،
        /// وقالبُهُ فارغٌ لأنَّ لا منحَ مكتوباً لاسمِ المديرِ، وشاشةُ الصلاحياتِ تُخفي عنهُ ما
        /// يملكُ في الطلبِ، وحارسُ بطاقةِ المديرِ يجهلُ مديراً فيبطشُ بتلكَ البطاقةِ من لا
        /// يملكُ البطاقاتِ. الرسمُ يتبدَّلُ هنا وحدَهُ: ما ليسَ في الكتالوجِ بحروفِهِ لا يصيرَ
        /// مديراً، فلا اتساعَ سلطةٍ لم يقصدْها أحدٌ — بل هو الجوابُ نفسُهُ الذي تُصدِرُهُ
        /// الورقةُ منذَ وصلَ الطورُ الثالثُ حدودَ القراءةِ.
        /// </remarks>
        public static bool IsAdminRole(string role) =>
            string.Equals(StaffRoles.Signed(role), "Admin", StringComparison.OrdinalIgnoreCase);

        public async Task<List<Permission>> GetAllPermissionsAsync()
        {
            return await _context.Permissions
                .OrderBy(p => p.Group)
                .ThenBy(p => p.SortOrder)
                .ThenBy(p => p.Code)
                .ToListAsync();
        }

        public async Task<List<string>> GetRolePermissionCodesAsync(string role)
        {
            if (string.IsNullOrWhiteSpace(role))
                return new List<string>();

            // القالبُ يُسألُ برسمِ الكتالوجِ لا برسمِ السائلِ، والرسمُ يستوي قبلَ تسويةِ
            // المديريةِ لا بعدَها: تسويةُ القاعدةِ تُساوي الحروفَ فلا تُبدِّلُ جواباً هناك،
            // أمّا مسافةٌ بادئةٌ أو محرفُ تنسيقٍ لا يُرى فيبقيانِ فرقاً يُرجِعُ قائمةً فارغةً
            // لموظفٍ قالبُهُ ممتلئ. والنقطةُ أن يتساوى سؤالُ الشاشةِ مع حملِ الورقةِ في
            // الموضعينِ معاً: أبوابُ الدورِ تُقرَأُ من التوكنِ وقد استوى رسمُهُ، فمن قرأتِ
            // الورقةُ «Admin» قرأَهُ المرشّحُ «Admin» — فلا أبوابٌ بلا صلاحياتٍ تُسمَّى ولا
            // صلاحياتٌ وراءَ أبوابٍ مُغلَقةٍ. ولا محتوى منحٍ تبدَّلَ: رسمُ سؤالٍ فقط، فمن
            // وسِخَ دورُهُ بقيَ لهُ دورُهُ لا دورٌ لم يُمنحْ لأحدٍ.
            var approved = StaffRoles.Signed(role);

            if (IsAdminRole(approved))
            {
                return await _context.Permissions.Select(p => p.Code).ToListAsync();
            }

            return await _context.RolePermissions
                .Where(rp => rp.Role == approved)
                .Select(rp => rp.Permission.Code)
                .ToListAsync();
        }

        /// <summary>
        /// الصلاحيات الفعلية للمستخدم:
        /// Admin → الكل
        /// وإلا: صلاحيات الدور ∪ الممنوحة للمستخدم − الممنوعة عن المستخدم
        /// </summary>
        public async Task<HashSet<string>> GetEffectivePermissionsAsync(int userId)
        {
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null)
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            return await EffectiveAsync(user);
        }

        /// <summary>
        /// ما يُمنَحُ وما يُمنَعُ، محسوباً من القرصِ بلا طلبٍ الجاري.
        ///
        /// لماذا ثابتةٌ على «AppDbContext»؟ لأنَّ حارسَ المالِ في الخدمةِ يسألُ عن يدٍ
        /// معروفٍ رقمُها، لا عن صاحبِ الطلبِ الذي تُقرؤُهُ الترويساتُ: عكسُ سندٍ في خدمةِ
        /// الصناديقِ يجبُ أن يُجابَ عنهُ بالرموزِ نفسِها التي يقرأُ منها مرشَّحُ البابِ،
        /// فلو حسَبَ كلُّ واحدٍ قائمةً بطريقَتِهِ انفصلَ «ما يملكُهُ الموظفُ» عن «ما يسمحُ
        /// بهِ البابُ» — وهوَ الشقُّ الذي جاءتِ الجولةُ الرابعةُ لتُغلقَهُ لا لتزيدهُ.
        ///
        /// لا ذاكرةَ هنا: المالكُ ينزَعُ تجاوزاً من شاشةِ الأدوارِ ويُريدُ لقرارِهِ أن يسريَ
        /// على الطلبِ التالي، وأمّا قائمةُ <see cref="GetEffectivePermissionsAsync"/> فتحملُ
        /// مفتاحَ المرشَّحِ وعمرَهُ لأنَّ تلكَ رحلةُ قراءةٍ تسألُ محاورَ عدةً في الرحلةِ
        /// الواحدةِ، وهذهِ حركةُ مالٍ واحدةٌ تُرادُ بالحقيقةِ لا بالحفظِ.
        /// </summary>
        public static async Task<HashSet<string>> EffectiveCodesAsync(
            AppDbContext db, string role, int? userId)
        {
            var approved = StaffRoles.Signed(role);

            if (IsAdminRole(approved))
            {
                var all = await db.Permissions.Select(p => p.Code).ToListAsync();
                return new HashSet<string>(all, StringComparer.OrdinalIgnoreCase);
            }

            // سؤالُ المنحِ برسمِ الكتالوجِ لأنَّ الورقةَ تُحمَلُ به: حارسُ الطلبِ يسألُ هذهِ
            // القائمةَ لا شاشةَ الصلاحياتِ، فمن خُزِّنَ « technician» فتحتِ الورقةُ أبوابَ
            // التقنيِّ وحدَهُ وأغلقتْها هذهِ السطرُ — صلاحيٌّ عندَ البابِ ممنوعٌ عندَ
            // التنفيذِ، وهوَ الشقُّ الذي جاءَ الطورُ الثالثُ ليُغلقَهُ لا ليُزيدهُ.
            var roleCodes = await db.RolePermissions
                .Where(rp => rp.Role == approved)
                .Select(rp => rp.Permission.Code)
                .ToListAsync();

            var result = new HashSet<string>(roleCodes, StringComparer.OrdinalIgnoreCase);

            if (userId != null)
            {
                var overrides = await db.UserPermissions
                    .Where(up => up.UserId == userId.Value)
                    .Select(up => new { up.IsGranted, Code = up.Permission.Code })
                    .ToListAsync();

                foreach (var o in overrides)
                {
                    if (o.IsGranted)
                        result.Add(o.Code);
                    else
                        result.Remove(o.Code);
                }
            }

            return result;
        }

        /// <summary>
        /// ما يجعلُ المخزّنَ صالحاً للاستعمالِ هو الدورُ الذي حُسِبَ عليهِ لا معرّفُ صاحبِه:
        /// ذاكرةُ كلِّ نسخةٍ من التطبيقِ محلّية، فلا تبلغُها رسالةُ الإبطالِ من جارتِها.
        /// من خُفِّضَتْ صلاحياتُهُ على نسخةٍ ووصلَ طلبُهُ إلى أخرى كان يقرأُ قائمةً حُسِبَتْ
        /// لهُ مديراً، فتُمنَحُ صلاحيةٌ نزعَها المديرُ قبلَ ثوانٍ.
        /// </summary>
        private async Task<HashSet<string>> EffectiveAsync(User user)
        {
            var cacheKey = $"perm:user:{user.Id}";
            if (_cache.TryGetValue(cacheKey, out Snapshot stale) && SameRole(stale.Role, user.Role))
                return stale.Codes;

            HashSet<string> result = await EffectiveCodesAsync(_context, user.Role, user.Id);

            _cache.Set(cacheKey, new Snapshot { Role = user.Role, Codes = result }, CacheDuration);
            return result;
        }

        private static bool SameRole(string stored, string live) =>
            string.Equals((stored ?? "").Trim(), (live ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>قائمةُ صلاحياتٍ محسوبةٌ على دورٍ بعينِهِ، فلا تُقرَأُ لدورٍ غيرِه.</summary>
        private sealed class Snapshot
        {
            public string Role { get; init; }
            public HashSet<string> Codes { get; init; }
        }

        public async Task<bool> HasAsync(int userId, string permissionCode)
        {
            if (string.IsNullOrWhiteSpace(permissionCode))
                return false;

            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return false;
            if (IsAdminRole(user.Role)) return true;

            var set = await EffectiveAsync(user);
            return set.Contains(permissionCode);
        }

        public async Task<bool> HasAnyAsync(int userId, params string[] codes)
        {
            if (codes == null || codes.Length == 0) return false;
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return false;
            if (IsAdminRole(user.Role)) return true;

            var set = await EffectiveAsync(user);
            return codes.Any(c => set.Contains(c));
        }

        public void InvalidateUser(int userId)
        {
            _cache.Remove($"perm:user:{userId}");
        }

        /// <summary>
        /// يُسقطُ قائمةَ الصلاحياتِ المحسوبةَ لكلِّ حاملٍ للدورِ، ويُرجِعُ عددَهُم.
        ///
        /// لِمَ بالجولةِ على حامليِ الدورِ لا بمفتاحٍ بالدورِ؟ لأنَّ المفتاحَ الحاليَّ
        /// بالمستخدمِ («perm:user:{Id}») هو ما يقرَأُهُ حارسُ الطلبِ، ولو أُضيفَ مفتاحٌ
        /// ثانٍ للدورِ لَبقيتْ كلُّ قائمةٍ محسوبةٍ على المستخدمِ شاهدةً على قالبٍ قد مضى:
        /// ذاكرتُنا محلّيةٌ لكلِّ نسخةٍ من التطبيقِ، فلا رسالةَ تبلغُ الجارةَ، وعمرُ
        /// المفتاحِ خمسُ دقائقَ يعني أنَّ صلاحيةً نزَعَها المديرُ تُستعملُ ثمانياً وتسعينَ
        /// مرةً قبلَ أن تُنزَعَ. القائمةُ صغيرةٌ (موظفو الشركةِ لا مشتركوها)، فالجولةُ
        /// أرخصُ من انتظارٍ لا يُسمّى.
        ///
        /// والمطابقةُ في الذاكرةِ لا في SQL لأنَّ تسويةَ القرصِ أعمى عندها طرفانِ من
        /// ثلاثةِ أطرافٍ: «utf8mb4_unicode_ci» تُساوي الحروفَ وتتغاضى عن المسافاتِ
        /// الأخيرةِ ولا تتغاضى عن البادئةِ، فسؤالٌ «Support» لا يردُّ صفَّ « Support»،
        /// وذاكِ الصفُّ هو بالضبطِ ما وجدَهُ الاستطلاعُ في الإنتاجِ. «Signed» يجمعُ
        /// الطرفينِ معاً، فما يقرؤُهُ الحارسُ من الورقةِ هو ما يُسقَطُ من ذاكرتِهِ.
        /// </summary>
        public async Task<int> InvalidateRoleAsync(string role)
        {
            var approved = StaffRoles.Signed(role);
            if (approved.Length == 0) return 0;

            var holders = await _context.Users.AsNoTracking()
                .Select(u => new { u.Id, u.Role })
                .ToListAsync();

            var dropped = 0;
            foreach (var h in holders)
            {
                if (!string.Equals(StaffRoles.Signed(h.Role), approved, StringComparison.Ordinal)) continue;
                _cache.Remove($"perm:user:{h.Id}");
                dropped++;
            }
            return dropped;
        }

        /// <summary>
        /// كتابةُ قالبِ دورٍ في الكتالوجِ: استبدالٌ لا إضافةٌ، فيسريَ القرارُ في الطلبِ
        /// التالي لا بعدَ نشرٍ. هذا هو المِصرَّفُ الذي كانَ مفقوداً: كاتبُ
        /// «RolePermissions» الوحيدُ قبلَهُ هو «PermissionSeed.SyncRolePermissions»
        /// الإضافيُّ، فتحريرُ قالبِ دورٍ كانَ قرارَ إعداداتٍ في الشاشةِ وقرارَ نشرٍ في
        /// الواقعِ — وهوَ قلبُ فجوةِ «لا أستطيعُ أن أقولَ لهذا المحاسبِ لا يقرأُ
        /// التقارير».
        ///
        /// ثلاثةُ أحكامٍ قبلَ أيِّ سطرٍ، لأنَّ كلَّ خطأٍ هنا صلاحياتٌ بيدِ مَن لا يملكُها:
        /// ١) الدورُ من الكتالوجِ فقط: صفٌّ بـ«Supervisor» لا يقرؤُهُ قالبٌ ولا بابٌ،
        ///    فيبقى مكتوباً في القرصِ لا يسألُهُ أحدٌ، والشاشةُ تعدُّهُ دوراً.
        /// ٢) الإدارةُ مرفوضةٌ: «EffectiveAsync» يتجاوزُ الكتالوجَ كلَّهُ للمديرِ، فما
        ///    يُكتبُ لـ«Admin» كذبٌ على الشاشةِ لا قيدٌ في الطلبِ — ومَن ظنَّ أنَّهُ حصرَ
        ///    المديرَ بقائمةٍ حصرَهُ بوهمٍ.
        /// ٣) الرمزُ من الكتالوجِ فقط، والرمزُ المجهولُ رفضٌ لا تجاهلٌ: التخصيصُ الفرديُّ
        ///    يتحمَّلُ تجاهلَ الخطإِ لأنَّ ضررَهُ صفحةٌ فيها خانةٌ زائدة، أمّا قالبُ الدورِ
        ///    فضررُ أنَّهُ يُصدَّق: مديرٌ يرسلُ «clients.revew» يظنُّ أنَّهُ منحَها،
        ///    والموظفُ لا يفتحُ باباً.
        ///
        /// حدٌّ لا يُزالُ بالكِودِ: «SyncRolePermissions» إضافيٌّ، فتدويرُ الحاويةِ يعيدُ
        /// كلَّ منحٍ نزعتَهُ من الكتالوجِ. التحريرُ يسري فورَهُ ويبقى حتى أولِ إقلاعٍ بعدَ
        /// النشرِ، وهذا حكمُ هذهِ البوابةِ لا عيبُها، ويُسمَّى في سجلِّ التدقيقِ وفي
        /// «docs/authorization.md» لا في تعليقٍ داخليٍّ.
        /// </summary>
        /// <returns>عددُ الأيدي التي أُسقطَتْ قوائمُها.</returns>
        public async Task<int> SetRoleTemplateAsync(string role, IReadOnlyCollection<string> codes)
        {
            if (codes == null)
                throw new InvalidOperationException("لا قائمةَ: الكتابةُ بلا مجموعةِ رموزٍ قرارٌ لا قرارَ لهُ، فارسلِ القائمةَ ولو فارغةً.");

            if (!StaffRoles.TryCanonical(role, out var approved))
                throw new InvalidOperationException($"دورٌ خارجَ الكتالوجِ: {StaffRoles.Quoted(role)}. لا قالبَ يُكتبُ لاسمٍ لا يسألُهُ بابٌ.");

            if (IsAdminRole(approved))
                throw new InvalidOperationException("الإدارةُ تتجاوزُ الكتالوجَ كلَّهُ، فلا قالبَ لها يُقرَأُ ولا قيدَ يُكتبُ عليها من هنا.");

            var byCode = await _context.Permissions
                .ToDictionaryAsync(p => p.Code.Trim(), p => p.Id, StringComparer.OrdinalIgnoreCase);

            var wanted = new List<string>();
            var unknown = new List<string>();
            foreach (var raw in codes)
            {
                var code = (raw ?? "").Trim();
                if (code.Length == 0 || wanted.Contains(code, StringComparer.OrdinalIgnoreCase)) continue;
                if (!byCode.ContainsKey(code)) unknown.Add(code);
                else wanted.Add(code);
            }

            if (unknown.Count > 0)
                throw new InvalidOperationException("رموزٌ خارجَ الكتالوجِ: " + string.Join("، ", unknown) +
                    ". لا تُمنَحُ صلاحياتٌ لا تعريفَ لها، ولا تُتجاهَلُ في صمتٍ.");

            var stale = await _context.RolePermissions.Where(r => r.Role == approved).ToListAsync();
            _context.RolePermissions.RemoveRange(stale);
            foreach (var code in wanted)
                _context.RolePermissions.Add(new RolePermission { Role = approved, PermissionId = byCode[code] });

            await _context.SaveChangesAsync();

            return await InvalidateRoleAsync(approved);
        }

        /// <summary>تعيين تخصيصات المستخدم (يستبدل السابقة)</summary>
        public async Task SetUserPermissionsAsync(int userId, IEnumerable<UserPermissionItem> items)
        {
            var user = await _context.Users.FindAsync(userId);
            if (user == null)
                throw new Exception("المستخدم غير موجود");

            // Admin لا يحتاج تخصيصاً — نمسح أي تخصيصات قديمة
            var existing = await _context.UserPermissions.Where(up => up.UserId == userId).ToListAsync();
            _context.UserPermissions.RemoveRange(existing);

            if (!IsAdminRole(user.Role) && items != null)
            {
                var permMap = await _context.Permissions
                    .ToDictionaryAsync(p => p.Code, p => p.Id, StringComparer.OrdinalIgnoreCase);

                foreach (var item in items)
                {
                    if (string.IsNullOrWhiteSpace(item.Code) || !permMap.TryGetValue(item.Code, out var pid))
                        continue;

                    _context.UserPermissions.Add(new UserPermission
                    {
                        UserId = userId,
                        PermissionId = pid,
                        IsGranted = item.IsGranted
                    });
                }
            }

            await _context.SaveChangesAsync();
            InvalidateUser(userId);
        }

        public async Task<object> GetUserPermissionsDetailAsync(int userId)
        {
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return null;

            var all = await GetAllPermissionsAsync();
            var roleCodes = IsAdminRole(user.Role)
                ? all.Select(p => p.Code).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : (await GetRolePermissionCodesAsync(user.Role)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var overrides = await _context.UserPermissions
                .Where(up => up.UserId == userId)
                .Select(up => new { up.Permission.Code, up.IsGranted })
                .ToListAsync();

            var overrideMap = overrides.ToDictionary(o => o.Code, o => o.IsGranted, StringComparer.OrdinalIgnoreCase);
            var effective = await GetEffectivePermissionsAsync(userId);

            return new
            {
                userId = user.Id,
                username = user.Username,
                role = user.Role,
                isAdmin = IsAdminRole(user.Role),
                permissions = all.Select(p =>
                {
                    overrideMap.TryGetValue(p.Code, out var granted);
                    var hasOverride = overrideMap.ContainsKey(p.Code);
                    return new
                    {
                        p.Code,
                        p.Name,
                        p.Group,
                        p.Description,
                        fromRole = roleCodes.Contains(p.Code),
                        hasOverride,
                        overrideGranted = hasOverride ? (bool?)granted : null,
                        effective = effective.Contains(p.Code)
                    };
                }).ToList()
            };
        }
    }

    public class UserPermissionItem
    {
        public string Code { get; set; }
        public bool IsGranted { get; set; } = true;
    }
}
