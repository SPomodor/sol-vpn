using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sol.Core.Diagnostics;
using Sol.Core.Engines;
using Sol.Infrastructure.Windows;

namespace Sol.Infrastructure.Mihomo;

public sealed class MihomoEngine : IMihomoEngine
{
    public const string TrustedSha256 = "A4FBF2B8BC2B5416CE2D0D392AC59F2E0A234EA4FCF635B66BD21E62EA9641B9";
    private readonly string _executable, _directory;
    private readonly IMihomoDiagnostics _diagnostics;
    private readonly SemaphoreSlim _operations = new(1);
    private readonly Queue<string> _logs = new();
    private readonly object _stateGate = new();
    private Process? _process;
    private ChildProcessJob? _job;
    private Task? _stdout, _stderr;
    private volatile bool _expectedStop;
    private bool _disposed;
    private string[] _redactions = [];
    public EngineSnapshot Snapshot { get; private set; } = new(EnginePhase.Stopped);
    public event Action<EngineSnapshot>? Changed;
    public IReadOnlyList<string> RecentLogs { get { lock (_logs) return _logs.ToArray(); } }

    public MihomoEngine(string executable, string directory, IMihomoDiagnostics diagnostics)
    {
        _executable = Path.GetFullPath(executable);
        _directory = Path.GetFullPath(directory);
        _diagnostics = diagnostics;
    }

    public async Task ValidateAsync(string configuration, string secret, CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? candidate = null;
        var previousRedactions = _redactions;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _redactions = previousRedactions.Concat(CollectSecrets(configuration, secret)).Distinct().OrderByDescending(value => value.Length).ToArray();
            await VerifyBinaryAsync(cancellationToken).ConfigureAwait(false);
            PrivateDirectory.Create(_directory);
            candidate = Path.Combine(_directory, $"candidate-{Guid.NewGuid():N}.json");
            await File.WriteAllTextAsync(candidate, configuration, new UTF8Encoding(false), cancellationToken);
            using var job = new ChildProcessJob();
            await CheckConfigurationAsync(candidate, job, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try { if (candidate is not null && File.Exists(candidate)) File.Delete(candidate); }
            finally { _operations.Release(); }
        }
    }

    public async Task RecordConfigurationAsync(string configuration, string secret, CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        var temporary = Path.Combine(_directory, "config.next.json");
        try
        {
            _redactions = _redactions.Concat(CollectSecrets(configuration, secret)).Distinct().OrderByDescending(value => value.Length).ToArray();
            await File.WriteAllTextAsync(temporary, configuration, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, Path.Combine(_directory, "config.json"), overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary);_operations.Release(); }
    }

    public async Task StartAsync(string configuration, int controllerPort, string secret, CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Rejecting a duplicate command must not stop an existing session.
            if (_process is { HasExited: false }) throw new InvalidOperationException("Ядро уже запущено.");
            if (controllerPort is < 1 or > 65535 || secret.Length < 32 || secret.Any(char.IsControl))
                throw new ArgumentException("Недопустимые параметры контроллера.");
            await StopProcessAsync().ConfigureAwait(false);
            try { await StartCoreAsync(configuration, controllerPort, secret, cancellationToken).ConfigureAwait(false); }
            catch (Exception error)
            {
                await StopProcessAsync().ConfigureAwait(false);
                DeleteRuntimeConfig();
                Publish(new(EnginePhase.Faulted, Error: error is InvalidOperationException ? error.Message :
                    error is OperationCanceledException ? "Запуск ядра отменён или превышен тайм-аут." : "Не удалось запустить ядро mihomo."));
                throw;
            }
        }
        finally { _operations.Release(); }
    }

    private async Task StartCoreAsync(string configuration, int controllerPort, string secret, CancellationToken cancellationToken)
    {
        Publish(new(EnginePhase.Starting));
        _redactions = CollectSecrets(configuration, secret);
        lock (_logs) _logs.Clear();
        await VerifyBinaryAsync(cancellationToken).ConfigureAwait(false);
        PrivateDirectory.Create(_directory);
        var configPath = Path.Combine(_directory, "config.json");
        await File.WriteAllTextAsync(configPath, configuration, new UTF8Encoding(false), cancellationToken);
        _job = new ChildProcessJob();
        await CheckConfigurationAsync(configPath, _job, cancellationToken).ConfigureAwait(false);
        await RunCoreAsync(configPath, controllerPort, secret, cancellationToken).ConfigureAwait(false);
    }

    private async Task VerifyBinaryAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_executable)) throw new InvalidOperationException("Ядро mihomo не установлено. Выполните Setup-Engines.ps1 и пересоберите SOL.");
        using var file = File.OpenRead(_executable);
        if (!Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)).Equals(TrustedSha256, StringComparison.Ordinal))
            throw new InvalidOperationException("Контрольная сумма ядра mihomo не совпадает с доверенной версией.");
    }

    private async Task CheckConfigurationAsync(string configPath, ChildProcessJob job, CancellationToken cancellationToken)
    {
        using (var validate = CreateProcess(configPath, test: true))
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            validate.Start();
            job.Add(validate);
            var output = DrainAsync(validate.StandardOutput);
            var error = DrainAsync(validate.StandardError);
            try { await validate.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
            finally { if (!validate.HasExited) { validate.Kill(entireProcessTree: true); await validate.WaitForExitAsync(); } }
            await Task.WhenAll(output, error);
            if (validate.ExitCode != 0)
            {
                var detail = RecentLogs.LastOrDefault(line => line.Contains("level=error", StringComparison.Ordinal));
                var marker = detail?.IndexOf("msg=", StringComparison.Ordinal) ?? -1;
                detail = marker >= 0 ? detail![(marker + 4)..].Trim('"') : null;
                throw new InvalidOperationException("mihomo отклонил конфигурацию." +
                    (string.IsNullOrWhiteSpace(detail) ? " Проверьте журнал компонентов." : " " + detail[..Math.Min(detail.Length, 512)]));
            }
        }
    }

    private async Task RunCoreAsync(string configPath, int controllerPort, string secret, CancellationToken cancellationToken)
    {
        _expectedStop = false;
        var process = CreateProcess(configPath, test: false);
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            lock (_stateGate)
                if (!_expectedStop && ReferenceEquals(_process, process))
                    Publish(new(EnginePhase.Faulted, Error: "Процесс mihomo неожиданно завершился."));
        };
        try { process.Start(); }
        catch { process.Dispose(); throw; }
        lock (_stateGate) _process = process;
        _job!.Add(process);
        _stdout = DrainAsync(process.StandardOutput);
        _stderr = DrainAsync(process.StandardError);
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startup.CancelAfter(TimeSpan.FromSeconds(15));
        while (true)
        {
            startup.Token.ThrowIfCancellationRequested();
            if (process.HasExited) throw new InvalidOperationException("mihomo завершился во время запуска. Проверьте журнал.");
            var readiness = await _diagnostics.CheckAsync(controllerPort, secret, startup.Token).ConfigureAwait(false);
            if (readiness.Status == EngineReadinessStatus.Available)
            {
                lock (_stateGate)
                {
                    if (process.HasExited) throw new InvalidOperationException("mihomo завершился во время запуска.");
                    Publish(new(EnginePhase.Running, process.Id, readiness.Version));
                }
                break;
            }
            if (readiness.Status is EngineReadinessStatus.Unauthorized or EngineReadinessStatus.Incompatible)
                throw new InvalidOperationException("Порт контроллера занят другим приложением или ключ API не совпадает.");
            await Task.Delay(100, startup.Token).ConfigureAwait(false);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Publish(new(EnginePhase.Stopping));
            await StopProcessAsync().ConfigureAwait(false);
            DeleteRuntimeConfig();
            Publish(new(EnginePhase.Stopped));
        }
        finally { _operations.Release(); }
    }

    private Process CreateProcess(string configPath, bool test)
    {
        var info = new ProcessStartInfo(_executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _directory };
        foreach (var key in info.Environment.Keys.Where(key => key.StartsWith("CLASH_", StringComparison.OrdinalIgnoreCase)).ToArray()) info.Environment.Remove(key);
        info.Environment.Remove("SAFE_PATHS");
        info.Environment.Remove("SKIP_SAFE_PATH_CHECK");
        info.ArgumentList.Add("-d"); info.ArgumentList.Add(_directory);
        info.ArgumentList.Add("-f"); info.ArgumentList.Add(configPath);
        if (test) info.ArgumentList.Add("-t");
        return new Process { StartInfo = info };
    }

    private async Task DrainAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            foreach (var secret in _redactions) line = line.Replace(secret, "[redacted]", StringComparison.Ordinal);
            if (line.Length > 2048) line = line[..2048];
            lock (_logs) { _logs.Enqueue(line); while (_logs.Count > 256) _logs.Dequeue(); }
        }
    }

    private async Task StopProcessAsync()
    {
        Process? process;
        lock (_stateGate)
        {
            _expectedStop = true;
            process = _process;
            _process = null;
        }
        try
        {
            if (process is not null)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
                if (_stdout is not null) await _stdout.ConfigureAwait(false);
                if (_stderr is not null) await _stderr.ConfigureAwait(false);
            }
        }
        finally { process?.Dispose(); _stdout = _stderr = null; _job?.Dispose(); _job = null; }
    }
    private void DeleteRuntimeConfig()
    {
        var path = Path.Combine(_directory, "config.json");
        if (File.Exists(path)) File.Delete(path);
    }
    private static string[] CollectSecrets(string configuration, string controllerSecret)
    {
        if (configuration.Length > 16 * 1024 * 1024) throw new InvalidOperationException("Слишком большая конфигурация ядра.");
        using var document = JsonDocument.Parse(configuration, new() { MaxDepth = 32 });
        var values = new HashSet<string>(StringComparer.Ordinal) { controllerSecret };
        string[] keys = ["secret", "password", "uuid", "auth", "auth-str", "private-key", "preshared-key", "pre-shared-key", "token", "username", "url"];
        void Visit(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
                foreach (var property in element.EnumerateObject())
                {
                    if (keys.Contains(property.Name) && property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } value) values.Add(value);
                    Visit(property.Value);
                }
            else if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) Visit(item);
        }
        Visit(document.RootElement);
        return values.Where(value => value.Length > 0).OrderByDescending(value => value.Length).ToArray();
    }
    private void Publish(EngineSnapshot snapshot) { lock (_stateGate) { Snapshot = snapshot; Changed?.Invoke(snapshot); } }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await StopAsync().ConfigureAwait(false);
        _disposed = true;
    }
}
