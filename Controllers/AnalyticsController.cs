using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// قراءة التلخيص التحليلي (ساعي/يومي) وبوابته.
    ///
    /// لماذا طبقةُ تلخيصٍ أصلاً وقد تُقرأ الجلسات من radacct مباشرة؟ لأن اللوحة
    /// التاريخية ترسم ألف نقطة على مدى أسابيع، وقراءةُ جدولٍ بمئات الآلاف في كل
    /// فتحٍ للوحة تُبطئ الشاشة قبل أن تُقنع أحداً — فالحيُّ من /api/network،
    /// والتاريخُ من هنا.
    ///
    /// النطاقُ لا يُفرض هنا بل عبر البطاقة: سطرُ الاستهلاك لا يملك فرعاً، صاحبَته
    /// بطاقةُ المشترك، فمن يملك البطاقة يملك تاريخَ استهلاكها. والصفُّ الذي لا
    /// بطاقةَ له (مشتركٌ حُذف أو اسمٌ من خارج الدفتر) ملكُ الإدارة وحدها.
    /// </summary>
    [ApiController]
    [Route("api/analytics")]
    [Authorize(Policy = "Staff")]
    public class AnalyticsController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly BranchScopeService _branches;
        private readonly UsageRollupService _rollup;
        private readonly AuditService _audit;
        private readonly AnalyticsOptions _options;
        private readonly AnalyticsServiceClient _service;
        private readonly AnalyticsExcelService _excel;
        private readonly IConfiguration _config;

        public AnalyticsController(AppDbContext db, BranchScopeService branches,
            UsageRollupService rollup, AuditService audit, IOptions<AnalyticsOptions> options,
            AnalyticsServiceClient service, AnalyticsExcelService excel, IConfiguration config)
        {
            _db = db;
            _branches = branches;
            _rollup = rollup;
            _audit = audit;
            _options = options.Value;
            _service = service;
            _excel = excel;
            _config = config;
        }

        /// <summary>
        /// صحةُ طبقة التلخيص: هل هي مفعّلة، إلى أين تصل، وما آخرُ ما عرفته RADIUS.
        /// اللوحةُ التي لا تقول عمرَ بياناتها تكذبُ بصمت.
        /// </summary>
        [HttpGet("status")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> Status()
        {
            var hourly = await _db.UsageHourly.AsNoTracking()
                .Select(x => new { x.BucketAt })
                .GroupBy(x => 1)
                .Select(g => new { Count = g.Count(), Min = g.Min(x => x.BucketAt), Max = g.Max(x => x.BucketAt) })
                .FirstOrDefaultAsync();

            var dailyMax = await _db.UsageDaily.AsNoTracking()
                .Select(x => (DateTime?)x.Day)
                .MaxAsync();

            var source = await SourceLatestAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                enabled = _options.RollupsEnabled,
                lookbackHours = _options.LookbackHours,
                backfillDays = _options.BackfillDays,
                intervalMinutes = _options.IntervalMinutes,
                retentionDays = _options.RetentionDays,
                hourlyRows = hourly?.Count ?? 0,
                hourlyFrom = hourly == null ? null : (DateTime?)hourly.Min,
                hourlyTo = hourly == null ? null : (DateTime?)hourly.Max,
                dailyLastDay = dailyMax,
                sourceLatest = source,
                // فجوةٌ بين آخر ساعةٍ مُلخَّصة وآخر ما سجلته RADIUS: صفرٌ يعني أن
                // اللوحة الحالية، وكبيرةٌ تعني أن العامل نائمٌ أو القاعدة بعيدة.
                lagHours = source.HasValue && hourly != null
                    ? Math.Round(Math.Max(0, (source.Value - hourly.Max).TotalHours), 1)
                    : (double?)null,
                message = hourly == null || hourly.Count == 0
                    ? "لا صفوف ملخّصة بعد — فعّل Analytics:RollupsEnabled أو استدعِ POST /api/analytics/rebuild"
                    : "التلخيص متاح"
            }));
        }

        /// <summary>
        /// المنحنى الساعي. تُجمَّع الساعاتُ عبر الوصلات وتُعدّ البطاقاتُ المتصلة في كل
        /// ساعة: «من كان متصلاً» رقمٌ لا مجموع، فجمعه وهمٌ باسمٌ واحد.
        /// </summary>
        [HttpGet("hourly")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> Hourly(DateTime? from, DateTime? to,
            int? branchId = null, int? clientId = null, int take = 720)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");

            // الواجهةُ ترسل «from» لحظةً بـZ، والأوعيةُ في radacct وعلى الجدولِ بساعةِ
            // الخادمِ المحلية: بلا تسويةٍ يدخلُ النطاقُ إزاحةَ المنطقةِ فيسرقُ ساعاتٍ من
            // أولِ المدةِ (والنطاقُ هنا أوسعُ لا أضيقَ — فلا يحجبُ لكنه يُخطئُ العدَّ).
            var end = BusinessDates.Local(to) ?? DateTime.Now;
            var start = BusinessDates.Local(from) ?? end.AddHours(-48);
            if (start >= end) return BadRequest(ApiResponse<string>.Fail("بدايةُ المدة يجب أن تسبق نهايتها"));

            if (take < 1 || take > 2000) take = 720;

            var query = _db.UsageHourly.AsNoTracking()
                .Where(h => h.BucketAt >= start && h.BucketAt < end);
            query = _branches.FilterByClient(query, scope, h => h.ClientId, branchId);
            if (clientId.HasValue) query = query.Where(h => h.ClientId == clientId.Value);

            var rows = await query
                .GroupBy(h => h.BucketAt)
                .OrderByDescending(g => g.Key)
                .Take(take)
                .Select(g => new
                {
                    bucketAt = g.Key,
                    onlineSeconds = g.Sum(x => x.OnlineSeconds),
                    bytesIn = g.Sum(x => x.BytesIn),
                    bytesOut = g.Sum(x => x.BytesOut),
                    sessions = g.Sum(x => x.Sessions),
                    clients = g.Select(x => x.ClientId).Distinct().Count()
                })
                .ToListAsync();

            rows = rows.OrderBy(r => r.bucketAt).ToList();

            return Ok(ApiResponse<object>.Ok(new
            {
                from = start,
                to = end,
                truncated = rows.Count >= take,
                data = rows
            }));
        }

        /// <summary>الأيام: تُقرأ من جدولِها لا من الساعات، لأن اليومَ مبنيٌّ عليها أصلاً.</summary>
        [HttpGet("daily")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> Daily(int days = 30, int? branchId = null, int? clientId = null)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");

            if (days < 1 || days > 366) days = 30;
            var start = DateTime.Now.Date.AddDays(-days + 1);

            var query = _db.UsageDaily.AsNoTracking().Where(d => d.Day >= start);
            query = _branches.FilterByClient(query, scope, d => d.ClientId, branchId);
            if (clientId.HasValue) query = query.Where(d => d.ClientId == clientId.Value);

            var rows = await query
                .GroupBy(d => d.Day)
                .OrderBy(g => g.Key)
                .Select(g => new
                {
                    day = g.Key,
                    onlineSeconds = g.Sum(x => x.OnlineSeconds),
                    bytesIn = g.Sum(x => x.BytesIn),
                    bytesOut = g.Sum(x => x.BytesOut),
                    sessions = g.Sum(x => x.Sessions),
                    clients = g.Select(x => x.ClientId).Distinct().Count()
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new { from = start, days, data = rows }));
        }

        /// <summary>
        /// أثقل المستهلكين في المدة. قائمةُ أسماءٍ بباطاتهم: لذلك تُحاسَب على مركزِ
        /// صاحب الاستهلاك كما يُحاسَب ملخّصُ المشترك، لا على مركزِ من يفتح الصفحة.
        /// </summary>
        [HttpGet("top")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> Top(int hours = 168, int? branchId = null, int take = 25)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");

            if (hours < 1 || hours > 24 * 92) hours = 168;
            if (take < 1 || take > 200) take = 25;
            var start = DateTime.Now.AddHours(-hours);

            var query = _db.UsageHourly.AsNoTracking().Where(h => h.BucketAt >= start && h.ClientId > 0);
            query = _branches.FilterByClient(query, scope, h => h.ClientId, branchId);

            var rows = await query
                .GroupBy(h => h.ClientId)
                .Select(g => new
                {
                    clientId = g.Key,
                    onlineSeconds = g.Sum(x => x.OnlineSeconds),
                    bytesIn = g.Sum(x => x.BytesIn),
                    bytesOut = g.Sum(x => x.BytesOut),
                    sessions = g.Sum(x => x.Sessions)
                })
                .OrderByDescending(x => x.bytesIn + x.bytesOut)
                .Take(take)
                .ToListAsync();

            var names = await _branches.NamesAsync(rows.Select(r => r.clientId).ToList());

            var data = rows.Select(r => new
            {
                r.clientId,
                name = names.TryGetValue(r.clientId, out var n) ? n : $"#{r.clientId}",
                r.onlineSeconds,
                r.bytesIn,
                r.bytesOut,
                r.sessions,
                avgMbps = r.onlineSeconds > 0
                    ? Math.Round((r.bytesIn + r.bytesOut) * 8.0 / 1_000_000.0 / r.onlineSeconds, 3)
                    : 0.0
            }).ToList();

            return Ok(ApiResponse<object>.Ok(new { from = start, hours, data }));
        }

        /// <summary>
        /// صحةُ الجسر وخدمةِ التحليلات: ماذا يرى المشغّلُ حين لا تظهر الأرقام.
        /// نقطةُ قراءةٍ فقط — لا تُفعّل شيئاً ولا تكتب في أي مكان.
        /// </summary>
        [HttpGet("service")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> ServiceHealth(CancellationToken ct) =>
            Bridge(await _service.HealthAsync(ct));

        /// <summary>
        /// المنحنى الساعي من طبقةِ التحليل (كمّياتٌ وقنواتُ توزيعٍ وذروة)، بعد أن
        /// تُترجَم البطاقةُ إلى أرقامِ مراكز. الخطأُ هنا رسالةٌ عربيةٌ لا رسمٌ فارغ.
        /// </summary>
        [HttpGet("service/hourly")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> ServiceHourly(DateTime? from, DateTime? to,
            int? branchId = null, int? clientId = null, CancellationToken ct = default)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");

            // الواجهةُ ترسل «from» لحظةً بـZ، والأوعيةُ في radacct وعلى الجدولِ بساعةِ
            // الخادمِ المحلية: بلا تسويةٍ يدخلُ النطاقُ إزاحةَ المنطقةِ فيسرقُ ساعاتٍ من
            // أولِ المدةِ (والنطاقُ هنا أوسعُ لا أضيقَ — فلا يحجبُ لكنه يُخطئُ العدَّ).
            var end = BusinessDates.Local(to) ?? DateTime.Now;
            var start = BusinessDates.Local(from) ?? end.AddHours(-48);
            if (start >= end) return BadRequest(ApiResponse<string>.Fail("بدايةُ المدة يجب أن تسبق نهايتها"));
            if ((end - start).TotalDays > 366)
                return BadRequest(ApiResponse<string>.Fail("المدةُ أوسع من سنةٍ في طلبٍ واحد"));

            return Bridge(await _service.HourlyAsync(start, end, scope, branchId, clientId, ct), scope);
        }

        /// <summary>الأيامُ من طبقةِ التحليل: نفسُ النطاق، ونافذةٌ بالأيام لا بالتواريخ.</summary>
        [HttpGet("service/daily")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> ServiceDaily(int days = 30, int? branchId = null,
            int? clientId = null, CancellationToken ct = default)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");
            if (days < 1 || days > 366) days = 30;

            return Bridge(await _service.DailyAsync(days, scope, branchId, clientId, ct), scope);
        }

        /// <summary>
        /// شذوذُ الاستهلاك من طبقةِ التحليل. الأساسُ هنا عادةُ البطاقةِ لا متوسّطُ
        /// الجيران، والنطاقُ كما في كلِّ مسار: من لا يملكُ البطاقةَ لا يرى عادتَها.
        /// الحدُّ الأدنى يومانِ لأنَّ وسيطاً من يومٍ واحدٍ ليس أساساً بل صورةَ اليوم.
        /// </summary>
        [HttpGet("service/anomalies/usage")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> ServiceAnomaliesUsage(int days = 30, int? branchId = null,
            int? clientId = null, CancellationToken ct = default)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");
            if (days < 2 || days > 366) days = 30;

            return Bridge(await _service.AnomaliesUsageAsync(days, scope, branchId, clientId, ct), scope);
        }

        /// <summary>
        /// أنماطُ الجلسات الشاذّة من radacct: فصلٌ متكرّرٌ، وجلسةٌ نسيَها المحاسبُ
        /// مفتوحةً، وتنزيلٌ واحدٌ بمئةِ ما جرتْ عليه العادة، واسمٌ بلا بطاقة.
        /// الافتراضيُّ أسبوعانِ لأنَّ الأنماطَ تحتاجُ تاريخاً تقارنُ به؛ والأسبقُ من
        /// ذلك أسبوعٌ في طلبٍ واحدٍ يقرأُ ألوفاً لا يفرحُ بها أحد.
        /// </summary>
        [HttpGet("service/anomalies/sessions")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> ServiceAnomaliesSessions(int hours = 336,
            int? branchId = null, int? clientId = null, CancellationToken ct = default)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");
            if (hours < 1 || hours > 24 * 92) hours = 336;

            return Bridge(await _service.AnomaliesSessionsAsync(hours, scope, branchId, clientId, ct), scope);
        }

        /// <summary>
        /// من يحتملُ أن ينقطعَ: درجاتٌ على آخرِ مقطعٍ زمنيٍّ كاملٍ لا على ما بعدَ
        /// الواقعة. الافتراضيُّ مئةٌ وخمسونَ يوماً لأنَّ النموذجَ يحتاجُ مقاطعَ
        /// متتابعةً يتدرّبُ عليها ومقاطعَ متأخّرةً يُقاسُ عليها؛ وشهرٌ واحدٌ لا يكفي
        /// للشيئَينِ معاً فيُرجَعُ «لا دليلَ» بدلَ أرقامٍ أجملَ من الحقيقة.
        /// </summary>
        [HttpGet("service/churn/scores")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> ServiceChurnScores(int days = 150, int? branchId = null,
            int? clientId = null, CancellationToken ct = default)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");
            if (days < 30 || days > 730) days = 150;

            return Bridge(await _service.ChurnScoresAsync(days, scope, branchId, clientId, ct), scope);
        }

        /// <summary>
        /// النموذجُ ومقاييسُهُ معلنةً: لا رقمٌ بلا أساسٍ يُعرضُ للمشغّل. البطاقةُ لا
        /// تُمرَّرُ هنا — اللوحةُ عن السكّانِ، ولو ضُيّقَت ببطاقةٍ لصارت المقاييسُ
        /// صفرَ معنى.
        /// </summary>
        [HttpGet("service/churn/model")]
        [HasPermission("analytics.view")]
        public async Task<IActionResult> ServiceChurnModel(int days = 150, int? branchId = null,
            CancellationToken ct = default)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");
            if (days < 30 || days > 730) days = 150;

            return Bridge(await _service.ChurnModelAsync(days, scope, branchId, ct), scope);
        }

        /// <summary>
        /// تصديرُ ما تراه اللوحةُ في ملفٍ واحد، من الرحلةِ نفسِها لا من قراءةٍ ثانية.
        ///
        /// حقٌّ مستقلٌّ عمداً: `analytics.view` تفتحُ شاشةً في المتصفّحِ تبقى ما فيها
        /// محصورةً بما نظرَ فيهِ صاحبُها، أمّا الملفُ فيخرجُ من النظامِ إلى بريدٍ وقرصٍ
        /// وشخصٍ ثالث. والفصلُ ليس وساما — من يملكُ الشاشةَ لا يملكُ بالضرورةِ أن
        /// يحملَ تاريخَ السكّانِ كلِّهِ في جيبِه.
        ///
        /// لا مسارَ بياناتٍ هنا: نفسُ طرائقِ `AnalyticsServiceClient` ونفسُ الحارسِ
        /// ونفسُ النطاقِ المطبَّقِ مرّتَينِ، فالفارقُ بينَ اللوحةِ والملفِ صيغةٌ لا أرقام.
        /// والعطلُ لا يُغلَّفُ بورقةٍ فارغةٍ تُقرأ «لا استهلاكَ في الشهرِ» — يرجعُ كما
        /// يرجعُ في الشاشةِ: رسالةٌ عربيةٌ ورمزٌ دلاليٌّ بلا ملفٍ على الإطلاق.
        /// </summary>
        [HttpGet("service/export")]
        [HasPermission("analytics.view")]
        [HasPermission("analytics.export")]
        public async Task<IActionResult> ServiceExport(string kind = "daily", int? days = null,
            int? hours = null, int? branchId = null, int? clientId = null, CancellationToken ct = default)
        {
            var key = AnalyticsExcelService.Normalize(kind);
            if (!AnalyticsExcelService.Knows(key))
                return BadRequest(ApiResponse<string>.Fail(
                    "نوعُ التصديرِ غيرُ معروفٍ. الأنواعُ: " + string.Join("، ", AnalyticsExcelService.Kinds)));

            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");

            var now = DateTime.Now;
            AnalyticsServiceReply reply;
            switch (key)
            {
                case "hourly":
                {
                    // الساعيُ بالساعاتِ لا بالأيامِ: وعاءُ القراءةِ ساعةٌ، وتحويلُ طلبٍ
                    // إلى «أيامٌ × ٢٤» يُغيّرُ نافذةً رآها الموظّفُ في اللوحةُ قبلَ دقيقة.
                    var end = now;
                    var start = end.AddHours(-Clamp(hours, 1, 24 * 92, 48));
                    reply = await _service.HourlyAsync(start, end, scope, branchId, clientId, ct);
                    break;
                }
                case "usage":
                    reply = await _service.AnomaliesUsageAsync(Clamp(days, 2, 366, 30), scope, branchId, clientId, ct);
                    break;
                case "sessions":
                    reply = await _service.AnomaliesSessionsAsync(Clamp(hours, 1, 24 * 92, 336), scope, branchId, clientId, ct);
                    break;
                case "churn":
                    // الدرجاتُ لا المقاييسُ وحدَها: ملفٌ يأخذُ AUC ولا يأخذُ أسماءَ
                    // البطاقاتِ لا يصلحُ لعملٍ بعدَه، والنموذجُ كلُّه معلَنٌ في الردِّ نفسِه.
                    reply = await _service.ChurnScoresAsync(Clamp(days, 30, 730, 150), scope, branchId, clientId, ct);
                    break;
                default:
                    reply = await _service.DailyAsync(Clamp(days, 1, 366, 30), scope, branchId, clientId, ct);
                    break;
            }

            if (!reply.Ok) return Bridge(reply, scope);

            var bytes = _excel.Build(key, PublicData(reply.Data), scope, now);
            await _audit.Log("AnalyticsExport", "Analytics", 0,
                $"تصديرٌ تحليليٌّ إلى Excel: نوع={key}، مراكز={ScopeNote(scope)}، " +
                $"أيامٌ={days}، ساعاتٌ={hours}، حجمٌ={bytes.Length} بايتاً");

            return File(bytes, AnalyticsExcelService.ContentType, AnalyticsExcelService.FileName(key, now));
        }

        /// <summary>الافتراضياتُ ملكُ نقاطِ اللوحةِ وحدَها: لا تصديرٌ بنافذةٍ لم يخترْها أحدٌ.</summary>
        private static int Clamp(int? value, int min, int max, int fallback) =>
            value == null || value < min || value > max ? fallback : value.Value;

        private static string ScopeNote(BranchScope scope) =>
            scope == null ? "غيرُ معروفٍ"
            : scope.Unrestricted ? "الكلُّ"
            : scope.BranchIds.Count == 0 ? "بلا مركزٍ مُسندٍ"
            : string.Join("|", scope.BranchIds);

        /// <summary>
        /// توحيدُ ردِّ الجسر: لا يُترك المتصفّحُ أمام صفرٍ لا سببَ له. تعطّلُ الخدمة
        /// أو غيابُ توكن البيئة يُرجعان برسالةٍ عربيةٍ ورمزٍ دلاليّ، والبياناتُ تمرّ
        /// كما هي لأن شكلَها ملكُ طبقةِ الإحصاء لا ملكُ هنا.
        /// </summary>
        private IActionResult Bridge(AnalyticsServiceReply reply, BranchScope scope = null)
        {
            if (!reply.Ok)
            {
                var status = reply.Status >= 400 ? reply.Status : 502;
                return StatusCode(status, ApiResponse<string>.Fail(reply.Message));
            }

            return Ok(ApiResponse<object>.Ok(new
            {
                available = true,
                unrestricted = scope == null ? (bool?)null : scope.Unrestricted,
                branches = scope == null ? null : scope.BranchIds,
                data = Masked(reply.Data),
                meta = reply.Meta
            }));
        }

        /// <summary>
        /// عنوانُ قاعدة البيانات ملكُ المشغّل لا اللوحة: «root@host:3307/db» يُقرأ من
        /// أيِّ موظفٍ يملك analytics.view ويفتح خريطةَ بنيةٍ داخلية. ما تحتاجه الشاشة
        /// هو reachable وعمرُ البيانات، لا أين تعيش.
        /// </summary>
        private static JsonNode Masked(JsonElement? data)
        {
            if (data == null || data.Value.ValueKind != JsonValueKind.Object) return null;
            var node = JsonSerializer.SerializeToNode(data.Value)?.AsObject();
            if (node != null && node.ContainsKey("dsn")) node.Remove("dsn");
            return node;
        }

        /// <summary>
        /// الحارسُ نفسُهُ في مسارِ الملفِ كما في مسارِ الشاشةِ، لا نسخةٌ ثانيةُ منه.
        /// تصديرٌ يقولُ للموظّفِ «اكتبْهُ وأرسلْهُ» ثمَّ يُرفقُ عنوانَ القاعدةِ في ورقةٍ
        /// أخطرُ من عرضِ اللوحةِ لأنَّ الملفَّ يعيشُ بعدَ الجلسةِ التي نزلَ فيها.
        /// </summary>
        private static JsonElement? PublicData(JsonElement? data)
        {
            var node = Masked(data);
            if (node == null) return null;
            using var doc = JsonDocument.Parse(node.ToJsonString());
            return doc.RootElement.Clone();
        }

        /// <summary>
        /// إعادة بناءِ النافذة الآن. أولُ بناءٍ يمسح ساعاتٍ ويعيد حسابَها من radacct،
        /// ومن يملك زرّاً كهذا يجب أن يملك القاعدةَ أيضاً؛ لذلكَ رمزه «analytics.rebuild»
        /// لا قالبَ له في الكتالوج، فلا يقرعه اليومَ إلا من تُسنَدُ إليه الصلاحيةُ باسمها.
        /// السقفُ 31 يوماً في الطلب الواحد حتى لا يتحول ضغطةَ زرٍ إلى مسحِ تاريخ.
        /// </summary>
        [HttpPost("rebuild")]
        [HasPermission("analytics.rebuild")]
        public async Task<IActionResult> Rebuild(int days = 1, bool backfill = false)
        {
            if (days < 1 || days > 31)
                return BadRequest(ApiResponse<string>.Fail("المدة ما بين يومٍ واحد و31 يوماً"));

            try
            {
                var now = DateTime.Now;
                var from = backfill ? now.Date.AddDays(-days) : now.AddHours(-24L * days);
                var report = await UsageRollupService.RunAsync(
                    RadiusService.ResolveConnectionString(_config),
                    _config.GetConnectionString("DefaultConnection"),
                    await ClientMapAsync(),
                    _options, from, now, _ => { }, HttpContext.RequestAborted);

                await _audit.Log("AnalyticsRebuild", "UsageRollup", 0,
                    $"إعادة بناء التلخيص التحليلي ({days} يومًا، backfill={backfill}): {report}");

                return Ok(ApiResponse<object>.Ok(new { report, workerEnabled = _options.RollupsEnabled },
                    "اكتمل بناء التلخيص"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail("تعذّر بناء التلخيص: " + ex.Message));
            }
        }

        private async Task<Dictionary<string, int>> ClientMapAsync()
        {
            var rows = await _db.Clients.AsNoTracking()
                .Where(c => c.Username != null)
                .Select(c => new { c.Id, c.Username })
                .ToListAsync();

            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows)
            {
                var bare = RadiusSessionService.StripRealm(r.Username);
                if (!string.IsNullOrEmpty(bare)) map[bare] = r.Id;
            }
            return map;
        }

        /// <summary>
        /// آخرُ ما سجلته RADIUS — من radacct نفسه وعلى وصلته هو، لأن قاعدةَ التطبيق
        /// لا تعرف radacct حين كان RADIUS على خادمٍ آخر. «لا بيانات» و«بيانات قديمة»
        /// وجهان مختلفان، واللوحة التي تخلطهما تكذبُ بصمت.
        /// </summary>
        private async Task<DateTime?> SourceLatestAsync()
        {
            var connStr = RadiusService.ResolveConnectionString(_config);
            if (string.IsNullOrWhiteSpace(connStr)) return null;

            try
            {
                await using var conn = new MySqlConnection(connStr);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    "SELECT MAX(COALESCE(acctstoptime, acctupdatetime, acctstarttime)) FROM radacct", conn);
                cmd.CommandTimeout = 60;
                var o = await cmd.ExecuteScalarAsync();
                return o == null || o == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(o);
            }
            catch
            {
                return null;
            }
        }
    }
}
