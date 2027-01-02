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
using System.Security.Claims;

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
            private readonly TwoFactorService _twoFactor;
            private readonly LoginCaptchaService _captcha;
            private readonly ILogger<AuthController> _logger;

            public AuthController(AppDbContext context, JwtService jwt, PasswordService password,
                PermissionService permissions, AuditService audit, AuthSecurityService guard,
                TwoFactorService twoFactor, LoginCaptchaService captcha, ILogger<AuthController> logger)
            {
                _context = context;
                _jwt = jwt;
                _password = password;
                _permissions = permissions;
                _audit = audit;
                _guard = guard;
                _twoFactor = twoFactor;
                _captcha = captcha;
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

                // الحدُّ التصاعديُّ بالاسمِ (البندُ 4.6): من تعثّرَ ثلاثَ مرّاتٍ يُسألُ سؤالاً
                // حسابيًّا قبلَ أن تُقرَأَ كلمتُهُ، فالاسمُ المبحوثُ عنهُ لا العنوانُ هو
                // المعنيُّ — والجارُ على نفسِ IPٍ لا يُسألُ ولا يُقفلُ.
                var captchaGate = await CaptchaGateAsync("user", name, dto, gate);
                if (captchaGate != null) return captchaGate;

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

                // كلمةُ السرِّ صحّتْ: يُصفَّرُ عدّادُ التخمينِ هنا لا بعدَ الرمز، لأنَّ البابَ
                // الثاني يُحاسَبُ على عدّادٍ مستقلٍّ باسمِ الحسابِ («totp») — وإلا صارَ خطأٌ في
                // الجوالِ سبباً في قفلِ بابِ كلمةِ السرّ.
                await _guard.NoteSuccessAsync("user", user.Username);

                // البابُ الثاني اختياريٌّ لكلِّ حسابٍ (البند 4.5): لا ورقةَ رمزٍ لحسابٍ لم يطلبْهُ.
                if (await _twoFactor.IsEnabledAsync(user.Id))
                    return await RequireSecondFactorAsync(user);

                return await IssueStaffSessionAsync(user, "كلمةِ السرِّ وحدَها");
            }

            /// <summary>
            /// بوابةُ السؤالِ الحسابيِّ قبلَ كلمةِ السرِّ (البندُ 4.6): لا تُطلَبُ إلا بعدَ
            /// عثراتٍ على الاسمِ نفسِهِ، والجوابُ الخاطِئُ لا يُحتسبُ عثرةً في الكلمةِ ولا
            /// يُقرِّبُ من قفلِ الثمانِ — خطأٌ في صورةٍ ليس تخميناً لسرٍّ. تُعيدُ null حين
            /// يصحُّ النظرُ في الكلمةِ، وردّاً جاهزاً (400) مع ورقةٍ جديدةٍ حين يجبُ السؤالُ.
            /// لا منفذَ «امنحْ ورقةً» وحدَهُ: الورقةُ تخرجُ من داخلِ رفضِ الدخولِ، فلا باباً
            /// يسألُ علناً «هل هذا الاسمٌ موجودٌ؟» ولا لوحةَ نقاطِ زائدةٍ في Swagger.
            /// </summary>
            private async Task<IActionResult> CaptchaGateAsync(
                string accountType, string name, LoginDto dto, AuthSecurityService.LockState gate)
            {
                if (!_captcha.IsRequired(gate)) return null;

                var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
                var answered = !string.IsNullOrWhiteSpace(dto.CaptchaAnswer);

                if (answered && await _captcha.VerifyAsync(
                        dto.CaptchaId, dto.CaptchaAnswer, accountType, name, ip))
                    return null;

                var paper = await _captcha.IssueAsync(accountType, name, ip);

                // لا سؤالَ بلا ورقةٍ: عطبُ الكتابةِ لا يُغلقُ البابَ في وجهِ صاحبِهِ، وحدُّ
                // الثمانيِ عثراتٍ البائدُ وحدَهُ يبقى حاجزاً خلفَ الحارسِ الساقطِ.
                if (paper == null) return null;

                var tag = accountType == "client" ? "ClientLoginCaptcha" : "LoginCaptcha";
                await _audit.LogSecurity(answered ? tag + "Failed" : tag + "Required", "Denied",
                    answered
                        ? $"جوابٌ مرفوضٌ على تحديِ الدخولِ ({name}): الورقةُ مستهلَكةٌ أو بائتةٌ أو لا تُطابقُ الاسمَ — وعدّادُ كلمةِ السرِّ لم يزِدْ"
                        : $"تحديُّ الدخولِ مطلوبٌ لـ«{name}» بعدَ {gate.Attempts} عثرةً على هذا الاسمِ وحدَهُ",
                    "Auth", 0, asUsername: name);

                return BadRequest(ApiResponse<object>.Fail(
                    "أجبْ عن السؤالِ الظاهرِ أمامَكَ ثم أعدِ المحاولةَ.",
                    new
                    {
                        captchaRequired = true,
                        captchaId = paper.Id,
                        captcha = paper.Svg,
                        expiresInSeconds = paper.ExpiresInSeconds,
                        stage = answered ? "retry" : "asked"
                    }));
            }

            /// <summary>
            /// كلمةُ السرِّ خلفَنا والبابُ الثاني أمامَنا: ورقةُ طلبِ رمزٍ لا جلسة. لا «آخرُ
            /// دخولٍ» يُحدَّثُ ولا توكنُ يُصدَرُ حتى يُقرأَ الرمزُ — من هنا لا يبقى نصفُ
            /// مصادَقةٍ يتجوّلُ في النظامِ منتظراً من يسألُ «هل اكتملَ الدخول؟».
            /// </summary>
            private async Task<IActionResult> RequireSecondFactorAsync(User user)
            {
                var challenge = await _twoFactor.IssueChallengeAsync(user,
                    HttpContext.Connection.RemoteIpAddress?.ToString());

                return Ok(ApiResponse<object>.Ok(new
                {
                    twoFactorRequired = true,
                    method = "totp",
                    challenge = challenge.Token,
                    expiresInSeconds = challenge.ExpiresInSeconds,
                    message = "أدخلْ رمزَ التوثيقِ من تطبيقِ الجوال، أو رمزَ استرجاعٍ من عُهدتِك."
                }));
            }

            /// <summary>
            /// ختمُ الدخولِ للموظفين: مسارٌ واحدٌ يخرجُ من «كلمةُ سرٍّ فقط» ومن «كلمةُ سرٍّ
            /// ورمزٌ حيّ» معاً، لأنَّ جوابَينِ مختلفَينِ لرحلةٍ واحدةٍ يعني شاشةً تعرفُ أحدَهما.
            /// </summary>
            private async Task<IActionResult> IssueStaffSessionAsync(User user, string via)
            {
                // تحديث آخر تسجيل دخول
                user.LastLogin = DateTime.Now;
                await _context.SaveChangesAsync();

                await _audit.LogSecurity("Login", "Success",
                    $"دخول موظف: {user.Username} (الدور: {user.Role ?? "Employee"}) — بالبابِ {via}",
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

                // ⚠️ تعديل: إرجاع الرد بصيغة ApiResponse الموحدة حتى لا تنهار واجهة الإدارة
                return Ok(ApiResponse<object>.Ok(new
                {
                    token,
                    twoFactorRequired = false,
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

                // وبوابةُ العميلِ نفسُ الحدِّ بنفسِ القاعدةِ: الاسمُ مفتاحٌ، والعنوانُ لا
                // يُعاقِبُ جاراً، وعدّادُ «client» مستقلٌّ عن عدّادِ الموظفينِ.
                var captchaGate = await CaptchaGateAsync("client", name, dto, gate);
                if (captchaGate != null) return captchaGate;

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

            // البابُ الثاني للموظفين (البند 4.5): اختياريٌّ لكلِّ حسابٍ، لا فرضَ ولا شاشةَ
            // إجبار. رمزٌ من تطبيقِ الجوالِ وعشرةُ رموزِ استرجاعٍ تُرى مرةً واحدة.

            /// <summary>
            /// إتمامُ دخولٍ توقّفَ عندَ الرمز: ورقةُ الطلبِ هي وحدها البرهانُ على أنَّ كلمةَ
            /// السرِّ صحّتْ، فهي لا توكنُ جلسةٍ ولا تُقبَلُ على أيِّ منفذٍ آخر. AllowAnonymous
            /// عمدًا: الجلسةُ لم تُصدَرْ بعد، ومنعُ المجهولِ هنا يعني منعَ الدخولِ نفسِه.
            /// </summary>
            [HttpPost("2fa/verify")]
            [AllowAnonymous]
            public async Task<IActionResult> VerifyTwoFactor([FromBody] TwoFactorVerifyDto dto)
            {
                if (dto == null || string.IsNullOrWhiteSpace(dto.Challenge))
                    return Unauthorized(ApiResponse<string>.Fail("ورقةُ طلبِ الرمزِ غيرُ صالحة — أعدِ تسجيلَ الدخول."));

                var result = await _twoFactor.VerifyAsync(dto.Challenge, dto.Code,
                    HttpContext.Connection.RemoteIpAddress?.ToString());

                if (!result.Accepted)
                    return Unauthorized(ApiResponse<string>.Fail(result.Message));

                // الصفُّ متتبَّعٌ من نفسِ AppDbContext المرفوعِ لكلِّ طلب، فتحديثُ «آخرِ
                // دخولٍ» داخل IssueStaffSessionAsync يكتبُ على النسخةِ الحيّةِ لا على نسخةٍ ميتة.
                return await IssueStaffSessionAsync(result.User,
                    result.Method == "recovery" ? "السرِّ ورمزِ استرجاع" : "السرِّ ورمزِ توثيق");
            }

            [HttpGet("2fa/status")]
            [Authorize]
            public async Task<IActionResult> TwoFactorStatus()
            {
                var user = await StaffUserAsync();
                if (user == null) return Unauthorized(ApiResponse<string>.Fail(StaffSessionUnread));

                var status = await _twoFactor.StatusAsync(user.Id);
                return Ok(ApiResponse<TwoFactorService.Status>.Ok(status));
            }

            /// <summary>
            /// خطوةٌ أولى: سرٌّ معلَّقٌ لا يفتحُ باباً. QRُ الرابطُ ونصُّهُ يظهرانِ هنا مرةً
            /// واحدةً فقط، ولا يُخزَّنانِ في سجلٍّ — ومن أضاعَ الشاشةَ يبدأُ من جديد.
            /// </summary>
            [HttpPost("2fa/setup")]
            [Authorize]
            public async Task<IActionResult> StartTwoFactorSetup()
            {
                var user = await StaffUserAsync();
                if (user == null) return Unauthorized(ApiResponse<string>.Fail(StaffSessionUnread));

                var result = await _twoFactor.StartSetupAsync(user,
                    HttpContext.Connection.RemoteIpAddress?.ToString());
                if (!result.Ok) return BadRequest(ApiResponse<string>.Fail(result.Message));

                return Ok(ApiResponse<object>.Ok(new
                {
                    secret = result.Secret,
                    uri = result.Uri,
                    issuer = _twoFactor.Issuer,
                    message = "امسحْ الرمزَ بتطبيقِ المصادقةِ ثم أكّدْ برمزٍ حيّ: لا يُفعَّلُ البابُ الثاني قبلَ أن يُبرهِنَ صاحبُهُ أنهُ يستطيعُ فتحَهُ."
                }));
            }

            [HttpPost("2fa/setup/confirm")]
            [Authorize]
            public async Task<IActionResult> ConfirmTwoFactorSetup([FromBody] TwoFactorCodeDto dto)
            {
                var user = await StaffUserAsync();
                if (user == null) return Unauthorized(ApiResponse<string>.Fail(StaffSessionUnread));

                var result = await _twoFactor.ConfirmSetupAsync(user, dto?.Code,
                    HttpContext.Connection.RemoteIpAddress?.ToString());
                if (!result.Ok) return BadRequest(ApiResponse<string>.Fail(result.Message));

                // هذه هي الشاشةُ الوحيدةُ التي ترى فيها الرموزَ نصّاً: تُخبَّأُ بصماتُها
                // كما تُخبَّأُ كلماتُ السر، فلا سبيلَ إلى استخراجِها من القاعدةِ لاحقاً.
                return Ok(ApiResponse<object>.Ok(new
                {
                    codes = result.Codes,
                    recoveryRemaining = result.RecoveryRemaining,
                    message = result.Message
                }));
            }

            /// <summary>
            /// نزعُ البابِ الثاني يحتاجُ برهاناً من الجوالِ أو رمزَ استرجاع: توكنٌ مسروقٌ
            /// وحدَهُ لا يهدمُ باباً ثانياً.
            /// </summary>
            [HttpPost("2fa/disable")]
            [Authorize]
            public async Task<IActionResult> DisableTwoFactor([FromBody] TwoFactorCodeDto dto)
            {
                var user = await StaffUserAsync();
                if (user == null) return Unauthorized(ApiResponse<string>.Fail(StaffSessionUnread));

                var result = await _twoFactor.DisableAsync(user, dto?.Code,
                    HttpContext.Connection.RemoteIpAddress?.ToString());
                return result.Ok
                    ? Ok(ApiResponse<string>.Ok(result.Message))
                    : BadRequest(ApiResponse<string>.Fail(result.Message));
            }

            [HttpPost("2fa/recovery/reset")]
            [Authorize]
            public async Task<IActionResult> ResetTwoFactorRecovery([FromBody] TwoFactorCodeDto dto)
            {
                var user = await StaffUserAsync();
                if (user == null) return Unauthorized(ApiResponse<string>.Fail(StaffSessionUnread));

                var result = await _twoFactor.RegenerateRecoveryAsync(user, dto?.Code,
                    HttpContext.Connection.RemoteIpAddress?.ToString());
                if (!result.Ok) return BadRequest(ApiResponse<string>.Fail(result.Message));

                return Ok(ApiResponse<object>.Ok(new
                {
                    codes = result.Codes,
                    recoveryRemaining = result.RecoveryRemaining,
                    message = result.Message
                }));
            }

            private const string StaffSessionUnread =
                "لم تُقرأْ هويّةُ صاحبِ الجلسةِ — أعدِ تسجيلَ الدخولِ ثم حاول.";

            /// <summary>
            /// صاحبُ الجلسةِ الحاليّ من الموظفين: لا منفذَ هنا يقبلُ مُعرِّفاً من الجسم، وإلا
            /// صارَ على كلِّ شاشةِ تفعيلٍ أن تسألَ «أوَهذا حسابي؟». فحصُ «Type» ليسَ زينة:
            /// توكنُ بوابةِ العميلِ يحملُ NameIdentifier هو الآخر، ومفتاحُ «employee» يمنعُ
            /// أن يثبّتَ عميلٌ باباً ثانياً على حسابِ موظفٍ برقمِهِ.
            /// </summary>
            private async Task<User> StaffUserAsync()
            {
                var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!int.TryParse(raw, out var id) || id <= 0) return null;
                if (!string.Equals(User.FindFirstValue("Type"), "employee", StringComparison.OrdinalIgnoreCase))
                    return null;
                return await _context.Users.FirstOrDefaultAsync(u => u.Id == id);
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

            // التجهيزُ الأولُ «Admin» دائماً، وبعدهُ الدورُ قرارُ المديرِ — لكن برسمِ
            // الكتالوجِ وحدَهُ: «ADMIN» بالمخزَّنِ لا تُرضي «[Authorize(Roles=…)]» الحسّاسةَ
            // للحالِ فتحرمُ صاحبَها ما منحَها هو، و«SuperAdmin» صفٌّ بلا قالبٍ ولا بابٍ
            // يُفتحُ — بطاقةُ موظفٍ لا عملَ لها. المرفوضُ يُشهَدُ عليهِ باسمِ رافضِهِ من
            // التوكنِ لا باسمِ الحسابِ المطلوبِ: السؤالُ عن الكتابةِ لا عن صاحبِ البطاقةِ.
            var requestedRole = hasUsers ? (dto.Role ?? StaffRoles.Admin) : StaffRoles.Admin;
            if (!StaffRoles.TryCanonical(requestedRole, out var approvedRole))
            {
                await _audit.LogSecurity("RegisterRoleRejected", "Denied",
                    $"دورٌ خارجَ كتالوجِ الأدوارِ في طلبِ إنشاءِ مستخدمٍ: {StaffRoles.Quoted(requestedRole)}",
                    "Auth", 0);
                return BadRequest(ApiResponse<string>.Fail(
                    $"دورٌ غيرُ معتمدٍ: {StaffRoles.Quoted(requestedRole)} — الأدوارُ المعتمدةُ: " +
                    string.Join(" / ", StaffRoles.Catalog)));
            }

            // 2. إنشاء كائن المستخدم الجديد
            var newUser = new User // افترضت أن اسم الموديل هو User
            {
                Username = dto.Username,
                FullName = dto.FullName,
                // التجهيز الأول دائماً Admin؛ بعدها الدور قراري كما يرسله المدير
                Role = approvedRole,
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

        // 🔒 إعادة تعيين كلمة مرور الزبون: بلا هذا الحاجز أي أحد يولّد كلمة مرور
        // لأي اسم مستخدم ويقرأها من الرد، فيستحوذ على حسابات بوابة العملاء.
        // م٨ من #422: كانَ نصَّ «Admin» وحدَهُ، فرمزُهُ «clients.password.override»
        // لا قالبَ لهُ — ولا يُجمَعُ معَ «issue» بيدِ النافذةِ ولا معَ «reset» بيدِ
        // الدعمِ، لأنَّ كلَّ واحدٍ منهُما يفتحُ يدينْ لم تسمِّهما هذهِ القائمةُ قطُّ.
        [HttpPost("reset-password")]
        [Authorize(Policy = "Staff")]
        [HasPermission("clients.password.override")]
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