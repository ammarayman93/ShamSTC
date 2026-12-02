#nullable disable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using ISPSystem.Data;
using ISPSystem.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ISPSystem.Services
{
    /// <summary>
    /// حالُ الجلسةِ الحيّةِ على الراوترِ بعدَ كتابةٍ في سِرِّ PPP: تعطيلُ السِرِّ أو تغييرُ
    /// البروفايلِ لا يمسُّ جلسةً قائمةً، فالفاعلُ هو فصلُها. لا تُساوي «لا جلسةَ» بـ«لم تُفصَلْ».
    /// </summary>
    public enum PppSessionState
    {
        None,
        Dropped,
        Survived,
        Unknown
    }

    /// <summary>
    /// خدمة الاتصال بـ MikroTik API.
    /// تدعم جهاز افتراضي من الإعدادات + أجهزة متعددة من جدول MikroTikDevices
    /// (عبر VpnIp القادم من L2TP أو WireGuard).
    /// </summary>
    public class MikroTikService
    {
        private readonly string _host;
        private readonly string _username;
        private readonly string _password;
        private readonly int _port;
        private readonly int _timeout;
        private readonly int _connectTimeout;
        private readonly int _attempts;
        private readonly int _maxParallel;
        private readonly bool _enabled;
        private readonly ILogger<MikroTikService> _logger;
        private readonly AppDbContext _db;
        private readonly IMemoryCache _cache;
        private readonly RouterCircuitBreaker _breaker;
        private const string ActiveUsersCacheKey = "mikrotik-active-users-snapshot";

        public MikroTikService(
            IConfiguration config,
            ILogger<MikroTikService> logger,
            AppDbContext db,
            IMemoryCache cache,
            RouterCircuitBreaker breaker)
        {
            // الجهاز الافتراضي من الإعدادات (للتوافق مع الكود القديم).
            // Ip بلا قيمة افتراضية: عنوان مضمّن في الشيفرة يعني أن أي نسخة تجريب
            // تجرّب الكتابة على راوترٍ لا تعرفه.
            _host = (config["MikroTik:Ip"] ?? "").Trim();
            _username = config["MikroTik:User"] ?? "admin";
            _password = config["MikroTik:Pass"] ?? "";
            _port = config.GetValue<int>("MikroTik:ApiPort", 8728);
            _timeout = config.GetValue<int>("MikroTik:Timeout", 10000);
            _connectTimeout = Math.Max(1000, config.GetValue<int?>("MikroTik:ConnectTimeout") ?? 5000);
            _attempts = Math.Max(1, config.GetValue<int?>("MikroTik:Attempts") ?? 2);
            _maxParallel = Math.Max(1, config.GetValue<int?>("MikroTik:MaxParallel") ?? 6);
            // لا راوتر يُلمَس بضغطة تشغيل غافلة: التشغيل قرارٌ في الإعدادات لا افتراض.
            _enabled = config.GetValue<bool>("MikroTik:Enabled", false);
            _logger = logger;
            _db = db;
            _cache = cache;
            _breaker = breaker;
        }

        // =========================================================
        // سياق الاتصال (جهاز افتراضي أو جهاز محدد)
        // =========================================================

        private sealed class ConnInfo
        {
            public string Host { get; set; }
            public string Username { get; set; }
            public string Password { get; set; }
            public int Port { get; set; }
            public string Label { get; set; }
        }

        private ConnInfo DefaultConn()
        {
            if (string.IsNullOrWhiteSpace(_host))
                throw new Exception("لا جهاز مايكروتيك افتراضي مضبوط (MikroTik:Ip فارغ) — "
                    + "سجّل الراوتر في صفحة «أجهزة MikroTik» واربط العميل به");
            return new ConnInfo
            {
                Host = _host,
                Username = _username,
                Password = _password,
                Port = _port,
                Label = $"default({_host})"
            };
        }

        private static ConnInfo FromDevice(MikroTikDevice d)
        {
            if (d == null) throw new ArgumentNullException(nameof(d));
            var host = !string.IsNullOrWhiteSpace(d.VpnIp) ? d.VpnIp : d.IpAddress;
            if (string.IsNullOrWhiteSpace(host))
                throw new Exception($"الجهاز {d.Name} لا يحتوي على VpnIp أو IpAddress");
            // السرّ يفرغ بصمتٍ حين تُفقد حلقة مفاتيح Data Protection، والمضيّ به
            // معناه محاولة دخول بكلمة مرور فارغة على راوتر حيّ.
            if (string.IsNullOrEmpty(d.Password))
                throw new Exception($"كلمة مرور API لجهاز {d.Name} غير متاحة — أعد إدخالها من صفحة السيرفرات");
            return new ConnInfo
            {
                Host = host.Trim(),
                Username = string.IsNullOrWhiteSpace(d.Username) ? "admin" : d.Username,
                Password = d.Password,
                Port = d.ApiPort > 0 ? d.ApiPort : 8728,
                Label = $"{d.Name}({host})"
            };
        }

        /// <summary>جلب جهاز من قاعدة البيانات حسب المعرف</summary>
        public async Task<MikroTikDevice> GetDeviceAsync(int deviceId)
        {
            var device = await _db.MikroTikDevices.FindAsync(deviceId);
            if (device == null)
                throw new Exception($"جهاز MikroTik رقم {deviceId} غير موجود");
            if (!device.IsEnabled)
                throw new Exception($"جهاز MikroTik {device.Name} معطل");
            return device;
        }

        /// <summary>جلب الجهاز المرتبط بالعميل، أو الافتراضي إن لم يُحدد</summary>
        public async Task<MikroTikDevice> GetDeviceForClientAsync(int? mikroTikServerId)
        {
            if (mikroTikServerId == null || mikroTikServerId <= 0)
                return null; // استخدم الافتراضي
            return await GetDeviceAsync(mikroTikServerId.Value);
        }

        // =========================================================
        // إنشاء اتصال جديد مع MikroTik
        // =========================================================

        // Explicit read-only diagnostics remain available while normal router operations are disabled.
        /// <summary>
        /// فحص لا يكتب شيئاً: يدخل ويقرأ الهوية والإصدار ثم يُغلق.
        /// الإرجاع مهمّ — «متصل» وحدها لا تقول للمشغّل أنه وصل للراوتر الذي قصده،
        /// فعنوانٌ أُعيد استخدامه أو نفقٌ يصبّ في برجٍ آخر يبدو من الخارج حيّاً.
        /// </summary>
        public async Task<MikroTikProbeResult> TestConnectionAsync(MikroTikDevice device)
        {
            // المفتاح يطفئ كل لمسٍ للراوتر، والفحص منه: تشغيله وهو مطفأ يعني أن
            // «لا راوتر يُلمَس» كذبة في الإعدادات.
            if (!_enabled)
                throw new Exception("MikroTik API معطل من الإعدادات (MikroTik:Enabled=false) — لا يُفحص أي جهاز");

            // لا فحص للكلمة هنا: كلمة مرور فارغة قد تعني «لم تُدخل بعد» أو «تعذّر
            // فكّ تشفيرها بعد ضياع حلقة المفاتيح»، وFromDevice يقول الاحتمالين.
            var conn = FromDevice(device);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var client = new TcpClient();
            try
            {
                await client.ConnectAsync(conn.Host, conn.Port, timeout.Token);
                using var stream = client.GetStream();
                await RouterOsWire.LoginAsync(stream, conn.Username, conn.Password, conn.Label, timeout.Token);

                await RouterOsWire.WriteSentenceAsync(stream, new[] { "/system/identity/print", "=.proplist=name" }, timeout.Token);
                var identity = await RouterOsWire.ReadResponseAsync(stream, timeout.Token);
                var name = GetDataRows(identity).FirstOrDefault()
                    ?.FirstOrDefault(kv => kv.Key == "name").Value;
                if (!identity.Any(s => s.FirstOrDefault() == "!done") ||
                    identity.Any(s => s.FirstOrDefault() is "!trap" or "!fatal") ||
                    string.IsNullOrWhiteSpace(name))
                    // RouterOS لا يفرّق في /login بين كلمة مرور خاطئة وصلاحية ناقصة:
                    // يردّ !done ثم !trap على الأمر التالي. الرسالة تذكر السببين معاً
                    // لأن «تم تسجيل الدخول» وحدها كانت تُضيع المشغّل بين الشكّين.
                    throw new InvalidOperationException(
                        "الراوتر قبل الاتصال لكنه رفض قراءة /system/identity — "
                        + "كلمة مرور API غير صحيحة، أو اسم المستخدم لا يملك صلاحية read/api");

                var result = new MikroTikProbeResult { Identity = name.Trim() };
                try
                {
                    await RouterOsWire.WriteSentenceAsync(stream, new[]
                    {
                        "/system/resource/print", "=.proplist=version,board-name,uptime,cpu-load"
                    }, timeout.Token);
                    var rows = GetDataRows(await RouterOsWire.ReadResponseAsync(stream, timeout.Token));
                    var res = rows.FirstOrDefault();
                    if (res != null)
                    {
                        result.Version = OrNull(GetValue(res, "version"));
                        result.BoardName = OrNull(GetValue(res, "board-name"));
                        result.Uptime = OrNull(GetValue(res, "uptime"));
                        if (double.TryParse(GetValue(res, "cpu-load"), out var cpu)) result.CpuLoad = cpu;
                    }
                }
                catch (Exception ex)
                {
                    // الإصدار زينة، والهوية هي الدليل — فشل قراءته لا يُبطل الفحص.
                    _logger.LogDebug(ex, "فحص {Label}: تعذرت قراءة /system/resource", conn.Label);
                }
                return result;
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("انتهت مهلة فحص API — تحقق من العنوان والمنفذ والوصول عبر الشبكة أو VPN");
            }
            catch (SocketException)
            {
                throw new InvalidOperationException("تعذر الوصول إلى منفذ API — تحقق من العنوان والخدمة والجدار الناري");
            }
            catch (IOException)
            {
                throw new InvalidOperationException("أغلق الجهاز الاتصال قبل اكتمال فحص API");
            }
        }

        private static string OrNull(string v)
            => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

        // =========================================================
        // اكتشاف الجيران وتنفيذ دفعة أوامر (قراءةٌ ثم كتابةٌ صريحة)
        // =========================================================

        /// <summary>
        /// من يراهم الراوترُ من جيرانه. MNDP أولاً يعطي الهوية والموديل والإصدار
        /// والواجهة حتى لو لم يأخذ الجهاز عنواناً بعد؛ ثم MAC-Server لكل ما زال
        /// خارج صندوقه فلم يُبدِ سوى ماكه.
        ///
        /// قراءةٌ خالصة: لا محاولة دخولٍ على عنوانٍ من القائمة — التجربةُ على
        /// كلمات مرور وظيفةُ مُهاجِمٍ لا وظيفةُ لوحةٍ إدارية، والتسجيلُ الصريح
        /// بالاعتماديات التي يكتبها المشغّل هو الباب الوحيد للبطاقة.
        /// </summary>
        public async Task<List<RouterNeighbor>> GetNeighborsAsync(MikroTikDevice device)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            var found = new List<RouterNeighbor>();
            var byKey = new Dictionary<string, RouterNeighbor>(StringComparer.OrdinalIgnoreCase);

            void Merge(RouterNeighbor n)
            {
                if (string.IsNullOrEmpty(n.MacAddress) && string.IsNullOrEmpty(n.Address))
                    return;

                // الماك هو البصمةُ إن وُجد: العنوانُ يتبدّل بين مساءٍ وصباح وماكُ
                // اللوحةِ هو الجهازُ نفسه.
                var key = !string.IsNullOrEmpty(n.MacAddress) ? "mac:" + n.MacAddress : "ip:" + n.Address;
                if (byKey.TryGetValue(key, out var seen))
                {
                    // لا استبدال: أولُ مصدرٍ وصفَ الجهازَ أدقُّ من ثانٍ يقرأ ماكه فقط.
                    if (string.IsNullOrEmpty(seen.Address)) seen.Address = n.Address;
                    if (string.IsNullOrEmpty(seen.Identity)) seen.Identity = n.Identity;
                    if (string.IsNullOrEmpty(seen.Model)) seen.Model = n.Model;
                    if (string.IsNullOrEmpty(seen.Version)) seen.Version = n.Version;
                    if (string.IsNullOrEmpty(seen.Interface)) seen.Interface = n.Interface;
                    return;
                }

                byKey[key] = n;
                found.Add(n);
            }

            foreach (var row in GetDataRows(await ExecuteCommandAsync(conn, "/ip/neighbor/print")))
            {
                Merge(new RouterNeighbor
                {
                    Address = OrNull(GetValue(row, "address")),
                    MacAddress = NormalizeMac(FirstNonEmpty(GetValue(row, "mac-address"), GetValue(row, "hw-address"))),
                    Identity = OrNull(GetValue(row, "identity")),
                    Model = OrNull(GetValue(row, "platform")),
                    Version = OrNull(GetValue(row, "version")),
                    Interface = OrNull(GetValue(row, "name")),
                    Method = "MNDP"
                });
            }

            // الجارُ على DHCP لا يعرف نفسه إلا باسمٍ وماك؛ نافذةٌ ثانيةٌ على نفس
            // الغرفة. فشلُها لا يُبطل المسح: الجدولُ اختيارٌ في الراوتر لا شرط.
            try
            {
                foreach (var row in GetDataRows(await ExecuteCommandAsync(conn, "/ip/dhcp-server/neighbor/print")))
                {
                    Merge(new RouterNeighbor
                    {
                        Address = OrNull(GetValue(row, "address")),
                        MacAddress = NormalizeMac(GetValue(row, "mac-address")),
                        Identity = OrNull(GetValue(row, "ident")),
                        Interface = OrNull(GetValue(row, "server")),
                        Method = "MAC-Server"
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "جار {Label}: تعذرت قراءة /ip/dhcp-server/neighbor", conn.Label);
            }

            return found;
        }

        /// <summary>وصلةٌ بعنوانٍ يكتبه المشغّل لا ببطاقةٍ في القاعدة — للتجربة قبل التسجيل.</summary>
        private static ConnInfo DirectConn(string address, int port, string username, string password)
        {
            var host = (address ?? "").Trim();
            if (host.Length == 0)
                throw new Exception("لا عنوان للمجرَّب — اكتب IP الجهاز أو اسمه");
            if (port < 1 || port > 65535)
                throw new Exception("منفذ API غير صالح");
            // كلمة مرور فارغة على عنوانٍ مجهول معناها «لم تُدخل بعد»، والمضيّ بها
            // تجربةُ دخولٍ فارغ على جهازٍ لا نعرفه.
            if (string.IsNullOrEmpty(password))
                throw new Exception("كلمة المرور مطلوبة للفحص");
            return new ConnInfo
            {
                Host = host,
                Username = string.IsNullOrWhiteSpace(username) ? "admin" : username.Trim(),
                Password = password,
                Port = port,
                Label = $"{host}:{port}"
            };
        }

        /// <summary>فحصُ عنوانٍ لم تُفتح له بطاقة بعد: هويةٌ وإصدارٌ لا أكثر.</summary>
        public async Task<MikroTikProbeResult> TestConnectionAsync(
            string address, int port, string username, string password)
            => await TestConnectionAsync(new MikroTikDevice
            {
                Name = address,
                IpAddress = address,
                ApiPort = port,
                Username = username,
                Password = password
            });

        /// <summary>
        /// دفعةُ أوامر على وصلةٍ واحدة: الاتصالُ وتسجيلُ الدخولُ أغلى من الأمر،
        /// وفتحُ وصلةٍ لكل سطرٍ يجعل تطبيقَ قالبٍ على برجٍ عشرةُ اتصالات.
        /// كلُّ سطرٍ يُسجَّل نتيجتُه وحده — الراوترُ يردّ !trap على الأمر الخاطئ
        /// ويكمل، فالسطرُ الفاسد في القالب ليس سبباً لإهدار التسعة الباقية.
        /// </summary>
        private async Task<List<CommandOutcome>> RunSentencesAsync(
            ConnInfo conn, IReadOnlyList<string[]> sentences)
        {
            var outcomes = new List<CommandOutcome>(sentences.Count);
            using var client = await ConnectAsync(conn);
            using var stream = client.GetStream();

            using (var loginCts = new CancellationTokenSource(_timeout))
                await RouterOsWire.LoginAsync(stream, conn.Username, conn.Password, conn.Label, loginCts.Token);

            foreach (var words in sentences)
            {
                var outcome = new CommandOutcome { Command = string.Join(" ", words) };
                using var cmdCts = new CancellationTokenSource(_timeout);
                try
                {
                    await RouterOsWire.WriteSentenceAsync(stream, words, cmdCts.Token);
                    var reply = await RouterOsWire.ReadResponseAsync(stream, cmdCts.Token);
                    if (reply.Any(s => s.FirstOrDefault() is "!trap" or "!fatal"))
                    {
                        outcome.Ok = false;
                        outcome.Error = RouterOsWire.TrapMessage(reply);
                    }
                    else outcome.Ok = true;
                }
                catch (Exception ex) when (ex is IOException || ex is OperationCanceledException
                                          || ex is SocketException)
                {
                    // الردّ غيرُ المكتمل يترك بقية البايت في التدفق، ومن يقرأ بعده
                    // يظنّ أنه أمرُه. الوصلةُ فاسدةٌ من هنا: ما تبقّى لا يُنفَّذ.
                    outcome.Ok = false;
                    outcome.Error = $"انقطعت الوصلة: {ex.Message}";
                    outcomes.Add(outcome);
                    foreach (var rest in sentences.Skip(outcomes.Count))
                        outcomes.Add(new CommandOutcome
                        {
                            Command = string.Join(" ", rest),
                            Ok = false,
                            Error = "لم يُنفَّذ — انقطعت الوصلة قبله"
                        });
                    return outcomes;
                }
                outcomes.Add(outcome);
            }

            return outcomes;
        }

        /// <summary>دفعةُ أوامر على جهازٍ مسجّل.</summary>
        public Task<List<CommandOutcome>> RunCommandsAsync(
            MikroTikDevice device, IReadOnlyList<string[]> sentences)
            => RunSentencesAsync(device == null ? DefaultConn() : FromDevice(device), sentences);

        /// <summary>دفعةُ أوامر على عنوانٍ لم يُسجَّل بعد، باعتمادياتٍ من الطلب وحدها.</summary>
        public Task<List<CommandOutcome>> RunCommandsAsync(
            string address, int port, string username, string password,
            IReadOnlyList<string[]> sentences)
            => RunSentencesAsync(DirectConn(address, port, username, password), sentences);

        private static string FirstNonEmpty(params string[] values)
            => values?.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        /// <summary>CC:DD:EE:11:22:33 — صيغةٌ واحدةٌ للمقارنة مهما كتبها الراوتر.</summary>
        private static string NormalizeMac(string mac)
        {
            var m = OrNull(mac);
            if (m == null) return null;
            m = m.Replace(".", ":").Replace("-", ":").Replace(" ", "").ToUpperInvariant();
            return m.Length == 0 ? null : m;
        }

        /// <summary>
        /// ربطٌ بمهلة ربطٍ مستقلة عن مهلة القراءة، ومحاولتان لا أكثر، وقاطع دائرة
        /// لكل مضيف: الراوتر الميت يجب أن يُستثنى سريعاً بدل أن يُنتظر في كل لوحة
        /// وكل دورة تلمترية. الرسالة عربية لأن LastError تُعرض كما هي في الشاشة.
        /// </summary>
        private async Task<TcpClient> ConnectAsync(
            ConnInfo conn,
            CancellationToken cancellationToken = default)
        {
            if (!_enabled)
                throw new Exception("MikroTik API معطل من الإعدادات (MikroTik:Enabled=false)");

            _breaker.EnsureClosed(conn.Host, conn.Port);

            Exception last = null;
            for (int attempt = 1; attempt <= _attempts; attempt++)
            {
                var client = new TcpClient
                {
                    ReceiveTimeout = _timeout,
                    SendTimeout = _timeout
                };

                using var timeoutCts =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

                timeoutCts.CancelAfter(_connectTimeout);

                try
                {
                    await client.ConnectAsync(conn.Host, conn.Port, timeoutCts.Token);
                    _breaker.RecordSuccess(conn.Host, conn.Port);
                    _logger.LogDebug("Connected to MikroTik {Label}", conn.Label);
                    return client;
                }
                catch (Exception ex)
                {
                    client.Dispose();
                    // إلغاء من المستدعي ليس عيباً في الراوتر — لا يُحسب ولا يُترجَم.
                    if (cancellationToken.IsCancellationRequested) throw;

                    last = ex;
                    if (attempt < _attempts)
                        await Task.Delay(200 * attempt, CancellationToken.None);
                }
            }

            _breaker.RecordFailure(conn.Host, conn.Port);
            _logger.LogWarning("فشل الاتصال بـ MikroTik {Label}: {Msg}", conn.Label, last?.Message);

            if (last is OperationCanceledException)
                throw new TimeoutException(
                    $"انتهت مهلة الربط بـ {conn.Label} ({_connectTimeout / 1000} ث) — تحقق من العنوان والمنفذ والنفق");
            throw new InvalidOperationException(
                $"تعذّر الوصول إلى {conn.Label}: {last?.Message}");
        }

        // =========================================================
        // ترميز API (طولٌ متغيّر + جمل + دخول): في RouterOsWire — بوابة الراوتر
        // ومشغّل الراديو يمرّان بالأكود نفسه، فلا يُصلح ترميزٌ في مكان ويُترك في آخر.
        // =========================================================


        // =========================================================
        // تنفيذ أمر MikroTik
        // =========================================================

        private async Task<List<List<string>>> ExecuteCommandAsync(
            ConnInfo conn,
            params string[] words)
        {
            using var client =
                await ConnectAsync(conn);

            using var stream =
                client.GetStream();

            using var timeoutCts =
                new CancellationTokenSource(
                    _timeout);

            await RouterOsWire.LoginAsync(stream, conn.Username, conn.Password, conn.Label, timeoutCts.Token);

            // تنفيذ الأمر
            await RouterOsWire.WriteSentenceAsync(
                stream,
                words,
                timeoutCts.Token);

            var response =
                await RouterOsWire.ReadResponseAsync(
                    stream,
                    timeoutCts.Token);

            if (RouterOsWire.ContainsTrap(response))
            {
                var error =
                    RouterOsWire.TrapMessage(response);

                throw new Exception(
                    $"MikroTik API Error ({conn.Label}): {error}");
            }

            return response;
        }

        /// <summary>تنفيذ أمر على الجهاز الافتراضي (للتوافق)</summary>
        private Task<List<List<string>>> ExecuteCommandAsync(params string[] words)
            => ExecuteCommandAsync(DefaultConn(), words);

        /// <summary>تنفيذ أمر على جهاز محدد من قاعدة البيانات</summary>
        private async Task<List<List<string>>> ExecuteOnDeviceAsync(
            MikroTikDevice device,
            params string[] words)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            return await ExecuteCommandAsync(conn, words);
        }

        private async Task<List<List<string>>> ExecuteOnDeviceIdAsync(
            int? deviceId,
            params string[] words)
        {
            if (deviceId == null || deviceId <= 0)
                return await ExecuteCommandAsync(DefaultConn(), words);

            var device = await GetDeviceAsync(deviceId.Value);
            return await ExecuteOnDeviceAsync(device, words);
        }

        // =========================================================
        // Helpers
        // =========================================================

        /// <summary>سطور !re: التحليل في RouterOsWire — نسخةٌ واحدةٌ من قراءة ردّ API في النظام كله.</summary>
        private static List<Dictionary<string, string>>
            GetDataRows(List<List<string>> response)
            => RouterOsWire.DataRows(response);

        // =========================================================
        // الحصول على ID الحقيقي للمستخدم
        // =========================================================

        private async Task<string> GetPppSecretIdAsync(
            string username,
            ConnInfo conn = null)
        {
            conn ??= DefaultConn();
            var response =
                await ExecuteCommandAsync(
                    conn,
                    "/ppp/secret/print",
                    $"?name={username}",
                    "=.proplist=.id");

            var rows =
                GetDataRows(response);

            var row =
                rows.FirstOrDefault();

            if (row == null)
                return null;

            return row.TryGetValue(
                ".id",
                out var id)
                ? id
                : null;
        }

        // =========================================================
        // واجهة متعددة الأجهزة (L2TP / WireGuard / Direct)
        // device = null → الجهاز الافتراضي من الإعدادات
        // =========================================================

        public async Task<List<ActiveUser>> GetActiveUsers(MikroTikDevice device)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            return await GetActiveUsersInternal(conn);
        }

        public async Task<List<ActiveUser>> GetActiveUsersByDeviceId(int deviceId)
        {
            var device = await GetDeviceAsync(deviceId);
            return await GetActiveUsers(device);
        }

        /// <summary>
        /// يجلب جلسات PPP الفعلية من كل الأجهزة المفعّلة بالتوازي.
        /// لا تُعامل نتيجة RADIUS كمصدر نهائي عندما استجاب الراوتر المرتبط،
        /// لأن سجل radacct قد يبقى مفتوحاً بعد انقطاع مفاجئ للعميل.
        /// </summary>
        public async Task<MikroTikActiveUsersSnapshot> GetActiveUsersSnapshotAsync()
        {
            // مع تعطيل API كان كل طلب صفحة يرمي استثناءً لكل جهاز ويسجّله بسلسلة نداءات
            // كاملة، فيمتلئ السجل دون أي معلومة. لقطة فارغة تعطي نفس النتيجة العملية:
            // لم يُستَطلع أي راوتر، فتبقى حالة "متصل" معتمدة على RADIUS وحدها.
            if (!_enabled)
                return new MikroTikActiveUsersSnapshot();

            var devices = await _db.MikroTikDevices
                .AsNoTracking()
                .Where(d => d.IsEnabled)
                .ToListAsync();

            var snapshot = new MikroTikActiveUsersSnapshot();
            using var gate = new SemaphoreSlim(_maxParallel);

            // التوافق مع الإعداد القديم الذي يستخدم راوتراً افتراضياً فقط.
            if (devices.Count == 0)
            {
                try
                {
                    var users = await GetActiveUsersInternal(DefaultConn());
                    snapshot.DefaultRouterQueried = true;
                    snapshot.DeviceResults.Add(new MikroTikActiveDeviceResult
                    {
                        Device = null,
                        Users = users,
                        Error = null
                    });
                    snapshot.Users.AddRange(users);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "فشل جلب Active من الراوتر الافتراضي");
                    snapshot.DeviceResults.Add(new MikroTikActiveDeviceResult
                    {
                        Device = null,
                        Users = new List<ActiveUser>(),
                        Error = ex.Message
                    });
                }

                return snapshot;
            }

            var queries = devices.Select(async device =>
            {
                // RouterOS يقبل عدداً محدوداً من جلسات API المتزامنة، فمن تجاوزها
                // يُرفض بـ «max number of connections reached» فتُخطئ اللوحة في
                // كل جهازٍ لم دوره الدور. نافذة محصورة تُبقي الشبكة كلها تُسأل.
                await gate.WaitAsync();
                try
                {
                    var users = await GetActiveUsers(device);
                    foreach (var user in users)
                    {
                        user.MikroTikDeviceId = device.Id;
                        user.MikroTikDeviceName = device.Name;
                    }

                    return new MikroTikActiveDeviceResult
                    {
                        Device = device,
                        Users = users,
                        Error = null
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "فشل جلب Active من {Name}", device.Name);
                    return new MikroTikActiveDeviceResult
                    {
                        Device = device,
                        Users = new List<ActiveUser>(),
                        Error = ex.Message
                    };
                }
                finally
                {
                    gate.Release();
                }
            }).ToArray();

            var results = await Task.WhenAll(queries);
            snapshot.DeviceResults.AddRange(results);
            snapshot.Users.AddRange(results.SelectMany(r => r.Users));
            return snapshot;
        }

        /// <summary>
        /// يعيد لقطة حديثة جداً للحالات لا يزيد عمرها عن خمس ثوانٍ. هذا يمنع
        /// كل تحميل للصفحة من فتح اتصال API جديد إلى كل راوتر، مع إبقاء الحالة
        /// عملية للتشغيل اليومي.
        /// </summary>
        public async Task<MikroTikActiveUsersSnapshot> GetCachedActiveUsersSnapshotAsync()
        {
            if (_cache.TryGetValue(ActiveUsersCacheKey, out MikroTikActiveUsersSnapshot cached))
                return cached;

            var snapshot = await GetActiveUsersSnapshotAsync();
            _cache.Set(ActiveUsersCacheKey, snapshot, TimeSpan.FromSeconds(5));
            return snapshot;
        }

        /// <summary>واجهة التوافق القديمة لقائمة الجلسات حسب الجهاز.</summary>
        public async Task<List<(MikroTikDevice Device, List<ActiveUser> Users, string Error)>> GetActiveUsersAllDevices()
        {
            var snapshot = await GetActiveUsersSnapshotAsync();
            return snapshot.DeviceResults
                .Select(r => (r.Device, r.Users, r.Error))
                .ToList();
        }

        /// <summary>
        /// يفصل جلسة العميل من الجهاز المرتبط بها فعلياً عندما لا يكون
        /// MikroTikServerId محفوظاً للعميل القديم.
        /// </summary>
        public async Task<bool> KickActiveUserAcrossDevices(string username)
            => await KickActiveUserAcrossDevicesAndCheck(username) == PppSessionState.Dropped;

        /// <summary>
        /// الفصلُ عبر الأجهزة مع حالتِهِ: «لا جلسةَ» قولٌ يحتاج راوتراً سُئِلَ فأجابَ.
        /// قائمةُ اللقطةِ الفارغةِ قد تعني أنَّ كلَّ راوترٍ رفضَ أو أنَّ أحداً لم يُسألْ،
        /// والثانيةُ ليستْ «خارجٌ» — هي «لا ندري».
        /// </summary>
        public async Task<PppSessionState> KickActiveUserAcrossDevicesAndCheck(string username)
        {
            if (string.IsNullOrWhiteSpace(username))
                return PppSessionState.None;

            var snapshot = await GetActiveUsersSnapshotAsync();
            var activeUser = FindActiveUser(snapshot.Users, username);
            if (activeUser == null)
                return snapshot.WasRouterChecked(null) ? PppSessionState.None : PppSessionState.Unknown;

            return activeUser.MikroTikDeviceId.HasValue
                ? await KickActiveUserByDeviceIdAndCheck(username, activeUser.MikroTikDeviceId.Value)
                : await KickActiveUserAndCheck(username);
        }

        // =========================================================
        // 1. المستخدمون النشطون (الجهاز الافتراضي)
        // =========================================================

        public async Task<List<ActiveUser>>
            GetActiveUsers()
        {
            return await GetActiveUsersInternal(DefaultConn());
        }

        private async Task<List<ActiveUser>> GetActiveUsersInternal(ConnInfo conn)
        {
            var users =
                new List<ActiveUser>();

            try
            {
                var response =
                    await ExecuteCommandAsync(
                        conn,
                        "/ppp/active/print",
                        "=.proplist=name,address,uptime,caller-id,service,bytes-in,bytes-out");

                var rows =
                    GetDataRows(response);

                foreach (var row in rows)
                {
                    users.Add(
                        new ActiveUser
                        {
                            Name = GetValue(row, "name"),
                            Address = GetValue(row, "address"),
                            Uptime = GetValue(row, "uptime"),
                            CallerId = GetValue(row, "caller-id"),
                            Service = GetValue(row, "service"),
                            BytesIn = ParseLong(GetValue(row, "bytes-in")),
                            BytesOut = ParseLong(GetValue(row, "bytes-out"))
                        });
                }

                _logger.LogInformation(
                    "Found {Count} active MikroTik users on {Label}",
                    users.Count, conn.Label);

                return users;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error while getting active MikroTik users on {Label}",
                    conn.Label);

                throw;
            }
        }

        // =========================================================
        // 1b. فصل الجلسة النشطة (Kick) — ضروري عند الإيقاف أو تغيير السرعة
        // =========================================================

        public async Task<bool> KickActiveUser(string username, MikroTikDevice device = null)
            => await KickActiveUserAndCheck(username, device) == PppSessionState.Dropped;

        public async Task<bool> KickActiveUserByDeviceId(string username, int deviceId)
            => await KickActiveUserByDeviceIdAndCheck(username, deviceId) == PppSessionState.Dropped;

        /// <summary>
        /// «لا جلسةَ» و«جلسةٌ بقيت» حالتانِ مختلفتانِ عند العاملِ: الأولى تعني أنَّ التعطيلَ
        /// سيظهرُ عند أولِ اتصالٍ جديدٍ، والثانيةَ أنَّ المشتركِ ما زالَ على الشبكةِ رغمَ أنَّ
        /// سِرَّهُ معطَّلٌ. الدمجُ في صوابٍ واحدٍ هو ما جعلَ رسالةَ «تمَّ» كاذبةً، فالفصلُ
        /// يُصنَّفُ هنا ويُقرأُ في أعلى السلسلةِ.
        /// </summary>
        public Task<PppSessionState> KickActiveUserAndCheck(string username, MikroTikDevice device = null)
            => KickAndClassify(username, device);

        public async Task<PppSessionState> KickActiveUserByDeviceIdAndCheck(string username, int deviceId)
            => await KickAndClassify(username, await GetDeviceAsync(deviceId));

        private async Task<PppSessionState> KickAndClassify(string username, MikroTikDevice device)
        {
            if (string.IsNullOrWhiteSpace(username))
                return PppSessionState.None;

            var conn = device == null ? DefaultConn() : FromDevice(device);

            List<Dictionary<string, string>> rows;
            try
            {
                var response = await ExecuteCommandAsync(
                    conn,
                    "/ppp/active/print",
                    $"?name={username}");
                rows = GetDataRows(response);
            }
            catch (Exception ex)
            {
                // قائمةُ الجلساتِ لم تُقرَأْ أصلاً: لا يجوزُ أن تُقرأَ الصمتةُ «لا جلسةً».
                _logger.LogError(
                    ex,
                    "Error reading active MikroTik sessions for {Username} on {Label}",
                    username, conn.Label);
                return PppSessionState.Unknown;
            }

            bool found = false;
            bool allRemoved = true;

            foreach (var row in rows)
            {
                if (!row.TryGetValue(".id", out var id) || string.IsNullOrEmpty(id))
                    continue;

                found = true;

                try
                {
                    var removeResp = await ExecuteCommandAsync(
                        conn,
                        "/ppp/active/remove",
                        $"=.id={id}");

                    if (IsDone(removeResp))
                    {
                        _logger.LogInformation(
                            "Kicked active MikroTik session for {Username} on {Label} (id={Id})",
                            username, conn.Label, id);
                    }
                    else
                    {
                        allRemoved = false;
                        _logger.LogWarning(
                            "جلسة {Username} بقيت على {Label} بعدَ remove (id={Id})",
                            username, conn.Label, id);
                    }
                }
                catch (Exception ex)
                {
                    // الجهازُ يردُّ !trap على remove: الجلسةُ قائمةٌ ولا شيءَ غيرُها.
                    allRemoved = false;
                    _logger.LogWarning(
                        ex,
                        "لم يُفصل نشاط {Username} على {Label} (id={Id})",
                        username, conn.Label, id);
                }
            }

            if (!found) return PppSessionState.None;
            return allRemoved ? PppSessionState.Dropped : PppSessionState.Survived;
        }

        /// <summary>
        /// هل المستخدم متصل حالياً على المايكروتيك؟
        /// </summary>
        public async Task<bool> IsUserActive(string username)
        {
            try
            {
                var users = await GetActiveUsers();
                return users.Any(u =>
                    string.Equals(u.Name, username, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        // =========================================================
        // 2. جميع مستخدمي PPP
        // =========================================================

        public async Task<List<PppUser>>
            GetAllPppUsers(MikroTikDevice device = null)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            var users =
                new List<PppUser>();

            try
            {
                var response =
                    await ExecuteCommandAsync(
                        conn,
                        "/ppp/secret/print");

                var rows =
                    GetDataRows(response);

                foreach (var row in rows)
                {
                    users.Add(
                        new PppUser
                        {
                            Name = GetValue(
                                row,
                                "name"),

                            Profile = GetValue(
                                row,
                                "profile"),

                            Comment = GetValue(
                                row,
                                "comment"),

                            Disabled =
                                GetValue(
                                    row,
                                    "disabled")
                                .Equals(
                                    "true",
                                    StringComparison.OrdinalIgnoreCase)
                        });
                }

                return users;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error while getting PPP users on {Label}",
                    conn.Label);

                throw;
            }
        }

        public async Task<List<PppUser>> GetAllPppUsersByDeviceId(int deviceId)
        {
            var device = await GetDeviceAsync(deviceId);
            return await GetAllPppUsers(device);
        }

        // =========================================================
        // 3. إضافة مستخدم PPP
        // =========================================================

        public async Task<bool>
            AddPppUser(
                string username,
                string password,
                string profile,
                string comment = "",
                MikroTikDevice device = null)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            try
            {
                var response =
                    await ExecuteCommandAsync(
                        conn,
                        "/ppp/secret/add",
                        $"=name={username}",
                        $"=password={password}",
                        $"=profile={profile}",
                        $"=comment={comment}",
                        "=disabled=no");

                return IsDone(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error adding PPP user {Username} on {Label}",
                    username, conn.Label);

                return false;
            }
        }

        public async Task<bool> AddPppUserByDeviceId(
            string username, string password, string profile, string comment, int deviceId)
        {
            var device = await GetDeviceAsync(deviceId);
            return await AddPppUser(username, password, profile, comment, device);
        }

        // =========================================================
        // 4. حذف مستخدم
        // =========================================================

        public async Task<bool>
            RemovePppUser(
                string username,
                MikroTikDevice device = null)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            try
            {
                var id =
                    await GetPppSecretIdAsync(
                        username, conn);

                if (string.IsNullOrEmpty(id))
                {
                    _logger.LogWarning(
                        "PPP user {Username} not found on {Label}",
                        username, conn.Label);

                    return false;
                }

                var response =
                    await ExecuteCommandAsync(
                        conn,
                        "/ppp/secret/remove",
                        $"=.id={id}");

                return IsDone(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error removing PPP user {Username} on {Label}",
                    username, conn.Label);

                return false;
            }
        }

        public async Task<bool> RemovePppUserByDeviceId(string username, int deviceId)
        {
            var device = await GetDeviceAsync(deviceId);
            return await RemovePppUser(username, device);
        }

        // =========================================================
        // 5. تعطيل مستخدم
        // =========================================================

        public async Task<(bool Applied, PppSessionState Session)>
            DisablePppUser(
                string username,
                MikroTikDevice device = null)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            try
            {
                var id =
                    await GetPppSecretIdAsync(
                        username, conn);

                if (string.IsNullOrEmpty(id))
                    return (false, PppSessionState.None);

                var response =
                    await ExecuteCommandAsync(
                        conn,
                        "/ppp/secret/disable",
                        $"=.id={id}");

                // تعطيلُ السِرِّ لا يقطعُ جلسةً قائمةً عند مايكروتيك: الفصلُ خطوةٌ أخرى،
                // ونتيجتُها هي التي تُخبِرُ العاملَ هل خرجَ العميلُ من الشبكةِ أم ما زالَ فيها.
                var session = await KickAndClassify(username, device);

                return (IsDone(response), session);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error disabling PPP user {Username} on {Label}",
                    username, conn.Label);

                return (false, PppSessionState.Unknown);
            }
        }

        public async Task<(bool Applied, PppSessionState Session)> DisablePppUserByDeviceId(string username, int deviceId)
        {
            var device = await GetDeviceAsync(deviceId);
            return await DisablePppUser(username, device);
        }

        // =========================================================
        // 6. تفعيل مستخدم
        // =========================================================

        public async Task<bool>
            EnablePppUser(
                string username,
                MikroTikDevice device = null)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            try
            {
                var id =
                    await GetPppSecretIdAsync(
                        username, conn);

                if (string.IsNullOrEmpty(id))
                    return false;

                var response =
                    await ExecuteCommandAsync(
                        conn,
                        "/ppp/secret/enable",
                        $"=.id={id}");

                return IsDone(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error enabling PPP user {Username} on {Label}",
                    username, conn.Label);

                return false;
            }
        }

        public async Task<bool> EnablePppUserByDeviceId(string username, int deviceId)
        {
            var device = await GetDeviceAsync(deviceId);
            return await EnablePppUser(username, device);
        }

        // =========================================================
        // 7. تغيير السرعة
        // =========================================================

        public async Task<(bool Applied, PppSessionState Session)>
            UpdateUserSpeed(
                string username,
                string newProfile,
                MikroTikDevice device = null)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            try
            {
                var id =
                    await GetPppSecretIdAsync(
                        username, conn);

                if (string.IsNullOrEmpty(id))
                    return (false, PppSessionState.None);

                var response =
                    await ExecuteCommandAsync(
                        conn,
                        "/ppp/secret/set",
                        $"=.id={id}",
                        $"=profile={newProfile}");

                if (!IsDone(response))
                    return (false, PppSessionState.None);

                // السطرُ كُتِبَ، لكنَّ الحدَّ لا يتبدلُ في جلسةِ PPP قائمةٍ: الفصلُ هو
                // الذي يُطبِّقُ السرعةَ الجديدةَ، ونتيجتُهُ هي التي تقولُ هل صارَ العميلُ
                // على الحدِّ الآنَ أم بقيَ على القديمِ حتى يُعادَ الاتصالُ.
                return (true, await KickAndClassify(username, device));
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error updating speed for PPP user {Username} on {Label}",
                    username, conn.Label);

                return (false, PppSessionState.Unknown);
            }
        }

        public async Task<(bool Applied, PppSessionState Session)> UpdateUserSpeedByDeviceId(string username, string newProfile, int deviceId)
        {
            var device = await GetDeviceAsync(deviceId);
            return await UpdateUserSpeed(username, newProfile, device);
        }

        // =========================================================
        // 8. حظر IP
        // =========================================================

        public async Task<bool>
            BlockUserByAddress(
                string address,
                string comment = "Blocked by ISP System",
                MikroTikDevice device = null)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            try
            {
                var response =
                    await ExecuteCommandAsync(
                        conn,
                        "/ip/firewall/address-list/add",
                        "=list=blocked",
                        $"=address={address}",
                        $"=comment={comment}");

                return IsDone(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error blocking IP {Address} on {Label}",
                    address, conn.Label);

                return false;
            }
        }

        // =========================================================
        // 9. إلغاء حظر IP
        // =========================================================

        public async Task<bool>
            UnblockUserByAddress(
                string address,
                MikroTikDevice device = null)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            try
            {
                var response =
                    await ExecuteCommandAsync(
                        conn,
                        "/ip/firewall/address-list/print",
                        $"?address={address}",
                        "=.proplist=.id,address");

                var rows =
                    GetDataRows(response);

                var row =
                    rows.FirstOrDefault();

                if (row == null)
                    return false;

                if (!row.TryGetValue(
                        ".id",
                        out var id))
                {
                    return false;
                }

                var removeResponse =
                    await ExecuteCommandAsync(
                        conn,
                        "/ip/firewall/address-list/remove",
                        $"=.id={id}");

                return IsDone(removeResponse);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error unblocking IP {Address} on {Label}",
                    address, conn.Label);

                return false;
            }
        }

        // =========================================================
        // 10. إضافة PPP Profile
        // =========================================================

        public async Task<bool>
            AddProfile(
                string name,
                string rateLimit,
                string parentQueue = "none",
                MikroTikDevice device = null)
        {
            var conn = device == null ? DefaultConn() : FromDevice(device);
            try
            {
                var response =
                    await ExecuteCommandAsync(
                        conn,
                        "/ppp/profile/add",
                        $"=name={name}",
                        $"=rate-limit={rateLimit}");

                return IsDone(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error adding PPP profile {Profile} on {Label}",
                    name, conn.Label);

                return false;
            }
        }

        public async Task<bool> AddProfileByDeviceId(string name, string rateLimit, int deviceId, string parentQueue = "none")
        {
            var device = await GetDeviceAsync(deviceId);
            return await AddProfile(name, rateLimit, parentQueue, device);
        }

        // =========================================================
        // Helpers
        // =========================================================

        private static bool IsDone(
            List<List<string>> response)
        {
            return response.Any(
                x => x.FirstOrDefault()
                     == "!done");
        }

        private static string GetValue(
            Dictionary<string, string> row,
            string key)
        {
            return row.TryGetValue(
                key,
                out var value)
                ? value
                : string.Empty;
        }

        private static long ParseLong(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return 0;
            // MikroTik قد يعيد أرقاماً مع مسافات أو وحدات
            var cleaned = value.Trim()
                .Replace(" ", "")
                .Replace(",", "")
                .Replace("i", "", StringComparison.OrdinalIgnoreCase);
            // إن وُجدت لاحقة Ki/Mi
            double mult = 1;
            if (cleaned.EndsWith("Ki", StringComparison.OrdinalIgnoreCase))
            { mult = 1024; cleaned = cleaned[..^2]; }
            else if (cleaned.EndsWith("Mi", StringComparison.OrdinalIgnoreCase))
            { mult = 1024 * 1024; cleaned = cleaned[..^2]; }
            else if (cleaned.EndsWith("Gi", StringComparison.OrdinalIgnoreCase))
            { mult = 1024.0 * 1024 * 1024; cleaned = cleaned[..^2]; }

            if (long.TryParse(cleaned, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var result))
                return result;
            if (double.TryParse(cleaned, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var d))
                return (long)(d * mult);
            return 0;
        }

        /// <summary>Ping من المايكروتيك إلى IP معيّن</summary>
        public async Task<object> PingAsync(string address, int count = 4)
        {
            if (string.IsNullOrWhiteSpace(address))
                throw new Exception("عنوان IP مطلوب");

            count = Math.Clamp(count, 1, 10);

            var response = await ExecuteCommandAsync(
                "/ping",
                $"=address={address}",
                $"=count={count}");

            var rows = GetDataRows(response);
            var replies = new List<object>();
            int received = 0;
            double totalMs = 0;

            foreach (var row in rows)
            {
                var time = GetValue(row, "time");
                var status = GetValue(row, "status");
                var seq = GetValue(row, "seq");
                var ttl = GetValue(row, "ttl");
                // time مثل 12ms
                double ms = 0;
                if (!string.IsNullOrEmpty(time))
                {
                    var t = time.Replace("ms", "").Replace("us", "").Trim();
                    double.TryParse(t, System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out ms);
                    if (time.Contains("us")) ms /= 1000.0;
                    received++;
                    totalMs += ms;
                }
                replies.Add(new { seq, time, status, ttl, ms });
            }

            var sent = count;
            var loss = sent > 0 ? Math.Round((1.0 - (double)received / sent) * 100, 1) : 100;

            return new
            {
                address,
                sent,
                received,
                packetLossPercent = loss,
                avgMs = received > 0 ? Math.Round(totalMs / received, 2) : (double?)null,
                replies
            };
        }

        /// <summary>إحصاء ARP تقريبي مرتبط بعنوان العميل (غالباً 1 على PPPoE)</summary>
        public async Task<int> CountArpNearAsync(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return 0;
            try
            {
                var response = await ExecuteCommandAsync("/ip/arp/print");
                var rows = GetDataRows(response);
                // نفس الـ IP أو نفس الـ /24
                var parts = ip.Split('.');
                string prefix = parts.Length >= 3 ? $"{parts[0]}.{parts[1]}.{parts[2]}." : ip;
                int n = 0;
                foreach (var row in rows)
                {
                    var addr = GetValue(row, "address") ?? "";
                    if (addr == ip || addr.StartsWith(prefix))
                        n++;
                }
                return n;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>قراءة سرعة لحظية على واجهة (إن وُجدت)</summary>
        public async Task<(long rxBps, long txBps, string iface)> TryMonitorTrafficAsync(string username)
        {
            // أسماء شائعة لواجهات PPP
            var candidates = new[]
            {
                $"<pppoe-{username}>",
                $"pppoe-{username}",
                username
            };
            // إن كان username فيه @ خذ الجزء الأول
            if (username.Contains("@"))
            {
                var shortName = username.Split('@')[0];
                candidates = new[]
                {
                    $"<pppoe-{username}>",
                    $"<pppoe-{shortName}>",
                    $"pppoe-{shortName}",
                    shortName,
                    username
                };
            }

            foreach (var iface in candidates)
            {
                try
                {
                    var response = await ExecuteCommandAsync(
                        "/interface/monitor-traffic",
                        $"=interface={iface}",
                        "=once=");
                    var rows = GetDataRows(response);
                    var row = rows.FirstOrDefault();
                    if (row == null) continue;
                    var rx = ParseLong(GetValue(row, "rx-bits-per-second"));
                    var tx = ParseLong(GetValue(row, "tx-bits-per-second"));
                    if (rx > 0 || tx > 0)
                        return (rx, tx, iface);
                }
                catch
                {
                    // جرب الاسم التالي
                }
            }
            return (0, 0, "");
        }

        public ActiveUser FindActiveUser(List<ActiveUser> list, string username, int? deviceId = null)
        {
            if (list == null || string.IsNullOrWhiteSpace(username)) return null;
            foreach (var u in list)
            {
                if (string.IsNullOrEmpty(u.Name)) continue;
                if (deviceId.HasValue && u.MikroTikDeviceId != deviceId.Value) continue;

                var a = u.Name; var b = username;
                var as_ = a.Contains("@") ? a.Split('@')[0] : a;
                var bs = b.Contains("@") ? b.Split('@')[0] : b;
                if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(as_, bs, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(as_, b, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a, bs, StringComparison.OrdinalIgnoreCase))
                    return u;
            }
            return null;
        }
    } // end MikroTikService

    // =========================================================
    // Models
    // =========================================================

    /// <summary>
    /// ما يقرأه الفحص من الراوتر قبل أي عملية: هويته وإصداره ولوحته.
    /// «متصل» وحدها لا تكفي — عنوانٌ مُعاد استخدامه أو نفقٌ يصبّ في برجٍ آخر
    /// يبدو حيّاً، والاسم الذي يردّه الراوتر هو الدليل على أنه الراوتر المقصود.
    /// </summary>
    public class MikroTikProbeResult
    {
        public string Identity { get; set; }
        public string Version { get; set; }
        public string BoardName { get; set; }
        public string Uptime { get; set; }
        public double? CpuLoad { get; set; }
    }

    /// <summary>
    /// جارٌ رآه راوترٌ مسجّل. لا اعتماديات هنا ولا محاولة دخول: الأعمدةُ ما بثّه
    /// الجهازُ نفسه، وحين لا عنوان يعني ذلك أنه لم يُضبط بعد — لا أنه ميت.
    /// </summary>
    public class RouterNeighbor
    {
        public string Address { get; set; }
        public string MacAddress { get; set; }
        public string Identity { get; set; }
        public string Model { get; set; }
        public string Version { get; set; }

        /// <summary>واجهة الراوتر التي ظهر عليها الجار.</summary>
        public string Interface { get; set; }

        /// <summary>MNDP | MAC-Server — من أي جدولٍ قرأناه.</summary>
        public string Method { get; set; }
    }

    /// <summary>
    /// نتيجة سطرٍ واحدٍ من قالب: لا يكفي «نجح التطبيق» بعد عشرة أسطر، فأيُّ
    /// سطرٍ فشل وحده يُخبر الفنيّ أين توقف الجهاز ولماذا يعود إليه.
    /// </summary>
    public class CommandOutcome
    {
        /// <summary>الأمر كما كُتب في القالب — يُعرض للمقارنة لا للتنفيذ.</summary>
        public string Command { get; set; }

        public bool Ok { get; set; }
        public string Error { get; set; }
    }

    public class MikroTikActiveDeviceResult
    {
        public MikroTikDevice Device { get; set; }
        public List<ActiveUser> Users { get; set; } = new();
        public string Error { get; set; }
    }

    public class MikroTikActiveUsersSnapshot
    {
        public bool DefaultRouterQueried { get; set; }
        public List<MikroTikActiveDeviceResult> DeviceResults { get; } = new();
        public List<ActiveUser> Users { get; } = new();

        public bool WasRouterChecked(int? deviceId)
        {
            if (deviceId.HasValue && deviceId.Value > 0)
            {
                var result = DeviceResults.FirstOrDefault(r => r.Device?.Id == deviceId.Value);
                return result != null && string.IsNullOrEmpty(result.Error);
            }

            // عميل قديم غير مرتبط براوتر: يمكن اعتماد عدم وجوده فقط عندما
            // استجابت كل الأجهزة المفعّلة، أو استجاب الراوتر الافتراضي.
            // قائمة فارغة لا تعني "الكل استجاب": All() على فارغة تُرجع true،
            // فيُعرض المتصل عبر RADIUS كأنه غير متصل.
            return DefaultRouterQueried ||
                (DeviceResults.Count > 0 && DeviceResults.All(r => string.IsNullOrEmpty(r.Error)));
        }
    }

    public class ActiveUser
    {
        public string Name { get; set; }
        public string Address { get; set; }
        public string Uptime { get; set; }
        public string CallerId { get; set; }
        public string Service { get; set; }
        public long BytesIn { get; set; }
        public long BytesOut { get; set; }
        public int? MikroTikDeviceId { get; set; }
        public string MikroTikDeviceName { get; set; }
    }

    public class PppUser
    {
        public string Name { get; set; }

        public string Profile { get; set; }

        public bool Disabled { get; set; }

        public string Comment { get; set; }
    }
}