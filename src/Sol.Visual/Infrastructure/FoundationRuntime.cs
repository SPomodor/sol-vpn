using Sol.Core.Settings;
using Sol.Infrastructure.Mihomo;
using Sol.Infrastructure.Settings;
using Sol.Visual.Features.Diagnostics;

namespace Sol.Visual.Infrastructure;

internal sealed class FoundationRuntime : IDisposable
{
    private readonly MihomoDiagnostics _diagnostics = new();
    public FoundationViewModel Model { get; }
    public bool IsDemo { get; }
    public Sol.Infrastructure.DesktopServices? Live { get; }
    public string? StartupError { get; }
    public string DataDirectory { get; }
    public FoundationRuntime(bool demo, string? dataDirectory = null, bool useAgent = false)
    {
        IsDemo = demo;
        var isolated = dataDirectory is not null;
        dataDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SOL", "state");
        DataDirectory = dataDirectory;
        IPreferencesStore store = demo ? new MemoryPreferencesStore() : new ProtectedPreferencesStore(dataDirectory);
        Model = new FoundationViewModel(store, _diagnostics, demo);
        if (!demo && Model.CanSave)
        {
            try
            {
                Live = new Sol.Infrastructure.DesktopServices(
                    dataDirectory,
                    AppContext.BaseDirectory, () => Model.Preferences, useAgent: useAgent || !isolated && Sol.Infrastructure.Agent.AgentInstallation.IsInstalled, migrateUserData: !isolated);
                Model.UseManagedController(() => Live.Connection.Controller);
                if (Live.UsesAgent) Model.UseDiagnostics(Live.Diagnostics);
                Model.PreferencesSaved += Live.RequestPreferencesSync;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or ArgumentException)
            { StartupError = "Данные SOL не прочитаны. Исходные файлы сохранены. " + Sol.Core.Diagnostics.DiagnosticRedactor.Sanitize(error.Message, []); }
        }
        else if (!demo) StartupError = Model.StorageStatus;
    }
    public void Dispose()
    {
        if (Live is not null) Model.PreferencesSaved -= Live.RequestPreferencesSync;
        try { Live?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        finally { Model.Dispose(); _diagnostics.Dispose(); }
    }
}
