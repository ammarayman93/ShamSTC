#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ISPSystem.Services
{
    /// <summary>
    /// علب Ubiquiti (Rocket / PowerBeam / LiteBeam / NS / LTU) على واجهتها الويب.
    ///
    /// airOS تكلّم ثلاث لهجات حسب الجيل: الواجهة الجديدة في 8 (‎/api/auth ثم
    /// ‎/status.cgi وgetcfg.cgi بترويسة X-CSRF-ID)، وJSON-RPC في 5.6 و6
    /// (‎/session ثم ‎/rpc.cgi)، وصور CGI الأقدم (‎/cgi-bin/ap_info.cgi وap_set.cgi).
    /// تُجرَّب اللهجات كلَّ عملية، وتُعلَّم الناجحةُ في Extra["dialect"] حتى تظهر
    /// الحقيقة في الشاشة بدل أن يُخمنها من يقرأ السجل بعد شهر.
    /// </summary>
    public sealed class RadioAirOsDriver : IRadioDriver
    {
        private readonly TimeSpan _timeout;

        public RadioAirOsDriver(TimeSpan timeout)
        {
            _timeout = timeout;
        }

        public string Name => "Ubiquiti (airOS)";

        public bool Handles(string vendor) =>
            string.Equals((vendor ?? "").Trim(), "Ubiquiti", StringComparison.OrdinalIgnoreCase);

        public async Task<RadioSettings> ReadAsync(RadioTarget t, CancellationToken ct)
        {
            using var session = new RadioHttpSession(t, _timeout);
            var dialect = await LoginAsync(session, t, ct);
            return await SnapshotAsync(session, t, dialect, ct);
        }

        public async Task<RadioSettings> ApplyAsync(RadioTarget t, RadioSettings desired, CancellationToken ct)
        {
            using var session = new RadioHttpSession(t, _timeout);
            var dialect = await LoginAsync(session, t, ct);

            // الكتابةُ عبر واجهة airOS 8 تحتاج مساراً لم يُختبر على جهازٍ حيّ بعد،
            // ورفضُها برسالةٍ صريحة أصدقُ من كتابةٍ عمياء على هواءٍ عامل.
            if (dialect == "api8")
                throw new Exception($"{t.Label}: نظام airOS 8 مدعومٌ للقراءة فقط حالياً — "
                    + "الكتابة تحتاج مسار /api/cfg ولم تُثبت على جهاز بعد");

            var wireless = new Dictionary<string, object>();
            if (desired.FrequencyMHz != null) wireless["channel"] = desired.FrequencyMHz.Value;
            if (desired.ChannelWidthMHz != null) wireless["bandwidth"] = desired.ChannelWidthMHz.Value;
            if (desired.TxPowerDbm != null) wireless["outputPower"] = desired.TxPowerDbm.Value;
            if (!string.IsNullOrWhiteSpace(desired.Ssid)) wireless["ssid"] = desired.Ssid.Trim();
            if (!string.IsNullOrWhiteSpace(desired.Mode)) wireless["mode"] = AirMode(desired.Mode);
            if (!string.IsNullOrWhiteSpace(desired.Polarity)) wireless["polarity"] = AirPolarity(desired.Polarity);
            if (!string.IsNullOrWhiteSpace(desired.GuardInterval)) wireless["guardInterval"] = desired.GuardInterval.Trim();
            if (desired.RadioEnabled != null) wireless["enabled"] = desired.RadioEnabled.Value;

            if (wireless.Count == 0)
                throw new Exception($"{t.Label}: لا شيء يُكتب — كل الحقول مطابقةٌ لما على الهواء");

            if (dialect == "rpc")
            {
                await RpcAsync(session, t, ct, "setValue", new Dictionary<string, object>
                {
                    ["_0"] = new Dictionary<string, object> { ["radio"] = new Dictionary<string, object> { ["wireless"] = wireless } }
                });
            }
            else
            {
                // CGI القديم يقبل قصاصة JSON لا الوثيقة كاملة، فيبقى ما لم نلمسه كما هو
                var payload = JsonSerializer.Serialize(new Dictionary<string, object> { ["wireless"] = wireless });
                var path = dialect == "cgi-sta" ? "/cgi-bin/sta_set.cgi" : "/cgi-bin/ap_set.cgi";
                var written = await SendAsync(session, t, ct, HttpMethod.Post, path,
                    Form(new Dictionary<string, string> { ["radio.json"] = payload }));
                // 302 هنا نجاحٌ لا طرد: ap_set.cgi يردّ بتحويلٍ إلى الصفحة نفسها،
                // والفحصُ الصادق الوحيد هو إعادة القراءة في السطر التالي.
                if (written is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    throw RadioFail.Auth(t);
            }

            var after = await SnapshotAsync(session, t, dialect, ct);
            var stuck = NotApplied(desired, after);
            if (stuck.Any())
                throw new Exception($"{t.Label}: قَبِل الجهازُ الطلب لكنه لم يُظهر: {string.Join("، ", stuck)}. "
                    + "بعض العلَب تحتاج إعادة تفعيل الراديو لتأخذ القناة الجديدة");

            return after;
        }

        public Task<RadioSettings> SetRadioEnabledAsync(RadioTarget t, bool enabled, CancellationToken ct)
            => ApplyAsync(t, new RadioSettings { RadioEnabled = enabled }, ct);

        // ==== اللهجات ====

        private static readonly string[] ProbePaths = { "/cgi-bin/ap_info.cgi", "/cgi-bin/sta_info.cgi", "/systeminfo" };

        /// <summary>«api8» أو «rpc» أو «cgi-ap» أو «cgi-sta» — الدخولُ يحدّدها، لا الإعداد.</summary>
        private async Task<string> LoginAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct)
        {
            var denied = false;

            // 0) airOS 8: نموذجُ الدخول ثم ترويسةُ X-CSRF-ID
            var api8 = await TryLoginApi8Async(session, t, ct);
            if (api8 != null) return api8;

            // 1) airOS 5.6 / 6: جلسة JSON ثم rpc
            var status = await SendAsync(session, t, ct, HttpMethod.Post, "/session",
                Json(new Dictionary<string, object> { ["username"] = User(t), ["password"] = t.Password ?? "" }));
            if (status == HttpStatusCode.OK || status == HttpStatusCode.NoContent || status == HttpStatusCode.Created)
                return "rpc";
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) denied = true;

            // 2) airOS 5: نموذج دخولٌ ثم أيُّ قراءةٍ تنجح tellingly
            foreach (var loginPath in new[] { "/cgi-bin/login.cgi", "/login.cgi" })
            {
                status = await SendAsync(session, t, ct, HttpMethod.Post, loginPath,
                    Form(new Dictionary<string, string>
                    {
                        ["username"] = User(t), ["password"] = t.Password ?? "", ["submit"] = "Login"
                    }));
                if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) denied = true;
                if (status == null) continue;

                foreach (var probe in ProbePaths)
                {
                    var json = await TryGetJsonAsync(session, t, ct, probe);
                    if (json == null) continue;
                    return probe.Contains("sta_info", StringComparison.OrdinalIgnoreCase) ? "cgi-sta" : "cgi-ap";
                }
            }

            if (denied) throw RadioFail.Auth(t);
            throw RadioFail.Protocol(t, "/session و login.cgi");
        }

        /// <summary>
        /// الواجهةُ الجديدة (airOS 8): الدخولُ نموذجٌ إلى ‎/api/auth، والردُّ الناجح
        /// يحمل ترويسةَ X-CSRF-ID التي تُلزم كلَّ طلبٍ بعده — بلا حفظها تُرفض قراءةُ
        /// الحالة بـ403 فتُقرأ البطاقةُ «مرفوضة» وبياناتُها صحيحة. يعيد «api8» عند
        /// النجاح، وnull إن كان الجهاز على لهجةٍ أقدم (404 أو تحويل).
        /// </summary>
        private async Task<string> TryLoginApi8Async(RadioHttpSession session, RadioTarget t, CancellationToken ct)
        {
            try
            {
                using var req = Request(HttpMethod.Post, t, "/api/auth",
                    Form(new Dictionary<string, string> { ["username"] = User(t), ["password"] = t.Password ?? "" }));
                using var res = await session.Http.SendAsync(req, ct);
                var body = await res.Content.ReadAsStringAsync(ct);

                if ((int)res.StatusCode is 401 or 403 || HasJsonError(body))
                    throw RadioFail.Auth(t);
                if (!res.IsSuccessStatusCode) return null;

                session.CsrfId = res.Headers.TryGetValues("X-CSRF-ID", out var values)
                    ? values.FirstOrDefault()
                    : null;
                return "api8";
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException)
            {
                throw Translate(ex, t);
            }
        }

        private static bool HasJsonError(string body)
        {
            using var doc = RadioJson.Parse(body);
            return doc != null && doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var err)
                && err.ValueKind != JsonValueKind.Null;
        }

        private async Task<RadioSettings> SnapshotAsync(RadioHttpSession session, RadioTarget t, string dialect, CancellationToken ct)
        {
            if (dialect == "api8")
                return await SnapshotApi8Async(session, t, ct);

            string json = null;
            if (dialect == "rpc")
            {
                json = await RpcAsync(session, t, ct, "getValue",
                    new Dictionary<string, object> { ["_0"] = new[] { "radio", "system", "network" } });
            }
            else
            {
                var path = dialect == "cgi-sta" ? "/cgi-bin/sta_info.cgi" : "/cgi-bin/ap_info.cgi";
                json = await PostForJsonAsync(session, t, ct, path) ?? await TryGetJsonAsync(session, t, ct, path);
            }

            using var doc = RadioJson.Parse(json);
            if (doc == null) throw RadioFail.Protocol(t, dialect);

            var s = Map(doc.RootElement);
            s.Extra["dialect"] = dialect;
            return s;
        }

        /// <summary>
        /// قراءة airOS 8: ‎/status.cgi يردّ جُسوناً حيّاً (freq/chanbw/txpower/ssid)،
        /// و‎/getcfg.cgi يردّ نصّاً سطرياً «مفتاح=قيمة»، فيُدمج الاثنان: الحالةُ تعطي
        /// ما على الهواء، والإعدادُ يعطي وصلَ الراديو والنطاق والطراز. إن لم يُفهم
        /// أيٌّ منهما فالعطلُ في الجهاز لا في الأسرار.
        /// </summary>
        private async Task<RadioSettings> SnapshotApi8Async(RadioHttpSession session, RadioTarget t, CancellationToken ct)
        {
            RadioSettings s = null;

            var status = await GetApi8TextAsync(session, t, ct, "/status.cgi");
            using (var doc = RadioJson.Parse(status))
            {
                if (doc != null) s = Map(doc.RootElement);
            }

            // الإعدادُ النصّي يكمل ما لا يعطيه ‎/status.cgi: وصلُ الراديو والنطاق
            // والطراز، وهو أيضاً بديلٌ كاملٌ إن كان ردُّ الحالة غير مفهوم.
            var cfg = await GetApi8TextAsync(session, t, ct, "/getcfg.cgi");
            var flat = ParseFlat(cfg);
            if (flat.Count > 0)
                s = Merge(s, MapFlat(flat));

            if (s == null || (s.FrequencyMHz == null && s.Ssid == null && s.ChannelWidthMHz == null))
                throw RadioFail.Protocol(t, "airOS 8 (/status.cgi و /getcfg.cgi)");

            // صفحةُ الطراز عامةٌ بلا دخول، وهي أوثقُ مصدرٍ لاسم الجهاز
            var pub = await TryGetJsonAsync(session, t, ct, "/api/info/public");
            using (var doc = RadioJson.Parse(pub))
            {
                if (doc != null)
                    s.Model ??= RadioJson.Text(RadioJson.Find(doc.RootElement, "product_name", "productName"));
            }

            s.Extra["dialect"] = "api8";
            return s;
        }

        /// <summary>طلبُ GET بعد الدخول: ترويسةُ الحماية إلزامية، و401/403 رفضُ سرٍّ لا عطلُ شبكة.</summary>
        private async Task<string> GetApi8TextAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct, string path)
        {
            try
            {
                using var req = Request(HttpMethod.Get, t, path, content: null);
                if (!string.IsNullOrEmpty(session.CsrfId))
                    req.Headers.TryAddWithoutValidation("X-CSRF-ID", session.CsrfId);
                using var res = await session.Http.SendAsync(req, ct);
                if ((int)res.StatusCode is 401 or 403) throw RadioFail.Auth(t);
                if (!res.IsSuccessStatusCode) return null;
                return await res.Content.ReadAsStringAsync(ct);
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException)
            {
                throw Translate(ex, t);
            }
        }

        private static RadioSettings Merge(RadioSettings primary, RadioSettings fallback)
        {
            if (primary == null) return fallback;
            if (fallback == null) return primary;

            primary.FrequencyMHz ??= fallback.FrequencyMHz;
            primary.ChannelWidthMHz ??= fallback.ChannelWidthMHz;
            primary.TxPowerDbm ??= fallback.TxPowerDbm;
            primary.Ssid ??= fallback.Ssid;
            primary.Mode ??= fallback.Mode;
            primary.RadioEnabled ??= fallback.RadioEnabled;
            primary.Model ??= fallback.Model;
            primary.MacAddress ??= fallback.MacAddress;
            primary.Firmware ??= fallback.Firmware;
            primary.SerialNumber ??= fallback.SerialNumber;
            primary.NoiseDbm ??= fallback.NoiseDbm;
            primary.SnrDb ??= fallback.SnrDb;
            primary.UptimeSeconds ??= fallback.UptimeSeconds;
            primary.CpuLoadPercent ??= fallback.CpuLoadPercent;
            primary.MemoryUsedPercent ??= fallback.MemoryUsedPercent;
            primary.TrafficInBytes ??= fallback.TrafficInBytes;
            primary.TrafficOutBytes ??= fallback.TrafficOutBytes;
            foreach (var kv in fallback.Extra)
                if (!primary.Extra.ContainsKey(kv.Key)) primary.Extra[kv.Key] = kv.Value;
            return primary;
        }

        // ==== الإعدادُ النصّي (airOS 8) ====

        /// <summary>«radio.1.freq=5180» سطراً سطراً — بلا تفسيرٍ زائد ولا حساسيةٍ لحالة الحرف.</summary>
        private static Dictionary<string, string> ParseFlat(string text)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in (text ?? "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            return map;
        }

        /// <summary>يقرأ «قسم.فهرس.اسم» من الإعداد المسطّح، بأول اسمٍ مطابق.</summary>
        private static string PickFlat(IDictionary<string, string> cfg, string section, params string[] names)
        {
            foreach (var name in names)
                foreach (var kv in cfg)
                {
                    var parts = kv.Key.Split('.');
                    if (parts.Length == 3
                        && parts[0].Equals(section, StringComparison.OrdinalIgnoreCase)
                        && parts[2].Equals(name, StringComparison.OrdinalIgnoreCase))
                        return string.IsNullOrWhiteSpace(kv.Value) ? null : kv.Value.Trim();
                }
            return null;
        }

        private static RadioSettings MapFlat(IDictionary<string, string> cfg)
        {
            var s = new RadioSettings
            {
                FrequencyMHz = IntOf(PickFlat(cfg, "radio", "freq", "frequency")),
                ChannelWidthMHz = IntOf(PickFlat(cfg, "radio", "chanbw", "bandwidth")),
                TxPowerDbm = IntOf(PickFlat(cfg, "radio", "txpower", "outputPower")),
                Ssid = PickFlat(cfg, "wireless", "ssid", "essid"),
                Mode = NormalizeMode(PickFlat(cfg, "wireless", "mode")),
                Model = PickFlat(cfg, "board", "board_name", "model", "product_name"),
                MacAddress = PickFlat(cfg, "board", "mac", "macaddr")
            };

            s.RadioEnabled = FlagOf(PickFlat(cfg, "radio", "status", "enabled"))
                             ?? FlagOf(PickFlat(cfg, "wireless", "status"));

            // قسمُ النظام في ملفِ الإعداد يعطي ما لا تعطيهِ صفحةُ الحالة عند بعض
            // الأجيال: عمرُ الإقلاعُ والحِمل. وما لا يردُّهُ السطرُ يُترك فارغاً.
            s.NoiseDbm = RadioMetrics.Dbm(PickFlat(cfg, "radio", "channel-noise", "noise", "chanoisefloor"));
            s.UptimeSeconds = RadioMetrics.UptimeSeconds(PickFlat(cfg, "system", "uptime", "up_time"));
            s.CpuLoadPercent = RadioMetrics.Percent(PickFlat(cfg, "system", "cpu", "cpu_load"));
            s.MemoryUsedPercent = RadioMetrics.Percent(PickFlat(cfg, "system", "mem_usage", "memory_used"));
            s.DeriveSnr();

            var country = PickFlat(cfg, "radio", "countrycode", "country");
            if (country != null) s.Extra["country"] = country;

            return s;
        }

        private static int? IntOf(string v)
        {
            var digits = new string((v ?? "").Where(c => char.IsDigit(c) || c == '-').ToArray());
            return int.TryParse(digits, out var n) ? n : null;
        }

        private static bool? FlagOf(string v)
        {
            var t = (v ?? "").Trim().ToLowerInvariant();
            return t switch
            {
                "1" or "yes" or "true" or "on" or "enabled" or "up" => true,
                "0" or "no" or "false" or "off" or "disabled" or "down" => false,
                _ => null
            };
        }

        private async Task<string> RpcAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct,
            string method, IDictionary<string, object> param)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = param
            });

            using var req = Request(HttpMethod.Post, t, "/rpc.cgi", Json(body));
            var text = await SendForJsonAsync(session, req, t, ct);
            return EnsureNoRpcError(text, t);
        }

        /// <summary>
        /// JSON-RPC يردّ 200 وأخطاءَه في الجسم: من لا يقرأ «error» يظن أن الأمر نُفّذ.
        /// </summary>
        private static string EnsureNoRpcError(string text, RadioTarget t)
        {
            using var doc = RadioJson.Parse(text);
            if (doc != null && doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var err)
                && err.ValueKind != JsonValueKind.Null)
            {
                var message = RadioJson.Text(RadioJson.Find(err, "message", "code", "faultString"))
                              ?? err.GetRawText();
                throw new Exception($"{t.Label}: رفضت airOS الأمر — {message}");
            }

            return text;
        }

        private async Task<string> PostForJsonAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct, string path)
        {
            using var req = Request(HttpMethod.Post, t, path,
                Form(new Dictionary<string, string> { ["json"] = "true", ["mode"] = "json" }));
            return await SendForJsonAsync(session, req, t, ct, allowRedirectToLogin: true);
        }

        private async Task<string> TryGetJsonAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct, string path)
        {
            try
            {
                using var req = Request(HttpMethod.Get, t, path, content: null);
                using var res = await session.Http.SendAsync(req, ct);
                if (!res.IsSuccessStatusCode) return null;
                var text = await res.Content.ReadAsStringAsync(ct);
                return IsJsonish(text) ? text : null;
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException)
            {
                throw Translate(ex, t);
            }
        }

        // ==== النقل ====

        private sealed class JsonContent : StringContent
        {
            public JsonContent(string json) : base(json, Encoding.UTF8, "application/json") { }
        }

        private static HttpContent Json(string body) => new JsonContent(body);

        private static HttpContent Json(object body) => new JsonContent(JsonSerializer.Serialize(body));

        private static HttpContent Form(IDictionary<string, string> form) => new FormUrlEncodedContent(form);

        private static string User(RadioTarget t)
            => string.IsNullOrWhiteSpace(t.Username) ? "ubnt" : t.Username.Trim();

        private static HttpRequestMessage Request(HttpMethod method, RadioTarget t, string path, HttpContent content)
        {
            var req = new HttpRequestMessage(method, t.BaseUrl + path);
            if (content != null) req.Content = content;
            return req;
        }

        private async Task<HttpStatusCode?> SendAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct,
            HttpMethod method, string path, HttpContent content)
        {
            try
            {
                using var req = Request(method, t, path, content);
                using var res = await session.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                return res.StatusCode;
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException)
            {
                throw Translate(ex, t);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private async Task<string> SendForJsonAsync(RadioHttpSession session, HttpRequestMessage req, RadioTarget t,
            CancellationToken ct, bool allowRedirectToLogin = false)
        {
            try
            {
                using var res = await session.Http.SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);

                if ((int)res.StatusCode is 401 or 403)
                    throw RadioFail.Auth(t);
                if ((int)res.StatusCode == 302 || (allowRedirectToLogin && LooksLikeHtml(text) && !res.IsSuccessStatusCode))
                    throw RadioFail.Auth(t);
                if (!res.IsSuccessStatusCode)
                    throw new Exception($"{t.Label}: ردّ {(int)res.StatusCode} من الجهاز — {FirstLine(text, 140)}");

                return text;
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException)
            {
                throw Translate(ex, t);
            }
        }

        private Exception Translate(Exception ex, RadioTarget t)
            => ex is OperationCanceledException ? RadioFail.Timeout(t, ex) : RadioFail.Unreachable(t, ex.Message);

        private static bool LooksLikeHtml(string text)
            => (text ?? "").TrimStart().StartsWith("<", StringComparison.Ordinal);

        private static bool IsJsonish(string text)
        {
            var t = (text ?? "").TrimStart();
            return t.StartsWith("{", StringComparison.Ordinal) || t.StartsWith("[", StringComparison.Ordinal);
        }

        private static string FirstLine(string text, int max)
        {
            var t = (text ?? "").Trim();
            var cut = t.Split('\n').FirstOrDefault() ?? "";
            return cut.Length > max ? cut.Substring(0, max) : cut;
        }

        // ==== الخريطة ====

        /// <summary>أسماء airOS عبر الأجيال: channel وfrequency وbandwidth وoutputPower…</summary>
        private static RadioSettings Map(JsonElement root)
        {
            var s = new RadioSettings
            {
                FrequencyMHz = RadioJson.Int(RadioJson.Find(root, "channel", "frequency", "centerFreq", "freq")),
                ChannelWidthMHz = RadioJson.Int(RadioJson.Find(root, "bandwidth", "channelWidth", "width", "chanbw")),
                TxPowerDbm = RadioJson.Int(RadioJson.Find(root, "outputPower", "txPower", "power", "txpower")),
                Ssid = RadioJson.Text(RadioJson.Find(root, "ssid", "essid", "network_name")),
                Mode = NormalizeMode(RadioJson.Text(RadioJson.Find(root, "mode", "operationMode"))),
                Polarity = NormalizePolarity(RadioJson.Text(RadioJson.Find(root, "polarity", "antenna"))),
                GuardInterval = RadioJson.Text(RadioJson.Find(root, "guardInterval", "gi")),
                MacAddress = RadioJson.Text(RadioJson.Find(root, "macAddress", "mac")),
                Model = RadioJson.Text(RadioJson.Find(root, "model", "productName", "productNameLocalized")),
                SerialNumber = RadioJson.Text(RadioJson.Find(root, "serialNumber", "serialNumberFormatted", "serial")),
                Firmware = RadioJson.Text(RadioJson.Find(root, "firmwareVersion", "softwareVersion", "version")),
                SignalDbm = RadioJson.Double(RadioJson.Find(root, "signalLevel", "rssi", "signal")),
                TxRateMbps = RadioJson.Double(RadioJson.Find(root, "txRate", "currentTxRate", "txThroughput", "tx_rate")),
                RxRateMbps = RadioJson.Double(RadioJson.Find(root, "rxRate", "currentRxRate", "rxThroughput", "rx_rate")),
            };

            s.RadioEnabled = RadioJson.Flag(RadioJson.Find(root, "enabled", "radioEnabled"))
                             ?? Invert(RadioJson.Flag(RadioJson.Find(root, "disabled", "txDisabled")));

            var clients = RadioJson.Find(root, "associatedDevices", "connectedStations", "stations", "clients", "sta_count", "staCount");
            if (clients != null)
                s.ConnectedClients = clients.Value.ValueKind == JsonValueKind.Array
                    ? clients.Value.GetArrayLength()
                    : RadioJson.Int(clients);

            // ==== قياساتٌ تُقرأ ولا تُكتب ====
            //
            // كلِّ جيلٍ يسمّي الحقلَ بغير ما سماه أخوه، فيُطلب كلُّ قياسٍ بعدّة أسماءَ
            // من ردٍّ واحدٍ جاهز: ما لا يردّهُ الجهازُ يبقى فارغاً وتُسجّله مصفوفةُ
            // القدرات «لا دعم»، بدل أن يُختلَق صفرٌ يقرأه المشغّل «هواءً نظيفاً».
            s.NoiseDbm = RadioMetrics.Dbm(RadioJson.Text(RadioJson.Find(root,
                "ambientNoise", "channelNoise", "noiseFloor", "noise", "noisefloor")));
            s.SnrDb = RadioMetrics.Dbm(RadioJson.Text(RadioJson.Find(root, "cncr", "snr", "signalNoise")));
            s.UptimeSeconds = RadioMetrics.UptimeSeconds(RadioJson.Text(RadioJson.Find(root, "uptime", "upTime")));
            s.CpuLoadPercent = RadioMetrics.Percent(RadioJson.Text(RadioJson.Find(root, "cpuLoad", "cpuUsage", "cpu_used", "cpu")));
            s.MemoryUsedPercent = UsedPercent(root);

            // عدّادا الراديو تراكميّانِ منذ الإقلاع: صفرٌ عليهما بعد قراءةٍ سابقة يعني
            // أن العلبة أعادت الإقلاع لا أنها لم تنقل شيئاً — وهذا هو خبرُ التنبيه.
            s.TrafficInBytes = RadioMetrics.Bytes(RadioJson.Text(RadioJson.Find(root, "rxBytes", "rxBytesTotal", "rx_bytes")));
            s.TrafficOutBytes = RadioMetrics.Bytes(RadioJson.Text(RadioJson.Find(root, "txBytes", "txBytesTotal", "tx_bytes")));
            s.DeriveSnr();

            var country = RadioJson.Text(RadioJson.Find(root, "countryCode", "country"));
            if (country != null) s.Extra["country"] = country;

            var band = RadioJson.Text(RadioJson.Find(root, "band", "bandCode"));
            if (band != null) s.Extra["band"] = band;

            return s;
        }

        private static bool? Invert(bool? v) => v == null ? null : !v.Value;

        /// <summary>
        /// نسبةُ المستخدَم من الذاكرة: جيلٌ يعطيها جاهزةً، وآخرُ يعطي الحرَّ والإجماليَّ.
        /// الحرُّ وحدَه لا يُقرأ «فراغاً» على علبةٍ لم يبقَ فيها ميغابايتٌ واحد.
        /// </summary>
        private static double? UsedPercent(JsonElement root)
        {
            var direct = RadioMetrics.Percent(RadioJson.Text(
                RadioJson.Find(root, "memUsage", "mem_usage", "memoryUsage", "memUsed")));
            if (direct != null) return direct;

            var total = RadioJson.Long(RadioJson.Find(root, "memTotal", "mem_total", "totalMemory"));
            var free = RadioJson.Long(RadioJson.Find(root, "memFree", "mem_free", "freeMemory"));
            if (total == null || free == null || total.Value <= 0 || free.Value > total.Value) return null;
            return Math.Round((total.Value - free.Value) * 100.0 / total.Value, 2);
        }

        private static string NormalizeMode(string raw)
        {
            var m = (raw ?? "").Trim().ToLowerInvariant();
            return m switch
            {
                "" => null,
                "ap" or "nap" or "master" => "AP",
                "sta" or "ptp-sta" or "station" or "managed" => "Station",
                "ptp" => "PtP",
                "bridge" => "Bridge",
                "monitor" => "Monitor",
                _ => raw.Trim()
            };
        }

        private static string AirMode(string desired)
            => desired.Trim().ToLowerInvariant() switch
            {
                "ap" => "nap",
                "station" => "ptp-sta",
                "ptp" => "ptp-ptp",
                "bridge" => "bridge",
                _ => desired.Trim()
            };

        private static string NormalizePolarity(string raw)
        {
            var p = (raw ?? "").Trim().ToLowerInvariant();
            if (p.Length == 0) return null;
            if (p.Contains("v") && p.Contains("h")) return "both";
            if (p.StartsWith("v")) return "V";
            if (p.StartsWith("h")) return "H";
            return raw.Trim();
        }

        private static string AirPolarity(string desired)
        {
            var p = (desired ?? "").Trim().ToLowerInvariant();
            return p switch
            {
                "v" => "vertical",
                "h" => "horizontal",
                "both" => "both",
                _ => p
            };
        }

        private static List<string> NotApplied(RadioSettings want, RadioSettings got)
        {
            var stuck = new List<string>();
            if (want.FrequencyMHz != null && got.FrequencyMHz != want.FrequencyMHz) stuck.Add("التردد");
            if (want.ChannelWidthMHz != null && got.ChannelWidthMHz != want.ChannelWidthMHz) stuck.Add("العرض");
            if (want.TxPowerDbm != null && got.TxPowerDbm != want.TxPowerDbm) stuck.Add("القدرة");
            if (want.Ssid != null && !string.Equals(got.Ssid, want.Ssid, StringComparison.Ordinal)) stuck.Add("الاسم SSID");
            if (want.RadioEnabled != null && got.RadioEnabled != want.RadioEnabled) stuck.Add("الحالة");
            return stuck;
        }
    }
}
