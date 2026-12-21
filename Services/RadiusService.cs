using MySqlConnector;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Security.Cryptography;
using ISPSystem.Models;

namespace ISPSystem.Services
{
    public class RadiusService
    {
        private readonly string _connectionString;
        private readonly ILogger<RadiusService> _logger;

        public RadiusService(IConfiguration config, ILogger<RadiusService> logger)
        {
            _connectionString = ResolveConnectionString(config);
            _logger = logger;
        }

        /// <summary>
        /// appsettings يسلّم RadiusConnection مفتاحاً فارغاً "" لا غائباً، و?? لا يسقط مع ""
        /// إلى DefaultConnection — فكانت كل عمليات RADIUS تُصمت بلا اتصال عند التشغيل بلا Docker.
        /// </summary>
        public static string ResolveConnectionString(IConfiguration config)
        {
            var radius = config.GetConnectionString("RadiusConnection");
            return string.IsNullOrWhiteSpace(radius)
                ? config.GetConnectionString("DefaultConnection") ?? string.Empty
                : radius;
        }

        public bool SharesDatabase(string applicationConnectionString) => SameDatabase(_connectionString, applicationConnectionString);

        private static bool SameDatabase(string first, string second)
        {
            if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second)) return false;
            try
            {
                var a = new MySqlConnectionStringBuilder(first);
                var b = new MySqlConnectionStringBuilder(second);
                return string.Equals(a.Server, b.Server, StringComparison.OrdinalIgnoreCase) &&
                       a.Port == b.Port &&
                       string.Equals(a.Database, b.Database, StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private bool HasDatabase => !string.IsNullOrWhiteSpace(_connectionString);

        /// <summary>
        /// سطرُ الحدّ في radcheck لا إعدادٌ على الراوتر: rlm_sql يعدّ الجلسات المفتوحة
        /// في radacct بالاسم عبر كل NAS، فقيودُ «هذا البرج وحده» كانت تترك المشترك
        /// يفتح خطّاً على كل برجٍ في الشركة في الوقت نفسه.
        ///
        /// العدُّ يستند إلى جدول nasreload: استعلاما rlm_sql الأصليّانِ يعملان
        /// LEFT OUTER JOIN nasreload، فغيابُ الجدولِ خطأٌ يجعل الوحدةَ ترجعُ FAIL
        /// وتقرأهُ النواةُ «لا حدَّ» — السطرُ مكتوبٌ ولا شيءَ يُطبَّق. preflight §9
        /// يسمع هذه الحالة، وقياس 2026-12-02: دخولٌ ثانٍ وسطرٌ مفتوحٌ كانَ Accept
        /// بلا الجدولِ وصارَ Reject معه.
        /// </summary>
        public const string SessionLimitAttribute = "Simultaneous-Use";
        public const string SessionLimit = "1";

        /// <summary>
        /// مفتاح الهوية: الاسم بلا realm. اللوحةُ والبطاقةُ تَعُدّان «user» و
        /// «user@sham.net» شخصاً واحداً، فبقي الاسمُ مجرَّداً هو المعيار — وإلا مرّ
        /// اشتراكٌ واحد ببطاقتين وفتح خطّين على برجين، لأن الحدّ يُعدّ بالاسم لا بالبطاقة.
        /// </summary>
        public static string IdentityKey(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return "";
            var v = username.Trim();
            var at = v.IndexOf('@');
            return (at > 0 ? v.Substring(0, at) : v).Trim();
        }

        /// <summary>
        /// شرطُ الهويةِ الواحدةِ في SQL: الاسمُ كما كُتب، ومجرَّدُه من realm، وكلُّ
        /// صيغةٍ تحملُ مجرَّده ثم '@'. المقارنةُ بالاسمِ وحده كانت تترك لصيغةٍ ثانية
        /// باباً مفتوحاً وحساباً قائماً بينما يظنّ الموظفُ أنه أغلق «المستخدم».
        /// LEFT يقطعُ وهمَ شرطةِ LIKEunderscore: «ab» لا يطابق «a_b@x».
        /// </summary>
        private const string IdentityWhere =
            "(username = @u OR username = @bare OR " +
            "(username LIKE @probe AND LEFT(username, CHAR_LENGTH(@bare) + 1) = CONCAT(@bare, '@')))";

        private static void AddIdentityParams(MySqlCommand cmd, string username)
        {
            var u = (username ?? "").Trim();
            cmd.Parameters.AddWithValue("@u", u);
            cmd.Parameters.AddWithValue("@bare", IdentityKey(u));
            cmd.Parameters.AddWithValue("@probe", IdentityKey(u) + "@%");
        }

        /// <summary>
        /// قواعد الاسم التي ترفضها سياسة FreeRADIUS نفسها (filter_username)، مضافاً
        /// إليها حدُّ العمود في جداول RADIUS: اسمٌ يقبله النموذجُ ثم يردُّه الراديوس
        /// أو يُبتر عند الكتابة يترك العميلَ خارجَ الشبكةِ بلا سببٍ ظاهر.
        /// </summary>
        public static string ValidateUsernamePolicy(string username)
        {
            if (string.IsNullOrWhiteSpace(username))
                return "اسم المستخدم مطلوب";
            var value = username.Trim();
            if (value.Length > 64)
                return "اسم المستخدم أطول من 64 محرفاً — وهو حدُّ خانةِ الاسمِ في RADIUS";
            foreach (var ch in value)
            {
                if (char.IsWhiteSpace(ch) || char.IsControl(ch))
                    return "اسم المستخدم لا يحوي مسافات ولا محارف تحكّم";
            }
            if (value.StartsWith("@", StringComparison.Ordinal))
                return "اسم المستخدم لا يبدأ بـ @";
            if (value.Contains("%%{", StringComparison.Ordinal))
                return "اسم المستخدم يحوي تسلسل تفسير مرفوضاً في RADIUS";
            if (value.Contains("..", StringComparison.Ordinal))
                return "اسم المستخدم يحوي نقطتين متتاليتين";
            if (value.EndsWith(".", StringComparison.Ordinal))
                return "اسم المستخدم لا ينتهي بنقطة";
            if (value.EndsWith("@", StringComparison.Ordinal))
                return "اسم المستخدم لا ينتهي بـ @ — لاحقة النطاق فارغة";
            var firstAt = value.IndexOf('@');
            if (firstAt >= 0 && value.IndexOf('@', firstAt + 1) >= 0)
                return "اسم المستخدم يحوي أكثر من @ واحد";
            if (value.Contains("@.", StringComparison.Ordinal))
                return "اسم المستخدم يحوي @ تليها نقطة مباشرة";
            return null;
        }

        public sealed record RenameIdentityResult(bool Renamed, string Error, int ClosedSessions);

        /// <summary>
        /// نقلُ هويةٍ في RADIUS من اسمٍ إلى آخر داخل معاملةٍ قائمةٍ على قاعدة التطبيق
        /// نفسها: أسطرُ radcheck وradreply وradusergroup تنتقل كما هي (بلا مسحٍ ولا
        /// إعادةِ بناءٍ تفقد السرعةَ أو الحصةَ أو تاريخ الانتهاء)، وسجلُّ radacct ينتقل
        /// معها فتبقى الحصةُ والتاريخُ للمشترك نفسِه، والجلساتُ المفتوحةُ تُغلق أولاً.
        /// الاسمُ الجديد المحجوزُ بحسابٍ حيّ أو بسجلِّ استخدامٍ يُرفض ولا يُدمج.
        /// </summary>
        public async Task<RenameIdentityResult> RenameIdentityInTransactionAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            string oldUsername,
            string newUsername)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));

            var oldValue = (oldUsername ?? "").Trim();
            var newValue = (newUsername ?? "").Trim();
            if (string.IsNullOrWhiteSpace(oldValue))
                return new RenameIdentityResult(false, "اسم المستخدم القديم فارغ", 0);
            var policyError = ValidateUsernamePolicy(newValue);
            if (policyError != null)
                return new RenameIdentityResult(false, policyError, 0);
            if (string.Equals(oldValue, newValue, StringComparison.Ordinal))
                return new RenameIdentityResult(true, null, 0);

            var oldSpellings = await GetIdentitySpellingsInTransactionAsync(connection, transaction, oldValue);
            if (oldSpellings.Count > 1)
                return new RenameIdentityResult(false,
                    "لهذا الاسم أكثر من صيغةٍ في RADIUS — وحّد الصيغة قبل تغيير الاسم", 0);

            var sameBare = string.Equals(IdentityKey(oldValue), IdentityKey(newValue), StringComparison.OrdinalIgnoreCase);
            if (!sameBare)
            {
                var takenSpellings = await GetIdentitySpellingsInTransactionAsync(connection, transaction, newValue);
                if (takenSpellings.Count > 0)
                    return new RenameIdentityResult(false,
                        "اسم المستخدم الجديد محجوزٌ في RADIUS — اختر اسماً آخر", 0);

                await using (var acctProbe = new MySqlCommand(
                    "SELECT 1 FROM radacct WHERE " + IdentityWhere + " LIMIT 1 FOR UPDATE",
                    connection, transaction))
                {
                    AddIdentityParams(acctProbe, newValue);
                    if (await acctProbe.ExecuteScalarAsync() != null)
                        return new RenameIdentityResult(false,
                            "اسم المستخدم الجديد له سجلُّ استخدامٍ قديم في RADIUS — اختر اسماً آخر", 0);
                }
            }

            var closed = 0;
            await using (var close = new MySqlCommand(
                "UPDATE radacct SET acctstoptime = NOW(), acctterminatecause = 'Admin-Reset' " +
                "WHERE acctstoptime IS NULL AND " + IdentityWhere, connection, transaction))
            {
                AddIdentityParams(close, oldValue);
                closed = await close.ExecuteNonQueryAsync();
            }

            await using (var moveAcct = new MySqlCommand(
                "UPDATE radacct SET username=@new WHERE " + IdentityWhere, connection, transaction))
            {
                AddIdentityParams(moveAcct, oldValue);
                moveAcct.Parameters.AddWithValue("@new", newValue);
                await moveAcct.ExecuteNonQueryAsync();
            }

            foreach (var table in new[] { "radcheck", "radreply", "radusergroup" })
            {
                await using var move = new MySqlCommand(
                    $"UPDATE {table} SET username=@new WHERE " + IdentityWhere, connection, transaction);
                AddIdentityParams(move, oldValue);
                move.Parameters.AddWithValue("@new", newValue);
                await move.ExecuteNonQueryAsync();
            }

            return new RenameIdentityResult(true, null, closed);
        }

        public async Task<bool> CreateUser(string username, string password, string speed,
            DateTime? expiration = null, int? quotaGB = null)
        {
            try
            {
                // الحدُّ يُقرأُ قبلَ أيِّ كتابةٍ: هذه الدالةُ تُمسحُ فيها بطاقةُ العميلِ أولاً
                // ثمَّ تُبنى، فلو تأجَّلَ تحليلُ السرعةِ إلى الأسفلِ لخرجَ العميلُ بلا بطاقةٍ
                // ولا حدٍّ وهو في اللوحةِ «نشِطٌ».
                var rate = NormalizeRateOrThrow(speed);

                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                await DeleteUserInternal(conn, username);

                await Exec(conn,
                    "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,'Cleartext-Password',':=',@p)",
                    ("@u", username), ("@p", password));
                await Exec(conn,
                    "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,@a,':=',@l)",
                    ("@u", username), ("@a", SessionLimitAttribute), ("@l", SessionLimit));

                // خصائص PPP الأساسية — مطلوبة لمايكروتيك
                await Exec(conn,
                    "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Framed-Protocol',':=','PPP')",
                    ("@u", username));
                await Exec(conn,
                    "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Service-Type',':=','Framed-User')",
                    ("@u", username));

                // السرعةُ كما قرأتُها من الباقةِ، ولا سقفَ صامتَ.
                await Exec(conn,
                    "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Mikrotik-Rate-Limit',':=',@s)",
                    ("@u", username), ("@s", rate));

                // الحصةُ تُكتَبُ معَ الحدِّ في الرحلةِ نفسِها: البطاقةُ تُبنى من الباقةِ،
                // فلو تُرِكَتِ الحصةُ لدورةِ الرقيبِ دخلَ المشتركُ أولَ يومِهِ بلا سقفٍ.
                // وما لا يدخُلُ الوعاءَ الثلاثينيَّ لا يُكتَبُ — نصفُ الرقمِ الأصغرُ قطعٌ باكر.
                var ceiling = RouterCeilingValue(QuotaGuardService.QuotaBytes(quotaGB).GetValueOrDefault());
                if (ceiling != null)
                {
                    await Exec(conn,
                        "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Mikrotik-Total-Limit',':=',@q)",
                        ("@u", username), ("@q", ceiling));
                }

                if (expiration.HasValue)
                {
                    var exp = FormatExpiration(expiration.Value);
                    await Exec(conn,
                        "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,'Expiration',':=',@e)",
                        ("@u", username), ("@e", exp));
                }

                _logger.LogInformation("RADIUS CreateUser OK: {User} rate={Rate}", username, rate);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS CreateUser failed: {User}", username);
                return false;
            }
        }

        public async Task CreateUserInTransactionAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            string username,
            string password,
            string speed,
            DateTime? expiration,
            int simultaneousUse = 1,
            bool accessAllowed = true)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            if (string.IsNullOrWhiteSpace(username) || username.Trim().Length > 64)
                throw new ArgumentException("اسم مستخدم RADIUS يجب أن يكون بين 1 و64 محرفاً.");
            if (string.IsNullOrEmpty(password) || password.Length > 253)
                throw new ArgumentException("كلمة مرور RADIUS يجب أن تكون بين 1 و253 محرفاً.");
            if (simultaneousUse < 1 || simultaneousUse > 1000)
                throw new ArgumentOutOfRangeException(nameof(simultaneousUse));

            username = username.Trim();
            var rate = NormalizeRateOrThrow(speed);
            if (await IdentityExistsInTransactionAsync(connection, transaction, username))
                throw new InvalidOperationException($"هوية RADIUS موجودة مسبقاً: {username}");

            await Exec(connection, transaction,
                "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,'Cleartext-Password',':=',@p)",
                ("@u", username), ("@p", password));
            await Exec(connection, transaction,
                "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,'Simultaneous-Use',':=',@l)",
                ("@u", username), ("@l", simultaneousUse.ToString(CultureInfo.InvariantCulture)));
            await Exec(connection, transaction,
                "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Framed-Protocol',':=','PPP')",
                ("@u", username));
            await Exec(connection, transaction,
                "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Service-Type',':=','Framed-User')",
                ("@u", username));
            await Exec(connection, transaction,
                "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Mikrotik-Rate-Limit',':=',@s)",
                ("@u", username), ("@s", rate));

            if (expiration.HasValue)
            {
                var exp = FormatExpiration(expiration.Value);
                await Exec(connection, transaction,
                    "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,'Expiration',':=',@e)",
                    ("@u", username), ("@e", exp));
            }

            if (!accessAllowed)
                await Exec(connection, transaction,
                    "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,'Auth-Type',':=','Reject')",
                    ("@u", username));
        }

        public async Task<bool> IdentityExistsInTransactionAsync(
            MySqlConnection connection, MySqlTransaction transaction, string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return false;
            await using var cmd = new MySqlCommand(
                "SELECT 1 FROM radcheck WHERE username=@u " +
                "UNION ALL SELECT 1 FROM radreply WHERE username=@u " +
                "UNION ALL SELECT 1 FROM radusergroup WHERE username=@u " +
                "LIMIT 1 FOR UPDATE", connection, transaction);
            cmd.Parameters.AddWithValue("@u", username.Trim());
            return await cmd.ExecuteScalarAsync() != null;
        }

        public async Task<bool> IdentityExistsAsync(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return false;
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            return await IdentityExistsInTransactionAsync(connection, null, username);
        }

        public static async Task<List<string>> GetIdentitySpellingsInTransactionAsync(
            MySqlConnection connection, MySqlTransaction transaction, string username)
        {
            var names = new List<string>();
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (string.IsNullOrWhiteSpace(username)) return names;
            await using var cmd = new MySqlCommand(
                "SELECT username FROM radcheck WHERE " + IdentityWhere + " " +
                "UNION SELECT username FROM radreply WHERE " + IdentityWhere + " " +
                "UNION SELECT username FROM radusergroup WHERE " + IdentityWhere + " " +
                "ORDER BY username FOR UPDATE", connection, transaction);
            AddIdentityParams(cmd, username);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var name = reader.GetString(0);
                if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    names.Add(name);
            }
            return names;
        }

        public async Task<bool> HasOtherIdentitySpellingInTransactionAsync(
            MySqlConnection connection, MySqlTransaction transaction, string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return false;
            var names = await GetIdentitySpellingsInTransactionAsync(connection, transaction, username);
            return names.Any(name => !string.Equals(name.Trim(), username.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        public async Task<bool> HasOtherIdentitySpellingAsync(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return false;
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            return await HasOtherIdentitySpellingInTransactionAsync(connection, null, username);
        }

        public async Task<string> FingerprintIdentityInTransactionAsync(
            MySqlConnection connection, MySqlTransaction transaction, string username)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("Username is required.", nameof(username));

            var hash = new StringBuilder();
            await FingerprintRowsAsync(connection, transaction, username, "radcheck",
                "SELECT username, attribute, op, value FROM radcheck WHERE username=@u " +
                "ORDER BY username, attribute, op, value FOR UPDATE", hash);
            await FingerprintRowsAsync(connection, transaction, username, "radreply",
                "SELECT username, attribute, op, value FROM radreply WHERE username=@u " +
                "ORDER BY username, attribute, op, value FOR UPDATE", hash);
            await FingerprintRowsAsync(connection, transaction, username, "radusergroup",
                "SELECT username, groupname, priority FROM radusergroup WHERE username=@u " +
                "ORDER BY username, groupname, priority FOR UPDATE", hash, true);

            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash.ToString())));
        }

        public async Task DeleteUserInTransactionAsync(
            MySqlConnection connection, MySqlTransaction transaction, string username)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            if (string.IsNullOrWhiteSpace(username)) return;

            await Exec(connection, transaction, "DELETE FROM radcheck WHERE username=@u", ("@u", username.Trim()));
            await Exec(connection, transaction, "DELETE FROM radreply WHERE username=@u", ("@u", username.Trim()));
            await Exec(connection, transaction, "DELETE FROM radusergroup WHERE username=@u", ("@u", username.Trim()));
        }

        public async Task<bool> HasRadiusActivityInTransactionAsync(
            MySqlConnection connection, MySqlTransaction transaction, string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return false;
            await using var cmd = new MySqlCommand(
                "SELECT 1 FROM radacct WHERE username=@u LIMIT 1 FOR UPDATE", connection, transaction);
            cmd.Parameters.AddWithValue("@u", username.Trim());
            return await cmd.ExecuteScalarAsync() != null;
        }

        public async Task<bool> HasRadiusActivityAsync(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return false;
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            return await HasRadiusActivityInTransactionAsync(connection, null, username);
        }

        private static async Task FingerprintRowsAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            string username,
            string table,
            string sql,
            StringBuilder hash,
            bool groupRow = false)
        {
            await using var cmd = new MySqlCommand(sql, connection, transaction);
            cmd.Parameters.AddWithValue("@u", username.Trim());
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                AppendFingerprintPart(hash, table);
                AppendFingerprintPart(hash, reader.IsDBNull(0) ? "" : reader.GetString(0));
                AppendFingerprintPart(hash, reader.IsDBNull(1) ? "" : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture));
                AppendFingerprintPart(hash, groupRow ? "" : (reader.IsDBNull(2) ? "" : reader.GetString(2)));
                AppendFingerprintPart(hash, groupRow
                    ? (reader.IsDBNull(2) ? "" : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture))
                    : (reader.IsDBNull(3) ? "" : reader.GetString(3)));
            }
        }

        private static void AppendFingerprintPart(StringBuilder hash, string value)
        {
            value ??= "";
            hash.Append(value.Length).Append(':').Append(value).Append('|');
        }

        /// <summary>
        /// ثم يعيد بناء ما يعرفه فقط، فاستعماله لتغيير باسورد كان يمحو عن العميل الحيّ
        /// ربط IP الثابت أو الماك والمجموعات. بلا صفوف أصلًا لهذا الاسم = حساب غير
        /// مُهيّأ في RADIUS، فلا نخلق اعتماداً نصف معدوم من بوابة العميل.
        /// </summary>
        public async Task<bool> ChangePassword(string username, string password)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                long rows;
                await using (var count = new MySqlCommand(
                    "SELECT COUNT(*) FROM radcheck WHERE username=@u", conn))
                {
                    count.Parameters.AddWithValue("@u", username);
                    rows = Convert.ToInt64(await count.ExecuteScalarAsync() ?? 0L);
                }
                if (rows == 0)
                {
                    _logger.LogWarning("RADIUS ChangePassword skipped, لا حساب: {User}", username);
                    return false;
                }

                await Exec(conn,
                    "DELETE FROM radcheck WHERE username=@u AND attribute IN " +
                    "('Cleartext-Password','User-Password','Crypt-Password','NT-Password')",
                    ("@u", username));
                await Exec(conn,
                    "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,'Cleartext-Password',':=',@p)",
                    ("@u", username), ("@p", password));

                _logger.LogInformation("RADIUS ChangePassword OK: {User}", username);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS ChangePassword failed: {User}", username);
                return false;
            }
        }

        /// <summary>
        /// هل لهذا الاسم صفوف في radcheck؟ «غير معروف» حالةٌ مقصودة مستقلة عن «لا حساب»:
        /// تعذّر القراءة يُفهم غياباً، فيمرّ دمجٌ ييتّم حساب إنترنت حيّاً بلا سؤال.
        /// </summary>
        public async Task<(bool Known, bool Exists)> HasAccountAsync(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return (true, false);
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                await using var cmd = new MySqlCommand("SELECT COUNT(*) FROM radcheck WHERE username=@u", conn);
                cmd.Parameters.AddWithValue("@u", username);
                var rows = Convert.ToInt64(await cmd.ExecuteScalarAsync() ?? 0L);
                return (true, rows > 0);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "RADIUS HasAccount غير قابل للتحقق: {User}", username);
                return (false, false);
            }
        }

        public async Task<bool> EnableUser(string username)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                // الرفضُ على كل صيغةٍ كُتبت، فالإطلاقُ عليها كذلك: تركُ واحدةٍ مرفوضةٍ
                // يُظهر مشتركاً «مفعّلاً» في البطاقة ولا يفتح خطّاً عند الراوتر.
                foreach (var name in await IdentitySpellingsAsync(conn, username))
                    await Exec(conn, "DELETE FROM radcheck WHERE username=@u AND attribute='Auth-Type'", ("@u", name));
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS EnableUser failed: {User}", username);
                return false;
            }
        }

        // ==================== سياسة الجلسة ====================

        /// <summary>
        /// هل تُقرأ قاعدة RADIUS؟ «صفر حسابات بلا قيد» نتيجةٌ تُفرح وتُخطئ معاً:
        /// قد تكون صادقة وقد تكون القاعدة موصدة، فالأولى أن تُقال الحقيقة قبل أي رقم.
        /// </summary>
        public async Task<bool> IsReachableAsync()
        {
            if (!HasDatabase) return false;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand("SELECT 1", conn);
                await cmd.ExecuteScalarAsync();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "قاعدة RADIUS غير مقروءة");
                return false;
            }
        }

        /// <summary>
        /// أسطرُ الحدّ كما هي في radcheck: الاسم إلى كل قيمه. القيمة الغائبة ليست
        /// «صفراً» والسطران ليسا سطراً — كلاهما حالةٌ تُعرض قبل أن تُلغى.
        /// </summary>
        public async Task<Dictionary<string, List<string>>> GetSessionLimitsAsync(IEnumerable<string> usernames)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var names = Distinct(usernames);
            if (!HasDatabase || names.Count == 0) return map;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                foreach (var chunk in Chunks(names))
                {
                    var ps = chunk.Select((n, i) => (Name: $"@n{i}", Value: (object)n)).ToArray();
                    await using var cmd = new MySqlCommand(
                        "SELECT username, value FROM radcheck WHERE attribute = @a AND username IN ("
                        + string.Join(",", ps.Select(p => p.Name)) + ")", conn);
                    cmd.Parameters.AddWithValue("@a", SessionLimitAttribute);
                    foreach (var p in ps) cmd.Parameters.AddWithValue(p.Name, p.Value);
                    await using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync())
                    {
                        var u = r.GetString(0);
                        if (!map.TryGetValue(u, out var list)) map[u] = list = new List<string>();
                        list.Add(r.IsDBNull(1) ? null : r.GetString(1));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetSessionLimitsAsync failed");
            }
            return map;
        }

        /// <summary>
        /// الهوياتُ التي تفتح باباً اليوم: أسماءٌ تحمل كلمة مرور ولا يردّها Auth-Type
        /// Reject. البطاقةُ قد تعرف مشتركاً لا سطر له، والسطرُ قد يبقى بعد أن تُمحى
        /// بطاقتُه — والمحذوفُ معطَّلٌ أصلاً، فلا يُعدّ خطراً على اسمٍ يُراد توليده.
        /// </summary>
        public async Task<List<string>> GetIdentitiesAsync()
        {
            var list = new List<string>();
            if (!HasDatabase) return list;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    @"SELECT username FROM radcheck
                      WHERE attribute IN ('Cleartext-Password','User-Password','Crypt-Password','NT-Password')
                         OR (attribute = 'Auth-Type' AND value = 'Reject')
                      GROUP BY username
                      HAVING MAX(attribute = 'Auth-Type' AND value = 'Reject') = 0", conn);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) list.Add(r.GetString(0));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetIdentitiesAsync failed");
            }
            return list;
        }

        /// <summary>
        /// حالةُ هويةٍ واحدةٍ كما هي في radcheck الآن: أسطرٌ موجودةٌ؟ فيها سرٌّ؟ عليها
        /// رفضٌ؟ وما سطرُ تاريخِها؟ الأربعةُ معاً هي ما تحتاجُهُ المُصالحةُ، فلا تُسألُ
        /// البطاقةُ أربعةَ أسئلةٍ لكلِ اسمٍ — ثلاثُ مئةِ بطاقةٍ كانت ألفاً ومئتي رحلةٍ.
        /// </summary>
        public sealed class IdentityState
        {
            public string Username;
            public bool HasCredentials;
            public bool IsRejected;
            public string Expiration;
        }

        /// <summary>
        /// جردُ radcheck كاملاً بجملةٍ واحدةٍ: لكلِ اسمٍ سطرٌ، و«لا سطرَ» لا تظهرُ هنا لأنَّ
        /// من لا سطرَ لهُ لا يُسألُ عنهُ. قائمةٌ فارغةٌ بعدَ IsReachable=true تعني جدولاً
        /// خالياً حقّاً؛ ومعهَا false تعني أنَّ الجردَ مجهولٌ لا صفرٌ.
        /// </summary>
        public async Task<List<IdentityState>> GetIdentityStatesAsync()
        {
            var rows = new List<IdentityState>();
            if (!HasDatabase) return rows;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    @"SELECT username,
                             MAX(attribute IN ('Cleartext-Password','User-Password','Crypt-Password','NT-Password')),
                             MAX(attribute = 'Auth-Type' AND value = 'Reject'),
                             MAX(CASE WHEN attribute = 'Expiration' THEN value END)
                      FROM radcheck GROUP BY username", conn);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    rows.Add(new IdentityState
                    {
                        Username = r.GetString(0),
                        HasCredentials = !r.IsDBNull(1) && Convert.ToInt32(r.GetValue(1)) == 1,
                        IsRejected = !r.IsDBNull(2) && Convert.ToInt32(r.GetValue(2)) == 1,
                        Expiration = r.IsDBNull(3) ? null : r.GetString(3)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetIdentityStatesAsync failed");
            }
            return rows;
        }

        /// <summary>
        /// هل لهذه الهوية بابٌ مفتوح في الشبكة الآن؟ Known=false هي تعذّرُ السؤال
        /// (قاعدة موصدة) لا غيابُ الحساب، فالحكمُ على الاسم بالجهل يمنع بيعاً صحيحاً.
        /// </summary>
        public async Task<(bool Known, bool Alive)> IsAliveIdentityAsync(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return (true, false);
            if (!HasDatabase) return (false, false);
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    @"SELECT username,
                             MAX(attribute IN ('Cleartext-Password','User-Password','Crypt-Password','NT-Password')) AS creds,
                             MAX(attribute = 'Auth-Type' AND value = 'Reject') AS rejected
                      FROM radcheck
                      WHERE username=@u GROUP BY username", conn);
                cmd.Parameters.AddWithValue("@u", username.Trim());
                var alive = false;
                await using (var r = await cmd.ExecuteReaderAsync())
                {
                    while (await r.ReadAsync())
                    {
                        if (Convert.ToInt32(r.GetValue(1)) == 1 && Convert.ToInt32(r.GetValue(2)) == 0) alive = true;
                    }
                }
                return (true, alive);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "IsAliveIdentityAsync غير قابل للتحقق: {User}", username);
                return (false, false);
            }
        }

        /// <summary>
        /// الحدُّ المكتوب لاسمٍ واحد: null تعني بلا سطر، فالفرقُ بين «لا قيد» و«قيدٌ
        /// بقيمةٍ أخرى» هو ما يقرّر هل تُكتب السياسةُ أم تُصحَّح.
        /// </summary>
        public async Task<string> GetSessionLimitAsync(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;
            // الصيغتان اسمٌ واحد: بطاقةٌ «user@sham.net» وسطرٌ «user» لا يعنيان أن الحدَّ
            // غائب، والبطاقةُ تُظهر للموظف رقماً موجوداً لا «—».
            var map = await GetSessionLimitsAsync(new List<string> { username, IdentityKey(username) });
            if (map.TryGetValue(username, out var exact) && exact.Count > 0) return exact.FirstOrDefault() ?? "";
            foreach (var kv in map)
                if (kv.Value.Count > 0) return kv.Value.FirstOrDefault() ?? "";
            return null;
        }

        /// <summary>
        /// كم خطّاً مفتوحاً للاسم الدقيق في radacct؛ اختلاف realm يعني حساباً مختلفاً.
        /// </summary>
        public async Task<int> CountOpenSessionsAsync(string username)
        {
            if (!HasDatabase || string.IsNullOrWhiteSpace(username)) return 0;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    "SELECT COUNT(*) FROM radacct WHERE acctstoptime IS NULL AND username=@u", conn);
                cmd.Parameters.AddWithValue("@u", username.Trim());
                return Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "CountOpenSessionsAsync failed: {User}", username);
                return 0;
            }
        }

        /// <summary>
        /// ما يسحبُهُ كلُّ مشتركٍ فعلاً: عددُ الأسماءِ لكلِّ قيمةِ Mikrotik-Rate-Limit في
        /// radreply. القراءةُ من البطاقةِ لا من دفترِ الباقاتِ ضرورةٌ لا ترفٌ، لأنَّ تغييرَ
        /// السرعةِ من شاشةِ المشتركِ أو من تحكّمِ الجهازِ يكتبُ radreply ولا يلمسُ اشتراكاً
        /// ولا باقةً — فتسميةُ «أهلُ أربعِ ميغا» لا تُعرَفُ إلا من هنا.
        /// </summary>
        public async Task<Dictionary<string, int>> GetSpeedGroupsAsync()
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (!HasDatabase) return map;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    @"SELECT value, COUNT(DISTINCT username)
                      FROM radreply
                      WHERE attribute = 'Mikrotik-Rate-Limit' AND value IS NOT NULL AND value <> ''
                      GROUP BY value
                      ORDER BY COUNT(DISTINCT username) DESC",
                    conn);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var speed = r.IsDBNull(0) ? "" : r.GetString(0).Trim();
                    if (speed.Length == 0) continue;
                    map[speed] = Convert.ToInt32(r.GetValue(1));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetSpeedGroupsAsync failed");
            }
            return map;
        }

        /// <summary>أسماءُ من قيمتُهم هذهِ الحرفياً في radreply. المطابقةُ حرفيةٌ عمدًا:
        /// «4M» و«4M/4M» سرعتانِ عندَ الراوترِ لا واحدةٌ عندَ المُسمّي.</summary>
        public async Task<List<string>> GetUsernamesBySpeedAsync(string speed)
        {
            var names = new List<string>();
            if (!HasDatabase || string.IsNullOrWhiteSpace(speed)) return names;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    @"SELECT DISTINCT username FROM radreply
                      WHERE attribute = 'Mikrotik-Rate-Limit' AND value = @s", conn);
                cmd.Parameters.AddWithValue("@s", speed.Trim());
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    if (!r.IsDBNull(0)) names.Add(r.GetString(0));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetUsernamesBySpeedAsync failed: {Speed}", speed);
            }
            return names;
        }

        /// <summary>كم خطّاً مفتوحاً لكل اسم — هنا تُقاس «جلسة واحدة على أي برج».</summary>
        public async Task<Dictionary<string, int>> GetOpenSessionCountsAsync()
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (!HasDatabase) return map;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    "SELECT username, COUNT(*) FROM radacct WHERE acctstoptime IS NULL GROUP BY username", conn);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) map[r.GetString(0)] = Convert.ToInt32(r.GetValue(1));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetOpenSessionCountsAsync failed");
            }
            return map;
        }

        /// <summary>
        /// كتابة الحدّ لدفعة أسماء: حذفٌ ثمّ كتابةٌ بالاسم وحده. الأسماءُ تأتي من
        /// بطاقات التطبيق لا من radcheck، فلا يمسّ السطرُ حساباً لا بطاقة له ولا يُحيي
        /// مشتركاً حُذف — الإحياءُ من شاشةٍ إدارية قرارُ مالكٍ لا أثرٌ جانبي لفحص.
        /// </summary>
        public async Task<int> SetSessionLimitsAsync(IEnumerable<string> usernames)
        {
            var names = Distinct(usernames);
            if (!HasDatabase || names.Count == 0) return 0;
            var touched = 0;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                // الحدُّ يُحذف ثم يُكتب في صفقةٍ واحدة: نصفُ الكتابة يترك هويةً بلا قيدٍ
                // تُفتح على برجين، ونصفُ الحذف يترك سطرين متضادين يقرأهما rlm_sql غداً.
                using var tx = conn.BeginTransaction();
                foreach (var chunk in Chunks(names))
                {
                    var ps = chunk.Select((n, i) => (Name: $"@n{i}", Value: (object)n)).ToArray();
                    using (var del = new MySqlCommand(
                        "DELETE FROM radcheck WHERE attribute = @a AND username IN ("
                        + string.Join(",", ps.Select(p => p.Name)) + ")", conn, tx))
                    {
                        del.Parameters.AddWithValue("@a", SessionLimitAttribute);
                        foreach (var p in ps) del.Parameters.AddWithValue(p.Name, p.Value);
                        await del.ExecuteNonQueryAsync();
                    }
                    using (var ins = new MySqlCommand(
                        "INSERT INTO radcheck (username, attribute, op, value) VALUES "
                        + string.Join(",", chunk.Select((_, i) => $"(@n{i},@a,':=',@l)")), conn, tx))
                    {
                        for (var i = 0; i < ps.Length; i++) ins.Parameters.AddWithValue(ps[i].Name, ps[i].Value);
                        ins.Parameters.AddWithValue("@a", SessionLimitAttribute);
                        ins.Parameters.AddWithValue("@l", SessionLimit);
                        await ins.ExecuteNonQueryAsync();
                    }
                    touched += chunk.Count;
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SetSessionLimitsAsync failed");
                return 0;
            }
            return touched;
        }

        private static List<string> Distinct(IEnumerable<string> usernames) =>
            (usernames ?? Enumerable.Empty<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        private static IEnumerable<List<string>> Chunks(List<string> names, int size = 500)
        {
            for (var i = 0; i < names.Count; i += size)
                yield return names.GetRange(i, Math.Min(size, names.Count - i));
        }

        /// <summary>
        /// صيغةٌ قديمةٌ واحدةٌ تُنظَّف كما كانت، أما وجود أكثر من realm لاسمٍ دقيق
        /// فيعني حسابين مستقلين؛ العملياتُ على الاسم الدقيق لا تمسّ الآخر.
        /// </summary>
        private static async Task<List<string>> IdentitySpellingsAsync(MySqlConnection conn, string username)
        {
            var names = await GetIdentitySpellingsInTransactionAsync(conn, null, username);
            var u = (username ?? "").Trim();
            if (names.Count > 1)
            {
                if (names.Contains(u, StringComparer.OrdinalIgnoreCase)) return new List<string> { u };
                throw new InvalidOperationException("توجد أكثر من صيغة RADIUS لهذا الاسم؛ مرّر اسم المستخدم الدقيق بدل الاسم المجرد.");
            }
            if (names.Count == 0 && !string.IsNullOrWhiteSpace(u)) names.Add(u);
            return names;
        }

        public async Task<bool> DisableUser(string username)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                foreach (var name in await IdentitySpellingsAsync(conn, username))
                {
                    await Exec(conn, "DELETE FROM radcheck WHERE username=@u AND attribute='Auth-Type'", ("@u", name));
                    await Exec(conn,
                        "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,'Auth-Type',':=','Reject')",
                        ("@u", name));
                }
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS DisableUser failed: {User}", username);
                return false;
            }
        }

        public async Task<bool> UpdateSpeed(string username, string speed)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                var rate = NormalizeRateOrThrow(speed);
                await Exec(conn, "DELETE FROM radreply WHERE username=@u AND attribute='Mikrotik-Rate-Limit'", ("@u", username));
                await Exec(conn,
                    "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Mikrotik-Rate-Limit',':=',@s)",
                    ("@u", username), ("@s", rate));

                // تأكيد وجود خصائص PPP
                await EnsurePppReplyAttrs(conn, username);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS UpdateSpeed failed: {User}", username);
                return false;
            }
        }

        public async Task UpdateSpeedInTransactionAsync(
            MySqlConnection connection, MySqlTransaction transaction, string username, string speed)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("Username is required.", nameof(username));

            var rate = NormalizeRateOrThrow(speed);
            await Exec(connection, transaction,
                "DELETE FROM radreply WHERE username=@u AND attribute='Mikrotik-Rate-Limit'", ("@u", username));
            await Exec(connection, transaction,
                "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Mikrotik-Rate-Limit',':=',@s)",
                ("@u", username), ("@s", rate));
            await EnsurePppReplyAttrs(connection, username, transaction);
        }

        /// <summary>
        /// سقفُ البياناتِ بايتاتٍ في radreply. الوحدةُ بايتٌ عندَ المُجمِّعِ، لكنَّ الراوترَ
        /// يعدُّها من أولِ بايتٍ في الجلسةِ لا من أولِ بايتٍ في الدورةِ، ومن أعادَ الاتصالَ
        /// استأنفَ رصيدَهُ — فلا يُعَدُّ بهذا السطرِ وحدَهُ قطعٌ لحصةٍ شهرية. القطعُ الصحيحُ
        /// عملُ QuotaGuardService الذي يجمعُ radacct على دورةِ الاشتراكِ. السطرُ هنا سطرُ
        /// دفاعٍ ثانٍ: يوقفُ التنزيلَ الضخمَ في الجلسةِ الواحدةِ حتى لو تأخَّرَتِ الدورة.
        /// لا حصةَ = لا سطراً: سطرٌ بايتاتُهُ صفرٌ عندَ بعضِ الإصداراتِ بابٌ مُغلَقٌ لا بابٌ مفتوح.
        /// والسطرُ يُمسحُ معَ Gigawords لا اسمَهُ وحدَهُ: صيغةٌ قديمةٌ كتبتْ نصفَ الرقمِ
        /// في الأعلى تبقى حيّةً فتُقرَأُ الحصةُ أكبرَ مما هي، والقطعُ لا يأتي أبداً.
        /// </summary>
        public async Task<bool> UpdateQuota(string username, long? totalBytes)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await Exec(conn,
                    "DELETE FROM radreply WHERE username=@u AND attribute IN ('Mikrotik-Total-Limit','Mikrotik-Total-Limit-Gigawords')",
                    ("@u", username));

                var ceiling = RouterCeilingValue(totalBytes.GetValueOrDefault());
                if (ceiling != null)
                {
                    await Exec(conn,
                        "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Mikrotik-Total-Limit',':=',@b)",
                        ("@u", username), ("@b", ceiling));
                }
                else if (totalBytes.GetValueOrDefault() > 0)
                {
                    _logger.LogInformation(
                        "RADIUS UpdateQuota {User}: حصةٌ {Bytes} بايتٍ تتجاوزُ وعاءَ الراوترِ — لا سقفَ على الجلسةِ، والقطعُ من دورةِ الرقيبِ وحدَها.",
                        username, totalBytes.Value);
                }
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS UpdateQuota failed: {User} ({Bytes} بايت)", username, totalBytes);
                return false;
            }
        }

        /// <summary>
        /// الوعاءُ ثلاثينيُّ البتِّ (dictionary.mikrotik: Mikrotik-Total-Limit integer،
        /// وGigawords لم يُثبَت أنَّ PPPoE يجمعُهُ معَهُ في Access-Accept): كتابةُ 100 GB
        /// في حقلٍ ثلاثينيِّ البتِّ تُخرجُ رقماً صغيراً يقطعُ المشتركَ في أوّلِ يومِهِ —
        /// فأكبرُ من الوعاءِ لا يُكتَبُ إطلاقاً، ولا سقفَ خيرٌ من سقفٍ كاذب.
        /// </summary>
        internal static string RouterCeilingValue(long totalBytes)
            => totalBytes > 0 && totalBytes <= uint.MaxValue ? totalBytes.ToString() : null;

        /// <summary>
        /// بايتاتُ الهويةِ كلِّها (بكلِّ صيغِها) بين لحظتين. القسطُ من الجلسةِ لا الجلسةُ
        /// كلُّها: اتصالٌ فُتِحَ قبلَ التجديدِ بشهرٍ وبقيَ حيّاً يأكلُ من حصَّتَيْنِ، فعدُّهُ
        /// كاملاً في إحداهُما ظلمٌ والأخرى لا تُحصى به إطلاقاً. القسمةُ بالثواني كما تعدُّها
        /// طبقةُ التلخيصِ — لا بالجلسات.
        /// null تعني «لم تُقرَأْ»، وهي أمانةٌ عندَ الرقيبِ: صفرٌ لا يُقطَعُ عليهِ مشترك.
        /// لا يُعرَفُ المفعولُ به من الجلساتِ الحيّةِ إلّا بآخرِ تحديثٍ محاسبي، فتأخّرُ
        /// interim-update يؤخّرُ القياسَ وحدَهُ لا يُلغيه.
        /// والنافذةُ «مِنَ» لا «بعدَ» الجلسةِ حتى حدِّها كما يقطعُها Clip: جلسةٌ صفريةُ
        /// الثواني على الحدِّ بالضبطِ بايتاتٌ حقيقيةٌ تدخُلُ دورةَ فتحِها، لا تتبخَّر.
        /// </summary>
        public async Task<long?> GetPeriodBytesAsync(string username, DateTime from, DateTime to)
        {
            if (!HasDatabase || string.IsNullOrWhiteSpace(username)) return null;
            if (to <= from) return 0;

            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                // شرطُ الهويةِ الواحدةِ لا قائمةُ أسماءٍ: روميْنُ رادأكْتُ قد يحملُ صيغةً
                // لم تكتبْها البطاقةُ في radcheck قطّ — فمَن عدَّ ما تعرفُهُ البطاقةُ وحدهُ
                // قرأَ صفرَ مشتركٍ يأكلُ حصَّتَهُ، والقطعُ لا يأتي لأنَّ العددَ كذب.
                var sql = $@"SELECT IFNULL(SUM(CASE
                                WHEN d <= 0 THEN b
                                ELSE b * LEAST(1.0, GREATEST(0.0, ov / d)) END), 0)
                        FROM (
                            SELECT (COALESCE(acctinputoctets,0) + COALESCE(acctoutputoctets,0)) AS b,
                                   TIMESTAMPDIFF(SECOND, acctstarttime, et) AS d,
                                   TIMESTAMPDIFF(SECOND, GREATEST(acctstarttime, @from), LEAST(et, @to)) AS ov
                            FROM (
                                SELECT acctinputoctets, acctoutputoctets, acctstarttime,
                                       COALESCE(acctstoptime, acctupdatetime, @to) AS et
                                FROM radacct
                                WHERE acctstarttime IS NOT NULL
                                  AND {IdentityWhere}
                                  AND acctstarttime < @to
                                  AND COALESCE(acctstoptime, acctupdatetime, @to) >= @from
                            ) raw
                        ) s";

                using (var cmd = new MySqlCommand(sql, conn) { CommandTimeout = 120 })
                {
                    AddIdentityParams(cmd, username);
                    cmd.Parameters.AddWithValue("@from", from);
                    cmd.Parameters.AddWithValue("@to", to);
                    var o = await cmd.ExecuteScalarAsync();
                    return o == null || o is DBNull ? 0L : Convert.ToInt64(Math.Round(Convert.ToDouble(o)));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS GetPeriodBytes failed: {User}", username);
                return null;
            }
        }

        public async Task<bool> UpdateExpiration(string username, DateTime expiration)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await Exec(conn, "DELETE FROM radcheck WHERE username=@u AND attribute='Expiration'", ("@u", username));
                var exp = FormatExpiration(expiration);
                await Exec(conn,
                    "INSERT INTO radcheck (username, attribute, op, value) VALUES (@u,'Expiration',':=',@e)",
                    ("@u", username), ("@e", exp));
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS UpdateExpiration failed: {User}", username);
                return false;
            }
        }

        public async Task<bool> DeleteUser(string username)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await DeleteUserInternal(conn, username);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS DeleteUser failed: {User}", username);
                return false;
            }
        }

        private async Task DeleteUserInternal(MySqlConnection conn, string username)
        {
            // الحذفُ للهويةِ كلِّها: سطرٌ متروكٌ بصيغةٍ أخرى يبقى حساباً حيّاً في الشبكة
            // بعد أن مُحت بطاقتُه، فيسرقُ نطاقاً ويُستهلك في الجرد كيتيمٍ لا يشرحه أحد.
            foreach (var name in await IdentitySpellingsAsync(conn, username))
            {
                await Exec(conn, "DELETE FROM radcheck WHERE username=@u", ("@u", name));
                await Exec(conn, "DELETE FROM radreply WHERE username=@u", ("@u", name));
                await Exec(conn, "DELETE FROM radusergroup WHERE username=@u", ("@u", name));
            }
        }

        private async Task EnsurePppReplyAttrs(
            MySqlConnection conn, string username, MySqlTransaction transaction = null)
        {
            await using (var cmd = new MySqlCommand(
                "SELECT COUNT(*) FROM radreply WHERE username=@u AND attribute='Framed-Protocol'", conn, transaction))
            {
                cmd.Parameters.AddWithValue("@u", username);
                var c = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                if (c == 0)
                {
                    await Exec(conn, transaction,
                        "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Framed-Protocol',':=','PPP')",
                        ("@u", username));
                }
            }
            await using (var cmd = new MySqlCommand(
                "SELECT COUNT(*) FROM radreply WHERE username=@u AND attribute='Service-Type'", conn, transaction))
            {
                cmd.Parameters.AddWithValue("@u", username);
                var c = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                if (c == 0)
                {
                    await Exec(conn, transaction,
                        "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Service-Type',':=','Framed-User')",
                        ("@u", username));
                }
            }
        }

        private async Task Exec(MySqlConnection conn, string sql, params (string n, object v)[] ps)
        {
            await Exec(conn, null, sql, ps);
        }

        private async Task Exec(
            MySqlConnection conn,
            MySqlTransaction transaction,
            string sql,
            params (string n, object v)[] ps)
        {
            await using var cmd = new MySqlCommand(sql, conn, transaction);
            foreach (var p in ps)
                cmd.Parameters.AddWithValue(p.n, p.v ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }

        /// <summary>
        /// صيغة الحدّ كما ستُكتب في radreply، بلا افتراضي: «10» → «10M/10M».
        /// لا سقفَ صامتَ في السلسلةِ كلِّها: فراغٌ في السرعةِ خطأٌ مسموعٌ، لا ميغا واحدةٌ.
        /// فينزل المشترك من باقته إلى ميغا واحدة وهو يظن أنه يرفعها.
        /// </summary>
        public static string NormalizeRateOrThrow(string speed)
        {
            if (string.IsNullOrWhiteSpace(speed))
                throw new ArgumentException("السرعة مطلوبة — مثال: 10M أو 5M/20M");
            return NormalizeSpeed(speed);
        }

        /// <summary>
        /// صيغةُ سطرِ Expiration كما يقرؤُها مُفسِّرُ التوقيتِ في الراديوس: اسمُ شهرٍ
        /// إنجليزيٌّ دائماً. «يناير» لا وقتَ خلفَها، فسطرٌ كهذا حزامٌ مزخرفٌ لا يردُّ
        /// أحداً واللوحةُ خضراءُ.
        /// </summary>
        public static string FormatExpiration(DateTime when) =>
            when.ToString("dd MMM yyyy HH:mm:ss", CultureInfo.InvariantCulture);

        /// <summary>
        /// يحوّل الإدخال إلى صيغة MikroTik-Rate-Limit: رفع/تنزيل، مثل 5M/20M.
        /// RouterOS يفسّر القسم الأول كتدفق إلى الراوتر (رفع العميل)، والقسم
        /// الثاني كتدفق من الراوتر (تنزيل العميل).
        /// </summary>
        private static string NormalizeSpeed(string speed)
        {
            if (string.IsNullOrWhiteSpace(speed))
                throw new ArgumentException("السرعة مطلوبة — مثال: 10M أو 5M/20M");

            // الوحدةُ تُقرأُ قبلَ التقسيمِ، فـ«Mb/s» نفسُها تحملُ شرطةً: تقسيمُها أولاً كانَ
            // يتركُ «2Mb» و«s» فلا يتعرفُ عليهما المحلِّلُ، وترجعُ الدالةُ false بلا سطرِ
            // خطأٍ ويبقى مشتركُ الباقةِ بلا حدٍّ — وهو حرفياً طلبُ «حسب السرعةِ المحددةِ».
            var expanded = speed.Trim();
            foreach (var (token, unit) in RateUnitTokens)
                expanded = expanded.Replace(token, unit, StringComparison.OrdinalIgnoreCase);
            expanded = expanded.Replace(" ", "");

            var parts = expanded.Split('/', StringSplitOptions.TrimEntries);
            if (parts.Length == 1)
            {
                var symmetricRate = NormalizeSpeedPart(parts[0]);
                return $"{symmetricRate}/{symmetricRate}";
            }

            if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
                throw new ArgumentException("صيغة السرعة يجب أن تكون مثل 10M أو 5M/20M");

            return $"{NormalizeSpeedPart(parts[0])}/{NormalizeSpeedPart(parts[1])}";
        }

        /// <summary>
        /// وحداتٌ تحملُ شرطةً في اسمِها («2Mb/s» كما تكتبُها الباقاتُ في القاعدةِ)، فلا تُترجَمُ
        /// إلا مرّةً واحدةً في السلسلةِ كلِّها ولا يبقى منها شيءٌ عندَ تقسيمِ «رفعٍ/تنزيلٍ».
        /// </summary>
        private static readonly (string Token, string Unit)[] RateUnitTokens =
        {
            ("Mbit/s", "M"), ("Mb/s", "M"), ("Mbps", "M"),
            ("Kbit/s", "k"), ("Kb/s", "k"), ("Kbps", "k"),
        };

        private static string NormalizeSpeedPart(string value)
        {
            var normalized = value.Trim();
            foreach (var (token, canonical) in RateUnitTokens)
                normalized = normalized.Replace(token, canonical, StringComparison.OrdinalIgnoreCase);
            normalized = normalized.Replace(" ", "");

            // يقبل RouterOS أرقاماً بوحدة k أو M أو G؛ وعند غياب الوحدة
            // نتعامل معها كميغابت للحفاظ على سلوك النظام السابق.
            var match = Regex.Match(normalized, @"^(?<rate>\d+(?:[\.,]\d+)?)(?<unit>[kKmMgG]?)$");
            if (!match.Success)
                throw new ArgumentException($"صيغة السرعة غير صالحة: {value}");

            var rateText = match.Groups["rate"].Value.Replace(',', '.');
            if (!decimal.TryParse(rateText, NumberStyles.Number, CultureInfo.InvariantCulture, out var rate) || rate <= 0)
                throw new ArgumentException($"قيمة السرعة غير صالحة: {value}");

            var unit = match.Groups["unit"].Value;
            if (unit is "g" or "G")
            {
                // وثائق RouterOS تحدد k وM؛ حوّل G إلى M بدلاً من تمرير
                // قيمة قد لا يتعرف عليها بعض الإصدارات.
                rate *= 1000;
                unit = "M";
            }
            else if (unit is "k" or "K")
            {
                unit = "k";
            }
            else
            {
                unit = "M";
            }

            return $"{rate.ToString("0.###", CultureInfo.InvariantCulture)}{unit}";
        }

        // ========== هل العميل متصل الآن؟ (من radacct) ==========
        public async Task<bool> IsUserOnline(string username)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                await using var cmd = new MySqlCommand(
                    @"SELECT COUNT(*) FROM radacct
                      WHERE username = @u AND acctstoptime IS NULL",
                    conn);
                cmd.Parameters.AddWithValue("@u", username);

                var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                return count > 0;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "IsUserOnline failed: {User}", username);
                return false;
            }
        }

        /// <summary>مطابقة مرنة لاسم المستخدم مع مفاتيح جلسات radacct</summary>
        public bool TryFindOnlineSession(
            Dictionary<string, OnlineSessionInfo> map,
            string username,
            out OnlineSessionInfo session)
        {
            session = null;
            if (map == null || string.IsNullOrWhiteSpace(username))
                return false;

            if (map.TryGetValue(username, out session) && session != null)
                return true;

            var shortName = username.Contains('@') ? username.Split('@')[0] : username;
            foreach (var kv in map)
            {
                var k = kv.Key ?? "";
                var kShort = k.Contains('@') ? k.Split('@')[0] : k;
                if (string.Equals(k, username, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(kShort, shortName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(k, shortName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(kShort, username, StringComparison.OrdinalIgnoreCase))
                {
                    session = kv.Value;
                    return session != null;
                }
            }
            return false;
        }

        // ========== جلب كل المستخدمين المتصلين حالياً ==========
        public async Task<Dictionary<string, OnlineSessionInfo>> GetOnlineUsers()
            => (await GetOnlineUsersWithReadFlagAsync()).Sessions;

        /// <summary>
        /// القوائمُ الحيّةُ بلا راوترَ يستجيب تُقرأُ من radacct، فلا يُبنىَ حكمٌ على
        /// اسمٍ لا يظهرُ هنا قبلَ أن يُقالَ هل قرأنا الجدولَ أصلاً. الاستثناءُ في
        /// الأسفلِ يبتلعُ نفسَهُ ليُبقيَ الصفحَةَ عاملةً، ورايةُ القراءةِ هي التي
        /// تفرقُ «لا أحدَ متصلٌ» عن «لم نستطعْ أن نعرفَ».
        /// </summary>
        public async Task<(Dictionary<string, OnlineSessionInfo> Sessions, bool WasRead)> GetOnlineUsersWithReadFlagAsync()
        {
            var result = new Dictionary<string, OnlineSessionInfo>(StringComparer.OrdinalIgnoreCase);
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                await using var cmd = new MySqlCommand(
                    @"SELECT username, framedipaddress, callingstationid,
                             acctstarttime, nasipaddress, acctsessionid
                      FROM radacct
                      WHERE acctstoptime IS NULL
                      ORDER BY acctstarttime DESC",
                    conn);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var user = reader.GetString(0);
                    if (!result.ContainsKey(user))
                    {
                        result[user] = new OnlineSessionInfo
                        {
                            Username = user,
                            FramedIp = reader.IsDBNull(1) ? null : reader.GetString(1),
                            MacAddress = reader.IsDBNull(2) ? null : reader.GetString(2),
                            StartTime = reader.IsDBNull(3) ? null : reader.GetDateTime(3),
                            NasIp = reader.IsDBNull(4) ? null : reader.GetString(4),
                            SessionId = reader.IsDBNull(5) ? null : reader.GetString(5)
                        };
                    }
                }
                return (result, true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetOnlineUsers failed");
            }
            return (result, false);
        }

        // ========== فصل الجلسة (إغلاق محاسبي + Reject) ==========
        /// <summary>
        /// إغلاق حلقةٍ محاسبيةٍ واحدةٍ بعمرٍ يكفي: المفتاحُ هو الهدفُ لا اسمُ المستخدم،
        /// وشرطُ «لم تُغلَقْ» وشرطُ «صمتَتِ المحاسبةُ» داخلَ العبارةِ لا خارجَها.
        ///
        /// لماذا لا يكفي `WHERE username = …`؟ لأنَّهُ يُغلقُ كلَّ أسطرِ الاسمِ — منهُا خطٌّ
        /// على برجٍ آخرَ لم يُسأَلْ، ومنهُا جلسةٌ بدأتْ بعدَ لقطةِ الراوترِ بثوانٍ. البندُ 2.6
        /// كلُّهُ قائمٌ على أنَّ الإغلاقَ فرديٌّ ومُثبَتٌ: لا سطرَ يُقفلُ بغيرِ مفتاحِهِ، ولا
        /// سطرَ لم يصمتْ مهلتَهُ بساعةِ القاعدةِ نفسِها لا بساعةِ الحاويةِ. المقياسُ
        /// `acctupdatetime` (وإلا البدايةُ): هو آخرُ ما سمعَهُ المحاسبُ من الجلسةِ، والمحاسبةُ
        /// عندَنا دوريةٌ بالوقتِ (Acct-Interim-Interval=60 في Access-Accept)، فصمتٌ طويلٌ
        /// علامةُ انقطاعٍ فعليةٍ — لا دليلٌ عليهِ، لأنَّ نفقاً ساقطاً يَصِمُ أسطرَ أبراجٍ
        /// كاملةٍ وجلساتُها حيّةٌ على الهواءِ.
        ///
        /// لا تُختلَعُ هنا دقائقُ الجلسةِ ولا بايتاتُها: Stop الحقيقيُّ يحملُ عدّادَ الراوترِ،
        /// ومن يكتبُ مدةً عندَ الإغلاقِ يُحاسبُ مشتركاً على وقتٍ لم يُمضِه. رجوعُ صفرٍ يعني
        /// أنَّ الشبكةَ سبقتْنا بسطرِ Stop أو أنَّ السطرَ لم يصمتْ بعدُ — «لم يُغلَقْ منّا»
        /// لا «فشلتِ الكتابةُ».
        /// </summary>
        public async Task<int> CloseGhostSessionAsync(
            long radAcctId, int quietMinutes, string terminateCause = StaleSessionPolicy.DefaultTerminateCause)
        {
            if (!HasDatabase || radAcctId <= 0) return 0;
            var quiet = StaleSessionPolicy.ClampStaleMinutes(quietMinutes);
            var cause = StaleSessionPolicy.NormalizeCause(terminateCause);
            await using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = new MySqlCommand(
                @"UPDATE radacct SET acctstoptime = NOW(),
                  acctterminatecause = @cause
                  WHERE radacctid = @id AND acctstoptime IS NULL
                    AND acctstarttime IS NOT NULL
                    AND COALESCE(acctupdatetime, acctstarttime) <= NOW() - INTERVAL @quiet MINUTE", conn);
            cmd.Parameters.AddWithValue("@id", radAcctId);
            cmd.Parameters.AddWithValue("@quiet", quiet);
            cmd.Parameters.AddWithValue("@cause", cause);
            return await cmd.ExecuteNonQueryAsync();
        }

        /// <summary>
        /// الأسطرُ المفتوحةُ في radacct بمفاتيحِها: المُغلِقُ لا يعملُ بالاسمِ، و«كم سطرٌ
        /// بلا إغلاقٍ» سؤالٌ يُجابُ عنهُ بعدٍّ لا بسردِ دفترٍ في الاستجابةِ.
        /// </summary>
        public async Task<List<OpenRadacctRow>> GetOpenRadacctRowsAsync(int take)
        {
            var rows = new List<OpenRadacctRow>();
            if (!HasDatabase || take <= 0) return rows;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    @"SELECT radacctid, username, nasipaddress, framedipaddress,
                             acctstarttime, acctupdatetime, acctsessiontime
                      FROM radacct
                      WHERE acctstoptime IS NULL
                      ORDER BY acctstarttime ASC, radacctid ASC
                      LIMIT @take", conn);
                cmd.Parameters.AddWithValue("@take", take);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    rows.Add(new OpenRadacctRow
                    {
                        Id = r.IsDBNull(0) ? 0 : Convert.ToInt64(r.GetValue(0)),
                        Username = r.IsDBNull(1) ? null : r.GetString(1),
                        NasIp = r.IsDBNull(2) ? null : r.GetString(2),
                        Ip = r.IsDBNull(3) ? null : r.GetString(3),
                        StartedAt = r.IsDBNull(4) ? null : r.GetDateTime(4),
                        LastUpdate = r.IsDBNull(5) ? null : r.GetDateTime(5),
                        SessionSeconds = r.IsDBNull(6) ? null : Convert.ToInt64(r.GetValue(6))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetOpenRadacctRowsAsync failed");
            }
            return rows;
        }

        /// <summary>سطرٌ مفتوحٌ في radacct، بالأسئلةِ التي تُطلَبُ قبلَ أيِّ إغلاقٍ فقط.</summary>
        public class OpenRadacctRow
        {
            public long Id { get; set; }
            public string Username { get; set; }
            public string NasIp { get; set; }
            public string Ip { get; set; }
            public DateTime? StartedAt { get; set; }
            public DateTime? LastUpdate { get; set; }
            public long? SessionSeconds { get; set; }
        }

        /// <summary>
        /// إغلاق محاسبي لجلسات الاسم كلِّها بـ Admin-Reset. بقيَ للوحةِ الجلساتِ حيثُ
        /// يريدُ الموظفُ قطعَ اسمٍ بعينِهِ، وهو ليس مُغلِقَ البائتةِ: هذا يُغلِقُ ما لم
        /// يُثبَتَ غيابُهُ من الراوترِ، وذاك يُغلِقُ بقرارِ موظفٍ على الاسمِ كلِّهِ.
        /// </summary>
        public async Task<int> CloseOpenSessions(string username)
        {
            await using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = new MySqlCommand(
                @"UPDATE radacct SET acctstoptime = NOW(),
                  acctterminatecause = 'Admin-Reset'
                  WHERE username = @u AND acctstoptime IS NULL", conn);
            cmd.Parameters.AddWithValue("@u", username);
            return await cmd.ExecuteNonQueryAsync();
        }

        /// <summary>disableUser=false فقط غلق الجلسة بدون تعطيل المستخدم (لتغيير السرعة ثم إعادة الاتصال)</summary>
        public async Task<bool> DisconnectUser(string username, bool disableUser = true)
        {
            try
            {
                await CloseOpenSessions(username);

                // الردُّ كانَ صواباً دائماً ولو رُمِيَ سطرُ الرفضِ: الحلقةُ والمسارُ اليدويُّ
                // يسمعانِ «فُصلَ وعُطِّلَ» والبطاقةُ تَقبلُ الدخولَ في اليومِ التالي.
                if (disableUser && !await DisableUser(username))
                {
                    _logger.LogWarning("فصلُ {User}: أُغلقتِ الجلسةُ لكنَّ سطرَ Auth-Type Rejectِ لم يصلْ — البطاقةُ ما تزالُ تَقبلُ الدخولَ.", username);
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "DisconnectUser failed: {User}", username);
                return false;
            }
        }

        public async Task<object> GetUserUsage(string username)
        {
            long sessionIn = 0, sessionOut = 0, totalIn = 0, totalOut = 0;
            DateTime? sessionStart = null;
            string framedIp = null, mac = null;
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                await using (var cmd = new MySqlCommand(
                    @"SELECT IFNULL(SUM(acctinputoctets),0), IFNULL(SUM(acctoutputoctets),0)
                      FROM radacct WHERE username=@u AND acctstoptime IS NULL", conn))
                {
                    cmd.Parameters.AddWithValue("@u", username);
                    await using var r = await cmd.ExecuteReaderAsync();
                    if (await r.ReadAsync())
                    {
                        sessionIn = r.GetInt64(0);
                        sessionOut = r.GetInt64(1);
                    }
                }

                await using (var cmd = new MySqlCommand(
                    @"SELECT IFNULL(SUM(acctinputoctets),0), IFNULL(SUM(acctoutputoctets),0)
                      FROM radacct WHERE username=@u", conn))
                {
                    cmd.Parameters.AddWithValue("@u", username);
                    await using var r = await cmd.ExecuteReaderAsync();
                    if (await r.ReadAsync())
                    {
                        totalIn = r.GetInt64(0);
                        totalOut = r.GetInt64(1);
                    }
                }

                await using (var cmd = new MySqlCommand(
                    @"SELECT framedipaddress, callingstationid, acctstarttime
                      FROM radacct WHERE username=@u AND acctstoptime IS NULL
                      ORDER BY acctstarttime DESC LIMIT 1", conn))
                {
                    cmd.Parameters.AddWithValue("@u", username);
                    await using var r = await cmd.ExecuteReaderAsync();
                    if (await r.ReadAsync())
                    {
                        framedIp = r.IsDBNull(0) ? null : r.GetString(0);
                        mac = r.IsDBNull(1) ? null : r.GetString(1);
                        sessionStart = r.IsDBNull(2) ? null : r.GetDateTime(2);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetUserUsage failed: {User}", username);
            }

            long sessionTotal = sessionIn + sessionOut;
            long grandTotal = totalIn + totalOut;

            return new
            {
                username,
                sessionInputBytes = sessionIn,
                sessionOutputBytes = sessionOut,
                sessionTotalBytes = sessionTotal,
                totalInputBytes = totalIn,
                totalOutputBytes = totalOut,
                totalBytes = grandTotal,
                sessionStart,
                framedIp,
                mac,
                sessionTotalHuman = FormatBytes(sessionTotal),
                totalHuman = FormatBytes(grandTotal)
            };
        }

        public async Task<string> GetRateLimit(string username)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new MySqlCommand(
                    "SELECT value FROM radreply WHERE username=@u AND attribute='Mikrotik-Rate-Limit' LIMIT 1",
                    conn);
                cmd.Parameters.AddWithValue("@u", username);
                var o = await cmd.ExecuteScalarAsync();
                return o == null ? null : o.ToString();
            }
            catch { return null; }
        }

        public async Task<string> GetRateLimitInTransactionAsync(
            MySqlConnection connection, MySqlTransaction transaction, string username)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("Username is required.", nameof(username));

            await using var cmd = new MySqlCommand(
                "SELECT value FROM radreply WHERE username=@u AND attribute='Mikrotik-Rate-Limit' LIMIT 1 FOR UPDATE",
                connection, transaction);
            cmd.Parameters.AddWithValue("@u", username);
            var value = await cmd.ExecuteScalarAsync();
            return value?.ToString();
        }

        private static string FormatBytes(long bytes)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return string.Format("{0:0.##} {1}", v, u[i]);
        }

        public async Task<string> GetCleartextPassword(string username)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();

                await using var cmd = new MySqlCommand(
                    @"SELECT value FROM radcheck
                      WHERE username = @u AND attribute = 'Cleartext-Password'
                      LIMIT 1",
                    conn);
                cmd.Parameters.AddWithValue("@u", username);

                var result = await cmd.ExecuteScalarAsync();
                return result?.ToString();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetCleartextPassword failed: {User}", username);
                return null;
            }
        }
    }
}
