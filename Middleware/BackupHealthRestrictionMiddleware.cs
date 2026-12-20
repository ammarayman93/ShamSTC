using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace ISPSystem.Middleware
{
    /// <summary>
    /// يقيّد /health/backup بالـ loopback + IP مصرّح بها.
    /// السبب: النسخة الاحتياطية حسّاسة — لا نكشف حالتها للإنترنت.
    /// </summary>
    public class BackupHealthRestrictionMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly string[] _allowedIps;

        public BackupHealthRestrictionMiddleware(RequestDelegate next, IConfiguration config)
        {
            _next = next;
            var allowed = config["Backup:HealthAllowedIps"] ?? "";
            _allowedIps = allowed.Split(',', System.StringSplitOptions.RemoveEmptyEntries)
                                 .Select(s => s.Trim())
                                 .ToArray();
        }

        public async Task InvokeAsync(HttpContext context)
        {
            if (context.Request.Path.StartsWithSegments("/health/backup"))
            {
                var remoteIp = context.Connection.RemoteIpAddress;
                var isLoopback = IPAddress.IsLoopback(remoteIp);
                var isAllowed = _allowedIps.Contains(remoteIp?.ToString());

                if (!isLoopback && !isAllowed)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
            }

            await _next(context);
        }
    }
}
