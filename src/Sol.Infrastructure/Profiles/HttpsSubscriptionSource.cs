using System.Net;
using System.Text;
using Sol.Core.Profiles;

namespace Sol.Infrastructure.Profiles;

public sealed class HttpsSubscriptionSource : ISubscriptionSource, IDisposable
{
    private readonly HttpClient _client;
    public HttpsSubscriptionSource() : this(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(10) }) { }
    public HttpsSubscriptionSource(HttpMessageHandler handler) => _client = new(handler) { Timeout = Timeout.InfiniteTimeSpan };
    public async Task<SubscriptionContent> FetchAsync(Uri url, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            for (var redirects = 0; redirects <= 3; redirects++)
            {
                if (url.Scheme != "https" || !string.IsNullOrEmpty(url.UserInfo)) throw new InvalidOperationException("Подписка должна использовать HTTPS без логина и пароля в адресе.");
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("clash.meta/SOL");
                request.Headers.Accept.ParseAdd("application/yaml, text/yaml, application/json, text/plain");
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (response.Headers.Location is null) throw new InvalidOperationException("Подписка вернула перенаправление без адреса.");
                    url = new Uri(url, response.Headers.Location);
                    continue;
                }
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Сервис подписки вернул HTTP {(int)response.StatusCode}.");
                await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                using var output = new MemoryStream();
                var buffer = new byte[16384];
                int count;
                while ((count = await stream.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) > 0)
                {
                    if (output.Length + count > 5 * 1024 * 1024) throw new InvalidOperationException("Подписка превышает 5 МБ.");
                    output.Write(buffer, 0, count);
                }
                var text = new UTF8Encoding(false, true).GetString(output.ToArray());
                if (text.TrimStart().StartsWith('<')) throw new InvalidOperationException("Получена HTML-страница вместо конфигурации. Проверьте ссылку и правила выдачи подписки.");
                DateTimeOffset? expires = null;
                if (response.Headers.TryGetValues("subscription-userinfo", out var headers))
                {
                    var item = string.Join(';', headers).Split(';', StringSplitOptions.TrimEntries).FirstOrDefault(part => part.StartsWith("expire=", StringComparison.OrdinalIgnoreCase));
                    if (item is not null && long.TryParse(item[7..], out var seconds) && seconds is > 0 and < 253402300799)
                        expires = DateTimeOffset.FromUnixTimeSeconds(seconds);
                }
                return new(text, expires, ReadTitle(response));
            }
            throw new InvalidOperationException("Слишком много перенаправлений подписки.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new InvalidOperationException("Превышен тайм-аут загрузки подписки."); }
        catch (HttpRequestException) { throw new InvalidOperationException("Не удалось загрузить HTTPS-подписку. Проверьте сеть и сертификат сервиса."); }
        catch (DecoderFallbackException) { throw new InvalidOperationException("Подписка имеет неподдерживаемую кодировку."); }
    }
    public void Dispose() => _client.Dispose();

    private static string? ReadTitle(HttpResponseMessage response)
    {
        var title = response.Headers.TryGetValues("profile-title", out var values) ? values.FirstOrDefault() : null;
        if (title?.StartsWith("base64:", StringComparison.OrdinalIgnoreCase) == true)
        {
            try { title = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(title[7..])); }
            catch (Exception error) when (error is FormatException or DecoderFallbackException) { title = null; }
        }
        title ??= response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        if (title is null) return null;
        title = new string(title.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return title.Length == 0 ? null : title[..Math.Min(title.Length, 128)];
    }
}
