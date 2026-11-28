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
    /// airOS تكلّم لهجتين حسب الجيل: JSON-RPC في 5.6 و6 (‎/session ثم ‎/rpc.cgi)،
    /// وصور CGI الأقدم (‎/cgi-bin/ap_info.cgi وap_set.cgi). تُجرَّب اللهجتان كلَّ
    /// عملية، وتُعلَّم الناجحةُ في Extra["dialect"] حتى تظهر الحقيقة في الشاشة بدل
    /// أن يُخمنها من يقرأ السجل بعد شهر.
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

        /// <summary>«rpc» أو «cgi-ap» أو «cgi-sta» — الدخولُ يحدّدها، لا الإعداد.</summary>
        private async Task<string> LoginAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct)
        {
            var denied = false;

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

        private async Task<RadioSettings> SnapshotAsync(RadioHttpSession session, RadioTarget t, string dialect, CancellationToken ct)
        {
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
                FrequencyMHz = RadioJson.Int(RadioJson.Find(root, "channel", "frequency", "centerFreq")),
                ChannelWidthMHz = RadioJson.Int(RadioJson.Find(root, "bandwidth", "channelWidth", "width")),
                TxPowerDbm = RadioJson.Int(RadioJson.Find(root, "outputPower", "txPower", "power")),
                Ssid = RadioJson.Text(RadioJson.Find(root, "ssid", "essid", "network_name")),
                Mode = NormalizeMode(RadioJson.Text(RadioJson.Find(root, "mode", "operationMode"))),
                Polarity = NormalizePolarity(RadioJson.Text(RadioJson.Find(root, "polarity", "antenna"))),
                GuardInterval = RadioJson.Text(RadioJson.Find(root, "guardInterval", "gi")),
                MacAddress = RadioJson.Text(RadioJson.Find(root, "macAddress", "mac")),
                Model = RadioJson.Text(RadioJson.Find(root, "model", "productName", "productNameLocalized")),
                SerialNumber = RadioJson.Text(RadioJson.Find(root, "serialNumber", "serialNumberFormatted", "serial")),
                Firmware = RadioJson.Text(RadioJson.Find(root, "firmwareVersion", "softwareVersion", "version")),
                SignalDbm = RadioJson.Double(RadioJson.Find(root, "signalLevel", "rssi", "signal")),
                TxRateMbps = RadioJson.Double(RadioJson.Find(root, "txRate", "currentTxRate", "txThroughput")),
                RxRateMbps = RadioJson.Double(RadioJson.Find(root, "rxRate", "currentRxRate", "rxThroughput")),
            };

            s.RadioEnabled = RadioJson.Flag(RadioJson.Find(root, "enabled", "radioEnabled"))
                             ?? Invert(RadioJson.Flag(RadioJson.Find(root, "disabled", "txDisabled")));

            var clients = RadioJson.Find(root, "associatedDevices", "connectedStations", "stations", "clients");
            if (clients != null)
                s.ConnectedClients = clients.Value.ValueKind == JsonValueKind.Array
                    ? clients.Value.GetArrayLength()
                    : RadioJson.Int(clients);

            var country = RadioJson.Text(RadioJson.Find(root, "countryCode", "country"));
            if (country != null) s.Extra["country"] = country;

            var band = RadioJson.Text(RadioJson.Find(root, "band", "bandCode"));
            if (band != null) s.Extra["band"] = band;

            return s;
        }

        private static bool? Invert(bool? v) => v == null ? null : !v.Value;

        private static string NormalizeMode(string raw)
        {
            var m = (raw ?? "").Trim().ToLowerInvariant();
            return m switch
            {
                "" => null,
                "ap" or "nap" => "AP",
                "sta" or "ptp-sta" or "station" => "Station",
                "ptp" => "PtP",
                "bridge" => "Bridge",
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
