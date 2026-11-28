using System;
using ISPSystem.Data;
using ISPSystem.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// هل بُني المخطط فعلاً عند هذا الإقلاع؟ الاستدعاء في Program.cs يبتلع الاستثناءات
    /// حتى لا يفشل الإقلاع، فبلا هذه الشاشة يصير نصف المخطط مفقوداً بلا أي أثر.
    /// القراءة من ذاكرة العملية بعد آخر DatabaseUpgrader.Upgrade، بلا لمس للقاعدة.
    /// المُلخّص متاح بلا تسجيل دخول عمداً: حين تموت القاعدة لا يمكن الحصول على توكن
    /// أصلاً (تسجيل الدخول نفسه يلمس القاعدة)، فكانت هذه الشاشة أهم ما يُقرأ في أسوأ لحظة.
    /// الرسائل الكاملة تبقى للأدمن وحدها لأنها قد تحمل أسماء مضيفين وأسباب داخلية.
    /// </summary>
    [ApiController]
    [Route("api/schema")]
    [Authorize(Roles = "Admin")]
    public class SchemaStatusController : ControllerBase
    {
        [HttpGet("status")]
        [AllowAnonymous]
        public IActionResult Status()
        {
            var failures = DatabaseUpgrader.Failures;
            var privileged = User.Identity?.IsAuthenticated == true && User.IsInRole("Admin");
            var ran = DatabaseUpgrader.HasRun;

            return Ok(ApiResponse<object>.Ok(new
            {
                ranAt = DatabaseUpgrader.LastRunAt,
                hasRun = ran,
                failureCount = failures.Count,
                ok = ran && failures.Count == 0,
                failures = privileged ? failures : new string[0],
                note = !ran
                    ? "لم تُنفَّذ ترقية في هذه الجلسة — إما أن EnsureCreated فشل قبلها أو أن العملية لم تصل للترقية."
                    : (failures.Count == 0
                        ? "كل عبارات المخطط قُبلت."
                        : "بعض العبارات رُفضت: المخطط ناقص والتطبيق يعمل. أصلح العبارات ثم أعد الإقلاع — الترقية idempotent."),
                hint = privileged || failures.Count == 0
                    ? null
                    : "التفاصيل (بما فيها رسائل الاستثناء) خلف تسجيل دخول بدور Admin."
            }));
        }
    }
}
