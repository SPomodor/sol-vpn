using static Sol.Visual.Shared.UiElements;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private async Task<bool> ProxyConflictDialogAsync()
    {
        var suppress = new CheckBox { Content = "Больше не показывать", Name = "SuppressProxyConflict" };
        var dialog = Dialog("Конфликт прокси", Stack(Text("В Windows уже настроен другой прокси или PAC. Временно заменить его? Прежние настройки будут сохранены и восстановлены при отключении."), suppress), "Продолжить");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
        if (suppress.IsChecked == true) Model.WarnProxyConflict = false;
        return true;
    }
    private FrameworkElement ProxyBehaviorSettings()
    {
        var warning = SettingsToggle("Предупреждать о другом прокси", () => Model.WarnProxyConflict, value => Model.WarnProxyConflict = value);
        ToolTipService.SetToolTip(warning, "Если предупреждение выключено, SOL временно заменит системный прокси или PAC без запроса. Прежние настройки сохраняются и восстанавливаются при отключении.");
        return SettingRow("Предупреждать о другом прокси", "Запрашивать подтверждение перед заменой системного прокси или PAC.", warning, "\uE774", true);
    }
    private FrameworkElement AutoBehaviorSettings()
    {
        var modes = new ComboBox { ItemsSource = new[] { "Выбранный прокси", "zapret" }, SelectedIndex = Model.AutoPreferVpn ? 0 : 1, Width = 200, MinHeight = 36 };
        var syncing = false;
        modes.SelectionChanged += (_, _) => { if (!syncing && !_preview && Model.CanEditRules && modes.SelectedIndex >= 0) Model.AutoPreferVpn = modes.SelectedIndex == 0; };
        Watch(() => { syncing = true;modes.SelectedIndex = Model.AutoPreferVpn ? 0 : 1;modes.IsEnabled = !_preview && Model.CanEditRules;syncing = false; });
        ToolTipService.SetToolTip(modes, "Для правил с галочкой «Использовать также zapret». Если работает один компонент, используется он. Если оба — выбранный приоритет. Оба выключены — напрямую.\nzapret поддерживает доменные условия; IP, процессы и сложные условия остаются в VPN, пока он включён.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(modes, "Приоритет прокси и zapret");
        return SettingRow("Приоритет маршрутизации", "Для правил с галочкой «Использовать также zapret», когда оба компонента включены.", modes, ((char)Symbol.Shuffle).ToString());
    }
    private FrameworkElement SubscriptionBehaviorSettings()
    {
        var merge = SettingsToggle("Объединять подписки", () => Model.MergeSubscriptions, value => Model.MergeSubscriptions = value, () => Model.CanConfigure);
        var enabled = SettingsToggle("Автообновление подписок", () => Model.AutoRefreshSubscriptions, value => Model.AutoRefreshSubscriptions = value);
        var interval = new NumberBox { Name = "SubscriptionRefreshHours", Value = Model.SubscriptionRefreshMinutes / 60d, Minimum = .25, Maximum = 720, SmallChange = 1, LargeChange = 12,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Width = 140 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(interval, "Интервал автообновления подписок в часах");
        var syncing = false;
        interval.ValueChanged += (_, _) => { if (!syncing && !_preview && Model.AutoRefreshSubscriptions && !Model.IsBusy && double.IsFinite(interval.Value)) Model.SubscriptionRefreshMinutes = (int)Math.Clamp(Math.Round(interval.Value * 60), 15, 43200); };
        Watch(() => { syncing = true;interval.Value = Model.SubscriptionRefreshMinutes / 60d;interval.IsEnabled = !_preview && Model.AutoRefreshSubscriptions && !Model.IsBusy;syncing = false; });
        var hint = "По умолчанию каждые 12 часов, пока SOL запущен; пропущенное обновление выполняется при следующем запуске. Локальные правила и работающий сеанс сохраняются. При ошибке загрузки остаётся прежняя версия подписки.";
        ToolTipService.SetToolTip(enabled, hint);ToolTipService.SetToolTip(interval, hint);
        var hours = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };hours.Children.Add(interval);
        var unit = Text("ч", "Caption");unit.VerticalAlignment = VerticalAlignment.Center;hours.Children.Add(unit);
        return SettingsSection("Подписки",
            SettingRow("Объединять подписки", "Общий список серверов и групп всех подписок и файлов.", merge, "\uE8F1", true),
            SettingRow("Автообновление подписок", "Обновлять по расписанию, пока SOL запущен. При ошибке сохраняется прежняя версия.", enabled, "\uE72C", true),
            SettingRow("Интервал обновления", "От 15 минут до 30 дней. По умолчанию — 12 часов.", hours, "\uE823"));
    }
}
