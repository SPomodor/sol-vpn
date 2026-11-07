using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace Sol.Infrastructure.Agent;

public sealed class AgentServer(AgentRuntime runtime, SecurityIdentifier owner)
{
    public static PipeSecurity CreateSecurity(SecurityIdentifier owner)
    {
        var acl = new PipeSecurity();acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return acl;
    }
    public async Task RunAsync(CancellationToken token)
    {
        var clients = new List<Task>();
        using var slots = new SemaphoreSlim(6);
        NamedPipeServerStream Create(bool first) => NamedPipeServerStreamAcl.Create(AgentProtocol.PipeName, PipeDirection.InOut, 8,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None), 65536, 65536, CreateSecurity(owner));
        NamedPipeServerStream? listening = Create(true);
        try
        {
            while (!token.IsCancellationRequested)
            {
                await slots.WaitAsync(token).ConfigureAwait(false);
                await listening.WaitForConnectionAsync(token).ConfigureAwait(false);
                var connected = listening;listening = null;
                // Keep the name owned while dispatching; clients also verify the server PID against SCM.
                listening = Create(false);
                clients.RemoveAll(task => task.IsCompleted);
                clients.Add(HandleSlotAsync(connected));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { listening?.Dispose();await Task.WhenAll(clients).ConfigureAwait(false); }
        async Task HandleSlotAsync(NamedPipeServerStream pipe)
        {
            try { await HandleAsync(pipe, token).ConfigureAwait(false); }
            finally { slots.Release(); }
        }
    }
    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken stopping)
    {
        using (pipe)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping))
        {
            deadline.CancelAfter(TimeSpan.FromMinutes(30));
            var token = deadline.Token;
            try
            {
                using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);readDeadline.CancelAfter(TimeSpan.FromSeconds(5));
                var request = await AgentProtocol.ReadAsync<AgentRequest>(pipe, readDeadline.Token).ConfigureAwait(false);
                string? sid = null;
                pipe.RunAsClient(() => { using var identity = WindowsIdentity.GetCurrent(true);sid = identity?.User?.Value; });
                if (sid != owner.Value) throw new UnauthorizedAccessException("Эта учётная запись не зарегистрирована в службе SOL.");
                if (request.Version != AgentProtocol.Version || request.Id == Guid.Empty) throw new InvalidDataException("Версия интерфейса и службы SOL несовместима. Обновите службу.");
                var disconnected = CancelOnDisconnectAsync(pipe, deadline);
                AgentResponse response;
                try
                {
                    var result = await runtime.ExecuteAsync(request.Operation, request.Payload, token).ConfigureAwait(false);
                    response = new(AgentProtocol.Version, request.Id, result);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception error)
                {
                    var message = error is InvalidOperationException or InvalidDataException or ArgumentException ? error.Message : "Служба SOL не выполнила команду. Проверьте диагностику.";
                    response = new(AgentProtocol.Version, request.Id, AgentProtocol.Pack(false), Core.Diagnostics.DiagnosticRedactor.Sanitize(message, []));
                }
                await AgentProtocol.WriteAsync(pipe, response, token).ConfigureAwait(false);
                deadline.Cancel();
                try { await disconnected.ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        }
    }
    private static async Task CancelOnDisconnectAsync(Stream stream, CancellationTokenSource cancellation)
    {
        try { await stream.ReadAsync(new byte[1], cancellation.Token).ConfigureAwait(false);cancellation.Cancel(); }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { if (!cancellation.IsCancellationRequested) cancellation.Cancel(); }
    }
}
