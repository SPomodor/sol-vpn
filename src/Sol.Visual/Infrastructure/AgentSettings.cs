using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sol.Infrastructure.Agent;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private bool _installingAgent;
    private readonly Sol.Infrastructure.Windows.InterfaceStartup _interfaceStartup = new();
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
        var status = Live(() => _foundation.Live?.UsesAgent == true ? AgentInstallation.Status : AgentInstallation.IsInstalled ? "Установлена · перезапустите SOL" : "Не установлена", "Caption");
        var autoAgent = SettingsToggle("Запускать службу с Windows", () => !Model.IsDemo && AgentInstallation.AutomaticStart, async value =>
        {
            _installingAgent = true;Model.Changed(null);
            try
            {
                if (!await AgentInstallation.ConfigureStartupAsync(value)) Model.Notice("Изменение автозапуска службы отменено.");
            }
            catch (Exception error) { Model.ReportOperationError(error); }
            finally { _installingAgent = false;Model.Changed(null); }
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
        var start = Button("Запустить службу", async () =>
        {
            _installingAgent = true;Model.Changed(null);
            try { if (!await AgentInstallation.StartAsync()) Model.Notice("Запуск службы отменён."); }
            catch (Exception error) { Model.ReportOperationError(error); }
            finally { _installingAgent = false;Model.Changed(null); }
        });
        Watch(() => { start.Visibility = AgentInstallation.IsInstalled && !AgentInstallation.Running ? Visibility.Visible : Visibility.Collapsed;start.IsEnabled = !_installingAgent && !Model.IsDemo; });
        return SettingsSection("Запуск и фоновая работа",
            SettingRow("Запускать службу с Windows", "Готовить сетевые компоненты до входа в систему. Изменение требует подтверждения Windows и не останавливает работающую службу.", autoAgent, "\uE713", true),
            SettingRow("Запускать интерфейс при входе в Windows", "Только для вашей учётной записи, без прав администратора.", autoUi, "\uE7F4", true),
            SettingRow("При автозапуске сворачивать в трей", "SOL будет доступен через значок рядом с часами. Обычный запуск по ярлыку открывает окно.", trayStartup, "\uE8B7", true),
            SettingRow("SOL Agent", "Системные права для mihomo и zapret2. Работает независимо от окна приложения.", install, "\uE713"),
            SettingRow("Состояние службы", "Автозапуск службы и интерфейса не включает VPN автоматически.", Stack(status, start, restart), "\uE9D9", true));
    }
}
