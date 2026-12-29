using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace ISPSystem.Tests;

public class RouterConfigurationTests
{
    [Fact]
    public async Task OnlyAllowlistedReadCommandsAndFieldsAreReturned()
    {
        var calls = new List<string[]>();
        var result = await MikroTikService.ReadConfigurationAsync(words =>
        {
            calls.Add(words);
            return Task.FromResult(new List<Dictionary<string, string>>
            {
                new() { ["name"] = "راوتر القياس", ["secret"] = "hidden", ["password"] = "hidden", ["on-up"] = "hidden", ["address"] = "10.9.0.1" }
            });
        }, CancellationToken.None);
        Assert.Equal(MikroTikService.ConfigurationSections.Length, calls.Count);
        Assert.All(calls, call =>
        {
            Assert.EndsWith("/print", call[0]);
            Assert.StartsWith("=.proplist=", call[1]);
            Assert.Equal(2, call.Length);
            OrdinalText.Lacks("secret", call[1]);
            OrdinalText.Lacks("password", call[1]);
        });
        Assert.All(result.Sections.SelectMany(s => s.Rows), row =>
        {
            Assert.False(row.ContainsKey("secret"));
            Assert.False(row.ContainsKey("password"));
            Assert.False(row.ContainsKey("on-up"));
        });
        Assert.Equal("راوتر القياس", result.Sections.Single(s => s.Key == "identity").Rows[0]["name"]);
        Assert.NotEqual(default, result.ReadAt);
    }

    [Fact]
    public async Task UnsupportedSectionIsVisibleAndDoesNotHideOtherSections()
    {
        var result = await MikroTikService.ReadConfigurationAsync(words =>
            Task.FromResult(words[0] == "/ip/hotspot/profile/print"
                ? null!
                : new List<Dictionary<string, string>>()), CancellationToken.None);
        Assert.NotNull(result.Sections.Single(s => s.Key == "hotspot").Error);
        Assert.Null(result.Sections.Single(s => s.Key == "dns").Error);
    }

    [Fact]
    public async Task LargeSectionsAreMarkedAsTruncated()
    {
        var result = await MikroTikService.ReadConfigurationAsync(_ => Task.FromResult(
            Enumerable.Range(0, 501).Select(i => new Dictionary<string, string> { ["name"] = i.ToString() }).ToList()), CancellationToken.None);
        Assert.All(result.Sections, s => { Assert.True(s.Truncated); Assert.Equal(500, s.Rows.Count); });
    }

    [Fact]
    public async Task CancellationPreventsRouterCommands()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MikroTikService.ReadConfigurationAsync(
            _ => throw new Exception("لا يجوز إرسال أمر"), cts.Token));
    }

    [Fact]
    public async Task UnsupportedWireResponseIsDrainedBeforeReadingTheNextSection()
    {
        using var stream = new System.IO.MemoryStream();
        await RouterOsWire.WriteSentenceAsync(stream, new[] { "!trap", "=message=غير متاح" }, CancellationToken.None);
        await RouterOsWire.WriteSentenceAsync(stream, new[] { "!done" }, CancellationToken.None);
        await RouterOsWire.WriteSentenceAsync(stream, new[] { "!re", "=name=ether4" }, CancellationToken.None);
        await RouterOsWire.WriteSentenceAsync(stream, new[] { "!done" }, CancellationToken.None);
        stream.Position = 0;
        Assert.Null(await MikroTikService.ReadConfigurationResponseAsync(stream, CancellationToken.None));
        var next = await MikroTikService.ReadConfigurationResponseAsync(stream, CancellationToken.None);
        Assert.Equal("ether4", Assert.Single(next)["name"]);
        Assert.Equal(stream.Length, stream.Position);
    }

    [Fact]
    public async Task FatalWireResponseCannotLookLikeAnEmptySection()
    {
        using var stream = new System.IO.MemoryStream();
        await RouterOsWire.WriteSentenceAsync(stream, new[] { "!fatal" }, CancellationToken.None);
        stream.Position = 0;
        await Assert.ThrowsAsync<System.IO.IOException>(() =>
            MikroTikService.ReadConfigurationResponseAsync(stream, CancellationToken.None));
    }

    /// <summary>
    /// البابُ للإدارةِ وحدَها — والقياسُ على الرمزِ لا على نصِّ الدورِ (م٢ من #422):
    /// سطرُ «Admin» كانَ يُغلِقُ البابَ على يدٍ واحدةٍ، و«mikrotik.device.config.view»
    /// يُغلِقُهُ على اليدِ نفسِها لأنَّهُ لا يُمنَحُ لأيِّ قالبٍ والإدارةُ تتجاوزُ. فالضمانُ
    /// ثلاثيٌّ: الرمزُ على البابِ، ولا قائمةَ أدوارٍ تُزيّنُ البابَ، ولا قالبَ يملِكُ الرمزَ.
    /// </summary>
    [Fact]
    public void ConfigurationRequiresAdministrator()
    {
        var method = typeof(MikroTikDevicesController).GetMethod("Configuration")!;
        var gates = GateCodesOf(method);

        Assert.Equal(new[] { "mikrotik.device.config.view" }, gates);

        Assert.DoesNotContain(CustomAttributeData.GetCustomAttributes(method)
            .Where(a => a.AttributeType == typeof(AuthorizeAttribute))
            .SelectMany(a => a.NamedArguments
                .Where(n => n.MemberName == nameof(AuthorizeAttribute.Roles))
                .Select(n => (string?) n.TypedValue.Value)),
            roles => !string.IsNullOrEmpty(roles));

        Assert.DoesNotContain("mikrotik.device.config.view",
            RoleListRatchetTests.SeedGrants().Values.SelectMany(codes => codes), StringComparer.Ordinal);
    }

    /// <summary>رموزُ «HasPermission» على الفعلِ بترتيبِها في السمةِ، من نسخةِ البناءِ لا من نصِّ الملفِ.</summary>
    private static List<string> GateCodesOf(MemberInfo member) =>
        CustomAttributeData.GetCustomAttributes(member)
            .Where(a => a.AttributeType == typeof(HasPermissionAttribute))
            .SelectMany(a => a.ConstructorArguments)
            .SelectMany(arg => arg.Value is ReadOnlyCollection<CustomAttributeTypedArgument> list
                ? list.Select(i => (string) i.Value!)
                : new[] { (string) arg.Value! })
            .ToList();

    [Fact]
    public void NeighborsKeepBoardPlatformAndActualInterfaceSeparate()
    {
        var neighbor = MikroTikService.ParseNeighbor(new Dictionary<string, string>
        {
            ["platform"] = "MikroTik", ["board"] = "LHG 5", ["interface"] = "ether4", ["name"] = "wrong",
            ["address"] = "10.1.2.3", ["mac-address"] = "aa:bb:cc:dd:ee:01"
        });
        Assert.Equal("LHG 5", neighbor.Model);
        Assert.Equal("MikroTik", neighbor.Platform);
        Assert.Equal("ether4", neighbor.Interface);
        Assert.Equal("AA:BB:CC:DD:EE:01", neighbor.MacAddress);
    }
}
