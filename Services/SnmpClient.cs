using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ISPSystem.Services
{
    /// <summary>نوع قيمة الـ varbind في رد SNMP</summary>
    public enum SnmpValueType { Integer, OctetString, Null, Counter32, Gauge32, TimeTicks, Counter64, Other }

    /// <summary>قيمة واحدة من رد SNMP — مع تحويلات مريحة</summary>
    public class SnmpValue
    {
        public SnmpValueType Type { get; set; }
        public long Integer { get; set; }
        public byte[] Bytes { get; set; }

        public long ToLong() => Integer;
        public string ToText() => Bytes == null ? "" : System.Text.Encoding.ASCII.GetString(Bytes);

        public override string ToString()
            => Type == SnmpValueType.OctetString ? ToText() : Integer.ToString();
    }

    /// <summary>
    /// عميل SNMP v2c GET مبسّط (BER يدوي فوق UDP) — بلا تبعيات خارجية.
    /// يستخدمه TowerTelemetryWorker لسبر حالة الراوترات ونقاط الوصول.
    /// دوال الترميز/فك الترميز pure static — قابلة للاختبار دون شبكة.
    /// </summary>
    public class SnmpClient
    {
        // ---- OIDs شائعة ----
        public const string OidSysUpTime = "1.3.6.1.2.1.1.3.0";          // TimeTicks (سنتي ثانية)
        public const string OidSysName = "1.3.6.1.2.1.1.5.0";            // OctetString
        public const string OidMikrotikCpuLoad = "1.3.6.1.4.1.14988.1.1.3.10.0";     // %
        public const string OidMikrotikMemUsed = "1.3.6.1.4.1.14988.1.1.3.8.0";      // bytes
        public const string OidMikrotikMemTotal = "1.3.6.1.4.1.14988.1.1.3.9.0";     // bytes

        private readonly int _timeoutMs;
        private readonly int _retries;

        public SnmpClient(int timeoutMs = 1500, int retries = 1)
        {
            _timeoutMs = timeoutMs;
            _retries = retries;
        }

        /// <summary>
        /// هل يستطيعُ هذا العميلُ أن يبعثَ سؤالاً إلى هذا العنوانِ أصلاً؟
        /// مقبسُ UDP هنا IPv4ٌ فقط، فبعثتُ عنوانِ IPv6 رابطٍ محلٍّ (fe80::…) أو عنوانٍ
        /// لا يُحلُّ ترمي ArgumentException من UdpClient.GetEndpoint في منتصفِ دورةِ
        /// التلمتريةِ، فتُمحى حالاتُ كلِّ ما قُرِئَ قبلَها ولا يُكتبُ شيءٌ في القاعدةِ.
        /// الاسمُ ليس عنواناً: يُتركُ للجذرِ أن يحلَّهُ، وإن تعذّرَ فالسائلُ يحرسُهُ.
        /// </summary>
        public static bool CanAddress(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            if (System.Net.IPAddress.TryParse(host.Trim(), out var ip))
                return ip.AddressFamily == AddressFamily.InterNetwork;
            return true;
        }

        /// <summary>GET واحد لعدة OIDs — يرجع قاموس oid → قيمة (الموجود فقط)</summary>
        public async Task<Dictionary<string, SnmpValue>> GetAsync(
            string host, string community, string[] oids, int port = 161, int? requestId = null)
        {
            byte[] packet = BuildGetRequest(requestId ?? new Random().Next(1, int.MaxValue), community, oids);

            for (int attempt = 0; attempt <= _retries; attempt++)
            {
                using var udp = new UdpClient();
                await udp.SendAsync(packet, packet.Length, host, port);

                // مهلة Socket لا تسري على ReceiveAsync: برجٍ صامت كانت الرحلة
                // تبقى معلّقة إلى الأبد وتستنزيف عمّال القياس دورياً.
                using var wait = new CancellationTokenSource(_timeoutMs);
                try
                {
                    var res = await udp.ReceiveAsync(wait.Token);
                    var parsed = ParseGetResponse(res.Buffer);
                    if (parsed.Count > 0) return parsed;
                    // رد بلا varbinds — أعد المحاولة
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is SocketException)
                {
                    // لا رد = صمت، تليه إعادة المحاولة ثم قاموس فارغ
                }
            }

            return new Dictionary<string, SnmpValue>(); // لا رد = الجهاز صامت
        }

        // =========================================================
        // ترميز BER
        // =========================================================

        /// <summary>بناء حزمة SNMP v2c GetRequest كاملة</summary>
        public static byte[] BuildGetRequest(int requestId, string community, string[] oids)
        {
            var body = new List<byte>();

            body.AddRange(Tlv(0x02, new byte[] { 0x01 }));                      // version v2c
            body.AddRange(Tlv(0x04, System.Text.Encoding.ASCII.GetBytes(community ?? "public")));

            var pdu = new List<byte>();
            pdu.AddRange(Tlv(0x02, EncodeInt(requestId)));
            pdu.AddRange(Tlv(0x02, new byte[] { 0x00 }));                       // error-status = 0
            pdu.AddRange(Tlv(0x02, new byte[] { 0x00 }));                       // error-index = 0

            var varbinds = new List<byte>();
            foreach (var oid in oids)
                varbinds.AddRange(Tlv(0x30, Tlv(0x06, EncodeOid(oid)).Concat(Tlv(0x05, Array.Empty<byte>())).ToArray()));
            pdu.AddRange(Tlv(0x30, varbinds.ToArray()));

            body.AddRange(Tlv(0xA0, pdu.ToArray()));                            // GetRequest PDU

            return Tlv(0x30, body.ToArray());
        }

        /// <summary>TLV كامل: tag + length + value (length بصيغة short/long form)</summary>
        public static byte[] Tlv(byte tag, byte[] value)
        {
            var result = new List<byte> { tag };
            if (value.Length < 128)
            {
                result.Add((byte)value.Length);
            }
            else
            {
                var lenBytes = new List<byte>();
                int v = value.Length;
                while (v > 0) { lenBytes.Insert(0, (byte)(v & 0xFF)); v >>= 8; }
                result.Add((byte)(0x80 | lenBytes.Count));
                result.AddRange(lenBytes);
            }
            result.AddRange(value);
            return result.ToArray();
        }

        /// <summary>INTEGER قيمة صحيحة موجبة/سالبة بأقل عدد بايتات (two's complement)</summary>
        public static byte[] EncodeInt(int value)
        {
            uint v = (uint)value;
            var bytes = new List<byte>();
            bool negative = value < 0;
            if (negative)
            {
                // two's complement مبسّط: نضيف 2^32 ثم نرمّز كعدد موجب
                long signed = (long)value;
                if (signed >= -128) return new[] { (byte)(signed & 0xFF) };
                if (signed >= -32768) return new[] { (byte)((signed >> 8) & 0xFF), (byte)(signed & 0xFF) };
                if (signed >= -8388608) return new[] { (byte)((signed >> 16) & 0xFF), (byte)((signed >> 8) & 0xFF), (byte)(signed & 0xFF) };
                return new[] { (byte)((signed >> 24) & 0xFF), (byte)((signed >> 16) & 0xFF), (byte)((signed >> 8) & 0xFF), (byte)(signed & 0xFF) };
            }
            do { bytes.Insert(0, (byte)(v & 0xFF)); v >>= 8; } while (v > 0);
            // بايت أول بـ bit عالٍ يحتاج بايت وسادة حتى لا يُقرأ سالباً
            if (bytes[0] >= 0x80) bytes.Insert(0, 0x00);
            return bytes.ToArray();
        }

        /// <summary>ترميز OID بصيغة BER: أول قوسين ببايت واحد (40*a+b) والباقي base-128</summary>
        public static byte[] EncodeOid(string oid)
        {
            var arcs = new List<uint>();
            foreach (var part in oid.Split('.'))
            {
                if (part.Length == 0) continue;
                arcs.Add(uint.Parse(part));
            }

            var bytes = new List<byte>();
            // أول قوسين: 1.3 → 43
            if (arcs.Count >= 2)
            {
                bytes.Add((byte)(arcs[0] * 40 + arcs[1]));
                for (int i = 2; i < arcs.Count; i++) EncodeArc(arcs[i], bytes);
            }
            else if (arcs.Count == 1)
            {
                bytes.Add((byte)(arcs[0] * 40));
            }
            return bytes.ToArray();
        }

        private static void EncodeArc(uint value, List<byte> into)
        {
            var tmp = new List<byte>();
            do { tmp.Insert(0, (byte)(value & 0x7F)); value >>= 7; } while (value > 0);
            for (int i = 0; i < tmp.Count - 1; i++) tmp[i] |= 0x80;
            into.AddRange(tmp);
        }

        // =========================================================
        // فك ترميز رد SNMP
        // =========================================================

        /// <summary>تفكيك رد GetResponse إلى قاموس oid → SnmpValue</summary>
        public static Dictionary<string, SnmpValue> ParseGetResponse(byte[] data)
        {
            var result = new Dictionary<string, SnmpValue>();
            int pos = 0;

            if (!ReadTag(data, ref pos, 0x30)) return result;   // الرسالة
            int msgLen = ReadLength(data, ref pos);

            if (!ReadTag(data, ref pos, 0x02)) return result;   // version
            int versionLen = ReadLength(data, ref pos); pos += versionLen;

            if (!ReadTag(data, ref pos, 0x04)) return result;   // community
            int comLen = ReadLength(data, ref pos); pos += comLen;

            if (!ReadTag(data, ref pos, 0xA2)) return result;   // GetResponse PDU
            int pduLen = ReadLength(data, ref pos);

            ReadTag(data, ref pos, 0x02); int reqLen = ReadLength(data, ref pos); pos += reqLen;   // request-id
            ReadTag(data, ref pos, 0x02); int errLen = ReadLength(data, ref pos);
            long errStatus = ReadIntAt(data, pos, errLen); pos += errLen;
            ReadTag(data, ref pos, 0x02); int idxLen = ReadLength(data, ref pos); pos += idxLen;   // error-index

            // error-status غير صفر = فشل الاستعلام
            if (errStatus != 0) return result;

            if (!ReadTag(data, ref pos, 0x30)) return result;   // varbind list
            ReadLength(data, ref pos);

            // كل varbind: SEQUENCE { OID, VALUE }
            while (pos < data.Length)
            {
                if (!ReadTag(data, ref pos, 0x30)) break;
                int vbLen = ReadLength(data, ref pos);
                int vbEnd = pos + vbLen;

                if (!ReadTag(data, ref pos, 0x06)) { pos = vbEnd; continue; }
                int oidLen = ReadLength(data, ref pos);
                string oid = DecodeOid(data, pos, oidLen);
                pos += oidLen;

                if (pos >= vbEnd) { pos = vbEnd; continue; }
                byte vTag = data[pos++];
                int vLen = ReadLength(data, ref pos);
                var value = DecodeValue(vTag, data, pos, vLen);
                pos += vLen;

                if (oid != null && value != null && value.Type != SnmpValueType.Null)
                    result[oid] = value;

                pos = vbEnd;
            }

            return result;
        }

        private static SnmpValue DecodeValue(byte tag, byte[] data, int pos, int len)
        {
            var v = new SnmpValue();
            switch (tag)
            {
                case 0x02: v.Type = SnmpValueType.Integer; v.Integer = ReadIntAt(data, pos, len); return v;
                case 0x04: v.Type = SnmpValueType.OctetString; v.Bytes = Slice(data, pos, len); return v;
                case 0x41: v.Type = SnmpValueType.Counter32; v.Integer = ReadUintAt(data, pos, len); return v;
                case 0x42: v.Type = SnmpValueType.Gauge32; v.Integer = ReadUintAt(data, pos, len); return v;
                case 0x43: v.Type = SnmpValueType.TimeTicks; v.Integer = ReadUintAt(data, pos, len); return v;
                case 0x46: v.Type = SnmpValueType.Counter64; v.Integer = ReadUintAt(data, pos, len); return v;
                case 0x05: v.Type = SnmpValueType.Null; return v;
                default:
                    v.Type = SnmpValueType.Other; v.Bytes = Slice(data, pos, len); return v;
            }
        }

        // ---- قراءة TLV ----

        private static bool ReadTag(byte[] data, ref int pos, byte expected)
        {
            if (pos >= data.Length || data[pos] != expected) return false;
            pos++;
            return true;
        }

        private static int ReadLength(byte[] data, ref int pos)
        {
            if (pos >= data.Length) return 0;
            byte b = data[pos++];
            if (b < 0x80) return b;
            int count = b & 0x7F;
            int len = 0;
            for (int i = 0; i < count && pos < data.Length; i++)
                len = (len << 8) | data[pos++];
            return len;
        }

        private static int LengthOf(byte[] data, int pos) => ReadLength(data, ref pos);

        private static long ReadIntAt(byte[] data, int pos, int len)
        {
            if (len <= 0) return 0;
            long value = data[pos] >= 0x80 ? -1 : 0;   // sign extension
            for (int i = 0; i < len && pos + i < data.Length; i++)
                value = (value << 8) | data[pos + i];
            return value;
        }

        private static long ReadUintAt(byte[] data, int pos, int len)
        {
            long value = 0;
            for (int i = 0; i < len && pos + i < data.Length; i++)
                value = (value << 8) | data[pos + i];
            return value;
        }

        private static string DecodeOid(byte[] data, int pos, int len)
        {
            if (len == 0) return null;
            var arcs = new List<string>();
            int first = data[pos];
            arcs.Add((first / 40).ToString());
            arcs.Add((first % 40).ToString());

            uint current = 0;
            for (int i = 1; i < len; i++)
            {
                byte b = data[pos + i];
                current = (current << 7) | (uint)(b & 0x7F);
                if ((b & 0x80) == 0) { arcs.Add(current.ToString()); current = 0; }
            }
            return string.Join(".", arcs);
        }

        private static byte[] Slice(byte[] data, int pos, int len)
        {
            var result = new byte[len];
            Array.Copy(data, pos, result, 0, Math.Min(len, data.Length - pos));
            return result;
        }
    }
}
