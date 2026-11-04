using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace Sol.Infrastructure.Zapret;

public static class DetailedServiceProbes
{
    public static bool IsDiscord(string host) => host.Contains("discord", StringComparison.OrdinalIgnoreCase) || host == "challenges.cloudflare.com";
    public static ServiceProbeTarget[] Targets(ProbeScope scope) => ServiceProbes.Targets.Where(t => scope == ProbeScope.Both || IsDiscord(t.Domain) == (scope == ProbeScope.Discord)).ToArray();
    public static async Task<HostProbeResult[]> RunAsync(ProbeScope scope = ProbeScope.Both, IProgress<HostProbeResult>? progress = null, CancellationToken cancellationToken = default)
        => await RunTimedAsync(scope, progress, cancellationToken, null);
    public static async Task<HostProbeResult[]> RunTimedAsync(ProbeScope scope, IProgress<HostProbeResult>? progress, CancellationToken cancellationToken, TimeSpan? timeout)
    {
        using var gate = new SemaphoreSlim(4);
        return await Task.WhenAll(Targets(scope).Select(async target =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var tls12 = TlsAsync(target.Domain, SslProtocols.Tls12, cancellationToken, timeout);
                var tls13 = TlsAsync(target.Domain, SslProtocols.Tls13, cancellationToken, timeout);
                var http = ReachAsync(target.Domain, cancellationToken, timeout);
                await Task.WhenAll(tls12, tls13, http);
                var result = new HostProbeResult(target.Domain, tls12.Result, tls13.Result, http.Result);progress?.Report(result);return result;
            }
            finally { gate.Release(); }
        }));
    }
    public static async Task<ProbeSignal> TlsAsync(string host, SslProtocols protocol, CancellationToken ct, TimeSpan? timeoutLimit = null)
    {
        // Schannel TLS 1.3 requires Windows 11 / Server 2022. Unsupported is excluded from ranking.
        if (protocol == SslProtocols.Tls13 && OperatingSystem.IsWindows() && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            return new(ProbeOutcome.Unsupported, "TLS 1.3 не поддерживается этой версией Windows");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(timeoutLimit ?? TimeSpan.FromSeconds(5));
        try
        {
            using var tcp = new TcpClient();await tcp.ConnectAsync(host, 443, timeout.Token);
            using var ssl = new SslStream(tcp.GetStream());
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host, EnabledSslProtocols = protocol }, timeout.Token);
            return new(ProbeOutcome.Passed, protocol.ToString());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(ProbeOutcome.Timeout, $"Таймаут TLS: {(timeoutLimit ?? TimeSpan.FromSeconds(5)).TotalSeconds:0.#} с"); }
        catch (PlatformNotSupportedException) { return new(ProbeOutcome.Unsupported, "Протокол не поддерживается системой"); }
        catch (AuthenticationException) { return new(ProbeOutcome.Failed, "TLS: рукопожатие или сертификат"); }
        catch (SocketException e) { return new(ProbeOutcome.Failed, e.SocketErrorCode == SocketError.HostNotFound ? "Ошибка DNS" : "Ошибка TCP"); }
        catch (IOException) { return new(ProbeOutcome.Failed, "Соединение оборвалось при TLS"); }
    }
    public static async Task<ProbeSignal> ReachAsync(string host, CancellationToken ct, TimeSpan? timeoutLimit = null)
    {
        using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = timeoutLimit ?? TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.Zero };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var url = host == "discord.com" ? "https://discord.com/login" : $"https://{host}/";
        return await ReadPageAsync(client, host, url, ct, timeoutLimit);
    }
    public static async Task<ProbeSignal> ReadPageAsync(HttpClient client, string host, string url, CancellationToken ct, TimeSpan? timeoutLimit = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(timeoutLimit ?? TimeSpan.FromSeconds(8));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/126.0.0.0 Safari/537.36 SOL/0.8");
            request.Headers.Accept.ParseAdd("text/html,application/json,*/*");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var body = new MemoryStream();var buffer = new byte[8192];
            while (body.Length < 65536)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, 65536 - body.Length)), timeout.Token);
                if (count == 0) break;body.Write(buffer, 0, count);
            }
            var content = Encoding.UTF8.GetString(body.ToArray());
            return ValidatePage(host, (int)response.StatusCode, content, response.Version);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(ProbeOutcome.Timeout, $"Таймаут страницы: {(timeoutLimit ?? TimeSpan.FromSeconds(8)).TotalSeconds:0.#} с"); }
        catch (HttpRequestException e) { return new(ProbeOutcome.Failed, e.HttpRequestError == HttpRequestError.NameResolutionError ? "Ошибка DNS" : e.HttpRequestError == HttpRequestError.SecureConnectionError ? "Ошибка TLS" : "Соединение/чтение страницы прервано"); }
        catch (IOException) { return new(ProbeOutcome.Failed, "Ответ оборвался при чтении страницы"); }
    }
    public static ProbeSignal ValidatePage(string host, int status, string content, Version? version = null)
    {
        var blocks = new[] { "доступ ограничен", "ресурс заблокирован", "доступ заблокирован", "warning.rt.ru", "eais.rkn.gov.ru" };
        if (blocks.Any(m => content.Contains(m, StringComparison.OrdinalIgnoreCase))) return new(ProbeOutcome.Failed, "Обнаружена страница блокировки");
        var marker = host == "discord.com" ? "discord" : host == "www.youtube.com" ? "ytcfg" : null;
        if (status is >= 300 and < 400) return new(ProbeOutcome.Passed, $"HTTP {status}: редирект получен; HTTP/{version}");
        if (marker != null && (status is < 200 or >= 300 || !content.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            return new(ProbeOutcome.Failed, $"HTTP {status}: нет признака настоящей страницы");
        return new(ProbeOutcome.Passed, $"HTTP {status}, тело прочитано; HTTP/{version}" + (marker == null ? " (ответ адреса)" : " (страница подтверждена)"));
    }
}
