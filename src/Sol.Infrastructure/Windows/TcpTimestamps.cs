using System.Diagnostics;
using System.Text.RegularExpressions;
using Sol.Core.Connections;
using Sol.Infrastructure.Settings;

namespace Sol.Infrastructure.Windows;

internal interface ITcpTimestampBackend
{
    Task<string> ReadAsync();
    Task SetAsync(string state);
}
internal sealed record TimestampJournal(ProxyOwner? Owner = null, string? Original = null);

// Adapted from SOL TcpTimestampLease. Adds protected revisioned storage and live-owner checks.
internal sealed class TcpTimestamps(string directory, ITcpTimestampBackend backend, ProxyOwner owner, Func<ProxyOwner, bool> alive)
{
    private readonly ProtectedJsonStore<TimestampJournal> _store = new(directory, "timestamps", "SOL.timestamps.v1", () => new(), journal =>
    {
        if ((journal.Owner is null) != (journal.Original is null) || (journal.Original is not null && journal.Original is not ("enabled" or "allowed" or "disabled")))
            throw new InvalidDataException("Повреждён журнал TCP timestamps.");
    });
    public bool NeedsRecovery => _store.Load().Value.Owner is not null;
    public bool OwnsLease => _store.Load().Value.Owner?.Token == owner.Token;
    public static string ParseDump(string text)
    {
        var matches = Regex.Matches(text, @"\btimestamps=(enabled|allowed|disabled)\b", RegexOptions.IgnoreCase);
        var values = matches.Select(match => match.Groups[1].Value.ToLowerInvariant()).Distinct().ToArray();
        return values.Length == 1 ? values[0] : throw new InvalidOperationException("Не удалось точно прочитать TCP timestamps. Стратегия не запущена.");
    }
    public async Task EnableAsync()
    {
        var snapshot = _store.Load();
        if (snapshot.Value.Owner is { } previous)
        {
            if (previous.Token == owner.Token && await backend.ReadAsync().ConfigureAwait(false) == "enabled") return;
            throw new InvalidOperationException("Есть незавершённый журнал TCP timestamps SOL. Выполните восстановление в диагностике.");
        }
        var original = await backend.ReadAsync().ConfigureAwait(false);
        if (original == "enabled") return;
        if (original is not ("allowed" or "disabled")) throw new InvalidOperationException("Неизвестное состояние TCP timestamps.");
        _store.Save(new(owner, original), snapshot.Revision);
        try
        {
            await backend.SetAsync("enabled").ConfigureAwait(false);
            if (await backend.ReadAsync().ConfigureAwait(false) != "enabled") throw new InvalidOperationException("Windows не подтвердила TCP timestamps.");
        }
        catch
        {
            await RestoreAsync().ConfigureAwait(false);throw;
        }
    }
    public async Task RestoreAsync()
    {
        var snapshot = _store.Load();
        if (snapshot.Value.Owner is not { } previous) return;
        if (previous.Token != owner.Token && alive(previous)) throw new InvalidOperationException("TCP timestamps принадлежат другому работающему экземпляру SOL.");
        var current = await backend.ReadAsync().ConfigureAwait(false);
        if (current == "enabled")
        {
            await backend.SetAsync(snapshot.Value.Original!).ConfigureAwait(false);
            if (await backend.ReadAsync().ConfigureAwait(false) != snapshot.Value.Original) throw new InvalidOperationException("TCP timestamps не восстановлены. Журнал сохранён.");
        }
        else if (current is not ("allowed" or "disabled")) throw new InvalidOperationException("Не удалось проверить TCP timestamps. Журнал сохранён.");
        _store.Save(new(), snapshot.Revision);
    }
}

internal sealed class NetshTcpTimestampBackend : ITcpTimestampBackend
{
    public async Task<string> ReadAsync() => TcpTimestamps.ParseDump(await RunAsync(["interface", "tcp", "dump"]).ConfigureAwait(false));
    public async Task SetAsync(string state)
    {
        if (state is not ("enabled" or "allowed" or "disabled")) throw new ArgumentException("Недопустимое состояние TCP timestamps.");
        await RunAsync(["interface", "tcp", "set", "global", "timestamps=" + state]).ConfigureAwait(false);
    }
    private static async Task<string> RunAsync(string[] arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить настройку TCP timestamps.");
        var output = process.StandardOutput.ReadToEndAsync();var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            var text = await output.ConfigureAwait(false);await errors.ConfigureAwait(false);
            if (process.ExitCode != 0 || text.Length > 64000) throw new InvalidOperationException("Windows отклонила операцию TCP timestamps. Проверьте права администратора.");
            return text;
        }
        finally { if (!process.HasExited) process.Kill(true); }
    }
}
