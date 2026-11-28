using System;
using System.Security.Cryptography;

namespace ISPSystem.Services
{
    public static class RandomPasswordService
    {
        /// <summary>
        /// كلمة مرور المشترك أرقامٌ عشوائية فقط — بلا حروف ولا رموز.
        ///
        /// السببٌ عمليٌّ لا ذوقي: الرقمُ يُقال في مكالمة، ويُملى على هاتفٍ في ميدان،
        /// ويُكتب في رسالة ترحيب؛ وخلطُ «O» بـ«0» أو «I» بـ«1» يحوّل التفعيل إلى شكوى
        /// دعم. ولأن الأرقام وحدها تُسقط فضاء المفاتيح إلى 10^n، الطولُ ثمانيٌّ (10^8)
        /// والمولّدُ تشفيرٌ لا Random المشترك بين الخيوط، والذي يعطي تسلسلاً قابلاً
        /// للتنبؤ حين تُستهلك قيمه في طلباتٍ متقاربة.
        /// </summary>
        public const int ClientPasswordLength = 8;

        public static string GenerateClientPassword() => GeneratePassword(ClientPasswordLength);

        public static string GeneratePassword(int length = ClientPasswordLength)
        {
            length = Math.Max(4, length);
            var password = new char[length];

            for (int i = 0; i < length; i++)
                password[i] = (char)('0' + RandomNumberGenerator.GetInt32(10));

            return new string(password);
        }

        public static string GenerateRandomMacAddress()
        {
            var random = new Random();
            var macBytes = new byte[6];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(macBytes);
            }
            macBytes[0] = (byte)((macBytes[0] & 0xFE) | 0x02);
            return string.Join(":", Array.ConvertAll(macBytes, b => b.ToString("X2")));
        }

        public static string GenerateRandomIpAddress(string subnet = "10.126.211.")
        {
            var random = new Random();
            var lastOctet = random.Next(2, 254);
            return $"{subnet}{lastOctet}";
        }
    }
}