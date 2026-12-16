#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// Mimosa B/C (A5/B5/C5 و…): REST على ‎/rest/v1.
    ///
    /// الفرقُ الذي يُحسب هنا أن PUT في Mimosa يستبدل العقدة التي يُرسل لها لا يدمجها:
    /// قناةٌ تُكتب وحدها تمسح عرض النطاق المرفق بها. من هنا يقرأ المشغّل الوثيقة،
    /// يبدّل الحقلَ الذي طلبه المشغّل فقط، ثم يكتب العقدة كاملة — لا يُختَرع شكلٌ
    /// ثاني للجهاز لأنه أسهل للكتابة.
    /// </summary>
    public sealed class RadioMimosaDriver : IRadioDriver
    {
        private readonly TimeSpan _timeout;

        public RadioMimosaDriver(TimeSpan timeout)
        {
            _timeout = timeout;
        }

        public string Name => "Mimosa (REST)";

        public bool Handles(string vendor) =>
            string.Equals((vendor ?? "").Trim(), "Mimosa", StringComparison.OrdinalIgnoreCase);

        public async Task<RadioSettings> ReadAsync(RadioTarget t, CancellationToken ct)
        {
            using var session = new RadioHttpSession(t, _timeout);
            await LoginAsync(session, t, ct);
            return await SnapshotAsync(session, t, ct);
        }

        public async Task<RadioSettings> ApplyAsync(RadioTarget t, RadioSettings desired, CancellationToken ct)
        {
            using var session = new RadioHttpSession(t, _timeout);
            await LoginAsync(session, t, ct);

            var before = await GetJsonAsync(session, t, ct, RadioPath(t));
            using var beforeDoc = RadioJson.Parse(before);
            if (beforeDoc == null) throw RadioFail.Protocol(t, "GET radio/config");

            // الدمجُ على نسخةٍ من وثيقة الجهاز: ما لا يلمسه المشغّل يبقى كما هو
            var root = beforeDoc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var inner)
                && inner.ValueKind == JsonValueKind.Object)
                root = inner;

            var merged = CloneObject(root);
            if (desired.FrequencyMHz != null)
                SetIn(Child(merged, "channel"), "frequency", desired.FrequencyMHz.Value);
            if (desired.ChannelWidthMHz != null)
                SetIn(Child(merged, "channel"), "width", desired.ChannelWidthMHz.Value);
            if (desired.TxPowerDbm != null)
                merged["txPower"] = desired.TxPowerDbm.Value;
            if (!string.IsNullOrWhiteSpace(desired.Ssid))
                merged["ssid"] = desired.Ssid.Trim();
            if (!string.IsNullOrWhiteSpace(desired.Mode))
                merged["mode"] = MimosaMode(desired.Mode);
            if (!string.IsNullOrWhiteSpace(desired.Polarity))
                SetIn(Child(merged, "channel"), "pol", PolarityCode(desired.Polarity));
            if (desired.RadioEnabled != null)
                merged["state"] = desired.RadioEnabled.Value ? "enabled" : "disabled";

            await PutJsonAsync(session, t, ct, RadioPath(t), merged);

            var after = await SnapshotAsync(session, t, ct);
            var stuck = NotApplied(desired, after);
            if (stuck.Any())
                throw new Exception($"{t.Label}: كُتب الأمر لكن الجهاز لم يُظهر: {string.Join("، ", stuck)}. "
                    + "قد تكون القناة محجوزة بقانون الدولة (DFS) أو خارج ما تسمح به الرقاقة");

            return after;
        }

        public Task<RadioSettings> SetRadioEnabledAsync(RadioTarget t, bool enabled, CancellationToken ct)
            => ApplyAsync(t, new RadioSettings { RadioEnabled = enabled }, ct);

        // ==== internals ====

        private static string RadioPath(RadioTarget t)
        {
            var name = (t.RadioName ?? "").Trim();
            var digits = new string(name.Where(char.IsDigit).ToArray());
            var index = digits.Length > 0 ? int.Parse(digits, CultureInfo.InvariantCulture) : 0;
            return $"/rest/v1/radio/{index}/config";
        }

        private static async Task LoginAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["username"] = string.IsNullOrWhiteSpace(t.Username) ? "admin" : t.Username.Trim(),
                ["password"] = t.Password ?? ""
            });

            // علبةٌ لا تعرف المسارَ الأول تردّ 404 وقد تردّ 401؛ كلاهما «جرّب التالي»،
            // والرفضُ الحقيقي يظهر فقط حين تُجَرَّب المسارات كلها بلا جلسة.
            var rejected = false;

            foreach (var path in new[] { "/rest/v1/login/wireless", "/rest/v1/login" })
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, t.BaseUrl + path)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };

                HttpResponseMessage res;
                try
                {
                    res = await session.Http.SendAsync(req, ct);
                }
                catch (OperationCanceledException) { throw RadioFail.Timeout(t); }
                catch (HttpRequestException ex) { throw RadioFail.Unreachable(t, ex.Message); }

                using (res)
                {
                    var text = await res.Content.ReadAsStringAsync(ct);

                    if (res.IsSuccessStatusCode)
                    {
                        // بعض الإصدارات ترجع التوكن في الجسم بدل الكوبيز؛ والكوبيزُ نفسه
                        // قد يكون الاسمَ الوحيد المتاح. كلاهما جلسةٌ لا قيمةٌ تُعرض.
                        using var doc = RadioJson.Parse(text);
                        var token = doc == null
                            ? null
                            : RadioJson.Text(RadioJson.FindSessionValue(doc.RootElement,
                                "token", "authToken", "sessionToken", "accessToken", "jwt"));
                        if (token != null)
                            session.Http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + token);
                        return;
                    }

                    if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        rejected = true;
                        continue;
                    }
                }
            }

            if (rejected) throw RadioFail.Auth(t);
            throw RadioFail.Protocol(t, "POST /rest/v1/login");
        }

        private async Task<RadioSettings> SnapshotAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct)
        {
            var s = new RadioSettings();

            using (var doc = RadioJson.Parse(await GetJsonAsync(session, t, ct, RadioPath(t))))
            {
                if (doc == null) throw RadioFail.Protocol(t, "GET /rest/v1/radio/…/config");
                var root = Unwrap(doc.RootElement);

                s.FrequencyMHz = RadioJson.Int(RadioJson.Find(root, "frequency"));
                s.ChannelWidthMHz = RadioJson.Int(RadioJson.Find(root, "width", "channelWidth"));
                s.TxPowerDbm = RadioJson.Int(RadioJson.Find(root, "txPower", "power"));
                s.Ssid = RadioJson.Text(RadioJson.Find(root, "ssid", "name"));
                s.Mode = NormalizeMode(RadioJson.Text(RadioJson.Find(root, "mode")));
                s.RadioEnabled = StateToFlag(RadioJson.Text(RadioJson.Find(root, "state")));
                var pol = RadioJson.Int(RadioJson.Find(root, "pol"));
                s.Polarity = pol switch { 1 => "V", 2 => "H", 3 => "both", _ => RadioJson.Text(RadioJson.Find(root, "polarity")) };
            }

            // inventory + link: زينةٌ تُقرأ ولا تُكتب، وفشلُها لا يُبطل الإعدادات
            try
            {
                using var inv = RadioJson.Parse(await GetJsonAsync(session, t, ct, "/rest/v1/inventory"));
                if (inv != null)
                {
                    var root = Unwrap(inv.RootElement);
                    s.Model = RadioJson.Text(RadioJson.Find(root, "productName", "model", "name"));
                    s.SerialNumber = RadioJson.Text(RadioJson.Find(root, "serialNumber", "serialNum"));
                    s.Firmware = RadioJson.Text(RadioJson.Find(root, "softwareVersion", "firmwareVersion", "version"));
                    s.MacAddress = RadioJson.Text(RadioJson.Find(root, "macAddress", "ethMac"));
                }
            }
            catch (Exception) { /* قراءةٌ إضافية لا قرار */ }

            try
            {
                using var link = RadioJson.Parse(await GetJsonAsync(session, t, ct, "/rest/v1/link"));
                if (link != null)
                {
                    var root = Unwrap(link.RootElement);
                    s.SignalDbm = RadioJson.Double(RadioJson.Find(root, "rssi", "signal"));
                    s.TxRateMbps = RadioJson.Double(RadioJson.Find(root, "txRate", "capacityTx"));
                    s.RxRateMbps = RadioJson.Double(RadioJson.Find(root, "rxRate", "capacityRx"));
                    var clients = RadioJson.Find(root, "clientCount", "numClients", "stations");
                    if (clients != null)
                        s.ConnectedClients = clients.Value.ValueKind == JsonValueKind.Array
                            ? clients.Value.GetArrayLength() : RadioJson.Int(clients);

                    // الضجيجُ والعدّاداتُ في ردٍّ قائمٍ أصلاً، فلا تُطلب وثيقةٌ جديدةٌ
                    // لأجلها: رحلةٌ إضافيةٌ لكل علبةٍ في كل جولةٍ ثمنٌ يُدفع على الهواء.
                    s.NoiseDbm = RadioJson.Double(RadioJson.Find(root, "noise", "channelNoise", "noiseFloor"));
                    s.SnrDb = RadioJson.Double(RadioJson.Find(root, "snr", "signalToNoise"));
                    s.TrafficInBytes = RadioMetrics.Bytes(RadioJson.Text(RadioJson.Find(root, "rxBytes")));
                    s.TrafficOutBytes = RadioMetrics.Bytes(RadioJson.Text(RadioJson.Find(root, "txBytes")));
                    s.DeriveSnr();
                }
            }
            catch (Exception) { /* كما فوق */ }

            return s;
        }

        private async Task<string> GetJsonAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct, string path)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, t.BaseUrl + path);
            return await SendAsync(session, req, t, ct);
        }

        private async Task PutJsonAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct,
            string path, Dictionary<string, object> body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Put, t.BaseUrl + path)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            await SendAsync(session, req, t, ct);
        }

        private async Task<string> SendAsync(RadioHttpSession session, HttpRequestMessage req, RadioTarget t, CancellationToken ct)
        {
            try
            {
                using var res = await session.Http.SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);

                if (res.IsSuccessStatusCode) return text;
                if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw RadioFail.Auth(t);
                if (res.StatusCode == HttpStatusCode.NotFound)
                    throw new Exception($"{t.Label}: المسار غير موجود في هذا الجهاز ({req.RequestUri.AbsolutePath}) — "
                        + "تحقّق من اسم الراديو (0 أو 1) أو استخدم قالباً");

                throw new Exception($"{t.Label}: ردّ {(int)res.StatusCode} — {FirstLine(text, 140)}");
            }
            catch (OperationCanceledException) { throw RadioFail.Timeout(t); }
            catch (HttpRequestException ex) { throw RadioFail.Unreachable(t, ex.Message); }
        }

        private static JsonElement Unwrap(JsonElement root)
            => root.ValueKind == JsonValueKind.Object
               && root.TryGetProperty("result", out var inner)
               && inner.ValueKind == JsonValueKind.Object ? inner : root;

        private static Dictionary<string, object> CloneObject(JsonElement el)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in el.EnumerateObject())
            {
                if (RadioJson.IsSecretKey(p.Name)) continue;
                d[p.Name] = p.Value.ValueKind switch
                {
                    JsonValueKind.Object => CloneObject(p.Value),
                    JsonValueKind.Array => p.Value.EnumerateArray().Select(Leaf).ToList(),
                    _ => Leaf(p.Value)
                };
            }
            return d;
        }

        private static object Leaf(JsonElement el) => el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => el.TryGetInt64(out var l) ? (object)l : el.GetDouble(),
            JsonValueKind.String => el.GetString(),
            _ => null
        };

        private static Dictionary<string, object> Child(Dictionary<string, object> parent, string name)
        {
            if (parent.TryGetValue(name, out var v) && v is Dictionary<string, object> child) return child;
            var fresh = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            parent[name] = fresh;
            return fresh;
        }

        private static void SetIn(Dictionary<string, object> target, string key, object value) => target[key] = value;

        private static bool? StateToFlag(string state)
        {
            var s = (state ?? "").Trim().ToLowerInvariant();
            return s switch
            {
                "" => null,
                "enabled" or "up" or "running" => true,
                "disabled" or "down" or "cleaning" or "idle" => false,
                _ => null
            };
        }

        private static string MimosaMode(string desired)
            => desired.Trim().ToLowerInvariant() switch
            {
                "ap" or "ptp" or "bridge" => "AP",
                "station" => "CLIENT",
                "client" => "CLIENT",
                _ => desired.Trim()
            };

        private static string NormalizeMode(string raw)
        {
            var m = (raw ?? "").Trim().ToLowerInvariant();
            return m switch
            {
                "" => null,
                "ap" => "AP",
                "client" or "station" => "Station",
                "ptp" => "PtP",
                _ => raw.Trim()
            };
        }

        private static int PolarityCode(string desired)
            => (desired ?? "").Trim().ToLowerInvariant() switch
            {
                "v" or "vertical" => 1,
                "h" or "horizontal" => 2,
                "both" or "dual" => 3,
                _ => 1
            };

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

        private static string FirstLine(string text, int max)
        {
            var t = (text ?? "").Trim();
            var cut = t.Split('\n').FirstOrDefault() ?? "";
            return cut.Length > max ? cut.Substring(0, max) : cut;
        }
    }
}
