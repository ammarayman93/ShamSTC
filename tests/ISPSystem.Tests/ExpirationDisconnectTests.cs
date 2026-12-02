using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// قطعُ الجلسة الحيّة عند الانتهاء كان سؤالاً بنصفين: نصفٌ في radcheck يُسري عند أول
/// إعادة اتصال، ونصفٌ — الحزمةُ إلى الراوتر — لا يُرسله إلا إنسانٌ من شاشة التحكم.
/// هذه الاختبارات تُثبت البابَ الجديد وحدودَه: لا حزمةَ بابه مطفأ، وممرّره هو جهازُ
/// العميلِ لا جهازُ أولِ راوترٍ يردّ.
/// </summary>
public class ExpirationDisconnectTests
{
    private static bool GateValue(ExpirationService service) =>
        (bool)typeof(ExpirationService)
            .GetField("_disconnectOnExpiry", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(service)!;

    private static ExpirationService ServiceWith(params (string Key, string Value)[] settings)
    {
        var values = new Dictionary<string, string?>();
        foreach (var (key, value) in settings) values[key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var factory = new ServiceCollection().BuildServiceProvider().CreateScope().ServiceProvider
            .GetRequiredService<IServiceScopeFactory>();
        return new ExpirationService(factory, configuration, NullLogger<ExpirationService>.Instance);
    }

    [Fact]
    public void DisconnectOnExpiry_IsOffByDefault_AndOnlyABrainSwitchTurnsItOn()
    {
        // المفتاحُ غيرُ موجود = لا حزمةَ إلى الراوتر إطلاقاً؛ لا يُفترض بالمدير أن
        // يقرأ السطرَ ليعرف أن قطعه للمشتركين ما زال عند أول إعادة اتصال.
        Assert.False(GateValue(ServiceWith()));
        Assert.False(GateValue(ServiceWith(("Scheduling:Enabled", "true"))));
        Assert.True(GateValue(ServiceWith(("Scheduling:DisconnectOnExpiry", "true"))));
    }

    [Fact]
    public async Task CoaGateOff_SendsNoDisconnectPacket()
    {
        // البابُ مطفأٌ أو لا تحكّمَ في الأجهزة: المُمرِّرُ نفسُه null، فالحلبةُ لا تسأل
        // أحداً أن يفصل. هذا هو الفرقُ بين «مطفوءٌ فعلاً» و«مطفوءٌ في الملف فقط».
        var sent = new List<string>();
        Func<string, int?, Task> disconnect = (user, _) =>
        {
            sent.Add(user);
            return Task.CompletedTask;
        };

        Assert.Null(ExpirationService.CoaDispatcher(false, disconnect));
        Assert.Null(ExpirationService.CoaDispatcher(true, null));
        Assert.NotNull(ExpirationService.CoaDispatcher(true, disconnect));

        await ExpirationService.KillLiveSessionsAsync(
            new Client { Username = "client-1", MikroTikServerId = 7 },
            "client-1", mikroTik: null,
            coaDisconnect: ExpirationService.CoaDispatcher(false, disconnect),
            logger: NullLogger.Instance);

        Assert.Empty(sent);
    }

    [Fact]
    public async Task CoaGateOn_DisconnectsThisClientsDeviceNotTheFirstRouterAnswering()
    {
        // الجلسةُ الحيّة على برجٍ بعينه؛ من مرّر الجهازَ خطأً فصلَ اسمَ مستخدمٍ
        // على راوتر لا يعرفه، وبقيت الجلسةُ قائمةً حيث هي.
        var calls = new List<(string User, int? Device)>();
        await ExpirationService.KillLiveSessionsAsync(
            new Client { Username = "client-9", MikroTikServerId = 4 },
            "client-9", mikroTik: null,
            coaDisconnect: (user, device) => { calls.Add((user, device)); return Task.CompletedTask; },
            logger: NullLogger.Instance);

        Assert.Equal(("client-9", (int?)4), Assert.Single(calls));
    }

    [Fact]
    public async Task CoaGateOnWithoutDeviceId_StillAsksForTheDefaultRouter()
    {
        var calls = new List<(string User, int? Device)>();
        await ExpirationService.KillLiveSessionsAsync(
            new Client { Username = "client-5", MikroTikServerId = null },
            "client-5", mikroTik: null,
            coaDisconnect: (user, device) => { calls.Add((user, device)); return Task.CompletedTask; },
            logger: NullLogger.Instance);

        Assert.Equal(("client-5", (int?)null), Assert.Single(calls));
    }

    [Fact]
    public async Task SilentCoAPeer_NeverCancelsTheExpiryOfThatSubscriber()
    {
        // الراوترُ الصامتُ أو السرُّ الخاطئ ليسا عطلَ اشتراك: الحلبةُ تُكمل مَن
        // بعدها، والرفضُ في radcheck مكتوبٌ قبل الحزمة أصلاً.
        var exception = await Record.ExceptionAsync(() => ExpirationService.KillLiveSessionsAsync(
            new Client { Username = "client-2" },
            "client-2", mikroTik: null,
            coaDisconnect: (_, _) => Task.FromException(new InvalidOperationException("لا رد على CoA")),
            logger: NullLogger.Instance));

        Assert.Null(exception);
    }
}
