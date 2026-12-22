using System;
using System.IO;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// حدودُ الطلباتِ بعدَ الانتقالِ إلى مكتبةِ الإطارِ: السلةُ تُبنى من هويّةِ الطالبِ لا من
    /// عنوانِهِ وحدَهُ، لأنَّ الحدّاسَ القديمَ كانَ لا يرى سوى IP — وخلفَ CGNAT يجلسُ مشتركونَ
    /// كثيرونَ على عنوانٍ واحدٍ، فكانَ طوفانُ علبةٍ يقصُّ اللوحةَ عن جارِها. الاختباراتُ تُشغّلُ
    /// الحدّاسَ الحقيقيَّ (<c>PartitionedRateLimiter</c>) على سياقاتِ طلبٍ اصطناعيةٍ، فلا شيءَ
    /// مقلَّدٌ هنا: تُبَدَّلِ الأرقامُ أو يختلَّ مِفتاحُ السلةِ يسقطَ بندٌ.
    /// </summary>
    public class ApiRateLimitingTests
    {
        private const string IpA = "203.0.113.11";
        private const string IpB = "198.51.100.24";

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
                directory = directory.Parent;
            Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبار.");
            return directory!.FullName;
        }

        private static string RepoFile(params string[] parts)
        {
            var path = Path.Combine(RepositoryRoot(), Path.Combine(parts));
            Assert.True(File.Exists(path), $"لم يُقرَأْ {path} — العقدُ بلا مرجعٍ.");
            return File.ReadAllText(path);
        }

        private static HttpContext Request(string path, string ip = IpA, ClaimsPrincipal? user = null)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = path;
            context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            context.User = user ?? new ClaimsPrincipal(new ClaimsIdentity());
            return context;
        }

        private static ClaimsPrincipal Token(string type, string id) => new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, id),
            new Claim("Type", type)
        }, "Bearer"));

        private static async Task<bool> AcquireAsync(PartitionedRateLimiter<HttpContext> limiter, HttpContext context)
        {
            using var lease = await limiter.AcquireAsync(context).ConfigureAwait(false);
            return lease.IsAcquired;
        }

        /// <summary>كم نَفَذَ من n طلبٍ متوالٍ على سلةِ هذا الطلبِ.</summary>
        private static async Task<int> TakeAsync(PartitionedRateLimiter<HttpContext> limiter, HttpContext context, int n)
        {
            var granted = 0;
            for (var i = 0; i < n; i++)
                if (await AcquireAsync(limiter, context).ConfigureAwait(false)) granted++;
            return granted;
        }

        /// <summary>ما يقرأُهُ المتصفّحُ بعدَ فكِّ الهربِ، لا ما كُتِبَ في السلكِ.</summary>
        private static string MessageOf(string json)
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("message", out var message) ? message.GetString() ?? string.Empty : string.Empty;
        }

        // ── الفصلُ بينَ الفاعلينِ: سببُ الانتقالِ كلِّهِ ──────────────────────

        [Fact]
        public async Task TwoUsersNeverShareABucket()
        {
            await using var limiter = ApiRateLimiting.CreateLimiter();

            // الموظفُ (11) يملأُ سلتَهُ حتى آخرِ إذنٍ، والجارُ (12) في نفسِ العنوانِ يدخلُ
            // سلتَهُ الفارغةَ: هذا هو البرهانُ الذي طلبَهُ التكليفُ، وبمفتاحِ العنوانِ وحدَهُ
            // كانَ الاثنانِ يسقطانِ معاً عندَ الطلبِ رقمَ 300.
            Assert.Equal(300, await TakeAsync(limiter, Request("/api/clients", IpA, Token("employee", "11")), 300));
            Assert.False(await AcquireAsync(limiter, Request("/api/clients", IpA, Token("employee", "11"))));
            Assert.True(await AcquireAsync(limiter, Request("/api/clients", IpA, Token("employee", "12"))));
        }

        [Fact]
        public async Task EmployeeSevenAndClientSevenAreNotTheSameActor()
        {
            await using var limiter = ApiRateLimiting.CreateLimiter();

            // الرقمُ من جدولٍ والنوعُ من التوكنِ: بلا النوعِ يتقاسمُ موظفٌ وعميلٌ سلةً واحدةً،
            // فيُجيعَ عميلٌ اللوحةَ بثلاثِ مئةِ طلبٍ لا يملكُ منها شيئاً.
            Assert.Equal(300, await TakeAsync(limiter, Request("/api/clients", IpA, Token("employee", "7")), 300));
            Assert.True(await AcquireAsync(limiter, Request("/api/client-portal/me", IpA, Token("client", "7"))));
        }

        [Fact]
        public async Task TheUserBucketDoesNotDrainTheAnonymousOne()
        {
            await using var limiter = ApiRateLimiting.CreateLimiter();

            Assert.Equal(300, await TakeAsync(limiter, Request("/api/clients", IpA, Token("employee", "21")), 300));

            // الطلبُ بلا توكنٍ على نفسِ العنوانِ يذهبُ إلى سلةِ العنوانِ (600/دقيقةٍ)، لا إلى
            // ما تركَهُ الموظفُ خلفَهُ: لوِ اتحدتِ السلتانِ لصارَ كلُّ مستخدمٍ نشيطٍ يمنعُ
            // شاشةَ الدخولِ عن نفسِ العنوانِ.
            Assert.Equal(600, await TakeAsync(limiter, Request("/api/clients", IpA), 600));
        }

        // ── البواباتُ قبلَ المصادقةِ: تبقى بالعنوانِ ─────────────────────────

        [Fact]
        public async Task LoginGateIsFivePerMinutePerIp()
        {
            await using var limiter = ApiRateLimiting.CreateLimiter();

            Assert.Equal(5, await TakeAsync(limiter, Request("/api/auth/login", IpA), 5));
            Assert.False(await AcquireAsync(limiter, Request("/api/auth/login", IpA)));

            // الجارُ على عنوانٍ آخرَ لا يَرِثُ قفلَ جارِهِ: البابُ هنا مفتوحٌ قبلَ أن يُعرَفَ
            // اسمٌ، فلا شيءَ يصلحُ مِفتاحاً سواهُ.
            Assert.True(await AcquireAsync(limiter, Request("/api/auth/login", IpB)));
        }

        [Fact]
        public async Task ClientLoginGateIsItsOwnBucket()
        {
            await using var limiter = ApiRateLimiting.CreateLimiter();

            // بوابةُ العميلِ بوابةُ تخمينٍ ثانيةٌ؛ لوِ اتحدتِ السلةُ لكانتِ الخمسُ الأولى من
            // موظفٍ تُغلقُ بابَ المشتركِ، فيضيعُ نصفُ رصيدِ كلٍّ في الآخرِ.
            Assert.Equal(5, await TakeAsync(limiter, Request("/api/auth/login", IpA), 5));
            Assert.True(await AcquireAsync(limiter, Request("/api/auth/client/login", IpA)));
        }

        [Fact]
        public async Task ChangePasswordGateIsFivePerFiveMinutesAndNotTheGeneralBucket()
        {
            await using var limiter = ApiRateLimiting.CreateLimiter();

            Assert.Equal(5, await TakeAsync(limiter, Request("/api/client-portal/change-password", IpA), 5));
            Assert.False(await AcquireAsync(limiter, Request("/api/client-portal/change-password", IpA)));

            // بقيةُ المسارِ لا يُعَدُّ في سلةِ تغييرِ الكلمةِ، وإلا صارَ نافذُ التخمينِ
            // الخمسَ دقائقَ سارياً على كلِّ قراءةٍ في بوابةِ العميلِ.
            Assert.True(await AcquireAsync(limiter, Request("/api/client-portal/invoices", IpA)));
        }

        [Fact]
        public async Task ActivationCheckIsCountedApartFromActivation()
        {
            await using var limiter = ApiRateLimiting.CreateLimiter();

            // الأخصُّ أولاً: لوِ ابتلعَ سابقُ «activation» مسارَ check لكانَ فحصُ الرابطِ
            // يسرقُ رصيدَ الإرسالِ، والعكسُ صحيحٌ.
            Assert.Equal(20, await TakeAsync(limiter, Request("/api/client-portal/activation/check", IpA), 20));
            Assert.False(await AcquireAsync(limiter, Request("/api/client-portal/activation/check", IpA)));
            Assert.True(await AcquireAsync(limiter, Request("/api/client-portal/activation", IpA)));
        }

        // ── القرارُ نفسُهُ يُقرَأُ بلا وسيطٍ ─────────────────────────────────

        [Fact]
        public void RulesAreNumberedAsAgreed()
        {
            Assert.Equal(300, ApiRateLimiting.UserRule.PermitLimit);
            Assert.Equal(60, ApiRateLimiting.UserRule.WindowSeconds);
            Assert.Equal(600, ApiRateLimiting.IpRule.PermitLimit);
            Assert.Equal(60, ApiRateLimiting.IpRule.WindowSeconds);

            Assert.Equal(5, ApiRateLimiting.Gates[0].Rule.PermitLimit);
            Assert.Equal(5, ApiRateLimiting.Gates[1].Rule.PermitLimit);
            Assert.Equal(5, ApiRateLimiting.Gates[2].Rule.PermitLimit);
            Assert.Equal(300, ApiRateLimiting.Gates[2].Rule.WindowSeconds);
            Assert.Equal(20, ApiRateLimiting.Gates[3].Rule.PermitLimit);
            Assert.Equal(20, ApiRateLimiting.Gates[4].Rule.PermitLimit);

            // البواباتُ منزلقةُ النافذةِ: خمسُ محاولاتٍ عندَ الثانيةِ 59 ثم خمسٌ عندَ 61
            // كانتْ عشرةً في نافذةٍ واحدةٍ لوِ النافذةُ ثابتةٌ.
            foreach (var gate in ApiRateLimiting.Gates)
                Assert.True(gate.Rule.SlidingWindow, $"بوابةُ {gate.PathPrefix} ليستْ منزلقةً.");

            Assert.Equal("employee|7", ApiRateLimiting.IdentityKey(Token("employee", "7")));
            Assert.Equal("client|7", ApiRateLimiting.IdentityKey(Token("client", "7")));
            Assert.Null(ApiRateLimiting.IdentityKey(new ClaimsPrincipal(new ClaimsIdentity())));
        }

        [Fact]
        public void RuleForPicksTheGateThenTheIdentity()
        {
            Assert.Same(ApiRateLimiting.Gates[0].Rule,
                ApiRateLimiting.RuleFor("/api/auth/login", Token("employee", "1"), out _));
            Assert.Same(ApiRateLimiting.UserRule,
                ApiRateLimiting.RuleFor("/api/clients", Token("employee", "1"), out var userGate));
            Assert.Equal(-1, userGate);
            Assert.Same(ApiRateLimiting.IpRule,
                ApiRateLimiting.RuleFor("/api/clients", null, out _));
        }

        // ── شكلُ الردِّ: ما تراهُ الواجهةُ ──────────────────────────────────

        [Fact]
        public async Task RejectionSaysFortyTwoAndHowLongToWait()
        {
            await using var limiter = ApiRateLimiting.CreateLimiter();
            var context = Request("/api/auth/login", IpA);
            var body = new MemoryStream();
            context.Response.Body = body;

            Assert.Equal(5, await TakeAsync(limiter, Request("/api/auth/login", IpA), 5));

            using var denied = await limiter.AcquireAsync(context);
            Assert.False(denied.IsAcquired);

            await ApiRateLimiting.WriteRejectionAsync(context, denied, CancellationToken.None);

            Assert.Equal(429, context.Response.StatusCode);
            var retryAfter = context.Response.Headers["Retry-After"].ToString();
            Assert.True(int.TryParse(retryAfter, out var seconds) && seconds is > 0 and <= 60,
                $"«Retry-After» = «{retryAfter}»: الواجهةُ تقرأُ هذا الرقمَ لتقولَ للموظفِ كم " +
                "ينتظرُ، فغيابُهُ أو تجاوزُهُ النافذةَ يجعلُ الرسالةَ عامةً أو كاذبةً.");

            var json = Encoding.UTF8.GetString(body.ToArray());
            Assert.Contains("\"success\":false", json, StringComparison.Ordinal);
            // المُسلسِلُ يهرُبُ من غيرِ ASCII كما في بقيةِ الـ API (خيارُ MVC الافتراضيُّ)،
            // والمتصفّحُ يفكُّ الهربَ قبلَ أن يقرأَهُ axios — فالعقدُ هو النصُّ بعدَ القراءةِ.
            Assert.Contains("كثّرتَ الطلبات", MessageOf(json), StringComparison.Ordinal);
            Assert.Contains("application/json", context.Response.ContentType ?? string.Empty, StringComparison.Ordinal);
        }

        [Fact]
        public async Task RejectionOnTheThroughputBucketMakesNoPromiseAboutTime()
        {
            await using var limiter = ApiRateLimiting.CreateLimiter();

            Assert.Equal(300, await TakeAsync(limiter, Request("/api/clients", IpA, Token("employee", "31")), 300));

            var context = Request("/api/clients", IpA, Token("employee", "31"));
            var body = new MemoryStream();
            context.Response.Body = body;
            using var denied = await limiter.AcquireAsync(context);
            Assert.False(denied.IsAcquired);

            await ApiRateLimiting.WriteRejectionAsync(context, denied, CancellationToken.None);

            Assert.Equal(429, context.Response.StatusCode);
            Assert.True(string.IsNullOrEmpty(context.Response.Headers["Retry-After"].ToString()),
                "سلّةُ المرورِ أعلنتْ رقماً: النافذةُ كاملةٌ كرقمٍ هي كذبةٌ مُفصَّلةٌ، فقد " +
                "تُطلقُ النافذةُ الثابتةُ الطالبَ بعدَ ثانيةٍ واحدةٍ.");
            Assert.Contains("انتظر لحظةً", MessageOf(Encoding.UTF8.GetString(body.ToArray())), StringComparison.Ordinal);
        }

        [Fact]
        public void ConfiguredThroughTheFrameworkOptions()
        {
            var options = new RateLimiterOptions();
            ApiRateLimiting.Configure(options);

            Assert.Equal(429, options.RejectionStatusCode);
            Assert.NotNull(options.GlobalLimiter);
            Assert.NotNull(options.OnRejected);
        }

        // ── حارسُ الترتيبِ والنظافةِ ─────────────────────────────────────────

        [Fact]
        public void StartupWiresTheInBoxLimiterAfterAuthentication()
        {
            var startup = RepoFile("Startup.cs");
            var project = RepoFile("ISPSystem.csproj");

            foreach (var ghost in new[]
                     {
                         "AspNetCoreRateLimit", "UseIpRateLimiting", "AddInMemoryRateLimiting",
                         "IpRateLimitOptions", "IRateLimitConfiguration"
                     })
            {
                Assert.DoesNotContain(ghost, startup, StringComparison.Ordinal);
                Assert.DoesNotContain(ghost, project, StringComparison.Ordinal);
            }

            Assert.Contains("services.AddRateLimiter(ApiRateLimiting.Configure)", startup, StringComparison.Ordinal);
            Assert.Contains(".WithExposedHeaders(\"Retry-After\")", startup, StringComparison.Ordinal);

            var audit = startup.IndexOf("app.UseMiddleware<ThrottleAuditMiddleware>()", StringComparison.Ordinal);
            var authentication = startup.IndexOf("app.UseAuthentication()", StringComparison.Ordinal);
            var limiter = startup.IndexOf("app.UseRateLimiter()", StringComparison.Ordinal);
            var authorization = startup.IndexOf("app.UseAuthorization()", StringComparison.Ordinal);

            Assert.True(audit >= 0 && authentication >= 0 && limiter >= 0 && authorization >= 0,
                "خرجَ أحدُ الوسائطِ الأربعةِ من المسارِ — العقدُ الذي يقرؤُهُ هذا الحارسُ انقطعَ.");
            Assert.True(audit < limiter,
                "الحدُّ سبقَ سجلَّ القطعِ: الطلبُ المقصوصُ لا ينزلُ لأسفلَ، فيمرُّ الطوفانُ بلا أثرٍ.");
            Assert.True(authentication < limiter,
                "الحدُّ رجعَ قبلَ UseAuthentication: context.User فارغٌ، فتعودُ كلُّ هويّةٍ إلى " +
                "سلةِ العنوانِ المشتركِ ولا يبقى من الترحيلِ غيرُ حذفِ الحزمةِ.");
            Assert.True(limiter < authorization,
                "الحدُّ بعدَ UseAuthorization: كلُّ مرفوضٍ يدفعُ ثمنَ قرارِ الإذنِ ويُسجَّلُ 403 في " +
                "سجلِّ التدقيقِ كأنَّهُ محاولةٌ وصلتْ.");
        }

        [Fact]
        public void TheAuditGateStillNamesEveryGuardedPathInTheLadder()
        {
            // ThrottleAuditMiddleware يسجّلُ 429 على المساراتِ الحسّاسةِ وحدَها. لو أضافَ أحدٌ
            // بوابةً إلى ApiRateLimiting ونسيَ السجلَّ، مرَّ القطعُ على تلكَ البوابةِ بلا شاهدٍ.
            var audit = RepoFile("Middleware", "ThrottleAuditMiddleware.cs");
            foreach (var gate in ApiRateLimiting.Gates)
            {
                var parent = gate.PathPrefix.StartsWith("/api/client-portal/activation", StringComparison.OrdinalIgnoreCase)
                    ? "/api/client-portal/activation"
                    : gate.PathPrefix;
                Assert.Contains($"\"{parent}\"", audit, StringComparison.Ordinal);
            }
        }
    }
}
