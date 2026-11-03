using Sol.Core.Settings;

namespace Sol.Infrastructure.Settings;

// Explicit preview/QA mode. It never opens the production settings directory.
public sealed class MemoryPreferencesStore : IPreferencesStore
{
    private readonly object _gate = new();
    private PreferencesSnapshot _snapshot = new(Guid.Empty, new());
    public PreferencesSnapshot Load() { lock (_gate) return _snapshot; }
    public PreferencesSnapshot Save(UserPreferences value, Guid expectedRevision)
    {
        value.Validate();
        lock (_gate)
        {
            if (_snapshot.Revision != expectedRevision) throw new PreferencesConflictException();
            return _snapshot = new(Guid.NewGuid(), value);
        }
    }
}
