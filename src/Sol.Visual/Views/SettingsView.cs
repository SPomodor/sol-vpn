using static Sol.Visual.Shared.UiElements;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private ToggleSwitch SettingsToggle(string name, Func<bool> read, Action<bool> write, Func<bool>? canChange = null)
    {
        var toggle = new ToggleSwitch { OnContent = "", OffContent = "", Width = 40, MinWidth = 40 };
        AutomationProperties.SetName(toggle, name);
        var syncing = false;
        bool Enabled() => !_preview && (canChange?.Invoke() ?? !Model.IsBusy);
        void Sync() { syncing = true;toggle.IsOn = read();toggle.IsEnabled = Enabled();syncing = false; }
        toggle.Toggled += (_, _) => { if (!syncing) { if (Enabled()) write(toggle.IsOn);else Sync(); } };
        Watch(Sync);return toggle;
    }
    private FrameworkElement Settings()
    {
        var theme = new ComboBox { ItemsSource = new[] { "Системная", "Светлая", "Тёмная" }, SelectedIndex = (int)_root.RequestedTheme, Width = 200, MinHeight = 36, IsEnabled = !_preview };
        AutomationProperties.SetName(theme, "Тема приложения");
        theme.SelectionChanged += (_, _) =>
        {
            if (_preview || theme.SelectedIndex < 0 || (int)_root.RequestedTheme == theme.SelectedIndex) return;
            _root.RequestedTheme = (ElementTheme)theme.SelectedIndex;SaveTheme(_root.RequestedTheme);
        };
        var live = SettingsToggle("Изменения при работающем VPN", () => Model.AllowLiveConfiguration, value => Model.AllowLiveConfiguration = value);
        var tray = Text("В трей", "Caption");
        return Page("Настройки", "Оформление, подключение и поведение приложения",
            SettingsSection("Оформление",
                SettingRow("Тема приложения", "Системная тема следует настройкам Windows.", theme, "\uE790")),
            SettingsSection("Подключение и правила",
                SettingRow("Изменения при работающем VPN", "Менять сервер, режим и правила без ручного отключения.", live, "\uE8AB", true),
                ProxyBehaviorSettings(), AutoBehaviorSettings(), ServerPingSettingsPanel()),
            SubscriptionBehaviorSettings(),
            AgentSettings(),
            SettingsSection("Приложение",
                SettingRow("Закрытие окна", "Соединение продолжает работать, когда окно закрыто.", tray, ((char)Symbol.BackToWindow).ToString(), true),
                SettingRow("Папка данных", Model.IsDemo ? "Изменения демонстрационного режима хранятся только в памяти." : "Настройки, подписки и правила защищены учётной записью Windows.",
                    Command("Открыть", Model.OpenDataCommand), "\uE8B7", true),
                SettingRow("Завершить работу", "Остановить компоненты SOL и восстановить сетевые настройки приложения.",
                    Button("Выйти", () => _ = ExitAsync()), "\uE7E8", true)));
    }
}
