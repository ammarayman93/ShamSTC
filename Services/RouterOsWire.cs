#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ISPSystem.Services
{
    /// <summary>
    /// ترميز MikroTik API: طولٌ متغيّر ثم كلمات، والجملة تنتهي ببايت صفر.
    ///
    /// ملفٌ وحيد لأن المشغّلَين الوحيدين اللذين يفتحان API في هذا النظام — بوابة
    /// الراوتر المركزية (MikroTikService) ومشغّل الراديو (RadioRouterOsDriver) —
    /// يحتاجان الحرفَ نفسَه من الأكود: نسخةٌ ثانية في مكانٍ آخر تعني أن خطأً في
    /// قراءة الطول يُصلح مرةً ويُترك مرةً لتُفسّدها علبةٌ على برج.
    /// لا سياسة هنا ولا أسرار: اتصالٌ مفتوح يُكتب إليه ويُقرأ منه، والرسائل
    /// العربية يتركها المُنادي لأن نصّها يخصّ شاشته.
    /// </summary>
    internal static class RouterOsWire
    {
        // ==== الطول ====

        public static async Task WriteLengthAsync(Stream stream, int length, CancellationToken ct)
        {
            if (length < 0x80)
            {
                await stream.WriteAsync(new[] { (byte)length }, ct);
                return;
            }

            if (length < 0x4000)
            {
                var v = length | 0x8000;
                await stream.WriteAsync(new[] { (byte)(v >> 8), (byte)v }, ct);
                return;
            }

            if (length < 0x200000)
            {
                var v = length | 0xC000;
                await stream.WriteAsync(new[] { (byte)(v >> 16), (byte)(v >> 8), (byte)v }, ct);
                return;
            }

            if (length < 0x10000000)
            {
                var v = length | 0xE0000000;
                await stream.WriteAsync(
                    new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }, ct);
                return;
            }

            await stream.WriteAsync(new byte[] { 0xF0 }, ct);
            await stream.WriteAsync(BitConverter.GetBytes(length).Reverse().ToArray(), ct);
        }

        public static async Task<int> ReadLengthAsync(Stream stream, CancellationToken ct)
        {
            var first = await ReadByteAsync(stream, ct);
            if (first < 0x80) return first;

            if ((first & 0xC0) == 0x80)
                return ((first & 0x3F) << 8) | await ReadByteAsync(stream, ct);

            if ((first & 0xE0) == 0xC0)
                return ((first & 0x1F) << 16)
                       | (await ReadByteAsync(stream, ct) << 8)
                       | await ReadByteAsync(stream, ct);

            if ((first & 0xF0) == 0xE0)
                return ((first & 0x0F) << 24)
                       | (await ReadByteAsync(stream, ct) << 16)
                       | (await ReadByteAsync(stream, ct) << 8)
                       | await ReadByteAsync(stream, ct);

            if (first == 0xF0)
            {
                var b = new byte[4];
                await ReadExactlyAsync(stream, b, ct);
                return (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
            }

            throw new Exception($"ترميز طول غير صالح في ردّ MikroTik: {first}");
        }

        private static async Task<byte> ReadByteAsync(Stream stream, CancellationToken ct)
        {
            var one = new byte[1];
            await ReadExactlyAsync(stream, one, ct);
            return one[0];
        }

        public static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken ct)
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
                if (read == 0)
                    throw new IOException("أغلق الجهاز الاتصال قبل اكتمال الرد");
                offset += read;
            }
        }

        // ==== الجملة ====

        public static async Task WriteSentenceAsync(Stream stream, IEnumerable<string> words, CancellationToken ct)
        {
            foreach (var word in words)
            {
                var data = Encoding.UTF8.GetBytes(word);
                await WriteLengthAsync(stream, data.Length, ct);
                await stream.WriteAsync(data, ct);
            }

            // نهاية الجملة
            await stream.WriteAsync(new byte[] { 0 }, ct);
        }

        public static async Task<List<string>> ReadSentenceAsync(Stream stream, CancellationToken ct)
        {
            var words = new List<string>();
            while (true)
            {
                var length = await ReadLengthAsync(stream, ct);
                if (length == 0) break;

                var buffer = new byte[length];
                await ReadExactlyAsync(stream, buffer, ct);
                words.Add(Encoding.UTF8.GetString(buffer));
            }

            return words;
        }

        /// <summary>ردٌّ كامل: جملٌ حتى !done أو !trap أو !fatal. القراءة بعده تقرأ أمرًا لاحقًا.</summary>
        public static async Task<List<List<string>>> ReadResponseAsync(Stream stream, CancellationToken ct)
        {
            var response = new List<List<string>>();
            while (true)
            {
                var sentence = await ReadSentenceAsync(stream, ct);
                response.Add(sentence);

                var first = sentence.FirstOrDefault();
                if (first == "!done" || first == "!trap" || first == "!fatal")
                    break;
            }

            return response;
        }

        // ==== الدخول والنتائج ====

        /// <summary>
        /// دخولٌ على تدفقٍ مفتوح. label للعربية في رسالة الفشل فقط («من هو الجهاز»)،
        /// ولا يدخل منه سرٌّ: كلمة المرور تُرسل ولا تُعاد.
        /// </summary>
        public static async Task LoginAsync(Stream stream, string username, string password, string label, CancellationToken ct)
        {
            await WriteSentenceAsync(stream,
                new[] { "/login", $"=name={username}", $"=password={password}" }, ct);

            var reply = await ReadResponseAsync(stream, ct);

            if (ContainsTrap(reply))
                throw new RadioAuthException($"رفض MikroTik {label} تسجيل الدخول — كلمة المرور أو اسم المستخدم مرفوض: {TrapMessage(reply)}");

            if (!reply.Any(s => s.FirstOrDefault() == "!done"))
                throw new RadioAuthException($"رفض MikroTik {label} تسجيل الدخول");
        }

        public static bool ContainsTrap(List<List<string>> response)
            => response.Any(s => s.FirstOrDefault() == "!trap");

        public static string TrapMessage(List<List<string>> response)
        {
            var trap = response.FirstOrDefault(x => x.FirstOrDefault() is "!trap" or "!fatal");
            if (trap == null) return "خطأ غير معروف من MikroTik";

            var message = trap.FirstOrDefault(x => x.StartsWith("=message="));
            if (message != null) return message.Substring("=message=".Length);

            return string.Join(" ", trap);
        }

        /// <summary>سطور !re: {"​.id": "*1", "name": "wlan1", ...}</summary>
        public static List<Dictionary<string, string>> DataRows(List<List<string>> response)
        {
            var rows = new List<Dictionary<string, string>>();
            foreach (var sentence in response)
            {
                if (sentence.FirstOrDefault() != "!re") continue;
                var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var word in sentence.Skip(1))
                {
                    if (word.Length < 2 || word[0] != '=') continue;
                    var body = word.Substring(1);
                    if (body == ".proplist=" || body.StartsWith(".proplist")) continue;
                    var eq = body.IndexOf('=');
                    if (eq < 0) row[body] = "";
                    else row[body.Substring(0, eq)] = body.Substring(eq + 1);
                }
                rows.Add(row);
            }

            return rows;
        }

        public static string Value(Dictionary<string, string> row, params string[] keys)
        {
            if (row == null) return null;
            foreach (var k in keys)
                if (row.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v))
                    return v;
            return null;
        }
    }
}
