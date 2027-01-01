using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// مجموعةٌ واحدةٌ لكلِ اختبارٍ يلمسُ بيئةَ العمليةِ العامّةِ (SHAMSTC_TEST_MYSQL ورمزَ
/// التحليلاتِ). البيئةُ حالةٌ عامةٌ لا حالةٌ للاختبارِ نفسِهِ، والمجموعاتُ هنا تتوازي
/// افتراضًا، فقيمةٌ مؤقتةٌ في اختبارٍ تصلُ إلى اختبارٍ آخرَ لا يمتُّ إليهِ بصلةٍ:
/// الحارسُ يرفضُ مضيفًا لا وجودَ لهُ في الأمرِ، والاتصالُ ينتهي بانتهاءِ وقتٍ لا بسببِ
/// قاعدةِ البياناتِ. التعطيلُ خاصٌّ بهذهِ المجموعةِ حتى لا يمسَّ سرعةَ سواها.
/// </summary>
[CollectionDefinition(EnvGlobalCollection.Name, DisableParallelization = true)]
public sealed class EnvGlobalCollection
{
    public const string Name = "env-global";
}
