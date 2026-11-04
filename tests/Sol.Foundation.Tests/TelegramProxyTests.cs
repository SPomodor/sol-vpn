using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Sol.Infrastructure.Telegram;

namespace Sol.Foundation.Tests;

public class TelegramProxyTests
{
    [Theory]
    [InlineData("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", 101)]
    [InlineData("invalid", 0)]
    [InlineData("", 0)]
    public async Task WebSocketUpgradeAuthenticatesServerResponse(string accept, int expected)
    {
        var response = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: keep-alive, Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n";
        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(response));
        Assert.Equal(expected, await TgWebSocket.ReadUpgradeAsync(stream, "dGhlIHNhbXBsZSBub25jZQ==", TimeSpan.FromSeconds(1), CancellationToken.None));
    }
    [Fact]
    public async Task TruncatedUpgradeDoesNotEstablishWebSocket()
    {
        using var stream = new MemoryStream("HTTP/1.1 101 Switching Protocols\r\n"u8.ToArray());
        Assert.Equal(0, await TgWebSocket.ReadUpgradeAsync(stream, "key", TimeSpan.FromSeconds(1), CancellationToken.None));
    }

    [Theory]
    [InlineData("Set-Cookie: a=1\r\nSet-Cookie: b=2\r\n", 101)]
    [InlineData("Connection: keep-alive\r\n", 101)]
    [InlineData("Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=\r\n", 0)]
    [InlineData("Sec-WebSocket-Extensions: permessage-deflate\r\n", 0)]
    public async Task RepeatedHttpHeadersAreAllowedButHandshakeAmbiguityIsRejected(string extra, int expected)
    {
        var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=\r\n" + extra + "\r\n";
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(response));
        Assert.Equal(expected, await TgWebSocket.ReadUpgradeAsync(stream, "dGhlIHNhbXBsZSBub25jZQ==", TimeSpan.FromSeconds(1), default));
    }

    [Fact]
    public async Task MtprotoRelayRetainsOriginalCertificatePolicyAndAcceptsLegalRepeatedHeaders()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));var token = deadline.Token;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=relay.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5));
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync(token);
            using var tls = new SslStream(tcp.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, token);
            var headers = new StringBuilder();var one = new byte[1];
            while (!headers.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                await tls.ReadExactlyAsync(one, token);headers.Append((char)one[0]);
                if (headers.Length > 8192) throw new InvalidDataException();
            }
            var clientKey = headers.ToString().Split("\r\n").Single(line => line.StartsWith("Sec-WebSocket-Key:", StringComparison.Ordinal))[18..].Trim();
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(clientKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await tls.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSet-Cookie: a=1\r\nSet-Cookie: b=2\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"), token);
            await tls.FlushAsync(token);
        }, token);
        var result = await TgWebSocket.ConnectAsync("127.0.0.1", "kws2.relay.test", TimeSpan.FromSeconds(5), ct: token, port: port);
        using var socket = result.Ws;
        await server;
        Assert.True(result.Ok, $"{result.Stage}: {result.Error}");
    }
    [Fact] public void AesCtrMatchesNistVectorAndKeepsStateAcrossChunks()
    {
        var key = Convert.FromHexString("603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4");
        var iv = Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff");
        var plain = Convert.FromHexString("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e51");
        var expected = Convert.FromHexString("601ec313775789a5b7a7f504bbf3d228f443e3ca4d62b59aca84e990cacaf5c5");
        using var cipher = new AesCtr(key, iv);
        var actual = cipher.Update(plain[..7]).Concat(cipher.Update(plain[7..19])).Concat(cipher.Update(plain[19..])).ToArray();
        Assert.Equal(expected, actual);
    }
    [Theory] [InlineData(2)] [InlineData(-2)] [InlineData(4)] public void ObfuscatedHandshakeAuthenticatesSecretAndMediaLane(int dc)
    {
        var secret = TgProxyProto.RandomBytes(16);var init = TgProxyProto.GenerateClientInit(TgProxyProto.ProtoTagSecure, dc, secret);
        var decoded = TgProxyProto.TryHandshake(init, secret);Assert.NotNull(decoded);Assert.Equal(Math.Abs(dc), decoded.Value.dc);Assert.Equal(dc < 0, decoded.Value.isMedia);
        Assert.Null(TgProxyProto.TryHandshake(init, TgProxyProto.RandomBytes(16)));Assert.Null(TgProxyProto.TryHandshake(new byte[5], secret));
    }
    [Fact] public void SplitterPreservesPartialPacketsAndCiphertext()
    {
        var init = TgProxyProto.GenerateRelayInit(TgProxyProto.ProtoTagIntermediate, 2);
        using var enc = new AesCtr(init[8..40], init[40..56]);enc.Update(new byte[64]);
        var plain = new byte[28];BinaryPrimitives.WriteInt32LittleEndian(plain, 8);BinaryPrimitives.WriteInt32LittleEndian(plain.AsSpan(12), 12);
        var cipher = enc.Update(plain);using var splitter = new MsgSplitter(init, TgProxyProto.ProtoIntermediateInt);
        Assert.Empty(splitter.Split(cipher[..3]));var pieces = splitter.Split(cipher[3..]);Assert.Equal(2, pieces.Count);Assert.Equal(cipher[..12], pieces[0]);Assert.Equal(cipher[12..], pieces[1]);Assert.Empty(splitter.Flush());
    }
    [Fact] public async Task WebSocketReassemblesFragmentedMedia()
    {
        using var stream = new MemoryStream(new byte[] { 0x02, 3, 1, 2, 3, 0x80, 3, 4, 5, 6 });using var ws = TgWebSocket.OverStream(stream);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, await ws.RecvAsync(CancellationToken.None));Assert.Equal(1, ws.AssembledMessages);
    }
    [Fact] public async Task StopClosesIdleClientAndReleasesLoopbackPortWithoutSecretInLog()
    {
        using var service = new TelegramProxyService();service.Configure(FreePort(), null);var logs = new List<string>();service.LogLine += logs.Add;
        Assert.True(service.Start());var port = service.Port;using var client = new TcpClient();await client.ConnectAsync(IPAddress.Loopback, port);
        for (var i = 0; i < 100 && service.ActiveConnections == 0; i++) await Task.Delay(10);
        Assert.Equal(1, service.ActiveConnections);service.Stop();
        var read = await client.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(2));Assert.Equal(0, read);
        for (var i = 0; i < 100 && service.ActiveConnections > 0; i++) await Task.Delay(10);
        Assert.Equal(0, service.ActiveConnections);var listener = new TcpListener(IPAddress.Loopback, port);listener.Start();listener.Stop();
        Assert.DoesNotContain(logs, line => line.Contains(service.SecretHex));
    }
    [Fact] public void BusyPortFallsBackToFreePort()
    {
        var port = FreePort();var occupied = new TcpListener(IPAddress.Loopback, port);occupied.Start();
        try { using var service = new TelegramProxyService();service.Configure(port, null);Assert.True(service.Start());Assert.NotEqual(port, service.Port);Assert.Contains("port=" + service.Port, service.ProxyLink); }
        finally { occupied.Stop(); }
    }
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("front.example")]
    public async Task UpstreamThatUpgradesThenClosesBeforeResponseIsExcluded(string? front)
    {
        var balancer = new CfProxyBalancer();
        using var service = new TelegramProxyService((_, _, _) =>
            Task.FromResult<(TgWebSocket Ws, string? FrontId)?>( (TgWebSocket.OverStream(new MemoryStream()), front) ), balancer);
        service.Configure(FreePort(), null);Assert.True(service.Start());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await service.BridgeSelfTestAsync(2, timeout.Token);
        Assert.DoesNotContain("МОСТ OK", result);
        for (var i = 0; i < 100 && !balancer.IsCooling(2, front ?? CfProxyBalancer.DirectKey); i++) await Task.Delay(10);
        Assert.True(balancer.IsCooling(2, front ?? CfProxyBalancer.DirectKey));
        if (front is null) Assert.Equal(DirectTicket.Skip, balancer.TryBeginDirect(2));
    }
}
