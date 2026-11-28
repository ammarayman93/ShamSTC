using System;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.AspNetCore.Http;

namespace ISPSystem.Middleware
{
    /// <summary>
    /// يسجّل القطع بالحدّ (429) على بوابات الدخول.
    ///
    /// لماذا وسيطٌ مستقلّ قبل <c>UseIpRateLimiting</c>؟ لأن الوسيط المُقيِّد يُجيب بنفسه
    /// ولا يُمرّر لأسفل: أي سجلٍ موصولٍ بعده — كسجل الرفض — لا يُستدعى أصلاً حين تُقطع
    /// المحاولة. والنتيجة أن أكثر ما يهمّ في الهجمة (الطوفان الذي سبق القفل) كان يمرّ
    /// بلا أثر، ولا يُرى منه في اللوحة إلا ما نجح في الوصول إلى الكود.
    ///
    /// لا اسم مستخدم هنا: القطع يقع قبل أن يقرأ أحدُ الجسم، فمفتاح الحدث هو العنوان
    /// والمسار — وهو ما يُتَّخذ عليه قرار الحجب أصلاً.
    /// </summary>
    public class ThrottleAuditMiddleware
    {
        private readonly RequestDelegate _next;

        // نفس المسارات ذات القاعدة الضيّقة في Startup: أي حدٍّ عامّ (600/دقيقة) ليس
        // حدثاً أمنياً بل صفحة ثقيلة، فلا يُكتب له سجل.
        private static readonly string[] GuardedPaths =
        {
            "/api/auth/login",
            "/api/auth/client/login",
            "/api/client-portal/change-password",
            "/api/client-portal/activation",
        };

        public ThrottleAuditMiddleware(RequestDelegate next)
        {
            _next = next;
        }

        public async Task InvokeAsync(HttpContext context, AuditService audit)
        {
            await _next(context);

            if (context.Response.StatusCode != Status429TooManyRequests) return;

            var path = context.Request.Path.HasValue ? context.Request.Path.Value : string.Empty;
            if (!IsGuarded(path)) return;

            var ip = context.Connection.RemoteIpAddress?.ToString() ?? "غير معروف";
            if (!AuditSuppressor.ShouldWrite($"429|{path}|{ip}", out var suppressed)) return;

            var details = $"حدّ المحاولات قطع {context.Request.Method} {path} من {ip}"
                + (suppressed > 0 ? $" — ومثلها مُسقطة خلال النافذة: {suppressed}" : "");

            await audit.LogSecurity("LoginThrottled", "Denied", details, "Auth", 0);
        }

        private static bool IsGuarded(string path)
        {
            foreach (var guarded in GuardedPaths)
                if (path.StartsWith(guarded, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private const int Status429TooManyRequests = 429;
    }
}
