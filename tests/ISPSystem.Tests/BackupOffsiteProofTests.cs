using System;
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
}
