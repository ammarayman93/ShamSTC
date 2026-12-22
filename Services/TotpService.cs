using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ISPSystem.Services
{
    /// <summary>
    /// RFC 6238 (TOTP) داخل المستودع: لا حزمةً جديدةً ولا خدمةً خارجيةً لرمزٍ مدّتُهُ
    /// ثلاثون ثانية. كلُّ ما يقرؤه تطبيقُ المصادقةِ في الجوالِ هو HMAC-SHA1 على عدّادٍ
    /// من ثلاثينَ ثانية، وهو ما يفعَلُهُ هذا الملفُ بحرفيّتِهِ.
    ///
    /// مقياسُ الوقتٍ Unix لا <c>DateTime.Now</c>: الخطوةُ تُحسَبُ من ثوانٍ منذُ الحقبةِ،
    /// والتوقيتُ المحليُّ لا دخلَ لهُ بها. على سيرفرٍ ساعتُهُ +03 كانَ «الوقتُ الحاليُّ»
    /// يزيحُ الرمزَ مئتينٍ وأربعينَ خطوةً، فلا يوافقُ رمزٌ رمزَ الجوالِ أبداً — ولا رسالةَ
    /// فشلٍ تقولُ «الساعةُ غلط».
    ///
    /// التسامحُ خطوةٌ واحدةٌ لكلِ جهةٍ (±30 ثانية): أقلُّ من ذلك يجعلُ الدخولَ سباقاً مع
    /// آخرِ ثانيةٍ من عمرِ الرمز، وأكثرُ من ذلك يُطيلُ نافذةَ التخمينِ على ستةِ أرقام.
    /// </summary>
    public static class TotpService
    {
        /// <summary>ستّةُ أرقامٍ كما اتّفقَ عليه الجميعُ في تطبيقاتِ الجوال.</summary>
        public const int Digits = 6;

        /// <summary>مدى الخطوة بالثواني — «period» في رابط otpauth.</summary>
        public const int PeriodSeconds = 30;

        /// <summary>خطوةٌ قبلَ الحاضرةِ وخطوةٌ بعدَها: تحمّلُ انحرافِ ساعةٍ لا تحمّلُ ساعةً ضائعة.</summary>
        public const int SkewSteps = 1;

        /// <summary>
        /// مئةٌ وستّونَ بتّاً (20 بايتاً): أدنى ما توجبُهُ RFC 4226 هو 128، والمُوصى بهِ هو
        /// 160 — طولُ مدخَلِ SHA-1 نفسِهِ، فلا بايتاتُ حشوٍ في التلخيصِ.
        /// </summary>
        public const int SecretBytes = 20;

        private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        private static readonly int[] TenPow =
            { 1, 10, 100, 1_000, 10_000, 100_000, 1_000_000, 10_000_000, 100_000_000, 1_000_000_000 };

        /// <summary>سرٌّ جديدٌ عشوائيٌّ بطولِ المعيار، مكتوبٌ Base32 كما تقرأُهُ التطبيقات.</summary>
        public static string NewSecret() => EncodeBase32(RandomNumberGenerator.GetBytes(SecretBytes));

        public static string EncodeBase32(ReadOnlySpan<byte> secret)
        {
            var text = new StringBuilder((secret.Length + 4) / 5 * 8);
            var buffer = 0;
            var bitsLeft = 0;

            foreach (var b in secret)
            {
                buffer = (buffer << 8) | b;
                bitsLeft += 8;
                while (bitsLeft >= 5)
                {
                    bitsLeft -= 5;
                    text.Append(Base32Alphabet[(buffer >> bitsLeft) & 31]);
                    buffer &= (1 << bitsLeft) - 1;
                }
            }

            if (bitsLeft > 0) text.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 31]);
            return text.ToString();
        }

        /// <summary>
        /// فكُّ Base32 حرفيٌّ لا متسامح: من أسقطَ حرفاً أو بدلَهُ لا يُقبلُ أن يخرجَ لهُ
        /// مفتاحٌ آخرُ بصمتٍ، فيُرفَضُ النصُّ ولا يُصحَّح. المسافاتُ والشرطاتُ وحشوُ «=»
        /// تُقبلُ لأنَّ تطبيقاتِ الجوالِ تكتبُها.
        /// </summary>
        public static byte[] DecodeBase32(string value)
        {
            var text = (value ?? string.Empty).Trim().ToUpperInvariant()
                .Replace(" ", "").Replace("-", "").Replace("=", "");

            if (text.Length == 0)
                throw new FormatException("سرّ التوثيقِ الخطويّ فارغ.");
            if (text.Length < 16)
                throw new FormatException("سرّ التوثيقِ الخطويّ أقصرُ من أن يكونَ مفتاحاً (16 حرفاً على الأقل).");

            var bytes = new byte[text.Length * 5 / 8];
            var buffer = 0;
            var bits = 0;
            var at = 0;

            foreach (var c in text)
            {
                var five = Base32Alphabet.IndexOf(c);
                if (five < 0)
                    throw new FormatException("سرّ التوثيقِ الخطويّ يحملُ حرفاً خارجَ Base32.");

                buffer = (buffer << 5) | five;
                bits += 5;
                if (bits < 8) continue;
                bits -= 8;
                bytes[at++] = (byte)((buffer >> bits) & 0xFF);
                buffer &= (1 << bits) - 1;
            }

            return bytes;
        }

        public static bool IsValidSecret(string base32Secret)
        {
            try
            {
                return DecodeBase32(base32Secret).Length >= 10;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        /// <summary>الخطوةُ الحاضرةُ من الوقتِ العالميّ.</summary>
        public static long CurrentStep() => StepOf(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        public static long StepOf(long unixSeconds)
        {
            var step = unixSeconds / PeriodSeconds;
            // قسمةُ السالبِ في C# تقطعُ نحو الصفرِ لا نحو الأقلّ؛ قبلَ الحقبةِ لا معنى
            // لذلك هنا، لكنَّ خطوةً سالبةً تُدخلُ عدّاداً سالِباً في HMAC فلا تُترَكُ تمرّ.
            return step < 0 ? 0 : step;
        }

        /// <summary>الرمزُ لخطوةٍ بعينِها — تُستخدمُ في الاختبارِ على متجهاتِ RFC 6238.</summary>
        public static string Code(string base32Secret, long step) => Generate(base32Secret, step, Digits);

        /// <summary>
        /// هل هذا الرمزُ صحيحٌ في هذه الخطوةِ أو جارتِها؟ يُرجِعُ الخطوةَ التي طابَقَتْ لأنَّ
        /// استهلاكَ الرمزِ يُسجَّلُ بها، فلا يُستعملُ نفسُهُ مرتين. تُعرضُ الأقدمُ أولاً:
        /// من كتبَ الرمزَ الذي يراهُ على الشاشةِ قبلَ ثانيةٍ من تبدّلِهِ يستحقُّ أن يُسجَّلَ
        /// استهلاكُهُ على رمزِهِ هو، لا على رمزٍ لم يرَهُ.
        /// </summary>
        public static bool TryMatch(string base32Secret, string rawCode, long currentStep,
            out long matchedStep, int skew = SkewSteps)
        {
            matchedStep = 0;
            if (!TryNormalizeCode(rawCode, out var code)) return false;
            // سرٌّ لا يُفَكُّ إلى بايتاتٍ معقولةٍ بابٌ لا يُفتَحُ ولا يُقعِد: بلا هذا الحارسِ
            // كانَ الاستثناءُ يُسقِطُ الطلبَ كلَّهُ بدلَ أن يقولَ لصاحبِهِ «رمزٌ غيرُ صحيح».
            if (!IsValidSecret(base32Secret)) return false;

            var expected = Encoding.ASCII.GetBytes(code);
            try
            {
                for (var delta = -skew; delta <= skew; delta++)
                {
                    var step = currentStep + delta;
                    if (step < 0) continue;

                    var candidate = Encoding.ASCII.GetBytes(Generate(base32Secret, step, code.Length));
                    var ok = CryptographicOperations.FixedTimeEquals(candidate, expected);
                    CryptographicOperations.ZeroMemory(candidate);
                    if (!ok) continue;

                    matchedStep = step;
                    return true;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(expected);
            }

            return false;
        }

        /// <summary>
        /// الرمزُ ستةُ أرقامَ فقط. المسافاتُ تُقبلُ لأنَّ الجوالَ يكتبُ «123 456»، وحروفٌ
        /// أو أرقامٌ أقلُّ تُرفَضُ لا تُصحَّح: تخمينُ «ربما أرادَ 1234» ليسَ من عملِ باب.
        /// </summary>
        public static bool TryNormalizeCode(string rawCode, out string code)
        {
            code = null;
            var text = (rawCode ?? string.Empty).Replace(" ", "").Replace("-", "");
            if (text.Length != Digits) return false;
            foreach (var c in text)
                if (c < '0' || c > '9') return false;
            code = text;
            return true;
        }

        /// <summary>
        /// رابطُ otpauth يعرضُهُ التطبيقُ QR. السرُّ فيهِ نصٌّ — وهوَ يُرسَلُ لصاحبِ
        /// الحسابِ وحدَهُ في شاشةِ التفعيل، ولا يكتُبُهُ النظامُ في سجلٍّ ولا في جوابٍ آخر.
        /// </summary>
        public static string ProvisioningUri(string issuer, string accountName, string base32Secret,
            string algorithm = "SHA1")
        {
            var label = Uri.EscapeDataString($"{issuer}:{accountName}");
            return $"otpauth://totp/{label}" +
                   $"?secret={base32Secret}" +
                   $"&issuer={Uri.EscapeDataString(issuer)}" +
                   $"&algorithm={algorithm}" +
                   $"&digits={Digits}" +
                   $"&period={PeriodSeconds}";
        }

        private static string Generate(string base32Secret, long step, int digits)
        {
            var key = DecodeBase32(base32Secret);
            Span<byte> counter = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(counter, step);

            var mac = HMACSHA1.HashData(key, counter);
            var offset = mac[^1] & 0x0F;
            var binary = ((mac[offset] & 0x7F) << 24)
                         | ((mac[offset + 1] & 0xFF) << 16)
                         | ((mac[offset + 2] & 0xFF) << 8)
                         | (mac[offset + 3] & 0xFF);

            var modulo = digits >= 0 && digits < TenPow.Length ? TenPow[digits] : (int)Math.Pow(10, digits);
            return (binary % modulo).ToString().PadLeft(digits, '0');
        }
    }
}
