using System;
using System.IO;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «رُفعتْ إلى Drive» جملةٌ يجبُ أن تُثبَتَ بمحتوى الوجهةِ لا باسمٍ ظهرَ في سردٍ: الحجمُ
/// وحدهُ يقرّ لملفٍ مبتورٍ أو لبصمةِ رفعٍ قديمة، ومن ينامُ على هذه الطمأنينةِ لا يجدُ
/// شيئاً حينَ يحتاجُ الاستعادة. الدالةُ المقاسةُ هنا هي حكمُ الخطِّ الحقيقي
/// (EncryptedBackupService.OffsiteVerdict) على مخرَجِ rclone lsjson حرفيّاً، لأنَّ
/// إثباتَ الطريقِ كاملٍ يحتاجُ حسابَ صاحبِ النظامِ ومتصفّحَه — وهذا ليس ذلك الإثبات.
/// </summary>
public sealed class BackupOffsiteProofTests
{
    private const string LocalMd5 = "9a0364b9e99bb480dd25e1f0284c8555";
    private const long LocalSize = 4096;

    [Fact]
    public void SizeAndMd5Agree_IsTheOnlyGreen()
    {
        var json = $@"[{{""Name"":""backup_20261218_101112_ab12cd34.sql.gz.enc"",""Size"":{LocalSize},""Md5"":""{LocalMd5}""}}]";
        var (ok, error) = EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5);

        Assert.True(ok);
        Assert.Null(error);
    }

    /// <summary>Bصمةٌ كبيرةُ الحروفٍ من rclone تُقرأُ كما هي: الاختلافُ في الكتابةِ ليس اختلافاً في المحتوى.</summary>
    [Fact]
    public void UppercaseRemoteHash_StillMatches()
    {
        var json = $@"[{{""Name"":""x"",""Size"":{LocalSize},""Md5"":""{LocalMd5.ToUpperInvariant()}""}}]";
        Assert.True(EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5).Ok);
    }

    /// <summary>
    /// الملفُ ظهرَ بحجمٍ غيرِ حجمِنا: نصفُ دفعةٍ أو ملفٌ قديمٌ بنفسِ الاسم. الأحمرُ هنا
    /// واجب، لأنَّ الأخضرَ يعني أنَّ في Drive نسختَك وليس بطولِ نسختك.
    /// </summary>
    [Fact]
    public void SizeMismatch_IsRefusedAndBothNumbersAreNamed()
    {
        var json = $@"[{{""Name"":""x"",""Size"":2048,""Md5"":""{LocalMd5}""}}]";
        var (ok, error) = EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5);

        Assert.False(ok);
        OrdinalText.Has("2048", error, "حجم الوجهة مذكور");
        OrdinalText.Has("4096", error, "الحجم المحلي مذكور");
    }

    /// <summary>
    /// حقلُ Md5 غابَ أو فرغ: rclone قديمٌ أو الوجهةُ لا تحسبُ البصمة. الحجمُ المطابقُ لا
    /// يُثبتُ المحتوى، فالحكمُ «غيرُ موثَّقٍ» لا «ناجحٌ» — هذه هي النقطةُ التي كان فيها
    /// الرفعُ يُعلَّمُ نجاحاً بلا قراءةِ بايتٍ واحد.
    /// </summary>
    [Theory]
    [InlineData(@"[{""Name"":""x"",""Size"":4096}]")]
    [InlineData(@"[{""Name"":""x"",""Size"":4096,""Md5"":null}]")]
    [InlineData(@"[{""Name"":""x"",""Size"":4096,""Md5"":""  ""}]")]
    public void MissingOrBlankHash_IsNotProof(string json)
    {
        var (ok, error) = EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5);

        Assert.False(ok);
        OrdinalText.Has("بلا بصمةٍ تُقرأ", error, "العلة مسمّاة");
    }

    [Fact]
    public void HashMismatch_NamesBothHashes()
    {
        var json = $@"[{{""Name"":""x"",""Size"":{LocalSize},""Md5"":""00000000000000000000000000000000""}}]";
        var (ok, error) = EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5);

        Assert.False(ok);
        OrdinalText.Has("00000000000000000000000000000000", error, "بصمة الوجهة مذكورة");
        OrdinalText.Has(LocalMd5, error, "البصمة المحلية مذكورة");
    }

    /// <summary>الوجهةُ لا تعرضُ شيئاً بعدَ الرفعِ = الرفعُ لم يقع، ولا يُتركُ النجاحُ معلقاً.</summary>
    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("rclone: nothing here")]
    public void EmptyOrUnreadableListing_IsRefused(string json)
    {
        var (ok, error) = EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5);

        Assert.False(ok);
        Assert.NotNull(error);
    }

    /// <summary>
    /// ترويسةٌ زائفةٌ بحجمٍ ناقصٍ مع بصمةٍ صحيحة: البصمةُ تُقارَنُ بعدَ الحجمِ فلا ينجو
    /// ملفٌ مبتورٌ لأنه يحملُ hash النسخةِ الأصلية.
    /// </summary>
    [Fact]
    public void RightHashWrongSize_StillFails()
    {
        var json = $@"[{{""Name"":""x"",""Size"":1,""Md5"":""{LocalMd5}""}}]";
        Assert.False(EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5).Ok);
    }

    // ── #278: الشكلُ الذي تخرجُ بهِ rclone حقّاً ──────────────────────────────

    /// <summary>
    /// `--hash` يضعُ البصمةَ في `Hashes.md5`، لا في `Md5`. ما قيسَ على الإنتاجِ أنَّ الرايةَ
    /// القديمةَ (`--md5`) مرفوضةٌ أصلاً في rclone 1.76.1، فكلُّ نسخةٍ كانتْ تُعلَّمُ
    /// «غيرَ موثَّقةٍ» وإنْ كانتْ سليمةً — والحارسُ هنا يقرأُ JSON حرفيّاً لا وصفاً له.
    /// </summary>
    [Fact]
    public void HashesObjectMd5_IsTheLiveShapeAndPasses()
    {
        var json = $@"[{{""Name"":""x"",""Size"":{LocalSize},""MimeType"":""application/octet-stream"",""Hashes"":{{""md5"":""{LocalMd5}""}}}}]";
        var (ok, error) = EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5);

        Assert.True(ok);
        Assert.Null(error);
    }

    /// <summary>
    /// وجهةٌ أو إصدارٌ لا يعرِضُ md5 داخلَ Hashes لكنْ لهُ الحقلُ القديمُ: الفالباكُ يُبقي
    /// نسخةً موثَّقةً خضراءَ، فالحكمُ على البصمةِ لا على مكانِ كتابتِها.
    /// </summary>
    [Fact]
    public void HashesWithoutMd5_FallsBackToTheLegacyField()
    {
        var json = $@"[{{""Name"":""x"",""Size"":{LocalSize},""Hashes"":{{""quickXorHash"":""AAAAAAAAAAAAAAAAAAAAAAAAAAA""}},""Md5"":""{LocalMd5}""}}]";
        Assert.True(EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5).Ok);
    }

    /// <summary>
    /// الفالباكُ لا يخترعُ بصمةً: Hashes موجودٌ و md5 فارغٌ، والحقلُ القديمُ غائبٌ —
    /// الحجمُ المطابقُ وحدهُ لا يُعلَّمُ الرفعَ موثَّقاً.
    /// </summary>
    [Theory]
    [InlineData(@"[{""Name"":""x"",""Size"":4096,""Hashes"":{""md5"":""""}}]")]
    [InlineData(@"[{""Name"":""x"",""Size"":4096,""Hashes"":{""md5"":""   ""}}]")]
    [InlineData(@"[{""Name"":""x"",""Size"":4096,""Hashes"":{}}]")]
    [InlineData(@"[{""Name"":""x"",""Size"":4096,""Hashes"":null}]")]
    public void HashesFieldPresentButUnreadable_IsStillNotProof(string json)
    {
        var (ok, error) = EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5);

        Assert.False(ok);
        OrdinalText.Has("بلا بصمةٍ تُقرأ", error, "العلة مسمّاة");
    }

    /// <summary>
    /// الحقلانِ معاً مختلفانِ: `Hashes.md5` هو ما طلبَتهُ الرايةُ فهو المرجعُ، والحكمُ
    /// يُسمّيهِ. لو قُرِئَ القديمُ أولاً لكانَ رفعٌ ناقصٌ أخضرَ بسطرِ ترويسةٍ ميّت.
    /// </summary>
    [Fact]
    public void BothFieldsPresent_HashesWinsAndMismatchIsNamed()
    {
        var json = $@"[{{""Name"":""x"",""Size"":{LocalSize},""Hashes"":{{""md5"":""00000000000000000000000000000000""}},""Md5"":""{LocalMd5}""}}]";
        var (ok, error) = EncryptedBackupService.OffsiteVerdict(json, LocalSize, LocalMd5);

        Assert.False(ok);
        OrdinalText.Has("00000000000000000000000000000000", error, "بصمة Hashes هي المقروءة");
    }

    /// <summary>
    /// الرايةُ نفسها جزءٌ من العقدِ: البصمةُ التي لا تُطلَبُ لا تُعطى، وسطرٌ واحدٌ في
    /// الشيفرةِ هو الفارقُ بينَ «نسخةٌ موثَّقةٌ» و«503 كلَّ يومٍ». الحارسُ يقرؤُهُ لأنَّ
    /// لا اختبارَ وحدةٍ يرى ما ترفَعُهُ rclone على الوجهةِ الحيّةِ.
    /// </summary>
    [Fact]
    public void OffsiteProofAsksForHashesNotForTheFlagRcloneDoesNotKnow()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "Services", "EncryptedBackupService.cs"));
        Assert.Contains(@"""lsjson"", ""--files-only"", ""--hash"", target", source, StringComparison.Ordinal);
        Assert.Contains(@"""lsjson"", ""--files-only"", target", source, StringComparison.Ordinal);
        Assert.DoesNotContain("--md5", source, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبار.");
        return directory!.FullName;
    }
}
