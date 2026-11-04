using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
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
