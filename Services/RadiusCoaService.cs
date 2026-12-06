using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ISPSystem.Services
{
    /// <summary>نتيجة عملية CoA على NAS واحد</summary>
    public class CoaResult
    {
        public string Host { get; set; }
        public bool Acknowledged { get; set; }
        public bool Responded { get; set; }
        public string ErrorCause { get; set; }
    }

    /// <summary>
    /// RADIUS Dynamic Authorization (RFC 5176) حقيقية فوق UDP:3799.
    /// Disconnect-Request (code 40) مع User-Name وMessage-Authenticator (HMAC-MD5) —
    /// الـ NAS يفصل جلسة PPPoE فوراً دون مساس بقاعدة المستخدمين.
    ///
    /// كان يُرسل CoA-Request (43): راوتر حيّ يردّ على 43 بـ CoA-ACK لأنه نفّذ
    /// «تغيير خصائص» فعلاً — أي لا شيء، لأن الحزمة لا تحمل سمة قابلة للتطبيق.
    /// النتيجة شاشةٌ تقول «تم الفصل» وجلسةٌ ما زالت تحمل الزبون.
    /// الفرق عن RadiusService.DisconnectUser: تلك تغلق سجل radacct في قاعدة
    /// FreeRADIUS فقط، وهذه تصل فعلياً للراوتر وتفصل الجلسة الحية.
    /// </summary>
    public class RadiusCoaService
    {
        // أكواد RADIUS Dynamic Authorization (RFC 5176)
        public const byte DisconnectRequest = 40;
        public const byte DisconnectAck = 41;
        public const byte DisconnectNak = 42;

        public const byte CoaRequest = 43;
        public const byte CoaAck = 44;
        public const byte CoaNak = 45;

        public const byte AttrUserName = 1;
        public const byte AttrNasIdentifier = 32;
        public const byte AttrMessageAuthenticator = 80;
        public const byte AttrErrorCause = 101;
        private static readonly UTF8Encoding Utf8 = new(false, true);

        private readonly RadiusServerConfig _config;
        private readonly ILogger<RadiusCoaService> _logger;
        private int _identifier;

        public RadiusCoaService(IOptions<RadiusServerConfig> config, ILogger<RadiusCoaService> logger)
        {
            _config = config.Value;
            _logger = logger;
        }

        /// <summary>
        /// إرسال Disconnect-User عبر CoA إلى NAS واحد.
        /// host = عنوان NAS (VpnIp داخل النفق 10.200.0.x).
        /// secretOverride = سرّ هذا الجهاز تحديداً؛ فراغُه يعني السرّ العام.
        /// </summary>
        public async Task<CoaResult> SendDisconnectAsync(string host, string username,
            string nasIdentifier = null, int? port = null, string secretOverride = null)
        {
            var result = new CoaResult { Host = host };
            string secret = string.IsNullOrWhiteSpace(secretOverride) ? _config.Secret : secretOverride;
            if (string.IsNullOrEmpty(secret))
                throw new InvalidOperationException("RadiusServer:Secret غير مضبوط — CoA يحتاج السر المشترك مع NAS");

            int targetPort = port ?? _config.CoAPort;
            int waitMs = Math.Max(1000, _config.Timeout * 1000);
            byte id = NextIdentifier();

            byte[] packet = BuildCoaRequest(DisconnectRequest, id, username, nasIdentifier, secret);
            var requestAuthenticator = packet.Skip(4).Take(16).ToArray();

            try
            {
                using var udp = new UdpClient();
                udp.Connect(host, targetPort);
                await udp.SendAsync(packet, packet.Length);

                // محاولات قراءة الرد حتى يتطابق المعرّف
                for (int attempt = 0; attempt < _config.Retries + 1; attempt++)
                {
                    byte[] response;
                    // مهلة Socket لا تسري على ReceiveAsync إطلاقاً، فـ NAS صامت كان
                    // سيُبقي الطلب معلّقاً بلا نهاية — والمعلّقات تتراكم حتى ينفد
                    // الـ thread pool فيتوقف التطبيق كله لا الطلب وحده.
                    using var wait = new CancellationTokenSource(waitMs);
                    try
                    {
                        var res = await udp.ReceiveAsync(wait.Token);
                        response = res.Buffer;
                    }
                    catch (Exception ex) when (ex is OperationCanceledException || ex is SocketException)
                    {
                        // لا رد — أعِد الإرسال بنفس المعرف (إعادة إرسال قانونية)
                        if (attempt < _config.Retries)
                            await udp.SendAsync(packet, packet.Length);
                        else if (ex is SocketException)
                            _logger.LogDebug(ex, "CoA: خطأ شبكة أثناء القراءة من {Host}", host);
                        continue;
                    }

                    if (response.Length < 20 || response[1] != id) continue; // رد آخر — تجاهل

                    // المعرّف وحده لا يكفي: أي حزمة تمرّ بمنفذنا المفتوح بمعرّفٍ
                    // مطابق كانت ستُعلن فصلاً لم يقع. المصادق هو ما يربط الرد بسرّنا.
                    if (!VerifyResponseAuthenticator(response, requestAuthenticator, secret))
                    {
                        result.ErrorCause = "الردّ وصل بمصادقٍ لا يطابق السر — السرّ هنا غير السرّ على الجهاز";
                        _logger.LogWarning("CoA: مصادق ردٍّ مرفوض من {Host} لفصل {User} — تحقق من سرّ هذا الجهاز",
                            host, username);
                        break;
                    }

                    result.Responded = true;
                    byte code = response[0];

                    if (code == DisconnectAck)
                    {
                        result.Acknowledged = true;
                        _logger.LogInformation("Disconnect-ACK من {Host} لفصل {User}", host, username);
                    }
                    else if (code == DisconnectNak)
                    {
                        result.ErrorCause = ParseErrorCause(response);
                        _logger.LogWarning("Disconnect-NAK من {Host} لفصل {User} — السبب: {Cause}",
                            host, username, result.ErrorCause);
                    }
                    else
                    {
                        // رددٌ بكودٍ آخر على 40 يعني NASاً لا يفهم Disconnect-Request؛
                        // الصمت هنا كان سيترك المشغّل يظن أن الجلسة فُصلت.
                        result.ErrorCause = $"ردّ غير متوقع بالكود {code} — الراوتر لا يعالج Disconnect-Request";
                        _logger.LogWarning("CoA: ردّ غير متوقع (code {Code}) من {Host} لفصل {User}",
                            code, host, username);
                    }

                    break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "فشل CoA نحو {Host}:{Port} للمستخدم {User}", host, targetPort, username);
            }

            if (!result.Responded && string.IsNullOrEmpty(result.ErrorCause))
            {
                // الصمت هو الغالب في الميدان (منفذ مسدود أو سرٌّ مرفوض فالراوتر يتجاهل
                // الحزمة). بلا سببٍ في النتيجة، تبقى شاشة الفصل «لا شيء» بلا دلالة.
                result.ErrorCause = $"لم يردّ الراوتر على UDP {targetPort} — منفذٌ مسدود أو سرّ RADIUS غير متطابق";
                _logger.LogWarning("لا رد على CoA من {Host}:{Port} للمستخدم {User} — الجهاز صامت أو المنفذ مسدود",
                    host, targetPort, username);
            }

            return result;
        }

        /// <summary>
        /// إرسال CoA إلى قائمة NAS وإرجاع نتائجها. كل هدف يحمل سرّه: الراوتر يوقّع
        /// ردّه بالسرّ المكتوب عنده، فمن اختلف سرّه صمتَ ردّه عندنا بلا هذا التمرير.
        /// </summary>
        public async Task<List<CoaResult>> SendDisconnectToManyAsync(
            IEnumerable<(string Host, string NasIdentifier, string Secret)> targets, string username)
        {
            var tasks = targets.Select(t =>
                SendDisconnectAsync(t.Host, username, t.NasIdentifier, secretOverride: t.Secret));
            return (await Task.WhenAll(tasks)).ToList();
        }

        // =========================================================
        // بناء الحزمة — pure static للاختبار دون شبكة
        // =========================================================

        /// <summary>
        /// CoA-/Disconnect-Request حسب RFC 5176: مصادق طلبٍ عشوائي، ثم HMAC-MD5 على
        /// الحزمة كاملة مع تصفير قيمة الـ MA **ومصادق الطلب** معاً.
        /// </summary>
        public static byte[] BuildCoaRequest(byte code, byte identifier, string username,
            string nasIdentifier, string secret)
        {
            if (string.IsNullOrWhiteSpace(username))
                throw new ArgumentException("CoA username must not be empty.", nameof(username));
            if (string.IsNullOrEmpty(secret))
                throw new ArgumentException("CoA secret must not be empty.", nameof(secret));

            var userBytes = Utf8.GetBytes(username);
            if (userBytes.Length == 0 || userBytes.Length > RadiusPacket.MaxAttributeValueLength)
                throw new ArgumentException("CoA User-Name must contain 1 to 253 UTF-8 bytes.", nameof(username));

            byte[] nasBytes = null;
            if (!string.IsNullOrWhiteSpace(nasIdentifier))
            {
                nasBytes = Utf8.GetBytes(nasIdentifier);
                if (nasBytes.Length > RadiusPacket.MaxAttributeValueLength)
                    throw new ArgumentException("CoA NAS-Identifier must not exceed 253 UTF-8 bytes.", nameof(nasIdentifier));
            }

            var packetLength = RadiusPacket.HeaderLength + 2 + userBytes.Length + 18
                + (nasBytes == null ? 0 : 2 + nasBytes.Length);
            if (packetLength > RadiusPacket.MaxPacketLength)
                throw new ArgumentException("CoA packet must not exceed 4096 bytes.", nameof(username));

            var attrs = new List<byte>
            {
                AttrUserName,
                (byte)(userBytes.Length + 2)
            };
            attrs.AddRange(userBytes);

            if (nasBytes != null)
            {
                attrs.Add(AttrNasIdentifier);
                attrs.Add((byte)(nasBytes.Length + 2));
                attrs.AddRange(nasBytes);
            }

            // Message-Authenticator بقيمة صفرية مبدئياً
            attrs.Add(AttrMessageAuthenticator);
            attrs.Add(18);
            attrs.AddRange(new byte[16]);

            var packet = new List<byte>
            {
                code,
                identifier,
                (byte)(packetLength >> 8),
                (byte)(packetLength & 0xFF)
            };
            packet.AddRange(RandomNumberGenerator.GetBytes(16));
            packet.AddRange(attrs);

            var secretBytes = Utf8.GetBytes(secret);
            var final = packet.ToArray();

            // المصادق العشوائي يُرسل كما هو لأنه مِقياسُ مصادقِ الردّ، لكن HMAC الـMA
            // يُحسب عليه مُصفَّراً: RB5009/7.25 تجاهلَ إحدى عشرةَ حزمةٍ بحسابِ RFC
            // الكامل بصمتٍ والجلسةُ حيّة، وردَّ Disconnect-ACK وقطعَ الاتصالَ حين جاءَ
            // الحسابُ بمصادقٍ مُصفَّر — وهو ما يرسله radclient نفسه.
            var forHash = (byte[])final.Clone();
            Array.Clear(forHash, 4, 16);
            using var hmac = new HMACMD5(secretBytes);
            var mac = hmac.ComputeHash(forHash);
            Array.Copy(mac, 0, final, final.Length - 16, 16);
            return final;
        }

        /// <summary>
        /// التحقق من Response Authenticator وفق RFC 5176/RFC 2866:
        /// MD5(Code + Identifier + Length + RequestAuthenticator + Attributes + Secret).
        /// </summary>
        public static bool VerifyResponseAuthenticator(byte[] response, byte[] requestAuthenticator, string secret)
        {
            if (response == null || response.Length < 20 || response.Length > 4096) return false;
            if (requestAuthenticator == null || requestAuthenticator.Length != 16 || string.IsNullOrEmpty(secret)) return false;

            var responseLength = (response[2] << 8) | response[3];
            if (responseLength != response.Length) return false;

            var responseAuth = response.AsSpan(4, 16).ToArray();
            var input = new byte[4 + 16 + (responseLength - 20) + Encoding.UTF8.GetByteCount(secret)];
            Array.Copy(response, 0, input, 0, 4);
            Array.Copy(requestAuthenticator, 0, input, 4, 16);
            Array.Copy(response, 20, input, 20, responseLength - 20);
            Encoding.UTF8.GetBytes(secret, 0, secret.Length, input, input.Length - Encoding.UTF8.GetByteCount(secret));

            using var md5 = MD5.Create();
            var expected = md5.ComputeHash(input);

            return CryptographicOperations.FixedTimeEquals(responseAuth, expected)
                && VerifyMessageAuthenticatorIfPresent(response, requestAuthenticator, secret);
        }

        private static bool VerifyMessageAuthenticatorIfPresent(
            byte[] response, byte[] requestAuthenticator, string secret)
        {
            int position = 20;
            bool found = false;
            while (position < response.Length)
            {
                if (response.Length - position < 2) return false;
                byte type = response[position];
                byte length = response[position + 1];
                if (length < 2 || length > response.Length - position) return false;

                if (type == AttrMessageAuthenticator)
                {
                    if (found || length != 18) return false;
                    found = true;

                    var zeroed = (byte[])response.Clone();
                    Array.Clear(zeroed, position + 2, 16);
                    var input = new byte[4 + 16 + (response.Length - 20)];
                    Array.Copy(zeroed, 0, input, 0, 4);
                    Array.Copy(requestAuthenticator, 0, input, 4, 16);
                    Array.Copy(zeroed, 20, input, 20, response.Length - 20);

                    using var hmac = new HMACMD5(Encoding.UTF8.GetBytes(secret));
                    var expected = hmac.ComputeHash(input);
                    if (!CryptographicOperations.FixedTimeEquals(
                            response.AsSpan(position + 2, 16), expected))
                        return false;
                }

                position += length;
            }

            return true;
        }

        /// <summary>قراءة Error-Cause (السمة 101) من رد NAK</summary>
        public static string ParseErrorCause(byte[] response)
        {
            if (response == null || response.Length < 20) return null;
            int pos = 20;
            while (pos + 2 <= response.Length)
            {
                byte type = response[pos];
                byte len = response[pos + 1];
                if (len < 2 || pos + len > response.Length) break;
                if (type == AttrErrorCause && len >= 6)
                {
                    uint cause = ((uint)response[pos + 2] << 24) | ((uint)response[pos + 3] << 16)
                               | ((uint)response[pos + 4] << 8) | response[pos + 5];
                    return ExplainErrorCause(cause);
                }
                pos += len;
            }
            return null;
        }

        private static string ExplainErrorCause(uint cause) => cause switch
        {
            401 => "Unsupported Attribute",
            402 => "Missing Attribute",
            403 => "NAS Identification Mismatch",
            404 => "Invalid Request",
            503 => "Session Context Not Found",
            506 => "Resources Unavailable",
            507 => "Request Not Initiated",
            508 => "Multiple Session Selection Unsupported",
            _ => $"Error-Cause {cause}"
        };

        // الخدمة singleton، والجلسات تُفصل بالتوازي عبر عدة NAS — فالتعداد بلا Interlocked
        // قد يولّد معرّفين متطابقين في نفس اللحظة.
        private byte NextIdentifier() => (byte)Interlocked.Increment(ref _identifier);
    }
}
