using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sol.Infrastructure.Agent;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private bool _installingAgent;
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
        return SettingsSection("Системная служба",
            SettingRow("SOL Agent", "Автозапуск с Windows и системные права для mihomo и zapret2. Установка требует одного подтверждения UAC.", install, "\uE713"),
            SettingRow("Состояние службы", "Автозапуск службы не включает VPN автоматически.", Stack(status, restart), "\uE9D9", true));
    }
}
