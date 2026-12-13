using System;
using ISPSystem.Helpers;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// مفتاحُ بوابةِ البصمات هو البابُ الوحيدُ لآلةٍ لا تملكُ توكنَ موظف. ثلاثُ حالاتٍ
/// تكسرُه إن لم تُثبَّت: مفتاحٌ غيرُ مضبوطٍ يبقى باباً مفتوحاً بمقارنةِ فراغٍ بفراغ،
/// مفتاحٌ قصيرٌ يخمَّن بسرعة، ومقارنةٌ عاديةٌ تُفشي بطولِ الردِّ ما لا تُفشيه بالقيمة.
/// </summary>
public sealed class HrIngestAuthTests
{
    private static readonly string Strong = new('k', 48);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("short-key")]
    public void UnconfiguredOrShortKeyIsClosed(string? configured)
    {
        Assert.False(HrIngestAuth.IsConfigured(configured));
        Assert.False(HrIngestAuth.Matches(configured, Strong));
    }

    [Fact]
    public void MatchingKeyPasses()
    {
        Assert.True(HrIngestAuth.IsConfigured(Strong));
        Assert.True(HrIngestAuth.Matches(Strong, Strong));
        Assert.True(HrIngestAuth.Matches($"  {Strong}  ", Strong));
    }

    [Fact]
    public void WrongOrMissingKeyFails()
    {
        Assert.False(HrIngestAuth.Matches(Strong, null));
        Assert.False(HrIngestAuth.Matches(Strong, ""));
        Assert.False(HrIngestAuth.Matches(Strong, new string('k', 47)));
        Assert.False(HrIngestAuth.Matches(Strong, new string('j', 48)));
        Assert.False(HrIngestAuth.Matches(Strong, Strong + "x"));
    }

    [Fact]
    public void HeaderNameIsTheOneThePullerSends()
    {
        Assert.Equal("X-Hr-Ingest-Key", HrIngestAuth.HeaderName);
        Assert.Equal(32, HrIngestAuth.MinimumLength);
    }
}
