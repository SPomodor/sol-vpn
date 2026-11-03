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
    public FoundationRuntime(bool demo)
    {
        IsDemo = demo;
        IPreferencesStore store = demo ? new MemoryPreferencesStore() : new ProtectedPreferencesStore(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SOL", "state"));
        Model = new FoundationViewModel(store, _diagnostics, demo);
    }
    public void Dispose() { Model.Dispose(); _diagnostics.Dispose(); }
}
