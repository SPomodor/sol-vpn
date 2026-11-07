using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Sol.Infrastructure.Agent;

public sealed class AgentClient
{
    public async Task<T> CallAsync<T>(AgentOperation operation, object? payload = null, CancellationToken token = default)
    {
        using var operationDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        operationDeadline.CancelAfter(operation switch
        {
            AgentOperation.ZapretAuto => TimeSpan.FromMinutes(30),
            AgentOperation.Status or AgentOperation.ZapretArguments or AgentOperation.ZapretCanCompose => TimeSpan.FromSeconds(5),
            AgentOperation.GeoTags or AgentOperation.ZapretUpdate => TimeSpan.FromMinutes(4),
            _ => TimeSpan.FromSeconds(90)
        });
        token = operationDeadline.Token;
        using var pipe = new NamedPipeClientStream(".", AgentProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(token);connect.CancelAfter(TimeSpan.FromSeconds(3));
        try { await pipe.ConnectAsync(connect.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("Служба SOL Agent недоступна. Установите или запустите её в настройках."); }
        VerifyServer(pipe.SafePipeHandle);
        var request = new AgentRequest(AgentProtocol.Version, Guid.NewGuid(), operation, AgentProtocol.Pack(payload));
        await AgentProtocol.WriteAsync(pipe, request, token).ConfigureAwait(false);
        var response = await AgentProtocol.ReadAsync<AgentResponse>(pipe, token).ConfigureAwait(false);
        if (response.Version != AgentProtocol.Version || response.Id != request.Id) throw new InvalidDataException("Несовместимый ответ службы SOL.");
        if (response.Error is { } error) throw new InvalidOperationException(error);
        return AgentProtocol.Unpack<T>(response.Payload);
    }
    public T Call<T>(AgentOperation operation, object? payload = null) => CallAsync<T>(operation, payload).GetAwaiter().GetResult();
    private static void VerifyServer(SafePipeHandle pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe, out var pid)) throw new Win32Exception(Marshal.GetLastWin32Error());
        AgentInstallation.VerifyServer(pid);
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
}
