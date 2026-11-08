using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private async Task VerifyUnifiedSettingsAsync(string directory)
    {
        Model.Page = "settings";RefreshPage();await Task.Delay(100);
        ToggleSwitch Toggle(string name) => FindVisual<ToggleSwitch>(_pageHost, control => AutomationProperties.GetName(control) == name)
            ?? throw new InvalidOperationException("Settings switch missing: " + name);
        async Task CheckToggle(string name, Func<bool> read, Func<bool> saved)
        {
            var initial = read();var control = Toggle(name);
            ((IToggleProvider)new ToggleSwitchAutomationPeer(control).GetPattern(PatternInterface.Toggle)).Toggle();await Task.Delay(30);
            if (read() == initial || saved() != read()) throw new InvalidOperationException("Settings switch was not saved: " + name);
            ((IToggleProvider)new ToggleSwitchAutomationPeer(control).GetPattern(PatternInterface.Toggle)).Toggle();await Task.Delay(30);
            if (read() != initial || saved() != initial) throw new InvalidOperationException("Settings switch did not restore: " + name);
        }
        await CheckToggle("Изменения при работающем VPN", () => Model.AllowLiveConfiguration, () => _foundation.Model.Preferences.AllowLiveConfiguration);
        await CheckToggle("Предупреждать о другом прокси", () => Model.WarnProxyConflict, () => _foundation.Model.Preferences.WarnProxyConflict);
        await CheckToggle("Объединять подписки", () => Model.MergeSubscriptions, () => _foundation.Model.Preferences.MergeSubscriptions);
        await CheckToggle("Автообновление подписок", () => Model.AutoRefreshSubscriptions, () => _foundation.Model.Preferences.AutoRefreshSubscriptions);
        var trayRow = VisualElements<Border>(_pageHost).Single(row => row.Name == "SettingsRow" && row.Tag?.ToString() == "При автозапуске сворачивать в трей");
        if (trayRow.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Tray startup row remains visible with interface startup off.");
        var autoUi = Toggle("Запускать интерфейс при входе в Windows");
        ((IToggleProvider)new ToggleSwitchAutomationPeer(autoUi).GetPattern(PatternInterface.Toggle)).Toggle();await Task.Delay(30);
        if (!_interfaceStartup.Enabled || trayRow.Visibility != Visibility.Visible) throw new InvalidOperationException("Enabling isolated interface startup did not reveal the tray row.");
        await CheckToggle("Восстанавливать VPN после перезагрузки", () => _foundation.Model.Preferences.RestoreVpnAfterRestart, () => _foundation.Model.Preferences.RestoreVpnAfterRestart);
        ((IToggleProvider)new ToggleSwitchAutomationPeer(autoUi).GetPattern(PatternInterface.Toggle)).Toggle();await Task.Delay(30);
        if (_interfaceStartup.Enabled || trayRow.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Disabling interface startup did not hide the tray row.");
        var interval = FindVisual<NumberBox>(_pageHost, control => control.Name == "SubscriptionRefreshHours")!;
        var automatic = Model.AutoRefreshSubscriptions;var minutes = Model.SubscriptionRefreshMinutes;
        Toggle("Автообновление подписок").IsOn = false;
        if (interval.IsEnabled) throw new InvalidOperationException("Refresh interval is editable while automatic refresh is disabled.");
        Toggle("Автообновление подписок").IsOn = true;interval.Value = 3.5;
        if (Model.SubscriptionRefreshMinutes != 210 || _foundation.Model.Preferences.SubscriptionRefreshMinutes != 210)
            throw new InvalidOperationException("Settings interval did not save hours as minutes.");
        interval.Value = minutes / 60d;Toggle("Автообновление подписок").IsOn = automatic;
        var priority = FindVisual<ComboBox>(_pageHost, control => AutomationProperties.GetName(control) == "Приоритет прокси и zapret")!;
        var preferVpn = Model.AutoPreferVpn;priority.SelectedIndex = preferVpn ? 1 : 0;
        if (Model.AutoPreferVpn == preferVpn || _foundation.Model.Preferences.AutoPreferVpn != Model.AutoPreferVpn) throw new InvalidOperationException("Settings priority was not saved.");
        priority.SelectedIndex = preferVpn ? 0 : 1;
        var theme = FindVisual<ComboBox>(_pageHost, control => AutomationProperties.GetName(control) == "Тема приложения")!;
        var previousTheme = _root.RequestedTheme;theme.SelectedIndex = previousTheme == ElementTheme.Dark ? 1 : 2;
        if (_foundation.Model.Preferences.Theme != _root.RequestedTheme.ToString()) throw new InvalidOperationException("Settings theme was not saved.");
        theme.SelectedIndex = (int)previousTheme;
        Model.VpnTransition = true;
        if (Toggle("Объединять подписки").IsEnabled || priority.IsEnabled || interval.IsEnabled) throw new InvalidOperationException("Settings controls remained editable during transition.");
        Model.VpnTransition = false;
        if (!Toggle("Объединять подписки").IsEnabled || !priority.IsEnabled) throw new InvalidOperationException("Settings controls did not recover after transition.");
        foreach (var skin in new[] { ElementTheme.Light, ElementTheme.Dark })
        foreach (var width in new[] { 1160, 640, 480 })
        {
            _root.RequestedTheme = skin;AppWindow.Resize(new Windows.Graphics.SizeInt32(width, 840));RefreshPage();await Task.Delay(100);
            var scroll = FindVisual<ScrollViewer>(_pageHost, _ => true)!;
            foreach (var row in VisualElements<Border>(_pageHost).Where(row => row.Name == "SettingsRow"))
            {
                var position = row.TransformToVisual(_pageHost).TransformPoint(new(0, 0));
                if (position.X < -1 || position.X + row.ActualWidth > _pageHost.ActualWidth + 1) throw new InvalidOperationException("Settings row overflows at width " + width);
            }
            await CaptureAsync(Path.Combine(directory, $"{skin}-{width}-settings-top.png"), _root);
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);await Task.Delay(80);
            await CaptureAsync(Path.Combine(directory, $"{skin}-{width}-settings-bottom.png"), _root);
            Model.Page = "zapret";_dpiTab = "Каталоги и настройки";RefreshPage();await Task.Delay(100);
            await CaptureAsync(Path.Combine(directory, $"{skin}-{width}-dpi-settings.png"), _root);
            Model.Page = "settings";
        }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1160, 840));_root.RequestedTheme = previousTheme;_dpiTab = "Стратегии";RefreshPage();
        File.WriteAllText(Path.Combine(directory, "settings-result.txt"), "PASS: native settings switches, preferences persistence, priority, theme, refresh interval units and disabled states; settings/DPI Light/Dark at 1160/640/480 with no horizontal overflow. Isolated storage, no network capture or component start.");
    }
}
