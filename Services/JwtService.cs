using System;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Configuration;
using ISPSystem.Models;

namespace ISPSystem.Services
{
    public class JwtService
    {
        private readonly IConfiguration _config;

        // لا قانونٌ للتوقيعٍ وقانونٌ للإرسال: الافتراضيّان في Startup.cs (تحقّق) هما
        // نفسهما ما يُكتب في التوكن. لو اختلفا أصدرَ التطبيقُ توكناتٍ لا يقبلها هو،
        // فكلُّ دخولٍ ينجح وكلُّ شاشةٍ بعده تقول 401 بلا سببٍ يسمعه أحد.
        public const string DefaultIssuer = "ISPSystem";
        public const string DefaultAudience = "ISPClients";

        public static string ResolveIssuer(string configured) =>
            string.IsNullOrWhiteSpace(configured) ? DefaultIssuer : configured;

        public static string ResolveAudience(string configured) =>
            string.IsNullOrWhiteSpace(configured) ? DefaultAudience : configured;

        public JwtService(IConfiguration config)
        {
            _config = config;
        }

        private string Issuer => ResolveIssuer(_config["Jwt:Issuer"]);
        private string Audience => ResolveAudience(_config["Jwt:Audience"]);

        // عمر الجلسة رقمٌ واحد من الإعدادات: كان التوكن خمس ساعات وملف تعريف الموظف
        // ثمانيَ، فلا يعرف أحدٌ متى يسقط الدخول فعلياً ولا كم يبقى مفتوحاً.
        public int SessionHours
        {
            get
            {
                var raw = _config["Jwt:SessionHours"];
                return int.TryParse(raw, out var hours) && hours > 0 && hours <= 72 ? hours : 5;
            }
        }

        // UtcNow لا Now: مُنشئ JwtSecurityToken يحوّل التاريخ إلى حقبةٍ بلا انتباهٍ
        // إلى منطقته، فـ Now على سيرفر UTC+3 يعني exp متأخرًا ثلاث ساعات عن المكتوب —
        // و ClockSkew مضبوط على صفر، فالخطأ يُطبَّق كما هو.
        private DateTime ExpiresAt => DateTime.UtcNow.AddHours(SessionHours);

        // ختمُ الجلسة: التوقيعُ يُثبتُ أنَّ الورقةَ صدرتْ من هذا النظام، ولا يقولُ كلمةً
        // واحدةً عن صاحبِها — فمن خرجَ من جدولِ الموظفينَ أو نُزِعَ دورُهُ يبقى توكنُهُ
        // موقّعاً صحيحاً حتى آخرِ دقيقةٍ من عُمرِه. الختمُ بصمةٌ على صفِّ الموظفِ الحيِّ،
        // يقرؤُها الحارسُ في كلِّ طلبٍ ويقارنُها، فتنقضيَ الجلسةُ عندَ أوَّلِ تغييرٍ في
        // بطاقةِ صاحبِها على أيِّ نسخةٍ من التطبيقٍ، لأنَّ الجدولَ واحدٌ مهما تعدَّدَتِ النسخ.
        public const string SessionStampClaim = "SessionStamp";

        /// <summary>
        /// البصمةُ تُحسَبُ من أعمدةِ بطاقةِ الوصولِ فقط: الاسمُ والدورُ والحالةُ والمركزُ
        /// ونطاقُه. «آخرُ دخولٍ» خارجُها عمداً: لو دخلَ الموظفُ من جوالِهِ أثناءَ عملِهِ
        /// على حاسوبِهِ لطردَهُ الثاني من نفسِهِ في كلِّ مرة.
        ///
        /// والدورُ يدخلُ ختماً برسمِ الكتالوجِ، لا كما كَتَبَتَهُ اليدُ: الورقةُ الموقَّعةُ
        /// اليومَ تحملُ «Signed» نفسَهُ، فلو حُسِبَتِ البصمةُ على رسمٍ آخرَ لردَّ الحارسُ
        /// بطاقةً لم تتغيَّرْ لأنَّ حرفاً من اسمِ دورِها كانَ كبيراً. الصفُّ المعتمدُ
        /// الرسمِ يُنتجُ البصمةَ ذاتِها التي كانَ يُنتجُها، فلا يُسحَبَ من الجلسةِ أحدٌ.
        /// </summary>
        public static string SessionStamp(string username, string role, string status,
            int? branchId, string branchScope)
        {
            var card = string.Join('\n',
                Bare(username),
                StaffRoles.Normalize(role),
                Bare(status),
                branchId?.ToString() ?? "-",
                Bare(branchScope));
            return Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(card)))
                [..12];
        }

        public static string SessionStamp(User user) => user == null
            ? ""
            : SessionStamp(user.Username, user.Role, user.Status, user.BranchId, user.BranchScope);

        private static string Bare(string value) => (value ?? "").Trim();

        /// <summary>
        /// المفتاحُ يُطلَبُ عندَ الإقلاعِ لا عندَ أوَّلِ طلب: بناؤهُ داخلَ إعدادِ القناةِ
        /// يتأخّرُ إلى لحظةِ التحقّق، فيقلعُ النظامُ راضياً عن نفسِهِ ثم يردُّ كلَّ دخولٍ
        /// بخطأٍ لا يشرحُهُ أحدٌ لمشغّلِه.
        /// </summary>
        public static void RequireSigningKey(string signingKey)
        {
            if (string.IsNullOrEmpty(signingKey))
            {
                throw new InvalidOperationException(
                    "Jwt:Key غير معرّف. ضع JWT_KEY في ملف .env (قيمة عشوائية 32+ حرفاً) — لا يوجد مفتاح افتراضي مضمّن.");
            }
            if (signingKey.Length < 32)
                throw new InvalidOperationException("Jwt:Key يجب أن يكون 32 حرفاً على الأقل.");
        }

        /// <summary>
        /// قانونُ التحقّقِ الواحد: من نسخَ المعاييرَ إلى مكانٍ ثانٍ اختلفَ أحدهما بصمتٍ،
        /// فتُصدِرُ المنصّةُ توكناتٍ لا تقبلُها شاشاتُها. حارسُ الجلساتِ يُركَّبُ عليها
        /// في الموضعينِ معاً: في الإقلاعِ وفي الاختبار.
        /// </summary>
        public static TokenValidationParameters ValidationParameters(string signingKey,
            string issuer, string audience)
        {
            RequireSigningKey(signingKey);

            return new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = ResolveIssuer(issuer),
                ValidAudience = ResolveAudience(audience),
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                ClockSkew = TimeSpan.Zero
            };
        }

        // للموظفين (User)
        public string GenerateToken(User user)
        {
            var key = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(_config["Jwt:Key"])
            );

            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            // الورقةُ تحملُ رسمَ الكتالوجِ لا رسمَ الكاتب: «[Authorize(Roles=…)]» و«IsInRole»
            // يقارنانِ الحرفَ حرفاً، فمن خُزِّنَ بدورٍ كُتِبَ «ADMIN» يملكُ صلاحياتِ المديرِ
            // ولا يقرَعُ بابَ المديرِ — التطبيعُ هنا يُطابِقُ الاسمَ الواحدَ في الموضعينِ
            // معاً، ولا يمنحُ صفةً لم تكن: فراغُ العمودِ يبقى فراغاً كما تُصدِرُهُ الشيفرةُ.
            var claims = new[]
            {
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Role, StaffRoles.Signed(user.Role)),
                new Claim("FullName", user.FullName ?? ""),
                new Claim("Type", "employee"),
                new Claim(SessionStampClaim, SessionStamp(user))
            };

            var token = new JwtSecurityToken(
                issuer: Issuer,
                audience: Audience,
                claims: claims,
                expires: ExpiresAt,
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        // للعملاء (Client)
        public string GenerateToken(Client client)
        {
            var key = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(_config["Jwt:Key"])
            );

            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var claims = new[]
            {
                new Claim(ClaimTypes.Name, client.Username),
                new Claim(ClaimTypes.NameIdentifier, client.Id.ToString()),
                new Claim(ClaimTypes.Role, "Client"),
                new Claim("FullName", client.FullName ?? ""),
                new Claim("Type", "client")
            };

            var token = new JwtSecurityToken(
                issuer: Issuer,
                audience: Audience,
                claims: claims,
                expires: ExpiresAt,
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(token);
        }
    }
}