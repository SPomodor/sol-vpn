using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Sol.Infrastructure.Windows;

namespace Sol.Infrastructure.Zapret;

internal sealed class ZapretProcess(string bundleDirectory, string runtimeDirectory)
{
    private Process? _process;
    private ChildProcessJob? _job;
    private Task? _output, _errors;
    private string? _sessionDirectory;
    public event Action<string>? Log;
    public event Action? Exited;
    public bool Running => _process is { HasExited: false };

    public async Task<string> PrepareAsync(CancellationToken token)
    {
        PrivateDirectory.Create(runtimeDirectory);
        var directory = Path.Combine(runtimeDirectory, Guid.NewGuid().ToString("N"));
        PrivateDirectory.Create(directory);
        try
        {
            using var manifestStream = typeof(ZapretProcess).Assembly.GetManifestResourceStream("SOL.zapret2.json")!;
            using var manifest = JsonDocument.Parse(manifestStream);
            foreach (var entry in manifest.RootElement.GetProperty("files").EnumerateArray())
            {
                var relative = entry.GetProperty("file").GetString()!;
                var source = Path.Combine(bundleDirectory, relative);
                var target = Path.Combine(directory, relative);
                if (!File.Exists(source) || new FileInfo(source).Length > 8000000) throw new InvalidOperationException("Не найден проверенный компонент zapret2. Выполните сборку компонентов.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target);
                await using var file = File.OpenRead(target);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
                if (!hash.Equals(entry.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Контрольная сумма zapret2 не совпадает. Запуск отменён.");
            }
            return directory;
        }
        catch { DeleteSession(directory);throw; }
    }

    public async Task StartAsync(string directory, string[] arguments, CancellationToken token)
    {
        if (Running) throw new InvalidOperationException("zapret2 уже запущен.");
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(Path.Combine(directory, "winws2.exe"))
        { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        _sessionDirectory = directory;
        _job = new();
        try
        {
            if (!process.Start()) throw new InvalidOperationException("Не удалось запустить winws2.");
            _process = process;
            _job.Add(process);
            _output = PumpAsync(process.StandardOutput);_errors = PumpAsync(process.StandardError);
            process.Exited += (_, _) => { if (ReferenceEquals(_process, process)) Exited?.Invoke(); };
            await Task.Delay(TimeSpan.FromSeconds(2), token);
            if (process.HasExited) throw new InvalidOperationException("winws2 завершился при запуске. Проверьте журнал, права администратора и совместимость WinDivert.");
        }
        catch { await StopAsync();if (_process is null) process.Dispose();throw; }
    }

    private async Task PumpAsync(StreamReader stream)
    {
        try
        {
            // Bound each line before allocation, even if a component emits malformed output.
            var buffer = new char[512];var line = new System.Text.StringBuilder();int count;
            while ((count = await stream.ReadAsync(buffer)) > 0)
                foreach (var character in buffer.AsSpan(0, count))
                {
                    if (character == '\n') { Log?.Invoke("zapret2: " + line.ToString().TrimEnd('\r'));line.Clear(); }
                    else if (line.Length < 2048) line.Append(character);
                }
            if (line.Length > 0) Log?.Invoke("zapret2: " + line);
        }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException) { }
    }

    public async Task StopAsync()
    {
        var process = _process;_process = null;
        try
        {
            if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
            _job?.Dispose();_job = null;
            if (process is not null) await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAll(_output ?? Task.CompletedTask, _errors ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            _job?.Dispose();_job = null;process?.Dispose();_output = _errors = null;
            if (_sessionDirectory is { } directory) DeleteSession(directory);
            _sessionDirectory = null;
        }
    }
    internal static void DeleteSession(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
    }
}
