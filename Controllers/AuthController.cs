    using Microsoft.AspNetCore.Mvc;
    using ISPSystem.Data;
    using ISPSystem.DTOs;
    using ISPSystem.Services;
    using Microsoft.EntityFrameworkCore;
    using ISPSystem.Helpers;
    using System.Threading.Tasks;
    using System;
using System.Linq;
using System.Collections.Generic;
using ISPSystem.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

    namespace ISPSystem.Controllers
    {
        [ApiController]
        [Route("api/auth")]
        public class AuthController : ControllerBase
        {
            private readonly AppDbContext _context;
            private readonly JwtService _jwt;
            private readonly PasswordService _password;
            private readonly PermissionService _permissions;
            private readonly AuditService _audit;
            private readonly AuthSecurityService _guard;
            private readonly ILogger<AuthController> _logger;

            public AuthController(AppDbContext context, JwtService jwt, PasswordService password,
                PermissionService permissions, AuditService audit, AuthSecurityService guard,
                ILogger<AuthController> logger)
            {
                _context = context;
                _jwt = jwt;
                _password = password;
                _permissions = permissions;
                _audit = audit;
                _guard = guard;
                _logger = logger;
            }

            // 🏢 تسجيل دخول الموظفين (User)
            [HttpPost("login")]
            [AllowAnonymous]
            public async Task<IActionResult> Login([FromBody] LoginDto dto)
            {
                if (dto == null || string.IsNullOrEmpty(dto.Username) || string.IsNullOrEmpty(dto.Password))
                    return BadRequest(ApiResponse<string>.Fail("اسم المستخدم وكلمة المرور مطلوبان"));

                var name = dto.Username.Trim();

                // القفل قبل التحقّق: من قُفل بابُه لا تُختبر كلمة سرّه مرةً بعد مرة،
                // والقفل زائلٌ بنفسه فلا تُمطّره المحاولات التي تليه.
                var gate = await _guard.StateAsync("user", name);
                if (gate.Locked)
                {
                    await _audit.LogSecurity("LoginLocked", "Denied",
                        $"دخولٌ على حساب موظف مقفل: {name} — {gate.Attempts} محاولة سابقة، " +
                        $"ويتبقى {gate.MinutesLeft} دقيقة", "Auth", 0, asUsername: name);
                    return Unauthorized(ApiResponse<string>.Fail(
                        $"الحساب مقفل مؤقتاً بعد محاولات خاطئة متكررة — أعد المحاولة بعد " +
                        $"{gate.MinutesLeft} دقيقة أو راجع الإدارة"));
                }

                // البحث في جدول Users (الموظفين)
                var user = await _context.Users
                    .FirstOrDefaultAsync(x => x.Username == dto.Username);

                if (user == null || !_password.Verify(dto.Password, user.Password))
                {
                    // أهم حدث أمني في النظام لم يكن يُسجَّل إطلاقاً: التخمين على حسابات الموظفين
                    var after = await _guard.NoteFailureAsync("user", name,
                        HttpContext.Connection.RemoteIpAddress?.ToString());
                    if (after.JustLocked)
                        await _audit.LogSecurity("AccountLocked", "Denied",
                            $"قفلٌ مؤقّت لحساب موظف بعد {after.Attempts} محاولة فاشلة: {name}",
                            "Auth", 0, asUsername: name);
                    await _audit.LogSecurity("LoginFailed", "Failed",
                        $"محاولة دخول فاشلة باسم موظف: {name} — المحاولة {after.Attempts} من " +
                        $"{AuthSecurityService.MaxFailures}", "Auth", 0, asUsername: name);
                    return Unauthorized(ApiResponse<string>.Fail("اسم المستخدم أو كلمة المرور غير صحيحة"));
                }

                if (user.Status != "Active")
                {
                    await _audit.LogSecurity("LoginBlocked", "Denied",
                        $"دخول مرفوض لحساب موقوف: {user.Username} (الحالة: {user.Status})",
                        "Auth", 0, asUsername: user.Username);
                    return Unauthorized(ApiResponse<string>.Fail("الحساب موقوف — راجع الإدارة"));
                }

                // تحديث آخر تسجيل دخول
                user.LastLogin = DateTime.Now;
                await _context.SaveChangesAsync();
                await _guard.NoteSuccessAsync("user", user.Username);

                await _audit.LogSecurity("Login", "Success",
                    $"دخول موظف: {user.Username} (الدور: {user.Role ?? "Employee"})",
                    "Auth", 0, asUsername: user.Username);

                var token = _jwt.GenerateToken(user);

                // الصلاحيات اختيارية — لا تمنع تسجيل الدخول إن لم تُنشأ الجداول بعد
                var permCodes = new List<string>();
                bool permissionsRead = true;
                try
                {
                    var set = await _permissions.GetEffectivePermissionsAsync(user.Id);
                    permCodes = set.OrderBy(c => c).ToList();
                }
                catch (Exception perEx)
                {
                    // القائمةُ الفارغةُ هنا ليستْ «لا صلاحيَ له» بل «لم تُقرَأْ»:
                    // غيرُ المديرِ الذي دخلَ وهي فارغةٌ يرى شاشةً بلا قوائمَ، فيظنُّ
                    // أنَّ حسابَهُ نُزِعَتْ صلاحياتُهُ. الفرقُ بينهما في السجلِّ لا في اللوحةِ.
                    permissionsRead = false;
                    _logger.LogWarning(perEx, "دخولُ الموظفِ {User}: لم تُقرَأْ صلاحياتُهُ — القائمةُ فارغةٌ لأنَّها لم تُسألْ، لا لأنَّ لا شيءَ له.", user.Username);
                }

                // حفظ الـ Token داخل الكوكيز لأمان الموظفين
                Response.Cookies.Append("token", token, new CookieOptions
                {
                    HttpOnly = true,
                    Secure = Request.IsHttps,
                    SameSite = SameSiteMode.Lax,
                    // نفس عمر التوكن: ملف تعريفٌ يبقى أطول من التوقيع كان يُعيد إرسال
                    // توكناً ميتاً في كل طلب بدل أن يُعيد المدير إلى الدخول.
                    Expires = DateTime.UtcNow.AddHours(_jwt.SessionHours)
                });

                // ⚠️ تعديل: إرجاع الرد بصيغةApiResponse الموحدة حتى لا تنهار واجهة الإدارة
                return Ok(ApiResponse<object>.Ok(new
                {
                    token,
                    user = new
                    {
                        id = user.Id,
                        username = user.Username,
                        role = user.Role ?? "Admin",
                        fullName = user.FullName,
                        type = "user",
                        isAdmin = PermissionService.IsAdminRole(user.Role),
                        permissions = permCodes,
                        permissionsRead = permissionsRead,
                    }
                }));
            }

            // 👥 تسجيل دخول العملاء (Client)
            [HttpPost("client/login")]
            [AllowAnonymous]
            public async Task<IActionResult> ClientLogin([FromBody] LoginDto dto)
            {
                if (dto == null || string.IsNullOrEmpty(dto.Username) || string.IsNullOrEmpty(dto.Password))
                    return BadRequest(ApiResponse<string>.Fail("اسم المستخدم وكلمة المرور مطلوبان"));

                // البحث في جدول Clients (الزبائن)
                var name = dto.Username.Trim();

                var gate = await _guard.StateAsync("client", name);
                if (gate.Locked)
                {
                    await _audit.LogSecurity("ClientLoginLocked", "Denied",
                        $"دخولٌ مقفول في بوابة العميل: {name} — {gate.Attempts} محاولة سابقة، " +
                        $"ويتبقى {gate.MinutesLeft} دقيقة", "Auth", 0, asUsername: name);
                    return Unauthorized(ApiResponse<string>.Fail(
                        $"الحساب مقفل مؤقتاً بعد محاولات خاطئة متكررة — أعد المحاولة بعد " +
                        $"{gate.MinutesLeft} دقيقة أو راجع الإدارة"));
                }

                var client = await _context.Clients
                    .FirstOrDefaultAsync(x => x.Username == dto.Username);

                if (client == null || !_password.Verify(dto.Password, client.Password))
                {
                    var after = await _guard.NoteFailureAsync("client", name,
                        HttpContext.Connection.RemoteIpAddress?.ToString());
                    if (after.JustLocked)
                        await _audit.LogSecurity("ClientAccountLocked", "Denied",
                            $"قفلٌ مؤقّت لحساب في بوابة العميل بعد {after.Attempts} محاولة فاشلة: {name}",
                            "Auth", 0, asUsername: name);
                    await _audit.LogSecurity("ClientLoginFailed", "Failed",
                        $"محاولة دخول فاشلة من بوابة العميل باسم: {name} — المحاولة {after.Attempts} من " +
                        $"{AuthSecurityService.MaxFailures}", "Auth", 0, asUsername: name);
                    return Unauthorized(ApiResponse<string>.Fail("اسم المستخدم أو كلمة المرور غير صحيحة"));
                }

                if (client.Status != "Active")
                {
                    await _audit.LogSecurity("ClientLoginBlocked", "Denied",
                        $"دخول بوابة العميل مرفوض لحساب غير نشط: {client.Username} (الحالة: {client.Status})",
                        "Auth", 0, asUsername: client.Username);
                    return Unauthorized(ApiResponse<string>.Fail("الحساب موقوف — راجع الإدارة"));
                }

                // تحديث آخر تسجيل دخول
                client.LastLogin = DateTime.Now;
                await _context.SaveChangesAsync();
                await _guard.NoteSuccessAsync("client", client.Username);

                await _audit.LogSecurity("ClientLogin", "Success",
                    $"دخول بوابة العميل: {client.Username}", "Auth", 0, asUsername: client.Username);

                var token = _jwt.GenerateToken(client);

                return Ok(ApiResponse<object>.Ok(new
                {
                    token,
                    user = new
                    {
                        id = client.Id,
                        username = client.Username,
                        role = "Client",
                        fullName = client.FullName,
                        type = "client"
                    }
                }));
            }

        [HttpPost("register")]
        [AllowAnonymous]
        public async Task<IActionResult> Register([FromBody] RegisterDto dto)
        {
            if (dto == null || string.IsNullOrEmpty(dto.Username) || string.IsNullOrEmpty(dto.Password))
                return BadRequest(ApiResponse<string>.Fail("اسم المستخدم وكلمة المرور مطلوبان"));

            // بلا هذا الحاجز أي أحد على الإنترنت ينشئ حساب Role=admin ويدخل النظام كاملاً.
            // الاستثناء الوحيد: أول مستخدم على قاعدة فاضية (تجهيز التركيب).
            var hasUsers = await _context.Users.AnyAsync();
            var callerIsAdmin = User.Identity?.IsAuthenticated == true && User.IsInRole("Admin");
            if (hasUsers && !callerIsAdmin)
            {
                await _audit.LogSecurity("RegisterBlocked", "Denied",
                    $"محاولة إنشاء مستخدم بلا صلاحية: {dto.Username}", "Auth", 0,
                    asUsername: dto.Username);
                return StatusCode(StatusCodes.Status403Forbidden,
                    ApiResponse<string>.Fail("إنشاء المستخدمين خلف دور Admin."));
            }

            // 1. التحقق من وجود المستخدم مسبقاً
            var exists = await _context.Users.AnyAsync(x => x.Username == dto.Username);
            if (exists)
                return BadRequest(ApiResponse<string>.Fail("اسم المستخدم موجود بالفعل"));

            // 2. إنشاء كائن المستخدم الجديد
            var newUser = new User // افترضت أن اسم الموديل هو User
            {
                Username = dto.Username,
                FullName = dto.FullName,
                // التجهيز الأول دائماً Admin؛ بعدها الدور قراري كما يرسله المدير
                Role = hasUsers ? (dto.Role ?? "Admin") : "Admin",
                Status = "Active",
                // 3. تشفير كلمة المرور باستخدام الخدمة المتوفرة لديك
                Password = _password.Hash(dto.Password)
            };

            // 4. الحفظ في قاعدة البيانات
            _context.Users.Add(newUser);
            await _context.SaveChangesAsync();

            // أول مستخدمٍ يُنشأ هنا بعد الإقلاع (SeedData لم يكن يعرفه وقت البذر)،
            // فبلا هذا السطر يبقى المالك بلا جيبِ عهدةٍ حتى إعادة التشغيل.
            await ISPSystem.Services.CustodyBoxes.EnsureForUserAsync(_context, newUser);

            await _audit.LogSecurity("UserRegistered", "Success",
                $"إنشاء مستخدم: {newUser.Username} بدور {newUser.Role} — " +
                (hasUsers ? "بواسطة مدير مسجّل" : "تجهيز أول مستخدم على قاعدة فاضية"));

            return Ok(ApiResponse<string>.Ok("User registered successfully"));
        }

        // 🔒 إعادة تعيين كلمة مرور الزبون — خلف Admin: بلا هذا السطر أي أحد يولّد كلمة مرور
        // لأي اسم مستخدم ويقرأها من الرد، فيستحوذ على حسابات بوابة العملاء.
        [HttpPost("reset-password")]
        [Authorize(Roles = "Admin")]
            public async Task<IActionResult> ResetPassword([FromBody] string username)
            {
                if (string.IsNullOrEmpty(username))
                    return BadRequest(ApiResponse<string>.Fail("اسم المستخدم مطلوب"));

                var client = await _context.Clients.FirstOrDefaultAsync(x => x.Username == username);

                if (client == null)
                    return NotFound(ApiResponse<string>.Fail("المستخدم غير موجود"));

                // المسار الوحيد لتبديل كلمة زبون: البوابة وRADIUS معاً وسجلٌ باسم الفاعل.
                // كان هذا المنفذ يكتفي بالهاش، فيبقى الزبون بكلمتين — إحداهما تفتح البوابة
                // والأخرى تفتح جلسة الإنترنت.
                var reset = await _guard.ResetClientPasswordAsync(client.Id, "/api/auth/reset-password");
                if (reset == null)
                    return NotFound(ApiResponse<string>.Fail("المستخدم غير موجود"));

                return Ok(ApiResponse<object>.Ok(new
                {
                    username = reset.Username,
                    newPassword = reset.NewPassword,
                    radiusUpdated = reset.RadiusSynced,
                    wasLocked = reset.WasLocked,
                    clearedAttempts = reset.ClearedAttempts
                }));
            }
        }
    }