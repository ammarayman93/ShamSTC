using System;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ISPSystem.Middleware
{
    public class ExceptionMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ExceptionMiddleware> _logger;

        public ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                await _next(context);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "خطأ غير معالج أثناء {Method} {Path}",
                    context.Request.Method, context.Request.Path);

                // بعد إرسال الاستجابة لم يعد ممكنًا تغيير الرمز أو الكتابة على الجسم؛
                // محاولة ذلك كانت ترمي استثناءً ثانويًا يمحو السبب الحقيقي ويقطع الاتصال.
                if (context.Response.HasStarted)
                    throw;

                var env = context.RequestServices.GetRequiredService<IWebHostEnvironment>();

                // رفض النطاق قرارٌ صلاحي لا عطل: 403 برسالة عربية تصل للواجهة.
                // تركه يسقط في 500 يجعل «هذا الفرع ليس لك» يبدو خللاً في السيرفر،
                // والموظّف يعيد المحاولة بدل أن يطلب تفويضاً.
                if (ex is ISPSystem.Services.BranchScopeException scopeEx)
                {
                    context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(JsonSerializer.Serialize(new
                    {
                        success = false,
                        message = scopeEx.Message
                    }));
                    return;
                }

                var response = new
                {
                    message = "حدث خطأ داخلي في النظام",
                    details = env.IsDevelopment() ? ex.Message : null
                };

                context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;
                context.Response.ContentType = "application/json";

                await context.Response.WriteAsync(
                    JsonSerializer.Serialize(response)
                );
            }
        }
    }
}