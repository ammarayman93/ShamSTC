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
        private readonly int _radiusCoaPort;
        private readonly string _defaultServerMode;
        private readonly int? _defaultDeviceId;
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
            // المنفذُ الذي تُرسلُ إليهِ المنصَّةُ Disconnect-Request هو نفسُهُ ما يجبُ أن
            // يسمعَهُ الراوترُ، فلا يُقالُ في التحذيرِ رقمٌ غيرُ الذي في الإعداداتِ.
            _radiusCoaPort = config.GetValue<int?>("RadiusServer:CoAPort") ?? 3799;
            // نمطُ الراوتر الافتراضي: كلُّ بطاقةٍ قديمةٍ PPPoE، فالافتراضُ غيرُ ذلك
            // كانَ يحوّلُ نسخاً عاملةً إلى قراءةِ قوائمِ HotSpotٍ الفارغةِ.
            _defaultServerMode = NormalizeServerMode(config["MikroTik:ServerMode"]);
            // الجهازُ الافتراضيُ برقمِهِ لا بعنوانٍ مضمّنٍ: الأرقامُ تبقى حين يتبدّلُ
            // النفقُ وتتبَدّلُ الأجهزةُ، والصفحةُ هي التي تختارُ لا الشيفرةُ.
            _defaultDeviceId = config.GetValue<int?>("MikroTik:DefaultDeviceId");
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

            /// <summary>
            /// PPPoE أو HotSpot: يقرّرُ القوائمَ التي تُقرأُ منها الجلساتُ والجاهزيّةُ،
            /// وnull تعني «لم تُفتح بطاقةٌ بعدُ» فيُسألُ الراوترُ عن خدمتِهِ.
            /// </summary>
            public string ServerMode { get; set; } = MikroTikService.ServerModePppoe;
        }

        public const string ServerModePppoe = "PPPoE";
        public const string ServerModeHotSpot = "HotSpot";

        /// <summary>
        /// القيمتانِ المعروفتانِ وحدهما: كلُّ نصٍّ آخرَ PPPoE، لأنَّ النمطَ الغامضَ لو
        /// تُرِكَ كما هو لقرأَ راوترُ HotSpotٍ قوائمَ PPP وقالَ «لا أحدَ متصلٍ» على شبكةٍ عامرةٍ.
        /// </summary>
        public static string NormalizeServerMode(string raw)
            => string.Equals((raw ?? string.Empty).Trim(), ServerModeHotSpot, StringComparison.OrdinalIgnoreCase)
                ? ServerModeHotSpot
                : ServerModePppoe;

        private static bool IsHotSpot(ConnInfo conn)
            => conn.ServerMode == ServerModeHotSpot;

        /// <summary>
        /// الوصلةُ المستعملةُ حين لم يُحدَّد جهازٌ في الطلب: رقمٌ مضبوطٌ صراحةً، ثمّ
        /// عنوانُ الإعدادِ القديمِ، ثمّ راوترٌ مفعّلٌ واحدٌ في القاعدة. ومع أكثرَ من
        /// واحدٍ لا تخمينَ في «أوّلِ صفٍّ»: الفصلُ كان يصلُ إلى برجٍ غيرِ الذي تراهُ
        /// الشاشةُ أخضرَ، والسطرُ الخاطئُ يُقرَأُ نجاحاً في سجلٍّ لا يشكُّ فيه أحد.
        /// </summary>
        private async Task<ConnInfo> DefaultConnAsync()
        {
            if (_defaultDeviceId.GetValueOrDefault() > 0)
                return FromDevice(await GetDeviceAsync(_defaultDeviceId.Value));

            if (!string.IsNullOrWhiteSpace(_host))
                return new ConnInfo
                {
                    Host = _host,
                    Username = _username,
                    Password = _password,
                    Port = _port,
                    Label = $"default({_host})",
                    ServerMode = _defaultServerMode
                };

            var devices = await _db.MikroTikDevices
                .AsNoTracking()
                .Where(d => d.IsEnabled)
                .OrderBy(d => d.Id)
                .ToListAsync();

            if (devices.Count == 1)
                return FromDevice(devices[0]);

            var listed = string.Join("، ", devices.Select(d => $"{d.Name}#{d.Id}"));
            throw new Exception(devices.Count == 0
                ? "لا جهاز مايكروتيك افتراضي: لا MikroTik:DefaultDeviceId ولا MikroTik:Ip مضبوطٌ "
                  + "ولا بطاقةَ مفعّلةً في القاعدة — سجّل الراوتر في صفحة «أجهزة MikroTik» واربط العميل به"
                : $"لا جهاز افتراضي مضبوط وفي القاعدة {devices.Count} أجهزة مفعّلة ({listed}) — "
                  + "مرّر deviceId في الطلب أو اضبط MikroTik:DefaultDeviceId على رقم الراوتر المقصود");
        }

        private Task<ConnInfo> ResolveConnAsync(MikroTikDevice device)
            => device == null ? DefaultConnAsync() : Task.FromResult(FromDevice(device));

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
                Label = $"{d.Name}({host})",
                // بطاقةٌ بلا نمطٍ تُترَكُ مجهولةً لا PPPoE: راوترٌ لم تخترْ لهُ الشاشةُ
                // خدمةً بعدُ يُسألُ هو، فالقياسُ على نصٍّ فارغٍ يحكمُ على HotSpotٍ بحكمِ PPPoEٍ.
                ServerMode = string.IsNullOrWhiteSpace(d.ServerMode) ? null : NormalizeServerMode(d.ServerMode)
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

                // «متصل» وحدها لا تقول إن الراوتر يسأل RADIUS: بثلاثة أسطر في الجهاز
                // يبقى PPPoE مصادقاً من أسرار PPP المحلية فلا يرى FreeRADIUS طلباً واحداً،
                // وتظهر البطاقة خضراءَ والمشتركُ لا يدخل.
                result.RadiusWarnings = await ReadRadiusReadinessAsync(stream, conn, timeout.Token);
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

        /// <summary>
        /// قراءةٌ لا كتابةٌ لجاهزيةِ الراديوسِ في الراوترِ: هل يسألُ خدمتُهُ خادمَ
        /// الراديوسِ، هل يُعرَفُ خادمٌ لخدمتِهِ، وهل يسمعُ رسائلَ الفصلِ الواردةِ.
        /// الردُّ قائمةُ أسبابٍ تسمّي الأمرَ الناقصَ، أو null حينَ لم يُقرَأْ شيءٌ —
        /// فـ«لم ندرِ» لا تُلبَسُ لبوسَ «سليمٌ».
        /// </summary>
        private async Task<List<string>> ReadRadiusReadinessAsync(
            NetworkStream stream, ConnInfo conn, CancellationToken ct)
        {
            // النمطُ يقرّرُ القائمةَ التي يُقرأُ منها الحكمُ: أسطرُ `/ppp aaa` لا وجودَ لها
            // في راوترِ HotSpotٍ، فقياسُها هناك إمّا صمتٌ مُضلٌّ أو «لم تُقرأْ» دائمةٌ؛
            // والبروفايلاتُ لا وجودَ لها في راوترِ PPPoEٍ فتُخبرُ عن جاهزيّةٍ لا يمسُّها العملُ.
            if (IsHotSpot(conn))
                return await ReadHotSpotRadiusReadinessAsync(stream, conn, ct);

            // عنوانٌ بلا بطاقةٍ: لا أحدَ قالَ للمنصّةِ أيُّ خدمةٍ يقدّمُ، فالراوترُ نفسُهُ
            // يُخبِرُ — خادمُ HotSpotٍ حيٌّ واحدٌ يكفي، ومن لا يقدّمُ HotSpotٍ يُقاسُ بPPP.
            if (conn.ServerMode == null && await ServesHotSpotAsync(stream, conn, ct))
                return await ReadHotSpotRadiusReadinessAsync(stream, conn, ct);

            return await ReadPppRadiusReadinessAsync(stream, conn, ct);
        }

        /// <summary>هل يقدّمُ هذا الراوترُ خدمةَ HotSpotٍ؟ الفشلُ في القراءةِ لا يقدّمُ جواباً — فتبقى القاعدةُ PPP.</summary>
        private async Task<bool> ServesHotSpotAsync(NetworkStream stream, ConnInfo conn, CancellationToken ct)
        {
            try
            {
                var servers = await ReadRowsAsync(stream, "/ip/hotspot", ct);
                return servers != null && servers.Any(s => !IsYes(GetValue(s, "disabled")));
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "فحص {Label}: تعذرت قراءة /ip/hotspot للتعرف على نمط الخدمة", conn.Label);
                return false;
            }
        }

        private static async Task<List<Dictionary<string, string>>> ReadRowsAsync(
            NetworkStream stream, string path, CancellationToken ct)
        {
            await RouterOsWire.WriteSentenceAsync(stream, new[] { path + "/print" }, ct);
            var reply = await RouterOsWire.ReadResponseAsync(stream, ct);
            if (!reply.Any(s => s.FirstOrDefault() == "!done") ||
                reply.Any(s => s.FirstOrDefault() is "!trap" or "!fatal"))
                return null;
            return GetDataRows(reply);
        }

        private static bool Flag(Dictionary<string, string> row, string key)
            => row.TryGetValue(key, out var v) && IsYes(v);

        private static bool Named(Dictionary<string, string> row, string key)
            => row != null && row.ContainsKey(key);

        /// <summary>RouterOS يكتب «yes» في الأعلامِ و«true» في بعضِ حقولِ disabled — والاثنانِ نفيٌ للحضورِ.</summary>
        private static bool IsYes(string value)
        {
            var v = (value ?? string.Empty).Trim();
            return v.Equals("yes", StringComparison.OrdinalIgnoreCase)
                || v.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// خادمٌ في `/radius` مُعلَنٌ لهذهِ الخدمةِ أم لا. السطرُ الذي service=login
        /// وحدها يُبقي المنفذَ حيّاً والطلباتَ لا تصلُ إليهِ: فالعبرةُ بالخدمةِ لا بالخادمِ.
        /// </summary>
        private async Task<bool> AppendRadiusServiceWarningAsync(
            NetworkStream stream, ConnInfo conn, string displayName, string serviceToken,
            List<string> warnings, CancellationToken ct)
        {
            try
            {
                var servers = await ReadRowsAsync(stream, "/radius", ct);
                if (servers == null) return false;
                if (!servers.Any(r =>
                    (GetValue(r, "service") ?? string.Empty)
                    .IndexOf(serviceToken, StringComparison.OrdinalIgnoreCase) >= 0))
                    warnings.Add($"لا خادم RADIUS لخدمة {displayName} في /radius: أضف سطر address=<عنوان الخادم> service={serviceToken} secret=<السر المشترك>");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "فحص {Label}: تعذرت قراءة /radius", conn.Label);
                return false;
            }
        }

        private async Task<bool> AppendIncomingWarningAsync(
            NetworkStream stream, ConnInfo conn, List<string> warnings, CancellationToken ct)
        {
            try
            {
                var incoming = await ReadRowsAsync(stream, "/radius/incoming", ct);
                if (incoming == null) return false;
                var row = incoming.FirstOrDefault();
                if (Named(row, "accept") && !Flag(row, "accept"))
                    warnings.Add($"الراوتر لا يقبل رسائل الفصل الواردة: نفّذ /radius incoming set accept=yes port={Math.Max(1, _radiusCoaPort)} — وإلا بقيت الجلسة الحيّة قائمةً بعد التعطيل");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "فحص {Label}: تعذرت قراءة /radius/incoming", conn.Label);
                return false;
            }
        }

        private async Task<List<string>> ReadPppRadiusReadinessAsync(
            NetworkStream stream, ConnInfo conn, CancellationToken ct)
        {
            var warnings = new List<string>();
            var anyRead = false;

            try
            {
                var aaa = await ReadRowsAsync(stream, "/ppp/aaa", ct);
                if (aaa != null)
                {
                    anyRead = true;
                    var row = aaa.FirstOrDefault();
                    // الـAPI يحذف ما كان على قيمتِه الافتراضية، فغيابُ السمةِ جوابٌ لا
                    // سؤال: `use-radius` الافتراضيُ «no» فغيابُها معطَّلٌ، و`accounting`
                    // الافتراضيُ «yes» فغيابُها مُفعَّلٌ. تساويا في النظرةِ الأولى فبقيَ
                    // راوترٌ لا يسألُ RADIUS يُعلَنُ «جاهزاً» والمشتركونَ على الأسرارِ المحلية.
                    if (row != null && !Flag(row, "use-radius"))
                        warnings.Add("PPPoE لا يسأل RADIUS: نفّذ /ppp aaa set use-radius=yes — فبلاهُ تُقرأ بطاقة المشترك من أسرار PPP المحلية ولا يصل إلى الخادم طلبٌ");
                    if (Named(row, "accounting") && !Flag(row, "accounting"))
                        warnings.Add("محاسبة RADIUS مطفأة: نفّذ /ppp aaa set accounting=yes — بلاهُ لا تُفتح سطور في radacct فتبقى الجلسات والاستهلاك بلا شاهدٍ");
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "فحص {Label}: تعذرت قراءة /ppp/aaa", conn.Label);
            }

            if (await AppendRadiusServiceWarningAsync(stream, conn, "PPP", "ppp", warnings, ct))
                anyRead = true;
            if (await AppendIncomingWarningAsync(stream, conn, warnings, ct))
                anyRead = true;

            return anyRead ? warnings : null;
        }

        /// <summary>
        /// جاهزيّةُ راوترِ HotSpot: بوصلةُ المصادقةِ هنا في `/ip hotspot profile` لا
        /// `/ppp aaa`، فمشتركو الـ HotSpotِ يدخلونَ من البروفايلِ المرتبطِ بخادمِ الواجهةِ.
        /// بروفايلٌ بلا `use-radius=yes` يصادقُ من `/ip hotspot user` المحليّةِ فلا يرى
        /// FreeRADIUS طلباً واحداً — وتبقى السرعةُ والمدةُ والاستهلاكُ كلُّها في القاعدةِ لا في الجهازِ.
        /// لا يُلمَسُ شيءٌ فيِ الراوترِ: قراءةٌ خالصةٌ كأختِها.
        /// </summary>
        private async Task<List<string>> ReadHotSpotRadiusReadinessAsync(
            NetworkStream stream, ConnInfo conn, CancellationToken ct)
        {
            var warnings = new List<string>();
            var anyRead = false;
            HashSet<string> inUse = null;

            try
            {
                var servers = await ReadRowsAsync(stream, "/ip/hotspot", ct);
                if (servers != null)
                {
                    anyRead = true;
                    var live = servers
                        .Where(s => !IsYes(GetValue(s, "disabled")))
                        .ToList();
                    if (live.Count == 0)
                    {
                        warnings.Add("لا خادم HotSpot مفعّل في /ip hotspot: أضف /ip hotspot add interface=<الواجهة> profile=<اسم البروفايل> — فلا صفحة دخولٍ ولا سؤالَ للراديوسِ");
                        // لا بروفايلَ يصادقُ على أحدٍ الآنَ: لومُ hsprof1 الافتراضِيِّ فوقَ
                        // هذهِ الرسالةِ ضجيجٌ — العملُ كلُّهُ في إنشاءِ الخادمِ.
                        inUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    }
                    else if (live.Any(s => Named(s, "profile")))
                    {
                        // البروفايلُ غيرُ المرتبطِ بخادمٍ حيٍّ لا يصادقُ على أحدٍ،
                        // فالافتراضِيُّ hsprof1 المعطَّلُ تحذيرٌ بلا عملٍ وراءَهُ.
                        inUse = new HashSet<string>(
                            live.Select(s => (GetValue(s, "profile") ?? string.Empty).Trim())
                                .Where(n => n.Length > 0),
                            StringComparer.OrdinalIgnoreCase);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "فحص {Label}: تعذرت قراءة /ip/hotspot", conn.Label);
            }

            try
            {
                var profiles = await ReadRowsAsync(stream, "/ip/hotspot/profile", ct);
                if (profiles != null)
                {
                    anyRead = true;
                    var candidates = profiles
                        .Where(p => inUse == null || inUse.Contains((GetValue(p, "name") ?? string.Empty).Trim()))
                        .ToList();

                    var noRadius = NamedNames(candidates, "use-radius", wantFlag: false, absentCounts: true);
                    if (noRadius.Count > 0)
                        warnings.Add($"بروفايل HotSpot لا يسأل RADIUS ({string.Join("، ", noRadius)}): نفّذ /ip hotspot profile set {noRadius[0]} use-radius=yes — فبلاهُ يدخلُ المشتركُ من قائمةِ المستخدمين المحليّةِ ولا يصلُ إلى الخادمِ طلبٌ");

                    var noAcct = NamedNames(candidates, "accounting", wantFlag: false);
                    if (noAcct.Count > 0)
                        warnings.Add($"محاسبة RADIUS مطفأة في بروفايل HotSpot ({string.Join("، ", noAcct)}): نفّذ /ip hotspot profile set {noAcct[0]} accounting=yes — بلاهُ لا تُفتحُ سطورٌ في radacct");
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "فحص {Label}: تعذرت قراءة /ip/hotspot/profile", conn.Label);
            }

            if (await AppendRadiusServiceWarningAsync(stream, conn, "HotSpot", "hotspot", warnings, ct))
                anyRead = true;
            if (await AppendIncomingWarningAsync(stream, conn, warnings, ct))
                anyRead = true;

            return anyRead ? warnings : null;
        }

        /// <summary>
        /// أسماءُ البروفايلاتِ التي هذا العلمُ فيها مطفأٌ. العمودُ الغائبُ لا يُعرَفُ
        /// حالُهُ إلا حينِ كانَ غيابُهُ هو الإطفاءَ — أي `absentCounts` لسمةٍ قيمتُها
        /// الافتراضيةُ «no» يُلغيها الـAPI من الردّ. الأسماءُ تُقتطَعُ عند خمسةٍ حتى لا
        /// يبتلعَ السطرُ البطاقةَ حينَ تكونِ البروفايلاتُ عشراتٍ.
        /// </summary>
        private static List<string> NamedNames(
            List<Dictionary<string, string>> rows, string key, bool wantFlag, bool absentCounts = false)
        {
            return rows
                .Where(r => (Named(r, key) || absentCounts) && Flag(r, key) == wantFlag)
                .Select(r => string.IsNullOrWhiteSpace(GetValue(r, "name")) ? "(بلا اسم)" : GetValue(r, "name").Trim())
                .Take(5)
                .ToList();
        }

        /// <summary>الحكمُ حينَ لم تُعطَ القراءةُ: لا «سليمٌ» ولا «عطبٌ»، بل عدمُ علمٍ مُسمّى.</summary>
        public const string RadiusUnreadableNote =
            "لم تُقرأ إعدادات الراديوس من الجهاز — لا حكمَ على جاهزيّتهِ";

        /// <summary>
        /// قائمةُ الأسبابِ إلى جملةٍ واحدةٍ للسجلِّ: صمتٌ حينَ سلامٌ، وجملةٌ حينَ خللٌ أو
        /// حينَ لم تُقرَأْ. الشاشةُ تُغلَقُ والسطرُ في سجلِّ التدقيقِ يبقى شاهداً لمن يجيءُ بعدَها.
        /// </summary>
        public static string DescribeRadiusReadiness(List<string> warnings)
        {
            if (warnings == null) return RadiusUnreadableNote;
            if (warnings.Count == 0) return null;
            return "الراوترُ متصلٌ لكنه غيرُ جاهزٍ للراديوسِ: " + string.Join(" | ", warnings);
        }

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
            var conn = await ResolveConnAsync(device);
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
                Merge(ParseNeighbor(row));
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

        internal static RouterNeighbor ParseNeighbor(Dictionary<string, string> row) => new()
        {
            Address = OrNull(FirstNonEmpty(GetValue(row, "address"), GetValue(row, "address4"))),
            MacAddress = NormalizeMac(FirstNonEmpty(GetValue(row, "mac-address"), GetValue(row, "hw-address"))),
            Identity = OrNull(GetValue(row, "identity")),
            Platform = OrNull(GetValue(row, "platform")),
            Model = OrNull(FirstNonEmpty(GetValue(row, "board"), GetValue(row, "platform"))),
            Version = OrNull(GetValue(row, "version")),
            Interface = OrNull(FirstNonEmpty(GetValue(row, "interface"), GetValue(row, "name"))),
            Method = "MNDP"
        };

        public async Task<RouterConfiguration> GetConfigurationAsync(MikroTikDevice device, CancellationToken ct)
        {
            if (!device.IsEnabled) throw new InvalidOperationException("السيرفر معطّل في اللوحة");
            var conn = await ResolveConnAsync(device);
            using var client = await ConnectAsync(conn);
            using var stream = client.GetStream();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            await RouterOsWire.LoginAsync(stream, conn.Username, conn.Password, conn.Label, deadline.Token);
            return await ReadConfigurationAsync(async words =>
            {
                await RouterOsWire.WriteSentenceAsync(stream, words, deadline.Token);
                return await ReadConfigurationResponseAsync(stream, deadline.Token);
            }, deadline.Token);
        }

        internal static async Task<List<Dictionary<string, string>>> ReadConfigurationResponseAsync(Stream stream, CancellationToken ct)
        {
            var response = new List<List<string>>();
            while (true)
            {
                var batch = await RouterOsWire.ReadResponseAsync(stream, ct);
                if (batch.Any(sentence => sentence.FirstOrDefault() == "!fatal"))
                    throw new IOException("أغلق السيرفر اتصال قراءة الإعدادات");
                response.AddRange(batch);
                // يأتي !done بعد !trap؛ تركه في الوصلة يزيح ردود الأقسام التالية.
                if (batch.Any(sentence => sentence.FirstOrDefault() == "!done"))
                    return RouterOsWire.ContainsTrap(response) ? null : GetDataRows(response);
            }
        }

        internal static async Task<RouterConfiguration> ReadConfigurationAsync(
            Func<string[], Task<List<Dictionary<string, string>>>> read, CancellationToken ct)
        {
            var configuration = new RouterConfiguration();
            foreach (var spec in ConfigurationSections)
            {
                ct.ThrowIfCancellationRequested();
                var section = new RouterConfigurationSection { Key = spec.Key, Title = spec.Title, Fields = spec.Fields };
                var rows = await read(new[] { spec.Command, "=.proplist=" + string.Join(",", spec.Fields) });
                if (rows == null)
                    section.Error = "هذا القسم غير متاح في إصدار الراوتر أو صلاحيات القراءة الحالية";
                else
                {
                    section.Rows = rows.Take(500).Select(row => spec.Fields.Where(row.ContainsKey)
                        .ToDictionary(key => key, key => row[key])).ToList();
                    section.Truncated = rows.Count > 500;
                }
                configuration.Sections.Add(section);
            }
            configuration.ReadAt = DateTime.Now;
            return configuration;
        }

        internal static readonly (string Key, string Title, string Command, string[] Fields)[] ConfigurationSections =
        {
            ("identity", "هوية السيرفر", "/system/identity/print", new[] { "name" }),
            ("resources", "النظام والموارد", "/system/resource/print", new[] { "version", "board-name", "uptime", "cpu-load", "free-memory", "total-memory" }),
            ("interfaces", "الواجهات", "/interface/print", new[] { "name", "type", "mac-address", "mtu", "running", "disabled" }),
            ("bridgePorts", "منافذ الجسر", "/interface/bridge/port/print", new[] { "interface", "bridge", "pvid", "disabled", "inactive" }),
            ("vlans", "الشبكات الافتراضية", "/interface/vlan/print", new[] { "name", "interface", "vlan-id", "disabled" }),
            ("addresses", "عناوين السيرفر", "/ip/address/print", new[] { "address", "network", "interface", "disabled", "dynamic" }),
            ("routes", "مسارات الشبكة", "/ip/route/print", new[] { "dst-address", "gateway", "distance", "active", "disabled", "dynamic" }),
            ("pools", "مجمّعات العناوين", "/ip/pool/print", new[] { "name", "ranges", "next-pool" }),
            ("pppProfiles", "بروفايلات المشتركين", "/ppp/profile/print", new[] { "name", "local-address", "remote-address", "rate-limit", "only-one", "dns-server" }),
            ("pppAaa", "مصادقة المشتركين", "/ppp/aaa/print", new[] { "use-radius", "accounting", "interim-update" }),
            ("pppoe", "خوادم الاتصال", "/interface/pppoe-server/server/print", new[] { "service-name", "interface", "default-profile", "authentication", "one-session-per-host", "disabled" }),
            ("radius", "وجهات الراديوس", "/radius/print", new[] { "address", "service", "authentication-port", "accounting-port", "timeout", "disabled" }),
            ("radiusIncoming", "استقبال أوامر الفصل", "/radius/incoming/print", new[] { "accept", "port" }),
            ("hotspot", "بروفايلات البوابة", "/ip/hotspot/profile/print", new[] { "name", "use-radius", "radius-accounting", "radius-interim-update", "login-by" }),
            ("dhcp", "خوادم توزيع العناوين", "/ip/dhcp-server/print", new[] { "name", "interface", "address-pool", "lease-time", "disabled" }),
            ("dns", "خوادم أسماء النطاقات", "/ip/dns/print", new[] { "servers", "dynamic-servers", "allow-remote-requests" })
        };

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
                Password = password,
                // لا بطاقةَ ولا نمطٌ مختارٌ: الجهلُ مُعلَنٌ كي يقرأَ الفحصُ خدمةَ
                // الراوترِ منهِ، لا كي يُحكمَ على HotSpotٍ بأسطرِ PPPoEٍ التي لا تعنيهِ.
                ServerMode = null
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
        public async Task<List<CommandOutcome>> RunCommandsAsync(
            MikroTikDevice device, IReadOnlyList<string[]> sentences)
            => await RunSentencesAsync(await ResolveConnAsync(device), sentences);

        /// <summary>دفعةُ أوامر على عنوانٍ لم يُسجَّل بعد، باعتمادياتٍ من الطلب وحدها.</summary>
        public Task<List<CommandOutcome>> RunCommandsAsync(
            string address, int port, string username, string password,
            IReadOnlyList<string[]> sentences)
            => RunSentencesAsync(DirectConn(address, port, username, password), sentences);

        private static string FirstNonEmpty(params string[] values)
            => values?.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        /// <summary>CC:DD:EE:11:22:33 — صيغةٌ واحدةٌ للمقارنة مهما كتبها الراوتر.</summary>
        internal static string NormalizeMac(string mac)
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
        private async Task<List<List<string>>> ExecuteCommandAsync(params string[] words)
            => await ExecuteCommandAsync(await DefaultConnAsync(), words);

        /// <summary>تنفيذ أمر على جهاز محدد من قاعدة البيانات</summary>
        private async Task<List<List<string>>> ExecuteOnDeviceAsync(
            MikroTikDevice device,
            params string[] words)
        {
            var conn = await ResolveConnAsync(device);
            return await ExecuteCommandAsync(conn, words);
        }

        private async Task<List<List<string>>> ExecuteOnDeviceIdAsync(
            int? deviceId,
            params string[] words)
        {
            if (deviceId == null || deviceId <= 0)
                return await ExecuteCommandAsync(await DefaultConnAsync(), words);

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
            conn ??= await DefaultConnAsync();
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
        // device = null → الجهاز الافتراضي (DefaultDeviceId ثم Ip ثم جهاز مفعّل وحيد)
        // =========================================================

        public async Task<List<ActiveUser>> GetActiveUsers(MikroTikDevice device)
        {
            var conn = await ResolveConnAsync(device);
            return await GetActiveUsersInternal(conn);
        }

        public async Task<List<ActiveUser>> GetActiveUsersByDeviceId(int deviceId)
        {
            var device = await GetDeviceAsync(deviceId);
            return await GetActiveUsers(device);
        }

        /// <summary>
        /// هل بابُ الـAPI مفتوحٌ أصلاً؟ يسألُهُ مُغلِقُ الجلساتِ البائتةِ قبلَ أن يُحاوِلَ
        /// كلَّ علبةٍ على حِدَةٍ: مع «MikroTik:Enabled=false» لا إثباتَ من راوترٍ، والجوابُ
        /// يُقالُ مرّةً في التقريرِ لا مئةُ استثناءٍ في السجلِّ.
        /// </summary>
        public bool IsApiEnabled => _enabled;

        /// <summary>
        /// عناوينُ ARP كما يراها الراوترُ نفسُهُ. قائمةٌ لا عدٌّ: من قرأَ ARPَ راوترٍ
        /// مجاورٍ برهنَ حضوراً في غيرِ محلِّهِ، والفشلُ يُرمى لا يُرجَعُ صفراً — صفرُ
        /// «لم نُجِبْ» و«لا أحدَ عندَنَا» حالتانِ، والثانيةُ وحدَها دليلُ غيابٍ.
        /// </summary>
        public async Task<List<string>> GetArpAddressesAsync(int deviceId)
        {
            var rows = GetDataRows(await ExecuteOnDeviceIdAsync(deviceId, "/ip/arp/print"));
            var addresses = new List<string>(rows.Count);
            foreach (var row in rows)
            {
                var address = GetValue(row, "address");
                if (!string.IsNullOrWhiteSpace(address)) addresses.Add(address.Trim());
            }
            return addresses;
        }

        /// <summary>
        /// مجمّعات العناوين كما هي مكتوبةٌ في الراوتر (/ip/pool). القراءةُ وحدها: الاسمُ والمدى
        /// وسطرُ التعليقِ — ولا تُنشِئُ بطاقةً في اللوحةِ ولا تمسُّ شيئاً على الجهازِ.
        /// </summary>
        public async Task<List<RouterIpPool>> GetIpPoolsAsync(int? deviceId)
        {
            var rows = GetDataRows(await ExecuteOnDeviceIdAsync(deviceId,
                "/ip/pool/print", "=.proplist=name,ranges,comment"));

            var pools = new List<RouterIpPool>(rows.Count);
            foreach (var row in rows)
            {
                var name = GetValue(row, "name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                pools.Add(new RouterIpPool
                {
                    Name = name.Trim(),
                    Ranges = (GetValue(row, "ranges") ?? "").Trim(),
                    Comment = (GetValue(row, "comment") ?? "").Trim()
                });
            }
            return pools;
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
                    var users = await GetActiveUsersInternal(await DefaultConnAsync());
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
            return await GetActiveUsersInternal(await DefaultConnAsync());
        }

        private async Task<List<ActiveUser>> GetActiveUsersInternal(ConnInfo conn)
        {
            var users =
                new List<ActiveUser>();

            var hotSpot = IsHotSpot(conn);

            try
            {
                var response =
                    await ExecuteCommandAsync(
                        conn,
                        hotSpot ? "/ip/hotspot/active/print" : "/ppp/active/print",
                        hotSpot
                            ? "=.proplist=username,address,uptime,mac-address,service,bytes-in,bytes-out"
                            : "=.proplist=name,address,uptime,caller-id,service,bytes-in,bytes-out");

                var rows =
                    GetDataRows(response);

                foreach (var row in rows)
                {
                    var name = hotSpot ? GetValue(row, "username") : GetValue(row, "name");

                    // سطرُ HotSpotٍ بلا اسمٍ آلَةٌ ارتبطتْ بالواي‑فاي ولم تدخلْ بعدُ:
                    // لا مشتركَ يَستَدلُّ عليهِ، وعرضُهُ في قائمةِ المتصلين يملأُ الشاشةَ أسطراً فارغةً.
                    if (hotSpot && string.IsNullOrWhiteSpace(name))
                        continue;

                    users.Add(
                        new ActiveUser
                        {
                            Name = name,
                            Address = GetValue(row, "address"),
                            Uptime = GetValue(row, "uptime"),
                            CallerId = hotSpot ? GetValue(row, "mac-address") : GetValue(row, "caller-id"),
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

            var conn = await ResolveConnAsync(device);
            var hotSpot = IsHotSpot(conn);

            List<Dictionary<string, string>> rows;
            try
            {
                // قائمةُ PPPoEٍ على راوترِ HotSpotٍ فارغةٌ دائماً، فالفصلُ منها يقولُ
                // «لا جلسةَ» بينما المشتركُ داخلَ الشبكةِ على `/ip hotspot active`.
                var response = await ExecuteCommandAsync(
                    conn,
                    hotSpot ? "/ip/hotspot/active/print" : "/ppp/active/print",
                    hotSpot ? $"?username={username}" : $"?name={username}");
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
                        hotSpot ? "/ip/hotspot/active/remove" : "/ppp/active/remove",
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
            var conn = await ResolveConnAsync(device);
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
            var conn = await ResolveConnAsync(device);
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
            var conn = await ResolveConnAsync(device);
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
            var conn = await ResolveConnAsync(device);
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
            var conn = await ResolveConnAsync(device);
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
            var conn = await ResolveConnAsync(device);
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

        /// <summary>
        /// تغييرُ حدِّ اسمٍ على جهازٍ برقمِهِ. رقمٌ غائبٌ أو صفرٌ ليسَ «جهازاً غيرَ موجودٍ»:
        /// هو البطاقةُ لم تُربطْ، فيُمسى الافتراضيُّ لا غيرُ، ولا يُرمى اللومُ على صاحبِ الطلبِ.
        /// </summary>
        public async Task<(bool Applied, PppSessionState Session)> UpdateUserSpeedByDeviceId(string username, string newProfile, int? deviceId)
        {
            var device = await GetDeviceForClientAsync(deviceId);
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
            var conn = await ResolveConnAsync(device);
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
            var conn = await ResolveConnAsync(device);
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
            var conn = await ResolveConnAsync(device);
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

        /// <summary>
        /// إحصاء ARP تقريبي مرتبط بعنوان العميل (غالباً 1 على PPPoE).
        /// الوصلةُ من معرَّفٍ لا من الافتراضية: من قرأَ ARPَ برجٍ ثانٍ ليُكملَ شاشةَ
        /// مشتركٍ في أوّلِ برجٍ عدَّ جيرانَ غيرِهِ، والفشلُ هنا صفرٌ كاذبٌ لا «لم نقرأْ».
        /// </summary>
        public async Task<int?> CountArpNearAsync(string ip, int? deviceId = null)
        {
            if (string.IsNullOrWhiteSpace(ip)) return 0;
            List<List<string>> response;
            try
            {
                response = await ExecuteOnDeviceIdAsync(deviceId, "/ip/arp/print");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CountArpNear {Ip}: لم تُقرَأْ قائمةُ ARP من {Device}",
                    ip, deviceId.GetValueOrDefault() > 0 ? $"الجهاز {deviceId}" : "الوصلة الافتراضية");
                return null;
            }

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

        /// <summary>
        /// قراءة سرعة لحظية على واجهة (إن وُجدت). المفتّحُ يُتَّخذُ مرّةً واحدة:
        /// خمسةُ أسماءٍ مرشَّحةٍ على راوترٍ صامتٍ كانت تعني خمسَ محاولاتِ اتصالٍ تُرمى
        /// جميعاً في فراغٍ فتظهرُ الشاشةُ «٠ bps» كأنَّ الرابطَ ساكنٌ وهو لم يُسأَلْ.
        /// </summary>
        public async Task<(long rxBps, long txBps, string iface, bool trafficRead)> TryMonitorTrafficAsync(
            string username, int? deviceId = null)
        {
            ConnInfo conn;
            try
            {
                conn = deviceId.GetValueOrDefault() > 0
                    ? FromDevice(await GetDeviceAsync(deviceId.Value))
                    : await DefaultConnAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "MonitorTraffic {User}: الراوترُ لم يُجِبْ على فتحِ الجلسة", username);
                return (0, 0, "", false);
            }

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
                        conn,
                        "/interface/monitor-traffic",
                        $"=interface={iface}",
                        "=once=");
                    var rows = GetDataRows(response);
                    var row = rows.FirstOrDefault();
                    if (row == null) continue;
                    // سطرٌ صفرُ العدّادِ قراءةٌ ناجحةٌ على رابطٍ ساكن، لا إخفاقٌ يُجرَّبُ
                    // اسمٌ ثانٍ بعده: الاسمُ موجودٌ والواجهةُ هي هي في الحالتين.
                    return (ParseLong(GetValue(row, "rx-bits-per-second")),
                            ParseLong(GetValue(row, "tx-bits-per-second")),
                            iface, true);
                }
                catch
                {
                    // جرب الاسم التالي
                }
            }
            return (0, 0, "", true);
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

        /// <summary>
        /// أسبابٌ تسمّي ما ينقص ليصلَ PPPoE إلى FreeRADIUS، أو null حينَ لم تُقرَأْ
        /// إعداداتُ الراديوسَ من الجهازِ. القائمةُ الفارغةُ هي الحالةُ السليمةُ وحدها.
        /// </summary>
        public List<string> RadiusWarnings { get; set; }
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
        public string Platform { get; set; }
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