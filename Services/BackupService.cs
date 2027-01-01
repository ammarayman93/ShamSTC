using MySql.Data.MySqlClient;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;

namespace ISPSystem.Services
{
    public class BackupService
    {
        private readonly string _connectionString;
        private readonly string _backupPath;
        private readonly int _retentionDays;

        public BackupService(string connectionString, string backupDirectory = null, int retentionDays = 30)
        {
            _connectionString = connectionString;
            _retentionDays = retentionDays > 0 ? retentionDays : 30;

            _backupPath = string.IsNullOrWhiteSpace(backupDirectory)
                ? Path.Combine(Directory.GetCurrentDirectory(), "Backups")
                : backupDirectory;

            if (!Directory.Exists(_backupPath))
                Directory.CreateDirectory(_backupPath);
        }

        public string BackupDirectory => _backupPath;
        public int RetentionDays => _retentionDays;

        public async Task<string> CreateBackupAsync(string outputDirectory = null)
        {
            var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            // اسمٌ فريدٌ لكل طلب: الزرُّ قد يُضغط مرّتين في الثانية ذاتها، فملفٌ باسمٍ
            // ثابتٍ يجعلُ التنزيلَ الثاني يقرأ نصفَ نسخةِ الأول أو يحذفها.
            var fileName = $"backup_{timestamp}_{Guid.NewGuid().ToString("N").Substring(0, 8)}.sql";
            var targetDir = string.IsNullOrWhiteSpace(outputDirectory) ? _backupPath : outputDirectory;
            if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
            var filePath = Path.Combine(targetDir, fileName);

            try
            {
                var builder = new MySqlConnectionStringBuilder(_connectionString);
                var database = builder.Database;
                var user = string.IsNullOrEmpty(builder.UserID) ? "root" : builder.UserID;
                var password = builder.Password ?? "";
                var server = string.IsNullOrEmpty(builder.Server) ? "mysql" : builder.Server;
                var port = builder.Port == 0 ? 3306u : builder.Port;

                var mysqldump = FindTool("mysqldump");
                if (mysqldump == null)
                    throw new Exception("mysqldump غير موجود داخل الحاوية. ثبّت default-mysql-client في Dockerfile.");

                var generatedColumns = await GetGeneratedColumnsAsync(builder);

                var psi = new ProcessStartInfo
                {
                    FileName = mysqldump,
                    Arguments = $"--host={server} --port={port} --user={user} --single-transaction --routines --triggers --events --complete-insert{GtidPurgedFlag(mysqldump)} {database}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                // تجنب مشاكل الرموز الخاصة في كلمة المرور داخل سطر الأوامر
                psi.Environment["MYSQL_PWD"] = password;

                using var process = new Process { StartInfo = psi };
                process.Start();

                await using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
                await using (var writer = new StreamWriter(fs, new UTF8Encoding(false)) { NewLine = "\n" })
                {
                    var stderrTask = process.StandardError.ReadToEndAsync();
                    await CopyDumpFilteringGeneratedColumnsAsync(process.StandardOutput.BaseStream, writer, generatedColumns);
                    await writer.FlushAsync();
                    await process.WaitForExitAsync();
                    var error = await stderrTask;

                    if (process.ExitCode != 0)
                    {
                        if (File.Exists(filePath)) File.Delete(filePath);
                        throw new Exception($"Backup failed (exit {process.ExitCode}): {error}");
                    }
                }

                if (!File.Exists(filePath) || new FileInfo(filePath).Length == 0)
                    throw new Exception("تم إنشاء ملف النسخة لكنه فارغ.");

                return filePath;
            }
            catch (Exception ex)
            {
                throw new Exception($"Backup error: {ex.Message}", ex);
            }
        }

        public async Task<string> RestoreBackupAsync(string backupFilePath)
        {
            if (string.IsNullOrWhiteSpace(backupFilePath) || !File.Exists(backupFilePath))
                throw new Exception("ملف الاستعادة غير موجود.");

            // الملف المرفوع قد يكون مضغوطاً (نسخةُ .sql.gz من مجلد النسخ أو من اللوحة)،
            // وmysql لا يقرأ الثنائيّ: يُفكّ أولاً إلى ملفٍ مؤقتٍ يُحذف في النهاية.
            string unpacked = null;
            try
            {
                var builder = new MySqlConnectionStringBuilder(_connectionString);
                var database = builder.Database;
                var user = string.IsNullOrEmpty(builder.UserID) ? "root" : builder.UserID;
                var password = builder.Password ?? "";
                var server = string.IsNullOrEmpty(builder.Server) ? "mysql" : builder.Server;
                var port = builder.Port == 0 ? 3306u : builder.Port;

                var mysql = FindTool("mysql");
                if (mysql == null)
                    throw new Exception("mysql client غير موجود داخل الحاوية. ثبّت default-mysql-client في Dockerfile.");

                var sqlPath = IsGzip(backupFilePath) ? GzipToTempSql(backupFilePath, out unpacked) : backupFilePath;
                var foreign = DumpTargetDatabases(sqlPath)
                    .Where(d => !string.Equals(d, database, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (foreign.Count > 0)
                    throw new Exception($"هذه النسخة كُتبت لقاعدةٍ اسمها \"{string.Join("، ", foreign)}\" وهي غير القاعدة الحالية \"{database}\": استعادتها ستكتب في قاعدةٍ أخرى وتترك هذه فارغة. راجع DB_NAME في .env أو استعدَّ بالأمر اليدويّ في §9.1 من DEPLOY-AR.md.");

                var psi = new ProcessStartInfo
                {
                    FileName = mysql,
                    Arguments = $"--host={server} --port={port} --user={user} {database}",
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.Environment["MYSQL_PWD"] = password;

                using var process = new Process { StartInfo = psi };
                process.Start();

                await using (var file = File.OpenRead(sqlPath))
                {
                    await file.CopyToAsync(process.StandardInput.BaseStream);
                    await process.StandardInput.BaseStream.FlushAsync();
                    process.StandardInput.Close();
                }

                var error = await process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();

                if (process.ExitCode != 0)
                    throw new Exception($"Restore failed (exit {process.ExitCode}): {error}");

                // نسخةٌ أقدمُ من الكودِ تعني مخططاً ناقصَ الأعمدةِ، والترقيةُ تجري عندَ
                // الإقلاعِ لا هنا — بلا إعادةِ تشغيلٍ يردُّ الدخولُ «Unknown column».
                return "تمتِ الاستعادةُ. إن كانتِ النسخةُ أقدمَ من هذا الكودِ فأشعِلِ التطبيقَ من جديدٍ قبلَ الدخولِ ليُتمَّ ترقيةَ المخططِ.";
            }
            catch (Exception ex)
            {
                throw new Exception($"Restore error: {ex.Message}", ex);
            }
            finally
            {
                if (unpacked != null && File.Exists(unpacked))
                {
                    try { File.Delete(unpacked); } catch { /* ملفٌ مؤقتٌ في /tmp */ }
                }
            }
        }

        private static bool IsGzip(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                return fs.ReadByte() == 0x1F && fs.ReadByte() == 0x8B;
            }
            catch { return false; }
        }

        private static string GzipToTempSql(string path, out string tempPath)
        {
            tempPath = BackupTempFiles.Create("unpack", ".sql");
            using (var inF = File.OpenRead(path))
            using (var gz = new GZipStream(inF, CompressionMode.Decompress))
            using (var outF = File.Create(tempPath))
            {
                gz.CopyTo(outF);
            }
            return tempPath;
        }

        /// <summary>
        /// كلُّ القواعدِ التي يشير إليها الـ dump نفسُهُ (USE أو CREATE DATABASE/SCHEMA) بأيِّ
        /// والوقوفُ عند أولِ جدولٍ كان ثغرةً: ملفٌ يكتبُ USE في وسطِهِ ينتقلُ إلى
        /// قاعدةٍ أخرى بعدَ أن اجتازَ الفحصَ، والفحصُ يُفترضُ أن يسألَ كلَّ الملفِ لا رأسَهُ.
        /// نسخةُ المنتجِ لا تحملُ USE أصلاً (mysqldump بغيرِ --databases)، فلا يُكلَّفُ شيءٌ هنا.
        /// </summary>
        private static List<string> DumpTargetDatabases(string sqlPath)
        {
            var found = new List<string>();
            try
            {
                using var reader = new StreamReader(sqlPath, Encoding.UTF8);
                string line;
                long guard = 0;
                while ((line = reader.ReadLine()) != null && guard++ < 4_000_000)
                {
                    var head = line.TrimStart();
                    // سطرٌ لا يبدأُ بـ USE أو CREATE لا يُقرأُ له نمطٌ: أسطرُ INSERT في
                    // نصِّ mysqldump تجعلُ النمطَ على كلِّ سطرٍ كلفةً بلا فائدة، وقد تحملُ
                    // الكلمةَ داخلَ نصٍّ مقصوصٍ فيُخترعُ منها قاعدةٌ وهمية.
                    if (!head.StartsWith("USE", StringComparison.OrdinalIgnoreCase) &&
                        !head.StartsWith("CREATE", StringComparison.OrdinalIgnoreCase)) continue;
                    // الفاصلةُ بعدَ USE شرطٌ صريحٌ: بغيرِها كان النمطُ يطلبُ المعرّفَ ملاصقاً
                    // للكلمةِ فلا تُطابَقُ صورةٌ منها قط، ويَمُرُّ «USE other_db» ملغياً حاجزَ
                    // الاستعادةِ كلّه. و«USED BY» لا تمرُّ لأنَّ المعرّفَ لا يبدأُ بمسافة.
                    var m = System.Text.RegularExpressions.Regex.Match(line,
                        @"^\s*(?:USE\s+|CREATE\s+(?:DATABASE|SCHEMA)\s*(?:/\*[^*]*\*/\s*)?)(?:IF\s+NOT\s+EXISTS\s+)?`?([A-Za-z0-9_$]+)`?",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success && !found.Any(f => string.Equals(f, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
                        found.Add(m.Groups[1].Value);
                }
            }
            catch { /* الفحصُ احتياطٌ لا حكم: لا يمنعُ استعادةً سليمة */ }
            return found;
        }

        /// <summary>
        /// احتفاظُ النسخ: يُرجِع عددَ ما حُذف. النمطُ السابقُ كان "backup_*.sql" وحده
        /// بينما الملفاتُ الفعليةُ .sql و.sql.gz و.sql.gz.enc — فكان العدّادُ يسألُ عن
        /// أسماءٍ لا توجد، وتمضي المدّةُ بلا حذفٍ ولا تبليغ. والأقدميةُ تُقاسُ بوقتِ
        /// الكتابةِ بـUTC: وقتُ الحاوية محليٌّ (دمشق) وتاريخُ creationِ على لينكس تقدير.
        /// </summary>
        public Task<int> CleanOldBackupsAsync(int? daysToKeep = null)
        {
            var days = daysToKeep ?? _retentionDays;
            var cutoff = DateTime.UtcNow.AddDays(-days);
            if (!Directory.Exists(_backupPath))
                return Task.FromResult(0);

            var removed = 0;
            foreach (var pattern in new[] { "backup_*.sql", "backup_*.sql.gz", "backup_*.sql.gz.enc" })
            {
                foreach (var file in Directory.GetFiles(_backupPath, pattern))
                {
                    if (File.GetLastWriteTimeUtc(file) >= cutoff) continue;
                    try
                    {
                        File.Delete(file);
                        removed++;
                    }
                    catch
                    {
                        // ملفٌ مقفلٌ أو قرصٌ يرفض: لا تُسقط الدورةُ بأكملها لأجلِ سطرٍ واحد
                    }
                }
            }
            return Task.FromResult(removed);
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> GtidFlagCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string>();

        // عميل MariaDB لا يعرف --set-gtid-purged، وتمريره يُفشل النسخة كلها (exit 7).
        // عميل Oracle يحتاجه على خوادم mGR. لذا يُقرَّر مرةً واحدةً لكلّ تنفيذ.
        private static string GtidPurgedFlag(string mysqldumpPath)
        {
            return GtidFlagCache.GetOrAdd(mysqldumpPath, DetectGtidFlag);
        }

        private static string DetectGtidFlag(string mysqldumpPath)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = mysqldumpPath,
                    Arguments = "--version",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };

                using var process = Process.Start(psi);
                if (process == null) return "";

                // قراءتان متزامنتان وإلا ماتت العمليةُ عند امتلاء مخزن stderr.
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!Task.WhenAll(stdout, stderr).Wait(TimeSpan.FromSeconds(5)) || !process.WaitForExit(1000))
                {
                    try { process.Kill(); } catch { /* أفضل من تعليق النسخة */ }
                    return "";
                }

                var output = stdout.Result + stderr.Result;
                if (string.IsNullOrWhiteSpace(output)) return "";

                return output.Contains("MariaDB", StringComparison.OrdinalIgnoreCase)
                    ? ""
                    : " --set-gtid-purged=OFF";
            }
            catch
            {
                // تعذّر التعرّف: الخيار الآمن هو عدم تمريره، فالنسخُ بدونه يتمّ وقاعدةُ الإنتاج لا تستخدم GTID.
                return "";
            }
        }

        internal static async Task<Dictionary<string, List<string>>> GetGeneratedColumnsAsync(MySqlConnectionStringBuilder builder)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var conn = new MySqlConnection(builder.ConnectionString);
                await conn.OpenAsync();
                using var cmd = new MySqlCommand(
                    "SELECT TABLE_NAME, COLUMN_NAME FROM information_schema.COLUMNS " +
                    "WHERE TABLE_SCHEMA = DATABASE() AND " +
                    "GENERATION_EXPRESSION IS NOT NULL AND GENERATION_EXPRESSION <> '' " +
                    "ORDER BY TABLE_NAME, ORDINAL_POSITION", conn);
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var table = reader.GetString(0);
                    if (!map.TryGetValue(table, out var cols))
                    {
                        cols = new List<string>();
                        map[table] = cols;
                    }
                    cols.Add(reader.GetString(1));
                }
            }
            catch
            {
                // فحصُ الأعمدةِ المولّدةِ تحسينٌ للتوافقِ؛ لا يُسقط النسخةَ إن تعذّر.
            }
            return map;
        }

        internal static async Task CopyDumpFilteringGeneratedColumnsAsync(
            Stream source, TextWriter writer, Dictionary<string, List<string>> generatedByTable)
        {
            using var reader = new StreamReader(source, new UTF8Encoding(false), false, 64 * 1024, leaveOpen: true);
            string line;
            var pending = new StringBuilder();
            var inGeneratedInsert = false;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                if (inGeneratedInsert)
                {
                    pending.Append('\n').Append(line);
                    if (line.TrimEnd().EndsWith(";", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync(RewriteGeneratedColumnInserts(pending.ToString(), generatedByTable));
                        pending.Clear();
                        inGeneratedInsert = false;
                    }
                    continue;
                }
                if (StartsGeneratedColumnInsert(line, generatedByTable))
                {
                    pending.Clear().Append(line);
                    if (line.TrimEnd().EndsWith(";", StringComparison.Ordinal))
                        await writer.WriteLineAsync(RewriteGeneratedColumnInserts(line, generatedByTable));
                    else
                        inGeneratedInsert = true;
                    continue;
                }
                await writer.WriteLineAsync(line);
            }
            if (inGeneratedInsert)
                await writer.WriteLineAsync(RewriteGeneratedColumnInserts(pending.ToString(), generatedByTable));
        }

        internal static bool StartsGeneratedColumnInsert(string line, Dictionary<string, List<string>> generatedByTable)
        {
            const string prefix = "INSERT INTO `";
            if (generatedByTable.Count == 0 || !line.StartsWith(prefix, StringComparison.Ordinal)) return false;
            var tableEnd = line.IndexOf('`', prefix.Length);
            if (tableEnd < 0) return false;
            var table = line.Substring(prefix.Length, tableEnd - prefix.Length);
            return generatedByTable.ContainsKey(table) && line.IndexOf('(', tableEnd + 1) > 0;
        }

        internal static string RewriteGeneratedColumnInserts(string line, Dictionary<string, List<string>> generatedByTable)
        {
            const string prefix = "INSERT INTO `";
            if (generatedByTable.Count == 0 || !line.StartsWith(prefix, StringComparison.Ordinal)) return line;

            var tableEnd = line.IndexOf('`', prefix.Length);
            if (tableEnd < 0) return line;
            var table = line.Substring(prefix.Length, tableEnd - prefix.Length);
            if (!generatedByTable.TryGetValue(table, out var generatedColumns)) return line;

            var p = line.IndexOf('(', tableEnd + 1);
            if (p < 0) return line;
            p++;
            var columns = new List<string>();
            while (p < line.Length && line[p] != ')')
            {
                if (line[p] == '`')
                {
                    p++;
                    var name = new StringBuilder();
                    var closed = false;
                    while (p < line.Length)
                    {
                        if (line[p] == '`')
                        {
                            if (p + 1 < line.Length && line[p + 1] == '`')
                            {
                                name.Append('`');
                                p += 2;
                                continue;
                            }
                            p++;
                            closed = true;
                            break;
                        }
                        name.Append(line[p++]);
                    }
                    if (!closed) return line;
                    columns.Add(name.ToString());
                }
                else p++;
            }
            if (p >= line.Length) return line;
            p++;
            var valuesAt = line.IndexOf("VALUES", p, StringComparison.Ordinal);
            if (valuesAt < 0) return line;
            p = valuesAt + 6;
            while (p < line.Length && line[p] == ' ') p++;

            var skip = new HashSet<int>();
            for (var c = 0; c < columns.Count; c++)
                if (generatedColumns.Contains(columns[c], StringComparer.OrdinalIgnoreCase))
                    skip.Add(c);
            if (skip.Count == 0) return line;

            var sb = new StringBuilder(line.Length);
            sb.Append(prefix).Append(table).Append("` (");
            var wroteCol = false;
            for (var c = 0; c < columns.Count; c++)
            {
                if (skip.Contains(c)) continue;
                if (wroteCol) sb.Append(", ");
                sb.Append('`').Append(columns[c].Replace("`", "``")).Append('`');
                wroteCol = true;
            }
            sb.Append(") VALUES ");

            while (p < line.Length)
            {
                if (line[p] != '(')
                {
                    sb.Append(line[p++]);
                    continue;
                }
                sb.Append('(');
                p++;
                var valueIndex = 0;
                var wroteValue = false;
                while (p < line.Length)
                {
                    if (line[p] == ')')
                    {
                        sb.Append(')');
                        p++;
                        break;
                    }
                    var start = p;
                    while (p < line.Length)
                    {
                        if (line[p] == '\'')
                        {
                            p++;
                            while (p < line.Length)
                            {
                                if (line[p] == '\\') { p += p + 1 < line.Length ? 2 : 1; continue; }
                                if (line[p] == '\'') { p++; break; }
                                p++;
                            }
                            continue;
                        }
                        if (line[p] == ',' || line[p] == ')') break;
                        p++;
                    }
                    if (!skip.Contains(valueIndex))
                    {
                        if (wroteValue) sb.Append(',');
                        sb.Append(line, start, p - start);
                        wroteValue = true;
                    }
                    valueIndex++;
                    if (p < line.Length && line[p] == ',') p++;
                }
            }
            return sb.ToString();
        }

        private static string FindTool(string name)
        {
            // Linux / Docker
            var linuxPaths = new[]
            {
                $"/usr/bin/{name}",
                $"/usr/local/bin/{name}",
                name // PATH
            };
            foreach (var p in linuxPaths)
            {
                try
                {
                    if (p == name) return name;
                    if (File.Exists(p)) return p;
                }
                catch { /* ignore */ }
            }

            // Windows (تطوير محلي)
            var win = $@"C:\Program Files\MySQL\MySQL Server 8.0\bin\{name}.exe";
            if (File.Exists(win)) return win;

            return null;
        }
    }
}