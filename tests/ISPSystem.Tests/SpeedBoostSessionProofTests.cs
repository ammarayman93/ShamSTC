using System.Collections.Generic;
using System.Linq;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// رفعُ السرعةِ المدفوعُ كانَ كتابةً في radreply وحدها: المشترِكُ يدفعُ ولا يجدُ
/// سرعةً جديدةً حتى يُعادَ الاتصالَ، والرفعُ المنتهيُ يرجعُ في الرقعةِ ويبقى سارياً
/// على السلكِ. هذهِ الاختباراتُ تسمّي ما يراهُ الموظفُ بعدَ البيعِ والإلغاءِ، وتُثبتُ
/// أنَّ بابَ القطعِ التلقائيِّ مطفوءٌ افتراضياً كما في فصلِ المنتهينَ.
/// </summary>
public class SpeedBoostSessionProofTests
{
    private const string User = "client-7";
    private const string OldRate = "20M/20M";
    private const string NewRate = "50M/50M";

    private static bool GateValue(SpeedBoostService service) =>
        (bool)typeof(SpeedBoostService)
            .GetField("_kickSessionOnExpiry", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(service)!;

    [Fact]
    public void RateSentence_WithNoRouterChannel_SaysNothingWasRead()
    {
        // لا MikroTik ولا DeviceControl في هذا النشرُ: لم تُقرَأْ قائمةٌ ولا خرجَتْ
        // حزمةٌ. لو قيلَ «None» لكانتِ الشاشةُ تَعِدُ بأنَّ لا جلسةَ للمشتَرِكِ.
        var unknown = SpeedBoostService.RateSentence(User, NewRate, OldRate,
            applyNow: true, PppSessionState.Unknown);
        Has("لم تُقرَأْ قائمةُ الجلساتِ", unknown);
        Hasnt(OldRate, unknown);
        Hasnt(SuccessClaim, unknown);

        var untouched = SpeedBoostService.RateSentence(User, NewRate, OldRate,
            applyNow: false, PppSessionState.Unknown);
        Has("لم تُقطَعْ جلسةٌ", untouched);
        Has(OldRate, untouched);
    }

    [Fact]
    public void RateSentence_NamesTheRateActuallyRunning_WhenTheSessionSurvived()
    {
        var survived = SpeedBoostService.RateSentence(User, NewRate, OldRate,
            applyNow: true, PppSessionState.Survived);

        // الجملةُ تجمعُ الرقمينِ: ما كُتِبَ في RADIUS وما يجري على السلكِ فعلاً.
        Has(NewRate, survived);
        Has(OldRate, survived);
        Has("باقية", survived);
        Hasnt("فُصلتِ", survived);
        Hasnt(SuccessClaim, survived);
    }

    [Fact]
    public void RateSentence_PromisesTheNewCeiling_OnlyWhenTheSessionWasDropped()
    {
        var dropped = SpeedBoostService.RateSentence(User, NewRate, OldRate,
            applyNow: true, PppSessionState.Dropped);
        Has("فُصلتِ الجلسةُ", dropped);
        Hasnt(OldRate, dropped);

        var outside = SpeedBoostService.RateSentence(User, NewRate, OldRate,
            applyNow: true, PppSessionState.None);
        Has("لا جلسةَ", outside);
        Has("أولُ اتصالٍ", outside);
    }

    [Fact]
    public void BoostDto_CarriesTheSessionState_OrAdmitsItWasNotAsked()
    {
        var asked = SpeedBoostService.ToDto(new SpeedBoost
        {
            Id = 1,
            ClientId = 2,
            Username = User,
            FromRate = OldRate,
            ToRate = NewRate,
            Status = "Active"
        }, PppSessionState.Survived);
        Assert.Equal("Survived", Property(asked, "sessionState"));

        var unread = SpeedBoostService.ToDto(new SpeedBoost
        {
            Id = 1,
            ClientId = 2,
            Username = User,
            FromRate = OldRate,
            ToRate = NewRate,
            Status = "Active"
        });
        // null = لم تُسألْ قائمةُ الجلساتِ في هذهِ القراءةِ؛ ليستْ «لا جلسةَ».
        Assert.Null(Property(unread, "sessionState"));
    }

    [Fact]
    public void KickSessionOnExpiry_IsOffByDefault_AndOnlyAManagerSwitchTurnsItOn()
    {
        // الرجوعُ التلقائيُّ للحدِّ لا يقطَعُ اتصالاً حيّاً إلا إذا فتحَ المديرُ البابَ:
        // لا يقطَعُ نبضٌ من نبضاتِ الجدولةِ مشتركاً في منتصفِ تحميلِهِ بغيرِ إذنٍ.
        Assert.False(GateValue(ServiceWith()));
        Assert.False(GateValue(ServiceWith(("Scheduling:DisconnectOnExpiry", "true"))));
        Assert.True(GateValue(ServiceWith(("SpeedBoost:KickSessionOnExpiry", "true"))));
    }

    private static SpeedBoostService ServiceWith(params (string Key, string Value)[] settings)
    {
        var values = new Dictionary<string, string?>();
        foreach (var (key, value) in settings) values[key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        // لا قاعدةَ ولا خدماتِ هنا: البابُ يُقرَأُ في الباني وحدَهُ، والاختبارُ يسألُ
        // عن القيمةِ التي استقرَّتْ في الحقلِ لا عن كتابةٍ في ملفٍّ.
        return new SpeedBoostService(null!, null!, null!, null!, null!, configuration);
    }

    private static object? Property(object dto, string name)
        => dto.GetType().GetProperty(name)!.GetValue(dto);

    // ثوابتُ مقصودٌ بها حرفُها: الحركاتُ جزءٌ من النصِّ، والمقارنةُ الثقافيّةُ تُسقِطُها
    // فتَنفي «قائمة» عن «قائمةٍ» كذباً في الأداةِ لا في الشاشةِ (انظرْ MikroTikSessionProofTests).
    private const string SuccessClaim = "تمَّ";

    private static void Has(string needle, string haystack)
        => Assert.True(haystack.Contains(needle, System.StringComparison.Ordinal),
            $"غيابُ {Codepoints(needle)} عن {Codepoints(haystack)}");

    private static void Hasnt(string needle, string haystack)
        => Assert.False(haystack.Contains(needle, System.StringComparison.Ordinal),
            $"حضورُ {Codepoints(needle)} في {Codepoints(haystack)}");

    private static string Codepoints(string value)
        => string.Join(" ", value.Select(c => ((int)c).ToString("X4")));
}
