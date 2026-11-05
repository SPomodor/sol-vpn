using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Sol.Core.Connections;
using Sol.Core.Diagnostics;
using Sol.Core.Profiles;
using Sol.Core.Settings;

namespace Sol.Infrastructure.Mihomo;

public sealed class LatencyProbe(string binary, string dataDirectory, IMihomoDiagnostics diagnostics,
    IMihomoControl control, Func<ControllerAccess?> activeController) : ILatencyProbe
{
    public async Task ProbeAsync(IReadOnlyList<ProxyProfile> profiles, ServerPingMode mode, string url, int timeoutMs,
        IProgress<ProfileLatency> progress, CancellationToken cancellationToken)
    {
        if (profiles.Count == 0) return;
        if (timeoutMs is < 500 or > 60000) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
        if (mode != ServerPingMode.Mihomo)
        {
            await Parallel.ForEachAsync(profiles, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
                async (profile, token) =>
                {
                    int? latency = null;string? error = null;
                    try
                    {
                        var endpoint = profile.Parameters.TryGetProperty("peers", out var peers) && peers.ValueKind == System.Text.Json.JsonValueKind.Array && peers.GetArrayLength() > 0 ? peers[0] : profile.Parameters;
                        var server = endpoint.GetProperty("server").GetString()!;
                        if (mode == ServerPingMode.Icmp)
                        {
                            using var ping = new Ping();
                            var reply = await ping.SendPingAsync(server, TimeSpan.FromMilliseconds(timeoutMs), new byte[32], null, token);
                            if (reply.Status == IPStatus.Success) latency = (int)reply.RoundtripTime;
                            else error = "ICMP недоступен";
                        }
                        else
                        {
                            using var client = new TcpClient();
                            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                            deadline.CancelAfter(timeoutMs);
                            var watch = Stopwatch.StartNew();
                            await client.ConnectAsync(server, endpoint.GetProperty("port").GetInt32(), deadline.Token);
                            latency = (int)watch.ElapsedMilliseconds;
                        }
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { error = "Тайм-аут"; }
                    catch (Exception failure) when (failure is SocketException or PingException or ArgumentException or InvalidOperationException) { error = "Недоступен"; }
                    progress.Report(new(profile.Id, latency, error));
                }).ConfigureAwait(false);
            return;
        }
        var access = activeController();
        MihomoEngine? probe = null;
        try
        {
            if (access is null)
            {
                using var controller = new TcpListener(IPAddress.Loopback, 0);controller.Start();
                using var mixed = new TcpListener(IPAddress.Loopback, 0);mixed.Start();
                var controllerPort = ((IPEndPoint)controller.LocalEndpoint).Port;
                var mixedPort = ((IPEndPoint)mixed.LocalEndpoint).Port;
                access = new(controllerPort, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
                controller.Stop();mixed.Stop();
                probe = new(binary, Path.Combine(dataDirectory, "probes", Guid.NewGuid().ToString("N")), diagnostics);
                var configuration = MihomoConfiguration.Compose(profiles, profiles[0].Id, new(access.Port, mixedPort, access.Secret));
                await probe.StartAsync(configuration, access.Port, access.Secret, cancellationToken).ConfigureAwait(false);
            }
            await Parallel.ForEachAsync(profiles, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
                async (profile, token) =>
                {
                    try { var latency = await control.DelayAsync(access.Port, access.Secret, profile.EngineName, url, timeoutMs, token);progress.Report(new(profile.Id, latency)); }
                    catch (Exception failure) when (failure is InvalidOperationException or System.Text.Json.JsonException) { progress.Report(new(profile.Id, null, "Проверка не пройдена")); }
                }).ConfigureAwait(false);
        }
        finally { if (probe is not null) await probe.DisposeAsync().ConfigureAwait(false); }
    }
    public async Task<bool> CheckHttpsAsync(CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try { using var response = await client.GetAsync("https://cp.cloudflare.com/generate_204", cancellationToken);return response.IsSuccessStatusCode; }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
    }
}
