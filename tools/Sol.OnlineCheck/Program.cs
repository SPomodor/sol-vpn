using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Sol.Infrastructure.Geo;
using Sol.Infrastructure.Telegram;
using Sol.Infrastructure.Zapret;
using Sol.Infrastructure.Profiles;
using Sol.Infrastructure.Mihomo;

if (!args.Any(a => a is "--all" or "--telegram" or "--telegram-all-dcs" or "--geo" or "--catalogs" or "--validate-profiles" or "--inspect-routing"))
{
    Console.WriteLine("SOL outbound/loopback check: --all | --telegram | --telegram-all-dcs | --geo | --catalogs | --validate-profiles | --inspect-routing [--output=path]. Profile validation reads the protected catalog and starts mihomo on isolated loopback ports. No system capture or driver is started.");
    return 0;
}
var directory = Path.GetFullPath(args.FirstOrDefault(a => a.StartsWith("--output="))?[9..]
    ?? Path.Combine("artifacts", "online-qa", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(directory);
var results = new System.Collections.Concurrent.ConcurrentBag<CheckResult>();
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var token = deadline.Token;
async Task Check(string name, Func<Task<(bool Passed, object Detail)>> action)
{
    var watch = Stopwatch.StartNew();
    try
    {
        var result = await action();results.Add(new(name, result.Passed, result.Detail, watch.ElapsedMilliseconds));
        Console.WriteLine($"{(result.Passed ? "PASS" : "FAIL")}: {name} · {JsonSerializer.Serialize(result.Detail)}");
    }
    catch (Exception error)
    {
        results.Add(new(name, false, new { Error = error.GetType().Name, error.Message }, watch.ElapsedMilliseconds));
        Console.WriteLine($"FAIL: {name} · {error.GetType().Name} · {error.Message}");
    }
}
bool Selected(string name) => args.Contains("--all") || args.Contains("--" + name);
var tasks = new List<Task>();
if (args.Contains("--inspect-routing")) tasks.Add(Check("routing-metadata", () =>
{
    var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SOL", "state");
    var settings = new Sol.Infrastructure.Settings.ProtectedPreferencesStore(data).Load().Value;
    var routes = new ProtectedRoutingStore(data).Load().Value;
    return Task.FromResult<(bool, object)>((true, new { settings.AutoPreferVpn, settings.GlobalRouting,
        Rules = routes.Rules.GroupBy(rule => new { rule.Kind, rule.Action, rule.Enabled }).Select(group => new { group.Key, Count = group.Count() }).ToArray() }));
}));
if (args.Contains("--validate-profiles")) tasks.Add(Check("validate-profiles", async () =>
{
    var state = new ProtectedProfileCatalogStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SOL", "state")).Load().Value;
    using var diagnostics = new MihomoDiagnostics();
    await using var engine = new MihomoEngine(Path.GetFullPath("artifacts/engines/mihomo/mihomo.exe"), Path.Combine(directory, "validation"), diagnostics);
    int FreePort() { using var listener = new TcpListener(IPAddress.Loopback, 0);listener.Start();return ((IPEndPoint)listener.LocalEndpoint).Port; }
    var controller = FreePort();var mixed = FreePort();while (mixed == controller) mixed = FreePort();
    var secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    var config = MihomoConfiguration.Compose(state.Profiles, state.SelectedId ?? state.Profiles.First().Id, new(controller, mixed, secret));
    try
    {
        await engine.ValidateAsync(config, secret, token);
        await engine.StartAsync(config, controller, secret, token);
        using var control = new MihomoControl();
        await control.VerifyListenersAsync(controller, secret, mixed, false, token);
        await engine.StopAsync(token);
    }
    catch
    {
        // Engine logs are credential-redacted; keep them local rather than printing user data.
        await File.WriteAllLinesAsync(Path.Combine(directory, "validation.log"), engine.RecentLogs, token);
        throw;
    }
    return (true, new { Profiles = state.Profiles.Length });
}));
if (Selected("geo")) tasks.Add(Check("geo", async () =>
{
    using var geo = new GeoDataCatalog(Path.Combine(directory, "geo"));
    var sites = await geo.GetTagsAsync(false, false, token);
    var addresses = await geo.GetTagsAsync(true, false, token);
    var youtube = await geo.GetDomainsAsync("youtube", token);
    return (sites.Count > 100 && addresses.Count > 100 && youtube.Count > 0,
        new { GeositeTags = sites.Count, GeoipTags = addresses.Count, YouTubeEntries = youtube.Count });
}));
if (Selected("catalogs"))
{
    foreach (var source in new[] { "flowseal", "asterlike", "noob" }) tasks.Add(Check("catalog-" + source, async () =>
    {
        using var geo = new GeoDataCatalog(Path.Combine(directory, "catalog-geo-" + source));
        await using var catalog = new ZapretService("not-used", Path.Combine(directory, "catalog-" + source), geo, () => false);
        var result = await catalog.UpdateCatalogAsync(source, token);
        return (result.Accepted > 0, new { Source = source, result.Accepted, result.Added, result.Skipped, result.Commit, Total = catalog.Presets.Count });
    }));
}
if (Selected("telegram") || args.Contains("--telegram-all-dcs")) tasks.Add(Check("telegram", async () =>
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
    using var telegram = new TelegramProxyService();telegram.Configure(port, null);
    var logs = new List<string>();telegram.LogLine += text => { lock (logs) if (logs.Count < 100) logs.Add(text); };
    if (!telegram.Start()) throw new InvalidOperationException("Could not start isolated loopback listener.");
    var chat = await telegram.CheckAsync(false, token);
    var media = await telegram.CheckAsync(true, token);
    var additional = args.Contains("--telegram-all-dcs")
        ? await Task.WhenAll(new[] { 1, 3, 4, 5, -1, -3, -4, -5 }.Select(async dc => new { Dc = dc, Result = await telegram.BridgeSelfTestAsync(dc, token) }))
        : [];
    telegram.Stop();
    string[] captured;lock (logs) captured = logs.ToArray();
    await File.WriteAllLinesAsync(Path.Combine(directory, "telegram.log"), captured.Select(line => line.Replace(telegram.SecretHex, "[redacted]", StringComparison.OrdinalIgnoreCase)), token);
    return (chat.StartsWith("МОСТ OK", StringComparison.Ordinal) && media.StartsWith("МОСТ OK", StringComparison.Ordinal) && additional.All(row => row.Result.StartsWith("МОСТ OK", StringComparison.Ordinal)), new { Chat = chat, Media = media, Additional = additional });
}));
await Task.WhenAll(tasks);
await File.WriteAllTextAsync(Path.Combine(directory, "result.json"), JsonSerializer.Serialize(results.OrderBy(r => r.Name), new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("Report: " + directory);
return results.All(result => result.Passed) ? 0 : 1;

internal sealed record CheckResult(string Name, bool Passed, object Detail, long Milliseconds);
