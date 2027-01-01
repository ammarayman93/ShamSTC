using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// نافذةُ المنحنى الساعي: عميلُ الشاشةِ يرسلُ «من» لحظةً بـ Z (`toISOString()`)، و«UsageHourly»
/// مكتوبٌ بساعةِ الخادمِ المحليةِ كما يعدُ «Models/UsageRollup.cs»، والـ sidecarُ يسألُ radacct
/// بنفسِ الساعةِ. فالحدُّ إن دخلَ كما وصلَ كان النطاقُ أوسعَ بمقدارِ فرقِ المنطقةِ — «آخر أربعٍ
/// وعشرينَ ساعةً» ثلاثٌ وعشرونَ، والرقمُ المعروضُ لا يخطئُ في الساعةِ وحدَها بل في صاحبِها.
/// الصفيحةُ قاعدةٌ رميةٌ لا علبةُ ذاكرةٍ: ما لا يُقرَأُ من جدولٍ حقيقيٍّ لا يُثبِتُ نافذةً.
/// </summary>
[Collection(EnvGlobalCollection.Name)]
public class AnalyticsWindowZoneTests : IDisposable
{
    private const string Token = "window-test-token-not-a-secret-0123456789abcdef";

    /// <summary>يومٌ ثابتٌ: لا «الآن» في قياسِ نافذةٍ، وإلا تحرَّكَت عندَ إقلاعِ السيرفرِ.</summary>
    private static readonly DateTime Day = new(2026, 12, 30, 0, 0, 0);

    private static readonly DateTime LocalFrom = Day.AddHours(12);

    /// <summary>ساعتانِ داخلَ النطاقِ: عندَ الحدِّ الأدنى بالضبطِ، ووسيطٌ — والباقي خارجٌ.</summary>
    private static readonly DateTime[] InsideWindow = { Day.AddHours(12), Day.AddHours(20) };

    /// <summary>نفسُ اللحظةِ كما يقرأُها المتصفّحُ (توقيتٌ عالميٌّ بصيغةِ Z) — لا ساعةُ المخزنِ.</summary>
    private static DateTime WireFrom => DateTime.SpecifyKind(LocalFrom, DateTimeKind.Unspecified).ToUniversalTime();

    private readonly string? _previousToken;

    public AnalyticsWindowZoneTests()
    {
        _previousToken = Environment.GetEnvironmentVariable(AnalyticsServiceOptions.TokenEnvVar);
        Environment.SetEnvironmentVariable(AnalyticsServiceOptions.TokenEnvVar, Token);
    }

    public void Dispose() =>
        Environment.SetEnvironmentVariable(AnalyticsServiceOptions.TokenEnvVar, _previousToken);

    /// <summary>
    /// ساعةٌ تسبقُ الحدَّ لا تُسألُ عنها البابُ: عندَ سيرفرٍ إزاحتُه صفرٌ يمرُّ هذا بلا أثرٍ،
    /// وعندَ إزاحةٍ شرقيةٍ (دمشقُ +3) تسرّبُ اللحظةُ الخامُ ساعةَ 09:00 إلى نافذةٍ تبدأُ 12:00.
    /// </summary>
    [MySqlFact]
    public async Task HourlyDoor_UtcFromIsReadInTheClockTheBucketsWereWrittenIn()
    {
        await using var plate = await WindowPlate.CreateAsync();
        plate.ActAsOwner();

        await using var context = plate.CreateContext();
        var door = plate.CreateAnalytics(context, new Recorder(HttpStatusCode.OK, "{\"ok\":true,\"data\":{},\"meta\":{}}"));

        var ok = Assert.IsType<OkObjectResult>(await door.Hourly(WireFrom, Day.AddHours(23), null, null, 720));
        var payload = Payload(ok);

        Assert.Equal(LocalFrom, payload.GetProperty("from").GetDateTime());
        Assert.Equal(InsideWindow, Buckets(payload));
    }

    /// <summary>
    /// تاريخٌ يصلُ بلا منطقةٍ يُترَكُ كما هو: من حسَبَ الحدَّ مرتينِ حسَبَ على إزاحةٍ لا يعرفُها
    /// العميلُ، فالحارسُ يُصلِحُ Z وحدَهُ. هذا السطرُ هو المانعُ من التوسيعِ الزائدِ للإصلاحِ.
    /// </summary>
    [MySqlFact]
    public async Task HourlyDoor_BareLocalFromIsLeftAlone()
    {
        await using var plate = await WindowPlate.CreateAsync();
        plate.ActAsOwner();

        await using var context = plate.CreateContext();
        var door = plate.CreateAnalytics(context, new Recorder(HttpStatusCode.OK, "{\"ok\":true,\"data\":{},\"meta\":{}}"));

        var ok = Assert.IsType<OkObjectResult>(await door.Hourly(LocalFrom, Day.AddHours(23), null, null, 720));
        var payload = Payload(ok);

        Assert.Equal(LocalFrom, payload.GetProperty("from").GetDateTime());
        Assert.Equal(InsideWindow, Buckets(payload));
    }

    /// <summary>
    /// المسارُ الذي تفتحُهُ الشاشةُ فعلاً: «من» تخرجُ إلى الـ sidecar منسوخةً بساعةِ المخزنِ
    /// «yyyy-MM-dd HH:mm:ss»، فلو خرجَت بساعةِ Z لضاعت ساعاتٌ من الاستهلاكِ قبلَ أن تُرسَمَ
    /// النقطةُ الأولى.
    /// </summary>
    [MySqlFact]
    public async Task HourlyDoor_SidecarWindowIsForwardedAsTheLocalWallClock()
    {
        await using var plate = await WindowPlate.CreateAsync();
        plate.ActAsOwner();

        var rec = new Recorder(HttpStatusCode.OK, "{\"ok\":true,\"data\":{},\"meta\":{}}");
        await using var context = plate.CreateContext();
        var door = plate.CreateAnalytics(context, rec);

        Assert.IsType<OkObjectResult>(await door.ServiceHourly(WireFrom, Day.AddHours(23), null, null, default));

        Assert.Equal("/v1/usage/hourly", rec.Path);
        Assert.Equal(LocalFrom.ToString("yyyy-MM-dd HH:mm:ss"), rec.Query["from"]);
        Assert.Equal(Day.AddHours(23).ToString("yyyy-MM-dd HH:mm:ss"), rec.Query["to"]);
    }

    /// <summary>
    /// «من» بعدَ «إلى» خطأٌ يُسمَّى باسمِهِ: النطاقُ المقلوبُ كان ينفذُ إلى الطبقةِ المصاحبةِ
    /// بسؤالٍ لا معنى لهُ، والحدُّ يُحاسَبُ على الساعةِ التي يصلُ عليها الحدُّ لا على ساعتِهِ هي.
    /// </summary>
    [MySqlFact]
    public async Task HourlyDoor_ReversedWindowIsRefusedAtTheDoor()
    {
        await using var plate = await WindowPlate.CreateAsync();
        plate.ActAsOwner();

        var rec = new Recorder(HttpStatusCode.OK, "{\"ok\":true,\"data\":{},\"meta\":{}}");
        await using var context = plate.CreateContext();
        var door = plate.CreateAnalytics(context, rec);

        var refused = Assert.IsType<BadRequestObjectResult>(
            await door.Hourly(Day.AddHours(20), LocalFrom, null, null, 720));
        var body = Assert.IsType<ApiResponse<string>>(refused.Value);
        Assert.Contains("يجب أن تسبق", body.Message, StringComparison.Ordinal);
        Assert.Equal(0, rec.Calls);
    }

    // --------------------------------------------------------------------- أدوات

    private static JsonElement Payload(OkObjectResult ok)
    {
        var envelope = Assert.IsType<ApiResponse<object>>(ok.Value);
        return JsonDocument.Parse(JsonSerializer.Serialize(envelope.Data)).RootElement;
    }

    private static DateTime[] Buckets(JsonElement payload) =>
        payload.GetProperty("data").EnumerateArray()
            .Select(e => e.GetProperty("bucketAt").GetDateTime())
            .ToArray();

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: النطاقُ الساعيُ قياسٌ على مخزنٍ حقيقيٍّ لا على ذاكرةٍ.";
        }
    }

    /// <summary>معالجٌ يسجّلُ ما أُرسِلَ ولا يُرسلُ شيئاً: لا منفذٌ ولا عنوانٌ خارجَ الحلقةِ.</summary>
    private sealed class Recorder : HttpMessageHandler
    {
        private readonly HttpStatusCode _code;
        private readonly string _body;

        public Recorder(HttpStatusCode code, string body)
        {
            _code = code;
            _body = body;
        }

        public string? Path { get; private set; }
        public int Calls { get; private set; }
        public Dictionary<string, string> Query { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var uri = request.RequestUri!;
            Path = uri.AbsolutePath;

            Query.Clear();
            foreach (var pair in (uri.Query ?? string.Empty)
                         .TrimStart('?')
                         .Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var bits = pair.Split(new[] { '=' }, 2);
                Query[Uri.UnescapeDataString(bits[0])] =
                    bits.Length == 2 ? Uri.UnescapeDataString(bits[1]) : string.Empty;
            }

            return Task.FromResult(new HttpResponseMessage(_code)
            { Content = new StringContent(_body, Encoding.UTF8, "application/json") });
        }
    }

    /// <summary>
    /// صفيحةٌ بأربعِ ساعاتِ استهلاكٍ حولَ حدٍّ واحدٍ: الساعةُ قبلَ «من» هي الضحيةُ، والساعةُ
    /// عندَ الحدِّ نفسِهِ يجبُ أن تبقى، وما بعدَ «إلى» خارجٌ لأنَّ النافذةَ تُغلَقُ بـ «أقلُّ من».
    /// </summary>
    private sealed class WindowPlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly SecretProtector _secrets;
        private readonly HttpContextAccessor _http = new();
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private bool _disposed;

        public int BranchId { get; private set; }
        public int OwnerId { get; private set; }
        public int ClientId { get; private set; }

        private WindowPlate(string adminConnectionString, string databaseName,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            _options = options;
            _secrets = secrets;
        }

        public static async Task<WindowPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var databaseName = IsolatedMySqlGuard.RequireDatabase($"shamstc_aw_test_{Guid.NewGuid():N}");
            var adminBuilder = new MySqlConnectionStringBuilder(server) { Database = "" };

            await using (var admin = new MySqlConnection(adminBuilder.ToString()))
            {
                await admin.OpenAsync();
                await ExecuteAsync(admin,
                    $"CREATE DATABASE `{databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = databaseName }.ToString();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString))
                .Options;

            var plate = new WindowPlate(adminBuilder.ToString(), databaseName, options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
                PermissionSeed.Seed(context);
                await plate.SeedAsync(context);
                return plate;
            }
            catch
            {
                await plate.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateContext() => new(_options, _secrets);

        public void ActAsOwner()
        {
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, OwnerId.ToString()),
                new Claim(ClaimTypes.Name, $"staff-{OwnerId}"),
                new Claim(ClaimTypes.Role, "Admin"),
            }, "TestAuth");
            _http.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        }

        public AnalyticsController CreateAnalytics(AppDbContext context, HttpMessageHandler handler) =>
            new(context,
                new BranchScopeService(context, _cache, _http),
                null!,
                null!,
                Options.Create(new AnalyticsOptions()),
                new AnalyticsServiceClient(new HttpClient(handler), Options.Create(new AnalyticsServiceOptions
                {
                    Enabled = true,
                    BaseUrl = "http://sidecar.invalid"
                })),
                null!,
                null!);

        private async Task SeedAsync(AppDbContext context)
        {
            var branch = new Branch { Code = "DMS", Name = "دمشق", IsActive = true, CreatedAt = DateTime.Now };
            context.Branches.Add(branch);
            await context.SaveChangesAsync();
            BranchId = branch.Id;

            var owner = new User
            {
                Username = "owner@window",
                Password = "not-a-real-hash",
                FullName = "المالكُ",
                Role = "Admin",
                Status = "Active",
                BranchScope = "All",
                CreatedAt = DateTime.Now,
            };
            context.Users.Add(owner);
            await context.SaveChangesAsync();
            OwnerId = owner.Id;

            var client = new Client
            {
                Username = "c-window",
                Password = "not-a-real-hash",
                FullName = "مشترِكُ النافذةِ",
                Phone = "0900000000",
                Status = "Active",
                PaymentStatus = "Paid",
                BranchId = BranchId,
                CreatedAt = DateTime.Now,
            };
            context.Clients.Add(client);
            await context.SaveChangesAsync();
            ClientId = client.Id;

            context.UsageHourly.AddRange(
                Bucket(LocalFrom.AddHours(-1), 4_000_000L),
                Bucket(LocalFrom, 9_000_000L),
                Bucket(Day.AddHours(20), 2_000_000L),
                Bucket(Day.AddHours(23).AddMinutes(30), 7_000_000L));
            await context.SaveChangesAsync();
        }

        private UsageHourly Bucket(DateTime at, long bytesIn) => new()
        {
            BucketAt = at,
            ClientId = ClientId,
            NasIp = "10.200.0.4",
            OnlineSeconds = 3600,
            BytesIn = bytesIn,
            BytesOut = bytesIn / 10,
            Sessions = 1,
            UpdatedAt = DateTime.Now,
        };

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                await using var admin = new MySqlConnection(_adminConnectionString);
                await admin.OpenAsync();
                await ExecuteAsync(admin, $"DROP DATABASE `{_databaseName}`");
            }
            catch
            {
                // قاعدةٌ رميةٌ لم تُمسَحْ لا تُبطِلُ الإثباتَ؛ تبقى تحتَ اسمٍ عشوائيٍّ لا يُعادُ.
            }
            _cache.Dispose();
        }
    }
}
