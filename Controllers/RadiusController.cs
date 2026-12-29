using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Services;
using ISPSystem.Models;
using ISPSystem.DTOs;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize(Policy = "Staff")]
    public class RadiusController : ControllerBase
    {
        private readonly RadiusClientService _radiusClient;
        private readonly RadiusSessionService _sessions;
        private readonly RadiusReconcileService _reconcile;
        private readonly StaleSessionService _stale;
        private readonly SpeedBoostService _boosts;
        private readonly AuditService _audit;
        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;
        private readonly RadiusServerConfig _config;
        private readonly ILogger<RadiusController> _logger;

        public RadiusController(
            RadiusClientService radiusClient,
            RadiusSessionService sessions,
            RadiusReconcileService reconcile,
            StaleSessionService stale,
            SpeedBoostService boosts,
            AuditService audit,
            AppDbContext context,
            BranchScopeService branches,
            IOptions<RadiusServerConfig> config,
            ILogger<RadiusController> logger)
        {
            _radiusClient = radiusClient;
            _sessions = sessions;
            _reconcile = reconcile;
            _stale = stale;
            _boosts = boosts;
            _audit = audit;
            _context = context;
            _branches = branches;
            _config = config.Value;
            _logger = logger;
        }

        [HttpPost("authenticate")]
        [HasPermission("radius.auth.probe")]
        public async Task<IActionResult> Authenticate([FromBody] RadiusAuthenticateDto dto)
        {
            if (dto == null)
                return BadRequest(new { message = "بيانات المصادقة مطلوبة" });

            var validation = NetworkInputValidation.Identifier(dto.Username, "اسم المستخدم", 253)
                ?? NetworkInputValidation.Utf8ByteLength(dto.Username?.Trim(), "اسم المستخدم", 253)
                ?? NetworkInputValidation.PapPassword(dto.Password);
            if (validation != null) return BadRequest(new { message = validation });

            var networkError = UserService.ValidateNetworkFields(dto.MacAddress, dto.NasIp);
            if (networkError != null) return BadRequest(new { message = networkError });

            var username = dto.Username.Trim();
            try
            {
                var response = await _radiusClient.AuthenticateAsync(
                    username,
                    dto.Password,
                    dto.NasIp,
                    dto.MacAddress
                );

                return Ok(new
                {
                    success = response.Success,
                    code = response.Code,
                    message = response.Message,
                    attributes = response.Attributes
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS authentication error");
                return StatusCode(500, new { message = "تعذّر الاتصال بخادم RADIUS — راجع سجل الخادم" });
            }
        }

        [HttpPost("test")]
        [HasPermission("radius.connection.test")]
        public async Task<IActionResult> TestConnection()
        {
            // الاسم العشوائي يقصد به رفض: المطلوب إثبات أن السيرفر يردّ على باب 1812
            // بالسر الصحيح، لا أن حساباً محدداً يعمل — فحساب الفحص لم يعد يُزرع.
            var probe = $"probe@sham.net";
            try
            {
                var response = await _radiusClient.AuthenticateAsync(probe, Guid.NewGuid().ToString("N"));
                return Ok(new
                {
                    connected = response.Code != "Error",
                    server = _config.Host,
                    port = _config.Port,
                    note = "اسم فحص عشوائي: مرفوض فهذا طبيعي، والمهم أن السيرفر ردّ",
                    response
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS connection test failed");
                return StatusCode(500, new
                {
                    connected = false,
                    error = "تعذّر الاتصال بخادم RADIUS — راجع سجل الخادم",
                    server = _config.Host,
                    port = _config.Port
                });
            }
        }

        // ===== الجلسات الحيّة =====

        /// <summary>من متصل الآن: كل سطر radacct لم يُغلَق، موصولاً بهوية صاحبه.</summary>
        [HttpGet("sessions")]
        [HasPermission("radius.view")]
        public async Task<IActionResult> GetSessions([FromQuery] string? search = null)
        {
            var validation = NetworkInputValidation.Text(search, "بحث الجلسات", 200);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            var rows = await _sessions.GetSessionsAsync(search?.Trim());
            return Ok(ApiResponse<object>.Ok(new { data = rows, total = rows.Count }));
        }

        [HttpGet("sessions/summary")]
        [HasPermission("radius.view")]
        public async Task<IActionResult> GetSessionsSummary()
            => Ok(ApiResponse<object>.Ok(await _sessions.GetSummaryAsync()));

        /// <summary>
        /// جردُ «حسابٌ واحدٌ وجلسةٌ واحدة على أي برج»: الصناديقُ التي لا سطرَ لها في
        /// RADIUS، والسطورُ التي لا بطاقة لها، والحدُّ الناقص أو المخالف، والأسماءُ
        /// الحيّة بخطّين الآن. للمالك وحده: جردٌ على الشبكة كلِّها لا على مركزٍ واحد،
        /// وأسماءُ البطاقاتِ فيه ليست لموظفٍ أن يقرأ دفترَ جارِه.
        /// </summary>
        [HttpGet("session-policy")]
        [HasPermission("radius.policy.view")]
        public async Task<IActionResult> GetSessionPolicy([FromQuery] int take = 50)
        {
            if (take is < 1 or > 500)
                return BadRequest(ApiResponse<string>.Fail("عدد سجلات الجرد يجب أن يكون بين 1 و500"));
            return Ok(ApiResponse<object>.Ok(await _sessions.GetSessionPolicyAsync(false, take)));
        }

        /// <summary>
        /// الكتابةُ للحدّ وحده: لا تُنشئ حساباً لم يُهيَّأ، ولا تلمس هويةً لا بطاقة
        /// لها، ولا تُغلِق جلسةً قائمة — الخطّان المفتوحان يُريان في الجرد ويُفصلان
        /// من لوحة الجلسات، فالإصلاحُ الصامتُ لمستخدمٍ حيٍّ قرارٌ ليس قرار هذه الشاشة.
        /// </summary>
        [HttpPost("session-policy/apply")]
        [HasPermission("radius.policy.apply")]
        public async Task<IActionResult> ApplySessionPolicy([FromQuery] int take = 50)
        {
            if (take is < 1 or > 500)
                return BadRequest(ApiResponse<string>.Fail("عدد سجلات الجرد يجب أن يكون بين 1 و500"));

            var report = await _sessions.GetSessionPolicyAsync(true, take);
            await _audit.Log("RadiusSessionPolicy", "System", 0,
                $"ضبط {RadiusService.SessionLimitAttribute}={RadiusService.SessionLimit}: " +
                $"{report.Fixed} من {report.NeedsFix} هوية، و{report.UnprovisionedTotal} بطاقةً بلا حسابٍ في RADIUS، " +
                $"و{report.OrphanTotal} هويةً بلا بطاقة");
            return Ok(ApiResponse<object>.Ok(report,
                report.Fixed == 0 ? "لا شيء ليُضبط — الحدُّ مكتوبٌ حيث يجب" : $"ضُبط الحدّ لـ{report.Fixed} هوية"));
        }

        /// <summary>
        /// مُصالحةُ اللوحةِ مع radcheck (#255 — البند 2.7): جردٌ لا كتابة. يُجيبُ عن
        /// «كم باباً مفتوحاً على خطٍّ منتهٍ؟» و«كم مشتركاً دفعَ وبطاقتهُ مرفوضةٌ؟»
        /// ويُسَمّي اليتامى بلا أن يمسَّ أحداً. للأدمن وحدَه: دفترُ البطاقاتِ كلِّها،
        /// وليس لموظفِ مركزٍ أن يقرأَ أسماءَ جيرانِه.
        /// </summary>
        [HttpGet("reconcile")]
        [HasPermission("radius.reconcile.view")]
        public async Task<IActionResult> GetReconcile([FromQuery] int take = 50)
        {
            if (take is < 1 or > 500)
                return BadRequest(ApiResponse<string>.Fail("عدد سجلات الجرد يجب أن يكون بين 1 و500"));
            return Ok(ApiResponse<object>.Ok(await _reconcile.ReconcileAsync(false, take)));
        }

        /// <summary>
        /// الكتابةُ محصورةٌ في ثلاثةِ أفعالٍ: قفلُ بابٍ مفتوحٍ على منتهٍ، ورفعُ رفضٍ عن
        /// حيٍّ، وإعادةُ كتابةِ سطرِ Expiration. لا تُنشئُ حساباً ولا تلمسُ radreply ولا
        /// تحذفُ هويةً — واليدُ تقفُ خلفَ Radius:Reconcile:AutoRepair، وسقفُ الدورةِ حاكمٌ
        /// حتى معَها: من يفتحُ البابَينِ معاً لا يريدُ ثلاثَ مئةِ كتابةٍ في دقيقة.
        /// </summary>
        [HttpPost("reconcile/apply")]
        [HasPermission("radius.reconcile.apply")]
        public async Task<IActionResult> ApplyReconcile([FromQuery] int take = 50)
        {
            if (take is < 1 or > 500)
                return BadRequest(ApiResponse<string>.Fail("عدد سجلات الجرد يجب أن يكون بين 1 و500"));

            var report = await _reconcile.ReconcileAsync(true, take);
            var knobs = _reconcile.Knobs();
            await _audit.Log("RadiusReconcile", "System", 0,
                $"مُصالحةُ RADIUS: {report.Cards} بطاقةً، {report.Critical} حرجاً، " +
                $"{report.Repaired} إصلاحاً من سقفِ {knobs.MaxRepairs}، {report.Failed} تعذّرَ، " +
                $"{report.Deferred} أُجِّلَ، {report.OrphanTotal} هويةً بلا بطاقةٍ.");
            return Ok(ApiResponse<object>.Ok(report,
                report.Reachable
                    ? report.Repaired == 0
                        ? "لا شيءَ ليُصلَح — اللوحةُ وRADIUS متطابقانِ في حدودِ هذه الدورة"
                        : $"أُصلِحَ {report.Repaired} بطاقةً"
                    : "لم تُقرَأْ قاعدةُ RADIUS، فلا جردَ ولا كتابة"));
        }

        /// <summary>
        /// جردُ الجلساتِ البائتةِ (#256 — البند 2.6): كم سطراً مفتوحاً بلا Stop، وكم منها
        /// حيٌّ عندَ راوترِهِ، وكم منها صامتٌ ولا سبيلَ لإثباتِ غيابِهِ. قراءةٌ لا تكتبُ:
        /// لا تُغلَقُ حصةٌ من شاشةٍ بلا أن تُقرَأَ العلبةُ نفسُها. للأدمنِ وحدَهُ — أسماءُ
        /// المشتركين وعناوينُهم على مستوىِ الشركةِ كلِّها.
        /// </summary>
        [HttpGet("stale-sessions")]
        [HasPermission("radius.stale.view")]
        public async Task<IActionResult> GetStaleSessions([FromQuery] int take = 100)
        {
            if (take is < 1 or > StaleSessionPolicy.MaxScanRows)
                return BadRequest(ApiResponse<string>.Fail($"عدد سجلات الجرد يجب أن يكون بين 1 و{StaleSessionPolicy.MaxScanRows}"));

            var report = await _stale.RunAsync(false, take);
            var knobs = _stale.Knobs();
            return Ok(ApiResponse<object>.Ok(report,
                report.RadiusReachable
                    ? $"{report.Ghosts} جلسةً مُثبَتةَ الغيابِ من {report.OpenRows} سطراً مفتوحاً، و{report.SilentUnproven} صامتاً بلا إثباتٍ " +
                      $"(مهلةُ الصمتِ {knobs.StaleMinutes}د، سقفُ الدورةِ {knobs.MaxCloses}) — جردٌ لا إغلاق"
                    : "لم تُقرَأْ قاعدةُ RADIUS، فلا جردَ"));
        }

        /// <summary>
        /// اليدُ هنا إغلاقٌ محاسبيٌّ لسطرٍ واحدٍ بمفتاحِهِ، لا مسحُ أسماءٍ: لا يُمَسُّ سطرٌ
        /// إلا إذا أجابتِ العلبةُ أنَّ صاحبَها ليسَ عندها، ولا تُغلَقُ أكثرَ من سقفِ الدورةِ،
        /// ولا يُختلَعُ وقتُ الجلسةِ (Acct-Stop الحقيقيُّ يحملُ عدّادَ الراوترِ). تُكتَبُ
        /// في auditlogs لأنَّ كلَّ سطرٍ يُغلَقُ هنا سؤالٌ عن فوترةٍ لا عن صحةِ شاشةٍ.
        /// </summary>
        [HttpPost("stale-sessions/close")]
        [HasPermission("radius.stale.close")]
        public async Task<IActionResult> CloseStaleSessions([FromQuery] int take = 100)
        {
            if (take is < 1 or > StaleSessionPolicy.MaxScanRows)
                return BadRequest(ApiResponse<string>.Fail($"عدد سجلات الجرد يجب أن يكون بين 1 و{StaleSessionPolicy.MaxScanRows}"));

            var report = await _stale.RunAsync(true, take);
            var knobs = _stale.Knobs();
            await _audit.Log("StaleSessions", "RadAcct", 0,
                $"إغلاقٌ يدويٌّ للجلساتِ البائتةِ: {report.Closed} إغلاقاً من {report.Ghosts} شبحاً مُثبَتاً " +
                $"({report.OpenRows} سطراً مفتوحاً، {report.SilentUnproven} صامتاً بلا إثباتٍ، {report.AlreadyClosed} سبقتْهُ الشبكةُ، " +
                $"{report.SkippedByCeiling} فوقَ سقفِ {knobs.MaxCloses}، {report.Failed} تعذّرَ) " +
                $"| مهلةُ صمتٍ {knobs.StaleMinutes}د وacctterminatecause={report.TerminateCause} | {report.Note}");

            if (report.Alert != null)
                await _audit.Log("StaleSessions", "RadAcct", 0, report.Alert, "Warning");

            return Ok(ApiResponse<object>.Ok(report,
                report.RadiusReachable
                    ? report.Closed == 0
                        ? "لم يُغلَقْ شيءٌ — لا شبحَ مُثبَتاً من راوترِهِ في حدودِ هذه الدورةِ"
                        : $"أُغلِقَ {report.Closed} جلسةً مُثبَتةَ الغيابِ برأْيِ راوترِها"
                    : "لم تُقرَأْ قاعدةُ RADIUS، فلا إغلاقَ"));
        }

        /// <summary>
        /// إغلاق محاسبي لجلسة (acctstoptime + Admin-Reset). اسم المستخدم في المتن لا
        /// في المسار: العناوين تحمل @ ونقاطاً، والممرّر المقصوص على أول نقطة كان
        /// سيفصل مستخدماً غير الذي نقر عليه الموظف.
        /// </summary>
        [HttpPost("sessions/disconnect")]
        [HasPermission("radius.disconnect")]
        public async Task<IActionResult> Disconnect([FromBody] DisconnectSessionDto dto)
        {
            var validation = NetworkInputValidation.Identifier(dto?.Username, "اسم المستخدم", 253);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            var username = dto.Username.Trim();

            // الفصل قبل التحقق لا بعده: الكتابةُ في radacct لا تُستدرك بعد أن تقع.
            // البطاقة المجهولة تُرفض مع صاحبها المجهول، فلا يقطع مُقيَّدٌ جلسةً لا يعرف
            // مركزَها. «user@domain» اسمُ جلسة لا اسم حساب: المشترك مسجّل بالمجرّد،
            // فالمطابقة بالاسمين معاً حتى لا يبقى السجل بلا بطاقة.
            var bare = username.Contains('@') ? username.Split('@')[0] : username;
            var owner = await _context.Clients
                .Where(c => c.Username == username || c.Username == bare)
                .Select(c => new { c.Id, c.BranchId })
                .FirstOrDefaultAsync();
            // المعرّف من البطاقة لا من اسمٍ يقرؤه الموظف: السجل يُقرأ لاحقاً على بطاقة
            // المشترك، فربطه بالاسم وحده يتركه يتيماً عند أول تغيير اسم مستخدم.
            var ownerId = owner?.Id ?? 0;

            _branches.EnsureVisible(await _branches.CurrentAsync(), owner?.BranchId, "فصل الجلسة");

            var closed = await _sessions.CloseAccountingSessionAsync(username);
            if (closed == 0)
                return BadRequest(ApiResponse<string>.Fail("تعذّر إغلاق الجلسة في RADIUS — تحقق من الاتصال أو من أن للجلسة سجلاً"));

            // «جلسة» واحدة لا تُقال لسطرين: العدد هو ما وقع فعلاً في radacct،
            // والموظف يقرأ السجل لاحقاً فيسأله كم قطعت لا لماذا. الصيغ مفكوكة
            // لا ملصقة: «لـجلسة» و«2 جلسة» لسانُ آليٍّ، والعربية تثنّي وتجمع.
            var forAudit = closed switch
            {
                1 => "لجلسة",
                2 => "لجلستين",
                _ => $"لـ{closed} جلسات"
            };
            var forStaff = closed switch
            {
                1 => "جلسة واحدة",
                2 => "جلستان",
                _ => $"{closed} جلسات"
            };
            // بطاقةٌ لا صاحب لها تبقى بلا عميل في السجل: EntityId=0 مع Entity="Client"
            // توحي بأول بطاقة في النظام، والجلسة قد تكون لاسمٍ لا يعرفه التطبيق.
            await _audit.Log("RadiusSessionClose", ownerId > 0 ? "Client" : "RadiusSession", ownerId,
                $"إغلاق حسابي {forAudit} «{username}»");
            return Ok(ApiResponse<object>.Ok(new
            {
                username,
                closedSessions = closed,
                accountingClosed = true,
                message = $"أُغلقت {forStaff} في سجل RADIUS. حدّ السرعة الجديد لا يسري على جلسة PPP قائمة — " +
                          "أعد اتصال المشترك من الراوتر أو فصله من شاشة العميل لتُطبَّق السرعة."
            }));
        }

        // ===== رفع السرعة المدفوع =====

        [HttpGet("speed-boosts")]
        [HasPermission("radius.view")]
        public async Task<IActionResult> GetBoosts(
            [FromQuery] int? clientId = null,
            [FromQuery] string? status = null,
            [FromQuery] string? search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 25)
        {
            if (clientId is <= 0)
                return BadRequest(ApiResponse<string>.Fail("معرّف العميل يجب أن يكون رقماً موجباً"));
            if (page < 1 || pageSize is < 1 or > 200)
                return BadRequest(ApiResponse<string>.Fail("رقم الصفحة يجب أن يكون موجباً وحجم الصفحة بين 1 و200"));

            var validation = NetworkInputValidation.Identifier(status, "حالة الرفع", 32, required: false)
                ?? NetworkInputValidation.Text(search, "بحث الرفع", 200);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            var (items, total) = await _boosts.ListAsync(clientId, status, search?.Trim(), page, pageSize);
            return Ok(ApiResponse<object>.Ok(new
            {
                data = items.Select(b => SpeedBoostService.ToDto(b)),
                total,
                page,
                pageSize
            }));
        }

        /// <summary>الرفع الساري لمشترك — ليعرف الموظف أن تحت يده رفعاً قبل أن يبيع آخر.</summary>
        [HttpGet("speed-boosts/active/{clientId:int}")]
        [HasPermission("radius.view")]
        public async Task<IActionResult> GetActiveBoost(int clientId)
        {
            if (clientId <= 0)
                return BadRequest(ApiResponse<string>.Fail("معرّف العميل يجب أن يكون رقماً موجباً"));

            var boost = await _boosts.GetActiveAsync(clientId);
            return Ok(ApiResponse<object>.Ok(boost == null ? null : SpeedBoostService.ToDto(boost)));
        }

        [HttpPost("speed-boost")]
        [HasPermission("radius.boost")]
        public async Task<IActionResult> CreateBoost([FromBody] CreateSpeedBoostDto dto)
        {
            if (dto == null || dto.ClientId <= 0)
                return BadRequest(ApiResponse<string>.Fail("اختر المشترك"));
            if (dto.Days is < 1 or > 365)
                return BadRequest(ApiResponse<string>.Fail("مدة رفع السرعة يجب أن تكون بين يوم و365 يوماً"));
            if (dto.Amount < 0 || dto.Amount > 9_999_999_999_999_999.99m)
                return BadRequest(ApiResponse<string>.Fail("مبلغ رفع السرعة غير صالح"));

            var validation = NetworkInputValidation.Text(dto.Speed, "السرعة", 64, required: true)
                ?? NetworkInputValidation.Text(dto.Notes, "ملاحظات الرفع", 400);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            string speed;
            try
            {
                speed = RadiusService.NormalizeRateOrThrow(dto.Speed);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }

            try
            {
                bool applyNow = dto.ApplyNow ?? true;
                var (boost, session) = await _boosts.CreateAsync(dto.ClientId, speed, dto.Days,
                    dto.Amount, dto.Notes, CurrentUserId, CurrentUserName, applyNow);

                try
                {
                    await _audit.Log("SpeedBoost", "Client", boost.ClientId,
                        $"رفع سرعة «{boost.Username}»: {boost.FromRate} ← {boost.ToRate} حتى {boost.ExpiresAt:yyyy-MM-dd HH:mm} بمبلغ {boost.Amount} — جلسة: {session}");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Speed boost audit failed for client {ClientId}", boost.ClientId);
                }

                // الشاشةُ كانتْ تَعِدُ وحدها: «تُطبَّق عند إعادة الاتصالِ» جملةٌ تصحُّ على
                // من لم يُفصَلْ، وتكذبُ على من فُصلَتْ جلستُهُ فلم يعدْ بحاجةِ وعدٍ.
                return Ok(ApiResponse<object>.Ok(SpeedBoostService.ToDto(boost, session),
                    SpeedBoostService.RateSentence(boost.Username, boost.ToRate, boost.FromRate, applyNow, session)));
            }
            catch (BranchScopeException) { throw; }
            catch (SpeedBoostRejectionException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Create speed boost failed for client {ClientId}", dto.ClientId);
                return StatusCode(502, ApiResponse<string>.Fail("تعذّر تنفيذ رفع السرعة — راجع اتصال RADIUS وسجل الخادم"));
            }
        }

        [HttpPost("speed-boosts/{id:int}/cancel")]
        [HasPermission("radius.boost")]
        public async Task<IActionResult> CancelBoost(int id)
        {
            if (id <= 0)
                return BadRequest(ApiResponse<string>.Fail("معرّف رفع السرعة يجب أن يكون رقماً موجباً"));

            try
            {
                var (boost, session) = await _boosts.CancelAsync(id, CurrentUserName);
                try
                {
                    await _audit.Log("SpeedBoostCancel", "Client", boost.ClientId,
                        $"إلغاء رفع سرعة «{boost.Username}» ورجوع الحد إلى {boost.FromRate} — جلسة: {session}");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Speed boost cancellation audit failed for {BoostId}", id);
                }
                // الرجوعُ في radreply لا يُنزلُ السقفَ عن اتصالٍ قائمٍ: بقاؤهُ على
                // المرفوعِ بعدَ الإلغاءِ تسرّبٌ، فلا يُقالُ «رجعتِ السرعةُ» وهوَ سارٍ.
                return Ok(ApiResponse<object>.Ok(SpeedBoostService.ToDto(boost, session),
                    SpeedBoostService.RateSentence(boost.Username, boost.FromRate, boost.ToRate,
                        applyNow: true, session)));
            }
            catch (BranchScopeException) { throw; }
            catch (SpeedBoostRejectionException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Cancel speed boost failed for {BoostId}", id);
                return StatusCode(502, ApiResponse<string>.Fail("تعذّر إلغاء رفع السرعة — راجع اتصال RADIUS وسجل الخادم"));
            }
        }

        private int? CurrentUserId
        {
            get
            {
                var id = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                return int.TryParse(id, out var n) ? n : null;
            }
        }

        private string CurrentUserName
        {
            get
            {
                var full = User.FindFirst("FullName")?.Value;
                return string.IsNullOrWhiteSpace(full)
                    ? (User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value ?? "unknown")
                    : full;
            }
        }
    }

    public class DisconnectSessionDto
    {
        public string Username { get; set; } = string.Empty;
    }

    public class CreateSpeedBoostDto
    {
        public int ClientId { get; set; }
        public string Speed { get; set; } = string.Empty;
        public int Days { get; set; } = 7;
        public decimal Amount { get; set; }
        public string? Notes { get; set; }

        /// <summary>true = اقطعِ الجلسةَ القائمةَ ليدفعَ المشترِكُ ثمنَ ما اشترى الآنَ.</summary>
        public bool? ApplyNow { get; set; }
    }
}
