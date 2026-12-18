using System.Collections.Generic;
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

    [Theory]
    [InlineData("Admin", true)]
    [InlineData("Accountant", true)]
    [InlineData("admin", true)]
    [InlineData("Employee", false)]
    [InlineData("Support", false)]
    [InlineData(null, false)]
    public void IsSupervisorRole_OnlyAdminAndAccountant(string role, bool expected)
    {
        Assert.Equal(expected, BranchScopeService.IsSupervisorRole(role));
    }

    [Fact]
    public void SeesAsset_EmployeeSeesHisOwnCustodyNeverAColleaguesEvenInTheSameBranch()
    {
        var assigned = new BranchScope
        {
            Unrestricted = false,
            BranchIds = new List<int> { 1 },
            HomeBranchId = 1,
            UserId = 7,
            Role = "Employee"
        };
        var open = new BranchScope
        {
            Unrestricted = true,
            HomeBranchId = 1,
            UserId = 7,
            Role = "Employee"
        };

        Assert.True(BranchScopeService.SeesAsset(assigned, 1, 7));
        Assert.False(BranchScopeService.SeesAsset(assigned, 1, 8));
        Assert.False(BranchScopeService.SeesAsset(open, 1, 8));

        // صندوقُ الشركة يبقى على قاعدة الفروع: صندوقُ مركزه والمشترك، لا صندوقُ مركزٍ آخر.
        Assert.True(BranchScopeService.SeesAsset(assigned, 1, null));
        Assert.True(BranchScopeService.SeesAsset(assigned, null, null));
        Assert.False(BranchScopeService.SeesAsset(assigned, 2, null));
        Assert.True(BranchScopeService.SeesAsset(open, 2, null));
    }

    [Fact]
    public void SeesAsset_SupervisorsAndSystemSeeEveryCustodyBox()
    {
        var accountant = new BranchScope
        {
            Unrestricted = false,
            BranchIds = new List<int> { 1 },
            UserId = 9,
            Role = "Accountant"
        };
        var admin = new BranchScope { Unrestricted = true, UserId = 1, Role = "Admin" };
        var system = new BranchScope { Unrestricted = true, UserId = null };

        Assert.True(BranchScopeService.SeesAsset(accountant, 2, 8));
        Assert.True(BranchScopeService.SeesAsset(admin, 2, 8));
        Assert.True(BranchScopeService.SeesAsset(system, 2, 8));
        Assert.True(BranchScopeService.SeesAsset(null, 2, 8));
    }
}
