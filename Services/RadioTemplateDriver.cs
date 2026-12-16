#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Models;

namespace ISPSystem.Services
{
    /// <summary>
    /// كل ماركةٍ لا مشغّل لها مكتوب: كامبيوم، تاكارديا، والصيني بلا اسم. الكلامُ
    /// كله يأتي من RadioCommandTemplate — مساراتٌ وخريطة حقول، لا شيفرةٌ في كل إصدار.
    ///
    /// القالبُ يُعدّل الراديو ولا يُصلح الجهاز: مساراتُ إعادة التشغيل ومسح الإعدادات
    /// و تغيير كلمة المرور مرفوضةٌ هنا لا في الشاشة، لأن قالباً واحداً خاطئاً
    /// يُطبَّق على عشرة أبراج بضغطة. والقيمُ تُحقنُ مقوّسةً (JSON scalar أو
    /// url-encoded) فلا يصنع SSIDٌ فيه «}» أمراً آخر على الجهاز.
    /// </summary>
    public sealed class RadioTemplateDriver : IRadioDriver
    {
        /// <summary>ما لن يمرّ أبداً عبر قالب.</summary>
        private static readonly string[] DeniedTokens =
        {
            "reboot", "restart", "shutdown", "poweroff", "factory", "reset", "erase", "format",
            "wipe", "upgrade", "firmware", "fwupload", "delete", "remove", "unset-all",
            "passwd", "password", "changeuser", "adduser", "deluser", "account"
        };

        private readonly TimeSpan _timeout;

        public RadioTemplateDriver(TimeSpan timeout)
        {
            _timeout = timeout;
        }

        public string Name => "قالب أوامر";

        public bool Handles(string vendor) => true;

        public async Task<RadioSettings> ReadAsync(RadioTarget t, CancellationToken ct)
        {
            var tpl = Require(t);
            GuardPath(tpl.LoginPath, t, "مسار الدخول");
            GuardPath(tpl.ReadPath, t, "مسار القراءة");

            using var session = new RadioHttpSession(t, _timeout);
            await LoginAsync(session, t, tpl, ct);
            return await ReadCoreAsync(session, t, tpl, ct);
        }

        /// <summary>قراءةٌ على جلسةٍ مفتوحة — الكتابةُ تتحقق بها دون دخولٍ ثانٍ.</summary>
        private async Task<RadioSettings> ReadCoreAsync(RadioHttpSession session, RadioTarget t,
            RadioCommandTemplate tpl, CancellationToken ct)
        {
            var json = await SendAsync(session, t, ct, HttpMethod.Get, tpl.ReadPath, null);
            using var doc = RadioJson.Parse(json);
            if (doc == null)
                throw new Exception($"{t.Label}: ردّ القالب ليس JSON — حدّد مساراً يرجع بيانات لا صفحة HTML");

            var root = doc.RootElement;
            var map = Map(tpl);

            var s = new RadioSettings
            {
                FrequencyMHz = RadioJson.Int(Get(root, map, "frequency", "channel", "freq")),
                ChannelWidthMHz = RadioJson.Int(Get(root, map, "width", "bandwidth", "channelWidth")),
                TxPowerDbm = RadioJson.Int(Get(root, map, "power", "txPower", "outputPower")),
                Ssid = RadioJson.Text(Get(root, map, "ssid", "name", "essid")),
                Mode = RadioJson.Text(Get(root, map, "mode", "operationMode")),
                Polarity = RadioJson.Text(Get(root, map, "polarity", "antenna")),
                GuardInterval = RadioJson.Text(Get(root, map, "guard", "guardInterval")),
                RadioEnabled = RadioJson.Flag(Get(root, map, "enabled", "state")) ?? NullIfDisabled(root, map),
                Firmware = RadioJson.Text(Get(root, map, "firmware", "version", "softwareVersion")),
                Model = RadioJson.Text(Get(root, map, "model", "productName")),
                MacAddress = RadioJson.Text(Get(root, map, "mac", "macAddress")),
                SerialNumber = RadioJson.Text(Get(root, map, "serial", "serialNumber")),
                SignalDbm = RadioJson.Double(Get(root, map, "signal", "rssi")),
                TxRateMbps = RadioJson.Double(Get(root, map, "txRate", "capacityTx")),
                RxRateMbps = RadioJson.Double(Get(root, map, "rxRate", "capacityRx")),
                ConnectedClients = ClientCount(Get(root, map, "clients", "connectedClients", "stations")),

                // القياساتُ من خريطةِ القالب نفسها: من ضبطَ مسارَ الضجيج بيده يضبطُ
                // اسمَهُ أيضاً، فلا حاجةَ إلى مشغّلٍ مكتوبٍ لكل علبةٍ صينية.
                NoiseDbm = RadioMetrics.Dbm(RadioJson.Text(Get(root, map, "noise", "channelNoise", "noiseFloor"))),
                SnrDb = RadioMetrics.Dbm(RadioJson.Text(Get(root, map, "snr", "signalToNoise"))),
                UptimeSeconds = RadioMetrics.UptimeSeconds(RadioJson.Text(Get(root, map, "uptime", "upTime"))),
                CpuLoadPercent = RadioMetrics.Percent(RadioJson.Text(Get(root, map, "cpu", "cpuLoad"))),
                MemoryUsedPercent = RadioMetrics.Percent(RadioJson.Text(Get(root, map, "memory", "memUsage", "memoryUsed"))),
                TrafficInBytes = RadioMetrics.Bytes(RadioJson.Text(Get(root, map, "rxBytes", "trafficIn", "bytesIn"))),
                TrafficOutBytes = RadioMetrics.Bytes(RadioJson.Text(Get(root, map, "txBytes", "trafficOut", "bytesOut")))
            };

            s.DeriveSnr();
            return s;
        }

        /// <summary>عدّادُ العملاء رقمٌ عند مصنعٍ وقائمةُ محطاتٍ عند آخر — الاثنان عددٌ على الشاشة.</summary>
        private static int? ClientCount(JsonElement? el)
        {
            if (el == null) return null;
            var v = el.Value;
            return v.ValueKind == JsonValueKind.Array ? v.GetArrayLength() : RadioJson.Int(el);
        }

        public async Task<RadioSettings> ApplyAsync(RadioTarget t, RadioSettings desired, CancellationToken ct)
        {
            var tpl = Require(t);
            GuardPath(tpl.WritePath, t, "مسار الكتابة");
            GuardPath(tpl.LoginPath, t, "مسار الدخول");
            GuardPath(tpl.ReadPath, t, "مسار القراءة");

            var values = Values(t, tpl, desired);
            if (string.IsNullOrWhiteSpace(tpl.WritePath))
                throw new Exception($"{t.Label}: القالب بلا مسار كتابة — املأ «مسار الكتابة» و«بدن الكتابة» في شاشة القوالب");

            using var session = new RadioHttpSession(t, _timeout);
            await LoginAsync(session, t, tpl, ct);

            var verb = string.Equals((tpl.WriteVerb ?? "POST").Trim(), "PUT", StringComparison.OrdinalIgnoreCase)
                ? HttpMethod.Put
                : HttpMethod.Post;

            var body = Fill(tpl.WriteBody ?? "{}", values, json: LooksJson(tpl.WriteBody));
            await SendAsync(session, t, ct, verb, tpl.WritePath, body);

            // ما زال المشغّل يستحق أن يرى ما على الهواء بعد الكتابة، لا أن يرى طلبه
            var after = await ReadCoreAsync(session, t, tpl, ct);
            var stuck = new List<string>();
            if (desired.FrequencyMHz != null && after.FrequencyMHz != desired.FrequencyMHz) stuck.Add("التردد");
            if (desired.ChannelWidthMHz != null && after.ChannelWidthMHz != desired.ChannelWidthMHz) stuck.Add("العرض");
            if (desired.TxPowerDbm != null && after.TxPowerDbm != desired.TxPowerDbm) stuck.Add("القدرة");
            if (stuck.Any())
                throw new Exception($"{t.Label}: أُرسل الأمر ولم تظهر: {string.Join("، ", stuck)} — "
                    + "راجع خريطة الحقول في القالب؛ قد يكون الاسم في ردّ الجهاز غير ما كُتب");

            return after;
        }

        public async Task<RadioSettings> SetRadioEnabledAsync(RadioTarget t, bool enabled, CancellationToken ct)
        {
            var tpl = Require(t);
            var path = enabled ? tpl.EnablePath : tpl.DisablePath;
            if (string.IsNullOrWhiteSpace(path))
                throw new Exception($"{t.Label}: القالب لا يحدّد مسار {(enabled ? "الوصل" : "الفصل")} — "
                    + "أضفه من شاشة القوالب أو اكتب الحالة ضمن إعدادات الكتابة");

            GuardPath(path, t, enabled ? "مسار الوصل" : "مسار الفصل");
            GuardPath(tpl.LoginPath, t, "مسار الدخول");
            GuardPath(tpl.ReadPath, t, "مسار القراءة");

            using var session = new RadioHttpSession(t, _timeout);
            await LoginAsync(session, t, tpl, ct);
            await SendAsync(session, t, ct, HttpMethod.Post, path, null);

            return await ReadCoreAsync(session, t, tpl, ct);
        }

        // ==== internals ====

        private static RadioCommandTemplate Require(RadioTarget t)
            => t.Template ?? throw new Exception($"{t.Label}: لا قالب محدداً لهذا الجهاز — "
                + "اختر قالباً من بطاقة الجهاز (كامبيوم/تاكارديا/صيني تُكلَّم بقوالب)");

        private static void GuardPath(string path, RadioTarget t, string what)
        {
            var why = RejectedPath(path);
            if (why != null) throw new Exception($"{t.Label}: {what} — {why}");
        }

        /// <summary>
        /// لماذا يُرفض هذا المسار، أو null إن كان مقبولاً. معلنةٌ لأن شاشة القالب يجب
        /// أن تخبر وقت الكتابة لا وقت التنفيذ: مسارٌ فيه «reboot» يُرفض أثناء التحرير.
        /// </summary>
        public static string RejectedPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;

            var hit = DeniedTokens.FirstOrDefault(d => path.IndexOf(d, StringComparison.OrdinalIgnoreCase) >= 0);
            if (hit != null)
                return $"المسار «{path}» مرفوض — فيه «{hit}». القالب يُعدّل الراديو ولا يعيد تشغيل الجهاز ولا يمسح إعداداته";

            if (!path.StartsWith("/") || path.Contains("://") || path.Contains(".."))
                return $"المسار «{path}» غير صالح — مسارٌ داخل الجهاز فقط، يبدأ بـ /";

            return null;
        }

        private static Dictionary<string, string> Map(RadioCommandTemplate tpl)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(tpl.FieldMap)) return map;

            try
            {
                using var doc = JsonDocument.Parse(tpl.FieldMap);
                foreach (var p in doc.RootElement.EnumerateObject())
                    map[p.Name] = p.Value.GetString();
            }
            catch (JsonException)
            {
                throw new Exception("خريطة الحقول في القالب ليست JSON صحيحاً — مثال: "
                    + "{\"frequency\":\"wlan.0.frequency\",\"power\":\"radio.txPower\"}");
            }

            return map;
        }

        /// <summary>المسارُ المُعرَّف في القالب أولاً، ثم الأسماء الشائعة.</summary>
        private static JsonElement? Get(JsonElement root, Dictionary<string, string> map, params string[] fallbackNames)
        {
            foreach (var name in fallbackNames)
                if (map.TryGetValue(name, out var path) && !string.IsNullOrWhiteSpace(path))
                {
                    var hit = Follow(root, path);
                    if (hit != null) return hit;
                }

            return RadioJson.Find(root, fallbackNames);
        }

        /// <summary>«wlan.0.frequency» أو «result.radio.channel»</summary>
        private static JsonElement? Follow(JsonElement root, string dotted)
        {
            var el = root;
            foreach (var part in (dotted ?? "").Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                var key = part;
                int index = -1;
                var bracket = key.IndexOf('[');
                if (bracket >= 0)
                {
                    var close = key.IndexOf(']', bracket);
                    int.TryParse(key.Substring(bracket + 1, Math.Max(0, close - bracket - 1)), out index);
                    key = key.Substring(0, bracket);
                }

                if (key.Length > 0)
                {
                    if (el.ValueKind != JsonValueKind.Object) return null;
                    var found = false;
                    foreach (var p in el.EnumerateObject())
                    {
                        if (!string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase)) continue;
                        el = p.Value;
                        found = true;
                        break;
                    }
                    if (!found) return null;
                }

                if (index >= 0)
                {
                    if (el.ValueKind != JsonValueKind.Array || index >= el.GetArrayLength()) return null;
                    el = el[index];
                }
            }

            return el.ValueKind == JsonValueKind.Null ? null : el;
        }

        private static bool? NullIfDisabled(JsonElement root, Dictionary<string, string> map)
        {
            var disabled = RadioJson.Flag(Get(root, map, "disabled"));
            return disabled == null ? null : !disabled.Value;
        }

        private static async Task LoginAsync(RadioHttpSession session, RadioTarget t,
            RadioCommandTemplate tpl, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(tpl.LoginPath)) return;

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["user"] = string.IsNullOrWhiteSpace(t.Username) ? "admin" : t.Username.Trim(),
                ["username"] = string.IsNullOrWhiteSpace(t.Username) ? "admin" : t.Username.Trim(),
                ["pass"] = t.Password ?? "",
                ["password"] = t.Password ?? ""
            };

            var body = Fill(tpl.LoginBody ?? "", values, json: LooksJson(tpl.LoginBody));
            await SendAsync(session, t, ct, HttpMethod.Post, tpl.LoginPath, string.IsNullOrEmpty(body) ? null : body);
        }

        private static async Task<string> SendAsync(RadioHttpSession session, RadioTarget t, CancellationToken ct,
            HttpMethod verb, string path, string body)
        {
            using var req = new HttpRequestMessage(verb, t.BaseUrl + path);
            if (body != null)
                req.Content = new StringContent(body, Encoding.UTF8,
                    LooksJson(body) ? "application/json" : "application/x-www-form-urlencoded");

            try
            {
                using var res = await session.Http.SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);

                if (res.IsSuccessStatusCode) return text;
                if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    throw RadioFail.Auth(t);
                if (res.StatusCode == HttpStatusCode.NotFound)
                    throw new Exception($"{t.Label}: لا شيء على {path} — راجع مسار القالب");
                if ((int)res.StatusCode is >= 300 and < 400)
                {
                    // التحويلُ بعد كتابةٍ نجاح، والتحويلُ إلى صفحة الدخول جلسةٌ ميتة.
                    // لا سبيل للتمييز بلا جولةٍ إضافية، فيُقرأ الموقعُ فإن دلّ على
                    // الدخول فُضح، وإلا تُرك الردّ فارغاً يحكم عليه القارئ.
                    var to = res.Headers.Location?.ToString() ?? "";
                    if (to.Contains("login", StringComparison.OrdinalIgnoreCase))
                        throw RadioFail.Auth(t);
                    return "";
                }
                throw new Exception($"{t.Label}: ردّ {(int)res.StatusCode} على {path} — {FirstLine(text, 140)}");
            }
            catch (OperationCanceledException) { throw RadioFail.Timeout(t); }
            catch (HttpRequestException ex) { throw RadioFail.Unreachable(t, ex.Message); }
        }

        /// <summary>القيمُ جاهزة للحقن؛ كلٌّ تُقوّس على قدر البدن.</summary>
        private static Dictionary<string, string> Values(RadioTarget t, RadioCommandTemplate tpl, RadioSettings d)
        {
            var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["radio"] = (t.RadioName ?? "0").Trim(),
                ["enabled"] = d.RadioEnabled == null ? "" : (d.RadioEnabled == true ? "true" : "false"),
                ["enabled1"] = d.RadioEnabled == null ? "" : (d.RadioEnabled == true ? "1" : "0"),
                ["frequency"] = d.FrequencyMHz?.ToString(CultureInfo.InvariantCulture) ?? "",
                ["width"] = d.ChannelWidthMHz?.ToString(CultureInfo.InvariantCulture) ?? "",
                ["power"] = d.TxPowerDbm?.ToString(CultureInfo.InvariantCulture) ?? "",
                ["ssid"] = d.Ssid ?? "",
                ["mode"] = d.Mode ?? "",
                ["polarity"] = d.Polarity ?? "",
                ["guard"] = d.GuardInterval ?? ""
            };
            return v;
        }

        private static bool LooksJson(string body)
            => !string.IsNullOrWhiteSpace(body) && (body.TrimStart().StartsWith("{") || body.TrimStart().StartsWith("["));

        /// <summary>
        /// استبدالُ ${name}: داخل JSON تُكتب القيمةٌ عدداً إن كانت عدداً و نصّاً
        /// مقوّساً إن كانت نصّاً، وداخل النموذج تُرمَّز للقناة. لا دمجَ نيء: حقلٌ
        /// واحدٌ فيه «",» يجب ألا يغيّر شكل الطلب كله.
        ///
        /// والقالبُ الذي كتبَ فيه المشغّل «"${pass}"» بعلاماتِه لا يُضَعَّف: القوسان
        /// موجودان أصلاً فتُكتب القيمةُ نصّاً مُهرَّباً بينهما، لا قوساً فوق قوسٍ يفسد
        /// الطلب كله.
        /// </summary>
        private static string Fill(string template, Dictionary<string, string> values, bool json)
        {
            if (string.IsNullOrEmpty(template)) return template;

            var sb = new StringBuilder();
            var i = 0;
            while (i < template.Length)
            {
                var start = template.IndexOf("${", i, StringComparison.Ordinal);
                if (start < 0)
                {
                    sb.Append(template, i, template.Length - i);
                    break;
                }

                sb.Append(template, i, start - i);
                var end = template.IndexOf('}', start + 2);
                if (end < 0)
                {
                    sb.Append(template, start, template.Length - start);
                    break;
                }

                var key = template.Substring(start + 2, end - start - 2).Trim();
                var value = values.TryGetValue(key, out var found) ? found : "";

                if (json && InsideQuotes(sb, template, end))
                {
                    sb.Length -= 1;                                  // قوسُ القالب، لا قوسٌ زائد
                    sb.Append(string.IsNullOrEmpty(value) ? "null" : JsonSerializer.Serialize(value));
                    i = end + 2;                                     // تجاوزُ القوس المُغلق
                }
                else
                {
                    sb.Append(json ? QuoteJson(value) : WebUtility.UrlEncode(value));
                    i = end + 1;
                }
            }

            return sb.ToString();
        }

        /// <summary>هل يقع البدلُ بين قوسين؟ القوسُ المسبوق بعددٍ فردٍ من \ ليس قوساً.</summary>
        private static bool InsideQuotes(StringBuilder sb, string template, int end)
        {
            if (sb.Length == 0 || sb[sb.Length - 1] != '"') return false;
            if (end + 1 >= template.Length || template[end + 1] != '"') return false;

            var backslashes = 0;
            for (var k = sb.Length - 2; k >= 0 && sb[k] == '\\'; k--) backslashes++;
            return backslashes % 2 == 0;
        }

        /// <summary>عددٌ بلا علامات، نصٌّ بعلاماتٍ آمنة، فارغٌ null حتى لا يكتب الجهاز «».</summary>
        private static string QuoteJson(string value)
        {
            if (string.IsNullOrEmpty(value)) return "null";
            if (bool.TryParse(value, out var b)) return b ? "true" : "false";
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
                && !value.Any(c => char.IsLetter(c)))
                return num.ToString(CultureInfo.InvariantCulture);
            return JsonSerializer.Serialize(value);
        }

        private static string FirstLine(string text, int max)
        {
            var t = (text ?? "").Trim();
            var cut = t.Split('\n').FirstOrDefault() ?? "";
            return cut.Length > max ? cut.Substring(0, max) : cut;
        }
    }
}
