using Sol.Core.Settings;
using static Sol.Visual.Shared.UiElements;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sol.Presentation;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private string PingSummary()
    {
        var mode = Model.PingMode switch { ServerPingMode.Tcp => "TCP", ServerPingMode.Icmp => "ICMP", _ => "mihomo" };
        var index = Array.FindIndex(ServerPingOptions.PresetUrls.ToArray(), preset => preset.Equals(Model.PingUrl, StringComparison.OrdinalIgnoreCase));
        var target = index switch { 0 => "Google", 1 => "Cloudflare", 2 => "Apple", _ => new Uri(Model.PingUrl).IdnHost };
        return $"{mode} · {target} · ожидание {Model.PingTimeoutMs / 1000d:0.##} с";
    }
    private FrameworkElement ServerPingSettingsPanel()
    {
        var row = SettingRow("Проверка задержки", PingSummary(), Button("Настроить", () => _ = PingSettingsDialogAsync()), "\uE9D9", true);
        var summary = FindVisual<TextBlock>(row, text => text.Text == PingSummary())!;summary.Name = "PingSettingsSummary";
        Watch(() => summary.Text = PingSummary());return row;
    }
    private async Task PingSettingsDialogAsync()
    {
        var mode = Model.PingMode;var timeoutMs = Model.PingTimeoutMs;
        var checks = new Dictionary<ServerPingMode, FontIcon>();
        var modeRows = new StackPanel { Spacing = 0 };
        foreach (var (value, title, description) in new[]
        {
            (ServerPingMode.Tcp, "TCP", "Соединение с портом сервера"),
            (ServerPingMode.Icmp, "ICMP", "Обычный сетевой ping"),
            (ServerPingMode.Mihomo, "Через mihomo", "HTTP-запрос через проверяемый профиль")
        })
        {
            if (modeRows.Children.Count > 0) modeRows.Children.Add(new Border { Style = Style("Divider") });
            var check = new FontIcon { Glyph = "\uE73E", FontSize = 16, Width = 24, Style = Style("PingSelectionIcon"), Visibility = value == mode ? Visibility.Visible : Visibility.Collapsed };
            checks.Add(value, check);
            var row = Button("", () => { mode = value;foreach (var entry in checks) entry.Value.Visibility = entry.Key == mode ? Visibility.Visible : Visibility.Collapsed; });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, title + ". " + description);
            row.Tag = "PingMode:" + value;row.Content = SelectionRow(Label(title, description), check);
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.BorderThickness = new(0);row.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            row.Padding = new(12, 7, 12, 7);row.CornerRadius = new(0);row.MinHeight = 54;
            modeRows.Children.Add(row);
        }
        var modeCard = new Border { Style = Style("Panel"), Padding = new(0), Child = modeRows };
        var url = new TextBox { Name = "PingProbeUrl", Text = Model.PingUrl, PlaceholderText = "https://example.org/", MaxLength = 2048, TextWrapping = TextWrapping.NoWrap, AcceptsReturn = false };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(url, "URL для проверки через mihomo");
        var presetButtons = new List<Button>();var labels = new[] { "Google", "Cloudflare", "Apple" };
        void RefreshPresets()
        {
            for (var index = 0; index < presetButtons.Count; index++)
                presetButtons[index].Style = url.Text.Trim().Equals(ServerPingOptions.PresetUrls[index], StringComparison.OrdinalIgnoreCase) ? Style("AccentButtonStyle") : null;
        }
        for (var index = 0; index < labels.Length; index++)
        {
            var captured = index;var button = Button(labels[index], () => url.Text = ServerPingOptions.PresetUrls[captured]);
            button.Tag = "PingUrlPreset:" + index;button.Padding = new(12, 4, 12, 4);presetButtons.Add(button);
        }
        url.TextChanged += (_, _) => RefreshPresets();RefreshPresets();
        var time = Text("", "PingTimeoutValue");time.Name = "PingTimeoutValue";time.MinWidth = 48;time.TextAlignment = TextAlignment.Right;time.VerticalAlignment = VerticalAlignment.Center;
        var minus = Button("−", () => { });var plus = Button("+", () => { });
        void RefreshTimeout()
        {
            time.Text = $"{timeoutMs / 1000d:0.##} с";minus.IsEnabled = timeoutMs > 500;plus.IsEnabled = timeoutMs < 60000;
        }
        minus.Click += (_, _) => { timeoutMs = Math.Max(500, timeoutMs - 500);RefreshTimeout(); };
        plus.Click += (_, _) => { timeoutMs = Math.Min(60000, timeoutMs + 500);RefreshTimeout(); };
        foreach (var button in new[] { minus, plus })
        {
            button.Width = button.MinWidth = 34;button.Height = 32;button.Padding = new(0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;button.VerticalContentAlignment = VerticalAlignment.Center;
            button.Content = new FontIcon { Glyph = button == minus ? "\uE738" : "\uE710", FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        minus.Tag = "PingTimeoutMinus";plus.Tag = "PingTimeoutPlus";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(minus, "Уменьшить таймаут на полсекунды");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(plus, "Увеличить таймаут на полсекунды");
        var stepper = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };stepper.Children.Add(time);stepper.Children.Add(minus);stepper.Children.Add(plus);RefreshTimeout();
        var urlCard = Panel(Stack(url, Actions(presetButtons.ToArray()), SelectionRow(Text("Время ожидания"), stepper)));
        var error = Text("", "InlineError");error.Visibility = Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        var body = Stack(Text("Метод проверки", "FieldTitle"), modeCard, Text("Тестовый адрес", "FieldTitle"), urlCard,
            Text("URL используется для проверки через mihomo.", "Caption"), error);
        body.Name = "PingSettingsBody";body.Spacing = 8;body.Width = Math.Clamp(_root.XamlRoot.Size.Width - 80, 240, 440);
        var dialog = Dialog("Проверка задержки", body);
        void UpdateEnabled() => dialog.IsPrimaryButtonEnabled = !_preview && !Model.IsPingingServers;
        System.ComponentModel.PropertyChangedEventHandler handler = (_, _) => UpdateEnabled();
        Model.PropertyChanged += handler;UpdateEnabled();
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                _foundation.Model.SavePreferences(_foundation.Model.Preferences with
                    { PingMode = mode, PingUrl = url.Text, PingTimeoutMs = timeoutMs });
                Model.SaveServerPingSettings(mode, url.Text, timeoutMs);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { args.Cancel = true;error.Text = exception.Message;error.Visibility = Visibility.Visible; }
        };
        try { await dialog.ShowAsync(); }
        finally { Model.PropertyChanged -= handler; }
    }
}
