namespace Sol.Core.Connections;

public sealed record SystemProxyState(int Flags, string Server, string Bypass, string AutoConfigUrl)
{
    public bool IsConfigured => (Flags & 14) != 0;
    public override string ToString() => $"SystemProxyState {{ Flags = {Flags}, Values = [redacted] }}";
}
public sealed record ProxyOwner(Guid Token, int ProcessId, DateTimeOffset StartedAt);
public sealed record SystemProxyLease(ProxyOwner Owner, SystemProxyState Original, SystemProxyState Applied);
public sealed record ProxyJournal(SystemProxyLease? Active = null);
public sealed record ProxyJournalSnapshot(Guid Revision, ProxyJournal Value);
public interface ISystemProxySettings
{
    SystemProxyState Read();
    void Write(SystemProxyState state);
}
public interface IProxyJournalStore
{
    ProxyJournalSnapshot Load();
    ProxyJournalSnapshot Save(ProxyJournal value, Guid expectedRevision);
}

public sealed class SystemProxyCoordinator(ISystemProxySettings settings, IProxyJournalStore store,
    ProxyOwner owner, Func<ProxyOwner, bool> isAlive)
{
    public bool HasConflict => settings.Read().IsConfigured;
    public bool HasRecovery => store.Load().Value.Active is not null;
    public bool OwnsLease => store.Load().Value.Active?.Owner.Token == owner.Token;
    public bool HasLiveForeignOwner => store.Load().Value.Active is { } lease && lease.Owner.Token != owner.Token && isAlive(lease.Owner);
    public bool OwnsCurrentSettings => store.Load().Value.Active is { } lease && lease.Owner.Token == owner.Token && settings.Read() == lease.Applied;
    public SystemProxyState CurrentSettings => settings.Read();
    public SystemProxyState? OriginalSettings => store.Load().Value.Active is { } lease && lease.Owner.Token == owner.Token ? lease.Original : null;
    public bool PrepareForAgentSession(bool running, int port)
    {
        if (running) return AdoptOrphanedLease(port);
        // A stopped session cannot retain a usable user-side lease, even if this UI adopted it earlier.
        if (HasRecovery) Restore();
        return false;
    }
    public bool AdoptOrphanedLease(int port)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        var journal = store.Load();
        if (journal.Value.Active is not { } previous) return false;
        var expected = new SystemProxyState(3, $"127.0.0.1:{port}", "<local>;localhost;127.*;[::1]", "");
        if (previous.Applied != expected || settings.Read() != previous.Applied) return false;
        if (previous.Owner.Token == owner.Token) return true;
        if (isAlive(previous.Owner)) return false;
        // A surviving agent still owns the working listener. Reattach its user-side journal without any OS mutation.
        store.Save(new(previous with { Owner = owner }), journal.Revision);
        return true;
    }
    public void Acquire(int port, bool allowReplace, SystemProxyState? expectedCurrent = null)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        var journal = store.Load();
        var current = settings.Read();
        if (expectedCurrent is not null && current != expectedCurrent) throw new InvalidOperationException("Системный прокси изменён другим приложением.");
        var applied = new SystemProxyState(3, $"127.0.0.1:{port}", "<local>;localhost;127.*;[::1]", "");
        if (journal.Value.Active is { } previous)
        {
            if (previous.Owner.Token == owner.Token && current == previous.Applied && previous.Applied == applied) return;
            throw new InvalidOperationException("Есть незавершённая сессия системного прокси SOL. Сначала выполните восстановление в диагностике.");
        }
        if (current.IsConfigured && !allowReplace) throw new InvalidOperationException("Замена существующего прокси/PAC не подтверждена.");
        // Durable intent precedes the OS mutation.
        var saved = store.Save(new(new(owner, current, applied)), journal.Revision);
        try
        {
            if (settings.Read() != current) throw new InvalidOperationException("Системный прокси изменён другим приложением.");
            settings.Write(applied);
            if (settings.Read() != applied) throw new InvalidOperationException("Windows не подтвердила установку прокси SOL.");
        }
        catch
        {
            if (settings.Read() == current) store.Save(new(), saved.Revision);
            throw;
        }
    }

    public bool Restore()
    {
        var journal = store.Load();
        if (journal.Value.Active is not { } lease) return false;
        if (lease.Owner.Token != owner.Token && isAlive(lease.Owner))
            throw new InvalidOperationException("Системным прокси управляет другой работающий экземпляр SOL.");
        var current = settings.Read();
        var restored = false;
        if (current == lease.Applied)
        {
            settings.Write(lease.Original);
            if (settings.Read() != lease.Original) throw new InvalidOperationException("Windows не подтвердила восстановление прокси.");
            restored = true;
        }
        // A different VPN/user now owns the settings: leave them alone.
        store.Save(new(), journal.Revision);
        return restored;
    }
}
