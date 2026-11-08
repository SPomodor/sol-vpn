using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace Sol.Visual.Shared;

internal static partial class UiElements
{
    internal static FrameworkElement SettingRow(string title, string description, FrameworkElement control, string glyph, bool keepControlRight = false)
    {
        var heading = Text(title, "FieldTitle");heading.FontSize = 14;
        var caption = Text(description, "Caption");
        var labels = Stack(heading, caption);labels.Spacing = 3;labels.VerticalAlignment = VerticalAlignment.Center;
        var icon = new FontIcon { Glyph = glyph, Style = Style("SettingsIcon"), Width = 20, VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnSpacing = 14, RowSpacing = 0, MinHeight = 44 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.Children.Add(icon);grid.Children.Add(labels);Grid.SetColumn(labels, 1);
        grid.Children.Add(control);Grid.SetColumn(control, 2);control.VerticalAlignment = VerticalAlignment.Center;
        if (string.IsNullOrWhiteSpace(AutomationProperties.GetName(control))) AutomationProperties.SetName(control, title);
        AutomationProperties.SetHelpText(control, description);
        grid.SizeChanged += (_, args) =>
        {
            var narrow = !keepControlRight && args.NewSize.Width < 560;
            grid.RowSpacing = narrow ? 12 : 0;
            Grid.SetColumnSpan(labels, narrow ? 2 : 1);
            Grid.SetColumn(control, narrow ? 1 : 2);Grid.SetRow(control, narrow ? 1 : 0);Grid.SetColumnSpan(control, narrow ? 2 : 1);
            control.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        };
        return new Border { Name = "SettingsRow", Tag = title, Padding = new(16, 14, 16, 14), Child = grid };
    }
    internal static FrameworkElement SettingsGroup(params UIElement[] rows)
    {
        var content = new StackPanel { Spacing = 0 };
        var entries = new List<(UIElement Row, Border? Divider)>();
        foreach (var row in rows)
        {
            Border? divider = null;
            if (content.Children.Count > 0) { divider = new Border { Style = Style("Divider"), Margin = new(50, 0, 16, 0) };content.Children.Add(divider); }
            content.Children.Add(row);
            entries.Add((row, divider));
            row.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => SyncDividers());
        }
        void SyncDividers()
        {
            var previousVisible = false;
            foreach (var entry in entries)
            {
                var visible = entry.Row.Visibility == Visibility.Visible;
                if (entry.Divider is not null) entry.Divider.Visibility = visible && previousVisible ? Visibility.Visible : Visibility.Collapsed;
                previousVisible |= visible;
            }
        }
        SyncDividers();
        return new Border { Style = Style("Panel"), Padding = new(0), Child = content };
    }
    internal static FrameworkElement SettingsSection(string title, params UIElement[] rows)
    {
        var heading = Text(title, "SectionTitle");heading.FontSize = 16;heading.Margin = new(0, 8, 0, 0);
        var section = Stack(heading, SettingsGroup(rows));section.Spacing = 8;return section;
    }
}
