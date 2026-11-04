using System.Diagnostics;
using System.Net;

namespace Sol.Infrastructure.Zapret;

public sealed record ServiceProbeTarget(string Domain, string Url);
public sealed record ServiceProbeResult(string Domain, int? HttpStatus, string Detail, long Milliseconds)
{
    public bool Responded => HttpStatus.HasValue;
    public string Status => HttpStatus.HasValue ? $"HTTP {HttpStatus} · {Milliseconds} мс" : Detail;
}

public static class ServiceProbes
{
    public static IReadOnlyList<ServiceProbeTarget> Targets { get; } = Array.AsReadOnly(new[]
    {
        new ServiceProbeTarget("discord.com", "https://discord.com/api/v10/gateway"),
        new("gateway.discord.gg", "https://gateway.discord.gg/"),
        new("cdn.discordapp.com", "https://cdn.discordapp.com/"),
        new("updates.discord.com", "https://updates.discord.com/"),
        new("challenges.cloudflare.com", "https://challenges.cloudflare.com/"),
        new("www.youtube.com", "https://www.youtube.com/generate_204"),
        new("youtu.be", "https://youtu.be/"),
        new("i.ytimg.com", "https://i.ytimg.com/"),
        new("redirector.googlevideo.com", "https://redirector.googlevideo.com/")
    });

    public static async Task<ServiceProbeResult[]> RunAsync(HttpClient client, IProgress<ServiceProbeResult>? progress = null, CancellationToken cancellationToken = default)
    {
        async Task<ServiceProbeResult> Probe(ServiceProbeTarget target)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));var watch = Stopwatch.StartNew();
            ServiceProbeResult result;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, target.Url) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                result = new(target.Domain, (int)response.StatusCode, "Получен HTTP-ответ. Это не проверка видео или звонка.", watch.ElapsedMilliseconds);
            }
            catch (HttpRequestException e)
            {
                result = new(target.Domain, null, e.HttpRequestError switch
                {
                    HttpRequestError.NameResolutionError => "Ошибка DNS",
                    HttpRequestError.SecureConnectionError => "Ошибка TLS",
                    _ => "Нет соединения"
                }, watch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { result = new(target.Domain, null, "Таймаут", watch.ElapsedMilliseconds); }
            progress?.Report(result);return result;
        }
        return await Task.WhenAll(Targets.Select(Probe));
    }
}
