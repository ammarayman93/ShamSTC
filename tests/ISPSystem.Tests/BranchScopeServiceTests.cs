using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

public class BranchScopeServiceTests
{
    [Theory]
    [InlineData(7, null, 7)]
    [InlineData(7, 7, 7)]
    public void AuthorizeSubscriberRouter_UsesTheClientsAssignedRouter(
        int assignedDeviceId, int? requestedDeviceId, int expectedDeviceId)
    {
        var result = BranchScopeService.AuthorizeSubscriberRouter(
            assignedDeviceId, requestedDeviceId, "تعديل حساب");

        Assert.Equal(expectedDeviceId, result);
    }

    [Theory]
    [InlineData(7, 8)]
    [InlineData(7, 0)]
    public void AuthorizeSubscriberRouter_RejectsAnotherRouter(int assignedDeviceId, int requestedDeviceId)
    {
        Assert.Throws<BranchScopeException>(() =>
            BranchScopeService.AuthorizeSubscriberRouter(
                assignedDeviceId, requestedDeviceId, "تعديل حساب"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void AuthorizeSubscriberRouter_RequiresAnAssignedRouter(int? assignedDeviceId)
    {
        Assert.Throws<BranchScopeException>(() =>
            BranchScopeService.AuthorizeSubscriberRouter(assignedDeviceId, null, "تعديل حساب"));
    }
}
