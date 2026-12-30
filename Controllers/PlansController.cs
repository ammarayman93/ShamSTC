using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using ISPSystem.Helpers;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System;

namespace ISPSystem.backend.Controllers
{
    [ApiController]
    [Route("api/plans")]
    [Authorize(Policy = "Staff")]
    public class PlansController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly RadiusService _radius;

        public PlansController(AppDbContext context, AuditService audit, RadiusService radius)
        {
            _context = context;
            _audit = audit;
            _radius = radius;
        }

        // المصْدَرُ أصدقُ مكانٍ للإمساكِ بالخطأِ: باقةٌ سرعةٌ لا يقرؤُها RouterOS كانتْ
        // تُحفَظُ ثمَّ تصمتُ على حدٍّ قديمٍ أو سقفٍ مُختلَعٍ عندَ كلِّ تجديدٍ.
        private static string SpeedErrorIfUnreadable(string speed)
        {
            if (string.IsNullOrWhiteSpace(speed)) return null;
            try
            {
                RadiusService.NormalizeRateOrThrow(speed);
                return null;
            }
            catch (ArgumentException ex)
            {
                return $"صيغةُ السرعةِ لا تصلُ إلى المايكروتيك: {ex.Message}";
            }
        }

        // 📏 الحصةُ لا تُترَكُ كما جَاءَت: صفرٌ وسالبٌ وفراغٌ ثلاثتُها معنى واحدٌ عندَ
        // المُشغِّلِ (غيرُ محدودة)، فالتخزينُ على الفراغِ لا على رقمٍ يُقرأُ «صفرُ ميغا
        // فيُقطعُ المشتركُ أولَ ثانيةٍ» — وهذا خطأٌ في الشبكةِ لا في الشاشةِ.
        internal static string QuotaErrorIfBad(int? quotaGB)
        {
            if (quotaGB.HasValue && quotaGB.Value < 0)
                return "الحصةُ لا تكونُ سالبة: اترِكها فارغةً لتصبحَ الباقةُ غيرَ محدودة";
            if (quotaGB > MaxQuotaGB)
                return $"الحصةُ معقولةٌ حتى {MaxQuotaGB} GB — ما فوقَها رقمٌ كُتِبَ سهواً لا باقة";
            return null;
        }

        internal const int MaxQuotaGB = 102_400;

        internal static int? NormalizeQuota(int? quotaGB)
            => quotaGB.GetValueOrDefault() > 0 ? quotaGB : null;

        // 📋 الحصول على جميع الباقات مرتبة حسب رغبة العرض
        [HttpGet]
        // كانَ مفتوحاً لكلِّ توكنِ موظفٍ: الرمزَانِ هما ما تُسمّيهِ الشاشةُ في قائمةِ
        // التنقّلِ، وكلُّ صفحةٍ تطلبُ القائمةَ (العملاءُ، نموذجُ العميلِ) يملِكُ زوارُها
        // «plans.view» اليومَ — فلا يدٍ تعملُ من شاشةٍ تُغلَقُ عنها.
        [HasPermission("plans.view", "plans.manage")]
        public async Task<IActionResult> Get()
        {
            var plans = await _context.Plans
                .OrderBy(p => p.SortOrder)
                // رقمٌ متساوٍ عند باقاتٍ استُوردت ولم يُكتب لها مقعدٌ كان يتركُ
                // الشاشةَ تعرضُ القائمةَ بوجهٍ مختلفٍ في كلِّ رحلةٍ، فمَن يضغطُ
                // «انزلْ» لا يعرفُ على أيِّ جارٍ يضغطُ.
                .ThenBy(p => p.Id)
                .ToListAsync();

            return Ok(ApiResponse<List<Plan>>.Ok(plans));
        }

        // 🆔 الحصول على باقة محددة بواسطة المعرف
        [HttpGet("{id}")]
        // نفسُ الرمزينِ: سطرٌ واحدٌ من الدفترِ لا يُرى إلّا حيث تُرى الدفترُ كلُّهُ.
        [HasPermission("plans.view", "plans.manage")]
        public async Task<IActionResult> GetById(int id)
        {
            var plan = await _context.Plans.FindAsync(id);
            if (plan == null)
                return NotFound(ApiResponse<string>.Fail("الباقة المطلوبة غير موجودة"));

            return Ok(ApiResponse<Plan>.Ok(plan));
        }

        // ➕ إضافة باقة إنترنت جديدة (صلاحية Admin فقط)
        [HttpPost]
        [HasPermission("plans.manage")]
        public async Task<IActionResult> Create([FromBody] Plan plan)
        {
            if (plan == null)
                return BadRequest(ApiResponse<string>.Fail("البيانات المرسلة غير صالحة"));

            // التحقق من صحة البيانات الأساسية
            if (string.IsNullOrEmpty(plan.Name))
                return BadRequest(ApiResponse<string>.Fail("اسم الباقة مطلوب"));

            if (plan.Price <= 0)
                return BadRequest(ApiResponse<string>.Fail("السعر يجب أن يكون أكبر من صفر"));

            if (plan.DurationDays <= 0)
                return BadRequest(ApiResponse<string>.Fail("المدة الزمنية للباقة يجب أن تكون أكبر من صفر"));

            var createSpeedError = SpeedErrorIfUnreadable(plan.Speed);
            if (createSpeedError != null) return BadRequest(ApiResponse<string>.Fail(createSpeedError));

            var createQuotaError = QuotaErrorIfBad(plan.QuotaGB);
            if (createQuotaError != null) return BadRequest(ApiResponse<string>.Fail(createQuotaError));
            plan.QuotaGB = NormalizeQuota(plan.QuotaGB);

            // تعيين ترتيب افتراضي تلقائي متسلسل في قاعدة البيانات
            var maxOrder = await _context.Plans.MaxAsync(p => (int?)p.SortOrder) ?? 0;
            plan.SortOrder = maxOrder + 1;
            plan.IsActive = true;

            _context.Plans.Add(plan);
            await _context.SaveChangesAsync();

            // 📝 تسجيل العملية في سجل النظام
            await _audit.Log("Create", "Plan", plan.Id);

            return Ok(ApiResponse<Plan>.Ok(plan));
        }

        // 🔄 تعديل بيانات باقة الحالية (صلاحية Admin فقط)
        [HttpPut("{id}")]
        [HasPermission("plans.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] Plan updatedPlan)
        {
            if (updatedPlan == null)
                return BadRequest(ApiResponse<string>.Fail("البيانات المرسلة فارغة"));

            var plan = await _context.Plans.FindAsync(id);
            if (plan == null)
                return NotFound(ApiResponse<string>.Fail("الباقة المطلوبة غير موجودة"));

            var updateSpeedError = SpeedErrorIfUnreadable(updatedPlan.Speed);
            if (updateSpeedError != null) return BadRequest(ApiResponse<string>.Fail(updateSpeedError));

            var updateQuotaError = QuotaErrorIfBad(updatedPlan.QuotaGB);
            if (updateQuotaError != null) return BadRequest(ApiResponse<string>.Fail(updateQuotaError));

            // الحقلُ الغائبُ لا يُمسُّ: بطاقةُ الباقةِ لا ترسلُ الوصفَ أصلاً، فكتابته
            // كما جاءَ كانت تمسحُ كلَّ شرحٍ كتبَها موظفٌ أو استيرادٌ بمجردِ فتحِ
            // البطاقةِ وإغلاقِها. الفراغُ الصريحُ وحدهُ طلبُ مسحٍ.
            // المقعدُ والحالةُ لهما كاتبٌ مستقلٌّ في /move و/active: بطاقةٌ حُمِلَت ثمَّ
            // أعادَ زميلٌ ترتيبَها أو أطفأَها لا تملكُ أن تكتبَ ما رأتهُ قديماً، وإلّا
            // نُكِسَ قرارُ مَن قرَّرَ بعدها لمجرَّدِ أنَّ أحداً صحَّحَ سعراً.
            plan.Name = updatedPlan.Name;
            plan.Speed = updatedPlan.Speed;
            plan.Price = updatedPlan.Price;
            plan.DurationDays = updatedPlan.DurationDays;
            if (updatedPlan.Description != null) plan.Description = updatedPlan.Description;
            plan.QuotaGB = NormalizeQuota(updatedPlan.QuotaGB);

            try
            {
                await _context.SaveChangesAsync();
                await _audit.Log("Update", "Plan", id);

                return Ok(ApiResponse<Plan>.Ok(plan));
            }
            catch (System.Exception ex)
            {
                return StatusCode(500, ApiResponse<string>.Fail($"حدث خطأ أثناء حفظ التعديلات: {ex.Message}"));
            }
        }

        // 🧭 الترتيبُ يُرى ثم يُحرَّكُ: كانت الشاشةُ تعرضُ رقمَ السطرِ بعدَ العرضِ
        // لا مقعدَ الباقةِ في القاعدةِ، فلا يدَ لمَن يريدُ باقةً في أعلى القائمةِ.
        // الحركةُ مقايضةٌ بين جارينِ في قائمةٍ واحدةٍ مرتّبةٍ، والمقعدُ يُعادُ رقمُهُ
        // 1..ن بعدَها: باقاتٌ استُوردت بلا أرقامٍ كانت تتساوى على الصفرِ فيختلطُ
        // مَن فوقَ مَن. لا شيءَ يُكتبُ في السطورِ التي بقيتْ في مقعدِها.
        [HttpPost("{id}/move")]
        [HasPermission("plans.manage")]
        public async Task<IActionResult> Move(int id, [FromQuery] string direction = "up")
        {
            if (direction != "up" && direction != "down")
                return BadRequest(ApiResponse<string>.Fail("الاتجاهُ إما «up» نزولاً للصدرِ أو «down»"));

            var plans = await _context.Plans
                .OrderBy(p => p.SortOrder)
                .ThenBy(p => p.Id)
                .ToListAsync();

            var index = plans.FindIndex(p => p.Id == id);
            if (index < 0)
                return NotFound(ApiResponse<string>.Fail("الباقة المطلوبة غير موجودة"));

            var name = plans[index].Name;
            var target = direction == "up" ? index - 1 : index + 1;

            if (target < 0 || target >= plans.Count)
            {
                var edge = direction == "up"
                    ? $"«{name}» في رأسِ القائمةِ فلا شيءَ فوقَها تنزلُ إليهِ"
                    : $"«{name}» في ذيلِ القائمةِ فلا شيءَ تحتَها تصعدُ إليهِ";
                await _audit.Log("Move/Refused", "Plan", id, edge, "Warning");
                return Ok(ApiResponse<object>.Ok(new { moved = false, rank = index + 1, total = plans.Count, message = edge }));
            }

            (plans[index], plans[target]) = (plans[target], plans[index]);
            for (var i = 0; i < plans.Count; i++)
                plans[i].SortOrder = i + 1;

            try
            {
                using var tx = await _context.Database.BeginTransactionAsync();
                await _context.SaveChangesAsync();
                tx.Commit();
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse<string>.Fail($"لم يتغيّرِ الترتيبُ: {ex.Message}"));
            }

            var movedTo = target + 1;
            await _audit.Log("Move", "Plan", id, $"«{name}» من مقعدِ {index + 1} إلى {movedTo} من {plans.Count}");

            return Ok(ApiResponse<object>.Ok(new
            {
                moved = true,
                rank = movedTo,
                total = plans.Count,
                message = $"انتقلت «{name}» من مقعدِ {index + 1} إلى {movedTo} — والقائمةُ الآنَ 1 إلى {plans.Count}."
            }));
        }

        // 💡 الحالةُ تُقلَّبُ وحدها: إعادةُ كتابةِ الباقةِ كلِّها من سطرٍ قديمٍ في
        // الشاشةِ كانت تدهسُ ما عدّلَهُ غيرُهُ بعدَ التحميلِ، وهذا كاتبٌ واحدٌ للحقلِ الواحدِ.
        [HttpPost("{id}/active")]
        [HasPermission("plans.manage")]
        public async Task<IActionResult> SetActive(int id, [FromQuery] bool value)
        {
            var plan = await _context.Plans.FindAsync(id);
            if (plan == null)
                return NotFound(ApiResponse<string>.Fail("الباقة المطلوبة غير موجودة"));

            if (plan.IsActive == value)
            {
                return Ok(ApiResponse<object>.Ok(new
                {
                    changed = false,
                    isActive = value,
                    message = value
                        ? $"«{plan.Name}» كانت نشطةً، فلا كتابةَ ولا رسالةَ تغييرٍ."
                        : $"«{plan.Name}» كانت مطفأةً، فلا كتابةَ ولا رسالةَ تغييرٍ."
                }));
            }

            plan.IsActive = value;
            await _context.SaveChangesAsync();
            await _audit.Log(value ? "Activate" : "Deactivate", "Plan", id, $"باقةُ «{plan.Name}»");

            if (value)
                return Ok(ApiResponse<object>.Ok(new { changed = true, isActive = true, liveSubscriptions = (int?)null, message = $"أُعيدت «{plan.Name}» إلى البيعِ." }));

            // الإطفاءُ لا يقطعُ أحداً: الاشتراكاتُ الحيّةُ على هذهِ الباقةِ تبقى وتُتمُّ
            // وقتَها، فالقاطعُ هو ExpirationService لا حالةُ الباقةِ، والشاشةُ تقولُ كم.
            var live = await _context.Subscriptions.CountAsync(s => s.PlanId == id && s.IsActive && s.EndDate > DateTime.Now);
            return Ok(ApiResponse<object>.Ok(new
            {
                changed = true,
                isActive = false,
                liveSubscriptions = (int?)live,
                message = $"أُطفئت «{plan.Name}»: لا تُباعُ ولا تُجدَّدُ بها بطاقةٌ جديدةٌ، و" +
                    (live > 0 ? $"{live} اشتراكاً حيّاً بقيَ على حالِهِ حتى ينتهيَ وقتُهُ." : "لا اشتراكاً حيّاً عليها اليومَ.")
            }));
        }

        // ❌ حذف باقة من النظام مع التحقق من الارتباطات
        [HttpDelete("{id}")]
        [HasPermission("plans.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            var plan = await _context.Plans.FindAsync(id);
            if (plan == null)
                return NotFound(ApiResponse<string>.Fail("الباقة المطلوبة غير موجودة"));

            // 🛡️ فحص الأمان: منع حذف الباقة في حال وجود مستخدمين مشتركين بها حالياً لمنع تكسر البيانات (Integrity Constraint)
            var hasSubscriptions = await _context.Subscriptions.AnyAsync(s => s.PlanId == id);
            if (hasSubscriptions)
                return BadRequest(ApiResponse<string>.Fail("لا يمكن حذف الباقة، توجد اشتراكات نشطة أو سابقة مرتبطة بها. يمكنك إلغاء تفعيلها بدلاً من الحذف"));

            _context.Plans.Remove(plan);
            await _context.SaveChangesAsync();

            await _audit.Log("Delete", "Plan", id);

            return Ok(ApiResponse<string>.Ok("تم حذف الباقة بنجاح من النظام"));
        }

        // ========== توحيدُ مسمّى الباقةِ لأهلِ السرعةِ الواحدةِ ==========

        public class UnifyPlanDto
        {
            public List<int> ClientIds { get; set; }
            public string Speed { get; set; }
            public bool PushRadius { get; set; }
            public bool Preview { get; set; } = true;
        }

        /// <summary>
        /// كم مشتركاً يسحبُ كلَّ سرعةٍ الآنَ في radreply — لا كم كُتِبَ في الدفترِ. الاسمُ الذي
        /// يريدُهُ المُشغِّلُ («كلُّ من ساحبٌ أربعَ ميغا») حقيقةٌ في بطاقةِ RADIUS، والدفترُ يتخلّفُ
        /// عنها لأنَّ تغييرَ السرعةِ من شاشةِ المشتركِ أو من تحكّمِ الجهازِ يكتبُ radreply ولا يلمسُ
        /// اشتراكاً ولا باقةً. القراءةُ حرفيةٌ: «4M» و«4M/4M» سرعتانِ عندَ الراوترِ.
        /// البابُ تحتَ «plans.manage» لا تحتَ «plans.view»: القائمةُ كانت «Admin» وحدَها
        /// ولا قالبَ يملِكُ هذا الرمزَ اليومَ، فهي يدٌ واحدةٌ كما كانتْ — ومن يُمنَحْ
        /// إدارةَ الباقاتِ يقرَعُها، لأنَّ من يُعيدُ توزيعَ السرعاتِ يملكُ سماءَها.
        /// </summary>
        [HttpGet("speed-groups")]
        [HasPermission("plans.manage")]
        public async Task<IActionResult> SpeedGroups()
        {
            var groups = await _radius.GetSpeedGroupsAsync();
            var rows = groups
                .Select(kv => new { speed = kv.Key, subscribers = kv.Value })
                .OrderByDescending(r => r.subscribers)
                .ToList();

            return Ok(ApiResponse<object>.Ok(
                new { items = rows, total = rows.Sum(r => r.subscribers) },
                rows.Count == 0
                    ? "لا سطرَ Mikrotik-Rate-Limit في radreply: لا مجموعةَ سرعةٍ تُوحَّدُ بعدُ."
                    : "مجموعاتُ السرعةِ الحيّةُ من بطاقةِ المشتركِ"));
        }

        /// <summary>
        /// إسنادُ مشتركينَ إلى باقةٍ واحدةٍ بالاسمِ: إمّا قائمةُ أرقامٍ مختارةٍ يدوياً، وإمّا
        /// سرعةٌ حيّةٌ من radreply. المعاينةُ أوّلاً لأنَّ الأثرَ ليس تجميلاً — عمودُ الباقةِ
        /// يتغيّرُ عندَ مئاتِ البطاقاتِ دفعةً واحدة. الاشتراكُ الحاكمُ هو نفسُ الذي تراهُ
        /// الشاشةُ: النشِطُ أبعدَ تاريخاً، فلا تُرجَعَ بطاقةٌ قديمةٌ إلى باقةٍ غادرَها صاحبُها.
        /// الراديوسُ لا يُمَسُّ إلا بصريحِ الطلبِ، لأنَّ تغييرَ الاسمِ وحدهُ لا يجبُ أن يُبدّلَ
        /// سرعةً حيّةً أو يقطعَ خدمةً.
        /// </summary>
        [HttpPost("{id}/unify-clients")]
        [HasPermission("plans.manage")]
        public async Task<IActionResult> UnifyClients(int id, [FromBody] UnifyPlanDto dto)
        {
            dto = dto ?? new UnifyPlanDto();

            var plan = await _context.Plans.FindAsync(id);
            if (plan == null)
                return NotFound(ApiResponse<string>.Fail("الباقة المطلوبة غير موجودة"));

            if (dto.PushRadius && string.IsNullOrWhiteSpace(plan.Speed))
                return BadRequest(ApiResponse<string>.Fail(
                    $"الباقةُ «{plan.Name}» بلا سرعةٍ مكتوبةٍ في الدفترِ: أدخلْ سرعةَ الباقةِ أولاً، أو أبقِ خيارَ الدفعِ مطفأً."));

            // مجموعةُ المقصودينَ: يدوياً بالاختيارِ، أو بالسرعةِ الحيّةِ في بطاقةِ RADIUS.
            List<Client> clients;
            if (dto.ClientIds != null && dto.ClientIds.Count > 0)
            {
                var ids = dto.ClientIds.Distinct().ToList();
                clients = await _context.Clients.Where(c => ids.Contains(c.Id)).ToListAsync();
                if (clients.Count == 0)
                    return BadRequest(ApiResponse<string>.Fail("لا مشتركٌ من القائمةِ المرسلةِ موجودٌ في الدفترِ"));
            }
            else if (!string.IsNullOrWhiteSpace(dto.Speed))
            {
                var names = await _radius.GetUsernamesBySpeedAsync(dto.Speed);
                if (names.Count == 0)
                    return Ok(ApiResponse<object>.Ok(
                        await BuildUnifyReportAsync(plan, new List<Subscription>(), 0, dto.PushRadius, true),
                        $"لا مشتركَ في radreply قيمتُهُ «{dto.Speed}» حرفياً: السرعةُ تُقاسُ كما كُتِبَت، و«4M» غيرُ «4M/4M»."));

                // البطاقةُ قد تحملُ «user@sham.net» والدفترُ «user»: المقارنةُ على الصيغتينِ
                // وإلا صارَ «لا أحدَ على أربعِ ميغا» كذبةَ مقارنةٍ لا قياسَ شبكةٍ.
                var wanted = new HashSet<string>(
                    names.Concat(names.Select(RadiusService.IdentityKey)), StringComparer.OrdinalIgnoreCase);

                // القائمةُ تُقرأُ في الذاكرةِ عمدًا: المقصودُ هنا بمئاتٍ، ومفتاحانِ لكلِّ اسمٍ
                // لا يُترجَمُانِ إلى سؤالٍ واحدٍ نظيفٍ عندَ EF.
                var allClients = await _context.Clients.ToListAsync();
                clients = allClients
                    .Where(c => wanted.Contains(c.Username) ||
                                wanted.Contains(RadiusService.IdentityKey(c.Username ?? "")))
                    .ToList();

                if (clients.Count == 0)
                    return Ok(ApiResponse<object>.Ok(
                        await BuildUnifyReportAsync(plan, new List<Subscription>(), 0, dto.PushRadius, true),
                        $"{names.Count} بطاقةً في radreply بهذهِ السرعةِ ولا واحدَ من أسماءِها في دفترِ العملاءِ: " +
                        "حساباتٌ على الراديوسِ لا يملكُها النظامُ أو أسماءٌ غيَّرَها صاحبُها."));
            }
            else
            {
                return BadRequest(ApiResponse<string>.Fail("اخترْ مشتركينَ أو سرعةٍ حيّةً ليُعرَفَ مَن تُوحَّدُ باقتُهم"));
            }

            var clientIds = clients.Select(c => c.Id).ToList();
            var subs = await _context.Subscriptions.Where(s => clientIds.Contains(s.ClientId)).ToListAsync();
            var governing = subs
                .GroupBy(s => s.ClientId)
                .Select(g => g.OrderByDescending(s => s.IsActive).ThenByDescending(s => s.EndDate).First())
                .ToList();

            var moving = governing.Count(s => s.PlanId != id);
            var stranded = clients.Count - governing.Count;
            var tail = stranded > 0 ? $"، و{stranded} بلا اشتراكٍ في الدفترِ لا باقةَ تُنسَبُ إليهم" : ".";

            if (dto.Preview)
                return Ok(ApiResponse<object>.Ok(
                    await BuildUnifyReportAsync(plan, governing, clients.Count, dto.PushRadius, true),
                    $"معاينةٌ: {moving} مشتركاً سيتغيّرُ اسمُ باقتِهم إلى «{plan.Name}»" +
                    (governing.Count - moving > 0 ? $"، و{governing.Count - moving} عليها سلفاً" : "") + tail));

            // التقريرُ يُحسَبُ قبل تغييرِ السطورِ: بعده يصيرُ كلُّ سطرٍ «على الباقةِ» فيقرأُ
            // المُشغِّلُ changed = 0 بعدَ أن نفّذَ التوحيدَ فعلاً — رقمٌ صادقٌ لحظةَ الكتابة.
            var report = await BuildUnifyReportAsync(plan, governing, clients.Count, dto.PushRadius, false);

            foreach (var s in governing.Where(s => s.PlanId != id)) s.PlanId = id;
            await _context.SaveChangesAsync();

            var pushed = 0;
            var rejected = 0;
            if (dto.PushRadius)
            {
                foreach (var c in clients)
                {
                    if (await _radius.UpdateSpeed(c.Username, plan.Speed)) pushed++;
                    else rejected++;
                }
            }

            await _audit.Log("UnifyPlan", "Plan", id,
                $"وُحِّدتِ الباقةُ «{plan.Name}» لعددِ {moving} مشتركاً" +
                (dto.PushRadius
                    ? $" (دُفِعَتِ السرعةُ إلى {pushed} بطاقةٍ" + (rejected > 0 ? $"، أخفقتْ {rejected}" : "") + ")"
                    : " (تسميةٌ في الدفترِ بلا مسِّ البطاقةِ)"));

            if (!dto.PushRadius)
                return Ok(ApiResponse<object>.Ok(report,
                    $"أُسنِدَ {moving} مشتركاً إلى «{plan.Name}» في الدفترِ وحدَهُ: سرعتُهم في RADIUS لم تُمَسَّ، " +
                    "فتوحَّدَ الاسمُ بلا قطعٍ ولا تغييرِ حِملٍ."));

            return Ok(ApiResponse<object>.Ok(report,
                $"أُسنِدَ {moving} مشتركاً إلى «{plan.Name}» ودُفِعَت سرعتُها ({plan.Speed}) إلى {pushed} بطاقةٍ" +
                (rejected > 0 ? $"، وأخفقتْ {rejected}: أعدِ المحاولةَ من بطاقةِ المشتركِ." : ".") + tail));
        }

        /// <summary>
        /// تقريرُ التوحيدِ: كم مقصوداً، وكم سيبرحُ باقتَهُ، ومن أسماءِ أيِّ باقاتٍ يأتي.
        /// المعاينةُ والتنفيذُ يرسمانِ الشاشةَ نفسَها، فلا يفترقُ ما قُرِئَ على المُشغِّلِ
        /// عمّا فُعِلَ بعدَ ضغطتِهِ.
        /// </summary>
        private async Task<object> BuildUnifyReportAsync(Plan plan, List<Subscription> governing,
            int matchedClients, bool pushRadius, bool preview)
        {
            var moving = governing.Where(s => s.PlanId != plan.Id).ToList();
            var fromIds = moving.Select(s => s.PlanId).Distinct().ToList();
            var names = fromIds.Count == 0
                ? new Dictionary<int, string>()
                : await _context.Plans.Where(p => fromIds.Contains(p.Id))
                    .ToDictionaryAsync(p => p.Id, p => p.Name ?? "");

            return new
            {
                targetPlanId = plan.Id,
                targetPlanName = plan.Name,
                targetSpeed = plan.Speed,
                matched = matchedClients,
                withSubscription = governing.Count,
                withoutSubscription = matchedClients - governing.Count,
                alreadyOnPlan = governing.Count - moving.Count,
                willChange = preview ? moving.Count : 0,
                changed = preview ? 0 : moving.Count,
                pushRadius = pushRadius,
                preview = preview,
                fromPlans = moving
                    .GroupBy(s => s.PlanId)
                    .Select(g => new
                    {
                        planId = g.Key,
                        planName = names.TryGetValue(g.Key, out var n) ? n : "باقةٌ لا وجودَ لها في الدفترِ",
                        subscribers = g.Count()
                    })
                    .OrderByDescending(r => r.subscribers)
                    .ToList()
            };
        }
    }
}