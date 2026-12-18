#nullable enable
using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ISPSystem.Services
{
    /// <summary>
    /// صيغة ملف النسخة المشفّرة (SHAMBAK1):
    ///
    ///   magic "SHAMBAK1" (8) | version (1) | flags (1) | iterations (u32 LE) | salt (16)
    ///   ثم إطارات: length (u32 LE) | nonce (12) | ciphertext + tag (16)
    ///   إطار بطول 0 ينهي الملف، وإطار أخير ناقص = نسخة مبتورة.
    ///
    /// المفاتيح: PBKDF2-SHA256 من كلمة المرور مع salt عشوائي لكل ملف (310 ألف تكرار).
    /// كل إطار يُشفّر بـ AES-256-GCM و الـ AAD يربط رقم الإطار برأس الملف، فلا يمكن
    /// إعادة ترتيب الإطارات أو نقل كتلة من ملف إلى ملف آخر دون أن يفشل التحقق.
    /// المحتوى الداخل مضغوط gzip (flag=1) لأن نص mysqldump ينكمش لأقل من الربع.
    /// </summary>
    public static class BackupCrypto
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("SHAMBAK1");
        private const byte Version = 1;
        private const byte FlagGzip = 1;
        private const int Iterations = 310_000;
        // عددُ التكرارات يُقرَأ من ترويسةِ الملف، ومن يَملِك الملفَ يَملِك الترويسة:
        // بلا سقفٍ وأرضيةٍ يخفضُ ملفٌ مُزوَّرٌ الكلفةَ إلى تكرارٍ واحدٍ ليسهلَ ما بعده،
        // أو يرفعُها إلى أربعةِ ملياراتٍ فتقفُ المعاملةُ عند فكِّ التشفير. الملفاتُ
        // الحقيقيةُ كلُّها على 310 ألفاً، فلا يمسّ هذا الحصرُ نسخةً كُتبتْ قط.
        private const int MinIterations = 100_000;
        private const int MaxIterations = 1_000_000;
        private const int SaltSize = 16;
        private const int NonceSize = 12;
        private const int TagSize = 16;
        private const int ChunkSize = 1 << 20;

        public static string EncryptedFileName(string plainPath)
        {
            return Path.GetFileName(plainPath) + ".gz.enc";
        }

        public static async Task EncryptFileAsync(
            string sourcePath, string destPath, string passphrase, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(passphrase))
                throw new InvalidOperationException("كلمة مرور تشفير النسخ فارغة.");
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("ملف النسخة غير موجود", sourcePath);

            var salt = RandomNumberGenerator.GetBytes(SaltSize);
            var tempGz = BackupTempFiles.Create("crypto", ".gz");
            await CompressFileAsync(sourcePath, tempGz, ct);

            var key = DeriveKey(passphrase, salt, Iterations);
            try
            {
                var header = BuildHeader(salt, Iterations, FlagGzip);
                await using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await fs.WriteAsync(header.AsMemory(), ct);
                    await EncryptStreamAsync(tempGz, fs, header, key, ct);
                    // إطار النهاية بطول صريح 0 — هو الوحيد الذي لا يحمل tag
                    await fs.WriteAsync(BitConverter.GetBytes(0u).AsMemory(), ct);
                }
            }
            finally
            {
                key.AsSpan().Clear();
                TryDelete(tempGz);
            }
        }

        public static async Task DecryptFileAsync(
            string sourcePath, string destPath, string passphrase, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(passphrase))
                throw new InvalidOperationException("كلمة مرور فك تشفير النسخ فارغة.");

            using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var header = ReadHeader(fs);
            var salt = header[(Magic.Length + 6)..];
            var iterations = (int)Math.Clamp(BitConverter.ToUInt32(header, Magic.Length + 2),
                MinIterations, MaxIterations);
            var flags = header[Magic.Length + 1];
            // لا علمَ مدعومَ غيرَ gzip: علمٌ مجهولٌ يعني أنَّ كاتِبَ الملفِ يفهمُ صيغةً
            // لا نعرفُها، وقراءتُهُ كأنَّها معروفةٌ تُخرجُ بياناتٍ خطأً بلا كلمةِ خطأٍ واحدة.
            if ((flags & ~FlagGzip) != 0)
                throw new InvalidDataException($"أعلامُ النسخة المشفّرة غيرُ مدعومة: {flags}.");
            var isGzip = (flags & FlagGzip) != 0;

            var plainTarget = isGzip
                ? BackupTempFiles.Create("crypto", ".gz")
                : destPath;

            var key = DeriveKey(passphrase, salt, iterations);
            try
            {
                await using (var outFs = new FileStream(plainTarget, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await DecryptStreamAsync(fs, outFs, header, key, ct);
                }

                if (isGzip)
                {
                    await using var gzFs = new FileStream(plainTarget, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var gz = new GZipStream(gzFs, CompressionMode.Decompress);
                    await using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    await gz.CopyToAsync(dst, ct);
                }
            }
            finally
            {
                key.AsSpan().Clear();
                if (isGzip) TryDelete(plainTarget);
            }
        }

        private static async Task EncryptStreamAsync(
            string gzPath, FileStream dest, byte[] header, byte[] key, CancellationToken ct)
        {
            await using var src = new FileStream(gzPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[ChunkSize];
            uint frame = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var read = await ReadFullAsync(src, buffer, ct);
                if (read == 0) break;
                await WriteFrameAsync(dest, header, key, buffer.AsMemory(0, read), frame, ct);
                frame++;
                if (read < ChunkSize) break;
            }
        }

        private static async Task DecryptStreamAsync(
            FileStream src, FileStream dest, byte[] header, byte[] key, CancellationToken ct)
        {
            uint frame = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var lenBytes = new byte[4];
                if (await ReadExactAsync(src, lenBytes, ct) == null)
                    throw new InvalidDataException("النسخة المشفّرة مبتورة: لم يوجد إطار نهاية.");

                var len = BitConverter.ToUInt32(lenBytes, 0);
                if (len == 0)
                {
                    // إطارُ النهايةِ غيرُ موثَّقٍ (لا nonce ولا tag)، فوجودُهُ وحدهُ
                    // لا يثبتُ شيئاً: ملفٌ برأسٍ صحيحٍ ونهايةٍ صفريةٍ كان يُفتحُ بجوابٍ
                    // ناجحٍ وملفٍّ فارغٍ حتى بكلمةِ مرورٍ خاطئة — لأنَّ أياً من الإطاراتِ
                    // لم يُتحققَ منه. نسخةٌ حقيقيةٌ فيها إطارٌ واحدٌ على الأقلِّ (ضغطُ
                    // ملفٍّ فارغٍ ينتجُ رأسَ gzip، لا صفرَ بايتٍ)، فالبلاهُ دليلُ تلفٍ.
                    if (frame == 0)
                        throw new InvalidDataException(
                            "النسخة المشفّرة لا تحمل إطاراً موثَّقاً واحداً: ملفٌ فارغٌ أو مُجهَّزٌ لا يُقبل.");
                    // إطار النهاية: لا يجوز أن يليه أي بايت
                    var extra = new byte[1];
                    if (await ReadExactAsync(src, extra, ct) != null)
                        throw new InvalidDataException("بيانات زائدة بعد نهاية النسخة المشفّرة.");
                    return;
                }
                if (len > ChunkSize * 2L + 64)
                    throw new InvalidDataException("حجم إطار غير منطقي داخل النسخة المشفّرة — الملف تالف.");

                var nonce = new byte[NonceSize];
                if (await ReadExactAsync(src, nonce, ct) == null)
                    throw new InvalidDataException("النسخة المشفّرة مبتورة داخل إطار.");
                var payload = new byte[len];
                if (await ReadExactAsync(src, payload, ct) == null)
                    throw new InvalidDataException("النسخة المشفّرة مبتورة داخل إطار.");

                var plain = new byte[len - TagSize];
                using var aes = new AesGcm(key, TagSize);
                try
                {
                    aes.Decrypt(nonce, payload.AsSpan(0, (int)len - TagSize),
                        payload.AsSpan((int)len - TagSize, TagSize), plain, Aad(header, frame));
                }
                catch (CryptographicException)
                {
                    throw new CryptographicException(
                        "فشل التحقق من النسخة المشفّرة: كلمة مرور خاطئة أو ملف تالف/مُعدَّل.");
                }

                await dest.WriteAsync(plain.AsMemory(), ct);
                frame++;
            }
        }

        private static async Task WriteFrameAsync(
            FileStream dest, byte[] header, byte[] key, ReadOnlyMemory<byte> plain, uint frame, CancellationToken ct)
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var cipher = new byte[plain.Length];
            var tag = new byte[TagSize];
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plain.Span, cipher, tag, Aad(header, frame));

            var payload = new byte[cipher.Length + TagSize];
            Buffer.BlockCopy(cipher, 0, payload, 0, cipher.Length);
            Buffer.BlockCopy(tag, 0, payload, cipher.Length, TagSize);

            await dest.WriteAsync(BitConverter.GetBytes((uint)payload.Length).AsMemory(), ct);
            if (payload.Length > 0)
            {
                await dest.WriteAsync(nonce.AsMemory(), ct);
                await dest.WriteAsync(payload.AsMemory(), ct);
            }
        }

        private static byte[] Aad(byte[] header, uint frame)
        {
            var aad = new byte[header.Length + 4];
            Buffer.BlockCopy(header, 0, aad, 0, header.Length);
            Buffer.BlockCopy(BitConverter.GetBytes(frame), 0, aad, header.Length, 4);
            return aad;
        }

        private static byte[] BuildHeader(byte[] salt, int iterations, byte flags)
        {
            var header = new byte[Magic.Length + 1 + 1 + 4 + SaltSize];
            Buffer.BlockCopy(Magic, 0, header, 0, Magic.Length);
            header[Magic.Length] = Version;
            header[Magic.Length + 1] = flags;
            Buffer.BlockCopy(BitConverter.GetBytes((uint)iterations), 0, header, Magic.Length + 2, 4);
            Buffer.BlockCopy(salt, 0, header, Magic.Length + 6, SaltSize);
            return header;
        }

        private static byte[] ReadHeader(FileStream fs)
        {
            var header = new byte[Magic.Length + 1 + 1 + 4 + SaltSize];
            if (ReadExact(fs, header) == null)
                throw new InvalidDataException("الملف ليس نسخة مشفّرة بصيغة SHAMBAK1 (رأس قصير).");
            for (var i = 0; i < Magic.Length; i++)
                if (header[i] != Magic[i])
                    throw new InvalidDataException("الملف ليس نسخة مشفّرة بصيغة SHAMBAK1.");
            if (header[Magic.Length] != Version)
                throw new InvalidDataException($"إصدار صيغة النسخة {header[Magic.Length]} غير مدعوم.");
            return header;
        }

        private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations)
        {
            return Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(passphrase), salt, iterations, HashAlgorithmName.SHA256, 32);
        }

        public static async Task<string> Sha256FileAsync(string path, CancellationToken ct = default)
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sha = SHA256.Create();
            var hash = await sha.ComputeHashAsync(fs, ct);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static async Task CompressFileAsync(string source, string dest, CancellationToken ct)
        {
            await using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using var gzFs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            await using var gz = new GZipStream(gzFs, CompressionLevel.Optimal);
            await src.CopyToAsync(gz, ct);
        }

        private static async Task<int> ReadFullAsync(FileStream fs, byte[] buffer, CancellationToken ct)
        {
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await fs.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
                if (read == 0) break;
                total += read;
            }
            return total;
        }

        private static async Task<byte[]?> ReadExactAsync(FileStream fs, byte[] buffer, CancellationToken ct)
        {
            var read = await ReadFullAsync(fs, buffer, ct);
            return read == buffer.Length ? buffer : null;
        }

        private static byte[]? ReadExact(FileStream fs, byte[] buffer)
        {
            var read = 0;
            while (read < buffer.Length)
            {
                var n = fs.Read(buffer, read, buffer.Length - read);
                if (n == 0) break;
                read += n;
            }
            return read == buffer.Length ? buffer : null;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* ملف مؤقت */ }
        }
    }
}
