#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Models;

namespace ISPSystem.Services
{
    /// <summary>
    /// كل ما يحتاجه مشغّلٌ ليلمس علبة راديو واحدة. البنيةُ تُبنى لحظة الطلب من
    /// بطاقة RadioDevice ولا تُخزَّن: كلمة المرور تُفكّ في الذاكرة وتُعاد إليها،
    /// ولا تسلك طريقها إلى ردّ API أو إلى سجلّ التدقيق.
    /// </summary>
    public sealed class RadioTarget
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string Host { get; set; }
        public int Port { get; set; } = 443;
        public bool UseTls { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }

        /// <summary>اسم الراديو داخل الجهاز: wlan1 / radio0 / 0 — فارغٌ = الراديو الوحيد أو الأول.</summary>
        public string RadioName { get; set; }

        public string Model { get; set; }
        public string Role { get; set; }

        /// <summary>للماركات بلا مشغّل مكتوب: القالب الذي يُكلَّم به الجهاز.</summary>
        public RadioCommandTemplate Template { get; set; }

        /// <summary>لا سرّ هنا: الاسم والعنوان فقط — تظهر في الرسائل والسجل.</summary>
        public string Label => string.IsNullOrWhiteSpace(Name)
            ? $"{Host}:{Port}"
            : $"{Name} ({Host}:{Port})";

        public string BaseUrl => $"{(UseTls ? "https" : "http")}://{Host}:{Port}";
    }

    /// <summary>
    /// إعدادات راديو مبسّطة إلى لغةٍ واحدة. الحقلُ فارغٌ = الجهازُ لم يُجب عنه،
    /// لا «لا شيء» — والفرقُ هو ما يجعل المعاينة صادقةً بدل أن تكتب أصفاراً على الهواء.
    /// </summary>
    public sealed class RadioSettings
    {
        public bool? RadioEnabled { get; set; }
        public int? FrequencyMHz { get; set; }
        public int? ChannelWidthMHz { get; set; }
        public int? TxPowerDbm { get; set; }
        public string Ssid { get; set; }
        public string Mode { get; set; }
        public string Polarity { get; set; }
        public string GuardInterval { get; set; }

        // قراءةٌ فقط — لا تُكتب أبداً، توجد لتمييز جيل البروتوكول
        public string Firmware { get; set; }
        public string Model { get; set; }
        public string MacAddress { get; set; }
        public string SerialNumber { get; set; }

        public double? SignalDbm { get; set; }
        public double? TxRateMbps { get; set; }
        public double? RxRateMbps { get; set; }
        public int? ConnectedClients { get; set; }

        // ==== قياساتٌ تُقرأ ولا تُكتب: وقودُ حلقة المراقبة والتاريخ ====
        //
        // كلُّ حقلٍ هنا «فارغٌ = لم يُجاب عنه» لا «صفر»: علبةٌ لا تعرف الضجيجَ يجب
        // أن تترك العمودَ فارغاً في القاعدة، لا أن تملأه بصفرٍ يقرأه المشغّل «هواءٌ نظيف».
        // لهذا تُترَك القيمُ nullableً وتُنسَخ كما هي — والفارغُ يسقط من المتوسط لا فيه.

        /// <summary>أرضيةُ الضجيج بديسيبل — بلا هذه لا يُعرف هل السقوطُ في الهواء أم في الجهاز.</summary>
        public double? NoiseDbm { get; set; }

        /// <summary>نسبةُ الإشارة إلى الضجيج. إن لم يقدّمها الجهازُ حُسبت من الإشارة والضجيج.</summary>
        public double? SnrDb { get; set; }

        /// <summary>ثوانٍ منذ آخر إقلاع — منحنىً يهبط فجأةً هو إعادةُ تشغيلٍ لم يرها أحد.</summary>
        public long? UptimeSeconds { get; set; }

        public double? CpuLoadPercent { get; set; }

        /// <summary>نسبةُ المستخدَم من الذاكرة، لا المستخدَم منها وحدها: المقرّرُ يُقرأ نسبةً.</summary>
        public double? MemoryUsedPercent { get; set; }

        /// <summary>عدّادٌ تراكميٌّ منذ الإقلاع لا معدلٌ لحظي — الفرقُ هو ما يجعل الطرحَ حجماً.</summary>
        public long? TrafficInBytes { get; set; }

        public long? TrafficOutBytes { get; set; }

        /// <summary>حقلٌ جهازية خام (نطاق، نسخة برنامج…) — بلا أسرار إطلاقاً.</summary>
        public Dictionary<string, string> Extra { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public RadioSettings Clone() => new RadioSettings
        {
            RadioEnabled = RadioEnabled,
            FrequencyMHz = FrequencyMHz,
            ChannelWidthMHz = ChannelWidthMHz,
            TxPowerDbm = TxPowerDbm,
            Ssid = Ssid,
            Mode = Mode,
            Polarity = Polarity,
            GuardInterval = GuardInterval,
            Firmware = Firmware,
            Model = Model,
            MacAddress = MacAddress,
            SerialNumber = SerialNumber,
            SignalDbm = SignalDbm,
            TxRateMbps = TxRateMbps,
            RxRateMbps = RxRateMbps,
            ConnectedClients = ConnectedClients,
            NoiseDbm = NoiseDbm,
            SnrDb = SnrDb,
            UptimeSeconds = UptimeSeconds,
            CpuLoadPercent = CpuLoadPercent,
            MemoryUsedPercent = MemoryUsedPercent,
            TrafficInBytes = TrafficInBytes,
            TrafficOutBytes = TrafficOutBytes,
            Extra = new Dictionary<string, string>(Extra, StringComparer.OrdinalIgnoreCase)
        };

        /// <summary>
        /// إشارةٌ من الضجيج: حين يقدّم الجهازُ الاثنين ولا يقدّم النسبةَ تُحسب، وحين
        /// يقدّمها تُؤخذ منه — فهو المرجعُ في ما يعنيه رقمُه عند جيله.
        /// </summary>
        public void DeriveSnr()
        {
            if (SnrDb != null || SignalDbm == null || NoiseDbm == null) return;
            var d = SignalDbm.Value - NoiseDbm.Value;
            // سالبٌ أو صفراً يعني أن «الضجيج» المقرأ ليس أرضيةَ الضجيج بل شيءٌ آخر
            // (عتبةُ سكوتٍ مثلاً) — والأفضلُ فراغٌ صادقٌ من رقمٍ يُبنى عليه تنبيه.
            if (d <= 0 || d > 100) return;
            SnrDb = Math.Round(d, 1);
        }

        /// <summary>هل بقي في هذه النسخة حقلٌ يُكتب؟</summary>
        public bool HasWritable()
            => RadioEnabled != null || FrequencyMHz != null || ChannelWidthMHz != null
               || TxPowerDbm != null || !string.IsNullOrWhiteSpace(Ssid)
               || !string.IsNullOrWhiteSpace(Mode) || !string.IsNullOrWhiteSpace(Polarity)
               || !string.IsNullOrWhiteSpace(GuardInterval);
    }

    /// <summary>
    /// مشغّلُ ماركة. القراءةُ تُرجع صورةً ممّا على الهواء، والكتابةُ تُرجع الصورة
    /// بعد التنفيذ — لأن الشاشة يجب أن تُظهر ما يقوله الجهاز لا ما طلبه المشغّل.
    /// </summary>
    public interface IRadioDriver
    {
        /// <summary>MikroTik | Ubiquiti | Mimosa | Template — للعرض في تشخيص الشاشة.</summary>
        string Name { get; }

        bool Handles(string vendor);

        Task<RadioSettings> ReadAsync(RadioTarget target, CancellationToken ct);

        /// <summary>كتابة الحقول غير الفارغة فقط، ثم قراءةٌ تتحقق.</summary>
        Task<RadioSettings> ApplyAsync(RadioTarget target, RadioSettings desired, CancellationToken ct);

        /// <summary>وصل الراديو أو فصله — لا يلمس التردد والقدرة.</summary>
        Task<RadioSettings> SetRadioEnabledAsync(RadioTarget target, bool enabled, CancellationToken ct);
    }

    /// <summary>
    /// حارسُ العنوان: شاشةُ الراديو تفتح وصلةً بعنوانٍ يكتبه بشري، وهذا وحده يكفي
    /// ليجعلها باباً إلى أي شيءٍ آخر — إلى واجهة الاستضافة نفسها أو إلى بيانات
    /// السحابة التعريفية. تُرفض تلك العناوين، ولا يُستثنى منها إلا ما ضبطه
    /// المشغّل صراحةً للتجربة المحلية.
    /// </summary>
    public static class RadioAddressGuard
    {
        public static string Validate(string host, bool allowLoopback)
        {
            var h = (host ?? "").Trim().TrimEnd('/');
            if (h.Length == 0)
                return "لا عنوان للجهاز — اكتب IP الإدارة الخاص به";
            if (h.Contains("://") || h.Contains("/") || h.Contains("@") || h.Contains(" "))
                return "العنوان يجب أن يكون IP أو اسم مضيف وحده، بلا مسارٍ أو منفذ";
            if (h.Length > 63)
                return "العنوان طويل جدًا";

            if (IPAddress.TryParse(h, out var ip))
            {
                if (IPAddress.IsLoopback(ip))
                    return allowLoopback
                        ? null
                        : "عنوانٌ محلي (127.x) — الراديو لا يكون على السيرفر نفسه. للتجربة فعّل Radio:AllowLoopbackTargets";
                if (ip.Equals(IPAddress.Any))
                    return "عنوانٌ غير صالح (0.0.0.0)";
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
                    return "عنوان IPv6 محليٌّ في الرابط — ليست طريقة دخولٍ لعلبة راديو";
                var b = ip.GetAddressBytes();
                if (b.Length == 4 && b[0] == 169 && b[1] == 254)
                    return "عنوانٌ من نطاق 169.254 — هذا رابطٌ تعريفي للواجهة الافتراضية أو لسحابة الاستضافة، لا جهاز راديو";
                return null;
            }

            // اسم مضيف: يُقبل ما لم يكن واضح الفساد؛ الحلّ الحقيقي له DNS الشبكة
            if (!h.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '.'))
                return "اسم مضيف غير صالح";
            if (h.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || h.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
                return allowLoopback
                    ? null
                    : "localhost ليس جهاز راديو — للتجربة فعّل Radio:AllowLoopbackTargets";
            return null;
        }
    }

    /// <summary>
    /// جلسةٌ HTTP لجهازٍ واحد: كوبيزه خاصٌ بها، وشهادةٌ موقّعةٌ ذاتياً مقبولةٌ فيها،
    /// ومهلةٌ واحدة. تُنشأ لكل عمليةٍ وتُرمى بعدها — لأن مشاركة وعاء الكوبيز بين
    /// علبتين تعني أن جلسةَ برجٍ قد تُقدَّم لبرجٍ آخر، وأن ملف تعريفٍ واحدًا يكفي
    /// ليدخل جهازاً لا يعرفه.
    /// </summary>
    public sealed class RadioHttpSession : IDisposable
    {
        private readonly HttpClient _http;

        /// <summary>
        /// ترويسةُ airOS 8 التي تصدر مع الدخول ويلزم إرسالها في كل طلبٍ بعده.
        /// تُحفظ في الجلسة لا في البطاقة: مُهلةٌ مع الوصلة، ولا تُخزَّن ولا تُسجَّل.
        /// </summary>
        public string CsrfId { get; set; }

        public RadioHttpSession(RadioTarget target, TimeSpan timeout)
        {
            var handler = new SocketsHttpHandler
            {
                CookieContainer = new CookieContainer(),
                UseCookies = true,
                AllowAutoRedirect = false,
                ConnectTimeout = timeout,
                PooledConnectionLifetime = Timeout.InfiniteTimeSpan,
                SslOptions = new System.Net.Security.SslClientAuthenticationOptions
                {
                    // علب الراديو توقّع شهاداتها بنفسها منذ المصنع؛ التحقق منها يعني
                    // أن كل جهازٍ على البرج «غير موثوق». الشبكة هنا شبكة إدارة داخلية.
                    RemoteCertificateValidationCallback = (_, _, _, _) => true
                }
            };

            _http = new HttpClient(handler)
            {
                BaseAddress = new Uri(target.BaseUrl + "/"),
                Timeout = timeout
            };
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ShamSTC-radio/1.0");
        }

        public HttpClient Http => _http;

        public void Dispose() => _http.Dispose();
    }

    /// <summary>
    /// عطلُ وصولٍ لا عطلُ صلاحية: الجهاز لا يُجاب أو انتهت المهلة. يفرّقه الخدمةُ عن
    /// كلمة المرور الخاطئة لأن المستثنى مؤقتاً يجب أن يكون الميتُ لا المخطئُ في سرّه،
    /// وإلا صار كل حرفٍ مكتوبٍ خطأً في البطاقة سبباً لإقفال باب البرج دقيقةً كاملة.
    /// </summary>
    public sealed class RadioLinkException : Exception
    {
        public RadioLinkException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// البابُ مُغلقٌ والمفتاحُ خطأ: نوعٌ مستقلّ لأن القاطعَ لا يعمل له (الجهازُ حيّ)
    /// ولأن الوسمَ «Rejected» يقرأه المشغّل «صحّح البطاقة» لا «البرجُ ميت».
    /// </summary>
    public sealed class RadioAuthException : Exception
    {
        public RadioAuthException(string message) : base(message) { }
    }

    /// <summary>أخطاءُ المشغّلات عربيةٌ كلها: تصل إلى الشاشة كما هي وإلى LastError.</summary>
    public static class RadioFail
    {
        public static Exception Timeout(RadioTarget t, Exception inner = null)
            => new RadioLinkException($"انتهت مهلة الدخول إلى {t.Label} — لا ردَّ على {t.Host}:{t.Port}: تحقق من العنوان "
                + "والمنفذ وأن الجهاز يعمل، أو أنَّ الطريقَ إليه من السيرفرِ مسدودٌ (نفقٌ أو شبكةُ إدارةٍ لا منفذَ لها)", inner);

        public static Exception Unreachable(RadioTarget t, string why)
            => new RadioLinkException(Explain(t, why));

        /// <summary>
        /// «تعذّرَ الوصولُ» تسميةٌ واحدةٌ لعلّتَينِ مختلفتَينِ تمامَ الاختلافِ: لا طريقَ
        /// إلى العنوانِ إطلاقاً، والوصلُ قامَ لكنَّ المنفذَ لا يقدّمُ ما تطلبُهُ البطاقةُ.
        /// الثانيةُ عيبُ بطاقةٍ لا عطلُ برجٍ، فلتُقرأْ على الشاشةِ كذلكَ بدلَ أن تُرسلَ
        /// من يقرأُها إلى السطحِ وهوَ لا يحتاجُ سوى مفتاحٍ في النموذجِ.
        /// </summary>
        private static string Explain(RadioTarget t, string why)
        {
            var w = why ?? string.Empty;
            bool Has(params string[] ks) => ks.Any(k => w.Contains(k, StringComparison.OrdinalIgnoreCase));

            if (Has("ssl", "tls", "handshake", "unexpected message", "wrong version",
                    "authentication failed", "decryption failed", "bad record", "certificate"))
                return t.UseTls
                    ? $"{t.Label}: المنفذُ {t.Port} حيٌّ لكنَّ التشفيرَ لا يعملُ عليه — البطاقةُ تطلبُ httpsً والجهازُ "
                      + "يقدّم صفحةً عاديّةً. أطفئ TLS أو انقلِ البطاقةَ إلى المنفذِ 443."
                    : $"{t.Label}: المنفذُ {t.Port} يتكلّمُ TLS والبطاقةُ تطلبُ httpً — فعّل TLS.";

            if (Has("no route to host", "network is unreachable", "unreachable network"))
                return $"{t.Label}: لا طريقَ إلى {t.Host} من السيرفر — العنوانُ خلفَ نفقٍ أو شبكةٍ لا منفذَ لها هنا، "
                       + "لا أن الجهازَ ميتٌ. تحقّقْ من النفقِ ومن شبكةِ الإدارةِ.";

            if (Has("actively refused", "connection refused", "target machine"))
                return $"{t.Label}: لا أحدَ يسمعُ على المنفذِ {t.Port} — غيّرِ المنفذَ أو فعّلْ خدمةَ الويبِ في الجهازِ.";

            return $"تعذّر الوصول إلى {t.Label}: {(string.IsNullOrWhiteSpace(why) ? "بلا تفصيلٍ من الشبكةِ" : why)}";
        }

        public static Exception Auth(RadioTarget t)
            => new RadioAuthException($"رفض {t.Label} تسجيل الدخول — تحقق من اسم المستخدم وكلمة المرور وصلاحية الويب/API");

        public static Exception Protocol(RadioTarget t, string dialect)
            => new Exception($"{t.Label}: لم يُعثر على واجهة مفهومة ({dialect}) — جرّب مشغّل «قالب» وحدّد المسارات من القالب");
    }

    /// <summary>
    /// تفسيقُ الأرقام كما تكتبها علبُ الراديو لا كما يقرّظها JSON: «5w2d04:11:22» عند
    /// MikroTik، و«5 days, 4:11:22» عند airOS، و«1.2 GiB» عند ثالث.
    ///
    /// القاعدةُ التي تحكم هذا الملف كلّه: الشكلُ المجهولُ يُرجع فراغاً لا تخميناً.
    /// عدّادٌ يُقرأ بوحدةٍ خطأ يصنع منحًى يبدو صحيحاً ثم ينقلب حين يُبنى عليه تنبيه،
    /// والفراغُ على الشاشة أصدقُ من رقمٍ مُختلَق — ومشغّلُ القدرات يسجّله «لا يدعم».
    /// </summary>
    public static class RadioMetrics
    {
        private const long MaxReasonableSeconds = 4_000_000_000L;   // بعدَ قرنٍ ونصف: ليس ثوانٍ منذ الإقلاع

        /// <summary>
        /// ثوانٍ منذ الإقلاع. القبولُ على ثلاثِ صيغٍ فقط: عددٌ عارٍ (ثوانٍ عند أكثر
        /// الأنظمة)، وأحرفُ وحدات (أيامٌ وساعاتٌ ودقائق، وقد يليها وقتٌ بالنقطتين)، ووقتٌ
        /// بالنقطتين وحده. ما خرج عن هذا يُترك فارغاً.
        /// </summary>
        public static long? UptimeSeconds(string raw)
        {
            var t = (raw ?? "").Trim().ToLowerInvariant()
                .Replace(",", "").Replace("_", "").Replace(" ", "");
            if (t.Length == 0) return null;

            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var bare))
                return bare >= 0 && bare <= MaxReasonableSeconds ? (long)Math.Round(bare) : (long?)null;

            if (!t.Any(char.IsDigit)) return null;
            if (t.IndexOf(':') < 0 && !HasUnitLetters(t)) return null;

            var total = 0L;
            var colon = t.IndexOf(':');
            var head = colon < 0 ? t : t.Substring(0, colon);

            if (HasUnitLetters(head))
            {
                if (!TryUnits(head, out total, out var leftover)) return null;
                if (colon < 0) return Shrink(total);

                // آخرُ رقمٍ في الرأسِ بلا حرفِ وحدةٍ هو أوّلُ خاناتِ الوقت: «5w2d04:11:22»
                // ساعاتٌ لا فضلاتٌ، فإهمالُه يُنقص من العمر أربعَ ساعاتٍ كلَ قراءة.
                var clock = (leftover.Length > 0 ? leftover + ":" : "") + t.Substring(colon + 1);
                if (!TryColon(clock.Split(':'), out var rest)) return null;
                return Shrink(total + rest);
            }

            if (colon < 0) return null;
            return TryColon(t.Split(':'), out var plain) ? Shrink(plain) : null;
        }

        /// <summary>عددٌ يتبعه حرفُ وحدةٍ مباشرةً — علامةُ الصيغة الحرفية.</summary>
        private static bool HasUnitLetters(string s)
        {
            for (var i = 0; i + 1 < s.Length; i++)
                if (char.IsDigit(s[i]) && "wdhms".IndexOf(s[i + 1]) >= 0) return true;
            return false;
        }

        /// <summary>
        /// يجمعُ ما للحروفِ وحدتُها ويُرجعُ ما بقيَ رقمٌ بلا وحدةٍ ليُقرأ خانةَ وقت.
        /// </summary>
        private static bool TryUnits(string s, out long seconds, out string leftover)
        {
            seconds = 0L;
            leftover = string.Empty;
            var matched = false;
            var i = 0;
            while (i < s.Length)
            {
                if (!char.IsDigit(s[i])) { i++; continue; }
                var j = i;
                while (j < s.Length && char.IsDigit(s[j])) j++;
                if (!long.TryParse(s.Substring(i, j - i), out var n)) return false;
                var unit = j < s.Length ? s[j] : '\0';
                var mult = unit switch
                {
                    'w' => 604_800L,
                    'd' => 86_400L,
                    'h' => 3_600L,
                    'm' => 60L,
                    's' => 1L,
                    _ => 0L
                };
                if (mult == 0L)
                {
                    leftover = s.Substring(i);
                    break;
                }
                seconds += n * mult;
                matched = true;
                i = j + 1;
            }
            return matched;
        }

        /// <summary>خانتانِ دقيقةٌ وثانية، وثلاثٌ ساعةٌ فأدنى، وأربعٌ يومٌ فأدنى.</summary>
        private static bool TryColon(string[] groups, out long seconds)
        {
            seconds = 0L;
            if (groups == null || groups.Length < 2 || groups.Length > 4) return false;

            var nums = new long[groups.Length];
            for (var i = 0; i < groups.Length; i++)
            {
                var digits = new string(groups[i].Where(char.IsDigit).ToArray());
                if (digits.Length == 0 || !long.TryParse(digits, out nums[i])) return false;
            }

            var place = new long[] { 86_400L, 3_600L, 60L, 1L };
            var start = place.Length - nums.Length;
            for (var i = 0; i < nums.Length; i++)
            {
                if (i > 0 && nums[i] > 59 && place[start + i] <= 60L) return false;
                seconds += nums[i] * place[start + i];
            }
            return true;
        }

        private static long? Shrink(long seconds)
            => seconds >= 0L && seconds <= MaxReasonableSeconds ? seconds : (long?)null;

        /// <summary>
        /// بايتاتٌ من نصٍّ قد يحمل وحدة. تُقبل القاعدةُ العشرية (kb/mb/gb) والمثنّاة
        /// (kib/mib/gib) وحدهما: «12M» بلا سياقٍ عند مصنعٍ اثنا عشر ميغا بالآلاف وعند
        /// آخرَ بالميغ القياسي، والترجيحُ بينهما تخمينٌ يدخل في فرقٍ بين عدّادين.
        /// </summary>
        public static long? Bytes(string raw)
        {
            var t = (raw ?? "").Trim().ToLowerInvariant().Replace(",", "").Replace(" ", "");
            if (t.Length == 0) return null;

            var i = 0;
            while (i < t.Length && !(char.IsDigit(t[i]) || t[i] == '.' || t[i] == '-')) i++;
            if (i >= t.Length) return null;

            var num = new string(t.Substring(i).Where(c => char.IsDigit(c) || c == '.' || c == '-').ToArray());
            var unit = t.Substring(i + num.Length);
            if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0) return null;

            var mult = unit switch
            {
                "" => 1L,
                "b" => 1L,
                "kb" => 1_000L, "mb" => 1_000_000L, "gb" => 1_000_000_000L, "tb" => 1_000_000_000_000L,
                "kib" => 1_024L, "mib" => 1_048_576L, "gib" => 1_073_741_824L, "tib" => 1_099_511_627_776L,
                _ => -1L
            };
            if (mult < 0L) return null;

            var bytes = v * mult;
            return bytes > long.MaxValue ? null : (long)Math.Round(bytes);
        }

        /// <summary>نسبةٌ مئوية: «45»، «45%»، «45.2» — وما خرج من صفرٍ إلى مئةٍ فليس نسبةً.</summary>
        public static double? Percent(string raw)
        {
            var t = (raw ?? "").Trim().TrimEnd('%');
            if (t.Length == 0) return null;
            var clean = new string(t.Where(c => char.IsDigit(c) || c == '.' || c == '-').ToArray());
            if (clean.Length == 0) return null;
            if (!double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
            return v < 0 || v > 100 ? (double?)null : Math.Round(v, 2);
        }

        /// <summary>دبيسبلٌ قد يكتبه الجهاز «-72 dBm» أو «-72» — ويُرفض ما لا يُعقل هوائياً.</summary>
        public static double? Dbm(string raw)
        {
            var t = (raw ?? "").Trim();
            if (t.Length == 0) return null;
            var clean = new string(t.Where(c => char.IsDigit(c) || c == '.' || c == '-').ToArray());
            if (clean.Length == 0) return null;
            if (!double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
            return v is < -120 or > 60 ? (double?)null : Math.Round(v, 1);
        }
    }
}
