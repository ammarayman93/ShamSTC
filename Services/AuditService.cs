using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// سجل التدقيق العميق. قواعد صارمة هنا:
    ///
    /// 1) لا يفشل الطلب أبداً بسبب السجل: أي استثناء يُبتلع ويُسجَّل في اللوجات فقط،
    ///    ويُفصل الصف المشوّه عن الـ DbContext حتى لا يعيد المتغيّر نفسه لاحقاً.
    /// 2) لا أسرار في السجل: كلمات المرور والـ tokens وقيم `password=` تُصحو قبل الكتابة.
    /// 3) كل حقل يُبتر عند حد العمود، لأن MySQL في الوضع الصارم يرفض القيمة الطويلة
    ///    فيسقط السجل كله.
    /// </summary>
    public class AuditService
    {
        private const int MaxAction = 60;
        private const int MaxEntity = 60;
        private const int MaxUsername = 100;
        private const int MaxRole = 40;
        private const int MaxEndpoint = 200;
        private const int MaxDetails = 8000;

        // الاسمُ كلُّه لا حدُّ آخرِه: «nasSecret» و«RADIUS_SECRET» و«oldPassword» أسماءٌ
        // مركَّبةٌ لا يقعُ فيها حدٌّ ('\b') بينَ جزئِها واسمِها، فكانَ الصاحيُ يمسحُ
        // «password: س» ويمرُّ على «nasSecret: س» — والسرُّ في الموضعينِ سرٌّ واحدٌ.
        // الحدُّ الأماميُّ بقيَ لأنَّ ما قبلَ الاسمِ في الشيفرةِ حدٌّ فعلاً (مسافةٌ أو
        // اقتباسٌ أو شرطةٌ مائلةٌ في سطرِ أمرٍ).
        private static readonly Regex CredentialLabel = new Regex(
            @"(?i)\b[A-Za-z0-9_.\-]*(?:password|passwd|secret|token|api_?key|community|challenge)\b""?\s*[=:]\s*");

        private const string Mask = "•••••";

        private readonly AppDbContext _context;
        private readonly IHttpContextAccessor _http;
        private readonly ILogger<AuditService> _logger;

        public AuditService(AppDbContext context, IHttpContextAccessor http, ILogger<AuditService> logger)
        {
            _context = context;
            _http = http;
            _logger = logger;
        }

        /// <summary>سجل عملية إدارية ناجحة على كيان.</summary>
        public Task Log(string action, string entity, int entityId, string details = null, string outcome = "Success")
        {
            return Write(new AuditLog
            {
                Action = action,
                Entity = entity,
                EntityId = entityId,
                Outcome = outcome,
                Details = details
            });
        }

        /// <summary>سجل التغييرات الفعلية: { "phone": "من … إلى …" } — بلا أسرار.</summary>
        public Task LogChanges(string action, string entity, int entityId, IDictionary<string, string> changes)
        {
            var summary = changes == null || changes.Count == 0
                ? null
                : string.Join(" | ", changes.Select(c => $"{c.Key}: {c.Value}"));
            return Log(action, entity, entityId, summary);
        }

        /// <summary>
        /// سطرُ محاولةٍ مرفوضةٍ أو معطوبةٍ في مسارٍ كتَبَ شيئاً ثم رجعَ عنهُ.
        ///
        /// التفريغُ أوّلاً هو المقصودُ هنا لا التنسيق: الرفضُ قد يقعَ بعدَ SaveChanges
        /// داخلَ معاملةٍ يُلغيها صاحبُها، فالصفُّ يبقى مضافاً في المتتبِّعِ وإنْ زالَ من
        /// القاعدةِ، وأيُّ حفظٍ بعدَها — كحفظِ هذا السطرِ — يُعيدُ إدراجَهُ. سندُ تصفيةٍ
        /// بلا مالٍ خلفَهُ، ودفعةٌ لا في الصندوقِ ولا في الدفترِ، خيرُ شاهدٍ على ذلك.
        /// </summary>
        public Task LogRejection(string action, string entity, int entityId, string details, string outcome = "Denied")
        {
            _context.ChangeTracker.Clear();
            return Log(action, entity, entityId, details, outcome);
        }

        /// <summary>
        /// حدث أمني: تسجيل دخول فاشل، حساب موقوف، وصول مرفوض. تُكتب حتى بلا مستخدم معروف
        /// لأن أهم أحداث الأمان هي التي يرفض فيها النظام هوية المتصل أصلاً.
        ///
        /// <paramref name="asUsername"/> ينسب الحدث إلى الحساب المُستهدَف لا إلى المتصل:
        /// بلا هذه اليد تُكتب المحاولة الفاشلة باسم الـ IP (وهو عنوان المتصل في عمود
        /// المستخدم أصلاً)، فتصير قائمة «أكثر الحسابات استهدافاً» في لوحة الأمان قائمة
        /// بعناوين، ولا يصل بحثٌ باسم مستخدم إلى المحاولات التي جُرِّب عليه.
        /// </summary>
        public Task LogSecurity(string action, string outcome, string details,
            string entity = "Auth", int entityId = 0, string asUsername = null)
        {
            return Write(new AuditLog
            {
                Action = action,
                Entity = entity,
                EntityId = entityId,
                Outcome = outcome,
                Details = details,
                Username = asUsername
            });
        }

        /// <summary>
        /// يخفي أي سرّ داخل نص حر قبل دخوله السجل. الصحوُ يبدأ من تسميةِ سرٍّ ويمتدُّ إلى
        /// آخرِ قيمتِها، لا إلى كلمةٍ واحدةٍ بعدها: «password: من «…» إلى «…»» قيمتانِ في
        /// سطرٍ واحدٍ، ومسحُ إحداهما والإبقاءُ على الأخرى شاهدٌ يوحي بأنَّ السطرَ محجوبٌ
        /// وهوَ أخطرُ من الصراحةِ. والامتدادُ يقفُ عندَ الفواصلِ وعندَ مفتاحٍ جديدٍ،
        /// فلا يبتلعَ سطرُ الأمرِ أو كائنُ JSON بقيةَ حقولِه التي لا سرَّ فيها.
        /// </summary>
        public static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sb = new StringBuilder();
            var at = 0;
            foreach (Match label in CredentialLabel.Matches(text))
            {
                if (label.Index < at) continue;
                sb.Append(text, at, label.Index - at).Append(label.Value);
                var from = label.Index + label.Length;
                var end = ValueEnd(text, from);
                if (end > from) sb.Append(text[from] == '"' ? "\"" + Mask + "\"" : Mask);
                at = end;
            }
            sb.Append(text, at, text.Length - at);
            return sb.ToString();
        }

        /// <summary>موضعُ آخرِ رمزٍ من القيمةِ التي تبدأ من «from».</summary>
        private static int ValueEnd(string text, int from)
        {
            if (from < text.Length && text[from] == '"')
            {
                var close = text.IndexOf('"', from + 1);
                return close < 0 ? text.Length : close + 1;
            }

            var end = from;
            var i = from;
            while (i < text.Length)
            {
                var c = text[i];
                if (c == ',' || c == ';' || c == '&' || c == '|' || c == '"'
                    || c == '\r' || c == '\n' || c == '،') break;
                if (char.IsWhiteSpace(c))
                {
                    var next = i;
                    while (next < text.Length && char.IsWhiteSpace(text[next])) next++;
                    // «اسم=قيمة» بعدَ مسافةٍ معناها أنَّ القيمةِ انتهتْ هنا، فالذي
                    // بعدها حقلٌ آخرُ لا جزءٌ من السرِّ (سطورُ أوامرِ الراوتر كلُّها هكذا).
                    if (next < text.Length && !IsQuoted(text, next) && FollowsAssignment(text, next)) break;
                    i = next;
                    continue;
                }
                end = i + 1;
                i++;
            }
            return end;
        }

        private static bool IsQuoted(string text, int at) => text[at] == '"';

        private static bool FollowsAssignment(string text, int at)
        {
            var i = at;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'
                || text[i] == '-' || text[i] == '.')) i++;
            if (i == at) return false;
            while (i < text.Length && text[i] == '"') i++;
            while (i < text.Length && text[i] == ' ') i++;
            return i < text.Length && (text[i] == '=' || text[i] == ':');
        }

        private async Task Write(AuditLog log)
        {
            var request = _http.HttpContext?.Request;
            var user = _http.HttpContext?.User;

            // اسمٌ سابق التعيين = نسبةٌ صريحة من المستدعي (أحداث الدخول الفاشلة مثلاً)،
            // وإلا فاسمُ حامل التوكن إن كان مسجَّلاً، وعنوانُ المتصل أخيراً.
            log.Username = Cut(log.Username ?? ResolveUsername(user)
                ?? _http.HttpContext?.Connection?.RemoteIpAddress?.ToString(), MaxUsername);
            log.IPAddress = Cut(IpOf(_http.HttpContext), 45);
            log.Endpoint = Cut(request?.Path.HasValue == true ? request.Path.Value : null, MaxEndpoint);
            log.Method = Cut(request?.Method, 8);
            log.Role = Cut(ResolveRole(user), MaxRole);
            log.UserId = ResolveUserId(user);
            log.Action = Cut(log.Action, MaxAction);
            log.Entity = Cut(log.Entity, MaxEntity);
            log.Outcome = Cut(string.IsNullOrEmpty(log.Outcome) ? "Info" : log.Outcome, 16);
            log.Details = Cut(Redact(log.Details), MaxDetails);
            log.Date = DateTime.Now;

            try
            {
                _context.AuditLogs.Add(log);
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "فشل كتابة سجل تدقيق: {Action} على {Entity}#{EntityId}",
                    log.Action, log.Entity, log.EntityId);
            }
            finally
            {
                //نفصل الصف في الحالتين. بدونه تبقى صفوف التدقيق المحفوظة داخل متتّب
                //التغييرات، فتصطدم قيمة المفتاح المؤقتة لكتابة لاحقة (Id: 1) بصف محفوظ
                //مسبقاً وتتوقف كل كتابات التدقيق في بقية الطلب — وقد تُفشل معها
                //SaveChanges العمل نفسه.
                try { _context.Entry(log).State = EntityState.Detached; } catch { /* لم يرتبط أصلاً */ }
            }
        }

        private static string ResolveUsername(ClaimsPrincipal user)
        {
            if (user == null) return null;
            return user.Identity?.Name
                ?? user.FindFirstValue(ClaimTypes.Name)
                ?? user.FindFirstValue("name");
        }

        private static string ResolveRole(ClaimsPrincipal user)
        {
            if (user == null) return null;
            return user.FindFirstValue(ClaimTypes.Role) ?? user.FindFirstValue("role");
        }

        private static int? ResolveUserId(ClaimsPrincipal user)
        {
            if (user == null) return null;
            var raw = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("nameid");
            return int.TryParse(raw, out var id) ? id : (int?)null;
        }

        /// <summary>
        /// عنوان المتصل الحقيقي خلف العكس: RemoteIpAddress تكون شبكة الحاوية داخل Docker،
        /// لذلك يُقدَّم X-Forwarded-For/X-Real-IP إن أضفهما الوكيل. لا يوثق بهما أمنياً
        /// إلا مع إعداد KnownProxies، لكنهما أدقّ من عنوان داخل جسر Docker.
        /// </summary>
        private static string IpOf(HttpContext context)
        {
            if (context == null) return null;
            var forwarded = context.Request.Headers["X-Real-IP"].FirstOrDefault()
                ?? context.Request.Headers["X-Forwarded-For"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(forwarded))
            {
                var first = forwarded.Split(',')[0].Trim();
                if (first.Length <= 45) return first;
            }
            return context.Connection.RemoteIpAddress?.ToString();
        }

        private static string Cut(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return value.Length <= max ? value : value.Substring(0, max - 1) + "…";
        }
    }
}
