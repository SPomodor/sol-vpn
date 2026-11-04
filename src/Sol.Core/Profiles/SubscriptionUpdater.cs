using Sol.Core.Settings;

namespace Sol.Core.Profiles;

public sealed class SubscriptionUpdater(ProfileCatalog catalog, Func<UserPreferences> preferences, Action<string> notice)
{
    private readonly Dictionary<string, (DateTimeOffset RetryAt, int Failures)> _retries = [];
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do { await RefreshDueAsync(DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false); }
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }
    public async Task RefreshDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var settings = preferences();
        if (!settings.AutoRefreshSubscriptions) return;
        foreach (var subscription in catalog.State.Subscriptions.Where(s => s.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            now - s.UpdatedAt >= TimeSpan.FromMinutes(settings.SubscriptionRefreshMinutes)).ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_retries.TryGetValue(subscription.Id, out var retry) && retry.RetryAt > now) continue;
            try
            {
                await catalog.ImportAsync(subscription.Url, subscription.Name, subscription.Id, cancellationToken).ConfigureAwait(false);
                _retries.Remove(subscription.Id);
                notice($"Подписка «{subscription.Name}» обновлена автоматически.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception failure) when (failure is InvalidOperationException or IOException or ArgumentException or System.Security.Cryptography.CryptographicException)
            {
                var failures = Math.Min(5, retry.Failures + 1);
                _retries[subscription.Id] = (now.AddMinutes(Math.Min(60, 5 * (1 << (failures - 1)))), failures);
                notice($"Подписка «{subscription.Name}» не обновлена. Прежние данные сохранены; повтор запланирован.");
            }
        }
    }
}
