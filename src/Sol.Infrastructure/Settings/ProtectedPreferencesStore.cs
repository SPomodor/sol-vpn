using Sol.Core.Settings;
namespace Sol.Infrastructure.Settings;
public sealed class ProtectedPreferencesStore : IPreferencesStore
{
    private readonly ProtectedJsonStore<UserPreferences> _store;
    public ProtectedPreferencesStore(string directory) => _store = new(directory, "preferences", "SOL.preferences.v1", () => new(), value => value.Validate());
    public PreferencesSnapshot Load() { var value = _store.Load(); return new(value.Revision, value.Value); }
    public PreferencesSnapshot Save(UserPreferences value, Guid expectedRevision) { var saved = _store.Save(value, expectedRevision); return new(saved.Revision, saved.Value); }
}
