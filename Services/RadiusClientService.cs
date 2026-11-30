using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ISPSystem.Models;

[assembly: InternalsVisibleTo("ISPSystem.Tests")]

namespace ISPSystem.Services
{
    public class RadiusClientService
    {
        private readonly RadiusServerConfig _config;
        private readonly ILogger<RadiusClientService> _logger;

        public RadiusClientService(IOptions<RadiusServerConfig> config, ILogger<RadiusClientService> logger)
        {
            _config = config.Value;
            _logger = logger;
            // لا رفضٍ في البناء: لوحة الجلسات ورفع السرعة يقرآن ويكتبان في قاعدة
            // RADIUS وحدها، فكان غياب السرّ يُسقط كل طلبٍ في /api/radius بكسر
            // الحاقن — والعطب يجب أن يقع حيث يُستخدم السرّ فعلاً.
        }

        public async Task<RadiusResponse> AuthenticateAsync(
            string username,
            string password,
            string nasIp = null,
            string macAddress = null)
        {
            try
            {
                var request = CreateAuthRequest(username, password, nasIp, macAddress);
                var response = await SendRadiusRequestAsync(request);

                var attributes = new Dictionary<string, string>();
                foreach (var attr in response.Attributes)
                    attributes[attr.Key.ToString()] = attr.Value;

                return new RadiusResponse
                {
                    Success = response.Code == RadiusCode.AccessAccept,
                    Code = response.Code.ToString(),
                    Message = response.Code == RadiusCode.AccessAccept
                        ? "Authentication successful"
                        : "Authentication failed",
                    Attributes = attributes
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RADIUS authentication error");
                return new RadiusResponse
                {
                    Success = false,
                    Code = "Error",
                    Message = "تعذر إتمام المصادقة. يرجى المحاولة لاحقاً.",
                    Attributes = new Dictionary<string, string>()
                };
            }
        }

        internal RadiusPacket CreateAuthRequest(string username, string password, string? nasIp, string? macAddress)
        {
            var authenticator = new byte[16];
            RandomNumberGenerator.Fill(authenticator);

            var packet = new RadiusPacket
            {
                Code = RadiusCode.AccessRequest,
                Identifier = (byte)Random.Shared.Next(0, 256),
                Authenticator = authenticator,
                Attributes = new Dictionary<byte, string>()
            };

            packet.Attributes[1] = username; // User-Name

            // User-Password يجب تشفيره بطريقة PAP
            packet.Attributes[2] = EncryptPapPassword(password, authenticator, _config.Secret);

            if (!string.IsNullOrEmpty(nasIp))
            {
                if (!IPAddress.TryParse(nasIp, out var nasAddress))
                    throw new ArgumentException("NAS address must be a valid IPv4 or IPv6 address.", nameof(nasIp));
                packet.Attributes[nasAddress.AddressFamily == AddressFamily.InterNetwork ? (byte)4 : (byte)95] =
                    Convert.ToBase64String(nasAddress.GetAddressBytes());
            }

            if (!string.IsNullOrEmpty(macAddress))
                packet.Attributes[31] = macAddress; // Calling-Station-Id

            packet.Attributes[6] = Convert.ToBase64String(new byte[] { 0, 0, 0, 1 }); // Service-Type = Login
            packet.Attributes[7] = Convert.ToBase64String(new byte[] { 0, 0, 0, 1 }); // Framed-Protocol = PPP

            return packet;
        }

        internal static string EncryptPapPassword(string password, byte[] authenticator, string secret)
        {
            if (string.IsNullOrEmpty(password))
                throw new ArgumentException("PAP password must not be empty.", nameof(password));
            if (authenticator == null || authenticator.Length != 16)
                throw new ArgumentException("PAP authenticator must be exactly 16 bytes.", nameof(authenticator));
            if (string.IsNullOrEmpty(secret))
                throw new ArgumentException("RADIUS secret must not be empty.", nameof(secret));

            var secretBytes = Encoding.UTF8.GetBytes(secret);
            var passwordBytes = Encoding.UTF8.GetBytes(password);
            if (passwordBytes.Length > RadiusPacket.MaxPapPasswordLength)
                throw new ArgumentException("PAP password must not exceed 128 UTF-8 bytes.", nameof(password));

            // RFC 2865 PAP: MD5(Secret + RequestAuthenticator), then chain ciphertext blocks.
            var paddedLength = ((passwordBytes.Length + 15) / 16) * 16;
            var padded = new byte[paddedLength];
            Array.Copy(passwordBytes, padded, passwordBytes.Length);

            var result = new byte[paddedLength];
            var hashInput = new byte[secretBytes.Length + 16];
            secretBytes.CopyTo(hashInput, 0);
            authenticator.CopyTo(hashInput, secretBytes.Length);

            using var md5 = MD5.Create();

            for (int i = 0; i < paddedLength; i += 16)
            {
                var hash = md5.ComputeHash(hashInput);

                for (int j = 0; j < 16; j++)
                    result[i + j] = (byte)(padded[i + j] ^ hash[j]);

                Array.Copy(result, i, hashInput, secretBytes.Length, 16);
            }

            // Attributes are represented as strings; User-Password stores Base64 ciphertext.
            return Convert.ToBase64String(result);
        }

        internal async Task<RadiusPacket> SendRadiusRequestAsync(RadiusPacket request)
        {
            if (string.IsNullOrEmpty(_config.Secret))
                throw new InvalidOperationException("RadiusServer:Secret is not configured. Set env var RadiusServer__Secret.");
            if (_config.Timeout <= 0)
                throw new InvalidOperationException("RadiusServer:Timeout must be greater than zero.");
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            var requestBytes = request.ToBytes(_config.Secret);

            using var client = new UdpClient();
            client.Connect(_config.Host, _config.Port);
            var serverEndPoint = (IPEndPoint)client.Client.RemoteEndPoint;

            // Cancellation completes/observes ReceiveAsync before the socket is disposed.
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(_config.Timeout));
            UdpReceiveResult result;
            try
            {
                await client.SendAsync(requestBytes.AsMemory(), timeoutCts.Token);
                result = await client.ReceiveAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
            {
                throw new TimeoutException("RADIUS server did not respond");
            }

            if (!result.RemoteEndPoint.Equals(serverEndPoint))
                throw new InvalidDataException("RADIUS response came from an unexpected endpoint.");

            var responseBytes = result.Buffer;
            var response = RadiusPacket.FromBytes(responseBytes);
            if (response.Code != RadiusCode.AccessAccept &&
                response.Code != RadiusCode.AccessReject &&
                response.Code != RadiusCode.AccessChallenge)
                throw new InvalidDataException("Unexpected RADIUS response code.");
            if (response.Identifier != request.Identifier)
                throw new InvalidDataException("RADIUS response identifier does not match the request.");

            // RFC 2865: MD5(response header + request authenticator + attributes + secret).
            var responseLength = (responseBytes[2] << 8) | responseBytes[3];
            var secretBytes = Encoding.UTF8.GetBytes(_config.Secret);
            var hashInput = new byte[4 + 16 + (responseLength - RadiusPacket.HeaderLength) + secretBytes.Length];
            Array.Copy(responseBytes, 0, hashInput, 0, 4);
            Array.Copy(requestBytes, 4, hashInput, 4, 16);
            Array.Copy(responseBytes, RadiusPacket.HeaderLength, hashInput, 20, responseLength - RadiusPacket.HeaderLength);
            Array.Copy(secretBytes, 0, hashInput, responseLength, secretBytes.Length);

            byte[] expectedAuthenticator;
            using (var md5 = MD5.Create())
                expectedAuthenticator = md5.ComputeHash(hashInput);

            if (!CryptographicOperations.FixedTimeEquals(response.Authenticator, expectedAuthenticator))
                throw new InvalidDataException("RADIUS response authenticator is invalid.");

            return response;
        }
    }

    public enum RadiusCode : byte
    {
        AccessRequest = 1,
        AccessAccept = 2,
        AccessReject = 3,
        AccountingRequest = 4,
        AccountingResponse = 5,
        AccessChallenge = 11
    }

    public class RadiusPacket
    {
        internal const int HeaderLength = 20;
        internal const int MaxPacketLength = 4096;
        internal const int MaxAttributeValueLength = 253;
        internal const int MaxPapPasswordLength = 128;
        private static readonly UTF8Encoding Utf8 = new(false, true);

        public RadiusCode Code { get; set; }
        public byte Identifier { get; set; }
        public byte[] Authenticator { get; set; } = new byte[16];
        public Dictionary<byte, string> Attributes { get; set; } = new ();

        public byte[] ToBytes(string secret)
        {
            if (!Enum.IsDefined(typeof(RadiusCode), Code))
                throw new ArgumentException("Invalid RADIUS code.", nameof(Code));
            if (Authenticator == null || Authenticator.Length != 16)
                throw new ArgumentException("RADIUS authenticator must be exactly 16 bytes.", nameof(Authenticator));
            if (string.IsNullOrEmpty(secret))
                throw new ArgumentException("RADIUS secret must not be empty.", nameof(secret));
            if (Attributes == null)
                throw new ArgumentException("RADIUS attributes must not be null.", nameof(Attributes));

            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms);

            writer.Write((byte)Code);
            writer.Write(Identifier);
            writer.Write((ushort)0); // placeholder for length
            writer.Write(Authenticator);

            foreach (var attr in Attributes)
            {
                if (attr.Value == null)
                    throw new ArgumentException("RADIUS attribute value must not be null.", nameof(Attributes));

                byte[] valueBytes;
                if (attr.Key is 2 or 4 or 6 or 7 or 79 or 95)
                {
                    if (attr.Key == 2 && attr.Value.Length == 0)
                        throw new ArgumentException("PAP password must not be empty.", nameof(Attributes));
                    valueBytes = Convert.FromBase64String(attr.Value);
                    if (attr.Key == 2)
                    {
                        if (valueBytes.Length == 0 || valueBytes.Length > MaxPapPasswordLength)
                            throw new ArgumentException("PAP password must contain 1 to 128 encrypted bytes.", nameof(Attributes));
                        if (valueBytes.Length % 16 != 0)
                            throw new ArgumentException("PAP password ciphertext must be a multiple of 16 bytes.", nameof(Attributes));
                    }
                    if (attr.Key is 4 or 6 or 7 && valueBytes.Length != 4)
                        throw new ArgumentException("RADIUS integer attribute must contain exactly 4 bytes.", nameof(Attributes));
                    if (attr.Key == 95 && valueBytes.Length != 16)
                        throw new ArgumentException("NAS-IPv6-Address must contain exactly 16 bytes.", nameof(Attributes));
                }
                else
                {
                    valueBytes = Utf8.GetBytes(attr.Value);
                }

                if (valueBytes.Length > MaxAttributeValueLength)
                    throw new ArgumentException("RADIUS attribute value must not exceed 253 bytes.", nameof(Attributes));
                if (ms.Length + 2 + valueBytes.Length > MaxPacketLength)
                    throw new ArgumentException("RADIUS packet must not exceed 4096 bytes.", nameof(Attributes));

                writer.Write(attr.Key);
                writer.Write((byte)(valueBytes.Length + 2));
                writer.Write(valueBytes);
            }

            var bytes = ms.ToArray();

            // RADIUS Length is an unsigned big-endian integer.
            var length = (ushort)bytes.Length;
            bytes[2] = (byte)(length >> 8);
            bytes[3] = (byte)(length & 0xFF);

            return bytes;
        }

        public static RadiusPacket FromBytes(byte[] bytes)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));
            if (bytes.Length < HeaderLength)
                throw new ArgumentException("RADIUS packet must contain a complete 20-byte header.", nameof(bytes));
            if (bytes.Length > MaxPacketLength)
                throw new ArgumentException("RADIUS packet must not exceed 4096 bytes.", nameof(bytes));

            var code = (RadiusCode)bytes[0];
            if (!Enum.IsDefined(typeof(RadiusCode), code))
                throw new ArgumentException("Invalid RADIUS code.", nameof(bytes));

            var length = (bytes[2] << 8) | bytes[3];
            if (length < HeaderLength)
                throw new ArgumentException("RADIUS declared length must be at least 20 bytes.", nameof(bytes));
            if (length > bytes.Length)
                throw new ArgumentException("RADIUS declared length exceeds the received packet.", nameof(bytes));
            if (length != bytes.Length)
                throw new ArgumentException("RADIUS declared length must match the received packet.", nameof(bytes));

            var packet = new RadiusPacket
            {
                Code = code,
                Identifier = bytes[1],
                Authenticator = bytes.AsSpan(4, 16).ToArray()
            };

            var position = HeaderLength;
            while (position < length)
            {
                if (length - position < 2)
                    throw new ArgumentException("RADIUS attribute is missing its type or length.", nameof(bytes));

                var type = bytes[position];
                var attrLength = bytes[position + 1];
                if (attrLength < 2)
                    throw new ArgumentException("RADIUS attribute length must be at least 2 bytes.", nameof(bytes));
                if (attrLength > length - position)
                    throw new ArgumentException("RADIUS attribute extends past the declared packet.", nameof(bytes));

                var valueBytes = bytes.AsSpan(position + 2, attrLength - 2);
                var value = type is 2 or 4 or 6 or 7 or 79 or 95
                    ? Convert.ToBase64String(valueBytes)
                    : Utf8.GetString(valueBytes);
                if (packet.Attributes.TryGetValue(type, out var existing))
                {
                    if (type is not (18 or 26 or 33 or 79))
                        throw new ArgumentException("RADIUS packet contains a duplicate singleton attribute type.", nameof(bytes));
                    packet.Attributes[type] = existing + "\n" + value;
                }
                else
                {
                    packet.Attributes.Add(type, value);
                }
                position += attrLength;
            }

            return packet;
        }
    }

    public class RadiusResponse
    {
        public bool Success { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public Dictionary<string, string> Attributes { get; set; } = new ();
    }
}