using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

public class NetworkInputValidationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public void DeviceId_AcceptsAbsentOrPositive(int? deviceId)
    {
        Assert.Null(NetworkInputValidation.DeviceId(deviceId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void DeviceId_RejectsNonPositive(int? deviceId)
    {
        Assert.NotNull(NetworkInputValidation.DeviceId(deviceId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("192.0.2.10")]
    [InlineData("2001:db8::1")]
    public void IpAddress_AcceptsAbsentOptionalOrValidAddress(string? value)
    {
        Assert.Null(NetworkInputValidation.IpAddress(value, "العنوان"));
    }

    [Theory]
    [InlineData("999.1.1.1")]
    [InlineData("192.0.2.1/24")]
    [InlineData("not-an-ip")]
    public void IpAddress_RejectsInvalidAddress(string value)
    {
        Assert.NotNull(NetworkInputValidation.IpAddress(value, "العنوان"));
    }

    [Fact]
    public void IpAddress_CanRequireValue()
    {
        Assert.NotNull(NetworkInputValidation.IpAddress(" ", "العنوان", required: true));
    }

    [Theory]
    [InlineData("192.0.2.1")]
    [InlineData("192.0.2.0/24")]
    [InlineData("0.0.0.0/0")]
    [InlineData("255.255.255.255/32")]
    public void AddressListAddress_AcceptsIpv4OrCidr(string value)
    {
        Assert.Null(NetworkInputValidation.AddressListAddress(value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2001:db8::1")]
    [InlineData("192.0.2.1/33")]
    [InlineData("192.0.2.1/-1")]
    [InlineData("192.0.2.1/nope")]
    [InlineData("192.0.2.1/24/8")]
    [InlineData("192.0.2.999")]
    public void AddressListAddress_RejectsInvalidIpv4OrCidr(string? value)
    {
        Assert.NotNull(NetworkInputValidation.AddressListAddress(value));
    }

    [Theory]
    [InlineData("alice")]
    [InlineData("user@example.net")]
    [InlineData("  alice  ")]
    public void Identifier_AcceptsValidIdentifier(string value)
    {
        Assert.Null(NetworkInputValidation.Identifier(value, "الاسم"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("alice smith")]
    [InlineData("alice\nadmin")]
    [InlineData("alice\0admin")]
    public void Identifier_RejectsMissingWhitespaceOrControlCharacters(string? value)
    {
        Assert.NotNull(NetworkInputValidation.Identifier(value, "الاسم"));
    }

    [Fact]
    public void Identifier_EnforcesLengthAndOptionalSpaces()
    {
        Assert.NotNull(NetworkInputValidation.Identifier(new string('a', 129), "الاسم"));
        Assert.Null(NetworkInputValidation.Identifier("parent queue", "الصف", required: false, allowSpaces: true));
        Assert.NotNull(NetworkInputValidation.Identifier("parent\nqueue", "الصف", required: false, allowSpaces: true));
        Assert.Null(NetworkInputValidation.Identifier(" ", "الصف", required: false, allowSpaces: true));
    }

    [Theory]
    [InlineData("secret")]
    [InlineData(" secret with spaces ")]
    public void Secret_AcceptsNonEmptyTextWithoutControls(string value)
    {
        Assert.Null(NetworkInputValidation.Secret(value, "السر"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("secret\nvalue")]
    [InlineData("secret\0value")]
    public void Secret_RejectsMissingOrControlCharacters(string? value)
    {
        Assert.NotNull(NetworkInputValidation.Secret(value, "السر"));
    }

    [Fact]
    public void Secret_EnforcesLengthAndCanBeOptional()
    {
        Assert.NotNull(NetworkInputValidation.Secret(new string('x', 256), "السر"));
        Assert.Null(NetworkInputValidation.Secret(" ", "السر", required: false));
    }

    [Theory]
    [InlineData("ملاحظة")]
    [InlineData("سطر أول\nسطر ثانٍ\tبمسافة")]
    public void Text_AcceptsReadableMultilineText(string value)
    {
        Assert.Null(NetworkInputValidation.Text(value, "ملاحظة"));
    }

    [Theory]
    [InlineData("نص\0داخلي")]
    [InlineData("نص\u0007داخلي")]
    public void Text_RejectsUnsafeControlCharacters(string value)
    {
        Assert.NotNull(NetworkInputValidation.Text(value, "ملاحظة"));
    }

    [Fact]
    public void Text_EnforcesLengthAndRequirement()
    {
        Assert.NotNull(NetworkInputValidation.Text(new string('x', 501), "ملاحظة"));
        Assert.NotNull(NetworkInputValidation.Text(" ", "ملاحظة", required: true));
        Assert.Null(NetworkInputValidation.Text(null, "ملاحظة"));
    }

    [Fact]
    public void PapPassword_EnforcesUtf8ByteLimitAndRejectsUnsafeValues()
    {
        Assert.Null(NetworkInputValidation.PapPassword(new string('a', 128)));
        Assert.Null(NetworkInputValidation.PapPassword(new string('é', 64)));
        Assert.NotNull(NetworkInputValidation.PapPassword(new string('a', 129)));
        Assert.NotNull(NetworkInputValidation.PapPassword(new string('é', 65)));
        Assert.NotNull(NetworkInputValidation.PapPassword(null));
        Assert.NotNull(NetworkInputValidation.PapPassword("secret\nvalue"));
        Assert.NotNull(NetworkInputValidation.PapPassword("secret\0value"));
    }

    [Fact]
    public void Utf8ByteLength_CountsEncodedBytesRatherThanCharacters()
    {
        Assert.Null(NetworkInputValidation.Utf8ByteLength(null, "القيمة", 253));
        Assert.Null(NetworkInputValidation.Utf8ByteLength(new string('a', 253), "القيمة", 253));
        Assert.Null(NetworkInputValidation.Utf8ByteLength(new string('س', 126) + "a", "القيمة", 253));
        Assert.NotNull(NetworkInputValidation.Utf8ByteLength(new string('a', 254), "القيمة", 253));
        Assert.NotNull(NetworkInputValidation.Utf8ByteLength(new string('س', 127), "القيمة", 253));
        Assert.NotNull(NetworkInputValidation.Utf8ByteLength("🙂🙂🙂🙂", "القيمة", 15));
    }

    [Fact]
    public void MikroTikUpdate_OmittedOptionalFieldsPreserveExistingValues()
    {
        var device = new MikroTikDevice
        {
            Id = 9,
            Name = "Old device",
            Region = "Old region",
            IpAddress = "192.0.2.10",
            PublicIp = "198.51.100.10",
            VpnIp = "10.200.0.10",
            Username = "api-user",
            Password = "stored-device-password",
            RadiusSecret = "stored-radius-secret",
            ApiPort = 8729,
            IsEnabled = false,
            Location = "Old location",
            Notes = "Old notes"
        };
        var request = new UpsertMikroTikDeviceRequest
        {
            Name = "Updated device",
            IpAddress = "192.0.2.20"
        };

        request.ApplyTo(device);

        Assert.Equal(8729, device.ApiPort);
        Assert.False(device.IsEnabled);
        Assert.Equal("stored-device-password", device.Password);
        Assert.Equal("stored-radius-secret", device.RadiusSecret);
        Assert.Equal("Old region", device.Region);
        Assert.Equal("api-user", device.Username);
        Assert.Equal("198.51.100.10", device.PublicIp);
        Assert.Equal("10.200.0.10", device.VpnIp);
        Assert.Equal("Old location", device.Location);
        Assert.Equal("Old notes", device.Notes);
        Assert.Equal("Updated device", device.Name);
    }

    [Fact]
    public void MikroTikUpdate_ExplicitEmptyOptionalFieldsClearThem()
    {
        var device = new MikroTikDevice
        {
            Id = 9,
            Name = "Old device",
            Region = "Old region",
            IpAddress = "192.0.2.10",
            PublicIp = "198.51.100.10",
            VpnIp = "10.200.0.10",
            Username = "api-user",
            Password = "stored-device-password",
            RadiusSecret = "stored-radius-secret",
            Location = "Old location",
            Notes = "Old notes"
        };
        var request = new UpsertMikroTikDeviceRequest
        {
            Name = "Updated device",
            IpAddress = "192.0.2.20",
            Region = "",
            PublicIp = "",
            VpnIp = "",
            Username = "",
            Location = "",
            Notes = ""
        };

        request.ApplyTo(device);

        Assert.Equal(string.Empty, device.Region);
        Assert.Equal(string.Empty, device.PublicIp);
        Assert.Equal("192.0.2.20", device.VpnIp);
        Assert.Equal(string.Empty, device.Username);
        Assert.Equal(string.Empty, device.Location);
        Assert.Equal(string.Empty, device.Notes);
        Assert.Equal("stored-device-password", device.Password);
        Assert.Equal("stored-radius-secret", device.RadiusSecret);
    }

    [Fact]
    public void MikroTikCreate_RetainsDefaultPortAndEnabledState()
    {
        var device = new UpsertMikroTikDeviceRequest().ToEntity();

        Assert.Equal(8728, device.ApiPort);
        Assert.True(device.IsEnabled);
    }

    [Fact]
    public void SafeLastError_NeverExposesStoredFailureDetails()
    {
        const string internalError = "SocketException at 192.0.2.10:8728 with credential header";
        var safe = MikroTikDeviceService.SafeLastError(internalError, false);

        Assert.NotNull(safe);
        Assert.DoesNotContain("192.0.2.10", safe);
        Assert.DoesNotContain("credential", safe);
        Assert.Null(MikroTikDeviceService.SafeLastError(internalError, true));
        Assert.Null(MikroTikDeviceService.SafeLastError(" ", false));
    }
}
