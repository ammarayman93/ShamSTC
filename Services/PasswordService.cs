using BCrypt.Net;
using System;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using BCryptNet = BCrypt.Net.BCrypt;

namespace ISPSystem.Services
{
    public class PasswordService
    {
        private readonly ILogger<PasswordService> _logger;

        public PasswordService(ILogger<PasswordService> logger = null)
        {
            _logger = logger ?? NullLogger<PasswordService>.Instance;
        }

        public string Hash(string password)
        {
            if (string.IsNullOrEmpty(password))
                throw new ArgumentException("Password cannot be empty");
            return BCryptNet.HashPassword(password);
        }

        public bool Verify(string password, string hash)
        {
            if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(hash))
                return false;

            try
            {
                return BCryptNet.Verify(password, hash);
            }
            catch (Exception ex)
            {
                // «خطأٌ في كلمةِ المرور» هنا كذبةٌ مرتانِ: البطاقةُ في القاعدةِ مكسورةٌ
                // لا أنَّ صاحبَها أخطأَ، والعدّادُ يُثقَلُ بذنبٍ ليسَ ذنبَهُ فيُقفلُ
                // الحسابُ النظيفُ. السجلُّ يسمّي البطاقةَ المكسورةَ ليراها أحدٌ.
                _logger.LogWarning(ex,
                    "بصمةُ كلمةِ المرورِ لا تُقرأُ (هشٌّ تالفٌ في القاعدةِ؟) — رُفِضَ الدخولُ وقد لا يكونُ الخطأُ من صاحبِ الحسابِ.");
                return false;
            }
        }
    }
}
