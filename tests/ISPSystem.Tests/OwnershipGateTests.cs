using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// حارسُ الملكيةِ محكومٌ كالذي قبلَهُ (#423): قيمتُهُ فيما لا يمرُّ عبرَهُ لا فيما يمرُّ.
/// كلُّ حالةٍ هنا قياسٌ على الورقةِ وحدَها، لأنَّ الطبقةَ الخاليةَ من القاعدةِ لا تفتحُ
/// منفذاً ولا تلمسُ خادماً: البرهانُ الحيُّ يُجرَّبُ في طبقةِ القاعدةِ وعندَ إقامةِ Sandboxِ.
/// </summary>
// المجموعةُ «IsolationGuard» لم تُعرَّفْ بـ«CollectionDefinition» قطُّ، فكانتْ قرناً اسميًّا
// بينَ هذا الصنفِ و«IsolationGuardTests» لا أكثرَ؛ نُقلَ القرنُ إلى المجموعةِ المعرَّفةِ التي
// يسكنُها ذلكَ الصنفُ: تسلسلُ الحارسينِ باقٍ، وعزلُ متغيّرِ البيئةِ واجبٌ.
[Collection(EnvGlobalCollection.Name)]
public sealed class OwnershipGateTests
{
    private const string WrittenMarker = "shamstc_qa_owner_2ec827e47a6c4088";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ProofGap_RefusesAnAbsentOwnerMarker(string? ownerDb)
    {
        var gap = IsolatedMySqlGuard.OwnershipProofGap(ownerDb, "3318", 3318);
        OrdinalText.Has(IsolatedMySqlGuard.OwnerDbEnvVar, gap);
    }

    [Theory]
    [InlineData("isp")]
    [InlineData("shamstc_legacy_snap")]
    [InlineData("shamstc_qa_owner_")]
    [InlineData("shamstc_qa_owner_ZZZZZZZZ")]
    [InlineData("shamstc_qa_owner_1234567")]
    [InlineData("shamstc_qa_owner_1234567890abcdef1234567890abcdef12")]
    [InlineData("other_tree_owner_deadbeef")]
    public void ProofGap_RefusesAnyMarkerNameThisHarnessWouldNeverWrite(string ownerDb)
    {
        var gap = IsolatedMySqlGuard.OwnershipProofGap(ownerDb, "3318", 3318);
        OrdinalText.Has(IsolatedMySqlGuard.OwnerDbEnvVar, gap);
        OrdinalText.Has("لا تطابقُ الشكلَ", gap);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("99")]
    [InlineData("70000")]
    public void ProofGap_RefusesAPortThatIsNotAPort(string? portText)
    {
        var gap = IsolatedMySqlGuard.OwnershipProofGap(WrittenMarker, portText, 3318);
        OrdinalText.Has(IsolatedMySqlGuard.PortEnvVar, gap);
    }

    [Fact]
    public void ProofGap_RefusesADsnWhosePortDisagreesWithTheProvedPort()
    {
        var gap = IsolatedMySqlGuard.OwnershipProofGap(WrittenMarker, "3318", 3306);
        OrdinalText.Has(IsolatedMySqlGuard.PortEnvVar, gap);
        OrdinalText.Has("3318", gap);
        OrdinalText.Has("3306", gap);
    }

    [Theory]
    [InlineData("shamstc_qa_owner_deadbeef")]
    [InlineData(WrittenMarker)]
    [InlineData("shamstc_qa_owner_1234567890abcdef1234567890abcdef")]
    public void ProofGap_AcceptsACoherentMarkerAndPort(string ownerDb)
    {
        Assert.Null(IsolatedMySqlGuard.OwnershipProofGap(ownerDb, "3318", 3318));
    }

    [Fact]
    public void RequireServer_RefusesAnUnprovedLoopbackDsnBeforeTouchingASocket()
    {
        var previous = Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar);
        try
        {
            // منفذٌ لا يسمعُ عليهِ أحدٌ قصداً: لو بلغَ الحارسُ الشبكةَ لكانَ الرفضُ من
            // موصلِ MySQL لا منهُ، فلا يسمّي متغيّرَيِ البرهانِ ولا يتركُ برهاناً يثبتُ أنَّ
            // الورقةَ فُحصتْ قبلَ أن يُفتَحَ اتصالٌ.
            Environment.SetEnvironmentVariable(IsolatedMySqlGuard.EnvVar,
                "Server=127.0.0.1;Port=9;Uid=root;Pwd=;Database=shamstc_owner_gate_probe");
            var refused = Assert.Throws<InvalidOperationException>(IsolatedMySqlGuard.RequireServer);
            var namesTheGate = OrdinalText.In(IsolatedMySqlGuard.OwnerDbEnvVar, refused.Message)
                || OrdinalText.In(IsolatedMySqlGuard.PortEnvVar, refused.Message);
            Assert.True(namesTheGate,
                "الرفضُ لم يسمِّ أحدَ متغيّريِ البرهانِ: [" + refused.Message + "]");
            OrdinalText.Lacks("Unable to connect", refused.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable(IsolatedMySqlGuard.EnvVar, previous);
        }
    }

    [Theory]
    [InlineData("Server=10.200.0.3;Port=3306;Uid=root;Pwd=x")]
    [InlineData("Server=shamstc.tech;Port=3306;Uid=root;Pwd=x")]
    public void LoopbackRefusalStillComesBeforeTheOwnershipPaper(string dsn)
    {
        var previous = Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar);
        try
        {
            Environment.SetEnvironmentVariable(IsolatedMySqlGuard.EnvVar, dsn);
            var refused = Assert.Throws<InvalidOperationException>(IsolatedMySqlGuard.RequireServer);
            OrdinalText.Has("ليس حلقةً راجعةً", refused.Message);
            OrdinalText.Lacks(IsolatedMySqlGuard.OwnerDbEnvVar, refused.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable(IsolatedMySqlGuard.EnvVar, previous);
        }
    }
}
