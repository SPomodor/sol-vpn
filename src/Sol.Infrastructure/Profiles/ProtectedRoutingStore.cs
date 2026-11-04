using Sol.Core.Routing;
using Sol.Infrastructure.Settings;

namespace Sol.Infrastructure.Profiles;

public sealed class ProtectedRoutingStore : IRoutingStore
{
    private readonly ProtectedJsonStore<RoutingState> _store;
    public ProtectedRoutingStore(string directory) => _store = new(directory, "routing", "SOL.routing.v1", () => new(), state => state.Validate());
    public RoutingSnapshot Load() { var value = _store.Load(); return new(value.Revision, value.Value); }
    public RoutingSnapshot Save(RoutingState value, Guid expectedRevision)
    { var saved = _store.Save(value, expectedRevision); return new(saved.Revision, saved.Value); }
}
