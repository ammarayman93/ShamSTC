using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ISPSystem.Tests;

public class RadiusClientServiceTests
{
    private const string TestSecret = "unit-test-secret";
    private const string GenericArabicError = "تعذر إتمام المصادقة. يرجى المحاولة لاحقاً.";

    [Theory]
    [InlineData(RadiusCode.AccessAccept)]
    [InlineData(RadiusCode.AccessReject)]
    [InlineData(RadiusCode.AccessChallenge)]
    public async Task SendRadiusRequestAsync_AcceptsValidResponseAuthenticator(RadiusCode code)
    {
        using var server = CreateUdpPeer();
        var service = CreateService(server);
        var request = CreateRequest();

        var response = await ExchangeAsync(service, server, request, async received =>
        {
            var receivedRequest = RadiusPacket.FromBytes(received.Buffer);
            var responseBytes = CreateResponse(code, receivedRequest.Identifier, receivedRequest.Authenticator,
                new Dictionary<byte, string> { [18] = "test reply" });
            await server.SendAsync(responseBytes, responseBytes.Length, received.RemoteEndPoint);
        });

        Assert.Equal(code, response.Code);
        Assert.Equal(request.Identifier, response.Identifier);
        Assert.Equal("test reply", response.Attributes[18]);
    }

    [Fact]
    public async Task SendRadiusRequestAsync_RejectsMismatchedIdentifierWithOtherwiseValidAuthenticator()
    {
        using var server = CreateUdpPeer();
        var service = CreateService(server);
        var request = CreateRequest();

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            ExchangeAsync(service, server, request, async received =>
            {
                var receivedRequest = RadiusPacket.FromBytes(received.Buffer);
                var responseBytes = CreateResponse(RadiusCode.AccessAccept,
                    (byte)(receivedRequest.Identifier + 1), receivedRequest.Authenticator);
                await server.SendAsync(responseBytes, responseBytes.Length, received.RemoteEndPoint);
            }));

        Assert.Contains("identifier", exception.Message);
    }

    [Fact]
    public async Task SendRadiusRequestAsync_RejectsInvalidResponseAuthenticator()
    {
        using var server = CreateUdpPeer();
        var service = CreateService(server);
        var request = CreateRequest();

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            ExchangeAsync(service, server, request, async received =>
            {
                var receivedRequest = RadiusPacket.FromBytes(received.Buffer);
                var responseBytes = CreateResponse(RadiusCode.AccessAccept,
                    receivedRequest.Identifier, receivedRequest.Authenticator, validAuthenticator: false);
                await server.SendAsync(responseBytes, responseBytes.Length, received.RemoteEndPoint);
            }));

        Assert.Contains("authenticator", exception.Message);
    }

    [Theory]
    [InlineData(RadiusCode.AccessRequest)]
    [InlineData(RadiusCode.AccountingResponse)]
    public async Task SendRadiusRequestAsync_RejectsUnexpectedCodeWithValidAuthenticator(RadiusCode code)
    {
        using var server = CreateUdpPeer();
        var service = CreateService(server);
        var request = CreateRequest();

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            ExchangeAsync(service, server, request, async received =>
            {
                var receivedRequest = RadiusPacket.FromBytes(received.Buffer);
                var responseBytes = CreateResponse(code, receivedRequest.Identifier, receivedRequest.Authenticator);
                await server.SendAsync(responseBytes, responseBytes.Length, received.RemoteEndPoint);
            }));

        Assert.Contains("code", exception.Message);
    }

    [Fact]
    public async Task SendRadiusRequestAsync_IgnoresResponseFromDifferentLoopbackEndpoint()
    {
        using var server = CreateUdpPeer();
        using var impostor = CreateUdpPeer();
        var service = CreateService(server);
        var request = CreateRequest();

        var response = await ExchangeAsync(service, server, request, async received =>
        {
            var receivedRequest = RadiusPacket.FromBytes(received.Buffer);
            var impostorResponse = CreateResponse(RadiusCode.AccessAccept,
                receivedRequest.Identifier, receivedRequest.Authenticator, validAuthenticator: false);
            await impostor.SendAsync(impostorResponse, impostorResponse.Length, received.RemoteEndPoint);

            var responseBytes = CreateResponse(RadiusCode.AccessAccept,
                receivedRequest.Identifier, receivedRequest.Authenticator);
            await server.SendAsync(responseBytes, responseBytes.Length, received.RemoteEndPoint);
        });

        Assert.Equal(RadiusCode.AccessAccept, response.Code);
    }

    [Fact]
    public async Task SendRadiusRequestAsync_TimesOutOnSilentEphemeralPeerAndCanRetry()
    {
        using var server = CreateUdpPeer();
        var service = CreateService(server, timeoutSeconds: 1);
        var request = CreateRequest();

        var sendTask = service.SendRadiusRequestAsync(request);
        await ReceiveAsync(server);

        await Assert.ThrowsAsync<TimeoutException>(() => sendTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(sendTask.IsFaulted);

        var retryResponse = await ExchangeAsync(service, server, CreateRequest(43), async received =>
        {
            var receivedRequest = RadiusPacket.FromBytes(received.Buffer);
            var responseBytes = CreateResponse(RadiusCode.AccessAccept,
                receivedRequest.Identifier, receivedRequest.Authenticator);
            await server.SendAsync(responseBytes, responseBytes.Length, received.RemoteEndPoint);
        });

        Assert.Equal(RadiusCode.AccessAccept, retryResponse.Code);
        Assert.Equal(43, retryResponse.Identifier);
    }

    [Fact]
    public void CreateAuthRequest_SerializesRequiredAttributesAsBinary()
    {
        using var server = CreateUdpPeer();
        var service = CreateService(server);

        var request = service.CreateAuthRequest("alice", "test-password", "192.0.2.10", null);
        var bytes = request.ToBytes(TestSecret);
        var parsed = RadiusPacket.FromBytes(bytes);

        Assert.Equal(Convert.ToBase64String(new byte[] { 192, 0, 2, 10 }), parsed.Attributes[4]);
        Assert.Equal(Convert.ToBase64String(new byte[] { 0, 0, 0, 1 }), parsed.Attributes[6]);
        Assert.Equal(Convert.ToBase64String(new byte[] { 0, 0, 0, 1 }), parsed.Attributes[7]);
    }

    [Fact]
    public void CreateAuthRequest_SerializesIpv6NasAddressWithNasIpv6Attribute()
    {
        using var server = CreateUdpPeer();
        var service = CreateService(server);

        var request = service.CreateAuthRequest("alice", "test-password", "2001:db8::1", null);
        var parsed = RadiusPacket.FromBytes(request.ToBytes(TestSecret));

        Assert.False(parsed.Attributes.ContainsKey(4));
        Assert.Equal(
            Convert.ToBase64String(IPAddress.Parse("2001:db8::1").GetAddressBytes()),
            parsed.Attributes[95]);
    }

    [Fact]
    public async Task AuthenticateAsync_ReturnsGenericArabicErrorAndLogsFullException()
    {
        using var server = CreateUdpPeer();
        var logger = new RecordingLogger();
        var service = CreateService(server, logger: logger);

        var response = await service.AuthenticateAsync("alice", string.Empty);

        Assert.False(response.Success);
        Assert.Equal("Error", response.Code);
        Assert.Equal(GenericArabicError, response.Message);
        Assert.Empty(response.Attributes);
        var loggedException = Assert.Single(logger.Exceptions);
        Assert.IsType<ArgumentException>(loggedException);
        Assert.Contains("PAP password", loggedException.Message);
        Assert.DoesNotContain(loggedException.Message, response.Message);
    }

    private static UdpClient CreateUdpPeer()
    {
        return new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    }

    private static RadiusClientService CreateService(
        UdpClient server,
        int timeoutSeconds = 2,
        ILogger<RadiusClientService>? logger = null)
    {
        var port = ((IPEndPoint)server.Client.LocalEndPoint!).Port;
        var config = Options.Create(new RadiusServerConfig
        {
            Host = IPAddress.Loopback.ToString(),
            Port = port,
            Secret = TestSecret,
            Timeout = timeoutSeconds
        });
        return new RadiusClientService(config, logger ?? NullLogger<RadiusClientService>.Instance);
    }

    private static RadiusPacket CreateRequest(byte identifier = 42)
    {
        var authenticator = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        return new RadiusPacket
        {
            Code = RadiusCode.AccessRequest,
            Identifier = identifier,
            Authenticator = authenticator,
            Attributes = new Dictionary<byte, string>
            {
                [1] = "alice",
                [2] = RadiusClientService.EncryptPapPassword("test-password", authenticator, TestSecret)
            }
        };
    }

    private static byte[] CreateResponse(
        RadiusCode code,
        byte identifier,
        byte[] requestAuthenticator,
        Dictionary<byte, string>? attributes = null,
        bool validAuthenticator = true)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);
        writer.Write((byte)code);
        writer.Write(identifier);
        writer.Write((ushort)0);
        writer.Write(new byte[16]);

        foreach (var attribute in attributes ?? new Dictionary<byte, string>())
        {
            var value = Encoding.ASCII.GetBytes(attribute.Value);
            writer.Write(attribute.Key);
            writer.Write((byte)(value.Length + 2));
            writer.Write(value);
        }

        var bytes = ms.ToArray();
        var length = (ushort)bytes.Length;
        bytes[2] = (byte)(length >> 8);
        bytes[3] = (byte)(length & 0xFF);

        var hashInput = bytes.Take(4)
            .Concat(requestAuthenticator)
            .Concat(bytes.Skip(20))
            .Concat(Encoding.UTF8.GetBytes(TestSecret))
            .ToArray();
        var authenticator = MD5.HashData(hashInput);
        if (validAuthenticator)
            authenticator.CopyTo(bytes, 4);
        else
            bytes[4] ^= 0xFF;

        return bytes;
    }

    private static async Task<RadiusPacket> ExchangeAsync(
        RadiusClientService service,
        UdpClient server,
        RadiusPacket request,
        Func<UdpReceiveResult, Task> respondAsync)
    {
        var sendTask = service.SendRadiusRequestAsync(request);
        try
        {
            var received = await ReceiveAsync(server);
            await respondAsync(received);
            return await sendTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Observe failures even if the test peer itself fails before a response is sent.
            try
            {
                await sendTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
            }
            throw;
        }
    }

    private static async Task<UdpReceiveResult> ReceiveAsync(UdpClient server)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await server.ReceiveAsync(cts.Token);
    }

    private sealed class RecordingLogger : ILogger<RadiusClientService>
    {
        public List<Exception> Exceptions { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (exception != null)
                Exceptions.Add(exception);
        }
    }
}
