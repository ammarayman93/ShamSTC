using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// صيغةُ SHAMBAK1 تحملُ ترويسةً يكتبُها الكاتِبُ ويقرؤُها كلُّ من يملكُ الملف، وأيُّ
/// حقلٍ فيها يُقرأُ بلا حارسٍ يصيرُ بوابة: علمٌ مجهولٌ يُخرِجُ بياناتٍ خطأً على أنَّها
/// نسخةٌ سليمة، وملفٌ بلا إطارٍ موثَّقٍ واحدٍ كان «نسخةً ناجحةً» فارغة، وترويسةٌ تزعمُ
/// تكراراً واحداً تُسهِّلُ كسرَ كلمةِ المرور. هذه الإثباتُ تبني الملفاتَ بيدٍ على مستوى
/// الإطاراتِ لا على مستوى الواجهة، لأنَّ ما يُختبَرُ هنا هو السلوكُ عندَ ملفٍ مُعدَّل.
/// لا نُسختْ في أيِّ منها بياناتُ إنتاجٍ: كلُّ النصِّ اصطناعيٌّ في مجلدٍ مؤقت.
/// </summary>
public sealed class BackupCryptoIntegrityTests : IDisposable
{
    private const int HeaderLength = 8 + 1 + 1 + 4 + 16;   // magic | version | flags | iterations | salt
    private const int NonceLength = 12;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"shamstc_cryptointeg_{Guid.NewGuid():N}");
    private const string Passphrase = " اختبار-اصطناعي-لا-يُنشر";

    public BackupCryptoIntegrityTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* مجلدٌ مؤقت */ }
    }

    private string WritePlain(int megaBytes)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.sql");
        var bytes = RandomNumberGenerator.GetBytes(megaBytes * 1024 * 1024);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private async Task<string> EncryptAsync(int megaBytes = 3)
    {
        var plain = WritePlain(megaBytes);
        var enc = Path.Combine(_dir, Path.GetFileName(plain) + ".gz.enc");
        await BackupCrypto.EncryptFileAsync(plain, enc, Passphrase);
        return enc;
    }

    private string TempCopy(string source)
    {
        var copy = Path.Combine(_dir, $"{Guid.NewGuid():N}.enc");
        File.Copy(source, copy);
        return copy;
    }

    /// <summary>
    /// الإطارُ على القرصِ: طولٌ (4) ثم nonce (12) ثم النصُّ المشفَّرُ وفي آخرِهِ tag.
    /// البناءُ اليدويُّ يحتاجُ الحدودَ حرفيّاً، لا وصفاً يُقرأُ من التعليق.
    /// </summary>
    private static (byte[] Header, System.Collections.Generic.List<byte[]> Frames) Split(byte[] file)
    {
        var header = new byte[HeaderLength];
        Array.Copy(file, 0, header, 0, HeaderLength);
        var frames = new System.Collections.Generic.List<byte[]>();
        var at = HeaderLength;
        while (at + 4 <= file.Length)
        {
            var len = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at, 4));
            if (len == 0) break;
            var frame = new byte[4 + NonceLength + len];
            Array.Copy(file, at, frame, 0, frame.Length);
            frames.Add(frame);
            at += frame.Length;
        }
        return (header, frames);
    }

    [Fact]
    public async Task RoundTrip_ReturnsExactlyTheWrittenBytes()
    {
        var plain = WritePlain(1);
        var wanted = File.ReadAllBytes(plain);
        var enc = Path.Combine(_dir, "rt.sql.gz.enc");
        await BackupCrypto.EncryptFileAsync(plain, enc, Passphrase);

        var back = Path.Combine(_dir, "out.sql");
        await BackupCrypto.DecryptFileAsync(enc, back, Passphrase);
        Assert.Equal(wanted, File.ReadAllBytes(back));
    }

    [Fact]
    public async Task EmptyPassphrase_IsRefusedBeforeAnyWork()
    {
        var plain = WritePlain(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BackupCrypto.EncryptFileAsync(plain, Path.Combine(_dir, "nope.enc"), ""));
    }

    /// <summary>
    /// تغييرُ حرفٍ واحدٍ في النصِّ المشفَّرِ يجبُ أن يُسقطَ القراءةَ كلَّها: إنْ مرَّ
    /// التعديلُ فقد ضاعَ معنى AES-GCM وباتَ ملفُ Drive قابلًا للتزويرِ بصمت.
    /// </summary>
    [Fact]
    public async Task FlippedByteInsideCiphertext_FailsAuthentication()
    {
        var enc = await EncryptAsync();
        var file = File.ReadAllBytes(enc);
        file[HeaderLength + 4 + 12 + 8] ^= 0xFF;
        var tampered = TempCopy(enc);
        File.WriteAllBytes(tampered, file);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            BackupCrypto.DecryptFileAsync(tampered, Path.Combine(_dir, "x.sql"), Passphrase));
    }

    /// <summary>
    /// ترويسةٌ صحيحةٌ + إطارُ نهايةٍ فقط = ملفٌ «مكتملٌ» بلا نسخةٍ فيه. قبلَ الحارسِ كان
    /// هذا يُقرَأُ نسخةً مشفّرةً فارغةً ويُسجَّلُ نجاح، وهو أضيقُ أبوابِ الفقدان: لا خطأ،
    /// ولا شيءٌ يُستعاد.
    /// </summary>
    [Fact]
    public async Task HeaderWithOnlyAnEndFrame_IsRefused()
    {
        var enc = await EncryptAsync(1);
        var (header, _) = Split(File.ReadAllBytes(enc));
        var empty = new byte[header.Length + 4];
        Array.Copy(header, empty, header.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(empty.AsSpan(header.Length, 4), 0u);
        var forged = TempCopy(enc);
        File.WriteAllBytes(forged, empty);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            BackupCrypto.DecryptFileAsync(forged, Path.Combine(_dir, "y.sql"), Passphrase));
        OrdinalText.Has("لا تحمل إطاراً موثَّقاً واحداً", ex.Message, "الرفضُ يسمّي العلة");
    }

    /// <summary>
    /// علمٌ غيرُ معروفٍ يعني أنَّ كاتِبَ الملفِ يفهمُ صيغةً لا نفهمُها. قراءتُهُ كأنَّه
    /// gzip تُخرِجُ نصاً مشوَّهاً بلا كلمةِ خطأٍ واحدة، فيُستعادُ جدولٌ محطَّمٌ على أنه سليم.
    /// </summary>
    [Fact]
    public async Task UnsupportedFlag_IsNamedNotIgnored()
    {
        var enc = await EncryptAsync(1);
        var file = File.ReadAllBytes(enc);
        file[9] = 0x02;                       // byte بعد magic وversion
        var forged = TempCopy(enc);
        File.WriteAllBytes(forged, file);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            BackupCrypto.DecryptFileAsync(forged, Path.Combine(_dir, "z.sql"), Passphrase));
        OrdinalText.Has("أعلامُ النسخة المشفّرة غيرُ مدعومة", ex.Message, "الرفضُ يسمّي الأعلام");
    }

    /// <summary>
    /// التكراراتُ تُقرَأُ من الترويسةِ ومن يملكُ الملفَ يملكُ الترويسة: بلا سقفٍ وأرضيةٍ
    /// يخفضُ مُزوِّرٌ الملفُ إلى تكرارٍ واحدٍ ليسهلَ ما بعدَه. الحارسُ يحصرُ العددَ فلا
    /// يهبطُ الكلفةُ ولا تُقرأُ النسخةُ أصلاً (المفتاحُ المشتقُّ لا يطابق).
    /// </summary>
    [Fact]
    public async Task ForgedLowIterations_CannotCheapenTheDerivation()
    {
        var enc = await EncryptAsync(1);
        var file = File.ReadAllBytes(enc);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(10, 4), 1u);
        var forged = TempCopy(enc);
        File.WriteAllBytes(forged, file);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            BackupCrypto.DecryptFileAsync(forged, Path.Combine(_dir, "w.sql"), Passphrase));
    }

    /// <summary>
    /// إطارٌ أخيرٌ مبتورٌ = نسخةٌ مقطوعةٌ من منتصفِها. الاستعادةُ الصامتةُ لنصفِ قاعدةٍ
    /// أخطرُ من الفشلِ المعلن، لأنَّ المشغّلَ يرى تاريخَ نسخةٍ حديثاً.
    /// </summary>
    [Fact]
    public async Task TruncatedLastFrame_IsDetected()
    {
        var enc = await EncryptAsync();
        var file = File.ReadAllBytes(enc);
        var cut = new byte[file.Length - 20];      // يُبقي طولَ الإطارِ ويبتُرُ نصَّه وtag
        Array.Copy(file, cut, cut.Length);
        var broken = TempCopy(enc);
        File.WriteAllBytes(broken, cut);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            BackupCrypto.DecryptFileAsync(broken, Path.Combine(_dir, "v.sql"), Passphrase));
    }

    /// <summary>
    /// AAD يربطُ رقمَ الإطارِ بالترويسة: نقلُ إطارٍ من ملفٍ إلى آخر — أو إعادةُ ترتيبِهِ
    /// داخلَ الملفِ نفسِه — يجبُ أن يسقطَ عندَ التحقق، وإلا صارتِ القطعُ الجاهزةُ تُركَّبُ
    /// من نسخٍ مختلفةٍ لتزويرِ سجلٍّ قديم.
    /// </summary>
    [Fact]
    public async Task SplicedFrameFromAnotherBackup_FailsTheBinding()
    {
        var a = File.ReadAllBytes(await EncryptAsync());
        var b = File.ReadAllBytes(await EncryptAsync());
        var (headerA, framesA) = Split(a);
        var (_, framesB) = Split(b);
        Assert.True(framesA.Count >= 2 && framesB.Count >= 2,
            "ملفُ الاختبارِ لم يُنتجْ إطاراتٍ كافية: framesA=" + framesA.Count + " framesB=" + framesB.Count);

        var built = new MemoryStream();
        built.Write(headerA, 0, headerA.Length);
        built.Write(framesA[0], 0, framesA[0].Length);
        built.Write(framesB[framesB.Count - 1], 0, framesB[framesB.Count - 1].Length);
        built.Write(BitConverter.GetBytes(0u), 0, 4);
        var spliced = Path.Combine(_dir, "spliced.enc");
        File.WriteAllBytes(spliced, built.ToArray());

        await Assert.ThrowsAnyAsync<Exception>(() =>
            BackupCrypto.DecryptFileAsync(spliced, Path.Combine(_dir, "u.sql"), Passphrase));
    }

    /// <summary>
    /// إعادةُ ترتيبِ إطارَي الملفِ نفسِه: الطولُ نفسُه والإطاراتُ نفسُها، الترتيبُ مختلف.
    /// بلا ربطٍ برقمِ الإطارِ تُقْبَلُ، ومعَهُ تسقطُ الشهادة.
    /// </summary>
    [Fact]
    public async Task ReorderedFramesOfTheSameFile_AreRefused()
    {
        var enc = await EncryptAsync();
        var (header, frames) = Split(File.ReadAllBytes(enc));
        Assert.True(frames.Count >= 2, "لم تحصل على إطارين لإعادة الترتيب");

        var built = new MemoryStream();
        built.Write(header, 0, header.Length);
        built.Write(frames[1], 0, frames[1].Length);
        built.Write(frames[0], 0, frames[0].Length);
        for (var i = 2; i < frames.Count; i++) built.Write(frames[i], 0, frames[i].Length);
        built.Write(BitConverter.GetBytes(0u), 0, 4);
        var shuffled = Path.Combine(_dir, "shuffled.enc");
        File.WriteAllBytes(shuffled, built.ToArray());

        await Assert.ThrowsAnyAsync<Exception>(() =>
            BackupCrypto.DecryptFileAsync(shuffled, Path.Combine(_dir, "t.sql"), Passphrase));
    }
}
