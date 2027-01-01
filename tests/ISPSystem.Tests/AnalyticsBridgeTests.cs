using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// جسرُ طبقةِ التحليل. ما يُمتَحَنُ هنا هو الرابطُ لا الرقم: الإحصاءُ ملكُ pandas
/// واختباراتِها، وأمّا في .NET فالخطَرُ أن يمرَّ طلبٌ موسَّعُ النطاق، أو أن يُنطَقَ
/// التوكنُ في عنوانٍ يقرأه غيرُنا، أو أن يصمتَ العطلُ أمام شاشةٍ لا تعرفُ لماذا لا
/// أرقامَ فيها. كلُّ رحلةٍ تُلتقَطُ عند معالجٍ وهميٍّ: لا منفذٌ يُفتَحُ ولا خادمٌ
/// يُقلَعُ لأجل هذه الصفحة، وما لا يصل إلى الشبكةِ لا يمكنُ أن يتسلَّلَ منها.
/// </summary>
[Collection(EnvGlobalCollection.Name)]
public class AnalyticsBridgeTests : IDisposable
{
    private const string Token = "bridge-test-token-not-a-secret-0123456789abcdef";

    private readonly string? _previousToken;

    public AnalyticsBridgeTests()
    {
        _previousToken = Environment.GetEnvironmentVariable(AnalyticsServiceOptions.TokenEnvVar);
        Environment.SetEnvironmentVariable(AnalyticsServiceOptions.TokenEnvVar, Token);
    }

    public void Dispose() =>
        Environment.SetEnvironmentVariable(AnalyticsServiceOptions.TokenEnvVar, _previousToken);

    // ---------------------------------------------------------------- النطاق

    [Fact]
    public async Task UsageAnomalies_SendsBranchNumbers_NotIdentities()
    {
        var rec = new Recorder();
        var reply = await Bridge(rec).AnomaliesUsageAsync(30, Restricted(3, 4), null, null, default);

        Assert.True(reply.Ok);
        Assert.Equal("/v1/anomalies/usage", rec.Path);
        Assert.Equal("30", rec.Query["days"]);
        Assert.Equal("false", rec.Query["unrestricted"]);
        Assert.Equal("3,4", rec.Query["branch_ids"]);
        Assert.Equal(Token, rec.Token);
    }

    [Fact]
    public async Task SessionAnomalies_UnrestrictedSendsNoNumbersAtAll()
    {
        var rec = new Recorder();
        var reply = await Bridge(rec).AnomaliesSessionsAsync(
            336, new BranchScope { Unrestricted = true }, null, null, default);

        Assert.True(reply.Ok);
        Assert.Equal("/v1/anomalies/sessions", rec.Path);
        Assert.Equal("336", rec.Query["hours"]);
        Assert.Equal("true", rec.Query["unrestricted"]);
        Assert.Equal(string.Empty, rec.Query["branch_ids"]);
    }

    [Fact]
    public async Task BranchFilter_NarrowsAndNeverWidens()
    {
        // موظفٌ يملك 3 و4 يطلبُ 4 وحده: ما يصلُ الـ sidecar هو 4 لا «3,4» ولا «الكل»،
        // لأنَّ التوسيعَ من المتصفّحِ هو الثغرةُ الوحيدةُ الممكنةُ في هذا الجسر.
        var rec = new Recorder();
        await Bridge(rec).AnomaliesUsageAsync(30, Restricted(3, 4), 4, null, default);

        Assert.Equal("4", rec.Query["branch_ids"]);
        Assert.Equal("false", rec.Query["unrestricted"]);
    }

    [Fact]
    public async Task StaffWithNoBranch_IsAnEmptyScope_NotAnOpenOne()
    {
        // فارغٌ ومُقيَّدٌ يجب أن يُقرأ «لا شيء»، لا «كلَّ شيءٍ لم يُذكَر»: الصفرُ هنا
        // قرارٌ تشغيليٌّ للـ sidecar («1=0») لا غيابُ بارامتر.
        var rec = new Recorder();
        await Bridge(rec).AnomaliesSessionsAsync(168, Restricted(), null, null, default);

        Assert.Equal("false", rec.Query["unrestricted"]);
        Assert.Equal(string.Empty, rec.Query["branch_ids"]);
    }

    [Fact]
    public async Task ClientFilter_ReachesTheDetector()
    {
        var rec = new Recorder();
        await Bridge(rec).AnomaliesUsageAsync(60, Restricted(7), 7, 412, default);

        Assert.Equal("412", rec.Query["client_id"]);
        Assert.Equal("60", rec.Query["days"]);
    }

    [Fact]
    public async Task TokenTravelsInHeader_NeverInUrl()
    {
        var rec = new Recorder();
        await Bridge(rec).AnomaliesSessionsAsync(168, Restricted(1), null, null, default);

        var url = rec.Path + "?" + string.Join("&",
            rec.Query.Select(p => p.Key + "=" + p.Value));

        Assert.DoesNotContain(Token, url, StringComparison.Ordinal);
        Assert.Equal(Token, rec.Token);
    }

    // ----------------------------------------------------------------- الردود

    [Fact]
    public async Task PayloadPassesThroughUntouched()
    {
        // الأرقامُ لا تُمثَّلُ كياناتٍ في .NET: نسخةٌ ثانيةٌ من شكلِ الردِّ تعني رقماً
        // يختلفُ عن رقمِ pandas بصمتٍ لا يراه أحد.
        var rec = new Recorder((_, _) => Json(HttpStatusCode.OK,
            "{\"ok\":true,\"data\":{\"counts\":{\"critical\":2,\"total\":11}},\"meta\":{\"readOnly\":true}}"));
        var reply = await Bridge(rec).AnomaliesUsageAsync(30, null, null, null, default);

        Assert.True(reply.Ok);
        Assert.Equal(2, reply.Data!.Value.GetProperty("counts").GetProperty("critical").GetInt32());
        Assert.True(reply.Meta!.Value.GetProperty("readOnly").GetBoolean());
    }

    [Fact]
    public async Task ArabicRefusalFromSidecar_KeepsItsWordAndItsCode()
    {
        var rec = new Recorder((_, _) => Json(HttpStatusCode.ServiceUnavailable,
            "{\"ok\":false,\"detail\":\"جدولٌ غيرُ موجودٍ على هذه القاعدة — اضبط ANALYTICS_DB_NAME\"}"));
        var reply = await Bridge(rec).AnomaliesSessionsAsync(168, null, null, null, default);

        Assert.False(reply.Ok);
        Assert.Equal(503, reply.Status);
        Assert.Contains("جدولٌ غيرُ موجودٍ على هذه القاعدة", reply.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SocketDown_IsAnArabicReason_NotASilentEmptyChart()
    {
        var rec = new Recorder { Boom = new HttpRequestException("connection refused") };
        var reply = await Bridge(rec).AnomaliesUsageAsync(30, null, null, null, default);

        Assert.False(reply.Ok);
        Assert.Equal(503, reply.Status);
        Assert.Contains("تعذّر الوصولُ إلى خدمة التحليلات", reply.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BodyThatIsNotJson_FailsInsteadOfThrowing()
    {
        var rec = new Recorder((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>gateway</html>", Encoding.UTF8, "text/html")
        });
        var reply = await Bridge(rec).AnomaliesSessionsAsync(168, null, null, null, default);

        Assert.False(reply.Ok);
        Assert.Contains("ليس JSON", reply.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisabledService_TripsBeforeAnySocket()
    {
        var rec = new Recorder();
        var reply = await Bridge(rec, enabled: false).AnomaliesUsageAsync(30, null, null, null, default);

        Assert.Equal(0, rec.Calls);
        Assert.Equal(503, reply.Status);
        Assert.Contains("Analytics:Service:Enabled=false", reply.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingEnvironmentToken_TripsBeforeAnySocket()
    {
        Environment.SetEnvironmentVariable(AnalyticsServiceOptions.TokenEnvVar, null);
        var rec = new Recorder();
        var reply = await Bridge(rec).AnomaliesSessionsAsync(168, null, null, null, default);

        Assert.Equal(0, rec.Calls);
        Assert.Contains(AnalyticsServiceOptions.TokenEnvVar, reply.Message, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------- أبوابُ المتحكّم

    [Theory]
    [InlineData("ServiceAnomaliesUsage", "service/anomalies/usage")]
    [InlineData("ServiceAnomaliesSessions", "service/anomalies/sessions")]
    public void AnomalyRoutes_AreReadsBehindTheStaffGateAndItsPermission(string action, string route)
    {
        var method = typeof(AnalyticsController).GetMethod(action, BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(method);

        Assert.Equal(route, Assert.IsType<HttpGetAttribute>(method.GetCustomAttribute<HttpGetAttribute>()).Template);
        Assert.NotNull(method.GetCustomAttribute<HasPermissionAttribute>());
        Assert.Null(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.Equal("Staff", typeof(AnalyticsController)
            .GetCustomAttribute<AuthorizeAttribute>()!.Policy);
    }

    // ------------------------------------------------------------------ انقطاعٌ

    [Fact]
    public async Task ChurnScores_SendsNumbersAndNarrowsDisplayOnly()
    {
        // البطاقةُ تصلُ الـ sidecar معَ الدرجاتِ لا معَ التدريب: لو حُصِرَت القراءةُ
        // بمشتركٍ واحدٍ لتدرّبَ نموذجٌ على عيّنةٍ واحدةٍ وصارت مقاييسُهُ زينةً.
        var rec = new Recorder();
        var reply = await Bridge(rec).ChurnScoresAsync(150, Restricted(3, 4), null, 412, default);

        Assert.True(reply.Ok);
        Assert.Equal("/v1/churn/scores", rec.Path);
        Assert.Equal("150", rec.Query["days"]);
        Assert.Equal("3,4", rec.Query["branch_ids"]);
        Assert.Equal("412", rec.Query["client_id"]);
    }

    [Fact]
    public async Task ChurnModel_NeverAsksForOneCard()
    {
        var rec = new Recorder();
        await Bridge(rec).ChurnModelAsync(150, new BranchScope { Unrestricted = true }, null, default);

        Assert.Equal("/v1/churn/model", rec.Path);
        Assert.Equal("true", rec.Query["unrestricted"]);
        Assert.False(rec.Query.ContainsKey("client_id"));
    }

    [Theory]
    [InlineData("ServiceChurnScores", "service/churn/scores")]
    [InlineData("ServiceChurnModel", "service/churn/model")]
    public void ChurnRoutes_AreReadsBehindTheStaffGateAndItsPermission(string action, string route)
    {
        var method = typeof(AnalyticsController).GetMethod(action, BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(method);

        Assert.Equal(route, Assert.IsType<HttpGetAttribute>(method.GetCustomAttribute<HttpGetAttribute>()).Template);
        var gate = Assert.IsType<HasPermissionAttribute>(method.GetCustomAttribute<HasPermissionAttribute>());
        var codes = (string[])typeof(HasPermissionAttribute)
            .GetField("_codes", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(gate)!;
        Assert.Contains("analytics.view", codes);
        Assert.Null(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.Equal("Staff", typeof(AnalyticsController)
            .GetCustomAttribute<AuthorizeAttribute>()!.Policy);
    }

    // --------------------------------------------------------------------- أدوات

    private static AnalyticsServiceClient Bridge(Recorder handler, bool enabled = true) =>
        new AnalyticsServiceClient(new HttpClient(handler), Options.Create(new AnalyticsServiceOptions
        {
            Enabled = enabled,
            BaseUrl = "http://sidecar.invalid"
        }));

    private static BranchScope Restricted(params int[] ids) =>
        new BranchScope { BranchIds = ids.ToList() };

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>معالجٌ يسجّلُ ما أُرسِلَ ولا يُرسلُ شيئاً: لا DNS ولا منفذ ولا توكنُ بيئةٍ حقيقيّ.</summary>
    private sealed class Recorder : HttpMessageHandler
    {
        private readonly Func<string, HttpRequestMessage, HttpResponseMessage> _responder;

        public Recorder(Func<string, HttpRequestMessage, HttpResponseMessage>? responder = null) =>
            _responder = responder ?? ((_, _) => Json(HttpStatusCode.OK,
                "{\"ok\":true,\"data\":{},\"meta\":{}}"));

        public Exception? Boom { get; set; }
        public string? Path { get; private set; }
        public string? Token { get; private set; }
        public int Calls { get; private set; }
        public Dictionary<string, string> Query { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Boom != null) return Task.FromException<HttpResponseMessage>(Boom);

            var uri = request.RequestUri!;
            Path = uri.AbsolutePath;
            Token = request.Headers.TryGetValues("x-analytics-token", out var values)
                ? string.Join(",", values)
                : null;

            Query.Clear();
            foreach (var pair in (uri.Query ?? string.Empty)
                         .TrimStart('?')
                         .Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var bits = pair.Split(new[] { '=' }, 2);
                Query[Uri.UnescapeDataString(bits[0])] =
                    bits.Length == 2 ? Uri.UnescapeDataString(bits[1]) : string.Empty;
            }

            return Task.FromResult(_responder(uri.PathAndQuery, request));
        }
    }
}
