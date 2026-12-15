#nullable disable
using System;
using System.Collections.Generic;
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
            Extra = new Dictionary<string, string>(Extra, StringComparer.OrdinalIgnoreCase)
        };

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
}
