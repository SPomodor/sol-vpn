using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Sol.Core.Diagnostics;

namespace Sol.Infrastructure.Mihomo;

public sealed class MihomoDiagnostics : IMihomoDiagnostics, IDisposable
{
    private readonly HttpClient _client;
    public MihomoDiagnostics() : this(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(2),
        MaxResponseHeadersLength = 16
    }) { }

    public MihomoDiagnostics(HttpMessageHandler handler)
    {
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<EngineReadiness> CheckAsync(int port, string secret, CancellationToken cancellationToken)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (secret is null || secret.Length > 4096 || secret.Any(char.IsControl)) throw new ArgumentException("Invalid API secret.");
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        // Literal loopback prevents DNS rebinding; redirects and system proxy are disabled.
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/version");
        if (secret.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new(EngineReadinessStatus.Unauthorized);
            if (!response.IsSuccessStatusCode) return new(EngineReadinessStatus.Unavailable);
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            // Bound body size even when Content-Length is missing or dishonest.
            var buffer = new byte[4097];
            var count = 0;
            while (count < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(count), deadline.Token).ConfigureAwait(false);
                if (read == 0) break;
                count += read;
            }
            if (count == buffer.Length) return new(EngineReadinessStatus.InvalidResponse);
            using var json = JsonDocument.Parse(buffer.AsMemory(0, count));
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("meta", out var meta) ||
                meta.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return new(EngineReadinessStatus.InvalidResponse);
            if (!meta.GetBoolean()) return new(EngineReadinessStatus.Incompatible);
            if (!json.RootElement.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.String)
                return new(EngineReadinessStatus.InvalidResponse);
            var text = version.GetString();
            if (string.IsNullOrWhiteSpace(text) || text.Length > 128 || text.Any(char.IsControl))
                return new(EngineReadinessStatus.InvalidResponse);
            return new(EngineReadinessStatus.Available, text);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return new(EngineReadinessStatus.TimedOut); }
        catch (HttpRequestException) { return new(EngineReadinessStatus.Unavailable); }
        catch (IOException) { return new(EngineReadinessStatus.Unavailable); }
        catch (JsonException) { return new(EngineReadinessStatus.InvalidResponse); }
    }

    public void Dispose() => _client.Dispose();
}
