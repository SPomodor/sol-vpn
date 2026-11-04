using Sol.Core.Connections;
using Sol.Infrastructure.Settings;

namespace Sol.Infrastructure.Windows;

public sealed class ProtectedProxyJournal : IProxyJournalStore
{
    private readonly ProtectedJsonStore<ProxyJournal> _store;
    public ProtectedProxyJournal(string directory) => _store = new(directory, "system-proxy", "SOL.proxy.v1", () => new(), value =>
    {
        if (value.Active is { } lease && (lease.Original is null || lease.Applied is null || lease.Owner is null || lease.Owner.Token == Guid.Empty))
            throw new InvalidDataException("Некорректный журнал системного прокси.");
    });
    public ProxyJournalSnapshot Load() { var value = _store.Load(); return new(value.Revision, value.Value); }
    public ProxyJournalSnapshot Save(ProxyJournal value, Guid expectedRevision)
    { var saved = _store.Save(value, expectedRevision); return new(saved.Revision, saved.Value); }
}
