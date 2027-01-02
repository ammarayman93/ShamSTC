using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الحارسُ نفسُهُ محكومٌ لا مُسلَّمٌ بهِ: كلُّ حالةٍ هنا تُثبتُ الرفضَ، لأنَّ قيمةَ
/// الحاجزِ في ما لا يمرُّ عبرَهُ لا في ما يمرُّ.
/// الصنفانِ اللذانِ يبدّلانِ متغيّرَ البيئةِ مؤجَّلانِ في مجموعةٍ واحدةٍ لأنَّ xUnit
/// يُوازي بينَ المجموعاتِ: نافذةُ الإلغاءِ والاستعادةِ إن تقاطعتْ مع كتابةٍ حيّةٍ
/// أسقطتِ البوابةَ بسببٍ بيئيٍّ لا بسببِ الشيفرةِ.
/// و«IsolationGuard» التي سمّاها الفرعُ الآخرُ لم تكن مجموعةً معرَّفةً، بل قرناً بين هذا
/// الصنفِ و«OwnershipGateTests» فقط، فجرى نقلُ القرنيْنِ معًا إلى المجموعةِ المعرَّفةِ
/// هنا: بقاءُ الحارسينِ متسلسلينِ محفوظٌ، وعزلُ البيئةِ واجبٌ لا يُساوَمُ عليهِ.
/// </summary>
[Collection(EnvGlobalCollection.Name)]
public sealed class IsolationGuardTests
{
    [Fact]
    [Trait("Layer", "unit")]
    public void RequireServer_RefusesWhenTheVariableIsAbsent()
    {
        var previous = Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar);
        try
        {
            Environment.SetEnvironmentVariable(IsolatedMySqlGuard.EnvVar, null);
            var refused = Assert.Throws<InvalidOperationException>(IsolatedMySqlGuard.RequireServer);
            OrdinalText.Has(IsolatedMySqlGuard.EnvVar, refused.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable(IsolatedMySqlGuard.EnvVar, previous);
        }
    }

    [Theory]
    [Trait("Layer", "unit")]
    [InlineData("Server=10.200.0.3;Port=3306;Uid=root;Pwd=x")]
    [InlineData("Server=shamstc.tech;Port=3306;Uid=root;Pwd=x")]
    public void RequireServer_RefusesAnyHostOutsideTheLoopback(string dsn)
    {
        var previous = Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar);
        try
        {
            Environment.SetEnvironmentVariable(IsolatedMySqlGuard.EnvVar, dsn);
            var refused = Assert.Throws<InvalidOperationException>(IsolatedMySqlGuard.RequireServer);
            OrdinalText.Has("ليس حلقةً راجعةً", refused.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable(IsolatedMySqlGuard.EnvVar, previous);
        }
    }

    [Theory]
    [Trait("Layer", "unit")]
    [InlineData("isp")]
    [InlineData("radius")]
    [InlineData("mysql")]
    [InlineData("information_schema")]
    [InlineData("shamstc")]
    [InlineData("ShamSTC_Prod")]
    public void RequireDatabase_RefusesLiveAndSystemNames(string database)
    {
        var refused = Assert.Throws<InvalidOperationException>(
            () => IsolatedMySqlGuard.RequireDatabase(database));
        OrdinalText.Has("لا تُستعملُ قاعدةَ اختبارٍ", refused.Message);
    }

    [Theory]
    [Trait("Layer", "unit")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("payments_backup")]
    public void RequireDatabase_RefusesEmptyAndUnprefixedNames(string database)
    {
        Assert.Throws<InvalidOperationException>(() => IsolatedMySqlGuard.RequireDatabase(database));
    }

    [Fact]
    [Trait("Layer", "unit")]
    public void RequireDatabase_AcceptsTheThrowawayNamingConvention()
    {
        var name = $"shamstc_invoice_writer_{Guid.NewGuid():N}";
        Assert.Equal(name, IsolatedMySqlGuard.RequireDatabase(name));
    }

    [Fact]
    [Trait("Layer", "unit")]
    public void RequireDatabase_RefusesNamesMySqlWouldSilentlyTruncate()
    {
        var tooLong = "shamstc_" + new string('x', 60);
        var refused = Assert.Throws<InvalidOperationException>(
            () => IsolatedMySqlGuard.RequireDatabase(tooLong));
        OrdinalText.Has("أطولُ من", refused.Message);
    }
}
