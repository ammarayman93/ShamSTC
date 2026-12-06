using System.Security.Cryptography;
using System.Text;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

public class RadiusPacketTests
{
    private const string TestSecret = "unit-test-secret";

    [Theory]
    [InlineData(RadiusCode.AccessRequest)]
    [InlineData(RadiusCode.AccessAccept)]
    [InlineData(RadiusCode.AccessReject)]
    [InlineData(RadiusCode.AccountingRequest)]
    [InlineData(RadiusCode.AccountingResponse)]
    [InlineData(RadiusCode.AccessChallenge)]
    public void ToBytes_FromBytes_RoundTripsPacket(RadiusCode code)
    {
        var packet = CreatePacket();
        packet.Code = code;

        var bytes = packet.ToBytes(TestSecret);
        var parsed = RadiusPacket.FromBytes(bytes);

        Assert.Equal(bytes.Length, (bytes[2] << 8) | bytes[3]);
        Assert.Equal(packet.Code, parsed.Code);
        Assert.Equal(packet.Identifier, parsed.Identifier);
        Assert.Equal(packet.Authenticator, parsed.Authenticator);
        Assert.Equal(packet.Attributes.Count, parsed.Attributes.Count);
        foreach (var attribute in packet.Attributes)
            Assert.Equal(attribute.Value, parsed.Attributes[attribute.Key]);
    }

    [Fact]
    public void ToBytes_FromBytes_RoundTripsUtf8TextAttributes()
    {
        var packet = CreatePacket();
        packet.Attributes[1] = "مشترك-عربي-🙂";
        packet.Attributes[31] = "جهاز-مكتب";

        var parsed = RadiusPacket.FromBytes(packet.ToBytes(TestSecret));

        Assert.Equal("مشترك-عربي-🙂", parsed.Attributes[1]);
        Assert.Equal("جهاز-مكتب", parsed.Attributes[31]);
    }

    [Fact]
    public void ToBytes_EnforcesUtf8ByteLimitForTextAttributes()
    {
        var packet = CreatePacket();
        packet.Attributes[1] = new string('é', 127);

        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));

        packet.Attributes[1] = new string('é', 126) + "a";
        var bytes = packet.ToBytes(TestSecret);
        var parsed = RadiusPacket.FromBytes(bytes);

        Assert.Equal(packet.Attributes[1], parsed.Attributes[1]);
        Assert.Equal(255, bytes[21]);
    }

    [Fact]
    public void FromBytes_RejectsMalformedUtf8TextAttribute()
    {
        var bytes = CreateHeader(actualLength: 23, declaredLength: 23);
        bytes[20] = 1;
        bytes[21] = 3;
        bytes[22] = 0xFF;

        Assert.Throws<DecoderFallbackException>(() => RadiusPacket.FromBytes(bytes));
    }

    [Fact]
    public void FromBytes_RejectsNullAndShortPackets()
    {
        Assert.Throws<ArgumentNullException>(() => RadiusPacket.FromBytes(null!));
        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(Array.Empty<byte>()));
        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(new byte[1]));
        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(new byte[19]));
    }

    [Fact]
    public void FromBytes_RejectsPacketAbove4096Bytes()
    {
        var bytes = CreateHeader(actualLength: 4097, declaredLength: 4097);

        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(bytes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(19)]
    public void FromBytes_RejectsDeclaredLengthBelowTwenty(int declaredLength)
    {
        var bytes = CreateHeader(declaredLength: declaredLength);

        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(bytes));
    }

    [Theory]
    [InlineData(21)]
    [InlineData(4096)]
    public void FromBytes_RejectsDeclaredLengthAboveActualLength(int declaredLength)
    {
        var bytes = CreateHeader(declaredLength: declaredLength);

        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(bytes));
    }

    [Fact]
    public void FromBytes_RejectsTrailingDataOutsideDeclaredPacket()
    {
        var bytes = CreatePacket().ToBytes(TestSecret).Concat(new byte[] { 0 }).ToArray();

        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(bytes));
    }

    [Theory]
    [InlineData((RadiusCode)0)]
    [InlineData((RadiusCode)6)]
    [InlineData((RadiusCode)255)]
    public void FromBytes_RejectsInvalidCode(RadiusCode code)
    {
        var bytes = CreateHeader(code: (byte)code);

        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(bytes));
    }

    [Fact]
    public void FromBytes_RejectsAttributeWithoutLength()
    {
        var bytes = CreateHeader(actualLength: 21, declaredLength: 21);
        bytes[20] = 1;

        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(bytes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FromBytes_RejectsAttributeLengthBelowTwo(byte attributeLength)
    {
        var bytes = CreateHeader(actualLength: 22, declaredLength: 22);
        bytes[20] = 1;
        bytes[21] = attributeLength;

        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(bytes));
    }

    [Fact]
    public void FromBytes_RejectsAttributeExtendingPastDeclaredPacket()
    {
        var bytes = CreateHeader(actualLength: 23, declaredLength: 23);
        bytes[20] = 1;
        bytes[21] = 4;
        bytes[22] = 65;

        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(bytes));
    }

    [Fact]
    public void FromBytes_RejectsDuplicateAttributeTypes()
    {
        var bytes = CreateHeader(actualLength: 26, declaredLength: 26);
        bytes[20] = 1;
        bytes[21] = 3;
        bytes[22] = 65;
        bytes[23] = 1;
        bytes[24] = 3;
        bytes[25] = 66;

        Assert.Throws<ArgumentException>(() => RadiusPacket.FromBytes(bytes));
    }

    [Fact]
    public void FromBytes_AcceptsRepeatedReplyMessages()
    {
        var bytes = CreateHeader(actualLength: 26, declaredLength: 26);
        bytes[20] = 18;
        bytes[21] = 3;
        bytes[22] = 65;
        bytes[23] = 18;
        bytes[24] = 3;
        bytes[25] = 66;

        var parsed = RadiusPacket.FromBytes(bytes);

        Assert.Equal("A\nB", parsed.Attributes[18]);
    }

    [Fact]
    public void FromBytes_PreservesRepeatedEapMessagesAsBase64()
    {
        var bytes = CreateHeader(actualLength: 28, declaredLength: 28);
        bytes[20] = 79;
        bytes[21] = 4;
        bytes[22] = 1;
        bytes[23] = 2;
        bytes[24] = 79;
        bytes[25] = 4;
        bytes[26] = 3;
        bytes[27] = 4;

        var parsed = RadiusPacket.FromBytes(bytes);

        Assert.Equal("AQI=\nAwQ=", parsed.Attributes[79]);
    }

    [Fact]
    public void ToBytes_RoundTripsFourByteBinaryAttributes()
    {
        var packet = CreatePacket();
        packet.Attributes[4] = Convert.ToBase64String(new byte[] { 192, 0, 2, 10 });
        packet.Attributes[7] = Convert.ToBase64String(new byte[] { 0, 0, 0, 1 });

        var parsed = RadiusPacket.FromBytes(packet.ToBytes(TestSecret));

        Assert.Equal(packet.Attributes[4], parsed.Attributes[4]);
        Assert.Equal(packet.Attributes[6], parsed.Attributes[6]);
        Assert.Equal(packet.Attributes[7], parsed.Attributes[7]);
    }

    [Fact]
    public void ToBytes_RejectsBinaryIntegerAttributesWithWrongLength()
    {
        foreach (byte type in new byte[] { 4, 6, 7 })
        {
            var packet = CreatePacket();
            packet.Attributes[type] = Convert.ToBase64String(new byte[3]);
            Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));
        }
    }

    [Fact]
    public void ToBytes_RejectsAttributeValueAbove253Bytes()
    {
        var packet = CreatePacket();
        packet.Attributes[1] = new string('x', 254);

        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));
    }

    [Fact]
    public void ToBytes_RejectsEmptyPapPassword()
    {
        var packet = CreatePacket();
        packet.Attributes[2] = string.Empty;

        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));
    }

    [Fact]
    public void ToBytes_RejectsPapCiphertextAbove128Bytes()
    {
        var packet = CreatePacket();
        packet.Attributes[2] = Convert.ToBase64String(new byte[144]);

        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));
    }

    [Fact]
    public void ToBytes_RejectsPapCiphertextNotAlignedToBlocks()
    {
        var packet = CreatePacket();
        packet.Attributes[2] = Convert.ToBase64String(new byte[17]);

        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));
    }

    [Fact]
    public void ToBytes_RejectsMalformedPapCiphertext()
    {
        var packet = CreatePacket();
        packet.Attributes[2] = "not-base64!";

        Assert.Throws<FormatException>(() => packet.ToBytes(TestSecret));
    }

    [Fact]
    public void ToBytes_RejectsPacketAbove4096Bytes()
    {
        var packet = CreatePacket();
        packet.Attributes.Clear();
        for (var i = 0; i < 16; i++)
            packet.Attributes[(byte)(10 + i)] = new string('x', 253);

        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));
    }

    [Fact]
    public void ToBytes_AcceptsPacketExactly4096Bytes()
    {
        var packet = CreatePacket();
        packet.Attributes.Clear();
        for (var i = 0; i < 15; i++)
            packet.Attributes[(byte)(10 + i)] = new string('x', 253);
        packet.Attributes[25] = new string('x', 249);

        var bytes = packet.ToBytes(TestSecret);
        var parsed = RadiusPacket.FromBytes(bytes);

        Assert.Equal(4096, bytes.Length);
        Assert.Equal(16, parsed.Attributes.Count);
    }

    [Fact]
    public void ToBytes_RejectsNullAuthenticator()
    {
        var packet = CreatePacket();
        packet.Authenticator = null!;

        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(17)]
    public void ToBytes_RejectsAuthenticatorWithWrongLength(int length)
    {
        var packet = CreatePacket();
        packet.Authenticator = new byte[length];

        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));
    }

    [Theory]
    [InlineData((RadiusCode)0)]
    [InlineData((RadiusCode)6)]
    [InlineData((RadiusCode)255)]
    public void ToBytes_RejectsInvalidCode(RadiusCode code)
    {
        var packet = CreatePacket();
        packet.Code = code;

        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));
    }

    [Fact]
    public void ToBytes_RejectsNullAttributesOrNullAttributeValue()
    {
        var packet = CreatePacket();
        packet.Attributes = null!;
        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));

        packet = CreatePacket();
        packet.Attributes[1] = null!;
        Assert.Throws<ArgumentException>(() => packet.ToBytes(TestSecret));
    }

    [Fact]
    public void EncryptPapPassword_UsesUtf8AndChainsCiphertextBlocks()
    {
        const string password = "pässwörd-🙂-秘密";
        const string expectedCiphertext = "t/cW9Rr5vFDEtDRUxwKIms8xtG5mzQm785uu6RzjJB0=";
        var authenticator = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();

        var encrypted = RadiusClientService.EncryptPapPassword(password, authenticator, TestSecret);
        var ciphertext = Convert.FromBase64String(encrypted);
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var decrypted = DecryptPap(ciphertext, authenticator, TestSecret);

        Assert.Equal(expectedCiphertext, encrypted);
        Assert.Equal(32, ciphertext.Length);
        Assert.Equal(passwordBytes, decrypted[..passwordBytes.Length]);
        Assert.All(decrypted[passwordBytes.Length..], value => Assert.Equal(0, value));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void EncryptPapPassword_RejectsEmptyPassword(string? password)
    {
        var authenticator = new byte[16];

        Assert.Throws<ArgumentException>(() =>
            RadiusClientService.EncryptPapPassword(password!, authenticator, TestSecret));
    }

    [Fact]
    public void EncryptPapPassword_RejectsMoreThan128Utf8Bytes()
    {
        var authenticator = new byte[16];

        Assert.Throws<ArgumentException>(() =>
            RadiusClientService.EncryptPapPassword(new string('x', 129), authenticator, TestSecret));
        Assert.Throws<ArgumentException>(() =>
            RadiusClientService.EncryptPapPassword(new string('é', 65), authenticator, TestSecret));
    }

    [Fact]
    public void EncryptPapPassword_AcceptsExactly128Utf8Bytes()
    {
        var authenticator = new byte[16];
        var password = new string('é', 64);

        var encrypted = RadiusClientService.EncryptPapPassword(password, authenticator, TestSecret);

        Assert.Equal(128, Convert.FromBase64String(encrypted).Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(17)]
    public void EncryptPapPassword_RejectsInvalidAuthenticator(int length)
    {
        Assert.Throws<ArgumentException>(() =>
            RadiusClientService.EncryptPapPassword("password", new byte[length], TestSecret));
        Assert.Throws<ArgumentException>(() =>
            RadiusClientService.EncryptPapPassword("password", null!, TestSecret));
    }

    [Fact]
    public void CoaRequest_UsesRfc5176MessageAuthenticatorAndRequestAuthenticator()
    {
        const string secret = "سرّ-اختبار";
        var request = RadiusCoaService.BuildCoaRequest(40, 7, "alice", "router-a", secret);
        var secretBytes = Encoding.UTF8.GetBytes(secret);

        // المصادق العشوائي يبقى في الحزمة، لكن HMAC الـMA يُحسب عليه مُصفَّراً.
        // القياسُ الحيّ على RB5009/7.25: الحسابُ بالعرفِ الكاملِ مرّ إحدى عشرةَ مرةً
        // بلا ردٍّ والجلسةُ قائمة، والحسابُ بمصادقٍ مُصفَّرٍ جاءَ منه Disconnect-ACK
        // فقطعَ الجلسة — وهو ما يرسله radclient. فلا يُعادُ هذا إلى العرفِ الكامل.
        var zeroed = (byte[])request.Clone();
        Array.Clear(zeroed, zeroed.Length - 16, 16);
        Array.Clear(zeroed, 4, 16);

        using var hmac = new HMACMD5(secretBytes);
        var expectedMac = hmac.ComputeHash(zeroed);

        Assert.Equal(request.Length, (request[2] << 8) | request[3]);
        Assert.Equal(expectedMac, request[^16..]);
        Assert.NotEqual(new byte[16], request[4..20]);
        Assert.NotEqual(request[4..20], RadiusCoaService.BuildCoaRequest(40, 7, "alice", "router-a", secret)[4..20]);

        var fullAuthenticatorVariant = (byte[])request.Clone();
        Array.Clear(fullAuthenticatorVariant, fullAuthenticatorVariant.Length - 16, 16);
        Assert.NotEqual(hmac.ComputeHash(fullAuthenticatorVariant), request[^16..]);
    }

    [Fact]
    public void CoaRequest_PreservesUtf8UsernameAndNasIdentifier()
    {
        const string username = "مشترك-عربي-🙂";
        const string nasIdentifier = "راوتر-دمشق-١";
        var request = RadiusCoaService.BuildCoaRequest(40, 7, username, nasIdentifier, TestSecret);

        Assert.Equal(username, ReadCoaTextAttribute(request, RadiusCoaService.AttrUserName));
        Assert.Equal(nasIdentifier, ReadCoaTextAttribute(request, RadiusCoaService.AttrNasIdentifier));
        Assert.Equal(request.Length, (request[2] << 8) | request[3]);
    }

    [Fact]
    public void CoaRequest_RejectsMissingOrOversizedUtf8Attributes()
    {
        Assert.Throws<ArgumentException>(() => RadiusCoaService.BuildCoaRequest(40, 7, null, null, TestSecret));
        Assert.Throws<ArgumentException>(() => RadiusCoaService.BuildCoaRequest(40, 7, " ", null, TestSecret));
        Assert.Throws<ArgumentException>(() => RadiusCoaService.BuildCoaRequest(40, 7, new string('x', 254), null, TestSecret));
        Assert.Throws<ArgumentException>(() => RadiusCoaService.BuildCoaRequest(40, 7, new string('س', 127), null, TestSecret));
        Assert.Throws<ArgumentException>(() => RadiusCoaService.BuildCoaRequest(40, 7, "alice", new string('س', 127), TestSecret));
        Assert.Throws<ArgumentException>(() => RadiusCoaService.BuildCoaRequest(40, 7, "alice", null, ""));
    }

    [Fact]
    public void VerifyCoaResponseAuthenticator_AcceptsRfcMd5AndRejectsTampering()
    {
        const string secret = "سرّ-اختبار";
        var request = RadiusCoaService.BuildCoaRequest(40, 7, "alice", "router-a", secret);
        var requestAuthenticator = request[4..20];
        var response = new byte[20];
        response[0] = 41;
        response[1] = 7;
        response[2] = 0;
        response[3] = 20;

        using var md5 = MD5.Create();
        var authenticator = md5.ComputeHash(response.AsSpan(0, 4).ToArray()
            .Concat(requestAuthenticator).Concat(Encoding.UTF8.GetBytes(secret)).ToArray());
        authenticator.CopyTo(response, 4);

        Assert.True(RadiusCoaService.VerifyResponseAuthenticator(response, requestAuthenticator, secret));
        Assert.False(RadiusCoaService.VerifyResponseAuthenticator(response, requestAuthenticator, "wrong-secret"));
        Assert.False(RadiusCoaService.VerifyResponseAuthenticator(response, new byte[16], secret));

        response[^1] ^= 1;
        Assert.False(RadiusCoaService.VerifyResponseAuthenticator(response, requestAuthenticator, secret));

        response[^1] ^= 1;
        response[3] = 19;
        Assert.False(RadiusCoaService.VerifyResponseAuthenticator(response, requestAuthenticator, secret));
    }

    [Fact]
    public void VerifyCoaResponseAuthenticator_ValidatesMessageAuthenticatorWhenPresent()
    {
        const string secret = "سرّ-اختبار";
        var request = RadiusCoaService.BuildCoaRequest(40, 7, "alice", "router-a", secret);
        var requestAuthenticator = request[4..20];
        var response = new byte[38];
        response[0] = 41;
        response[1] = 7;
        response[2] = 0;
        response[3] = (byte)response.Length;
        response[20] = RadiusCoaService.AttrMessageAuthenticator;
        response[21] = 18;

        using var hmac = new HMACMD5(Encoding.UTF8.GetBytes(secret));
        var maInput = response.AsSpan(0, 4).ToArray()
            .Concat(requestAuthenticator)
            .Concat(response.AsSpan(20).ToArray())
            .ToArray();
        var messageAuthenticator = hmac.ComputeHash(maInput);
        messageAuthenticator.CopyTo(response, 22);

        using var md5 = MD5.Create();
        var responseAuthenticator = md5.ComputeHash(response.AsSpan(0, 4).ToArray()
            .Concat(requestAuthenticator)
            .Concat(response.AsSpan(20).ToArray())
            .Concat(Encoding.UTF8.GetBytes(secret))
            .ToArray());
        responseAuthenticator.CopyTo(response, 4);

        Assert.True(RadiusCoaService.VerifyResponseAuthenticator(response, requestAuthenticator, secret));

        response[22] ^= 1;
        var tamperedAuthInput = response.AsSpan(0, 4).ToArray()
            .Concat(requestAuthenticator)
            .Concat(response.AsSpan(20).ToArray())
            .Concat(Encoding.UTF8.GetBytes(secret))
            .ToArray();
        md5.ComputeHash(tamperedAuthInput).CopyTo(response, 4);

        Assert.False(RadiusCoaService.VerifyResponseAuthenticator(response, requestAuthenticator, secret));
    }

    [Fact]
    public void VerifyCoaResponseAuthenticator_RejectsDuplicateMessageAuthenticator()
    {
        const string secret = "سرّ-اختبار";
        var request = RadiusCoaService.BuildCoaRequest(40, 7, "alice", "router-a", secret);
        var requestAuthenticator = request[4..20];
        var response = new byte[56];
        response[0] = 41;
        response[1] = 7;
        response[2] = 0;
        response[3] = (byte)response.Length;
        response[20] = RadiusCoaService.AttrMessageAuthenticator;
        response[21] = 18;
        response[38] = RadiusCoaService.AttrMessageAuthenticator;
        response[39] = 18;

        using var md5 = MD5.Create();
        var authInput = response.AsSpan(0, 4).ToArray()
            .Concat(requestAuthenticator)
            .Concat(response.AsSpan(20).ToArray())
            .Concat(Encoding.UTF8.GetBytes(secret))
            .ToArray();
        md5.ComputeHash(authInput).CopyTo(response, 4);

        Assert.False(RadiusCoaService.VerifyResponseAuthenticator(response, requestAuthenticator, secret));
    }

    [Fact]
    public void VerifyCoaResponseAuthenticator_RejectsHmacMd5Construction()
    {
        var requestAuthenticator = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        var response = new byte[20];
        response[0] = 41;
        response[1] = 7;
        response[3] = 20;

        using var hmac = new HMACMD5(Encoding.UTF8.GetBytes(TestSecret));
        var authenticator = hmac.ComputeHash(response.AsSpan(0, 4).ToArray()
            .Concat(requestAuthenticator).ToArray());
        authenticator.CopyTo(response, 4);

        Assert.False(RadiusCoaService.VerifyResponseAuthenticator(response, requestAuthenticator, TestSecret));
    }

    private static string ReadCoaTextAttribute(byte[] packet, byte type)
    {
        for (var position = 20; position < packet.Length;)
        {
            var length = packet[position + 1];
            if (packet[position] == type)
                return Encoding.UTF8.GetString(packet, position + 2, length - 2);
            position += length;
        }
        throw new InvalidOperationException($"CoA attribute {type} was not found.");
    }

    private static RadiusPacket CreatePacket()
    {
        var authenticator = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        return new RadiusPacket
        {
            Code = RadiusCode.AccessRequest,
            Identifier = 42,
            Authenticator = authenticator,
            Attributes = new Dictionary<byte, string>
            {
                [1] = "alice",
                [2] = RadiusClientService.EncryptPapPassword("pässwörd-🙂-秘密", authenticator, TestSecret),
                [6] = Convert.ToBase64String(new byte[] { 0, 0, 0, 1 }),
                [18] = string.Empty
            }
        };
    }

    private static byte[] CreateHeader(byte code = 1, int actualLength = 20, int declaredLength = 20)
    {
        var bytes = new byte[actualLength];
        bytes[0] = code;
        bytes[1] = 42;
        bytes[2] = (byte)(declaredLength >> 8);
        bytes[3] = (byte)(declaredLength & 0xFF);
        for (var i = 4; i < Math.Min(actualLength, 20); i++)
            bytes[i] = (byte)i;
        return bytes;
    }

    private static byte[] DecryptPap(byte[] ciphertext, byte[] requestAuthenticator, string secret)
    {
        var secretBytes = Encoding.UTF8.GetBytes(secret);
        var plaintext = new byte[ciphertext.Length];
        var previous = requestAuthenticator;
        using var md5 = MD5.Create();

        for (var offset = 0; offset < ciphertext.Length; offset += 16)
        {
            var hash = md5.ComputeHash(secretBytes.Concat(previous).ToArray());
            for (var i = 0; i < 16; i++)
                plaintext[offset + i] = (byte)(ciphertext[offset + i] ^ hash[i]);
            previous = ciphertext.Skip(offset).Take(16).ToArray();
        }

        return plaintext;
    }
}
