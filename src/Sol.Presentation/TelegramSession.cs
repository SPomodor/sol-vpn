using Sol.Core.Diagnostics;
using Sol.Core.Settings;

namespace Sol.Presentation;

public sealed partial class ShellViewModel
{
    public Command CopyTelegramDiagnosticsCommand { get; private set; } = new(_ => { }, () => false);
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
            PersistSecret();
            telegram.Configure(preferences().TelegramPort, preferences().TelegramSecret);
            if (!telegram.Start()) throw new InvalidOperationException(telegram.StartError ?? "Не удалось запустить Telegram-прокси.");
            try { save(preferences() with { TelegramPort = telegram.Port }); }
            catch { telegram.Stop();throw; }
            SyncTelegram();
        }
        ToggleTelegramCommand = Command.FromAsync(_ =>
        {
            if (telegram.IsRunning) telegram.Stop();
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
        CopyTelegramDiagnosticsCommand = copyText is null ? new(_ => { }, () => false) : Command.FromAsync(_ =>
        {
            copyText($"Telegram: {(telegram.IsRunning ? "включён" : "выключен")}, порт {telegram.Port}; VPN: {(Connected ? IsTun ? "TUN" : "прокси" : "выключен")}; zapret: {ZapretEnabled}\n" +
                string.Join('\n', Events.Where(line => line.Contains("[tg-proxy]", StringComparison.Ordinal)).Take(100).Reverse())
                    .Replace(telegram.SecretHex, "[секрет скрыт]", StringComparison.OrdinalIgnoreCase));
            Notice("Диагностика Telegram скопирована без секрета подключения.");return Task.CompletedTask;
        }, ReportError);
        SyncTelegram();
    }
    private void SyncTelegram()
    {
        if (_telegramService is null) return;
        TelegramProxyRunning = _telegramService.IsRunning;
        TelegramPortInput = _telegramService.Port.ToString();
        TelegramProxySecret = "dd" + _telegramService.SecretHex;
        ToggleTelegramCommand.Refresh();CheckTelegramChatCommand.Refresh();CheckTelegramMediaCommand.Refresh();
        Changed(null);
    }
}
