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

                var psi = new ProcessStartInfo
                {
                    FileName = mysqldump,
                    Arguments = $"--host={server} --port={port} --user={user} --single-transaction --routines --triggers --events{GtidPurgedFlag(mysqldump)} {database}",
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
                await using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    var stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(fs);
                    var stderrTask = process.StandardError.ReadToEndAsync();
                    await Task.WhenAll(stdoutTask, process.WaitForExitAsync());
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
                var dumpDatabase = DumpTargetDatabase(sqlPath);
                if (dumpDatabase != null && !string.Equals(dumpDatabase, database, StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"هذه النسخة كُتبت لقاعدةٍ اسمها \"{dumpDatabase}\" وهي غير القاعدة الحالية \"{database}\": استعادتها ستكتب في قاعدةٍ أخرى وتترك هذه فارغة. راجع DB_NAME في .env أو استعدَّ بالأمر اليدويّ في §9.1 من DEPLOY-AR.md.");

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

        /// <summary>اسم القاعدة الذي يشير إليه الـ dump نفسه (USE أو CREATE DATABASE)، أو null إن تركها للمتصل.</summary>
        private static string DumpTargetDatabase(string sqlPath)
        {
            try
            {
                using var reader = new StreamReader(sqlPath, Encoding.UTF8);
                string line;
                int guard = 0;
                while ((line = reader.ReadLine()) != null && guard++ < 200000)
                {
                    if (line.StartsWith("/*") || line.StartsWith("--") || line.StartsWith("/*!")) continue;
                    // mysqldump --databases يكتبُ إمّا  USE `db`  أو
                    // CREATE DATABASE /*!32312 IF NOT EXISTS*/ `db`: التعليقُ الداخليُّ
                    // جزءٌ من السطرِ لا حاجزٌ عنهُ، فالكلمةُ المفتاحيةُ وحدُها لا تكفي.
                    var m = System.Text.RegularExpressions.Regex.Match(line,
                        @"^\s*(?:USE|CREATE\s+(?:DATABASE|SCHEMA)\s*(?:/\*[^*]*\*/\s*)?)(?:IF\s+NOT\s+EXISTS\s+)?`?([A-Za-z0-9_$]+)`?",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success) return m.Groups[1].Value;
                    // الجداولُ بدأتَ: لا USE بعدَ الآن، والفحصُ انتهى.
                    if (line.StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }
            catch { /* الفحصُ احتياطٌ لا حكم: لا يمنع استعادةً سليمة */ }
            return null;
        }

        /// <summary>
        /// احتفاظُ النسخ: يُرجِع عددَ ما حُذف. النمطُ السابقُ كان "backup_*.sql" وحده
        /// بينما الملفاتُ الفعليةُ .sql و.sql.gz و.sql.gz.enc — فكان العدّادُ يسألُ عن
        /// أسماءٍ لا توجد، وتمضي المدّةُ بلا حذفٍ ولا تبليغ. والأقدميةُ تُقاسُ بوقتِ
        /// الكتابةِ بـUTC: وقتُ الحاوية محليٌّ (دمشق) وتاريخُcreationِ على لينكس تقدير.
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