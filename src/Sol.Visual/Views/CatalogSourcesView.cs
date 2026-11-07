using static Sol.Visual.Shared.UiElements;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sol.Presentation;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private FrameworkElement CatalogSourceCard(string source, string name, string repository, string description,
        Command command, Func<bool> readAuto, Action<bool> writeAuto, Func<string> status)
    {
        var title = Text(name);title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;title.VerticalAlignment = VerticalAlignment.Center;
        title.TextWrapping = TextWrapping.NoWrap;title.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(title, repository + "\n" + description + "\nСохранённые стратегии доступны офлайн.");
        var load = Command("Загрузить", command);load.Width = load.MinWidth = 100;
        Watch(() => load.Content = Model.CatalogSourceProgress == source ? "Загрузка…" : "Загрузить");
        var auto = SettingsToggle("Автообновление " + name, readAuto, writeAuto);
        var autoLabel = Text("Автообновление", "Caption");autoLabel.VerticalAlignment = VerticalAlignment.Center;
        var autoControl = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, MinHeight = 36 };autoControl.Children.Add(autoLabel);autoControl.Children.Add(auto);
        ToolTipService.SetToolTip(auto, "Проверять этот источник раз в сутки. При ошибке рабочий каталог сохраняется.");
        ToolTipService.SetToolTip(load, source == "flowseal" ? "Загрузить стратегии Flowseal. Сначала выключите обход DPI." : "Загрузить стратегии " + name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(auto, "Автообновление " + name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(load, "Загрузить стратегии " + name);
        var progress = new ProgressRing { Width = 14, Height = 14 };
        var github = new HyperlinkButton { Content = "GitHub ↗", NavigateUri = new Uri("https://github.com/" + repository), Padding = new(0), MinHeight = 24, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var path = Text(repository, "Caption");path.TextWrapping = TextWrapping.NoWrap;path.TextTrimming = TextTrimming.CharacterEllipsis;path.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(path, repository);
        var state = Live(status, "Caption");state.MaxLines = 3;state.TextTrimming = TextTrimming.CharacterEllipsis;
        var feedback = SelectionRow(state, progress);feedback.MinHeight = 0;
        Watch(() =>
        {
            progress.IsActive = Model.CatalogSourceProgress == source;progress.Visibility = progress.IsActive ? Visibility.Visible : Visibility.Collapsed;
            feedback.Visibility = progress.IsActive || status() != "Сохранённые стратегии доступны офлайн" ? Visibility.Visible : Visibility.Collapsed;
        });
        var controls = new Grid { ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Right };
        controls.ColumnDefinitions.Add(new() { Width = new GridLength(100) });controls.ColumnDefinitions.Add(new() { Width = new GridLength(152) });
        controls.Children.Add(load);controls.Children.Add(autoControl);Grid.SetColumn(autoControl, 1);
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 2 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        for (var index = 0; index < 4; index++) row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.Children.Add(title);row.Children.Add(path);row.Children.Add(controls);row.Children.Add(github);
        Grid.SetRow(path, 1);Grid.SetColumn(controls, 1);Grid.SetColumn(github, 1);Grid.SetRow(github, 1);
        void Arrange(double width)
        {
            var narrow = width < 500;
            Grid.SetColumnSpan(title, narrow ? 2 : 1);Grid.SetColumnSpan(path, narrow ? 2 : 1);
            Grid.SetRow(controls, narrow ? 2 : 0);Grid.SetColumn(controls, narrow ? 0 : 1);Grid.SetColumnSpan(controls, narrow ? 2 : 1);
            Grid.SetRow(github, narrow ? 3 : 1);row.RowSpacing = narrow ? 4 : 2;
        }
        row.SizeChanged += (_, args) => Arrange(args.NewSize.Width);Arrange(600);
        var card = Panel(Stack(row, feedback));card.Name = "CatalogSource_" + source;
        ((StackPanel)card.Child).Spacing = 8;return card;
    }
}
