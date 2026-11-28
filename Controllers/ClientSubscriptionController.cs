using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Data;
using ISPSystem.Helpers;

namespace ISPSystem.backend.Controllers
{
    /// <summary>
    /// نقطة «اشتراكى» لبوابة العميل. تُقرأ من مسار api/subscriptions/client الذي
    /// تستدعيه الواجهة أصلاً (frontend/src/pages/ClientPortal.tsx).
    ///
    /// لماذا كلاس مستقل؟ SubscriptionsController محميّ بسياسة Staff على مستوى الكلاس
    /// (RequireClaim Type=employee) فتُرفض توكنات العملاء قبل الوصول لأي إجراء؛ والنقطة
    /// كانت تسقط في GET api/subscriptions/{id} وتردّ 400، فتبقى اللوحة كلها فارغة لأن
    /// الواجهة تجمع طلباتها بـ Promise.all. إرخاء سياسة الكلاس كان يفتح GetById على أي
    /// توكن عميل فيقرأ اشتراك غيره — فبقيت نقاط الموظفين كما هي هنا.
    /// </summary>
    [ApiController]
    [Route("api/subscriptions")]
    [Authorize]
    public class ClientSubscriptionController : ControllerBase
    {
        private readonly AppDbContext _context;

        public ClientSubscriptionController(AppDbContext context)
        {
            _context = context;
        }

        // NameIdentifier يحمل Id العميل فقط حين صدر التوكن لبوابة العميل
        // (JwtService.GenerateToken(client) يضع Type=client).
        private int? ClientAccountId
        {
            get
            {
                if (!string.Equals(User.FindFirstValue("Type"), "client", StringComparison.OrdinalIgnoreCase))
                    return null;
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        /// <summary>
        /// آخر اشتراكات العميل (الأبعد انتهاءً) بخلاصة الباقة. لا شيء موجود = null
        /// بلا خطأ: اللوحة تعرض «لا يوجد» بدل أن تسقط بقية تبويباتها.
        /// </summary>
        [HttpGet("client")]
        public async Task<IActionResult> GetMySubscription()
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue)
                return Forbid();

            var sub = await _context.Subscriptions
                .AsNoTracking()
                .Where(s => s.ClientId == clientId.Value)
                .OrderByDescending(s => s.EndDate)
                .Select(s => new
                {
                    s.Id,
                    planName = s.Plan != null ? s.Plan.Name : null,
                    speed = s.Plan != null ? s.Plan.Speed : null,
                    s.StartDate,
                    s.EndDate,
                    s.IsActive,
                    s.Status
                })
                .FirstOrDefaultAsync();

            if (sub == null)
                return Ok(ApiResponse<object>.Ok(null, "لا يوجد اشتراك مسجل لهذا الحساب"));

            // الأيام المتبقية تُحسب بعد جلب الصف: ساعة الخادم هي مرجع العمل
            // (كل التواريخ تُكتب DateTime.Now) ولا ترجمة مؤمَنة لها في SQL.
            var daysRemaining = (int)Math.Ceiling((sub.EndDate - DateTime.Now).TotalDays);

            return Ok(ApiResponse<object>.Ok(new
            {
                id = sub.Id,
                planName = sub.planName,
                speed = sub.speed,
                startDate = sub.StartDate,
                endDate = sub.EndDate,
                isActive = sub.IsActive,
                status = sub.Status,
                daysRemaining
            }));
        }
    }
}
