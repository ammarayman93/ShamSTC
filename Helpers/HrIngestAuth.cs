using System;
using System.Security.Cryptography;
using System.Text;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// مفتاحُ استقبالِ بصماتِ الأجهزة: عاملُ السحب آلةٌ لا موظفٌ، فلا توكنَ جلسةٍ
    /// له. المقارنةُ على هاشٍ ثابتِ الطول كي لا يفرقَ زمنُ الردِّ بين مفتاحٍ يبدأ
    /// صحيحاً وآخرَ لا يشبهُه، والمفتاحُ القصيرُ يُعدُّ غياباً لا مفعولاً.
    /// </summary>
    public static class HrIngestAuth
    {
        public const string HeaderName = "X-Hr-Ingest-Key";
        public const int MinimumLength = 32;

        public static bool IsConfigured(string configuredKey) =>
            !string.IsNullOrWhiteSpace(configuredKey) && configuredKey.Trim().Length >= MinimumLength;

        public static bool Matches(string configuredKey, string providedKey)
        {
            if (!IsConfigured(configuredKey) || string.IsNullOrWhiteSpace(providedKey))
                return false;

            var expected = SHA256.HashData(Encoding.UTF8.GetBytes(configuredKey.Trim()));
            var actual = SHA256.HashData(Encoding.UTF8.GetBytes(providedKey.Trim()));
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
    }
}
