using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Sol.Visual.Shared;

internal static partial class UiElements
{
    internal static Style Style(string key) => (Style)Application.Current.Resources[key];
    internal static TextBlock Text(string text, string? style = null)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Style = style == null ? null : Style(style) };
        if (style is "PageTitle" or "SectionTitle") Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(block, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return block;
    }
    internal static StackPanel Stack(params UIElement[] children)
    {
        var stack = new StackPanel { Spacing = 12 };
        foreach (var child in children) stack.Children.Add(child);return stack;
    }
    internal static WrapPanel Actions(params UIElement[] children)
    {
        var panel = new WrapPanel();foreach (var child in children) panel.Children.Add(child);return panel;
    }
    internal static Button Button(string label, Action action, bool accent = false)
    {
        var button = new Button { Content = label, MinHeight = 36 };
        if (accent) button.Style = Style("AccentButtonStyle");
        button.Click += (_, _) => action();return button;
    }
    internal static Grid Row(FrameworkElement body, FrameworkElement action)
    {
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 0, MinHeight = 36 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.Children.Add(body);grid.Children.Add(action);Grid.SetColumn(action, 1);
        action.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        grid.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 510;
            grid.RowSpacing = narrow ? 8 : 0;
            Grid.SetColumn(action, narrow ? 0 : 1);Grid.SetRow(action, narrow ? 1 : 0);Grid.SetColumnSpan(action, narrow ? 2 : 1);
            Grid.SetColumnSpan(body, narrow ? 2 : 1);
        };
        return grid;
    }
    internal static Action WatchElement(FrameworkElement element, INotifyPropertyChanged source, Action update)
    {
        var subscribed = false;
        var disposed = false;
        PropertyChangedEventHandler handler = (_, _) => update();
        RoutedEventHandler loaded = (_, _) => { if (disposed) return;if (!subscribed) { subscribed = true;source.PropertyChanged += handler; }update(); };
        RoutedEventHandler unloaded = (_, _) => { if (subscribed) { subscribed = false;source.PropertyChanged -= handler; } };
        element.Loaded += loaded;element.Unloaded += unloaded;
        update();
        return () =>
        {
            disposed = true;
            if (subscribed) { subscribed = false;source.PropertyChanged -= handler; }
            element.Loaded -= loaded;element.Unloaded -= unloaded;
        };
    }
    internal static ListView List(System.Collections.IEnumerable items, Func<object, UIElement> render, double height = 440)
    {
        var list = new ListView { ItemsSource = items, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false, MaxHeight = height, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        list.ContainerContentChanging += (_, e) =>
        {
            if (!e.InRecycleQueue)
            {
                e.ItemContainer.Padding = new(0);e.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                var content = render(e.Item);
                e.ItemContainer.ContentTemplate = null;e.ItemContainer.Content = content is Border { Tag: "SolListRow" } ? content : new Border { Child = content, Style = Style("ListRow") };e.Handled = true;
            }
        };
        return list;
    }
    internal static T? FindVisual<T>(DependencyObject parent, Func<T, bool> predicate) where T : DependencyObject
    {
        if (parent is T found && predicate(found)) return found;
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var result = FindVisual(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i), predicate);
            if (result != null) return result;
        }
        return null;
    }
}
