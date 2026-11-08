using Sol.Core.Diagnostics;
using Sol.Core.Settings;

namespace Sol.Presentation;

public sealed partial class ShellViewModel
{
    private Action? _startTelegram;
    private void AttachTelegram(ITelegramProxy telegram, Func<UserPreferences> preferences, Action<UserPreferences> save,
        Func<string, Task>? openUri, Action<string>? copyText)
    {
        _telegramService = telegram;
        void StateChanged() => Dispatch(SyncTelegram);
        void Log(string text) => Dispatch(() => AppendEvent(text));
        telegram.StateChanged += StateChanged;telegram.LogLine += Log;
        _liveCleanup.Add(() => { telegram.StateChanged -= StateChanged;telegram.LogLine -= Log; });
        void PersistSecret()
        {
            var current = preferences();
            if (current.TelegramSecret != telegram.SecretHex) save(current with { TelegramSecret = telegram.SecretHex });
        }
        void EnsureStarted()
        {
            if (telegram.IsRunning) return;
            if (preferences().TelegramSecret.Length > 0) telegram.Configure(preferences().TelegramPort, preferences().TelegramSecret);
            PersistSecret();
            telegram.Configure(preferences().TelegramPort, preferences().TelegramSecret);
            if (!telegram.Start()) throw new InvalidOperationException(telegram.StartError ?? "Не удалось запустить Telegram-прокси.");
            try { save(preferences() with { TelegramPort = telegram.Port }); }
            catch { telegram.Stop();throw; }
            RememberTelegramState?.Invoke(true);SyncTelegram();
        }
        _startTelegram = EnsureStarted;
        ToggleTelegramCommand = Command.FromAsync(_ =>
        {
            if (telegram.IsRunning) { try { RememberTelegramState?.Invoke(false); } finally { telegram.Stop(); } }
            else EnsureStarted();
            SyncTelegram();return Task.CompletedTask;
        }, ReportError);
        ApplyTelegramPortCommand = Command.FromAsync(_ =>
        {
            if (!int.TryParse(TelegramPortInput, out var port) || port is < 1 or > 65535) throw new InvalidOperationException("Порт должен быть от 1 до 65535.");
            PersistSecret();
            var oldPort = preferences().TelegramPort;
            var running = telegram.IsRunning;
            if (running) telegram.Stop();
            telegram.Configure(port, preferences().TelegramSecret);
            try
            {
                if (running && !telegram.Start()) throw new InvalidOperationException(telegram.StartError ?? "Порт недоступен.");
                save(preferences() with { TelegramPort = telegram.Port });
            }
            catch
            {
                telegram.Stop();telegram.Configure(oldPort, preferences().TelegramSecret);
                if (running) telegram.Start();
                throw;
            }
            finally { SyncTelegram(); }
            return Task.CompletedTask;
        }, ReportError);
        CheckTelegramChatCommand = Command.FromAsync(async _ =>
        {
            TelegramChatResult = "Проверяем MTProto-мост…";
            TelegramChatResult = await telegram.CheckAsync(false, _lifetime.Token);
        }, ReportError, () => telegram.IsRunning);
        CheckTelegramMediaCommand = Command.FromAsync(async _ =>
        {
            TelegramMediaResult = "Проверяем медиапуть MTProto…";
            TelegramMediaResult = await telegram.CheckAsync(true, _lifetime.Token);
        }, ReportError, () => telegram.IsRunning);
        CopyTelegramCommand = copyText is null ? new(_ => { }, () => false) : Command.FromAsync(_ => { EnsureStarted();copyText(telegram.ProxyLink);Notice("Ссылка работающего Telegram-прокси скопирована.");return Task.CompletedTask; }, ReportError);
        OpenTelegramCommand = openUri is null ? new(_ => { }, () => false) : Command.FromAsync(async _ => { EnsureStarted();await openUri(telegram.ProxyLink); }, ReportError);
        SyncTelegram();
    }
    private void SyncTelegram()
    {
        if (_telegramService is null) return;
        TelegramProxyRunning = _telegramService.IsRunning;
        if (TelegramProxyRunning) RememberTelegramState?.Invoke(true);
        RefreshTelegramRulePolicy();
        TelegramPortInput = _telegramService.Port.ToString();
        TelegramProxySecret = "dd" + _telegramService.SecretHex;
        ToggleTelegramCommand.Refresh();CheckTelegramChatCommand.Refresh();CheckTelegramMediaCommand.Refresh();
        Changed(null);
    }
}
