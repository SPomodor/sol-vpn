using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using Sol.Infrastructure.Agent;

namespace Sol.Agent;

internal static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--install") { Installer.Install(new SecurityIdentifier(args[1]));return 0; }
            if (args.SequenceEqual(new[] { "--uninstall" })) { Installer.Uninstall();return 0; }
            if (args.Length == 2 && args[0] == "--startup-mode" && args[1] is "auto" or "manual") { Installer.ConfigureStartup(args[1]);return 0; }
            if (args.SequenceEqual(new[] { "--start" })) { Installer.Start();return 0; }
            if (Environment.UserInteractive) throw new InvalidOperationException("SOL Agent запускается диспетчером служб Windows.");
            ServiceBase.Run(new AgentService());return 0;
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(Path.GetTempPath(), "SOL-Agent-install.log"), error.ToString());return 1; }
    }
}

internal sealed class AgentService : ServiceBase
{
    private readonly CancellationTokenSource _stop = new();
    private Task? _running;
    public AgentService() { ServiceName = AgentProtocol.ServiceName;CanShutdown = true; }
    protected override void OnStart(string[] args)
    {
        var owner = new SecurityIdentifier(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "owner.sid")).Trim());
        _running = Task.Run(async () =>
        {
            try
            {
                var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SOL", "Agent");
                await using var runtime = new AgentRuntime(data, AppContext.BaseDirectory);
                await runtime.InitializeAsync();
                var background = runtime.RunBackgroundAsync(_stop.Token);
                try { await new AgentServer(runtime, owner).RunAsync(_stop.Token); }
                finally { _stop.Cancel();try { await background; } catch (OperationCanceledException) { } }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception error)
            {
                try { EventLog.WriteEntry("SOL Agent: " + error.GetType().Name + ": " + error.Message, System.Diagnostics.EventLogEntryType.Error); }
                finally { Environment.Exit(1); } // SCM recovery restarts the service; no orphan child processes survive the job.
            }
        });
    }
    protected override void OnStop()
    {
        RequestAdditionalTime(30000);_stop.Cancel();
        try { _running?.GetAwaiter().GetResult(); }
        finally { _stop.Dispose(); }
    }
    protected override void OnShutdown() => OnStop();
}
