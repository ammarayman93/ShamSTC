using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Middleware;
using ISPSystem.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الحاجزُ في الخدمةِ يرمي، والمنفذُ في HTTP يجبُ أن يُجيبَ بالرمزِ الصحيحِ: لو سقطَ
/// «هذا ليسَ لكَ» في 500 صارَ قرارُ الصلاحيّةِ عُطلاً في السيرفرِ، والموظفُ الذي يقرأُ
/// «خطأٌ داخليٌّ» يعيدُ المحاولةَ بدلَ أن يطلبَ تفويضاً — وهو بالضبطِ ما يظنُّهُ المرءُ
/// مُحكماً في طبقةِ الخدمةِ ثم يَجدُهُ مكسوراً في الترسِلةِ التي لا يلمسُها اختبارٌ.
///
/// المقياسُ هُنا من طرفينِ: الرمزُ والجسمُ معاً. فالجسمُ وحدهُ قد يحملُ الرسالةَ تحتَ
/// 200، والرمزُ وحدَهُ قد يكونُ 403 على خطأٍ في كلمةِ المرورِ لا على الحجبِ.
/// </summary>
public sealed class ScopeRefusalHttpContractTests
{
    /// <summary>
    /// الحجبُ بسطرٍ خارجَ اليدِ يردُّ 403، والرسالةُ العربيةُ تصلُ كما كُتِبَت في
    /// الحاجزِ: لا تُترجَمُ إلى رمزٍ عامٍّ ولا تُبلى بجسمٍ فارغٍ يتركُ الشاشةَ صامتةً.
    /// </summary>
    [Fact]
    public async Task BranchScopeRefusal_IsForbiddenWithItsOwnArabicReason()
    {
        var (status, body) = await Run(ctx =>
            throw new BranchScopeException("هذه الفاتورةُ فعّلها موظفٌ آخرُ وهي خارجَ ما صدرَ عنكَ"));

        Assert.Equal(403, status);

        var json = Wire(body);
        Assert.False(json.GetProperty("success").GetBoolean());
        // و«message» هو سببُ الحجبِ حرفيّاً لا ملخَّصٌ عامٌّ: الشاشةُ تعرضُهُ للموظفِ
        // كما كتبَهُ الحاجزُ، فيعرفُ أنَّ عليه طلبَ تفويضٍ لا إعادةَ المحاولةِ.
        Assert.Equal("هذه الفاتورةُ فعّلها موظفٌ آخرُ وهي خارجَ ما صدرَ عنكَ",
            json.GetProperty("message").GetString());
        // ولا ثالثَ للجسمِ: «details» هنا تسريبٌ كما في الخطأِ العامِّ.
        Assert.Equal(2, json.EnumerateObject().Count());
    }

    /// <summary>
    /// الخطأُ العامُّ في الإنتاجِ 500 بلا تفصيلٍ: استثناءٌ في نصٍّ خارجيٍّ قد يحملُ اسمَ
    /// الجدولِ أو عيّنةً من اتصالٍ، والحارسُ هنا على ما لا يُرسَلُ لا على ما يُرسَلُ.
    /// </summary>
    [Fact]
    public async Task InternalError_InProduction_HidesTheDetail()
    {
        var (status, body) = await Run(_ =>
            throw new InvalidOperationException("فشلَ الاتصالُ بجدولِ المستخدمينَ"));

        Assert.Equal(500, status);

        var json = Wire(body);
        Assert.Equal("حدث خطأ داخلي في النظام", json.GetProperty("message").GetString());
        Assert.True(json.TryGetProperty("details", out var detail));
        Assert.Equal(JsonValueKind.Null, detail.ValueKind);
        // والمقياسُ على ما في الجسمِ لا على حروفِهِ: اسمُ الجدولِ لم يدخلْ أيَّ حقلٍ.
        Assert.DoesNotContain("جدول", StringsOf(json), StringComparison.Ordinal);
    }

    /// <summary>
    /// وفي التطويرِ التفصيلُ حاضرٌ عمداً: الوسيطُ لا يُغلِقُ على المطوّرِ سببَ العطلِ،
    /// والفرقُ بينَ الردّينِ هو البيئةَ لا مزاجَ الوسيطِ.
    /// </summary>
    [Fact]
    public async Task InternalError_InDevelopment_ReportsTheDetail()
    {
        var (status, body) = await Run(_ => throw new InvalidOperationException("تفصيلٌ للتشخيصِ"),
            environment: "Development");

        Assert.Equal(500, status);
        Assert.Equal("تفصيلٌ للتشخيصِ", Wire(body).GetProperty("details").GetString());
    }

    /// <summary>
    /// وقد بدأَ الردُّ فعلاً فلا حيلةَ في الرمزِ: إعادةُ الكتابةِ كانت ترمي استثناءً
    /// ثانويّاً يمحو السببَ الحقيقيَّ وتقطعُ الاتصالَ، فالحارسُ يُرجِعُ العطلَ الأصليَّ
    /// كما هو — وهو السطرُ الذي يبررُ الترتيبَ في «ExceptionMiddleware» لا غيرُه.
    /// </summary>
    [Fact]
    public async Task Refusal_AfterTheResponseStarted_RethrowsTheOriginalCause()
    {
        var context = NewContext(production: true, started: true);
        var middleware = new ExceptionMiddleware(
            _ => throw new BranchScopeException("السطرُ خارجَ نطاقِكَ"),
            NullLogger<ExceptionMiddleware>.Instance);

        var thrown = await Assert.ThrowsAsync<BranchScopeException>(() => middleware.InvokeAsync(context));
        Assert.Equal("السطرُ خارجَ نطاقِكَ", thrown.Message);
    }

    /// <summary>
    /// والنجاحُ لا يمسُّهُ الوسيطُ: ردٌّ سليمٌ يمرُّ كما هو، فالحارسُ لا يُرجِعُ 200 على
    /// هيئةٍ يفسدُها الوسيطُ بل يتركُ الجسمَ للأعلى.
    /// </summary>
    [Fact]
    public async Task PassingRequest_KeepsItsOwnAnswer()
    {
        var (status, body) = await Run(ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.WriteAsync("تمت").Wait();
        });

        Assert.Equal(200, status);
        Assert.Equal("تمت", body);
    }

    /// <summary>
    /// جسمُ الردِّ كما تقرأُهُ الشاشةُ لا كما يبدو في الطرفيةِ: الوسيطُ يكتبُ JSON
    /// بخياراتِ الإطارِ الافتراضيةِ، وفيها كلُّ حرفٍ عربيٍّ يخرجُ على السلكِ هروباً
    /// إلى رمزٍ من أربعِ خاناتٍ — صحيحٌ عندَ «JSON.parse» وعائبٌ على من يفتّشُ النصَّ
    /// الخامَ، فالفحصُ قبلَ فكِّ الهروبِ يُخضِرُ الاختبارَ على حرفٍ لا يراهُ أحدٌ.
    /// </summary>
    private static JsonElement Wire(string body) => JsonDocument.Parse(body).RootElement;

    /// <summary>كلُّ نصٍّ في الردِّ، تفتيشاً على ما لم يكنْ لهُ أن يخرجَ.</summary>
    private static string StringsOf(JsonElement root)
    {
        var text = new StringBuilder();
        foreach (var property in root.EnumerateObject())
            if (property.Value.ValueKind == JsonValueKind.String)
                text.Append(property.Value.GetString()).Append('|');
        return text.ToString();
    }

    private static async Task<(int Status, string Body)> Run(Action<HttpContext> inside,
        string environment = "Production")
    {
        var context = NewContext(production: environment == "Production", started: false);
        var middleware = new ExceptionMiddleware(
            ctx =>
            {
                inside(ctx);
                return Task.CompletedTask;
            },
            NullLogger<ExceptionMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    private static DefaultHttpContext NewContext(bool production, bool started)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWebHostEnvironment>(new FakeEnvironment(
            production ? "Production" : "Development"));
        var context = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider()
        };
        context.Response.Body = new MemoryStream();
        if (started)
        {
            // ردٌّ بدأَ إرسالُهُ فعلاً: «HasStarted» صادقٌ، ولا حيلةَ في الرمزِ بعدَهُ.
            context.Features.Set<IHttpResponseFeature>(new StartedResponse());
            context.Response.Body = Stream.Null;
        }
        return context;
    }

    private sealed class FakeEnvironment : IWebHostEnvironment
    {
        public FakeEnvironment(string name) => EnvironmentName = name;

        public string ApplicationName { get; set; } = "ISPSystem";
        public string EnvironmentName { get; set; }
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = null!;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>
    /// ردٌّ خرجَ أولُ بايتٍ منهُ: «HasStarted» صادقٌ، فلا حيلةَ في الرمزِ بعدَ هذا
    /// السطرِ — وهو الشرطُ المقيسُ لا زخرفٌ على الوسيطِ.
    /// </summary>
    private sealed class StartedResponse : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = 200;
        public string ReasonPhrase { get; set; } = "OK";
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
        public void Dispose() { }
    }
}
