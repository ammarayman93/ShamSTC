using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Controllers;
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
            Assert.DoesNotContain("secret", call[1]);
            Assert.DoesNotContain("password", call[1]);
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

    [Fact]
    public void ConfigurationRequiresAdministrator()
    {
        var method = typeof(MikroTikDevicesController).GetMethod("Configuration")!;
        Assert.Contains(method.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>(), a => a.Roles == "Admin");
    }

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
