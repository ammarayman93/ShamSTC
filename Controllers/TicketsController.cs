using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ISPSystem.Services;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using System.Security.Claims;

namespace ISPSystem.backend.Controllers
{
    [ApiController]
    [Route("api/tickets")]
    [Authorize]
    public class TicketsController : ControllerBase
    {
        private readonly ITicketService _service;
        private readonly BranchScopeService _branches;
        private readonly ILogger<TicketsController> _logger;

        public TicketsController(ITicketService service, BranchScopeService branches, ILogger<TicketsController> logger)
        {
            _service = service;
            _branches = branches;
            _logger = logger;
        }

        private int? UserId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        // توكن بوابة العميل (JwtService.GenerateToken(client)) يحمل Id العميل لا Id الموظف
        private bool IsClientToken =>
            string.Equals(User.FindFirstValue("Type"), "client", StringComparison.OrdinalIgnoreCase);

        [HttpGet]
        // كانَ البابُ مفتوحاً لكلِّ توكنٍ — وبوابةُ العميلِ لا تمرُّ منهُ (تسألُ
        // «/tickets/client» لا هذا)، فرمزَا الصفحةِ في قائمةِ التنقّلِ هما حاجزُها الآنَ.
        [HasPermission("tickets.view", "tickets.manage")]
        public async Task<IActionResult> GetAll([FromQuery] int? clientId, [FromQuery] string status)
        {
            try
            {
                // العميل لا يرى إلا تذاكره، أياً كان ما أرسله في الاستعلام
                if (IsClientToken) clientId = UserId;

                var result = await _service.GetAll(clientId, status);

                // موظّف المركز لا يرى تذاكر جاره: القائمة تُحمَّل كاملة أصلاً (لا
                // ترقيم هنا)، فالتصفية على المحمَّل لا في SQL.
                var scope = await _branches.CurrentAsync();
                if (!scope.Unrestricted)
                    result = _branches.FilterLoaded(result, scope, t => t.Client?.BranchId).ToList();

                // إسقاط مختصر بدل الكيان الكامل: قائمة التذاكر لا تحتاج بيانات
                // العميل الشخصية (رقم الهوية، العنوان، صور الثبوتية) المضمّنة معه.
                var rows = result.Select(t => new
                {
                    id = t.Id,
                    clientId = t.ClientId,
                    clientName = t.Client?.FullName,
                    title = t.Title,
                    description = t.Description,
                    status = t.Status,
                    priority = t.Priority,
                    category = t.Category,
                    assignedTo = t.AssignedTo,
                    assignedToName = t.AssignedUser?.FullName,
                    createdAt = t.CreatedAt,
                    resolvedAt = t.ResolvedAt
                }).ToList();

                return Ok(ApiResponse<object>.Ok(rows));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                // النصُّ الخامُ يصفُ أعمدةً وجداولٍ وسلسلةَ اتصالٍ أمام شاشةٍ عامةِ
                // الوصولِ لكل موظفٍ: السجلُّ يحفظُ التفصيلَ، والواجهةُ تسمعُ حكماً.
                _logger.LogError(ex, "قائمةُ التذاكرِ: تعذّرَ تحميلُها.");
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر تحميل التذاكر — السببُ في سجلِّ النظامِ."));
            }
        }

        /// <summary>
        /// تذاكر صاحب التوكن فقط — المسار الذي تناديه بوابة العميل. بدونه يسقط
        /// "client" في GET api/tickets/{id} وتردّ 400 (تحويل النص إلى رقم يفشل).
        /// توكن الموظف مرفوض هنا عمداً: قائمة الموظف هي GET api/tickets.
        /// </summary>
        [HttpGet("client")]
        public async Task<IActionResult> GetMyTickets()
        {
            if (!IsClientToken)
                return Forbid();

            var result = await _service.GetAll(UserId ?? 0, null);

            var rows = result.Select(t => new
            {
                id = t.Id,
                title = t.Title,
                status = t.Status,
                priority = t.Priority,
                category = t.Category,
                createdAt = t.CreatedAt,
                resolvedAt = t.ResolvedAt
            }).ToList();

            return Ok(ApiResponse<object>.Ok(rows));
        }

        /// <summary>
        /// تذكرة واحدة مع ردودها. يُعيد إسقاطاً مختصراً بدل الكيان الكامل حتى
        /// لا تخرج بيانات العميل الشخصية (رقم الهوية، الصور) مع التذكرة.
        /// </summary>
        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(int id)
        {
            var ticket = await _service.GetById(id);
            if (ticket == null)
                return NotFound(ApiResponse<string>.Fail("التذكرة غير موجودة"));

            if (IsClientToken && ticket.ClientId != (UserId ?? 0))
                return NotFound(ApiResponse<string>.Fail("التذكرة غير موجودة"));

            // الحارس للموظفين: توكن العميل غير مُقيَّد بمراكز، ومصاحبُه مُحصور فوق.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), ticket.ClientId, "التذكرة");

            var replies = (ticket.Replies ?? new List<TicketReply>())
                .OrderBy(r => r.CreatedAt)
                .Select(r => new
                {
                    id = r.Id,
                    message = r.Message,
                    isClient = r.IsClient,
                    authorName = r.IsClient ? ticket.Client?.FullName : r.User?.FullName,
                    createdAt = r.CreatedAt
                })
                .ToList();

            return Ok(ApiResponse<object>.Ok(new
            {
                id = ticket.Id,
                clientId = ticket.ClientId,
                clientName = ticket.Client?.FullName,
                title = ticket.Title,
                description = ticket.Description,
                status = ticket.Status,
                priority = ticket.Priority,
                category = ticket.Category,
                assignedTo = ticket.AssignedTo,
                assignedToName = ticket.AssignedUser?.FullName,
                resolution = ticket.Resolution,
                createdAt = ticket.CreatedAt,
                resolvedAt = ticket.ResolvedAt,
                replies
            }));
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateTicketDto dto)
        {
            try
            {
                if (dto == null)
                    return BadRequest(ApiResponse<string>.Fail("بيانات التذكرة غير صالحة"));

                // العميل يفتح تذكرة لنفسه فقط
                if (IsClientToken) dto.ClientId = UserId ?? 0;
                else await _branches.EnsureClientVisible(await _branches.CurrentAsync(), dto.ClientId, "العميل");

                var ticket = await _service.Create(dto);
                return Ok(ApiResponse<Ticket>.Ok(ticket));
            }
            catch (BranchScopeException) { throw; }
            catch (TicketException tex)
            {
                return BadRequest(ApiResponse<string>.Fail(tex.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "فتحُ تذكرةٍ: تعذّرَ الحفظُ.");
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر فتح التذكرة — السببُ في سجلِّ النظامِ."));
            }
        }

        [HttpPut("{id}/status")]
        // «tickets.manage» أوسعُ من البابِ (يملِكُها الموظفُ أيضاً)، فبقيتِ القائمةُ
        // النصّيّةُ حاجزاً ثانياً فوقَ الرمزِ: التلاقي يُخرجُ الدعمَ والإدارةَ كما اليومَ،
        // والرمزُ يخرجُ من عدادِ البابِ المفتوحِ على كلِّ يدٍ.
        [Authorize(Roles = "Admin,Support")]
        [HasPermission("tickets.manage")]
        public async Task<IActionResult> UpdateStatus(int id, [FromBody] UpdateTicketStatusDto dto)
        {
            try
            {
                // الحالة تُقرَّر في مركز التذكرة: تُقرأ قبل الكتابة، فالتحديث نفسه
                // لا يترك فرصةً للتراجع.
                var current = await _service.GetById(id);
                if (current == null)
                    return NotFound(ApiResponse<string>.Fail("التذكرة غير موجودة"));
                await _branches.EnsureClientVisible(await _branches.CurrentAsync(), current.ClientId, "التذكرة");

                var ticket = await _service.UpdateStatus(id, dto);

                if (ticket == null)
                    return NotFound(ApiResponse<string>.Fail("التذكرة غير موجودة"));

                return Ok(ApiResponse<Ticket>.Ok(ticket));
            }
            catch (BranchScopeException) { throw; }
            catch (TicketException tex)
            {
                return BadRequest(ApiResponse<string>.Fail(tex.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "تغييرُ حالةِ التذكرةِ {Id}: تعذّرَ الحفظُ.", id);
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر تحديث حالة التذكرة — السببُ في سجلِّ النظامِ."));
            }
        }

        [HttpPost("{id}/reply")]
        public async Task<IActionResult> AddReply(int id, [FromBody] AddReplyDto dto)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dto?.Message))
                    return BadRequest(ApiResponse<string>.Fail("نص الرد مطلوب"));

                if (dto.Message.Trim().Length > 4000)
                    return BadRequest(ApiResponse<string>.Fail("الرد طويل — 4000 حرف كحد أقصى"));

                dto.Message = dto.Message.Trim();

                // هوية كاتب الرد تُؤخذ من التوكن: العمود UserId مرتبط بجدول Users،
                // وأي قيمة يرسلها المتصفح تكسر المفتاح الأجنبي أو تنسب الرد لغير كاتبه.
                if (IsClientToken)
                {
                    var clientId = UserId ?? 0;

                    // الملكية قبل الكتابة: _service.AddReply يقبل أي ticketId.
                    var ticket = await _service.GetById(id);
                    if (ticket == null || ticket.ClientId != clientId)
                        return NotFound(ApiResponse<string>.Fail("التذكرة غير موجودة"));

                    dto.UserId = null;
                    dto.IsClient = true;
                }
                else
                {
                    dto.UserId = UserId ?? 0;
                    dto.IsClient = false;

                    if (dto.UserId <= 0)
                        return BadRequest(ApiResponse<string>.Fail("تعذّر تحديد المستخدم الحالي"));

                    // الردّ داخل تذكرة جاره كان سيجعل شاشة الدعم تقرأ وتكتب خارج مركزها.
                    var owned = await _service.GetById(id);
                    if (owned == null)
                        return NotFound(ApiResponse<string>.Fail("التذكرة غير موجودة"));
                    await _branches.EnsureClientVisible(await _branches.CurrentAsync(), owned.ClientId, "التذكرة");
                }

                var reply = await _service.AddReply(id, dto);

                if (reply == null)
                    return NotFound(ApiResponse<string>.Fail("التذكرة غير موجودة"));

                // إسقاط مختصر: الكيان يحمل Ticket → Replies → Ticket، وتسلسله يقع في دورة
                return Ok(ApiResponse<object>.Ok(new
                {
                    id = reply.Id,
                    message = reply.Message,
                    isClient = reply.IsClient,
                    createdAt = reply.CreatedAt
                }));
            }
            catch (BranchScopeException) { throw; }
            catch (TicketException tex)
            {
                return BadRequest(ApiResponse<string>.Fail(tex.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "الردُّ داخل التذكرةِ {Id}: تعذّرَ الحفظُ.", id);
                return StatusCode(500, ApiResponse<string>.Fail("تعذّر حفظ الرد — السببُ في سجلِّ النظامِ."));
            }
        }
    }
}