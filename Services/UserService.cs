using System;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.DTOs;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace ISPSystem.Services{
    public class UserService
    {
        private readonly AppDbContext _context;
        private readonly PasswordService _password;
        private readonly AuditService _audit;
        private readonly RadiusService _radius;
        private readonly MikroTikService _mikroTik;
        private readonly PermissionService _permissions;
        private readonly BranchScopeService _branches;
        private readonly ILogger<UserService> _logger;

        public UserService(AppDbContext context, PasswordService password, AuditService audit, RadiusService radius, MikroTikService mikroTik, PermissionService permissions, BranchScopeService branches, ILogger<UserService> logger = null)
        {
            _context = context;
            _password = password;
            _audit = audit;
            _radius = radius;
            _mikroTik = mikroTik;
            _permissions = permissions;
            _branches = branches;
            _logger = logger ?? NullLogger<UserService>.Instance;
        }

        // ============= طرق الموظفين (Users) =============

        public async Task<object> GetAll(UserQuery query)
        {
            // بطاقةُ الموظف هويةٌ وعُدّةُ دخولٍ في آن: اسمٌ وهاتفٌ وبريدٌ ودورٌ
            // ومراكزٌ مُسندة إليه. المُقيَّدُ يرى موظفي مراكزه وحدهم، ومَن لا مركزَ له
            // (المالك نفسه) ليس من شؤونه. والترشيحُ قبل القطعِ لا بعده، وإلا قال
            // «٣٠٠ موظف» وأظهر ثلاثةً من مركزه.
            var users = _branches.Filter(_context.Users.AsQueryable(),
                await _branches.CurrentAsync(), u => u.BranchId);

            if (!string.IsNullOrEmpty(query.Search))
            {
                users = users.Where(x =>
                    x.Username.Contains(query.Search) ||
                    x.FullName.Contains(query.Search));
            }

            var total = await users.CountAsync();

            var data = await users
                // لا ترتيبَ قبل القطع هنا إطلاقاً: القاعدةُ تُعيد الصفوفَ بأيّ ترتيب،
                // فتتبدّل الصفحةُ الأولى بين نقرتين.
                .OrderBy(u => u.Id)
                .Skip(Paging.Offset(query.Page, query.PageSize))
                .Take(query.PageSize)
                .Select(u => new
                {
                    u.Id,
                    u.Username,
                    u.FullName,
                    u.Phone,
                    u.Email,
                    u.Role,
                    u.Status,
                    u.CreatedAt,
                    u.LastLogin,
                    u.BranchId,
                    u.BranchScope,
                    branchName = u.BranchId == null ? null : u.Branch.Name,
                    accessBranchIds = u.BranchAccesses.Select(a => a.BranchId).ToList()
                })
                .ToListAsync();

            return new
            {
                total,
                page = query.Page,
                pageSize = query.PageSize,
                data
            };
        }

        public async Task<User> GetById(int id)
        {
            return await _context.Users.FindAsync(id);
        }

        /// <summary>
        /// الدورُ الذي يُخزَّنُ: الرسمُ المعتمدُ من كتالوجِ الأدوارِ أو رفضٌ برمزِ 400.
        ///
        /// لا خفضَ على «Employee»: مجهولٌ يُطوى على دورٍ معروفٍ عقوبةٌ بلا حكمٍ، ومنْ
        /// حُفِظَ بدورٍ خارجَ الكتالوجِ لا يقرؤُ لهُ PermissionService قالباً ولا يفتحُ
        /// «[Authorize(Roles=…)]» باباً — يبانُ موظفاً صفرَ الصلاحياتِ ولا يبانُ أنَّ
        /// الكتابةَ كانتْ غلط. والرفضُ هنا لا في الشاشةِ وحدَها: للبابِ مستدعونَ غيرُها.
        ///
        /// كلُّ مرفوضٍ يُشهَدُ عليهِ في سجلِّ الأمانِ باسمِهِ مجرَّداً وبلا كلمةِ مرورٍ
        /// ولا بريدٍ ولا اسمِ موظفٍ — السؤالُ عن الدورِ لا عن صاحبِهِ.
        /// </summary>
        private async Task<string> ApprovedRoleAsync(string raw, string attempt)
        {
            if (StaffRoles.TryCanonical(raw, out var canonical)) return canonical;

            var shown = StaffRoles.Quoted(raw);
            await _audit.LogSecurity($"{attempt}/RoleRejected", "Denied",
                $"دورٌ خارجَ كتالوجِ الأدوارِ المسموحِ بكتابتِهِ: {shown}");
            throw Rejection.BadRequest($"دورٌ غيرُ معتمدٍ: {shown} — الأدوارُ المعتمدةُ: " +
                string.Join(" / ", StaffRoles.Catalog));
        }

        public async Task<User> Create(CreateUserDto dto)
        {
            if (await _context.Users.AnyAsync(u => u.Username == dto.Username))
                throw new Exception("اسم المستخدم موجود بالفعل");

            // الدورُ يُقرَّرُ قبلَ بناءِ الصفِّ: موظفٌ وُلِدَ بدورٍ لا قالبَ لهُ بطاقةٌ
            // بلا أبوابٍ تُفتحُ، ومن يُخبَّرُ عنهُ بعدَ الحفظِ لا يُصلَحُ إلا بالحذفِ.
            var role = await ApprovedRoleAsync(dto.Role, "Users/Create");

            var user = new User
            {
                Username = dto.Username,
                Password = _password.Hash(dto.Password),
                FullName = dto.FullName,
                Phone = dto.Phone,
                Email = dto.Email,
                Role = role,
                Status = "Active",
                CreatedAt = DateTime.Now
            };

            await ApplyBranchAsync(user, dto.BranchId, dto.BranchScope);

            _context.Users.Add(user);
            await _context.SaveChangesAsync();
            await _audit.Log("Create", "User", user.Id);

            // الموظّف الجديد يولد بجيبيه: قبضُه المباشر يُقيَّد في عهدته ثم يُصفّى،
            // لا في الصندوق المشترك — فجردُ كل يدٍ يبقى منفصلاً من أول ليرة.
            var wallets = await CustodyBoxes.EnsureForUserAsync(_context, user);
            if (wallets > 0)
                _logger.LogInformation("أُنشئت {Count} عهدةٌ للموظّف {User}", wallets, user.Username);

            return user;
        }

        public async Task<User> Update(int id, UpdateUserDto dto)
        {
            var user = await _context.Users.FindAsync(id);
            if (user == null) return null;

            // القرارُ قبلَ الكتابةِ: «SaveChangesAsync» ليستْ الحفظَ الوحيدَ في المسارِ،
            // فسطرُ الأمانِ الذي يكتبُهُ الحارسُ يحفظُ معهُ ما على المتتبِّعِ من تعديلٍ.
            // لو تأخَّرَ قرارُ الدورِ إلى أسفلِ الدالةِ لَمضى الاسمُ والهاتفُ والبريدُ مع
            // دورٍ مرفوضٍ — بطاقةٌ نصفُها مقبولٌ لا يقولُ بها أحدٌ ولا تُرَدُّ بطلبٍ واحدٍ.
            // غائبٌ أو مسافةٌ وحدَها = لا تبديلَ للدورِ (عقدُ الشاشةِ القائمُ لا يُمسّ)،
            // ومعتمدٌ = يُخزَّنُ برسمِ الكتالوجِ لا كما وُصِلَ، ومجهولٌ = رفضٌ لا خفضٌ.
            var role = string.IsNullOrWhiteSpace(dto.Role)
                ? user.Role
                : await ApprovedRoleAsync(dto.Role, "Users/Update");

            user.FullName = dto.FullName;
            user.Phone = dto.Phone;
            user.Email = dto.Email;
            user.Role = role;
            if (!string.IsNullOrWhiteSpace(dto.Status))
                user.Status = dto.Status;
            var passwordReplaced = !string.IsNullOrWhiteSpace(dto.Password);
            if (passwordReplaced)
                user.Password = _password.Hash(dto.Password);

            // الانتماء إلى المراكز: 0/سالِب = بلا فرع (يُنسَب المجهول، لا يُخترع واحد).
            await ApplyBranchAsync(user, dto.BranchId, dto.BranchScope);

            await _context.SaveChangesAsync();

            // جيبا العهدة يُطمأنُ عليهما مع كل تعديل: من عُيّن بعد إقلاعٍ سابقٍ بلا
            // جيبٍ يُدرَك هنا، ومن نُقل بين المراكز تنتقل عهدته معه.
            await CustodyBoxes.EnsureForUserAsync(_context, user);

            // كلمةُ المرورِ جزءٌ من البطاقةِ لا زينةٌ فيها: بلا هذهِ التفاصيلِ لا يجدُ
            // من يسألُ «هل بُدِّلتْ كلمةُ مرورِ هذا الحسابِ يومَ كذا؟» غيرَ سطرٍ يقولُ
            // إنَّ البطاقةَ لُمِسَتْ. والعددُ مكتوبٌ بلا تسميةِ سرٍّ لاتينيةٍ قبلَهُ لأنَّ
            // الصاحيَ يمسحُ القيمةَ التي تحتَ تلكَ التسميةِ، فيبقى السطرُ يعدُّ بلا عددٍ (#277 #278).
            await _audit.Log("Update", "User", user.Id, passwordReplaced
                ? $"بُدِّلت كلمةُ المرورِ مع بقيةِ البطاقةِ ({dto.Password.Trim().Length} محرفاً) — ولا تُخزَّنُ في السجلِّ"
                : "بلا تبديلِ كلمةِ المرورِ");

            if (dto.BranchIds != null)
                await SetBranchAccessesAsync(id, dto.BranchIds);
            // النطاق مخبَّس كالصلاحيات: من أُسند إلى مركز للتوّ يجب أن يراه في
            // طلبه التالي لا بعد خمس دقائق، وإلا أصرّ الواجهة على «لا عملاء».
            _branches.Invalidate(id);

            // تخصيص صلاحيات إن أُرسلت
            if (dto.Permissions != null)
            {
                await _permissions.SetUserPermissionsAsync(id, dto.Permissions.Select(p => new UserPermissionItem
                {
                    Code = p.Code,
                    IsGranted = p.IsGranted
                }));
            }
            else
            {
                _permissions.InvalidateUser(id);
            }

            return user;
        }

        /// <summary>
        /// كلمة واحدة تقبلها المنصة: All أو Assigned. ما عداها يُرد All لا يُخزَّن
        /// كما كُتب، لأن «assigned» بحرف صغير أو «all » بمسافة تسقط الموظّف في نطاقٍ
        /// لا يريده المدير بالضبط لا في وضعٍ يقصده.
        /// وهي كلمةٌ عامِدةٌ لأن حارسَ البابِ يسألُ «هل تحرَّك النطاقُ؟» بنفسِ المقياسِ:
        /// لو نُقلَ الشرطُ إلى المتحكّمِ بحرفِهِ انفصلَ الحارسُ عنِ الكاتبِ عندَ حالةٍ رابعةٍ.
        /// </summary>
        public static string NormalizeScope(string s) =>
            string.Equals((s ?? "").Trim(), "Assigned", StringComparison.OrdinalIgnoreCase) ? "Assigned" : "All";

        /// <summary>
        /// المراكزُ المفوَّضُ بها صراحةً دونَ الفرعِ الأمِّ: هو عينُ ما تُرجعُهُ قائمةُ
        /// الموظفينَ تحتَ «accessBranchIds»، فُسؤالُ البابِ «هل حرَّكَ الطلبُ تفويضاً؟»
        /// يُقاسُ على ما تراه الشاشةُ لا على ما تُخمِّنُهُ طبقةٌ أخرى. قراءةٌ بلا كتابةٍ.
        /// </summary>
        public async Task<List<int>> BranchAccessIdsAsync(int userId) =>
            await _context.UserBranchAccesses.AsNoTracking()
                .Where(a => a.UserId == userId)
                .Select(a => a.BranchId)
                .ToListAsync();

        /// <summary>
        /// الإسناد والتقييد في موضعٍ واحد يمرّ منه الإنشاء والتعديل: مسارٌ يقبل الفرع
        /// وغيره يبتلعه بصمت يعني موظفاً نطاقُه «All» يظنّه المدير مُسنداً إلى مركز.
        /// فرعٌ غير موجود خطأٌ مسموع لا تجاهل — الإدارة هنا قرارٌ إداري لا زينة.
        /// </summary>
        private async Task ApplyBranchAsync(User user, int? branchId, string scope)
        {
            if (branchId.HasValue)
            {
                if (branchId.Value <= 0) user.BranchId = null;
                else
                {
                    var exists = await _context.Branches.AnyAsync(b => b.Id == branchId.Value);
                    if (!exists) throw new Exception($"الفرع {branchId.Value} غير موجود");
                    user.BranchId = branchId.Value;
                }
            }
            if (!string.IsNullOrWhiteSpace(scope))
                user.BranchScope = NormalizeScope(scope);
        }

        /// <summary>
        /// التفويض بمراكز إضافية يُستبدل لا يُضاف إليه: شاشة الإسناد تعرض الحالة كلها،
        /// فزيادةٌ على ما يرى المستخدم تعني مركزاً مفوّضاً لا يظهر في شاشته ولا يُعرف
        /// كيف يُزال. المراكز غير الموجودة تُتجاهل بعد حفظ الصف: لا سبب لفشل
        /// تعديل اسم الموظّف لأن فرعاً حُذف من وراء الظهور.
        /// </summary>
        private async Task SetBranchAccessesAsync(int userId, List<int> branchIds)
        {
            var wanted = (branchIds ?? new List<int>()).Where(b => b > 0).Distinct().ToList();
            var existing = await _context.UserBranchAccesses
                .Where(a => a.UserId == userId).ToListAsync();

            if (wanted.Count > 0)
            {
                var known = await _context.Branches.Where(b => wanted.Contains(b.Id))
                    .Select(b => b.Id).ToListAsync();
                wanted = wanted.Where(known.Contains).ToList();
            }

            var drop = existing.Where(a => !wanted.Contains(a.BranchId)).ToList();
            _context.UserBranchAccesses.RemoveRange(drop);

            var have = existing.Select(a => a.BranchId).ToHashSet();
            foreach (var b in wanted.Where(b => !have.Contains(b)))
                _context.UserBranchAccesses.Add(new UserBranchAccess
                {
                    UserId = userId,
                    BranchId = b,
                    CreatedAt = DateTime.Now
                });

            await _context.SaveChangesAsync();
        }

        public async Task<bool> Delete(int id)
        {
            var user = await _context.Users.FindAsync(id);
            if (user == null) return false;

            _context.Users.Remove(user);
            await _context.SaveChangesAsync();
            await _audit.Log("Delete", "User", user.Id);
            _branches.Invalidate(id);

            // نطاقُ المركزِ يُسقَطُ ولا تُسقَطُ قائمةُ الصلاحياتِ: الصفُّ ماتَ لكنَّ
            // «perm:user:{Id}» يعيشُ خمسَ دقائقَ يقرَأُها حارسُ الطلبِ لمن يَحمِلُ رقمَهُ،
            // فتُغلَقُ البطاقةُ ويُترَكُ الدفترُ مفتوحاً خمسَ دقائقَ بيدِ مَن لا بطاقةَ لهُ.
            _permissions.InvalidateUser(id);
            return true;
        }

        // ============= طرق العملاء (Clients) =============

        public object GetAllClients(ClientQuery query)
        {
            var clients = _context.Clients.AsQueryable();

            if (!string.IsNullOrEmpty(query.Search))
            {
                clients = clients.Where(c =>
                    c.Username.Contains(query.Search) ||
                    c.FullName.Contains(query.Search) ||
                    c.Phone.Contains(query.Search) ||
                    c.NationalId.Contains(query.Search));
            }

            if (!string.IsNullOrEmpty(query.Status))
            {
                clients = clients.Where(c => c.Status == query.Status);
            }

            var total = clients.Count();

            var data = clients
                .OrderBy(c => c.Id)
                .Skip(Paging.Offset(query.Page, query.PageSize))
                .Take(query.PageSize)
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
                    c.NationalId
                })
                .ToList();

            return new
            {
                total,
                page = query.Page,
                pageSize = query.PageSize,
                data
            };
        }

        public async Task<Client> GetClientById(int id)
        {
            return await _context.Clients
                .Include(c => c.Subscriptions)
                .ThenInclude(s => s.Plan)
                .FirstOrDefaultAsync(c => c.Id == id);
        }

        public static string ValidateNetworkFields(string macAddress, string ipAddress)
        {
            var mac = (macAddress ?? "").Trim();
            if (mac.Length > 0 && !Regex.IsMatch(mac,
                @"^(?:[0-9A-Fa-f]{2}([:-])(?:[0-9A-Fa-f]{2}\1){4}[0-9A-Fa-f]{2}|[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}|[0-9A-Fa-f]{12})$"))
                return "عنوان MAC غير صالح";

            var ip = (ipAddress ?? "").Trim();
            if (ip.Length > 0 && !IPAddress.TryParse(ip, out _))
                return "عنوان IP غير صالح";

            return null;
        }

        // قراءةُ السرعةِ تُجرى قبلَ أيِّ كتابةٍ: عميلٌ نِصفُهُ في القاعدةِ وبطاقَتُهُ في
        // الراديوس لا تُقرأُ أسوأُ من عميلٍ لم يُنشأْ.
        private static void AssertRouterReadableSpeed(string speed, string source)
        {
            try
            {
                RadiusService.NormalizeRateOrThrow(speed);
            }
            catch (ArgumentException ex)
            {
                throw new Exception($"سرعة {source} لا يقرؤُها الراديوس — عدِّلْها في الباقةِ. ({ex.Message})");
            }
        }

        // ========== 🔥 إنشاء عميل مع RADIUS كمسؤول رئيسي فقط ==========
        // RadiusApplied تُخبِرُ المتصلَ أنَّ الكتابةَ بلغتْ: بدونِها يكونُ الردُّ «أُضيفَ إلى
        // RADIUS» والبطاقةُ لا وجودَ لها، وهي أوسعُ فجواتِ الصمتِ لأنَّ الإنشاءَ أكثرُ عملٍ يدويٍّ.
        public async Task<(Client Client, bool RadiusApplied)> CreateClient(CreateClientDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.NationalId) || dto.NationalId.Length != 11 || !dto.NationalId.All(char.IsDigit))
                throw new Exception("الرقم الوطني يجب أن يكون 11 خانة رقمية");

            if (string.IsNullOrWhiteSpace(dto.Phone))
                throw new Exception("رقم الهاتف مطلوب");

            var networkError = ValidateNetworkFields(dto.MacAddress, dto.IpAddress);
            if (networkError != null) throw new Exception(networkError);

            // الاسم: FullName أو FirstName + LastName
            var hasFull = !string.IsNullOrWhiteSpace(dto.FullName);
            var hasParts = !string.IsNullOrWhiteSpace(dto.FirstName) || !string.IsNullOrWhiteSpace(dto.LastName);
            if (!hasFull && !hasParts)
                throw new Exception("الاسم مطلوب (الاسم الكامل أو الاسم الأول والأخير)");

            // الباقة أو اشتراك مجاني
            Plan plan = null;
            int durationDays;
            decimal price;
            string speed;

            if (dto.FreeSubscription)
            {
                // أول إنشاء: يوم واحد فقط حتى التجديد (حتى لو اشتراك مجاني)
                durationDays = 1;
                price = 0;
                speed = string.IsNullOrWhiteSpace(dto.FreeSpeed) ? "2M/2M" : dto.FreeSpeed;
                AssertRouterReadableSpeed(speed, "الاشتراك المجاني");
                if (dto.PlanId.HasValue && dto.PlanId.Value > 0)
                    plan = await _context.Plans.FindAsync(dto.PlanId.Value);
                // باقة مجانية وهمية لتجنب FK PlanId = 0
                if (plan == null)
                {
                    plan = await _context.Plans.FirstOrDefaultAsync(p => p.Name == "اشتراك مجاني");
                    if (plan == null)
                    {
                        plan = new Plan
                        {
                            Name = "اشتراك مجاني",
                            Speed = speed,
                            Price = 0,
                            DurationDays = durationDays,
                            Description = "باقة مجانية تلقائية",
                            IsActive = true,
                            SortOrder = 999
                        };
                        _context.Plans.Add(plan);
                        await _context.SaveChangesAsync();
                    }
                    else
                    {
                        // حدّث السرعة حسب الطلب
                        plan.Speed = speed;
                        plan.DurationDays = durationDays;
                        await _context.SaveChangesAsync();
                    }
                }
            }
            else
            {
                if (!dto.PlanId.HasValue || dto.PlanId.Value <= 0)
                    throw new Exception("يجب اختيار باقة صحيحة");
                plan = await _context.Plans.FindAsync(dto.PlanId.Value);
                if (plan == null)
                    throw new Exception("الخطة غير موجودة");
                // عند الإنشاء لأول مرة: يوم تجريبي واحد فقط حتى يتم التجديد
                durationDays = 1;
                price = 0; // لا تحصيل عند الإنشاء — التحصيل عند التجديد
                speed = plan.Speed;
                // لا سقفَ صامتَ: باقةٌ سرعتُها فارغةٌ أو لا يقرؤُها RouterOS خطأٌ هنا،
                // لا مشتركٌ «نشِطٌ» مقيَّدٌ على ميغا واحدةٍ.
                AssertRouterReadableSpeed(speed, $"الباقة «{plan.Name}»");
            }

            // اسم المستخدم: {nationalId}-{N}@sham.net حيث N أكبر رقم موجود + 1
            var username = await GenerateUniqueUsernameAsync(dto.NationalId, dto.Username);

            var plainPassword = !string.IsNullOrWhiteSpace(dto.Password)
                ? dto.Password
                : RandomPasswordService.GenerateClientPassword();
            var hashedPassword = _password.Hash(plainPassword);

            // عميلٌ جديدٌ: يومٌ واحدٌ حتى ظهرِ الغدِ، والحسابُ في صاحبتِهِ الوحيدةِ
            // لا في نسخةٍ ثانيةٍ منه هنا — وإلا تحرّكَتِ اللحظةُ في ملفٍ ولم تتحرّكْ في الآخرِ.
            var endDate = SubscriptionService.EndAtNoon(DateTime.Now, Math.Max(1, durationDays));

            if (string.IsNullOrWhiteSpace(dto.NationalId) || dto.NationalId.Length != 11 || !dto.NationalId.All(char.IsDigit))
                throw new Exception("الرقم الوطني يجب أن يكون 11 خانة رقمية");

            if (string.IsNullOrWhiteSpace(dto.IdFrontImage) || string.IsNullOrWhiteSpace(dto.IdBackImage))
                throw new Exception("صور الهوية (الوجه الأمامي والخلفي) مطلوبة");

            var fullName = !string.IsNullOrWhiteSpace(dto.FullName)
                ? dto.FullName.Trim()
                : $"{dto.FirstName} {dto.LastName}".Trim();

            // رقم عقد فريد تلقائياً إن لم يُرسل
            var contractNumber = !string.IsNullOrWhiteSpace(dto.ContractNumber)
                ? dto.ContractNumber.Trim()
                : await GenerateUniqueContractNumberAsync();

            // ربط السيرفر: من الـ DTO أو تلقائياً حسب المدينة/المنطقة
            int? serverId = dto.MikroTikServerId;
            if (!serverId.HasValue || serverId.Value <= 0)
            {
                serverId = await ResolveServerIdByCityAsync(dto.City);
            }
            else
            {
                var exists = await _context.MikroTikDevices.AnyAsync(d => d.Id == serverId.Value);
                if (!exists)
                    throw new Exception("سيرفر MikroTik المحدد غير موجود");
            }

            // الفرعُ كيانٌ مستقلّ عن الراوتر: فرعٌ باسمٍ لا وجود له يُرفض هنا، لأن
            // تمريره كان يخزّن BranchId معلّقاً على صف محذوف فلا يظهر العميل في
            // تقرير فرعٍ ولا في «بلا فرع».
            int? branchId = dto.BranchId.HasValue && dto.BranchId.Value > 0 ? dto.BranchId.Value : null;
            if (branchId.HasValue && !await _context.Branches.AnyAsync(b => b.Id == branchId.Value))
                throw new Exception("الفرع المحدد غير موجود");

            // نقطةُ الاستقبال نوعٌ واحد لا حقلان: صحنٌ بعنوانه أو علبةٌ بنقطتها ورقمها.
            // وجودُ النقطة يُسأل هنا، فتمريرُ رقمٍ لا يصفه شيء يترك مشتركاً معلَّقاً
            // على نقطةٍ محذوفة — وهو السؤال الذي يُجيب عنه الفني ساعة العطل.
            var receiveError = ReceivePoint.Validate(dto.ReceiveType, dto.DishIp,
                dto.DistributionPointId, dto.BoxNumber);
            if (receiveError != null) throw new Exception(receiveError);

            var receiveType = ReceivePoint.NormalizeType(dto.ReceiveType);
            int? pointId = receiveType == ReceivePoint.Box ? dto.DistributionPointId : null;
            if (pointId.HasValue && !await _context.DistributionPoints.AnyAsync(p => p.Id == pointId.Value))
                throw new Exception("نقطة التوزيع غير موجودة — أضفها من شاشة «نقاط التوزيع»");

            var client = new Client
            {
                Username = username,
                Password = hashedPassword,
                FullName = fullName,
                FirstName = dto.FirstName,
                LastName = dto.LastName,
                DisplayName = dto.DisplayName ?? fullName,
                Title = dto.Title,
                Phone = dto.Phone,
                Email = !string.IsNullOrWhiteSpace(dto.Email) ? dto.Email : username,
                NationalId = dto.NationalId,
                Address = dto.Address ?? "",
                Status = dto.IsActive ? "Active" : "Suspended",
                CreatedAt = DateTime.Now,
                MacAddress = !string.IsNullOrWhiteSpace(dto.MacAddress)
                    ? dto.MacAddress.Trim()
                    : RandomPasswordService.GenerateRandomMacAddress(),
                IpAddress = !string.IsNullOrWhiteSpace(dto.IpAddress)
                    ? dto.IpAddress.Trim()
                    : RandomPasswordService.GenerateRandomIpAddress(),
                FatherName = dto.FatherName,
                MotherName = dto.MotherName,
                Gender = dto.Gender,
                BirthDate = dto.BirthDate,
                BirthPlace = dto.BirthPlace,
                City = dto.City,
                Area = dto.Area,
                Street = dto.Street,
                Apartment = dto.Apartment,
                ContractNumber = contractNumber,
                Notes = dto.Notes,
                SecondaryPhone = dto.SecondaryPhone,
                PaymentStatus = dto.PaymentStatus ?? "Pending",
                IdFrontImage = dto.IdFrontImage,
                IdBackImage = dto.IdBackImage,
                ContractFrontImage = dto.ContractFrontImage,
                ContractBackImage = dto.ContractBackImage,
                HasFreeSubscription = dto.FreeSubscription,
                FreeSpeed = dto.FreeSubscription ? (dto.FreeSpeed ?? "2M/2M") : null,
                MikroTikServerId = serverId,
                BranchId = branchId,
                ReceiveType = receiveType,
                DishIp = receiveType == ReceivePoint.Dish ? dto.DishIp.Trim() : null,
                DistributionPointId = pointId,
                BoxNumber = receiveType == ReceivePoint.Box ? dto.BoxNumber.Trim() : null
            };

            using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                // 1. حفظ العميل
                _context.Clients.Add(client);
                await _context.SaveChangesAsync();

                // 2. إنشاء الاشتراك
                // يدٌ واحدةٌ على السطورِ الثلاثةِ الجديدةِ: مَن أدخلَ مشتركاً من الشاشةِ
                // هو مَن فعّلَ بطاقَتَهُ وأصدرَ فاتورتَها وقبَضَ مالَها، فتُقرَأُ المرّةُ
                // من التوكنِ مرةً وتُكتَبُ حيثَ يجبُ أن تُعرَفَ كلُّ سطرٍ عليها.
                var actor = _branches.CurrentUserId();
                var subscription = new Subscription
                {
                    ClientId = client.Id,
                    PlanId = plan!.Id,
                    StartDate = DateTime.Now,
                    EndDate = endDate,
                    IsActive = true,
                    Status = "Active",
                    PaidAmount = price,
                    ActivatedByUserId = actor
                };
                _context.Subscriptions.Add(subscription);
                await _context.SaveChangesAsync();

                // 3. إنشاء الفاتورة
                var invoice = new Invoice
                {
                    InvoiceNumber = await InvoiceService.NextNumber(_context, "INV", client.Id),
                    ClientId = client.Id,
                    SubscriptionId = subscription.Id,
                    SubTotal = price,
                    Tax = 0,
                    Discount = 0,
                    Total = price,
                    Date = DateTime.Now,
                    DueDate = DateTime.Now.AddDays(7),
                    IsPaid = true,
                    PaidAt = DateTime.Now,
                    Status = "Paid",
                    CreatedByUserId = actor
                };
                _context.Invoices.Add(invoice);
                await _context.SaveChangesAsync();

                // 4. إنشاء الدفعة
                var payment = new Payment
                {
                    ClientId = client.Id,
                    SubscriptionId = subscription.Id,
                    InvoiceId = invoice.Id,
                    Amount = price,
                    Date = DateTime.Now,
                    PaymentMethod = dto.PaymentMethod ?? "Cash",
                    Status = "Completed",
                    CreatedByUserId = actor
                };
                _context.Payments.Add(payment);
                await _context.SaveChangesAsync();

                await transaction.CommitAsync();
                await _audit.Log("Create", "Client", client.Id);

                // ========== 🟢 RADIUS فقط (المسؤول الرئيسي عن الاتصال والسرعة) ==========
                // CreateUser يكنش radcheck/radreply للاسم ثم يعيد بناءهما، فكل رحلة ثانية
                // هنا كانت تكراراً حرفياً للأولى (حذف + ٨ إدراج زائدة) لا تضيف إشي.
                bool radiusApplied;
                string radiusFault = null;
                try
                {
                    // النصُّ يذهبُ كما هو: مُجمِّعُ RadiusService هو المُحلِّلُ الوحيدُ،
                    // وتكرارُ .Replace هنا كانَ يُسقطُ «Mb/s» فيصمتُ الحدُّ.
                    radiusApplied = await _radius.CreateUser(
                        client.Username,
                        plainPassword,
                        speed,
                        endDate,
                        plan?.QuotaGB
                    );
                }
                catch (Exception ex)
                {
                    radiusApplied = false;
                    radiusFault = ex.Message;
                }
                if (!radiusApplied)
                {
                    // الصفُّ في Clients والتسجيلُ في radcheck لا يُكتبانِ معاً: فالصفُّ يُرى
                    // في اللوحةِ خضراءَ والمشتركُ لا يدخلُ، ولا أثرَ للكسرِ إن لم يُذكَرْ هنا.
                    await _audit.Log("CreateRadius", "Client", client.Id,
                        $"لم تُكتَبْ بطاقةُ RADIUS لـ {client.Username} (rate={speed})" +
                        (radiusFault == null ? "" : $" — {radiusFault}") +
                        "؛ العميلُ في النظامِ ولا سبيلَ له إلى الشبكةِ حتى تُفعَّلَ بطاقةٌ أو يُجدَّدَ اشتراكٌ",
                        "Warning");
                }

                // ========== تم حذف إضافة MikroTik PPP Secret عمداً ==========
                // المايكروتيك يجب أن يعتمد على RADIUS فقط (use-radius=yes)

                // ❌ لا تضف المستخدم محلياً في MikroTik
                // MikroTik يجب أن يكون مضبوطاً على RADIUS Authentication فقط
                // ========== MikroTik Secrets (مؤقت) ==========


                // إرجاع كلمة المرور العادية (مرة واحدة فقط)
                client.Password = plainPassword;
                return (client, radiusApplied);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                // أُلغيَ كلُّ ما نُفِّذَ: لا بطاقةَ RADIUSُ ولا مشترِكٌ نصفُ موجودٍ.
                //stdout لا يقرأُهُ أحدٌ في حاويةٍ، فالسجلُّ هو الذي يسمّي من فشلَ ولماذا.
                _logger.LogError(ex, "إنشاءُ المشتركِ {User}: أُلغيَ كلُّ ما نُفِّذَ من المعاملةِ ولم يُحفظْ شيءٌ.", dto?.Username);
                throw new Exception($"فشل إنشاء العميل: {ex.Message}");
            }
        }

        // تحديث معلومات الشبكة للعميل
        public async Task<bool> UpdateClientNetworkInfo(int clientId, string macAddress, string ipAddress)
        {
            var client = await _context.Clients.FindAsync(clientId);
            if (client == null)
                return false;

            if (!string.IsNullOrEmpty(macAddress))
                client.MacAddress = macAddress;

            if (!string.IsNullOrEmpty(ipAddress))
                client.IpAddress = ipAddress;

            await _context.SaveChangesAsync();
            return true;
        }

        // حذف عميل
        public async Task<bool> DeleteClient(int id)
        {
            var client = await _context.Clients.FindAsync(id);
            if (client == null) return false;

            _context.Clients.Remove(client);
            await _context.SaveChangesAsync();
            await _audit.Log("Delete", "Client", id);
            return true;
        }

        /// <summary>
        /// يولّد اسم مستخدم فريداً بالشكل: {nationalId}-{N}@sham.net
        /// حيث N هو أكبر رقم مستخدم لنفس الرقم الوطني + 1
        /// </summary>
        public async Task<string> GenerateUniqueUsernameAsync(string nationalId, string preferredUsername = null)
        {
            if (string.IsNullOrWhiteSpace(nationalId) || nationalId.Length != 11)
                throw new Exception("الرقم الوطني غير صالح");

            // إن وُجد اسم مفضّل وغير مستخدم — استخدمه
            if (!string.IsNullOrWhiteSpace(preferredUsername))
            {
                var preferred = preferredUsername.Trim();
                if (!await IdentityTakenByCardAsync(preferred))
                {
                    // البطاقةُ حرّة لا تعني الشبكةَ حرّة: قد يكون الاسم حساباً على
                    // RADIUS لا بطاقة له (استعادةُ قاعدة، أو يدٌ كتبته). CreateUser
                    // يمحوا أسطر الاسم أولًا، فتمريرُه صامتًا يعني مشتركَ جارٍ فقدَ
                    // كلمتَه وحدَّه ببطاقةٍ جديدة.
                    var (known, alive) = await IdentityAliveInRadiusAsync(preferred);
                    if (known && alive)
                        throw new Exception(
                            $"«{preferred}» هويةٌ حيّة في RADIUS بلا بطاقة مشترك — لا تُسلَم شبكةُ جارٍ ليدٍ جديدة؛ " +
                            "احذف الحساب من RADIUS أو اترك النظام يولّد اسماً");
                    return preferred;
                }
            }

            // استخراج أقصى رقم تسلسلي من أسماء المستخدمين المرتبطة بنفس الرقم الوطني
            var existingUsernames = await _context.Clients
                .Where(c => c.NationalId == nationalId || c.Username.StartsWith(nationalId + "-"))
                .Select(c => c.Username)
                .ToListAsync();

            int maxSeq = 0;
            var prefix = nationalId + "-";
            foreach (var u in existingUsernames)
            {
                if (string.IsNullOrEmpty(u)) continue;
                // صيغة متوقعة: 03310011711-2@sham.net
                var at = u.IndexOf('@');
                var core = at > 0 ? u.Substring(0, at) : u;
                if (!core.StartsWith(prefix)) continue;
                var seqPart = core.Substring(prefix.Length);
                if (int.TryParse(seqPart, out var n) && n > maxSeq)
                    maxSeq = n;
            }

            for (var sequence = maxSeq + 1; sequence <= maxSeq + 500; sequence++)
            {
                var candidate = $"{nationalId}-{sequence}@sham.net";
                if (await IdentityTakenByCardAsync(candidate)) continue;
                var (known, alive) = await IdentityAliveInRadiusAsync(candidate);
                if (known && alive) continue;
                return candidate;
            }

            throw new Exception($"لا اسمَ حرّ للرقم الوطني {nationalId} — الرُقمُ التسلسليةُ مستعملةٌ في الشبكة كلها");
        }

        /// <summary>
        /// هل أخذت بطاقةٌ هذه الهوية؟ الاسمُ كما كُتب ومجرَّدُ realmِه كلاهما هويةٌ
        /// واحدة عند اللوحة وعند الراوتر، فمقارنةُ العمود وحدها تترك بطاقتين لاشتراكٍ واحد.
        /// </summary>
        private async Task<bool> IdentityTakenByCardAsync(string username)
        {
            var bare = RadiusService.IdentityKey(username);
            return await _context.Clients.AnyAsync(c =>
                c.Username == username || c.Username == bare ||
                (c.Username != null && c.Username.StartsWith(bare + "@")));
        }

        /// <summary>
        /// هل لهذه الهوية بابٌ مفتوحٌ في الشبكة؟ السطرُ المعطَّل بـ Auth-Type Reject ليس
        /// حساباً حيّاً — فمن مُسحت بطاقتُه تركَ اسمَه متاحاً لجارٍ جديد، وإلا توقّف البيع
        /// على أسماء أموات. Known=false تعني تعذّر السؤال (قاعدة موصدة) لا الغياب، فمنعُ
        /// إنشاءٍ على شكٍّ يوقف بيعاً صحيحاً بلا سببٍ عند العميل.
        /// </summary>
        private async Task<(bool Known, bool Alive)> IdentityAliveInRadiusAsync(string username)
            => await _radius.IsAliveIdentityAsync(username);

        /// <summary>
        /// رقم عقد فريد: 6 خانات رقمية فقط (مثال: 000001)
        /// </summary>
        public async Task<string> GenerateUniqueContractNumberAsync()
        {
            var existing = await _context.Clients
                .Where(c => c.ContractNumber != null && c.ContractNumber != "")
                .Select(c => c.ContractNumber)
                .ToListAsync();

            int max = 0;
            foreach (var cn in existing)
            {
                if (int.TryParse(cn, out var n) && n > max)
                    max = n;
            }

            int next = max + 1;
            if (next < 1) next = 1;
            if (next > 999999)
                throw new Exception("تم استنفاد أرقام العقود (الحد الأقصى 999999)");

            string contract;
            do
            {
                contract = next.ToString("D6"); // 000001, 000002, ...
                next++;
            } while (await _context.Clients.AnyAsync(c => c.ContractNumber == contract));

            return contract;
        }

        /// <summary>للواجهة: الحصول على اسم المستخدم التالي ورقم العقد التالي</summary>
        public async Task<object> GetNextClientIdentifiers(string nationalId)
        {
            if (string.IsNullOrWhiteSpace(nationalId) || nationalId.Length != 11 || !nationalId.All(char.IsDigit))
                throw new Exception("الرقم الوطني يجب أن يكون 11 خانة رقمية");

            var username = await GenerateUniqueUsernameAsync(nationalId);
            var contractNumber = await GenerateUniqueContractNumberAsync();
            return new { username, contractNumber };
        }

        /// <summary>
        /// إيجاد سيرفر MikroTik حسب المدينة/المنطقة (Region).
        /// الأولوية: مفعّل + أونلاين → مفعّل → أي سيرفر في المنطقة.
        /// </summary>
        public async Task<int?> ResolveServerIdByCityAsync(string city)
        {
            if (string.IsNullOrWhiteSpace(city))
                return null;

            var region = city.Trim();
            var candidates = await _context.MikroTikDevices
                .Where(d => d.Region != null && d.Region == region)
                .ToListAsync();

            if (candidates.Count == 0)
            {
                // مطابقة غير حساسة لحالة الأحرف / مسافات
                candidates = await _context.MikroTikDevices
                    .Where(d => d.Region != null)
                    .ToListAsync();
                candidates = candidates
                    .Where(d => string.Equals(d.Region.Trim(), region, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            if (candidates.Count == 0)
                return null;

            var preferred =
                candidates.FirstOrDefault(d => d.IsEnabled && (d.IsOnline || d.Status == "Online"))
                ?? candidates.FirstOrDefault(d => d.IsEnabled)
                ?? candidates.FirstOrDefault();

            return preferred?.Id;
        }
    }
}