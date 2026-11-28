using System;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.AspNetCore.Http;

namespace ISPSystem.Middleware
{
    /// <summary>
    /// يلتقط رفض الـ API (401/403) ويكتبه في سجل التدقيق.
    /// لماذا وسط الأنابيب لا في كل كنترولر؟ لأن الوصول المرفوض يحدث قبل الكود الأصلي،
    /// وأي محاولة تخمين توكن أو صلاحيات كانت تسقط بلا أثر.
    ///
    /// مضاد للإغراق عند <see cref="AuditSuppressor"/>: الرفض يتكرّر بالمئات تحت الهجمة،
    /// والسطر الواحد كلّ خمس دقائق يحمل عدد ما أُسقط قبله.
    /// </summary>
    public class SecurityAuditMiddleware
    {
        private readonly RequestDelegate _next;

        public SecurityAuditMiddleware(RequestDelegate next)
        {
            _next = next;
        }

        public async Task InvokeAsync(HttpContext context, AuditService audit)
        {
            await _next(context);

            var status = context.Response.StatusCode;
            if (status != Status401Unauthorized && status != Status403Forbidden) return;

            var path = context.Request.Path.HasValue ? context.Request.Path.Value : string.Empty;
            // الملفات الساكنة وطلبات المتصفح غير الموثقة ليست أحداث أمان تستحق سجلاً
            if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) return;

            var who = context.User?.Identity?.IsAuthenticated == true
                ? (context.User.Identity.Name ?? "مستخدم بلا اسم")
                : "غير مسجّل";
            var key = $"{status}|{path}|{who}";

            if (!AuditSuppressor.ShouldWrite(key, out var suppressed)) return;

            var outcome = status == Status403Forbidden ? "Denied" : "Unauthenticated";
            var reason = status == Status403Forbidden
                ? "الدور/الصلاحية لا تسمحان بهذه النقطة"
                : "التوكن مفقود أو غير صالح أو منتهي";
            var details = $"{reason} — {context.Request.Method} {path} — بهوية: {who}"
                + (suppressed > 0 ? $" — ومثلها مُسقطة خلال النافذة: {suppressed}" : "");

            await audit.LogSecurity($"Http{status}", outcome, details, "Endpoint", 0);
        }

        private const int Status401Unauthorized = 401;
        private const int Status403Forbidden = 403;
    }
}
