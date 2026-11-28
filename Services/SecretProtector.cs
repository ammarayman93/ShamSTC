using System;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// يشفّر أسرار الأجهزة (كلمات مرور SSH/API و RADIUS secret) قبل خزنها في قاعدة البيانات،
    /// ويتحمّل الصفوف القديمة المكتوبة بنص صريح حتى تُستبدل.
    /// البادئة dp:v1: هي ما يميّن القيمة المشفّرة عن القيمة القديمة.
    /// </summary>
    public class SecretProtector
    {
        public const string Prefix = "dp:v1:";

        private readonly IDataProtector _protector;
        private readonly ILogger<SecretProtector> _logger;

        public SecretProtector(IDataProtectionProvider provider, ILogger<SecretProtector> logger)
        {
            _protector = provider.CreateProtector("ISPSystem.DeviceSecrets.v1");
            _logger = logger;
        }

        public string Protect(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            if (value.StartsWith(Prefix)) return value;

            return Prefix + _protector.Protect(value);
        }

        public string Unprotect(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            if (!value.StartsWith(Prefix)) return value;

            try
            {
                return _protector.Unprotect(value.Substring(Prefix.Length));
            }
            catch (CryptographicException ex)
            {
                // مفتاح الحزمة ضاع (مسح مجلد DataProtection أو نقل الحاوية لجهاز آخر).
                // لا يوجد تفكيك — يجب إعادة إدخال كلمة مرور الجهاز من لوحة السيرفرات.
                _logger.LogError(ex,
                    "فشل فك تشفير سرّ جهاز: مفتاح Data Protection تغيّر أو ضاع. أعد إدخال كلمة المرور من صفحة السيرفرات.");
                return string.Empty;
            }
        }
    }
}
