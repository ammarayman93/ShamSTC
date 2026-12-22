using System;
using System.Collections.Generic;
using System.Linq;
using ISPSystem.Models;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// قراءةُ نصِّ «ranges» كما يكتبُهُ الراوترُ، ثم حكمُ اللوحةِ على كلِّ حزمةٍ قبلَ الكتابةِ.
/// الدوالُ خالصةٌ عمداً: البصمةُ هنا أنَّ «10.0.0.200-10.0.0.2» مرفوضٌ لا أنَّ نفقاً يعمل،
/// فلا معنى لأن يُدفعَ ثمنُ قاعدةِ بياناتٍ وعلبةٍ في اختبارِ حسابٍ.
/// </summary>
public sealed class IpamRouterPoolPlanTests
{
    private static IpamService.RouterSpan[] Spans(string text)
    {
        var (spans, error) = IpamService.ParseRouterRanges(text);
        Assert.Null(error);
        Assert.NotNull(spans);
        return spans.ToArray();
    }

    private static string Edge(IpamService.RouterSpan span)
        => $"{IpamService.FormatIp(span.First)}–{IpamService.FormatIp(span.Last)}";

    [Theory]
    [InlineData("10.10.0.2-10.10.0.100", 1, "10.10.0.2–10.10.0.100")]
    [InlineData(" 10.10.0.2 - 10.10.0.100 ", 1, "10.10.0.2–10.10.0.100")]
    [InlineData("<10.10.0.2-10.10.0.99>", 1, "10.10.0.2–10.10.0.99")]
    [InlineData("10.10.1.7", 1, "10.10.1.7–10.10.1.7")]
    [InlineData("10.10.0.0/24", 1, "10.10.0.0–10.10.0.255")]
    // متلاصقانِ بمقطعٍ واحدٍ: لا عنوانَ بينهما، فالفسخةُ هي الحقيقةُ لا تبسيطٌ.
    [InlineData("10.0.0.2-10.0.0.10,10.0.0.11-10.0.0.20", 1, "10.0.0.2–10.0.0.20")]
    [InlineData("10.0.0.2-10.0.0.10,10.0.0.5-10.0.0.20", 1, "10.0.0.2–10.0.0.20")]
    [InlineData("10.0.0.200-10.0.0.250,10.0.0.2-10.0.0.10", 2, "10.0.0.2–10.0.0.10")]
    [InlineData("10.8.0.2-10.8.0.10,10.8.0.50-10.8.0.60", 2, "10.8.0.2–10.8.0.10")]
    public void RouterRangesTextIsParsedIntoOrderedMergedSpans(
        string text, int expectedCount, string firstEdge)
    {
        var spans = Spans(text);
        Assert.Equal(expectedCount, spans.Length);
        Assert.Equal(firstEdge, Edge(spans[0]));
        if (spans.Length > 1)
            Assert.True(spans[0].Last < spans[1].First, "المقاطعُ يجبُ أن تبقى مرتَّبةً غيرَ متداخلةٍ");
    }

    [Theory]
    [InlineData("10.0.0.200-10.0.0.2")]      // مدىً معكوسٌ: تصحيحُهُ صمتاً يفتحُ مجمّعاً وسيعاً
    [InlineData("10.200-10.201")]            // ربعٌ مفقودٌ: «TryParse» تقبلُهُ وتقلبُهُ عنواناً آخرَ
    [InlineData("192.168.1.1.5")]
    [InlineData("2001:db8::1")]
    [InlineData("10.0.0.2-")]
    [InlineData("-10.0.0.2")]
    [InlineData("10.0.1.5/24")]               // ليس بدايةَ شبكةٍ — القناعُ يردُّهُ إلى 10.0.1.0/24
    [InlineData("10.0.0.0/33")]
    [InlineData("10.0.0.0/7")]               // القناعُ دونَ /8 مرفوضٌ في اللوحةِ كلِّها
    [InlineData("10.0.0.0/24-10.0.1.0")]     // CIDRٌ ومدًى في مقطعٍ واحدٍ
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(",")]
    public void UnusableRangesTextIsRefusedWithAReason(string text)
    {
        var (spans, error) = IpamService.ParseRouterRanges(text);
        Assert.Null(spans);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void NullRangesTextIsRefused()
    {
        var (spans, error) = IpamService.ParseRouterRanges(null);
        Assert.Null(spans);
        OrdinalText.Has("لا مدى", error);
    }

    [Theory]
    [InlineData("10.200", false)]
    [InlineData("10.20.0.1", true)]
    [InlineData("255.255.255.255", true)]
    [InlineData("256.1.1.1", false)]
    [InlineData("::1", false)]
    [InlineData(null, false)]
    public void OnlyDottedQuadruplesAreIpv4(string text, bool expected)
        => Assert.Equal(expected, IpamService.TryIpv4(text, out _));

    [Theory]
    [InlineData("10.0.0.2", "10.0.0.254", "10.0.0.0/24")]
    [InlineData("10.200.0.1", "10.200.31.254", "10.200.0.0/19")]
    [InlineData("100.64.0.2", "100.127.255.254", "100.64.0.0/10")]
    [InlineData("192.168.21.2", "192.168.21.254", "192.168.21.0/24")]
    [InlineData("172.16.5.0", "172.16.6.255", "172.16.4.0/22")]
    [InlineData("10.5.9.1", "10.5.9.1", "10.5.9.1/32")]
    [InlineData("10.0.0.0", "10.0.0.255", "10.0.0.0/24")]
    public void SmallestBlockIsTheTightestCidrThatHoldsTheWholeSpan(
        string first, string last, string expected)
    {
        IpamService.TryIpv4(first, out var f);
        IpamService.TryIpv4(last, out var l);
        var (network, prefix) = IpamService.SmallestBlock(f, l);
        Assert.Equal(expected, $"{IpamService.FormatIp(network)}/{prefix}");
    }

    private static IpPool Pool(int id, string name, string subnet, string start = null, string end = null) => new()
    {
        Id = id,
        Name = name,
        Subnet = subnet,
        RangeStart = start,
        RangeEnd = end,
        PoolType = "PPPoE",
        IsActive = true,
        CreatedAt = DateTime.Now
    };

    private static RouterIpPool Row(string name, string ranges, string comment = "") =>
        new() { Name = name, Ranges = ranges, Comment = comment };

    private static RouterPoolPlan PlanOf(List<RouterPoolPlan> plans, string name) =>
        plans.Single(p => p.Name == name);

    [Fact]
    public void FreshRouterPoolBecomesPoolWithClippedCapacity()
    {
        var plans = IpamService.PlanPools(new[] { Row("dhcp1", "192.168.21.2-192.168.21.254") }, new List<IpPool>());

        var plan = Assert.Single(plans);
        Assert.Equal(IpamService.PlanNew, plan.Status);
        Assert.Equal("192.168.21.0/24", plan.Subnet);
        Assert.Equal("192.168.21.2", plan.RangeStart);
        Assert.Equal("192.168.21.254", plan.RangeEnd);
        // البثُّ .255 والشبكةُ .0 خارجُ النافذةِ، والعنوانُ .1 ليس فيها أصلاً لأنَّ الراوترَ بدأَ من .2:
        // فالسعةُ عددُ ما بينَ .2 و.254 شملاً، أيْ 253، لا 252 ولا 254.
        Assert.Equal(253, plan.Capacity);
        Assert.Equal(1, plan.SpanCount);
        Assert.Null(plan.Reason);
    }

    [Fact]
    public void SpanThatIncludesNetworkAndBroadcastStillCountsOnlyHosts()
    {
        var plan = Assert.Single(IpamService.PlanPools(
            new[] { Row("wide", "10.9.0.0-10.9.0.255") }, new List<IpPool>()));

        Assert.Equal(IpamService.PlanNew, plan.Status);
        Assert.Equal("10.9.0.0", plan.RangeStart);   // نصُّ الراوترِ يبقى كما هو
        Assert.Equal("10.9.0.255", plan.RangeEnd);
        Assert.Equal(254, plan.Capacity);            // والنافذةُ تُقصُّ عندَ الكتابةِ
    }

    [Fact]
    public void SameNameIsDuplicateWhetherNumbersMatchOrNot()
    {
        var same = IpamService.PlanPools(
            new[] { Row("dhcp1", "192.168.21.2-192.168.21.254") },
            new List<IpPool> { Pool(9, "dhcp1", "192.168.21.0/24", "192.168.21.2", "192.168.21.254") });
        Assert.Equal(IpamService.PlanDuplicate, same[0].Status);
        Assert.Equal(9, same[0].ExistingPoolId);
        OrdinalText.Has("لا كتابةَ", same[0].Reason);

        var different = IpamService.PlanPools(
            new[] { Row("dhcp1", "10.10.9.2-10.10.9.254") },
            new List<IpPool> { Pool(11, "DHCP1", "192.168.22.0/24") });
        Assert.Equal(IpamService.PlanDuplicate, different[0].Status);
        OrdinalText.Has("الاسمُ محجوزٌ", different[0].Reason);
    }

    [Fact]
    public void OverlapIsMeasuredOnTheAllocationWindowNotTheCidr()
    {
        // مجمّعٌ مسجَّلٌ /24 كلُّها، وحزمةٌ أخرى لا تلامسُ عنواناً واحداً منها في نافذتِها.
        var free = IpamService.PlanPools(
            new[] { Row("upper", "10.30.0.2-10.30.0.60") },
            new List<IpPool> { Pool(3, "lower", "10.30.1.0/24", "10.30.1.2", "10.30.1.200") });
        Assert.Equal(IpamService.PlanNew, free[0].Status);

        var clash = IpamService.PlanPools(
            new[] { Row("dhcp1", "10.31.0.2-10.31.0.254") },
            new List<IpPool> { Pool(4, "توسعةُ الجسر", "10.31.0.128/25") });
        Assert.Equal(IpamService.PlanOverlap, clash[0].Status);
        Assert.Null(clash[0].ExistingPoolId);
        OrdinalText.Has("توسعةُ الجسر", clash[0].Reason);
    }

    [Fact]
    public void EarlierPlanInSameListBlocksLaterOneAndOrderIsPreserved()
    {
        var plans = IpamService.PlanPools(new[]
        {
            Row("a-pool", "10.32.0.2-10.32.0.100"),
            Row("b-pool", "10.32.0.50-10.32.0.200"),
            Row("c-pool", "10.32.1.2-10.32.1.100")
        }, new List<IpPool>());

        Assert.Equal(new[] { "a-pool", "b-pool", "c-pool" }, plans.Select(p => p.Name).ToArray());
        Assert.Equal(IpamService.PlanNew, PlanOf(plans, "a-pool").Status);
        Assert.Equal(IpamService.PlanOverlap, PlanOf(plans, "b-pool").Status);
        OrdinalText.Has("a-pool", PlanOf(plans, "b-pool").Reason);
        Assert.Equal(IpamService.PlanNew, PlanOf(plans, "c-pool").Status);
    }

    [Theory]
    [InlineData("bad", "10.0.0.200-10.0.0.2")]
    [InlineData("one", "10.7.7.7")]                  // /32 لا يتركُ عنواناً يُمنحُ
    [InlineData("huge", "10.0.0.0-255.255.255.255")] // أعرضُ من /8 لا تسعُهُ شبكةٌ
    public void UnusablePoolIsInvalidAndCarriesNoCapacity(string name, string ranges)
    {
        var plan = Assert.Single(IpamService.PlanPools(new[] { Row(name, ranges) }, new List<IpPool>()));
        Assert.Equal(IpamService.PlanInvalid, plan.Status);
        Assert.Null(plan.Capacity);
        Assert.False(string.IsNullOrWhiteSpace(plan.Reason));
    }

    [Fact]
    public void EmptyAndUnnamedRowsAreInvalidNotSilentlyDropped()
    {
        var plans = IpamService.PlanPools(new[] { Row("   ", "10.1.0.2-10.1.0.10"), Row("x", "") },
            new List<IpPool>());

        Assert.Equal(2, plans.Count);
        Assert.All(plans, p => Assert.Equal(IpamService.PlanInvalid, p.Status));
        OrdinalText.Has("بلا اسمٍ", plans[0].Reason);
    }

    [Fact]
    public void CommentAndRawRangesSurviveOnThePlanForTheOperator()
    {
        var plan = Assert.Single(IpamService.PlanPools(
            new[] { Row("dhcp3", " 192.168.21.2-192.168.21.100 ", "بلوكُ الـ APs") }, new List<IpPool>()));

        Assert.Equal("192.168.21.2-192.168.21.100", plan.Ranges);
        Assert.Equal("بلوكُ الـ APs", plan.Comment);
    }

    [Fact]
    public void ManualPoolWithoutRangeKeepsWholeCidrWindow()
    {
        var (first, last, fault, _) = IpamService.WindowOf(Pool(1, "يدوي", "10.33.0.0/29"));

        Assert.Equal(IpamService.WindowFault.None, fault);
        Assert.Equal("10.33.0.1", IpamService.FormatIp(first.Value));
        Assert.Equal("10.33.0.6", IpamService.FormatIp(last.Value));
    }

    [Theory]
    [InlineData("10.34.0.0/31")]
    [InlineData("10.34.0.4/30")]   // /30 يتركُ عنوانينِ فقط — لا صفراً ولا رفضاً
    [InlineData("0.0.0.0/32")]     // بلا هذا القيدِ ينقلبُ الطرحُ إلى أربعةِ ملياراتِ عنوانٍ
    public void TinyMasksNeverReportAWindowOfTheirOwnUnderflow(string subnet)
    {
        var (first, last, fault, message) = IpamService.WindowOf(Pool(2, "صغير", subnet));

        if (subnet == "10.34.0.4/30")
        {
            Assert.Equal(IpamService.WindowFault.None, fault);
            Assert.Equal("10.34.0.5", IpamService.FormatIp(first.Value));
            Assert.Equal("10.34.0.6", IpamService.FormatIp(last.Value));
            return;
        }

        Assert.Equal(IpamService.WindowFault.NoRoom, fault);
        Assert.Null(first);
        Assert.Null(last);
        OrdinalText.Has("لا يترك عناوين", message);
    }
}
