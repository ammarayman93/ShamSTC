using System;
using System.Collections.Generic;
using System.Linq;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

public class RadioInventoryUnitTests
{
    [Theory]
    [InlineData("10.5.4.9", "10.5.4.9", true)]
    [InlineData("10.5.4.9", "10.5.4.10", false)]
    [InlineData("10.5.4.0/24", "10.5.4.200", true)]
    [InlineData("10.5.4.0/24", "10.5.5.1", false)]
    [InlineData("10.5.4.0/25", "10.5.4.200", false)]
    [InlineData("10.5.4.0/25", "10.5.4.100", true)]
    [InlineData("10.5.4.1-10.5.4.50", "10.5.4.50", true)]
    [InlineData("10.5.4.1-10.5.4.50", "10.5.4.51", false)]
    [InlineData("10.5.4.", "10.5.4.77", true)]
    [InlineData("10.5.4.", "10.5.5.7", false)]
    [InlineData("10.0.0.0/8", "not-an-ip", false)]
    [InlineData("10.0.0.0/8", "", false)]
    public void IpRangePredicateMatchesAddressesWithoutGuessing(string spec, string ip, bool expected)
    {
        Assert.Equal(expected, RadioControlService.IpRangePredicate(spec)(ip));
    }

    [Theory]
    [InlineData("10.0.0.0/33")]
    [InlineData("10.0.0.0/abc")]
    [InlineData("10.0.0.9-10.0.0.1")]
    [InlineData("10.0.0.1-نص")]
    [InlineData("ليس-عنوانا")]
    [InlineData("999.1.1.1")]
    public void IpRangePredicateRejectsMalformedSpecsLoudly(string spec)
    {
        var ex = Assert.Throws<Exception>(() => RadioControlService.IpRangePredicate(spec));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Fact]
    public void EmptyIpRangeMatchesEverything()
    {
        var matches = RadioControlService.IpRangePredicate("   ");
        Assert.True(matches("10.5.4.1"));
        Assert.True(matches(""));
    }
}
