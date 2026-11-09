using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using Sol.Core.Diagnostics;
using Sol.Core.Settings;
using Sol.Core.Connections;

namespace Sol.Visual.Features.Diagnostics;

public sealed class FoundationViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IPreferencesStore _store;
    private IMihomoDiagnostics _diagnostics;
    public bool IsServiceManaged { get; private set; }
    public void UseDiagnostics(IMihomoDiagnostics diagnostics) { _diagnostics = diagnostics;IsServiceManaged = true; }
    private PreferencesSnapshot _snapshot = new(Guid.Empty, new());
    private CancellationTokenSource? _check;
    private bool _disposed;
    private Func<ControllerAccess?>? _controller;
    public bool HasManagedController => IsServiceManaged || _controller?.Invoke() is not null;
    public void UseManagedController(Func<ControllerAccess?> controller) => _controller = controller;
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? PreferencesSaved;
    public UserPreferences Preferences => _snapshot.Value;
    public bool CanSave { get; private set; }
    public bool IsFirstRun { get; private set; }
    public bool IsChecking => _check is not null;
    public string StorageStatus { get; private set; }
    public string EngineStatus { get; private set; } = "API mihomo ещё не проверялся";

    public FoundationViewModel(IPreferencesStore store, IMihomoDiagnostics diagnostics, bool demo)
    {
        _store = store;
        _diagnostics = diagnostics;
        StorageStatus = demo ? "Режим demo/QA · настройки только в памяти" : "Настройки защищены учётной записью Windows";
        try { _snapshot = store.Load();IsFirstRun = _snapshot.Revision == Guid.Empty; CanSave = true; }
        catch (Exception error) when (IsStorageError(error))
        {
            StorageStatus = "Настройки не прочитаны. Сохранение заблокировано, исходный файл не изменён. " +
                DiagnosticRedactor.Sanitize(error.Message, []);
        }
    }

    public void SavePreferences(UserPreferences preferences)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CanSave) throw new InvalidOperationException(StorageStatus);
        try { _snapshot = _store.Save(preferences, _snapshot.Revision); }
        catch (PreferencesConflictException error) { throw new InvalidOperationException(error.Message); }
        catch (Exception error) when (IsStorageError(error))
        { throw new InvalidOperationException("Не удалось сохранить настройки. Предыдущие настройки не заменены."); }
        CancelCheck();
        PreferencesSaved?.Invoke();
        Changed();
    }

    public async Task CheckAsync()
    {
        if (_disposed || _check is not null) return;
        var snapshot = _snapshot;
        using var check = new CancellationTokenSource();
        _check = check;
        EngineStatus = "Проверяем локальный API mihomo…";
        Changed();
        try
        {
            var active = _controller?.Invoke();
            var result = await _diagnostics.CheckAsync(active?.Port ?? snapshot.Value.ControllerPort, active?.Secret ?? snapshot.Value.ControllerSecret, check.Token);
            if (_disposed || check.IsCancellationRequested || snapshot.Revision != _snapshot.Revision) return;
            EngineStatus = result.Status switch
            {
                EngineReadinessStatus.Available => $"mihomo {result.Version} · API доступен",
                EngineReadinessStatus.Unauthorized => "API требует другой ключ доступа. Проверьте настройки контроллера.",
                EngineReadinessStatus.TimedOut => "API не ответил за 3 секунды.",
                EngineReadinessStatus.Incompatible => "Локальный контроллер не подтвердил совместимость с mihomo.",
                EngineReadinessStatus.InvalidResponse => "Контроллер вернул некорректный ответ.",
                _ => "API mihomo недоступен. Проверьте запуск ядра и порт контроллера."
            };
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { }
        finally
        {
            _check = null;
            if (!_disposed) Changed();
        }
    }

    public void CancelCheck()
    {
        if (_check is null) return;
        _check.Cancel();
        EngineStatus = "Проверка API отменена";
        if (!_disposed) Changed();
    }

    private static bool IsStorageError(Exception error) => error is IOException or UnauthorizedAccessException
        or CryptographicException or JsonException or ArgumentException or System.Security.SecurityException;
    private void Changed() => PropertyChanged?.Invoke(this, new(null));
    public void Dispose() { _disposed = true; CancelCheck(); }
}
