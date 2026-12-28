using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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
    /// الفروع والمدن. الفرع مكانٌ إداري (مدير + هاتف + عنوان) لا راوتر،
    /// والمدينة ليست جدولاً بل خلاصة: أسماء المدن في النظام نصٌّ حرّ كُتب على مدى
    /// سنوات، فجولة التجميع تُظهر كم صيغة مختلفة تقف خلف المدينة الواحدة.
    /// </summary>
    [ApiController]
    [Route("api/branches")]
    // Policy = Staff لا قائمة أدوار: شاشة المراكز تحتاجها كل الأدوار — المحاسب يفتح
    // الفواتير بمركزه، والدعم يفتح التذاكر بمركزه. قائمة «Admin,Employee,Technician»
    // كانت تحجب /scope عمّن يحتاجه، والكتابات تحتها بقيت Admin صراحةً.
    [Authorize(Policy = "Staff")]
    public class BranchesController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly BranchScopeService _branches;

        public BranchesController(AppDbContext context, AuditService audit, BranchScopeService branches)
        {
            _context = context;
            _audit = audit;
            _branches = branches;
        }

        /// <summary>
        /// نطاق المراكز الجاري: تعرف الواجهة منه أيّ فلترٍ تعرض — «الكل» للمالك،
        /// قائمةٌ مقفلة على مركزٍ واحد لموظّفٍ مُسند، وشاشةٌ تشرح للإسناد عندما
        /// لا مركز له أصلاً (حالةٌ يجب أن تُعلن لا أن تُترجم إلى جداول فارغة).
        /// </summary>
        [HttpGet("scope")]
        public async Task<IActionResult> GetScope()
        {
            var scope = await _branches.ResolveAsync(User);
            var names = await _branches.NamesAsync(scope.BranchIds);
            return Ok(ApiResponse<object>.Ok(new
            {
                unrestricted = scope.Unrestricted,
                empty = scope.Empty,
                homeBranchId = scope.HomeBranchId,
                defaultBranchId = scope.DefaultBranchId,
                branchIds = scope.BranchIds,
                branches = scope.BranchIds.Select(id => new { id, name = names.TryGetValue(id, out var n) ? n : null }).ToList(),
                options = await _branches.OptionsAsync(scope)
            }));
        }

        /// <summary>
        /// الفروع مع حِمل كل فرع. العدّادان منفصلان (كل العملاء / النشطون) لأن
        /// «فرع فيه 400 عميل» غير «فرع فيه 400 عميل نشط»: الموقوفون من دورة حياة
        /// الاشتراك لا من حجم الفرع.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetBranches([FromQuery] string search,
            [FromQuery] string city, [FromQuery] bool activeOnly = false)
        {
            // التحميل كاملاً ثم التصفية: عدد الفروع عشرات، وتطبيع اسم المدينة
            // (مسافات وحالة أحرف) دالةٌ لا يترجمها MySQL — ففلترة بها في SQL كانت
            // ستُسقط الطلب كله بـ "could not be translated".
            var all = await _context.Branches.AsNoTracking()
                .OrderByDescending(b => b.IsActive)
                .ThenBy(b => b.Name)
                .ToListAsync();

            var rows = all;
            // المُقيَّد لا يرى قائمة المراكز كلها: اسمُ المركز وحده معلومة تنظيمية،
            // والشاشة التي تعرض عشرة فروع لموظّفٍ في واحد توحي أن له فيها حقّاً.
            var sc = await _branches.ResolveAsync(User);
            if (!sc.Unrestricted) rows = rows.Where(b => sc.BranchIds.Contains(b.Id)).ToList();
            if (activeOnly) rows = rows.Where(b => b.IsActive).ToList();

            if (!string.IsNullOrWhiteSpace(city))
            {
                var want = Norm(city);
                rows = rows.Where(b => Norm(b.City) == want).ToList();
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                rows = rows.Where(b =>
                    (b.Name ?? "").Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    (b.Code ?? "").Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    (b.City ?? "").Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    (b.Manager ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var ids = rows.Select(b => b.Id).ToList();

            // التجميع بـ (الفرع، الحالة) ثم الجمع في الذاكرة: g.Count(predicate) داخل
            // الإسقاط ليس مضمون الترجمة، والصفوف هنا مجموعاتٌ صغيرة أصلاً.
            var clientCounts = new Dictionary<int, (int All, int Active)>();
            var towerCounts = new Dictionary<int, int>();
            if (ids.Count > 0)
            {
                var byStatus = await _context.Clients.AsNoTracking()
                    .Where(c => c.BranchId != null && ids.Contains(c.BranchId.Value))
                    .GroupBy(c => new { c.BranchId, c.Status })
                    .Select(g => new { branchId = g.Key.BranchId, status = g.Key.Status, n = g.Count() })
                    .ToListAsync();

                foreach (var x in byStatus)
                {
                    var key = x.branchId ?? 0;
                    var (all2, active2) = clientCounts.TryGetValue(key, out var v) ? v : (0, 0);
                    clientCounts[key] = (all2 + x.n, active2 + (x.status == "Active" ? x.n : 0));
                }

                var towers = await _context.TowerSites.AsNoTracking()
                    .Where(t => t.BranchId != null && ids.Contains(t.BranchId.Value))
                    .GroupBy(t => t.BranchId)
                    .Select(g => new { branchId = g.Key, n = g.Count() })
                    .ToListAsync();

                foreach (var x in towers) towerCounts[x.branchId ?? 0] = x.n;
            }

            var shaped = rows.Select(b => new
            {
                b.Id, b.Code, b.Name, b.City, b.Area, b.Address, b.Phone, b.Manager,
                b.IsActive, b.Notes, b.CreatedAt, b.UpdatedAt,
                clientCount = clientCounts.TryGetValue(b.Id, out var cc) ? cc.All : 0,
                activeClientCount = clientCounts.TryGetValue(b.Id, out var ca) ? ca.Active : 0,
                towerCount = towerCounts.TryGetValue(b.Id, out var tc) ? tc : 0
            }).ToList();

            return Ok(ApiResponse<object>.Ok(shaped));
        }

        /// <summary>منتقى خفيف لبقية الواجهات (نموذج العميل، فلتر الأبراج).</summary>
        [HttpGet("options")]
        public async Task<IActionResult> GetOptions()
        {
            // المنتقى المرشَّح هو الذي يمنع «إسناد عميلٍ لمركزٍ لا يراه الموظّف»:
            // القائمة الكاملة كانت تعرض أسماء المراكز كلها حتى للمُقيَّد.
            var scope = await _branches.ResolveAsync(User);
            var q = _context.Branches.AsNoTracking();
            if (!scope.Unrestricted)
            {
                var ids = scope.BranchIds;
                q = q.Where(b => ids.Contains(b.Id));
            }
            var rows = await q
                .OrderBy(b => b.Name)
                .Select(b => new { b.Id, b.Name, b.Code, b.City, b.IsActive })
                .ToListAsync();
            return Ok(ApiResponse<object>.Ok(rows));
        }

        /// <summary>
        /// خلاصة المدن: كل مدينة موحّدة مع بدائلها كما كُتبت في سجل العملاء.
        /// التوحيد مسافات وحالة أحرف فقط — لا ترجمة ولا «دمشق = Damascus»، فخلط
        /// الصيغ قرارٌ بشري على بياناته الحيّة، والواجهة تعرض الصيغ لا تمحوها.
        /// </summary>
        [HttpGet("cities")]
        public async Task<IActionResult> GetCities()
        {
            // خلاصة المدن عدَدٌ على بيانات المراكز كلها: لموظّفٍ مُقيَّد تُعرض مدنه
            // هو، وإلا صار العدّاد تسريباً لحجم عمل جاره.
            var scope = await _branches.ResolveAsync(User);
            var seen = _branches.Filter(_context.Clients.AsNoTracking(), scope, c => c.BranchId);

            var clientRaw = await seen
                .Where(c => c.City != null && c.City != "")
                .GroupBy(c => c.City)
                .Select(g => new { raw = g.Key, n = g.Count() })
                .ToListAsync();

            var towerRaw = await _branches.Filter(_context.TowerSites.AsNoTracking(), scope, t => t.BranchId)
                .Where(t => t.Region != null && t.Region != "")
                .GroupBy(t => t.Region)
                .Select(g => new { raw = g.Key, n = g.Count() })
                .ToListAsync();

            var branchQ = _context.Branches.AsNoTracking();
            if (!scope.Unrestricted)
            {
                var ids = scope.BranchIds;
                branchQ = branchQ.Where(b => ids.Contains(b.Id));
            }
            var branchRaw = await branchQ
                .Where(b => b.City != null && b.City != "")
                .GroupBy(b => b.City)
                .Select(g => new { raw = g.Key, n = g.Count() })
                .ToListAsync();

            var buckets = new Dictionary<string, CityBucket>();
            CityBucket Bucket(string raw)
            {
                var key = Norm(raw);
                if (key.Length == 0) return null;
                if (!buckets.TryGetValue(key, out var b))
                {
                    b = new CityBucket { Key = key };
                    buckets[key] = b;
                }
                return b;
            }

            foreach (var r in clientRaw)
            {
                var b = Bucket(r.raw);
                if (b == null) continue;
                b.AddVariant(r.raw, r.n);
                b.Clients += r.n;
            }
            foreach (var r in towerRaw)
            {
                var b = Bucket(r.raw);
                if (b == null) continue;
                b.AddVariant(r.raw, r.n);
                b.Towers += r.n;
            }
            foreach (var r in branchRaw)
            {
                var b = Bucket(r.raw);
                if (b == null) continue;
                b.AddVariant(r.raw, r.n);
                b.Branches += r.n;
            }

            var rows = buckets.Values.Select(b => new
            {
                city = b.Pretty,
                clients = b.Clients,
                towers = b.Towers,
                branches = b.Branches,
                needsBranch = b.Clients > 0 && b.Branches == 0,
                variants = b.Variants
                    .OrderByDescending(v => v.Value)
                    .ThenBy(v => v.Key, StringComparer.Ordinal)
                    .Select(v => new { raw = v.Key, count = v.Value })
                    .ToList()
            })
                .OrderByDescending(r => r.clients).ThenBy(r => r.city, StringComparer.Ordinal)
                .ToList();

            var noCity = await seen
                .CountAsync(c => c.City == null || c.City == "");
            // على النطاق المرشَّح لا على الجدول: صفرٌ صادق لموظّفٍ مراكزه مُسندة،
            // ورقم المالك الحقيقي لعملائه بلا فرع.
            var noBranch = await seen.CountAsync(c => c.BranchId == null);

            return Ok(ApiResponse<object>.Ok(new
            {
                rows,
                clientsWithoutCity = noCity,
                clientsWithoutBranch = noBranch
            }));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetBranch(int id)
        {
            var b = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (b == null) return NotFound(ApiResponse<string>.Fail("الفرع غير موجود"));

            // البطاقة تعرض العملاء والأبراج: قراءةٌ خارج النطاق تعني قائمة أسماء
            // لِمركزٍ لا يملك الموظّف حتى حقّ النظر في سجلاته.
            var denied = _branches.Deny(await _branches.ResolveAsync(User), id, "هذا الفرع");
            if (denied != null) return denied;

            var clients = await _context.Clients.AsNoTracking()
                .Where(c => c.BranchId == id)
                .OrderByDescending(c => c.CreatedAt)
                .Take(200)
                .Select(c => new { c.Id, c.FullName, c.Phone, c.City, c.Status })
                .ToListAsync();

            var towers = await _context.TowerSites.AsNoTracking()
                .Where(t => t.BranchId == id)
                .OrderBy(t => t.Name)
                .Select(t => new { t.Id, t.Name, t.Code, t.Region, t.IsActive })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                b.Id, b.Code, b.Name, b.City, b.Area, b.Address, b.Phone, b.Manager,
                b.IsActive, b.Notes, b.CreatedAt, b.UpdatedAt,
                clientCount = clients.Count,
                clients, towers
            }));
        }

        // خمسةُ أبوابٍ كانتْ «Admin» نصاً: لا دورَ في الكتالوجِ يملكُ «branches.manage»
        // اليومَ، فالإدارةُ وحدَها تمرُّ بتجاوزِها — والشاشةُ التي تعرضُ الأزرارَ لغيرِها
        // كاذبةٌ من قبلُ، وتُصحَّحُ في طورِ الواجهةِ لا بتوسيعِ البابِ.
        [HttpPost]
        [HasPermission("branches.manage")]
        public async Task<IActionResult> CreateBranch([FromBody] BranchRequest req)
        {
            if (req == null) return BadRequest(ApiResponse<string>.Fail("الطلب فارغ"));
            var name = (req.Name ?? "").Trim();
            if (name.Length == 0) return BadRequest(ApiResponse<string>.Fail("اسم الفرع مطلوب"));

            var code = CleanCode(req.Code);
            if (code.Length > 0 && await _context.Branches.AnyAsync(b => b.Code == code))
                return ConflictCode(code);

            var branch = new Branch
            {
                Code = code.Length > 0 ? code : null,
                Name = name,
                City = Clean(req.City),
                Area = Clean(req.Area),
                Address = Clean(req.Address),
                Phone = Clean(req.Phone),
                Manager = Clean(req.Manager),
                IsActive = req.IsActive,
                Notes = Clean(req.Notes),
                CreatedAt = DateTime.Now
            };
            _context.Branches.Add(branch);
            if (!await SaveOrConflict(branch)) return ConflictCode(code);

            await _audit.Log("Create", "Branch", branch.Id, branch.Name);
            return Ok(ApiResponse<object>.Ok(new { branch.Id, branch.Code, branch.Name }, "تم إنشاء الفرع"));
        }

        [HttpPut("{id}")]
        [HasPermission("branches.manage")]
        public async Task<IActionResult> UpdateBranch(int id, [FromBody] BranchRequest req)
        {
            if (req == null) return BadRequest(ApiResponse<string>.Fail("الطلب فارغ"));
            var branch = await _context.Branches.FirstOrDefaultAsync(b => b.Id == id);
            if (branch == null) return NotFound(ApiResponse<string>.Fail("الفرع غير موجود"));

            var name = (req.Name ?? "").Trim();
            if (name.Length == 0) return BadRequest(ApiResponse<string>.Fail("اسم الفرع مطلوب"));

            var code = CleanCode(req.Code);
            if (code.Length > 0 && await _context.Branches.AnyAsync(b => b.Code == code && b.Id != id))
                return ConflictCode(code);

            branch.Name = name;
            branch.Code = code.Length > 0 ? code : null;
            branch.City = Clean(req.City);
            branch.Area = Clean(req.Area);
            branch.Address = Clean(req.Address);
            branch.Phone = Clean(req.Phone);
            branch.Manager = Clean(req.Manager);
            branch.IsActive = req.IsActive;
            branch.Notes = Clean(req.Notes);
            branch.UpdatedAt = DateTime.Now;
            if (!await SaveOrConflict(branch)) return ConflictCode(code);

            await _audit.Log("Update", "Branch", id, branch.Name);
            return Ok(ApiResponse<object>.Ok(new { branch.Id }, "تم تحديث الفرع"));
        }

        /// <summary>
        /// الحذف ممنوع والفرع مربوط بعملائه: المفتاح الأجنبي SET NULL وحده يعني أن
        /// حذف فرعٍ بالخطأ يُفقد آلاف العملاء انتماءهم بصمت. التعطيل هو البديل،
        /// فيبقى الفرع في السجل التاريخي ولا يظهر في المنتقيات الجديدة.
        /// </summary>
        [HttpDelete("{id}")]
        [HasPermission("branches.manage")]
        public async Task<IActionResult> DeleteBranch(int id)
        {
            var branch = await _context.Branches.FirstOrDefaultAsync(b => b.Id == id);
            if (branch == null) return NotFound(ApiResponse<string>.Fail("الفرع غير موجود"));

            var clients = await _context.Clients.CountAsync(c => c.BranchId == id);
            var towers = await _context.TowerSites.CountAsync(t => t.BranchId == id);
            if (clients > 0 || towers > 0)
            {
                var parts = new List<string>();
                if (clients > 0) parts.Add($"{clients} عميل");
                if (towers > 0) parts.Add($"{towers} برج");
                return BadRequest(ApiResponse<string>.Fail(
                    $"الفرع مربوط بـ {string.Join(" و", parts)} — انقلهم إلى فرع آخر أو عطّل الفرع"));
            }

            _context.Branches.Remove(branch);
            await _context.SaveChangesAsync();
            await _audit.Log("Delete", "Branch", id, branch.Name);
            return Ok(ApiResponse<object>.Ok(null, "تم حذف الفرع"));
        }

        /// <summary>
        /// إلحاق عملاء المدينة بالفرع — الجسر بين نصّفَي الوحدة: سجلات العملاء فيها
        /// مدينة نصية بلا فرع، ولا معنى لفرع لا يملك أحداً. لا يلمس عميلاً له فرع
        /// أصلاً، فلا يعيد توزيع من عيّنه موظف.
        /// </summary>
        [HttpPost("{id}/link-clients")]
        [HasPermission("branches.manage")]
        public async Task<IActionResult> LinkClients(int id, [FromBody] LinkClientsRequest req)
        {
            var branch = await _context.Branches.FirstOrDefaultAsync(b => b.Id == id);
            if (branch == null) return NotFound(ApiResponse<string>.Fail("الفرع غير موجود"));

            var wanted = Norm(!string.IsNullOrWhiteSpace(req?.City) ? req.City : branch.City);
            if (wanted.Length == 0)
                return BadRequest(ApiResponse<string>.Fail("حدّد مدينة للإلحاق أو املأ مدينة الفرع أولاً"));

            var targets = await _context.Clients
                .Where(c => c.BranchId == null && c.City != null && c.City != "")
                .Select(c => new { c.Id, c.City })
                .ToListAsync();

            var ids = targets.Where(c => Norm(c.City) == wanted).Select(c => c.Id).ToList();
            if (ids.Count == 0)
                return Ok(ApiResponse<object>.Ok(new { linked = 0 }, "لا عملاء بلا فرع في هذه المدينة"));

            await _context.Clients.Where(c => ids.Contains(c.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.BranchId, branch.Id));

            await _audit.Log("LinkClients", "Branch", id, $"{branch.Name} ← {ids.Count} عميل من {wanted}");
            return Ok(ApiResponse<object>.Ok(new { linked = ids.Count },
                $"أُلحق {ids.Count} عميل بالفرع {branch.Name}"));
        }

        /// <summary>
        /// إلحاق أبراج بالفرع (أو فصلها بـ unlink). البرج كان يُنسب لمدينة نصية حرة في
        /// Region؛ الفرع هو ما يجعل «أبراج فرع صحنايا» سؤالاً له جواب.
        /// </summary>
        [HttpPost("{id}/link-towers")]
        [HasPermission("branches.manage")]
        public async Task<IActionResult> LinkTowers(int id, [FromBody] LinkTowersRequest req)
        {
            var branch = await _context.Branches.FirstOrDefaultAsync(b => b.Id == id);
            if (branch == null) return NotFound(ApiResponse<string>.Fail("الفرع غير موجود"));

            var towerIds = req?.TowerIds?.Where(x => x > 0).Distinct().ToList() ?? new List<int>();
            if (towerIds.Count == 0)
                return BadRequest(ApiResponse<string>.Fail("حدّد الأبراج أولاً"));

            var known = await _context.TowerSites.Where(t => towerIds.Contains(t.Id))
                .Select(t => t.Id).ToListAsync();
            if (known.Count == 0)
                return BadRequest(ApiResponse<string>.Fail("الأبراج المحددة غير موجودة"));

            int? target = req.Unlink ? (int?)null : branch.Id;
            await _context.TowerSites.Where(t => known.Contains(t.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.BranchId, target));

            await _audit.Log(req.Unlink ? "UnlinkTowers" : "LinkTowers", "Branch", id,
                $"{branch.Name} ↔ {known.Count} برج");
            return Ok(ApiResponse<object>.Ok(new { moved = known.Count },
                req.Unlink ? $"فُصل {known.Count} برج عن الفرع {branch.Name}"
                           : $"أُلحق {known.Count} برج بالفرع {branch.Name}"));
        }

        // ==================== أدوات ====================

        private IActionResult ConflictCode(string code) =>
            BadRequest(ApiResponse<string>.Fail($"رمز الفرع «{code}» مستخدم لدى فرع آخر"));

        /// <summary>
        /// توحيد الصيغة للمقارنة فقط: حواف مقصوصة، مسافات داخلية مفرطة، وحالة الأحرف.
        /// لا يقرّب «دمشق» من «دمشق القديمة» — هاتان مدينتان مختلفتان عند موظف
        /// يُرسل فنياً، ودمجهما يُكلّف زيارة خطأ.
        /// </summary>
        private static string Norm(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            return Regex.Replace(s.Trim(), @"\s+", " ").ToLowerInvariant();
        }

        private static string Clean(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        private static string CleanCode(string s) =>
            string.IsNullOrWhiteSpace(s) ? "" : s.Trim().ToUpperInvariant();

        /// <summary>
        /// الفحص ثم الحفظ لا يكفي وحده: طلبان متزامنان يقرآن «الرمز غير مستخدم»
        /// معاً، فيسقط الثاني على القيد الفريد. الاستثناء يُعاد رسالةً للمستخدم بدل
        /// 500، لأن الفاحص هو واجهة الفروع نفسها.
        /// </summary>
        private async Task<bool> SaveOrConflict(Branch branch)
        {
            try
            {
                await _context.SaveChangesAsync();
                return true;
            }
            catch (DbUpdateException)
            {
                _context.Entry(branch).State = EntityState.Detached;
                return false;
            }
        }
    }

    public class BranchRequest
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public string City { get; set; }
        public string Area { get; set; }
        public string Address { get; set; }
        public string Phone { get; set; }
        public string Manager { get; set; }
        public bool IsActive { get; set; } = true;
        public string Notes { get; set; }
    }

    public class LinkClientsRequest
    {
        public string City { get; set; }
    }

    public class LinkTowersRequest
    {
        public List<int> TowerIds { get; set; }

        /// <summary>true = فصل الأبراج عن الفرع (BranchId يصبح فارغاً)</summary>
        public bool Unlink { get; set; }
    }

    /// <summary>سلّة مدينة: الصيغ المكتوبة يدوياً التي رُدّت إلى توحيدٍ واحد.</summary>
    internal class CityBucket
    {
        public string Key { get; set; }
        public int Clients { get; set; }
        public int Towers { get; set; }
        public int Branches { get; set; }

        public Dictionary<string, int> Variants { get; } = new();

        /// <summary>أكثر صيغة كُتبت شيوعاً هي ما يُعرض اسمًا للمدينة.</summary>
        public string Pretty => Variants.Count == 0
            ? Key
            : Variants
                .OrderByDescending(v => v.Value)
                .ThenBy(v => v.Key, StringComparer.Ordinal)
                .First().Key;

        public void AddVariant(string raw, int count)
        {
            Variants[raw] = Variants.TryGetValue(raw, out var n) ? n + count : count;
        }
    }
}
