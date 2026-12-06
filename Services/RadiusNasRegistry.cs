using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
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
        private readonly string[] _allowedClients;
        private readonly ILogger<RadiusNasRegistry> _logger;

        /// <summary>
        /// قائمةُ ما يسمعُ به clients.conf. لا قائمةَ تعني جهلَنا لا رفضَ الراديوس،
        /// فالحكمُ على السطرِ حينَها «لم يُقرأ» لا «ممنوع».
        /// </summary>
        public IReadOnlyList<string> AllowedClients => _allowedClients;

        /// <summary>
        /// هل يقرأ FreeRADIUS العملاءَ من جدول nas؟ لا في حُزمتنا، فالقرارُ في
        /// clients.conf وحدَها، وسطرٌ هنا لا يفتحُ باباً للراوتر.
        /// </summary>
        public bool ReadClientsFromNas { get; }

        /// <summary>لا يُبلَّغ عن تعارض السرّين إلا مرة واحدة لكل راوتر في عمر العملية.</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _warned
            = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public RadiusNasRegistry(IConfiguration config, ILogger<RadiusNasRegistry> logger)
        {
            _connectionString = RadiusService.ResolveConnectionString(config);
            _globalSecret = (config["RadiusServer:Secret"] ?? string.Empty).Trim();
            _allowedClients = (config["RadiusServer:AllowedClients"] ?? string.Empty)
                .Split(new[] { ' ', '\t', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
            ReadClientsFromNas = IsYes(config["RadiusServer:ReadClientsFromNas"]);
            _logger = logger;
        }

        private static bool IsYes(string value)
            => string.Equals((value ?? string.Empty).Trim(), "yes", StringComparison.OrdinalIgnoreCase)
            || string.Equals((value ?? string.Empty).Trim(), "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// هل يسمعُ clients.conf بهذا المضيف؟ null حينَ لا قائمةَ مضبوطة: لم نقرأْ،
        /// فليست الإجابةُ «لا».
        /// </summary>
        public bool? IsHostAllowed(string host)
        {
            if (_allowedClients.Length == 0) return null;
            var h = (host ?? string.Empty).Trim();
            if (h.Length == 0) return false;
            foreach (var entry in _allowedClients)
            {
                // بلا بادئةٍ مضيفٌ مفردٌ كما يولّدهُ entrypoint.sh، والمقارنةُ نصّيٌّ تكفيهِ
                if (!entry.Contains('/') && string.Equals(entry, h, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (entry.Contains('/') && InCidr(entry, h)) return true;
            }
            return false;
        }

        private static bool InCidr(string cidr, string host)
        {
            var parts = cidr.Split('/');
            if (parts.Length != 2) return false;
            if (!IPAddress.TryParse(parts[0], out var net)) return false;
            if (!IPAddress.TryParse(host, out var ip)) return false;
            if (net.AddressFamily != ip.AddressFamily) return false;
            if (!int.TryParse(parts[1], out var bits)) return false;
            var a = net.GetAddressBytes();
            var b = ip.GetAddressBytes();
            for (int i = 0; i < a.Length; i++)
            {
                int left = bits - i * 8;
                int mask = left >= 8 ? 0xFF : left <= 0 ? 0x00 : (0xFF << (8 - left)) & 0xFF;
                if ((a[i] & mask) != (b[i] & mask)) return false;
            }
            return true;
        }

        public bool IsConfigured => !string.IsNullOrWhiteSpace(_connectionString);

        /// <summary>بلا سرّ عام لا معنى لكلمة «عام»: لا سطرَ في nas يطابقه.</summary>
        public bool HasGlobalSecret => _globalSecret.Length > 0;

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

        /// <summary>
        /// سطرٌ من جدول nas كما يقرؤه الراديوس: لا قيمة السرّ، بل طولها ومصدرها.
        /// </summary>
        public class NasEntry
        {
            public int Id { get; set; }
            public string NasName { get; set; }
            public string ShortName { get; set; }
            public string Type { get; set; }
            public string Description { get; set; }
            public int SecretLength { get; set; }

            /// <summary>يطابق السرّ العام في clients.conf — المطابقةُ لا تُثبت صحة شيء.</summary>
            public bool SecretEqualsGlobal { get; set; }

            /// <summary>
            /// هل يسمع clients.conf بهذا العنوان؟ null تعني أن القائمة غير مضبوطة عندنا،
            /// وهي أصدقُ من «لا»: السطرُ مقبولٌ لا مرفوض.
            /// </summary>
            public bool? AllowedByClientsConf { get; set; }
        }

        /// <summary>
        /// قراءةُ الجدولِ كلِّه. null تعني «لم تُقرأْ» — قاعدةُ RADIUS غيرِ مضبوطةٍ أو
        /// الجدولُ مفقودٌ — والفراغُ يعني «لا راوترَ مسجَّلٌ عميلاً». الفرقُ بينهما هو ما
        /// يقرّرُ هل ينفعُ زرُّ التسجيلِ أم أن اتصالَ القاعدةِ هو المكسورُ.
        /// </summary>
        public async Task<List<NasEntry>> ListAsync()
        {
            if (!IsConfigured) return null;
            try
            {
                var rows = new List<NasEntry>();
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    @"SELECT id, nasname, IFNULL(shortname,''), IFNULL(type,''),
                             IFNULL(description,''), IFNULL(secret,'') FROM nas ORDER BY id", conn);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var secret = reader.GetString(5);
                    var nasname = reader.GetString(1).Trim();
                    rows.Add(new NasEntry
                    {
                        Id = reader.GetInt32(0),
                        NasName = nasname,
                        ShortName = reader.GetString(2),
                        Type = reader.GetString(3),
                        Description = reader.GetString(4),
                        SecretLength = secret.Length,
                        SecretEqualsGlobal = _globalSecret.Length > 0 && secret == _globalSecret,
                        AllowedByClientsConf = IsHostAllowed(nasname)
                    });
                }
                return rows;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "تعذّرت قراءة جدول nas");
                return null;
            }
        }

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

        /// <summary>
        /// نتيجةُ كتابةٍ يدويةٍ في الجدول. تحمل السطرَ قبلَها وبعدَها — بلا قيمةِ السرّ،
        /// اكتفاءً بطوله ومصدره — فما يُكتبُ في السجلِ أسماءٌ لا مفاتيح.
        /// </summary>
        public class NasWriteResult
        {
            public bool Ok { get; set; }
            public string Error { get; set; }
            public int Id { get; set; }
            public NasEntry Before { get; set; }
            public NasEntry After { get; set; }

            /// <summary>السطرُ الذي طُلبَ تعديلُه أو حذفُه لم يُوجد — للردِّ بـ 404 لا بـ 400.</summary>
            public bool Missing { get; set; }

            public static NasWriteResult Fail(string error) => new NasWriteResult { Ok = false, Error = error };

            public static NasWriteResult Gone(string error) => new NasWriteResult
            {
                Ok = false,
                Missing = true,
                Error = error
            };
        }

        /// <summary>سطرٌ واحدٌ بالمعرّف: null يعني لم يُقرأ أو لا وجودَ له.</summary>
        public async Task<NasEntry> FindAsync(int id)
        {
            if (id <= 0) return null;
            var rows = await ListAsync();
            return rows?.FirstOrDefault(r => r.Id == id);
        }

        /// <summary>
        /// إضافةُ سطرٍ بيدِ المشرف. عمودُ nasname فهرسٌ غيرُ فريدٍ في مخطط FreeRADIUS،
        /// فسطرانِ على عنوانٍ واحدٍ يقرؤ الراديوسُ أولَهما بصمتٍ؛ لذا يُفحصُ التكرارُ
        /// قبلَ الكتابةِ لا بعدَها.
        /// </summary>
        public async Task<NasWriteResult> AddAsync(string host, string shortName, string type,
            string secret, string description)
        {
            if (!IsConfigured) return NasWriteResult.Fail(NasUnavailable);

            var nasname = (host ?? string.Empty).Trim();
            if (nasname.Length == 0) return NasWriteResult.Fail("nasname مطلوب — هو العنوان الذي يراه الراديوس في الطلبات");
            var problem = CheckRow(nasname, shortName, type, secret, description);
            if (problem != null) return NasWriteResult.Fail(problem);

            var perDevice = (secret ?? string.Empty).Trim();
            var effective = perDevice.Length > 0 ? perDevice : _globalSecret;
            if (effective.Length == 0)
                return NasWriteResult.Fail("لا سرّ لهذا السطر ولا سرّ عام (RadiusServer:Secret) — اكتب أحدهما");

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                await using (var duplicate = new MySqlCommand(
                    "SELECT id FROM nas WHERE nasname=@host LIMIT 1", conn))
                {
                    duplicate.Parameters.AddWithValue("@host", nasname);
                    var found = await duplicate.ExecuteScalarAsync();
                    if (found != null)
                        return NasWriteResult.Fail(
                            $"العنوان مسجَّلٌ أصلاً في السطر رقم {found} — عدِّله بدل إضافة سطرٍ ثانٍ، "
                            + "فالراديوس يقرأ أولهما ولا يُبلِّغ عن الثاني");
                }

                await using (var insert = new MySqlCommand(
                    @"INSERT INTO nas (nasname, shortname, type, secret, description)
                      VALUES (@host, @name, @type, @secret, @desc)", conn))
                {
                    insert.Parameters.AddWithValue("@host", nasname);
                    insert.Parameters.AddWithValue("@name", (shortName ?? string.Empty).Trim());
                    insert.Parameters.AddWithValue("@type",
                        string.IsNullOrWhiteSpace(type) ? "mikrotik" : type.Trim());
                    insert.Parameters.AddWithValue("@secret", effective);
                    insert.Parameters.AddWithValue("@desc", (description ?? string.Empty).Trim());
                    await insert.ExecuteNonQueryAsync();

                    await using var last = new MySqlCommand("SELECT LAST_INSERT_ID()", conn);
                    var id = Convert.ToInt32(await last.ExecuteScalarAsync());
                    return new NasWriteResult { Ok = true, Id = id, After = await FindAsync(id) };
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "فشل إضافة {Host} إلى جدول nas", nasname);
                return NasWriteResult.Fail("تعذّرت الإضافة إلى جدول nas — راجع اتصال قاعدة RADIUS وسجل الخادم");
            }
        }

        /// <summary>
        /// تعديلُ سطرٍ بمعرّفه. سرٌّ فارغٌ يعني «أبقِ المكتوب» لا «امسحْه»: العمودُ
        /// NOT NULL، والراديوس بلا سرٍّ لا يصادقُ على شيء.
        /// </summary>
        public async Task<NasWriteResult> UpdateByIdAsync(int id, string host, string shortName,
            string type, string secret, string description)
        {
            if (!IsConfigured) return NasWriteResult.Fail(NasUnavailable);

            var rows = await ListAsync();
            if (rows == null)
                return NasWriteResult.Fail("تعذّرت قراءة جدول nas — راجع اتصال قاعدة RADIUS وسجل الخادم");
            var before = rows.FirstOrDefault(r => r.Id == id);
            if (before == null) return NasWriteResult.Gone(MissingRow);

            var nasname = (host ?? string.Empty).Trim();
            if (nasname.Length == 0) return NasWriteResult.Fail("nasname مطلوب");
            var problem = CheckRow(nasname, shortName, type, secret, description);
            if (problem != null) return NasWriteResult.Fail(problem);

            var perDevice = (secret ?? string.Empty).Trim();
            if (perDevice.Length == 0 && before.SecretLength == 0)
                return NasWriteResult.Fail("السطر بلا سرّ ولا سرّ عام مضبوط — اكتب سرّاً لهذا السطر");

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                if (!string.Equals(nasname, before.NasName, StringComparison.OrdinalIgnoreCase))
                {
                    await using var duplicate = new MySqlCommand(
                        "SELECT id FROM nas WHERE nasname=@host AND id<>@id LIMIT 1", conn);
                    duplicate.Parameters.AddWithValue("@host", nasname);
                    duplicate.Parameters.AddWithValue("@id", id);
                    var found = await duplicate.ExecuteScalarAsync();
                    if (found != null)
                        return NasWriteResult.Fail(
                            $"العنوان مسجَّلٌ أصلاً في السطر رقم {found} — لا يقرؤ الراديوس من سطرينِ على اسمٍ واحد");
                }

                var keepsSecret = perDevice.Length == 0;
                await using (var update = new MySqlCommand(keepsSecret
                    ? @"UPDATE nas SET nasname=@host, shortname=@name, type=@type, description=@desc
                        WHERE id=@id"
                    : @"UPDATE nas SET nasname=@host, shortname=@name, type=@type, secret=@secret,
                             description=@desc WHERE id=@id", conn))
                {
                    update.Parameters.AddWithValue("@host", nasname);
                    update.Parameters.AddWithValue("@name", (shortName ?? string.Empty).Trim());
                    update.Parameters.AddWithValue("@type",
                        string.IsNullOrWhiteSpace(type) ? "mikrotik" : type.Trim());
                    update.Parameters.AddWithValue("@desc", (description ?? string.Empty).Trim());
                    if (!keepsSecret) update.Parameters.AddWithValue("@secret", perDevice);
                    update.Parameters.AddWithValue("@id", id);
                    await update.ExecuteNonQueryAsync();
                }

                return new NasWriteResult
                {
                    Ok = true,
                    Id = id,
                    Before = before,
                    After = await FindAsync(id)
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "فشل تعديل السطر {Id} في جدول nas", id);
                return NasWriteResult.Fail("تعذّر تعديل السطر — راجع اتصال قاعدة RADIUS وسجل الخادم");
            }
        }

        /// <summary>
        /// حذفٌ بمعرّفه لا بعنوانه: المعرّفُ لا يتغيّرُ تحت اليد. السطرُ الذي عليه جلساتٌ
        /// حيّةٌ يغيّرُ حذفُه سلوكَ الاستخدام المتزامن، لأن استعلامات rlm_sql تصلُ إليه
        /// بالـ JOIN على nasname.
        /// </summary>
        public async Task<NasWriteResult> RemoveByIdAsync(int id)
        {
            if (!IsConfigured) return NasWriteResult.Fail(NasUnavailable);

            var rows = await ListAsync();
            if (rows == null)
                return NasWriteResult.Fail("تعذّرت قراءة جدول nas — راجع اتصال قاعدة RADIUS وسجل الخادم");
            var before = rows.FirstOrDefault(r => r.Id == id);
            if (before == null) return NasWriteResult.Gone(MissingRow);

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand("DELETE FROM nas WHERE id=@id", conn);
                cmd.Parameters.AddWithValue("@id", id);
                await cmd.ExecuteNonQueryAsync();
                return new NasWriteResult { Ok = true, Id = id, Before = before };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "فشل حذف السطر {Id} من جدول nas", id);
                return NasWriteResult.Fail("تعذّر حذف السطر — راجع اتصال قاعدة RADIUS وسجل الخادم");
            }
        }

        /// <summary>
        /// نتيجةُ كشفِ سرِّ سطرٍ واحد. القيمةُ هنا مقصودةُ الطلبِ وحده: لا تدخلُ قائمةً
        /// ولا سجلاً، والسطرُ الذي لم تُقرأْ قاعدتُهُ يُسمَّى سببُهُ لا يُردُّ فراغاً.
        /// </summary>
        public class NasSecretResult
        {
            public bool Ok { get; set; }
            public string Error { get; set; }
            public string NasName { get; set; }
            public string Secret { get; set; }

            /// <summary>يطابق السرَّ العام — أي أن clients.conf هو النافذ لا هذا السطر.</summary>
            public bool EqualsGlobal { get; set; }

            /// <summary>القاعدةُ أو الجدولُ لم يُقرأ: لا حكمَ على السطرِ أصلاً.</summary>
            public bool Unreadable { get; set; }

            public static NasSecretResult Fail(string error, bool unreadable = false)
                => new NasSecretResult { Ok = false, Error = error, Unreadable = unreadable };
        }

        /// <summary>
        /// القراءةُ الصريحةُ لسرِّ سطرٍ واحد، باسمِ العمودِ لا بلوحَةِ الجدولِ كلِّه:
        /// اللوحةُ تُعطِي الأطوالَ والمصادرَ لكلِّ الأسطر، والقيمةُ لا تخرجُ إلا لعنوانٍ
        /// سُئلَ هو بعينِه.
        /// </summary>
        public async Task<NasSecretResult> RevealSecretAsync(int id)
        {
            if (id <= 0) return NasSecretResult.Fail("معرّف السطر غير صالح");
            if (!IsConfigured) return NasSecretResult.Fail(NasUnavailable, unreadable: true);

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    "SELECT nasname, IFNULL(secret,'') FROM nas WHERE id=@id LIMIT 1", conn);
                cmd.Parameters.AddWithValue("@id", id);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync()) return NasSecretResult.Fail(MissingRow);

                var secret = reader.GetString(1);
                return new NasSecretResult
                {
                    Ok = true,
                    NasName = reader.GetString(0).Trim(),
                    Secret = secret,
                    EqualsGlobal = _globalSecret.Length > 0 && secret == _globalSecret
                };
            }
            catch (Exception ex)
            {
                // لا قيمةَ في السجل: معرّفٌ وعِلّةٌ فقط.
                _logger.LogWarning(ex, "فشل كشف سرّ السطر {Id} من جدول nas", id);
                return NasSecretResult.Fail("تعذّرت قراءة السطر — راجع اتصال قاعدة RADIUS وسجل الخادم",
                    unreadable: true);
            }
        }

        private const string NasUnavailable =
            "قاعدة RADIUS غير مضبوطة (RadiusConnection/DefaultConnection فارغتان)";

        /// <summary>معرّفٌ لا سطرَ تحته: انفتحَ الحوارُ على سطرٍ حذفه أحدٌ قبل الحفظ.</summary>
        private const string MissingRow = "لا سطر بهذا المعرّف — حدِّث اللوحة ثم أعد المحاولة";

        /// <summary>حدودُ أعمدةِ nas كما في مخطط FreeRADIUS — البترُ الصامتُ يُربكُ الصيانة.</summary>
        private static string CheckRow(string nasname, string shortName, string type,
            string secret, string description)
        {
            if (nasname.Length > 128) return "nasname يتجاوز 128 محرفاً المسموح بها في جدول nas";
            if ((shortName ?? string.Empty).Trim().Length > 32) return "shortname يتجاوز 32 محرفاً";
            if ((type ?? string.Empty).Trim().Length > 30) return "type يتجاوز 30 محرفاً";
            if ((secret ?? string.Empty).Trim().Length > 60) return "secret يتجاوز 60 محرفاً المسموح بها في جدول nas";
            if ((description ?? string.Empty).Trim().Length > 200) return "description يتجاوز 200 محرف";
            if (nasname.Any(char.IsControl) || (shortName ?? string.Empty).Any(char.IsControl)
                || (type ?? string.Empty).Any(char.IsControl))
                return "قيمة nasname أو shortname أو type تحتوي محارف غير صالحة";
            return null;
        }

        private static string Cut(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Length <= max ? value : value.Substring(0, max);
        }
    }
}
