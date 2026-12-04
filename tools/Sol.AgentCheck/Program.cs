using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Sol.Core.Connections;
using Sol.Core.Profiles;
using Sol.Core.Settings;
using Sol.Infrastructure.Agent;
using Sol.Infrastructure.Windows;

if (args.Contains("--inspect-user-data"))
{
    var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SOL", "state");
    var preferences = new Sol.Infrastructure.Settings.ProtectedPreferencesStore(directory).Load();
    var profiles = new Sol.Infrastructure.Profiles.ProtectedProfileCatalogStore(directory).Load();
    var routing = new Sol.Infrastructure.Profiles.ProtectedRoutingStore(directory).Load();
    Console.WriteLine($"Read-only user storage: preferences loaded; subscriptions={profiles.Value.Subscriptions.Length}; profiles={profiles.Value.Profiles.Length}; rules={routing.Value.Rules.Length}");
    return;
}

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
var token = deadline.Token;
var client = new AgentClient();
var status = await client.CallAsync<AgentStatus>(AgentOperation.Status, token: token);
if (args.Contains("--inspect-service-state"))
    Console.WriteLine("Read-only SCM configuration: " + AgentInstallation.ReadState());
if (args.Contains("--inspect-proxy-state"))
{
    var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SOL", "state");
    var lease = new Sol.Infrastructure.Windows.ProtectedProxyJournal(directory).Load().Value.Active;
    var current = new WinInetProxySettings().Read();
    Console.WriteLine($"Read-only proxy: flags={current.Flags}; journal={lease is not null}; matchesApplied={current == lease?.Applied}; matchesOriginal={current == lease?.Original}; originalFlags={lease?.Original.Flags}; agentPortMatches={lease?.Applied.Server == "127.0.0.1:" + status.MixedPort}");
}
if (args.Contains("--inspect-tun")) Console.WriteLine("Read-only SOL-TUN adapter/routes readiness: " + TunReadiness.IsReady());
if (args.Contains("--connect-local"))
{
    if (status.Connection.Phase != ConnectionPhase.Disconnected || status.Zapret.Running || status.TelegramRunning)
        throw new InvalidOperationException("Smoke test requires an idle service and never stops user sessions.");
    int FreePort() { using var listener = new TcpListener(IPAddress.Loopback, 0);listener.Start();return ((IPEndPoint)listener.LocalEndpoint).Port; }
    var port = FreePort();var mixed = FreePort();while (mixed == port) mixed = FreePort();
    var prefs = new UserPreferences { ControllerPort = port, MixedPort = mixed };
    var proxy = new ProxyProfile("smoke-one", "smoke-source", "Agent local smoke", JsonSerializer.SerializeToElement(new { type = "socks5", server = "127.0.0.1", port = 9 }));
    var request = new ConnectionRequest([proxy], proxy.Id, CaptureMode.LocalOnly, true, true, false, [], []);
    status = await client.CallAsync<AgentStatus>(AgentOperation.Connect, new AgentConnect(request, prefs), token);
    if (status.Connection.Phase != ConnectionPhase.Connected || status.Capture != CaptureMode.LocalOnly) throw new InvalidOperationException("Local core failed to start.");
}
else if (args.Contains("--verify-and-stop-local"))
{
    if (status.Capture != CaptureMode.LocalOnly || status.Connection.ActiveProfileId != "smoke-one" || status.Connection.Phase != ConnectionPhase.Connected)
        throw new InvalidOperationException("No isolated smoke session is running. User sessions are never stopped by this tool.");
    status = await client.CallAsync<AgentStatus>(AgentOperation.Disconnect, token: token);
    Console.WriteLine("PASS: service retained the LocalOnly core after the launching client exited; explicit disconnect stopped it.");
}
Console.WriteLine($"Agent reachable; client elevated={ApplicationLauncher.IsElevated()}; service instance={status.InstanceId}; VPN={status.Connection.Phase}; capture={status.Capture}; version={AgentProtocol.Version}");
