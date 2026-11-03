using System.Net;
using System.Net.Sockets;
using System.Text;
using Sol.Core.Diagnostics;
using Sol.Infrastructure.Mihomo;

namespace Sol.Foundation.Tests;

public sealed class MihomoDiagnosticsTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    [Theory]
    [InlineData("{\"meta\":true,\"version\":\"v1.19.test\"}", EngineReadinessStatus.Available)]
    [InlineData("{\"meta\":false,\"version\":\"clash\"}", EngineReadinessStatus.Incompatible)]
    [InlineData("{\"meta\":true}", EngineReadinessStatus.InvalidResponse)]
    [InlineData("{\"meta\":true,\"version\":3}", EngineReadinessStatus.InvalidResponse)]
    [InlineData("{\"version\":\"v1\"}", EngineReadinessStatus.InvalidResponse)]
    [InlineData("[]", EngineReadinessStatus.InvalidResponse)]
    [InlineData("not json", EngineReadinessStatus.InvalidResponse)]
    public async Task ValidatesActualVersionProtocol(string body, EngineReadinessStatus expected)
    {
        using var diagnostics = new MihomoDiagnostics(new Handler((request, _) =>
        {
            Assert.Equal("http://127.0.0.1:9090/version", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer test-secret", request.Headers.Authorization!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }));
        var result = await diagnostics.CheckAsync(9090, "test-secret", default);
        Assert.Equal(expected, result.Status);
    }

    [Theory]
    [InlineData(401, EngineReadinessStatus.Unauthorized)]
    [InlineData(403, EngineReadinessStatus.Unauthorized)]
    [InlineData(500, EngineReadinessStatus.Unavailable)]
    [InlineData(302, EngineReadinessStatus.Unavailable)]
    public async Task HttpFailuresDoNotReportReady(int code, EngineReadinessStatus expected)
    {
        using var diagnostics = new MihomoDiagnostics(new Handler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)code))));
        Assert.Equal(expected, (await diagnostics.CheckAsync(9090, "", default)).Status);
    }

    [Fact]
    public async Task OversizedResponseIsRejected()
    {
        using var diagnostics = new MihomoDiagnostics(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(new string('a', 5000)) })));
        Assert.Equal(EngineReadinessStatus.InvalidResponse, (await diagnostics.CheckAsync(9090, "", default)).Status);
    }

    [Fact]
    public async Task CancellationIsNotReportedAsTimeoutOrSuccess()
    {
        using var cancellation = new CancellationTokenSource();
        using var diagnostics = new MihomoDiagnostics(new Handler(async (_, token) =>
        {
            cancellation.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => diagnostics.CheckAsync(9090, "", cancellation.Token));
    }

    [Fact]
    public async Task UnresponsiveControllerHasBoundedDeadline()
    {
        using var diagnostics = new MihomoDiagnostics(new Handler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }));
        Assert.Equal(EngineReadinessStatus.TimedOut, (await diagnostics.CheckAsync(9090, "", default)).Status);
    }

    [Fact]
    public async Task RealLoopbackTransportReadsVersionWithoutChangingNetworkSettings()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serve = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(deadline.Token);
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            Assert.Equal("GET /version HTTP/1.1", await reader.ReadLineAsync(deadline.Token));
            string? line;
            var headers = new List<string>();
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(deadline.Token))) headers.Add(line);
            Assert.Contains("Authorization: Bearer local-secret", headers);
            var body = "{\"meta\":true,\"version\":\"loopback-test\"}";
            var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
            await stream.WriteAsync(response, deadline.Token);
        }, deadline.Token);
        using var diagnostics = new MihomoDiagnostics();
        var result = await diagnostics.CheckAsync(port, "local-secret", deadline.Token);
        await serve;
        Assert.Equal(new EngineReadiness(EngineReadinessStatus.Available, "loopback-test"), result);
    }
}
