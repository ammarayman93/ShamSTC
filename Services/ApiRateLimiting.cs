using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;

namespace ISPSystem.Services
{
    /// <summary>
    /// قاعدةُ حدٍّ واحدةٌ: كم طلباً داخلَ كم ثانيةً، وبأيِّ نافذةٍ. الأرقامُ هنا هي العقدُ
    /// الذي تقرؤه الاختباراتُ والتشغيلُ معاً، فلا تُقلَّبُ في ملفِ إعداداتٍ آخر.
    /// </summary>
    public sealed class ApiRateLimitRule
    {
        public required string Name { get; init; }

        /// <summary>عددُ الطلباتِ المسموحِ بها داخلَ النافذةِ.</summary>
        public required int PermitLimit { get; init; }

        /// <summary>طولُ النافذةِ بالثواني، وهو السقفُ الأعلى المعلنُ في «Retry-After» عندَ البواباتِ.</summary>
        public required int WindowSeconds { get; init; }

        /// <summary>
        /// النافذةُ المنزلقةُ تُوزِّعُ السقفَ على أجزاءِ النافذةِ، فلا ينفَعُ الطالبَ أن
        /// يحشرَ محاولاته عندَ حدَّيها. تُستعملُ لبواباتِ الدخولِ وتغييرِ الكلمةِ وحدَها؛
        /// سلالُ المرورِ الثقيلةِ تبقى نافذةً ثابتةً كما كانَ الحدّاسُ السابقُ.
        /// </summary>
        public bool SlidingWindow { get; init; }

        /// <summary>
        /// هل يُعلَنُ طولُ النافذةِ في «Retry-After» حين لا يذكرُ الحدّاسُ كم بقيَ؟
        /// البواباتُ تعلنُ (شاشةُ الدخولِ تنتظرُ لتعيدَ المحاولةَ)، وسقوفُ المرورِ تسكتُ:
        /// رقمُ ستينَ ثانيةً كلَّ مرةٍ وعدٌ بيقينٍ لا يملكُهُ العدّادُ.
        /// </summary>
        public bool AnnounceFullWindow { get; init; }

        /// <summary>أربعةُ أجزاءٍ للنافذةِ المنزلقةِ: خمسُ محاولاتٍ/دقيقةٍ تصبحُ نحوَ خمسَ
        /// عشرةَ ثانيةً لكلِّ جزءٍ، فلا دورتانِ كاملتانِ في ثلاثينَ ثانيةً.</summary>
        public int SegmentsPerWindow => SlidingWindow ? 4 : 1;
    }

    /// <summary>ربطُ مسارٍ حسّاسٍ بسلتِه: أولُ مطابقٍ يفوزُ، فالقائمةُ مرتّبةٌ من الأخصِّ إلى الأعمِّ.</summary>
    public sealed class ApiRateLimitGate
    {
        public required string PathPrefix { get; init; }
        public required ApiRateLimitRule Rule { get; init; }

        public bool Matches(string path) => path.StartsWith(PathPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// حدودُ الطلباتِ لكلِ واجهةِ الـ API، ومفتاحُها هويّةُ الطالبِ لا عنوانُهُ وحدَهُ.
    ///
    /// لماذا انتقلنا من الحزمةِ الخارجيةِ إلى مكتبةِ الإطارِ؟ لأنَّ الحدّاسَ القديمَ كانَ
    /// لا يرى سوى عنوانِ IP: خلفَ CGNAT يجلسُ مشتركونَ كثيرونَ على عنوانٍ واحدٍ، فكانَ
    /// طوفانُ علبةٍ واحدةٍ يقصُّ اللوحةَ عن جارِها، ومن يبدّلْ عنوانَهُ يفلتُ من كلِّ عدٍّ.
    /// هنا السقفُ الثقيلُ (300/دقيقةٍ) على معرّفِ التوكنِ، ويبقى العنوانُ حاجزاً للبواباتِ
    /// التي لا توكنَ فيها بعدُ.
    ///
    /// ترتيبُ الوسيطِ في <c>Startup.Configure</c> شرطُ عملٍ لا تفصيلٌ: يجبُ أن يكونَ بعدَ
    /// <c>UseAuthentication()</c> لأنَّ <c>context.User</c> قبلَهُ فارغٌ دائماً، فكلُّ
    /// مستخدمٍ يُعَدُّ جاراً مجهولاً في سلةِ الـ IP المشتركةِ.
    ///
    /// المخزنُ داخلَ العمليةِ لا في وسيطٍ خارجيٍّ (قرارُ المالكِ 2026-12-22): نسختانِ من
    /// الحاويةِ = حدّانِ مستقلّانِ، وإعادةُ تشغيلٍ = عدٌّ من الصفرِ. هذا مقصودٌ: سلّةُ العدِّ
    /// حالةُ مرورٍ لا دليلٌ أمنيٌّ، والدليلُ الأمنيُّ (قفلُ ثمانيةِ محاولاتٍ، وسجلُّ التدقيقِ،
    /// والقفلُ التصاعديُّ بالاسمِ) كلُّهُ في القاعدةِ لا في الذاكرةِ.
    /// </summary>
    public static class ApiRateLimiting
    {
        // ── الأرقامُ المتفقُ عليها ─────────────────────────────────────────────
        // 300/دقيقةٍ لكلِ هويّةٍ: الحدُّ السابقُ كانَ 600/دقيقةٍ لكلِ عنوانٍ، و120 كانَ
        // يخنقُ إعادةَ الإسنادِ الجماعيةِ (صفحةٌ واحدةٌ تجلبُ عدةَ نقاطِ API).
        public const int PerUserPerMinute = 300;

        // 600/دقيقةٍ للعنوانِ بلا توكنٍ: نفسُ سقوفِ القاعدةِ العامةِ السابقةِ بلا تغييرٍ.
        public const int GeneralPerMinutePerIp = 600;

        // خمسُ محاولاتِ دخولٍ/دقيقةٍ للعنوانِ: الحاجزُ ضدَّ تجربةِ كلماتِ السرِّ قبلَ أن
        // توجدَ هويّةٌ يُعَدُّ عليها شيءٌ.
        public const int LoginPerMinutePerIp = 5;

        // تغييرُ كلمةِ المرورِ خمسُ مراتٍ/خمسَ دقائقَ: توكنٌ مسروقٌ + بلا حدٍّ = تخمينٌ على
        // مهلٍ، والنجاحُ يبدّلُ كلمةَ مرورِ RADIUS أي كلمةَ الإنترنتِ نفسِها.
        public const int PasswordChangePerFiveMinutesPerIp = 5;

        // رابطُ التفعيلِ مفتوحٌ بلا دخولٍ، وتوكنُهُ أربعونَ حرفاً عشوائياً فلا يُخمَنُ؛
        // السقفُ هنا لئلا يُستعملَ الرابطُ مضاعفاً، لا لمنعِ تخمينٍ.
        public const int ActivationPerFiveMinutesPerIp = 20;

        /// <summary>سلةُ كلِ هويّةٍ دخلتْ (موظفٌ أو عميلٌ، وكلٌّ في سلتِه).</summary>
        public static readonly ApiRateLimitRule UserRule = new()
        {
            Name = "user",
            PermitLimit = PerUserPerMinute,
            WindowSeconds = 60
        };

        /// <summary>سلةُ كلِ عنوانٍ بلا توكنٍ: بوابةُ العميلِ قبلَ الدخولِ، ونقاطُ الصحةِ، وبواباتُ ما قبلَ المصادقةِ.</summary>
        public static readonly ApiRateLimitRule IpRule = new()
        {
            Name = "ip",
            PermitLimit = GeneralPerMinutePerIp,
            WindowSeconds = 60
        };

        /// <summary>
        /// البواباتُ الحسّاسةُ من الأخصِّ إلى الأعمِّ: <c>/api/client-portal/activation/check</c>
        /// سلةٌ مستقلةٌ عن <c>/api/client-portal/activation</c> لأنَّ المسارَينِ نقطتانِ في
        /// الرحلةِ (فحصُ الرابطِ ثم إرسالُ كلمةِ المرورِ)، ولكلٍ سقفتُها كما قبلَ الانتقالِ.
        /// </summary>
        public static readonly IReadOnlyList<ApiRateLimitGate> Gates = new[]
        {
            new ApiRateLimitGate
            {
                PathPrefix = "/api/auth/login",
                Rule = Gate("gate:login", LoginPerMinutePerIp, 60)
            },
            new ApiRateLimitGate
            {
                PathPrefix = "/api/auth/client/login",
                Rule = Gate("gate:client-login", LoginPerMinutePerIp, 60)
            },
            new ApiRateLimitGate
            {
                PathPrefix = "/api/client-portal/change-password",
                Rule = Gate("gate:change-password", PasswordChangePerFiveMinutesPerIp, 300)
            },
            new ApiRateLimitGate
            {
                PathPrefix = "/api/client-portal/activation/check",
                Rule = Gate("gate:activation-check", ActivationPerFiveMinutesPerIp, 300)
            },
            new ApiRateLimitGate
            {
                PathPrefix = "/api/client-portal/activation",
                Rule = Gate("gate:activation", ActivationPerFiveMinutesPerIp, 300)
            }
        };

        /// <summary>مِفتاحُ القاعدةِ المختارةِ في <c>HttpContext.Items</c>: تقرأهُ رسالةُ الرفضِ
        /// لتعرفَ كم تُعلنُ باقياً، لأنَّ السلةَ نفسها لا تُعرّفُ نفسَها للوسيطِ.</summary>
        public const string RuleItemKey = "isp:api-rate-limit:rule";

        private const string UserPrefix = "u|";
        private const string IpPrefix = "i|";
        private const string GatePrefix = "g|";

        private static ApiRateLimitRule Gate(string name, int permits, int windowSeconds) => new()
        {
            Name = name,
            PermitLimit = permits,
            WindowSeconds = windowSeconds,
            SlidingWindow = true,
            AnnounceFullWindow = true
        };

        /// <summary>
        /// يركّبُ الحدَّ العامَّ: سلةٌ لكلِ partitionٍ، و429 رمزَ رفضٍ (لا 503 التي تقولُ
        /// للموزِّنِ إنَّ الخدمةَ ماتتْ)، ورسالةٌ عربيةٌ في غلافٍ يشبهُ <c>ApiResponse</c>
        /// لأنَّ الواجهةَ تحكمُ على الحالةِ لا على الجسمِ.
        /// </summary>
        public static void Configure(RateLimiterOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            options.GlobalLimiter = CreateLimiter();
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = OnRejectedAsync;
        }

        /// <summary>الحدّاسُ الحقيقيُّ، مُنفصلاً عن حاويةِ الكائناتِ ليُختبرَ وحدَهُ.</summary>
        public static PartitionedRateLimiter<HttpContext> CreateLimiter()
            => PartitionedRateLimiter.Create<HttpContext, string>(GetPartition);

        /// <summary>
        /// مِفتاحُ السلةِ وقواعدُها، وثلاثُ حالاتٍ لا رابعةَ فيها: بوابةٌ حسّاسةٌ ← عنوانُ
        /// الطالبِ؛ هويّةٌ في التوكنِ ← نوعُ الحسابِ ورقمُهُ؛ لا هذا ولا ذاك ← عنوانُهُ.
        /// </summary>
        public static RateLimitPartition<string> GetPartition(HttpContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            var path = context.Request.Path.HasValue ? context.Request.Path.Value! : string.Empty;
            var rule = RuleFor(path, context.User, out var gateIndex);

            // القاعدةُ تُحفَظُ لكلِ طلبٍ لا مرةً لكلِ سلةٍ: رسالةُ الرفضِ تُبنى على الطلبِ
            // المقصوصِ، ومصنعُ السلةِ أدناه لا يُستدعى إلا عندَ ظهورِ سلةٍ جديدةٍ.
            context.Items[RuleItemKey] = rule;

            var key = rule == UserRule
                ? UserPrefix + IdentityKey(context.User)
                : rule == IpRule
                    ? IpPrefix + ClientAddress(context)
                    : $"{GatePrefix}{gateIndex}|{ClientAddress(context)}";

            return BuildPartition(key, rule);
        }

        /// <summary>أولُ بوابةٍ تطابقُ المسارَ؛ وإلا سلةُ الهويةِ لمن دخلَ، وسلةُ العنوانِ لمن لم يدخلْ.</summary>
        public static ApiRateLimitRule RuleFor(string path, ClaimsPrincipal? user, out int gateIndex)
        {
            for (var i = 0; i < Gates.Count; i++)
            {
                if (!Gates[i].Matches(path)) continue;
                gateIndex = i;
                return Gates[i].Rule;
            }

            gateIndex = -1;
            return IdentityKey(user) is not null ? UserRule : IpRule;
        }

        /// <summary>
        /// معرّفُ الطالبِ كما في التوكنِ: «نوعُ الحسابِ|رقمُهُ». النوعُ جزءٌ من المفتاحِ لأنَّ
        /// الموظفَ رقمَ 7 والعميلَ رقمَ 7 كيانانِ في جدولينِ؛ بلاهُما يتقاسمانِ سلةً واحدةً،
        /// فيُجيعَ عميلٌ موظفاً في اللوحةِ بثلاثِ مئةِ طلبٍ.
        /// </summary>
        public static string? IdentityKey(ClaimsPrincipal? user)
        {
            var id = user?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(id)) id = user?.FindFirstValue("nameid");
            if (string.IsNullOrWhiteSpace(id)) return null;

            var kind = user!.FindFirstValue("Type");
            return string.IsNullOrWhiteSpace(kind)
                ? "any|" + id
                : kind.Trim().ToLowerInvariant() + "|" + id.Trim();
        }

        /// <summary>
        /// عنوانُ الطالبِ بعدَ <c>UseForwardedHeaders()</c>، أي ما يراهُ سجلُّ التدقيقِ نفسُهُ:
        /// IP الحقيقيُّ لمن وصلَ فعلاً، وترويسةُ X-Forwarded-For لمن جاءَ من شبكةٍ موثوقةٍ.
        /// ثقةُ الترويسةِ هي ثغرةُ #250 المقيسةُ، وهي أقدمُ من هذا الحدّاسِ وأضيقُ أثراً:
        /// التزييفُ يمنحُ سلةً مجهولةً جديدةً، ولا يفتحُ باباً ولا يمسحُ دليلاً.
        /// </summary>
        public static string ClientAddress(HttpContext context)
        {
            var ip = context.Connection.RemoteIpAddress;
            return ip is null ? "غيرُ معروفٍ" : ip.ToString();
        }

        private static RateLimitPartition<string> BuildPartition(string key, ApiRateLimitRule rule)
        {
            if (rule.SlidingWindow)
            {
                return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = rule.PermitLimit,
                    Window = TimeSpan.FromSeconds(rule.WindowSeconds),
                    SegmentsPerWindow = rule.SegmentsPerWindow,
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            }

            return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = rule.PermitLimit,
                Window = TimeSpan.FromSeconds(rule.WindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
        }

        /// <summary>
        /// جسمُ 429 وترويسةُ «Retry-After». الواجهةُ تُحوّلُ الحالةَ إلى جملةٍ عربيةٍ في
        /// <c>api.ts</c> وتقرأُ الترويسةَ لتقولَ كم تنتظرُ، فالترويسةُ جزءٌ من العقدِ لا زينةٌ.
        /// </summary>
        public static ValueTask OnRejectedAsync(OnRejectedContext context, CancellationToken cancellationToken)
            => WriteRejectionAsync(context.HttpContext, context.Lease, cancellationToken);

        /// <summary>نفسُ الردِّ بمِدخلينِ واضحينِ، ليُختبرَ القطعُ بلا وسيطَ ولا حاويةِ كائناتٍ.</summary>
        public static async ValueTask WriteRejectionAsync(HttpContext http, RateLimitLease lease, CancellationToken cancellationToken)
        {
            var response = http.Response;
            response.StatusCode = StatusCodes.Status429TooManyRequests;

            var rule = http.Items.TryGetValue(RuleItemKey, out var item)
                ? item as ApiRateLimitRule
                : null;

            var wait = RemainingSeconds(lease, rule);
            if (wait is int seconds)
            {
                response.Headers["Retry-After"] = seconds.ToString(CultureInfo.InvariantCulture);
            }

            var message = wait is null
                ? "كثّرتَ الطلبات إلى الخادم — انتظر لحظةً ثم أعد المحاولة"
                : $"كثّرتَ الطلبات إلى الخادم — انتظر {wait} ثانيةً ثم أعد المحاولة";

            var json = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["success"] = false,
                ["message"] = message
            });

            response.ContentType = "application/json; charset=utf-8";
            await response.WriteAsync(json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// كم ثانيةً حتى يتنفّسَ الطالبُ؟ إن ذكرَ الحدّاسُ بقيّةَ الوقتِ وُظِّفَ الرقمُ (قد
        /// يأتي مدةً وقد يأتي ثوانٍ معدودةً، فلا يُفترَضُ شكلٌ واحدٌ)، وإلا تُعلَنُ النافذةُ
        /// كلُّها عندَ البواباتِ وحدَها: حدٌّ أعلى صادقٌ، بينما سلةُ المرورِ لا تملكُ وعداً
        /// برقمٍ لا تعرفُهُ.
        /// </summary>
        private static int? RemainingSeconds(RateLimitLease lease, ApiRateLimitRule? rule)
        {
            var hint = RetryAfterHint(lease);
            if (hint is int seconds) return seconds;
            return rule is { AnnounceFullWindow: true } ? rule.WindowSeconds : null;
        }

        /// <summary>«RetryAfter» من البياناتِ الوصفيةِ للرفضِ، لا من مفتاحٍ موصوفٍ بإصدارٍ
        /// دونَ غيرِهِ: ما يُقرَأُ هنا هو الاسمُ الثابتُ في العقدِ، والقيمةُ مدةً أو ثوانٍ.</summary>
        private static int? RetryAfterHint(RateLimitLease? lease)
        {
            if (lease?.GetAllMetadata() is not { } metadata) return null;

            foreach (var pair in metadata)
            {
                if (!string.Equals(pair.Key, "RetryAfter", StringComparison.Ordinal)) continue;
                return pair.Value switch
                {
                    TimeSpan span when span > TimeSpan.Zero => (int)Math.Ceiling(span.TotalSeconds),
                    int seconds when seconds > 0 => seconds,
                    _ => null
                };
            }

            return null;
        }
    }
}
