using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sol.Infrastructure.Agent;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private bool _installingAgent;
    private bool? _pendingAgentStartup;
    private string _serviceSettingsMessage = "";
    private readonly Sol.Infrastructure.Windows.InterfaceStartup _interfaceStartup;
    private FrameworkElement AgentSettings()
    {
        var install = Button(AgentInstallation.IsInstalled ? "Обновить службу" : "Установить службу", async () =>
        {
            if (_installingAgent || Model.IsDemo) return;
            _installingAgent = true;Model.Changed(null);
            try
            {
                if (await AgentInstallation.InstallAsync(AppContext.BaseDirectory))
                {
                    Model.Notice("Служба SOL установлена: автозапуск Windows, учётная запись SYSTEM. Перезапустите приложение для подключения к службе.");
                    Model.Changed(null);
                }
                else Model.Notice("Установка службы отменена. Текущая схема работы сохранена.");
            }
            catch (Exception error) { Model.ReportOperationError(error); }
            finally { _installingAgent = false;Model.Changed(null); }
        });
        var restart = Button("Перезапустить SOL", async () =>
        {
            try { Sol.Infrastructure.Windows.ApplicationLauncher.RestartNormally(["--page=settings"]);await ExitAsync(); }
            catch (Exception error) { Model.ReportOperationError(error); }
        });
        Watch(() =>
        {
            var idle = !Model.IsDemo && !_installingAgent && !Model.IsBusy && !Model.IsAutoRunning && !Model.Connected && !Model.ZapretEnabled && !Model.TelegramProxyRunning;
            install.IsEnabled = idle;install.Content = AgentInstallation.IsInstalled ? "Обновить службу" : "Установить службу";
            restart.Visibility = AgentInstallation.IsInstalled && _foundation.Live?.UsesAgent != true ? Visibility.Visible : Visibility.Collapsed;
            restart.IsEnabled = idle;
        });
        var statusLabel = Text("", "Caption");statusLabel.Name = "AgentServiceStatus";
        var statusDot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center };
        var modeLabel = Text("", "Caption");modeLabel.Opacity = .65;
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        status.Children.Add(statusDot);status.Children.Add(statusLabel);status.Children.Add(modeLabel);
        var statusMessage = Live(() => _serviceSettingsMessage, "Caption");statusMessage.FontSize = 12;
        Watch(() =>
        {
            var serviceState = AgentInstallation.ReadState();var installed = serviceState.Installed;var running = serviceState.Running;
            statusLabel.Text = serviceState.Error != null ? "Нет доступа к состоянию" : running ? "Работает" : installed ? "Остановлена" : "Не установлена";
            ToolTipService.SetToolTip(statusLabel, serviceState.Error ?? AgentInstallation.Status);
            statusDot.Style = Style(running ? "ServiceRunningDot" : "ServiceIdleDot");
            modeLabel.Text = installed ? serviceState.Automatic ? "· Авто" : "· Вручную" : "";
            statusMessage.Text = _serviceSettingsMessage.Length > 0 ? _serviceSettingsMessage : serviceState.Error ?? "";
            statusMessage.Visibility = statusMessage.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        });
        var autoAgent = SettingsToggle("Запускать службу с Windows", () => _pendingAgentStartup ?? (!Model.IsDemo && AgentInstallation.AutomaticStart), async value =>
        {
            _pendingAgentStartup = value;_serviceSettingsMessage = "Ожидание подтверждения…";_installingAgent = true;Model.Changed(null);
            try
            {
                if (!await AgentInstallation.ConfigureStartupAsync(value)) { _serviceSettingsMessage = "Изменение отменено.";Model.Notice(_serviceSettingsMessage); }
                else _serviceSettingsMessage = "";
            }
            catch (Exception error) { _serviceSettingsMessage = "Не удалось изменить. Подробнее в диагностике.";Model.ReportOperationError(error); }
            finally { _pendingAgentStartup = null;_installingAgent = false;Model.Changed(null); }
        }, () => !Model.IsDemo && !_installingAgent && AgentInstallation.IsInstalled);
        var autoUi = SettingsToggle("Запускать интерфейс при входе в Windows", () => !Model.IsDemo && _interfaceStartup.Enabled, value =>
        {
            try { _interfaceStartup.Configure(value, Environment.ProcessPath!, _foundation.Model.Preferences.StartInterfaceInTray); }
            catch (Exception error) { Model.ReportOperationError(error); }
            finally { Model.Changed(null); }
        }, () => !Model.IsDemo);
        var trayStartup = SettingsToggle("При автозапуске сворачивать в трей", () => _foundation.Model.Preferences.StartInterfaceInTray, value =>
        {
            var previous = _foundation.Model.Preferences;
            try
            {
                _foundation.Model.SavePreferences(previous with { StartInterfaceInTray = value });
                if (_interfaceStartup.Enabled) _interfaceStartup.Configure(true, Environment.ProcessPath!, value);
            }
            catch (Exception error)
            {
                try { _foundation.Model.SavePreferences(previous); } catch (Exception rollback) { Model.ReportOperationError(rollback); }
                Model.ReportOperationError(error);
            }
            finally { Model.Changed(null); }
        }, () => !Model.IsDemo && _interfaceStartup.Enabled);
        var trayRow = SettingRow("При автозапуске сворачивать в трей", "SOL будет доступен через значок рядом с часами. Обычный запуск по ярлыку открывает окно.", trayStartup, "\uE8B7", true);
        Watch(() => trayRow.Visibility = !Model.IsDemo && _interfaceStartup.Enabled ? Visibility.Visible : Visibility.Collapsed);
        var restoreVpn = SettingsToggle("Восстанавливать VPN после перезагрузки", () => _foundation.Model.Preferences.RestoreVpnAfterRestart, value =>
        {
            try { _foundation.Model.SavePreferences(_foundation.Model.Preferences with { RestoreVpnAfterRestart = value, VpnWasConnected = Model.Connected }); }
            catch (Exception error) { Model.ReportOperationError(error); }
            finally { Model.Changed(null); }
        }, () => !Model.IsDemo && _interfaceStartup.Enabled && !Model.IsBusy);
        var restoreRow = SettingRow("Восстанавливать VPN после перезагрузки", "При автозапуске SOL подключаться, если VPN был включён. Нужен автозапуск интерфейса; ручное отключение VPN отменяет восстановление.", restoreVpn, "\uE777", true);
        Watch(() => restoreRow.Visibility = !Model.IsDemo && _interfaceStartup.Enabled ? Visibility.Visible : Visibility.Collapsed);
        FrameworkElement RestoreComponent(string title, Func<bool> read, Action<bool> save)
        {
            var toggle = SettingsToggle(title, read, value =>
            {
                try { save(value); } catch (Exception error) { Model.ReportOperationError(error); } finally { Model.Changed(null); }
            }, () => !Model.IsDemo && _interfaceStartup.Enabled && !Model.IsBusy);
            var row = SettingRow(title, "При автозапуске SOL восстановить, если был включён.", toggle, "\uE777", true);
            Watch(() => row.Visibility = !Model.IsDemo && _interfaceStartup.Enabled ? Visibility.Visible : Visibility.Collapsed);return row;
        }
        var restoreZapret = RestoreComponent("Восстанавливать обход DPI", () => _foundation.Model.Preferences.RestoreZapretAfterRestart,
            value => _foundation.Model.SavePreferences(_foundation.Model.Preferences with { RestoreZapretAfterRestart = value, ZapretWasRunning = Model.ZapretEnabled }));
        var restoreTelegram = RestoreComponent("Восстанавливать Telegram-прокси", () => _foundation.Model.Preferences.RestoreTelegramAfterRestart,
            value => _foundation.Model.SavePreferences(_foundation.Model.Preferences with { RestoreTelegramAfterRestart = value, TelegramWasRunning = Model.TelegramProxyRunning }));
        var start = Button("Запустить службу", async () =>
        {
            _installingAgent = true;Model.Changed(null);
            try { if (!await AgentInstallation.StartAsync()) Model.Notice("Запуск службы отменён."); }
            catch (Exception error) { Model.ReportOperationError(error); }
            finally { _installingAgent = false;Model.Changed(null); }
        });
        Watch(() => { start.Visibility = AgentInstallation.IsInstalled && !AgentInstallation.Running ? Visibility.Visible : Visibility.Collapsed;start.IsEnabled = !_installingAgent && !Model.IsDemo; });
        var statusControls = Stack(status, statusMessage, start, restart);statusControls.Spacing = 6;
        return SettingsSection("Запуск и фоновая работа",
            SettingRow("Запускать службу с Windows", "Автоматически запускать фоновый агент. При выключении текущее подключение сохраняется. Изменение требует прав администратора.", autoAgent, "\uE713", true),
            SettingRow("Запускать интерфейс при входе в Windows", "Только для вашей учётной записи, без прав администратора.", autoUi, "\uE7F4", true),
            trayRow,
            restoreRow,
            restoreZapret,
            restoreTelegram,
            SettingRow("SOL Agent", "Системные права для mihomo и zapret2. Работает независимо от окна приложения.", install, "\uE713"),
            SettingRow("Состояние службы", "Фоновый агент SOL", statusControls, "\uE9D9"));
    }
    private async Task RestoreStartupComponentsAsync()
    {
        var preferences = _foundation.Model.Preferences;
        if (_foundation.Live is null || !(preferences.RestoreVpnAfterRestart && preferences.VpnWasConnected || preferences.RestoreZapretAfterRestart && preferences.ZapretWasRunning || preferences.RestoreTelegramAfterRestart && preferences.TelegramWasRunning)) return;
        try
        {
            var token = _startupRestoreStop.Token;
            Model.Notice("Автовосстановление: ожидаем готовность компонентов SOL.");
            if (_foundation.Live.UsesAgent)
            {
                if (!await AgentInstallation.WaitUntilReadyAsync()) { Model.Notice("Компоненты SOL не восстановлены: служба ещё не готова.");return; }
            }
            if (_exiting) return;
            var privileged = _foundation.Live.UsesAgent || Sol.Infrastructure.Windows.ApplicationLauncher.IsElevated();
            async Task Restore(string name, Func<Task> action)
            {
                Model.Notice("Автовосстановление: запуск " + name + ".");
                try { await action();Model.Notice("Автовосстановление: команда запуска " + name + " выполнена."); }
                catch (Exception error) { Model.ReportOperationError(error); }
            }
            var latest = _foundation.Model.Preferences;
            if (latest.RestoreTelegramAfterRestart && latest.TelegramWasRunning) await Restore("Telegram", Model.RestoreTelegramAsync);
            latest = _foundation.Model.Preferences;
            if (latest.RestoreVpnAfterRestart && latest.VpnWasConnected || latest.RestoreZapretAfterRestart && latest.ZapretWasRunning)
            {
                Model.Notice("Автовосстановление: ожидаем сетевой интерфейс и шлюз Windows.");
                if (!await Sol.Infrastructure.Windows.StartupNetwork.WaitAsync(token)) { Model.Notice("Автовосстановление: сеть Windows не готова, VPN и обход DPI не запущены.");return; }
            }
            latest = _foundation.Model.Preferences;
            if (latest.RestoreZapretAfterRestart && latest.ZapretWasRunning)
            {
                if (privileged) await Restore("обхода DPI", Model.RestoreZapretAsync);
                else Model.Notice("Для автоматического восстановления обхода DPI установите службу SOL Agent.");
            }
            latest = _foundation.Model.Preferences;
            if (!_exiting && latest.RestoreVpnAfterRestart && latest.VpnWasConnected)
            {
                if (!Model.IsTun || privileged)
                {
                    for (var attempt = 0; attempt < 2 && !_exiting; attempt++)
                    {
                        latest = _foundation.Model.Preferences;
                        if (!latest.RestoreVpnAfterRestart || !latest.VpnWasConnected) break;
                        for (var wait = 0; wait < 100 && Model.IsBusy && !_exiting; wait++) await Task.Delay(100, token);
                        if (_exiting || Model.IsBusy) { Model.Notice("Автовосстановление VPN отложено: другая операция ещё выполняется.");break; }
                        Model.Notice($"Автовосстановление VPN: попытка {attempt + 1}, режим {(Model.IsTun ? "TUN" : "системный прокси")}.");
                        try
                        {
                            await Model.RestoreVpnAsync(verifyExisting: true);
                            Model.Notice("Автовосстановление VPN: " + _foundation.Live.Connection.Snapshot.Phase + ".");break;
                        }
                        catch (Exception error)
                        {
                            Model.ReportOperationError(error);
                            if (attempt == 0) { Model.Notice("Автовосстановление VPN: повтор после подготовки сети.");await Task.Delay(2000, token); }
                        }
                    }
                }
                else Model.Notice("Для автоматического восстановления TUN установите службу SOL Agent.");
            }
        }
        catch (OperationCanceledException) when (_exiting) { }
        catch (Exception error) { Model.ReportOperationError(error); }
    }
}
