#nullable enable
using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace BackupCryptoTool;

/// <summary>
/// أداةٌ مستقلةٌ لفك تشفير نسخ SHAMBAK1 المشفّرة.
/// لا تعتمد على ISPSystem — تنفع حين يكون الباكند ميتاً أو الحاوية بلا SDK.
///
/// الاستخدام:
///   SHAMBAK1_PASS=كلمة_المرور dotnet run -- decrypt ملف.enc ملف.sql
///   SHAMBAK1_PASSFILE=/مسار/للملف dotnet run -- decrypt ملف.enc ملف.sql
///   dotnet run -- info ملف.enc
/// </summary>
public static class Program
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("SHAMBAK1");
    private const byte Version = 1;
    private const byte FlagGzip = 1;
    private const int MinIterations = 100_000;
    private const int MaxIterations = 1_000_000;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 8 + 1 + 1 + 4 + SaltSize;

    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("الاستخدام:");
            Console.Error.WriteLine("  decrypt <ملف.enc> <ملف.sql>  — فك تشفير + فك ضغط");
            Console.Error.WriteLine("  info <ملف.enc>              — عرض رأس الملف فقط");
            Console.Error.WriteLine();
            Console.Error.WriteLine("كلمة المرور: SHAMBAK1_PASS أو SHAMBAK1_PASSFILE=<مسار>");
            return 1;
        }

        try
        {
            return args[0] switch
            {
                "decrypt" => Decrypt(args),
                "info" => Info(args),
                _ => UnknownCommand(args[0])
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"خطأ: {ex.Message}");
            return 1;
        }
    }

    private static int Decrypt(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("الاستخدام: decrypt <ملف.enc> <ملف.sql>");
            return 1;
        }
        var encPath = args[1];
        var outPath = args[2];
        var passphrase = ReadPassphrase();

        if (!File.Exists(encPath))
            throw new FileNotFoundException($"الملف المشفّر غير موجود: {encPath}");

        Console.Error.WriteLine($"فك تشفير {encPath} → {outPath} ...");
        DecryptFile(encPath, outPath, passphrase);

        var size = new FileInfo(outPath).Length;
        Console.Error.WriteLine($"تم: {size:N0} بايت");
        return 0;
    }

    private static int Info(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("الاستخدام: info <ملف.enc>");
            return 1;
        }
        var encPath = args[1];
        using var fs = new FileStream(encPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var header = new byte[HeaderSize];
        if (fs.Read(header) < HeaderSize)
            throw new InvalidDataException("رأس قصير — ليس ملف SHAMBAK1.");

        for (var i = 0; i < Magic.Length; i++)
            if (header[i] != Magic[i])
                throw new InvalidDataException("ليس ملف SHAMBAK1 (السحرية لا تتطابق).");

        var version = header[Magic.Length];
        var flags = header[Magic.Length + 1];
        var iterations = BitConverter.ToUInt32(header, Magic.Length + 2);
        var salt = header[(Magic.Length + 6)..];

        Console.WriteLine($"الصيغة:    SHAMBAK1 v{version}");
        Console.WriteLine($"الأعلام:    {flags} ({((flags & FlagGzip) != 0 ? "gzip" : "بدون ضغط")})");
        Console.WriteLine($"التكرارات: {iterations:N0}");
        Console.WriteLine($"Salt:      {Convert.ToHexString(salt).ToLowerInvariant()}");
        Console.WriteLine($"حجم الملف: {fs.Length:N0} بايت");

        var frameCount = 0;
        long totalCipherBytes = 0;
        while (true)
        {
            var lenBuf = new byte[4];
            var read = fs.Read(lenBuf);
            if (read < 4) break;
            var len = BitConverter.ToUInt32(lenBuf, 0);
            if (len == 0) break;
            frameCount++;
            totalCipherBytes += len - TagSize;
            fs.Seek(len + NonceSize, SeekOrigin.Current);
        }
        Console.WriteLine($"الإطارات:  {frameCount}");
        Console.WriteLine($"plaintext: ~{totalCipherBytes:N0} بايت (قبل فك الضغط)");
        return 0;
    }

    private static int UnknownCommand(string cmd)
    {
        Console.Error.WriteLine($"أمر غير معروف: {cmd}");
        return 1;
    }

    private static void DecryptFile(string sourcePath, string destPath, string passphrase)
    {
        using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var header = ReadHeader(fs);
        var salt = header[(Magic.Length + 6)..];
        var iterations = (int)Math.Clamp(BitConverter.ToUInt32(header, Magic.Length + 2),
            MinIterations, MaxIterations);
        var flags = header[Magic.Length + 1];
        if ((flags & ~FlagGzip) != 0)
            throw new InvalidDataException($"أعلام غير مدعومة: {flags}.");
        var isGzip = (flags & FlagGzip) != 0;

        var tempPath = isGzip ? Path.GetTempFileName() : destPath;
        var key = DeriveKey(passphrase, salt, iterations);
        try
        {
            using (var outFs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                DecryptStream(fs, outFs, header, key);
            }

            if (isGzip)
            {
                using var gzFs = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var gz = new GZipStream(gzFs, CompressionMode.Decompress);
                using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
                gz.CopyTo(dst);
            }
        }
        finally
        {
            Array.Clear(key);
            if (isGzip && File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static void DecryptStream(FileStream src, FileStream dest, byte[] header, byte[] key)
    {
        uint frame = 0;
        while (true)
        {
            var lenBytes = new byte[4];
            if (ReadExact(src, lenBytes) == null)
                throw new InvalidDataException("ملف مبتور: لا إطار نهاية.");

            var len = BitConverter.ToUInt32(lenBytes, 0);
            if (len == 0)
            {
                if (frame == 0)
                    throw new InvalidDataException("لا إطار واحد مُوثَّق: ملف فارغ أو مُجهَّز.");
                return;
            }

            var nonce = new byte[NonceSize];
            if (ReadExact(src, nonce) == null)
                throw new InvalidDataException("ملف مبتور داخل إطار.");
            var payload = new byte[len];
            if (ReadExact(src, payload) == null)
                throw new InvalidDataException("ملف مبتور داخل إطار.");

            var plain = new byte[len - TagSize];
            using var aes = new AesGcm(key, TagSize);
            try
            {
                aes.Decrypt(nonce, payload.AsSpan(0, (int)len - TagSize),
                    payload.AsSpan((int)len - TagSize, TagSize), plain, BuildAad(header, frame));
            }
            catch (CryptographicException)
            {
                throw new CryptographicException(
                    "فشل التحقق: كلمة مرور خاطئة أو ملف تالف/مُعدَّل.");
            }

            dest.Write(plain);
            frame++;
        }
    }

    private static byte[] BuildAad(byte[] header, uint frame)
    {
        var aad = new byte[header.Length + 4];
        Buffer.BlockCopy(header, 0, aad, 0, header.Length);
        Buffer.BlockCopy(BitConverter.GetBytes(frame), 0, aad, header.Length, 4);
        return aad;
    }

    private static byte[] ReadHeader(FileStream fs)
    {
        var header = new byte[HeaderSize];
        if (ReadExact(fs, header) == null)
            throw new InvalidDataException("رأس قصير — ليس ملف SHAMBAK1.");
        for (var i = 0; i < Magic.Length; i++)
            if (header[i] != Magic[i])
                throw new InvalidDataException("ليس ملف SHAMBAK1.");
        if (header[Magic.Length] != Version)
            throw new InvalidDataException($"إصدار {header[Magic.Length]} غير مدعوم.");
        return header;
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations)
    {
        Console.Error.WriteLine($"اشتقاق المفتاح: PBKDF2-SHA256, {iterations:N0} تكرار ...");
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase), salt, iterations, HashAlgorithmName.SHA256, 32);
    }

    private static string ReadPassphrase()
    {
        var pass = Environment.GetEnvironmentVariable("SHAMBAK1_PASS");
        if (!string.IsNullOrEmpty(pass)) return pass;

        var passFile = Environment.GetEnvironmentVariable("SHAMBAK1_PASSFILE");
        if (!string.IsNullOrEmpty(passFile))
        {
            if (!File.Exists(passFile))
                throw new FileNotFoundException($"ملف كلمة المرور غير موجود: {passFile}");
            foreach (var line in File.ReadAllLines(passFile))
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 0) return trimmed;
            }
            throw new InvalidDataException($"ملف كلمة المرور فارغ: {passFile}");
        }

        throw new InvalidOperationException(
            "كلمة المرور غير متاحة. حدّد SHAMBAK1_PASS أو SHAMBAK1_PASSFILE.");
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
}
