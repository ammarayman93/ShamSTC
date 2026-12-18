using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// التوقيعُ يُثبتُ أنَّ الورقةَ صدرتْ من النظامِ لا أنَّ صاحبَها ما زالَ فيه. الاختباراتُ
/// هنا على القناةِ الحقيقيةِ كلّها: توكنٌ من JwtService، ومحقّقُ الحاملِ من طبقةِ
/// التحقّقِ نفسِها، وحارسُ الجلساتِ الموصّلُ في Startup.cs، وبابُ HasPermission الذي
/// يقرؤُ ما تُرجِعُهُ القناة. قاعدةٌ رميةٌ باسمٍ فريدٍ لكلِّ اختبارٍ، ونسخَتانِ من
/// التطبيقِ بذاكرتَينِ محلّيتَينِ حينَ يكونُ السؤالُ «ماذا ترى النسخةُ الأخرى؟».
///
/// لا شيءَ هنا يمسُّ الإنتاجَ ولا قاعدةَ موظفيهِ: الترقيةُ والنزعُ والحذفُ تُنفَّذُ على
/// نسخةٍ رميةٍ، والمفتاحُ عشوائيٌّ لا يُطبَعُ في السجلِّ ولا في رسالةِ فشل.
/// </summary>
public sealed class StaffSessionRevocationTests : IAsyncLifetime
{
    // كودٌ للإدارةِ وحدَها وكودٌ للنافذةِ كلِّها: بهما يُقاسُ «ما بقيَ لهُ» بعدَ الخفضِ.
    private const string ManagerCode = "users.manage";
    private const string CounterCode = "clients.view";

    private static ServerVersion _serverVersion;

    private readonly string _adminConnectionString;
    private readonly string _databaseName;
    private readonly string _connectionString;
    private readonly string _jwtKey;
    private DbContextOptions<AppDbContext> _options;
    private SecretProtector _secrets;

    public StaffSessionRevocationTests()
    {
        var server = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _adminConnectionString = new MySqlConnectionStringBuilder(server) { Database = "" }.ToString();
        _databaseName = $"shamstc_sess_{Guid.NewGuid():N}";
        _connectionString = new MySqlConnectionStringBuilder(server) { Database = _databaseName }.ToString();
        // مفتاحٌ عشوائيٌّ لكلِّ تشغيلٍ ولا يُطبَعُ في أيِّ مكان: لا حاجةَ له بعدَ الاختبار.
        _jwtKey = Convert.ToBase64String(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray());
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
            throw new InvalidOperationException("لم تُضبط SHAMSTC_TEST_MYSQL.");

        await using (var connection = new MySqlConnection(_adminConnectionString))
        {
            await connection.OpenAsync();
            await using var create = new MySqlCommand(
                $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", connection);
            await create.ExecuteNonQueryAsync();
        }

        _serverVersion ??= ServerVersion.AutoDetect(_connectionString);
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, _serverVersion).Options;
        _secrets = new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

        await using var db = Context();
        await db.Database.EnsureCreatedAsync();
        PermissionSeed.Seed(db);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_databaseName)) return;
        await using var cleanup = new MySqlConnection(_adminConnectionString);
        await cleanup.OpenAsync();
        await using var drop = new MySqlCommand($"DROP DATABASE IF EXISTS `{_databaseName}`", cleanup);
        await drop.ExecuteNonQueryAsync();
    }

    // ------------------------------------------------------------------ الخفضُ

    [MySqlFact]
    public async Task OldToken_IsDead_TheMomentTheRoleIsDemoted()
    {
        var uid = await StaffAsync("sess_demote", "Admin");
        using var instance = Instance();

        var token = await TokenAsync(uid);
        Assert.True((await instance.AuthenticateAsync(token)).Succeeded);
        Assert.Null(await instance.GateAsync(token, ManagerCode));

        // الخفضُ من مسارِ الإدارةِ نفسِهِ في الشاشةِ (UserService.Update).
        await DemoteAsync(uid, "Employee");

        var after = await instance.AuthenticateAsync(token);
        Assert.False(after.Succeeded);
        Assert.Contains("تغيّرتْ بطاقةُ", after.Failure?.Message ?? "", StringComparison.Ordinal);
        Assert.IsType<UnauthorizedResult>(await instance.GateAsync(token, CounterCode));
    }

    [MySqlFact]
    public async Task OldToken_IsDead_WhenTheStaffAccountIsDeleted()
    {
        var uid = await StaffAsync("sess_delete", "Admin");
        using var instance = Instance();

        var token = await TokenAsync(uid);
        Assert.True((await instance.AuthenticateAsync(token)).Succeeded);

        await DeleteAsync(uid);

        var after = await instance.AuthenticateAsync(token);
        Assert.False(after.Succeeded);
        Assert.Contains("لم يعد موجوداً", after.Failure?.Message ?? "", StringComparison.Ordinal);
    }

    [MySqlFact]
    public async Task OldToken_IsDead_WhenTheStaffAccountIsSuspended()
    {
        var uid = await StaffAsync("sess_suspend", "Admin");
        using var instance = Instance();

        var token = await TokenAsync(uid);
        Assert.True((await instance.AuthenticateAsync(token)).Succeeded);

        await SuspendAsync(uid);

        var after = await instance.AuthenticateAsync(token);
        Assert.False(after.Succeeded);
        Assert.Contains("موقوفٌ عن العمل", after.Failure?.Message ?? "", StringComparison.Ordinal);
    }

    // ------------------------------------------------------------- الرمزُ الجديدُ

    [MySqlFact]
    public async Task FreshToken_CarriesOnlyThePermissionsOfToday()
    {
        var uid = await StaffAsync("sess_fresh", "Admin");
        using var instance = Instance();

        await DemoteAsync(uid, "Employee");
        var token = await TokenAsync(uid);

        var opened = await instance.AuthenticateAsync(token);
        Assert.True(opened.Succeeded);
        Assert.Equal("Employee", opened.Principal?.FindFirst(ClaimTypes.Role)?.Value);

        // ما للنافذةِ يُفتحُ، وما للإدارةِ يُردُّ: تجاوزُ الإدارةِ في البابِ يقرؤُ الدورَ
        // الحيَّ لا المكتوبَ في الورقة.
        Assert.Null(await instance.GateAsync(token, CounterCode));
        var refused = await instance.GateAsync(token, ManagerCode);
        var forbidden = Assert.IsType<ObjectResult>(refused);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
    }

    [MySqlFact]
    public async Task Demotion_HidesWhatTheRoleNeverHad_OnTheGate()
    {
        var uid = await StaffAsync("sess_grant", "Admin");
        using var instance = Instance();

        // تخفيضٌ مع منعٍ صريحٍ لصلاحيةٍ يملكُها الدورُ أصلاً: البابُ لا يمرُّها.
        await DemoteAsync(uid, "Support");
        await ForbidAsync(uid, CounterCode);
        var token = await TokenAsync(uid);

        Assert.True((await instance.AuthenticateAsync(token)).Succeeded);
        var refused = Assert.IsType<ObjectResult>(await instance.GateAsync(token, CounterCode));
        Assert.Equal(StatusCodes.Status403Forbidden, refused.StatusCode);
    }

    // -------------------------------------------------------------- الزملاءُ

    [MySqlFact]
    public async Task Colleagues_KeepWorking_WhenOneAccountIsCut()
    {
        var cut = await StaffAsync("sess_cut", "Admin");
        var peer = await StaffAsync("sess_peer", "Admin", branchId: null);
        var counter = await StaffAsync("sess_counter", "Employee");

        using var instance = Instance();
        var peerToken = await TokenAsync(peer);
        var counterToken = await TokenAsync(counter);
        Assert.True((await instance.AuthenticateAsync(peerToken)).Succeeded);

        await DeleteAsync(cut);
        await DemoteAsync(counter, "Support");

        var peerAfter = await instance.AuthenticateAsync(peerToken);
        Assert.True(peerAfter.Succeeded);
        Assert.Equal("Admin", peerAfter.Principal?.FindFirst(ClaimTypes.Role)?.Value);
        Assert.Null(await instance.GateAsync(peerToken, ManagerCode));

        var counterAfter = await instance.AuthenticateAsync(counterToken);
        Assert.False(counterAfter.Succeeded);
        Assert.True((await instance.AuthenticateAsync(await TokenAsync(counter))).Succeeded);
    }

    // -------------------------------------------------------- نسختانِ من التطبيق

    [MySqlFact]
    public async Task SecondInstance_CannotServeAStaleAdminList()
    {
        // ذاكرةُ كلِّ نسخةٍ محلّيةٌ: النسخةُ التي كتبتْ تُسقطُ نسختَها، والأخرى لا تسمعُ
        // بها. من دخلَ من جديدٍ بعدَ الخفضِ يجبُ ألا يرثَ قائمةً حُسِبَتْ لهُ مديراً.
        var uid = await StaffAsync("sess_two", "Admin");
        using var writer = Instance();
        using var other = Instance();

        Assert.True(await other.HasPermissionAsync(uid, ManagerCode));

        await writer.DemoteAsync(uid, "Employee");

        Assert.False(await other.HasPermissionAsync(uid, ManagerCode));
        Assert.True(await other.HasPermissionAsync(uid, CounterCode));
    }

    // --------------------------------------------------------- ما لا يمسّهُ الحارس

    [MySqlFact]
    public async Task ClientToken_IsNotRevokedByTheStaffGuard()
    {
        // توكنُ البوابةِ لا يُسألُ عنهُ جدولُ الموظفينَ أصلاً: إيقافُ موظفٍ لا يُخرجُ
        // مشترِكاً من شبكتِهِ، وحارسُ الجلساتِ لا يقرأُ لهُ صفّة.
        var client = new Client
        {
            Username = "sess-client",
            Password = "placeholder",
            FullName = "مشتركٌ للقياس",
            NationalId = "00000000001",
            Status = "Active",
            Role = "Client",
            CreatedAt = DateTime.Now
        };
        await using (var db = Context())
        {
            db.Clients.Add(client);
            await db.SaveChangesAsync();
        }

        using var instance = Instance();
        var token = new JwtService(Config()).GenerateToken(client);

        var result = await instance.AuthenticateAsync(token);
        Assert.True(result.Succeeded);
        Assert.Equal("client", result.Principal?.FindFirst("Type")?.Value);
        Assert.IsType<ForbidResult>(await instance.GateAsync(token, CounterCode));
    }

    [MySqlFact]
    public async Task LegacyToken_WithoutTheStamp_IsNotGrandfathered()
    {
        // ورقةٌ من إصدارٍ سابقٍ لا تحملُ ختماً: تُرفَضُ ولا تُحاوَج. لو قُبِلَت لَبقيَتِ
        // الثغرةُ حيّةً على كلِّ جلسةٍ مفتوحةٍ عندَ النشرِ حتى تنقضيَ ساعاتُها.
        var uid = await StaffAsync("sess_legacy", "Admin");
        using var instance = Instance();

        var claims = new[]
        {
            new Claim(ClaimTypes.Name, "sess_legacy"),
            new Claim(ClaimTypes.NameIdentifier, uid.ToString()),
            new Claim(ClaimTypes.Role, "Admin"),
            new Claim("FullName", "موظفٌ قديم"),
            new Claim("Type", "employee")
        };
        var signed = new JwtSecurityToken(
            issuer: JwtService.DefaultIssuer,
            audience: JwtService.DefaultAudience,
            claims: claims,
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtKey)), SecurityAlgorithms.HmacSha256));

        var result = await instance.AuthenticateAsync(new JwtSecurityTokenHandler().WriteToken(signed));
        Assert.False(result.Succeeded);
        Assert.Contains("تغيّرتْ بطاقةُ", result.Failure?.Message ?? "", StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ البصمةُ نفسُها

    [Fact]
    public void Stamp_FollowsTheCard_AndIgnoresTheClock()
    {
        var card = new User
        {
            Username = "sess_stamp",
            Role = "Employee",
            Status = "Active",
            BranchId = 3,
            BranchScope = "Assigned",
            LastLogin = new DateTime(2026, 12, 1, 9, 0, 0)
        };
        var first = JwtService.SessionStamp(card);

        Assert.Equal(first, JwtService.SessionStamp(card));

        // كلُّ عمودٍ في بطاقةِ الوصولِ يُبدّلُ البصمة، والدخولُ من جوالٍ لا يُبدّلُها.
        Assert.NotEqual(first, JwtService.SessionStamp(Clone(card, role: "Admin")));
        Assert.NotEqual(first, JwtService.SessionStamp(Clone(card, status: "Inactive")));
        Assert.NotEqual(first, JwtService.SessionStamp(Clone(card, branchId: 4)));
        Assert.NotEqual(first, JwtService.SessionStamp(Clone(card, branchScope: "All")));
        Assert.NotEqual(first, JwtService.SessionStamp(Clone(card, username: "other")));
        Assert.Equal(first, JwtService.SessionStamp(
            Clone(card, lastLogin: new DateTime(2026, 12, 17, 23, 0, 0))));

        Assert.Equal(12, first.Length);
        Assert.Equal("", JwtService.SessionStamp((User)null));
    }

    [Fact]
    public void StaffGuard_IsWiredIntoTheAuthenticationChannel()
    {
        // الحارسُ وحدهُ لا يكفي: إن لم يُوصَّلْ في قناةِ التحقّقِ بقيَ درساً في ملفٍ.
        // قراءةُ النصِ كما يفعلُ PermissionContractTests، لأنَّ بناءَ التطبيقِ كاملًا
        // في هذا الاختبارِ يعني عمّالاً يستطلعُونَ أجهزةً حقيقية.
        var startup = File.ReadAllText(RepoFile("Startup.cs"));
        Assert.Contains("OnTokenValidated = StaffSessionAuthority.GuardTokenValidatedAsync", startup);
        Assert.Contains("services.AddScoped<StaffSessionAuthority>();", startup);
        Assert.Contains("JwtService.ValidationParameters(", startup);

        var jwt = File.ReadAllText(RepoFile("Services", "JwtService.cs"));
        Assert.Contains("new Claim(SessionStampClaim, SessionStamp(user))", jwt);
    }

    [Fact]
    public void SigningKey_IsRefusedBeforeTheChannelIsBuilt()
    {
        // نقلُ الفحصِ إلى الإقلاعِ كان جزءاً من العملِ هنا: قناةُ التحقّقِ تُبنى متأخّرةً عندَ
        // أوَّلِ طلب، فمن يقلعُ بمفتاحٍ ناقصٍ كان يقلعُ ليُغلقَ الأبوابَ بلا سببٍ مسموع.
        Assert.Throws<InvalidOperationException>(() => JwtService.RequireSigningKey(null));
        Assert.Throws<InvalidOperationException>(() => JwtService.RequireSigningKey(""));
        Assert.Throws<InvalidOperationException>(() => JwtService.RequireSigningKey("short-key"));

        var parameters = JwtService.ValidationParameters(_jwtKey, null, null);
        Assert.True(parameters.ValidateIssuer && parameters.ValidateAudience &&
                    parameters.ValidateLifetime && parameters.ValidateIssuerSigningKey);
        Assert.Equal(TimeSpan.Zero, parameters.ClockSkew);
        Assert.Equal(JwtService.DefaultIssuer, parameters.ValidIssuer);
        Assert.Equal(JwtService.DefaultAudience, parameters.ValidAudience);
    }

    // ------------------------------------------------------------------ أدواتُ

    private AppDbContext Context() => new(_options, _secrets);

    private IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Jwt:Key"] = _jwtKey,
            ["Jwt:Issuer"] = JwtService.DefaultIssuer,
            ["Jwt:Audience"] = JwtService.DefaultAudience,
            ["Jwt:SessionHours"] = "5"
        })
        .Build();

    /// <summary>
    /// نسخةُ تطبيقٍ واحدةٌ بذاكرتِها المحليّةِ وقناةِ تحقّقِها: نفسُ ما يبنيهِ Startupُ
    /// للطلباتِ في الإنتاج، بلا متحكّماتٍ ولا عمّالٍ خلفيّين.
    /// </summary>
    private sealed class AppInstance : IDisposable
    {
        private readonly ServiceProvider _root;

        public AppInstance(string connectionString, ServerVersion version, string jwtKey)
        {
            var services = new ServiceCollection();
            services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
            services.AddMemoryCache();
            services.AddHttpContextAccessor();
            services.AddSingleton(UrlEncoder.Default);
            services.AddSingleton<SecretProtector>(
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));
            services.AddDbContext<AppDbContext>(
                options => options.UseMySql(connectionString, version));
            services.AddScoped<PermissionService>();
            services.AddScoped<BranchScopeService>();
            services.AddScoped<AuditService>();
            services.AddScoped<StaffSessionAuthority>();
            services.AddScoped<UserService>(provider => new UserService(
                provider.GetRequiredService<AppDbContext>(),
                new PasswordService(),
                provider.GetRequiredService<AuditService>(),
                radius: null!,
                mikroTik: null!,
                provider.GetRequiredService<PermissionService>(),
                provider.GetRequiredService<BranchScopeService>(),
                NullLogger<UserService>.Instance));

            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters =
                        JwtService.ValidationParameters(jwtKey, JwtService.DefaultIssuer, JwtService.DefaultAudience);
                    options.Events = new JwtBearerEvents
                    {
                        OnTokenValidated = StaffSessionAuthority.GuardTokenValidatedAsync
                    };
                });

            _root = services.BuildServiceProvider();
        }

        public async Task<AuthenticateResult> AuthenticateAsync(string token)
        {
            using var scope = _root.CreateScope();
            var http = Request(scope, token);
            var authentication = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();
            return await authentication.AuthenticateAsync(http, JwtBearerDefaults.AuthenticationScheme);
        }

        /// <summary>
        /// البابُ بعدَ القناة: ما تُرجِعُهُ القناةُ يُوضَعُ في الطلبِ كما تفعلُ الوسيطات،
        /// ثم يُسألُ HasPermission. الردُّ الفارغُ معنَاهُ «مُرّ».
        /// </summary>
        public async Task<IActionResult> GateAsync(string token, params string[] codes)
        {
            using var scope = _root.CreateScope();
            var http = Request(scope, token);
            var authentication = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();
            var result = await authentication.AuthenticateAsync(http, JwtBearerDefaults.AuthenticationScheme);
            http.User = result.Succeeded ? result.Principal : new ClaimsPrincipal();

            var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());
            var filter = new AuthorizationFilterContext(actionContext, new List<IFilterMetadata>());
            await new HasPermissionAttribute(codes).OnAuthorizationAsync(filter);
            return filter.Result;
        }

        public async Task<bool> HasPermissionAsync(int userId, string code)
        {
            using var scope = _root.CreateScope();
            var permissions = scope.ServiceProvider.GetRequiredService<PermissionService>();
            return await permissions.HasAnyAsync(userId, code);
        }

        public async Task DemoteAsync(int userId, string role)
        {
            using var scope = _root.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserService>();
            var card = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .Users.AsNoTracking().FirstAsync(u => u.Id == userId);
            // البطاقةُ تُعادُ كما هي و الدورُ وحدَهُ يتبدّل: هكذا يرفعُ الموظّفُ شاشةُ
            // «تعديل موظّف» في الإنتاج، فلا يقيسُ الاختبارُ مساراً لا يسلكُهُ أحد.
            var updated = await users.Update(userId, new UpdateUserDto
            {
                FullName = card.FullName,
                Phone = card.Phone,
                Email = card.Email,
                Role = role,
                Status = card.Status,
                BranchId = card.BranchId ?? 0,
                BranchScope = card.BranchScope
            });
            Assert.NotNull(updated);
        }

        /// <summary>
        /// الإيقافُ مسارٌ آخرُ في البطاقةِ لا في الجدولِ: زرُّ «تعطيلُ الحسابِ» في الشاشةِ
        /// يمرُّ بخدمةِ الموظفينَ كما يمرُّ الخفضُ، فلا يُقاسُ هنا على كتابةٍ سِريّة.
        /// </summary>
        public async Task SuspendAsync(int userId)
        {
            using var scope = _root.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserService>();
            var card = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .Users.AsNoTracking().FirstAsync(u => u.Id == userId);
            var updated = await users.Update(userId, new UpdateUserDto
            {
                FullName = card.FullName,
                Phone = card.Phone,
                Email = card.Email,
                Role = card.Role,
                Status = "Inactive",
                BranchId = card.BranchId ?? 0,
                BranchScope = card.BranchScope
            });
            Assert.NotNull(updated);
        }

        /// <summary>
        /// الحذفُ من خدمةِ الموظفينَ نفسِها لا من جدولِها: ما يفعُلُهُ الزرُّ في الشاشةِ
        /// هو الذي يجبُ أن تُبطلَهُ القناة.
        /// </summary>
        public async Task<bool> DeleteAsync(int userId)
        {
            using var scope = _root.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<UserService>().Delete(userId);
        }

        public void Dispose() => _root.Dispose();

        private DefaultHttpContext Request(IServiceScope scope, string token)
        {
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers["Authorization"] = "Bearer " + token;
            return http;
        }
    }

    private AppInstance Instance() => new(_connectionString, _serverVersion, _jwtKey);

    private async Task<int> StaffAsync(string username, string role, string status = "Active", int? branchId = null)
    {
        await using var db = Context();
        var user = new User
        {
            Username = username,
            Password = "placeholder-not-a-real-hash",
            FullName = "موظفُ القياسِ " + username,
            Phone = "0900000000",
            Email = "",
            Role = role,
            Status = status,
            BranchId = branchId,
            BranchScope = branchId == null ? "All" : "Assigned",
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task<string> TokenAsync(int userId)
    {
        await using var db = Context();
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
        return new JwtService(Config()).GenerateToken(user);
    }

    private async Task DemoteAsync(int userId, string role)
    {
        using var instance = Instance();
        await instance.DemoteAsync(userId, role);
    }

    private async Task SuspendAsync(int userId)
    {
        using var instance = Instance();
        await instance.SuspendAsync(userId);
    }

    private async Task DeleteAsync(int userId)
    {
        using var instance = Instance();
        Assert.True(await instance.DeleteAsync(userId));
    }

    private async Task ForbidAsync(int userId, string code)
    {
        await using var db = Context();
        var permission = await db.Permissions.FirstAsync(p => p.Code == code);
        db.UserPermissions.Add(new UserPermission
        {
            UserId = userId,
            PermissionId = permission.Id,
            IsGranted = false
        });
        await db.SaveChangesAsync();
    }

    private static User Clone(User source, string username = null, string role = null, string status = null,
        int? branchId = null, string branchScope = null, DateTime? lastLogin = null) => new()
    {
        Username = username ?? source.Username,
        Role = role ?? source.Role,
        Status = status ?? source.Status,
        BranchId = branchId ?? source.BranchId,
        BranchScope = branchScope ?? source.BranchScope,
        LastLogin = lastLogin ?? source.LastLogin
    };

    private static string RepoFile(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Program.cs")))
            root = root.Parent;
        var candidate = Path.Combine(new[] { root?.FullName ?? "" }.Concat(parts).ToArray());
        if (!File.Exists(candidate)) throw new FileNotFoundException($"لم يُعثر على {candidate}");
        return candidate;
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: حارسُ الجلساتِ يُقاسُ على قاعدةٍ رميةٍ لا على ذاكرةٍ.";
        }
    }
}
