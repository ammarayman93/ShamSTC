#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ISPSystem.Services
{
    /// <summary>
    /// مرسلات ومستقبلات MikroTik اللاسلكية عبر API الراوتر (8728، أو 8729 مع TLS).
    ///
    /// لماذا API لا winbox-over-http؟ لأن الـ API هو الواجهة الوحيدة في RouterOS
    /// التي لا تتغيّر بين إصدارٍ وإصدار، وهو الذي يردّ !trap حين يرفض الأمر — فنعرف
    /// أن البرج لم يقبل التردد بدل أن نظنّ أننا كتبناه. القراءةُ تحدد الكتابة: لا
    /// يُرسل المفتاح الذي لا يعترف به الجهاز (channel في v7، frequency في v6)،
    /// وهذا هو الفرق بين مشغّلٍ يعمل على أبراجٍ مختلطة ومشغّلٍ يعمل على برجٍ واحد.
    /// </summary>
    public sealed class RadioRouterOsDriver : IRadioDriver
    {
        private readonly TimeSpan _timeout;

        public RadioRouterOsDriver(TimeSpan timeout)
        {
            _timeout = timeout;
        }

        public string Name => "MikroTik (RouterOS API)";

        public bool Handles(string vendor) =>
            string.Equals((vendor ?? "").Trim(), "MikroTik", StringComparison.OrdinalIgnoreCase);

        // ==== القراءة ====

        public async Task<RadioSettings> ReadAsync(RadioTarget target, CancellationToken ct)
        {
            var (client, stream, version, resource) = await OpenAsync(target, ct);
            using (client)
            using (stream)
            {
                var rows = DataRows(await CallAsync(stream, target, ct,
                    "/interface/wireless/print", "=.proplist=.id,name,radio-name,disabled,mac-address," +
                    "band,channel,frequency,channel-frequency,channel-width,tx-power,ssid,mode,polarity," +
                    "antenna-tx,guard-interval,interface,running,rx-byte,tx-byte,noise-floor"));

                var row = PickRadio(rows, target.RadioName);
                if (row == null)
                    throw new Exception($"{target.Label}: لا واجهة لاسلكية في الجهاز — "
                        + "أدخل اسم الراديو صحيحاً (wlan1 مثلاً) أو تحقّق أن الرقاقة مدعومة في RouterOS");

                var s = ParseInterface(row, version);
                FromResource(s, resource);

                // registration-table: ما يراه المرسلُ على الهواء الآن. الرفضُ هنا لا
                // يُبطل القراءة — قدرةٌ وسرعةٌ تُقرأ من الواجهة وحدها.
                try
                {
                    var regName = RouterOsWire.Value(row, "name", "radio-name", ".id");
                    var reg = DataRows(await CallAsync(stream, target, ct,
                        "/interface/wireless/registration-table/print",
                        "=.proplist=interface-name,signal-strength,noise-floor,signal-to-noise,tx-rate,rx-rate"));

                    var peers = reg.Where(r =>
                        string.IsNullOrWhiteSpace(regName)
                        || string.Equals(RouterOsWire.Value(r, "interface-name", "interface", "master-interface"),
                            regName, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (!peers.Any()) peers = reg;

                    s.ConnectedClients = peers.Count;
                    if (peers.Any())
                    {
                        var sig = peers.Select(r => ParseSignal(RouterOsWire.Value(r, "signal-strength", "signal"))).Where(v => v != null).ToList();
                        if (sig.Any()) s.SignalDbm = Math.Round(sig.Average(v => v.Value), 1);
                        s.TxRateMbps = ParseRate(RouterOsWire.Value(peers[0], "tx-rate", "current-tx-rate"));
                        s.RxRateMbps = ParseRate(RouterOsWire.Value(peers[0], "rx-rate", "current-rx-rate"));

                        // الضجيجُ أرضيةُ البرج لا أرضيةُ كل محطة: أدنىُ ما تُبلِغُ به
                        // المحطاتُ هو ما تراه الرقاقةُ فعلاً، والأعلى كان سيُجمّل الوصلة.
                        var noise = peers.Select(r => RadioMetrics.Dbm(RouterOsWire.Value(r, "noise-floor")))
                            .Where(v => v != null).ToList();
                        if (noise.Any()) s.NoiseDbm = Math.Round(noise.Min(v => v.Value), 1);

                        var snr = peers.Select(r => RadioMetrics.Dbm(RouterOsWire.Value(r, "signal-to-noise")))
                            .Where(v => v != null).ToList();
                        if (snr.Any()) s.SnrDb = Math.Round(snr.Average(v => v.Value), 1);
                        else s.DeriveSnr();
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is OperationCanceledException || ex is SocketException)
                {
                    throw;
                }
                catch
                {
                    // صلاحية قراءة جدول الاشتراكات وحدها قد تكون مرفوضة
                }

                return s;
            }
        }

        // ==== الكتابة ====

        public async Task<RadioSettings> ApplyAsync(RadioTarget target, RadioSettings desired, CancellationToken ct)
        {
            var (client, stream, version, resource) = await OpenAsync(target, ct);
            using (client)
            using (stream)
            {
                var rows = DataRows(await CallAsync(stream, target, ct, "/interface/wireless/print"));
                var row = PickRadio(rows, target.RadioName)
                    ?? throw new Exception($"{target.Label}: الواجهة اللاسلكية غير موجودة في الجهاز");

                var id = RouterOsWire.Value(row, ".id");
                var words = BuildSetWords(row, desired, version);
                if (words.Count == 1)
                    throw new Exception($"{target.Label}: لا شيء يُكتب — كل الحقول مطابقةٌ لما على الهواء");

                await CallAsync(stream, target, ct, words.ToArray());

                // قراءةٌ ثانية: الراوتر يقبل الأمر ثم يتركه إن كانت القناة خارج
                // ما تسمح به الرقاقة، والفرقُ بينهما هو الفرق بين وصلةٍ حيّةٍ وصورةٍ جميلة.
                var after = ParseInterface(
                    DataRows(await CallAsync(stream, target, ct, "/interface/wireless/print"))
                        .FirstOrDefault(r => RouterOsWire.Value(r, ".id") == id) ?? row, version);
                FromResource(after, resource);

                var stuck = new List<string>();
                if (desired.FrequencyMHz != null && after.FrequencyMHz != desired.FrequencyMHz) stuck.Add("التردد");
                if (desired.ChannelWidthMHz != null && after.ChannelWidthMHz != desired.ChannelWidthMHz) stuck.Add("العرض");
                if (desired.TxPowerDbm != null && after.TxPowerDbm != desired.TxPowerDbm) stuck.Add("القدرة");
                if (desired.Ssid != null && !string.Equals(after.Ssid, desired.Ssid, StringComparison.Ordinal)) stuck.Add("الاسم SSID");
                if (desired.RadioEnabled != null && after.RadioEnabled != desired.RadioEnabled) stuck.Add("الحالة");

                if (stuck.Any())
                    throw new Exception($"{target.Label}: قَبِل الجهازُ الأمر لكنه لم يَطبَّق: {string.Join("، ", stuck)}. "
                        + "غالباً القناة خارج ما تسمح به الرقاقة أو الطول الموجي محجوز — "
                        + "جرّب «إعادة تفعيل الراديو» ثم أعد القراءة");

                return after;
            }
        }

        public async Task<RadioSettings> SetRadioEnabledAsync(RadioTarget target, bool enabled, CancellationToken ct)
        {
            var (client, stream, version, resource) = await OpenAsync(target, ct);
            using (client)
            using (stream)
            {
                var rows = DataRows(await CallAsync(stream, target, ct, "/interface/wireless/print"));
                var row = PickRadio(rows, target.RadioName)
                    ?? throw new Exception($"{target.Label}: الواجهة اللاسلكية غير موجودة في الجهاز");
                var id = RouterOsWire.Value(row, ".id");

                await CallAsync(stream, target, ct,
                    $"/interface/wireless/{(enabled ? "enable" : "disable")}", $"=.id={id}");

                var after = ParseInterface(
                    DataRows(await CallAsync(stream, target, ct, "/interface/wireless/print"))
                        .FirstOrDefault(r => RouterOsWire.Value(r, ".id") == id) ?? row, version);
                FromResource(after, resource);
                return after;
            }
        }

        // ==== internals ====

        /// <summary>
        /// كلمة set واحدةٌ لكل حقلٍ يطلبه المشغّل، وبأسماء المفاتيح التي يعترف بها
        /// هذا الجهاز نفسه: v7 دمج التردد والعرض في channel، وv6 يفصلهما — والكتابة
        /// بأسماء الإصدار الخطأ تعني !trap لا تحذيراً.
        /// </summary>
        private static List<string> BuildSetWords(Dictionary<string, string> row, RadioSettings d, string version)
        {
            var words = new List<string> { "/interface/wireless/set", $"=.id={RouterOsWire.Value(row, ".id")}" };
            var has = new HashSet<string>(row.Keys, StringComparer.OrdinalIgnoreCase);
            var isV7 = (version ?? "").TrimStart().StartsWith("7", StringComparison.Ordinal);

            if (d.FrequencyMHz != null || d.ChannelWidthMHz != null)
            {
                var freq = d.FrequencyMHz ?? ParseFreq(RouterOsWire.Value(row, "channel-frequency", "frequency"))
                                    ?? FreqFromChannel(RouterOsWire.Value(row, "channel"));
                var width = d.ChannelWidthMHz ?? WidthFromChannel(RouterOsWire.Value(row, "channel-width", "channel"));

                if (freq != null && width != null)
                    words.Add($"=channel={freq}/{width}MHz");
                else if (freq != null && (isV7 || has.Contains("channel")))
                    words.Add($"=channel={freq}");
                else
                {
                    if (d.FrequencyMHz != null) words.Add($"=frequency={d.FrequencyMHz}");
                    if (d.ChannelWidthMHz != null) words.Add($"=channel-width={d.ChannelWidthMHz}MHz");
                }
            }

            if (d.TxPowerDbm != null) words.Add($"=tx-power={d.TxPowerDbm.Value.ToString(CultureInfo.InvariantCulture)}");
            if (!string.IsNullOrWhiteSpace(d.Ssid)) words.Add($"=ssid={d.Ssid.Trim()}");
            if (d.RadioEnabled != null) words.Add($"=disabled={(d.RadioEnabled == true ? "no" : "yes")}");
            if (!string.IsNullOrWhiteSpace(d.GuardInterval)) words.Add($"=guard-interval={d.GuardInterval.Trim()}");
            if (!string.IsNullOrWhiteSpace(d.Mode)) words.Add($"=mode={RouterModeFrom(d.Mode, RouterOsWire.Value(row, "mode"))}");
            if (!string.IsNullOrWhiteSpace(d.Polarity) && has.Contains("polarity"))
                words.Add($"=polarity={d.Polarity.Trim()}");

            return words;
        }

        /// <summary>v6 وv7 يعرفان ap-bridge/station-bridge؛ لا نختلق اسماً لم يردّه الجهاز.</summary>
        private static string RouterModeFrom(string desired, string current)
        {
            var c = (current ?? "").ToLowerInvariant();
            var suffix = c.Contains("bridge") ? "-bridge" : c.Contains("wds") ? "-wds" : "-bridge";
            return desired.Trim().ToLowerInvariant() switch
            {
                "ap" => c.StartsWith("ap") ? current : "ap" + suffix,
                "station" => c.StartsWith("station") ? current : "station" + suffix,
                "bridge" => "bridge",
                "ptp" => "ptp-ptp",
                _ => desired.Trim()
            };
        }

        private static RadioSettings ParseInterface(Dictionary<string, string> row, string version)
        {
            var s = new RadioSettings();
            var disabled = RouterOsWire.Value(row, "disabled");
            if (disabled != null)
                s.RadioEnabled = !(disabled.Equals("true", StringComparison.OrdinalIgnoreCase)
                                   || disabled.Equals("yes", StringComparison.OrdinalIgnoreCase));

            s.FrequencyMHz = ParseFreq(RouterOsWire.Value(row, "channel-frequency", "frequency"))
                             ?? FreqFromChannel(RouterOsWire.Value(row, "channel"));
            s.ChannelWidthMHz = WidthFromChannel(RouterOsWire.Value(row, "channel-width"))
                                ?? WidthFromChannel(RouterOsWire.Value(row, "channel"));
            if (int.TryParse(RouterOsWire.Value(row, "tx-power")?.TrimEnd('d', 'B', 'm'),
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out var p))
                s.TxPowerDbm = p;

            s.Ssid = RouterOsWire.Value(row, "ssid");
            s.MacAddress = RouterOsWire.Value(row, "mac-address");
            s.Mode = NormalizeMode(RouterOsWire.Value(row, "mode"));
            s.Polarity = RouterOsWire.Value(row, "polarity", "antenna-tx");
            s.GuardInterval = RouterOsWire.Value(row, "guard-interval");

            if (row.TryGetValue("band", out var band) && !string.IsNullOrWhiteSpace(band)) s.Extra["band"] = band;
            if (!string.IsNullOrWhiteSpace(version)) s.Extra["routeros"] = version;
            if (row.TryGetValue("running", out var run)) s.Extra["running"] = run;

            // عدّادا الواجهة تراكميّانِ منذ الإقلاع: الفرقُ بين قراءتين هو الحجمُ لا هذه القيمة
            s.TrafficInBytes = RadioMetrics.Bytes(RouterOsWire.Value(row, "rx-byte"));
            s.TrafficOutBytes = RadioMetrics.Bytes(RouterOsWire.Value(row, "tx-byte"));
            if (s.NoiseDbm == null) s.NoiseDbm = RadioMetrics.Dbm(RouterOsWire.Value(row, "noise-floor"));
            s.DeriveSnr();
            return s;
        }

        /// <summary>
        /// قياساتُ الصندوق من /system/resource: نسخةُ النظام هي ما تراقبه شاشةُ الأسطول،
        /// والمهلةُ والذاكرةُ هما ما يفرّقان علبةً مثقلةً عن علبةٍ ميتة. داخليٌّ لأنَّ العلبةَ
        /// على الهواءِ لا تُسألُ في الاختبار، ومقصودُ هذا المحوّلِ أن يُختبَرَ لا أن يُخمَّن.
        /// </summary>
        internal static void FromResource(RadioSettings s, Dictionary<string, string> resource)
        {
            if (resource == null || resource.Count == 0) return;

            var version = RouterOsWire.Value(resource, "version");
            if (!string.IsNullOrWhiteSpace(version)) s.Firmware = version.Trim();

            // اللوحةُ مجلوبةٌ في نفسِ الرحلةِ منذ كان «RB5009UPr+S5UH» جوابَ العلبةِ عن
            // موديلِها: تُترَكُ يدوياً حين سَكَتَت، ولا تُختَرَعُ اسماً تجارياً من رقمِ اللوحة.
            var board = RouterOsWire.Value(resource, "board-name");
            if (!string.IsNullOrWhiteSpace(board)) s.Model = board.Trim();

            s.UptimeSeconds = RadioMetrics.UptimeSeconds(RouterOsWire.Value(resource, "uptime"));
            s.CpuLoadPercent = RadioMetrics.Percent(RouterOsWire.Value(resource, "cpu-load"));

            var free = RadioMetrics.Bytes(RouterOsWire.Value(resource, "free-memory"));
            var total = RadioMetrics.Bytes(RouterOsWire.Value(resource, "total-memory"));
            if (free != null && total != null && total > 0 && free <= total)
                s.MemoryUsedPercent = Math.Round((total.Value - free.Value) * 100.0 / total.Value, 2);
        }

        private static string NormalizeMode(string raw)
        {
            var m = (raw ?? "").ToLowerInvariant();
            if (m.Length == 0) return null;
            if (m.Contains("station") || m == "wds-slave") return "Station";
            if (m.StartsWith("ap")) return "AP";
            if (m.StartsWith("ptp") || m.Contains("ptp")) return "PtP";
            if (m.StartsWith("bridge")) return "Bridge";
            return raw;
        }

        private static int? ParseFreq(string v)
        {
            var digits = new string((v ?? "").Where(char.IsDigit).ToArray());
            return digits.Length >= 3 && int.TryParse(digits, out var f) ? f : null;
        }

        /// <summary>«5500/40MHz-ce» → 5500</summary>
        private static int? FreqFromChannel(string channel)
            => ParseFreq((channel ?? "").Split('/')[0]);

        /// <summary>«20/40MHz-ce» أو «5500/40MHz» → 40</summary>
        private static int? WidthFromChannel(string channel)
        {
            var parts = (channel ?? "").Split('/');
            if (parts.Length < 2) return null;
            var digits = new string(parts[1].Where(char.IsDigit).ToArray());
            return int.TryParse(digits, out var w) ? w : null;
        }

        private static double? ParseSignal(string v)
        {
            var t = (v ?? "").Trim();
            if (t.Length == 0) return null;
            t = t.Split('@')[0].Replace("dBm", "").Trim();

            // بعض الإصدارات تُظهر مدىً («-62--58») أو بادئةً («ctsf:-60»): الرقمُ الأول
            // هو ما يقرؤه الجهازُ الآن، وما عداه حشوٌ في العرض.
            var m = System.Text.RegularExpressions.Regex.Match(t, @"[+-]?\d+(\.\d+)?");
            return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                ? d : null;
        }

        private static double? ParseRate(string v)
        {
            var t = (v ?? "").Trim().ToLowerInvariant();
            if (t.Length == 0) return null;
            if (t.EndsWith("mbit/s") || t.EndsWith("mbps")) t = t.Substring(0, t.Length - (t.EndsWith("mbps") ? 4 : 7));
            else if (t.EndsWith("kbit/s")) t = t.Substring(0, t.Length - 7);
            else t = new string(t.Where(c => char.IsDigit(c) || c == '.').ToArray());
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var r)) return null;
            return (v ?? "").Trim().EndsWith("kbit/s") ? Math.Round(r / 1000, 2) : r;
        }

        /// <summary>اسمُ الراديو قد يكون wlan1 أو radio-name أو .id — يوافق أيّها كتبَه المشغّل.</summary>
        private static Dictionary<string, string> PickRadio(List<Dictionary<string, string>> rows, string radioName)
        {
            if (rows == null || rows.Count == 0) return null;
            var want = (radioName ?? "").Trim();
            if (want.Length == 0) return rows.FirstOrDefault();

            return rows.FirstOrDefault(r => string.Equals(RouterOsWire.Value(r, "name"), want, StringComparison.OrdinalIgnoreCase))
                   ?? rows.FirstOrDefault(r => string.Equals(RouterOsWire.Value(r, "radio-name"), want, StringComparison.OrdinalIgnoreCase))
                   ?? rows.FirstOrDefault(r => string.Equals(RouterOsWire.Value(r, ".id"), want, StringComparison.OrdinalIgnoreCase))
                   ?? rows.FirstOrDefault(r => (RouterOsWire.Value(r, "name") ?? "").StartsWith(want, StringComparison.OrdinalIgnoreCase));
        }

        private static List<Dictionary<string, string>> DataRows(List<List<string>> reply)
            => RouterOsWire.DataRows(reply);

        private async Task<(TcpClient, Stream, string, Dictionary<string, string>)> OpenAsync(RadioTarget target, CancellationToken ct)
        {
            var client = new TcpClient { ReceiveTimeout = (int)_timeout.TotalMilliseconds, SendTimeout = (int)_timeout.TotalMilliseconds };
            Stream stream = null;
            try
            {
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connect.CancelAfter(_timeout);
                await client.ConnectAsync(target.Host, target.Port, connect.Token);

                if (target.UseTls)
                {
                    var ssl = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
                    await ssl.AuthenticateAsClientAsync(target.Host);
                    stream = ssl;
                }
                else
                {
                    stream = client.GetStream();
                }

                await RouterOsWire.LoginAsync(stream,
                    string.IsNullOrWhiteSpace(target.Username) ? "admin" : target.Username.Trim(),
                    target.Password ?? "", target.Label, ct);

                // رحلةٌ واحدةٌ تُرجع الإصدارَ وقياساتِ الجهاز معاً: المهلةُ والذاكرةُ
                // تُقرأ من المورد نفسه، فلو تُركت لرحلةٍ ثانية لدفعت كلُ جولةٍ ثمنها.
                Dictionary<string, string> resource = null;
                try
                {
                    resource = DataRows(await CallAsync(stream, target, ct,
                        "/system/resource/print", "=.proplist=version,board-name,uptime,cpu-load,free-memory,total-memory"))
                        .FirstOrDefault();
                }
                catch { /* ما يُقرأ للزينة لا يُبطل القراءة */ }

                return (client, stream, RouterOsWire.Value(resource, "version"), resource);
            }
            catch (OperationCanceledException)
            {
                stream?.Dispose(); client.Dispose();
                throw RadioFail.Timeout(target);
            }
            catch (SocketException)
            {
                stream?.Dispose(); client.Dispose();
                // لا رقمَ منفذٍ هنا: «t.Label» يذكر المنفذ الذي جُرِّب فعلاً،
                // و«8728» الثابتة كانت تكذب على كل بطاقةٍ بمنفذٍ آخر.
                throw RadioFail.Unreachable(target, "لا استجابة على منفذ الـ API — فعّل api من IP Service وتحقق من المنفذ");
            }
            catch
            {
                stream?.Dispose(); client.Dispose();
                throw;
            }
        }

        private async Task<List<List<string>>> CallAsync(Stream stream, RadioTarget target, CancellationToken ct, params string[] words)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_timeout);

            await RouterOsWire.WriteSentenceAsync(stream, words, timeout.Token);
            var reply = await RouterOsWire.ReadResponseAsync(stream, timeout.Token);

            if (reply.Any(s => s.FirstOrDefault() is "!trap" or "!fatal"))
                throw new Exception($"{target.Label}: رفض الراوتر الأمر — {RouterOsWire.TrapMessage(reply)}");

            return reply;
        }
    }
}
