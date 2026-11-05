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
        var warning = Check("Предупреждать о другом прокси или PAC", () => Model.WarnProxyConflict, value => Model.WarnProxyConflict = value);
        ToolTipService.SetToolTip(warning, "Если предупреждение выключено, SOL временно заменит системный прокси или PAC без запроса. Прежние настройки сохраняются и восстанавливаются при отключении.");
        return Panel(Stack(Text("Прокси и PAC", "FieldTitle"), warning));
    }
    private FrameworkElement AutoBehaviorSettings()
    {
        var modes = new ComboBox { ItemsSource = new[] { "Приоритет VPN", "Приоритет zapret" }, SelectedIndex = Model.AutoPreferVpn ? 0 : 1, MinWidth = 180 };
        modes.SelectionChanged += (_, _) => { if (!_preview) Model.AutoPreferVpn = modes.SelectedIndex == 0; };
        Watch(() => modes.IsEnabled = !_preview && Model.CanEditRules);
        ToolTipService.SetToolTip(modes, "Для правил с галочкой «Использовать также zapret». Если работает один компонент, используется он. Если оба — выбранный приоритет. Оба выключены — напрямую.\nzapret поддерживает доменные условия; IP, процессы и сложные условия остаются в VPN, пока он включён.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(modes, "Приоритет прокси и zapret");
        return Panel(Row(Label("Прокси и zapret", "Приоритет для правил с совместной работой"), modes));
    }
    private FrameworkElement SubscriptionBehaviorSettings()
    {
        var merge = Check("Объединять подписки", () => Model.MergeSubscriptions, value => Model.MergeSubscriptions = value);
        Watch(() => merge.IsEnabled = !_preview && Model.CanConfigure);
        var enabled = Check("Автообновление подписок", () => Model.AutoRefreshSubscriptions, value => Model.AutoRefreshSubscriptions = value);
        var interval = new NumberBox { Name = "SubscriptionRefreshHours", Value = Model.SubscriptionRefreshMinutes / 60d, Minimum = .25, Maximum = 720, SmallChange = 1, LargeChange = 12,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Width = 140 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(interval, "Интервал автообновления подписок в часах");
        interval.ValueChanged += (_, _) => { if (!_preview && double.IsFinite(interval.Value)) Model.SubscriptionRefreshMinutes = (int)Math.Clamp(Math.Round(interval.Value * 60), 15, 43200); };
        Watch(() => interval.IsEnabled = !_preview && Model.AutoRefreshSubscriptions && !Model.IsBusy);
        var hint = "По умолчанию каждые 12 часов, пока SOL запущен; пропущенное обновление выполняется при следующем запуске. Локальные правила и работающий сеанс сохраняются. При ошибке загрузки остаётся прежняя версия подписки.";
        ToolTipService.SetToolTip(enabled, hint);ToolTipService.SetToolTip(interval, hint);
        return Panel(Stack(merge, Text("По умолчанию каждый источник показывает только свои серверы и группы. Объединение включает общий список подписок и файлов.", "Caption"), enabled, SelectionRow(Text("Интервал, часы"), interval)));
    }
}
