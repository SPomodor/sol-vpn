using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net;
using System.Net.Sockets;
using Sol.Core.Connections;

namespace Sol.Infrastructure.Mihomo;

public sealed class MihomoControl : IMihomoControl, IDisposable
{
    public async Task<IReadOnlyList<ProxyRuntime>> ReadProxyRuntimeAsync(int port, string secret, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(port, secret, HttpMethod.Get, "/proxies", null, 5000, cancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        if (!json.RootElement.TryGetProperty("proxies", out var proxies) || proxies.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("mihomo не вернул состояние серверов.");
        var result = new List<ProxyRuntime>();
        foreach (var proxy in proxies.EnumerateObject())
        {
            if (result.Count >= 12000) throw new InvalidOperationException("Слишком большой список серверов mihomo.");
            var value = proxy.Value;int? delay = null;bool? alive = null;string? selected = null;
            if (value.TryGetProperty("now", out var current) && current.ValueKind == JsonValueKind.String) selected = current.GetString();
            if (value.TryGetProperty("alive", out var status) && status.ValueKind is JsonValueKind.True or JsonValueKind.False) alive = status.GetBoolean();
            if (value.TryGetProperty("history", out var history) && history.ValueKind == JsonValueKind.Array && history.GetArrayLength() > 0 &&
                history[history.GetArrayLength() - 1].TryGetProperty("delay", out var last) && last.TryGetInt32(out var milliseconds) && milliseconds > 0) delay = milliseconds;
            result.Add(new(proxy.Name, selected, delay, alive));
        }
        return result;
    }
    private readonly HttpClient _client = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(3), MaxResponseHeadersLength = 16 }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 20 * 1024 * 1024 };
    public async Task VerifyListenersAsync(int port, string secret, int mixedPort, bool tun, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            while (true)
            {
                using var response = await SendAsync(port, secret, HttpMethod.Get, "/configs", null, 3000, deadline.Token);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
                var root = json.RootElement;
                // API flags alone can survive listener failures; also verify SOCKS and Windows TUN routes.
                if (root.TryGetProperty("mixed-port", out var mixed) && mixed.TryGetInt32(out var actualPort) && actualPort == mixedPort &&
                    root.TryGetProperty("tun", out var device) && device.TryGetProperty("enable", out var enabled) &&
                    enabled.ValueKind is JsonValueKind.True or JsonValueKind.False && enabled.GetBoolean() == tun &&
                    (!tun || (device.TryGetProperty("device", out var name) && name.GetString() == "SOL-TUN" && Windows.TunReadiness.IsReady())) &&
                    await ProxyListenerReadyAsync(mixedPort, deadline.Token).ConfigureAwait(false)) return;
                await Task.Delay(100, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new InvalidOperationException("mihomo не подтвердил рабочий порт прокси или TUN. Проверьте журнал и права доступа."); }
    }
    private static async Task<bool> ProxyListenerReadyAsync(int port, CancellationToken token)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);probe.CancelAfter(TimeSpan.FromMilliseconds(750));
        try
        {
            using var socket = new TcpClient(AddressFamily.InterNetwork);
            await socket.ConnectAsync(IPAddress.Loopback, port, probe.Token).ConfigureAwait(false);
            var stream = socket.GetStream();await stream.WriteAsync(new byte[] { 5, 1, 0 }, probe.Token).ConfigureAwait(false);
            var response = new byte[2];await stream.ReadExactlyAsync(response, probe.Token).ConfigureAwait(false);
            return response[0] == 5 && response[1] == 0;
        }
        catch (Exception error) when (error is SocketException or IOException) { return false; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
    }
    public async Task SelectAsync(int port, string secret, string engineName, CancellationToken cancellationToken)
    {
        await SelectGroupAsync(port, secret, "PROXY", engineName, cancellationToken);
    }
    public async Task SelectGroupAsync(int port, string secret, string groupName, string memberName, CancellationToken cancellationToken)
    {
        var path = "/proxies/" + Uri.EscapeDataString(groupName);
        async Task<string?> Current()
        {
            using var response = await SendAsync(port, secret, HttpMethod.Get, path, null, 5000, cancellationToken);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return json.RootElement.TryGetProperty("now", out var value) ? value.GetString() : null;
        }
        if (await Current() == memberName) return;
        using (var response = await SendAsync(port, secret, HttpMethod.Put, path, new { name = memberName }, 5000, cancellationToken)) { }
        if (await Current() != memberName) throw new InvalidOperationException("mihomo не подтвердил выбор сервера в группе.");
        using var connections = await SendAsync(port, secret, HttpMethod.Get, "/connections", null, 5000, cancellationToken);
        using var document = JsonDocument.Parse(await connections.Content.ReadAsStringAsync(cancellationToken));
        if (document.RootElement.TryGetProperty("connections", out var rows) && rows.ValueKind == JsonValueKind.Array)
            foreach (var connection in rows.EnumerateArray())
                if (connection.TryGetProperty("chains", out var chains) && chains.ValueKind == JsonValueKind.Array &&
                    chains.EnumerateArray().Any(chain => chain.GetString() == groupName) && connection.TryGetProperty("id", out var id) && id.GetString() is { } connectionId)
                {
                    using var closed = await SendAsync(port, secret, HttpMethod.Delete, "/connections/" + Uri.EscapeDataString(connectionId), null, 5000, cancellationToken);
                }
    }
    public async Task SetTunAsync(int port, string secret, bool enabled, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(port, secret, HttpMethod.Patch, "/configs", new { tun = new { enable = enabled } }, 30000, cancellationToken);
    }
    public async Task ReloadAsync(int port, string secret, string configuration, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(port, secret, HttpMethod.Put, "/configs?force=false", new { payload = configuration }, 30000, cancellationToken);
    }
    public async Task VerifyRuleProvidersAsync(int port, string secret, IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        if (names.Count == 0) return;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            while (true)
            {
                using var response = await SendAsync(port, secret, HttpMethod.Get, "/providers/rules", null, 5000, deadline.Token);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
                if (json.RootElement.TryGetProperty("providers", out var providers) && names.All(name => providers.TryGetProperty(name, out var p) &&
                    p.TryGetProperty("updatedAt", out var updated) && updated.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(updated.GetString(), out var time) && time.Year > 1)) return;
                await Task.Delay(1000, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new InvalidOperationException("mihomo не загрузил обязательные наборы правил подписки. Проверьте сеть и журнал."); }
    }
    public async Task<int> DelayAsync(int port, string secret, string engineName, string url, int timeoutMs, CancellationToken cancellationToken)
    {
        var path = $"/proxies/{Uri.EscapeDataString(engineName)}/delay?url={Uri.EscapeDataString(url)}&timeout={timeoutMs}";
        using var response = await SendAsync(port, secret, HttpMethod.Get, path, null, timeoutMs + 2000, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (text.Length > 4096) throw new InvalidOperationException("Недопустимый ответ проверки задержки.");
        using var json = JsonDocument.Parse(text);
        if (!json.RootElement.TryGetProperty("delay", out var delay) || !delay.TryGetInt32(out var value) || value < 0)
            throw new InvalidOperationException("mihomo не вернул задержку сервера.");
        return value;
    }
    private async Task<HttpResponseMessage> SendAsync(int port, string secret, HttpMethod method, string path, object? body, int timeoutMs, CancellationToken token)
    {
        if (port is < 1 or > 65535 || secret.Any(char.IsControl)) throw new ArgumentException("Некорректный контроллер.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeoutMs);
        using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{port}" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        if (body is not null) request.Content = JsonContent.Create(body);
        try
        {
            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            { var code = (int)response.StatusCode; response.Dispose(); throw new InvalidOperationException($"API mihomo вернул HTTP {code}."); }
            return response;
        }
        catch (HttpRequestException) { throw new InvalidOperationException("Потеряна связь с API mihomo."); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new InvalidOperationException("API mihomo не ответил вовремя."); }
    }
    public void Dispose() => _client.Dispose();
}
