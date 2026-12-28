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

            HashSet<string> result;
            var approved = StaffRoles.Signed(user.Role);

            if (IsAdminRole(approved))
            {
                var all = await _context.Permissions.Select(p => p.Code).ToListAsync();
                result = new HashSet<string>(all, StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                // سؤالُ المنحِ برسمِ الكتالوجِ لأنَّ الورقةَ تُحمَلُ به: حارسُ الطلبِ يسألُ هذهِ
                // القائمةَ لا شاشةَ الصلاحياتِ، فمن خُزِّنَ « technician» فتحتِ الورقةُ أبوابَ
                // التقنيِّ وحدَهُ وأغلقتْها هذهِ السطرُ — صلاحيٌّ عندَ البابِ ممنوعٌ عندَ
                // التنفيذِ، وهوَ الشقُّ الذي جاءَ الطورُ الثالثُ ليُغلقَهُ لا ليُزيدهُ.
                var roleCodes = await _context.RolePermissions
                    .Where(rp => rp.Role == approved)
                    .Select(rp => rp.Permission.Code)
                    .ToListAsync();

                result = new HashSet<string>(roleCodes, StringComparer.OrdinalIgnoreCase);

                var overrides = await _context.UserPermissions
                    .Where(up => up.UserId == user.Id)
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
