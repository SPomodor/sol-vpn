using Sol.Core.Connections;

namespace Sol.Presentation;

public sealed partial class ShellViewModel
{
    public Task RestoreTelegramAsync()
    {
        if (_telegramService is not null && !_telegramService.IsRunning) _startTelegram?.Invoke();
        return Task.CompletedTask;
    }
    public async Task RestoreZapretAsync()
    {
        if (_zapretService is null || _zapretService.Snapshot.Running || IsBusy) return;
        await RunLiveAsync(async () => { await _zapretService.StartAsync(BuildZapretRequest(), _lifetime.Token);RememberZapretState?.Invoke(true); });
    }
    public async Task RestoreVpnAsync(bool verifyExisting = false)
    {
        if (_connection is null || Connected && !verifyExisting || IsBusy) return;
        await RunLiveAsync(async () =>
        {
            if (_connection.Snapshot.Phase == ConnectionPhase.Connected)
            {
                if (verifyExisting) await _connection.SwitchAsync(BuildRequest(), _lifetime.Token);
                return;
            }
            await SelectVisibleSourceAsync();
            // Startup is not consent to replace another VPN's proxy/PAC, or to display elevation dialogs.
            await _connection.ConnectAsync(BuildRequest(), false, _lifetime.Token);
            RememberVpnState?.Invoke(true);
        });
    }
}
