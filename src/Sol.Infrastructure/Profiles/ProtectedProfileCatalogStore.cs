using Sol.Core.Profiles;
using Sol.Infrastructure.Settings;

namespace Sol.Infrastructure.Profiles;

public sealed class ProtectedProfileCatalogStore : IProfileCatalogStore
{
    private readonly ProtectedJsonStore<ProfileCatalogState> _store;
    public ProtectedProfileCatalogStore(string directory) => _store = new(directory, "profiles", "SOL.profiles.v1", () => new(), state => state.Validate());
    public ProfileCatalogSnapshot Load() { var value = _store.Load(); return new(value.Revision, value.Value); }
    public ProfileCatalogSnapshot Save(ProfileCatalogState value, Guid expectedRevision)
    { var saved = _store.Save(value, expectedRevision); return new(saved.Revision, saved.Value); }
}
