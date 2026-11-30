using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace ISPSystem.Services
{
    /// <summary>
    /// يسجّل راوترات MikroTik في جدول nas داخل قاعدة RADIUS، بالسرّ الخاص بكل جهاز.
    ///
    /// الجدول يُقرأ اليوم في موضعين: لوحة الجلسات الحيّة تسمّي به الراوتر، و
    /// FreeRADIUS نفسه إن فُعّلت read_clients=yes فيصبح مصدر الحقيقة للعملاء بدل
    /// clients.conf — عندئذٍ فقط يصير للسرّ الفردي معنى عند المصادقة.
    ///
    /// لا يُكتب أي شيء إن كانت قاعدة RADIUS غير مضبوطة: التطبيق يعمل فوق قاعدة
    /// واحدة في وضع التطوير، والفشل الصامت أفضل من حذف سجلٍ لا نملكه.
    /// </summary>
    public class RadiusNasRegistry
    {
        private readonly string _connectionString;
        private readonly string _globalSecret;
        private readonly ILogger<RadiusNasRegistry> _logger;

        /// <summary>لا يُبلَّغ عن تعارض السرّين إلا مرة واحدة لكل راوتر في عمر العملية.</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _warned
            = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public RadiusNasRegistry(IConfiguration config, ILogger<RadiusNasRegistry> logger)
        {
            _connectionString = RadiusService.ResolveConnectionString(config);
            _globalSecret = (config["RadiusServer:Secret"] ?? string.Empty).Trim();
            _logger = logger;
        }

        public bool IsConfigured => !string.IsNullOrWhiteSpace(_connectionString);

        /// <summary>
        /// نتيجة تسجيل راوتر في جدول nas. لا تحمل السرّ نفسه — تُكتفى بالإشارة إلى
        /// مصدره، فلوحة الإدارة تعرض أسماء لا مفاتيح.
        /// </summary>
        public class NasSyncResult
        {
            public bool Ok { get; set; }
            public string Error { get; set; }

            /// <summary>«جهاز» أو «عام»: من أين أُخذ السرّ المكتوب في nas.</summary>
            public string SecretFrom { get; set; }

            /// <summary>سرّ هذا الجهاز لا يساوي السرّ العام المكتوب في clients.conf.</summary>
            public bool DiffersFromGlobal { get; set; }

            public static NasSyncResult Fail(string error) => new NasSyncResult { Ok = false, Error = error };
        }

        /// <summary>
        /// يُدخل الراوتر أو يحدّث سجله. لا تُلحق الكتابة ضرراً بحفظ السيرفر: الفشل
        /// يرجع رسالةً تُسجَّل وتظهر في نتيجة المزامنة، لا استثناءً يقطع الطلب.
        /// </summary>
        public async Task<NasSyncResult> UpsertAsync(string host, string name, string secret,
            string description, int apiPort)
        {
            var nasname = Cut((host ?? string.Empty).Trim(), 128);
            if (string.IsNullOrWhiteSpace(nasname))
                return NasSyncResult.Fail("لا عنوان وصول للراوتر");
            if (!IsConfigured)
                return NasSyncResult.Fail("قاعدة RADIUS غير مضبوطة (RadiusConnection/DefaultConnection فارغتان)");

            var perDevice = (secret ?? string.Empty).Trim();
            var effective = perDevice.Length > 0 ? perDevice : _globalSecret;
            if (effective.Length == 0)
                return NasSyncResult.Fail("لا سرّ RADIUS لهذا الراوتر ولا سرّ عام (RadiusServer:Secret) — اكتب أحدهما");
            if (effective.Length > 60)
                return NasSyncResult.Fail("سر RADIUS يتجاوز 60 محرفاً المسموح بها في جدول nas");

            var differs = perDevice.Length > 0 && _globalSecret.Length > 0
                && !string.Equals(perDevice, _globalSecret, StringComparison.Ordinal);
            if (differs && _warned.TryAdd(nasname, true))
            {
                // read_clients=no عندنا، فالعملاء يأتون من clients.conf بسرٍّ واحد.
                // اختلاف السرّ الفردي يعني أن راوتر هذا الفرع سيُرفض رغم أن اللوحة خضراء.
                _logger.LogWarning(
                    "سرّ RADIUS للراوتر {Host} ({Name}) يختلف عن السرّ العام في clients.conf: "
                    + "إما أن يُفعَّل قراءة العملاء من جدول nas (read_clients=yes) ليُعمل بهذا السرّ، "
                    + "وإلا فالراوتر سيرفض طلباته ويجب توحيدهما.", nasname, name);
            }

            // عمود ports في مخطط FreeRADIUS مؤشر إلى جدول ports التاريخي، لا منفذ API؛
            // كتابته رقماً يُربك الصيانة لاحقاً، فيُذكر المنفذ في الوصف وحسب.
            var fullDescription = Cut($"{description} (API:{apiPort})", 200);

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                await using (var update = new MySqlCommand(
                    @"UPDATE nas SET shortname=@name, type='mikrotik', secret=@secret, description=@desc
                      WHERE nasname=@host", conn))
                {
                    update.Parameters.AddWithValue("@name", Cut(name, 32));
                    update.Parameters.AddWithValue("@secret", Cut(effective, 60));
                    update.Parameters.AddWithValue("@desc", fullDescription);
                    update.Parameters.AddWithValue("@host", nasname);
                    if (await update.ExecuteNonQueryAsync() > 0)
                        return Done(perDevice, differs);
                }

                await using (var insert = new MySqlCommand(
                    @"INSERT INTO nas (nasname, shortname, type, secret, description)
                      VALUES (@host, @name, 'mikrotik', @secret, @desc)", conn))
                {
                    insert.Parameters.AddWithValue("@host", nasname);
                    insert.Parameters.AddWithValue("@name", Cut(name, 32));
                    insert.Parameters.AddWithValue("@secret", Cut(effective, 60));
                    insert.Parameters.AddWithValue("@desc", fullDescription);
                    await insert.ExecuteNonQueryAsync();
                }
                return Done(perDevice, differs);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "فشل تسجيل {Host} في جدول nas", nasname);
                return NasSyncResult.Fail("تعذّر تسجيل الراوتر في جدول nas — راجع اتصال قاعدة RADIUS وسجل الخادم");
            }
        }

        private static NasSyncResult Done(string perDevice, bool differs) => new NasSyncResult
        {
            Ok = true,
            DiffersFromGlobal = differs,
            SecretFrom = perDevice.Length > 0 ? "جهاز" : "عام"
        };

        /// <summary>حذف سجل الراوتر بعد تغيير عنوانه أو إزالته من اللوحة.</summary>
        public async Task<NasSyncResult> RemoveAsync(string host)
        {
            var nasname = Cut((host ?? string.Empty).Trim(), 128);
            if (string.IsNullOrWhiteSpace(nasname)) return new NasSyncResult { Ok = true };
            if (!IsConfigured) return NasSyncResult.Fail("قاعدة RADIUS غير مضبوطة");

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand("DELETE FROM nas WHERE nasname=@host", conn);
                cmd.Parameters.AddWithValue("@host", nasname);
                await cmd.ExecuteNonQueryAsync();
                return new NasSyncResult { Ok = true };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "فشل حذف {Host} من جدول nas", nasname);
                return NasSyncResult.Fail("تعذّر حذف الراوتر من جدول nas — راجع اتصال قاعدة RADIUS وسجل الخادم");
            }
        }

        private static string Cut(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Length <= max ? value : value.Substring(0, max);
        }
    }
}
