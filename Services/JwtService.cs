using System;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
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

        // للموظفين (User)
        public string GenerateToken(User user)
        {
            var key = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(_config["Jwt:Key"])
            );

            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var claims = new[]
            {
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Role, user.Role ?? "Employee"),
                new Claim("FullName", user.FullName ?? ""),
                new Claim("Type", "employee")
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