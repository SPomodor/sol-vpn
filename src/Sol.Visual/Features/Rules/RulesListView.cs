using Sol.Presentation.Rules;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Sol.Visual.Shared.UiElements;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;

namespace Sol.Visual.Features.Rules;

public sealed class RulesListView : ContentControl, IDisposable
{
    private readonly HashSet<Action> _subscriptions = [];
    private bool _disposed;
    private readonly IRulesListModel Model;
    private readonly ListView _list;
    private readonly bool _preview;
    private readonly Func<string, Task> _editRule;
    private readonly Func<string, string, Task<bool>> _confirm;

    public RulesListView(IRulesListModel model, Func<string, Task> editRule,
        Func<string, string, Task<bool>> confirm, bool preview = false)
    {
        Model = model;
        _preview = preview;
        _editRule = editRule;
        _confirm = confirm;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _list = List(model.Rows, item => RuleItem((RuleRow)item));
        _list.Name = "RulesList";
        Content = _list;
        Unloaded += (_, _) => CancelRuleDrag();
    }

    private readonly Dictionary<Grid, (string Id, Border Indicator, bool Movable)> _ruleDropTargets = [];
    private string? _draggedRuleId;
    private Grid? _ruleDragSource;
    private Point _rulePointerOrigin, _lastRulePointer;
    private bool _ruleDragging;
    private DispatcherQueueTimer? _ruleDragTimer;
    private void CancelRuleDrag()
    {
        if (_ruleDragSource != null) _ruleDragSource.Opacity = 1;
        _ruleDragTimer?.Stop();_ruleDragSource = null;_draggedRuleId = null;_ruleDragging = false;
        foreach (var entry in _ruleDropTargets.Values) entry.Indicator.Visibility = Visibility.Collapsed;
    }
    private (string Id, bool After)? RuleDropAt(Point point)
    {
        if (!Model.CanEditRules || _draggedRuleId == null) return null;
        var list = _list;
        var listPosition = list.TransformToVisual(this).TransformPoint(new Point());
        if (point.X < listPosition.X || point.X > listPosition.X + list.ActualWidth || point.Y < listPosition.Y || point.Y > listPosition.Y + list.ActualHeight) return null;
        foreach (var (surface, entry) in _ruleDropTargets)
        {
            if (!entry.Movable || entry.Id == _draggedRuleId || !surface.IsLoaded) continue;
            var position = surface.TransformToVisual(this).TransformPoint(new Point());
            if (point.X >= position.X - 12 && point.X <= position.X + surface.ActualWidth + 12 && point.Y >= position.Y - 8 && point.Y <= position.Y + surface.ActualHeight + 8)
                return (entry.Id, point.Y > position.Y + surface.ActualHeight / 2);
        }
        return null;
    }
    private void UpdateRuleDrag()
    {
        if (!_ruleDragging) return;
        var target = RuleDropAt(_lastRulePointer);
        foreach (var entry in _ruleDropTargets.Values)
        {
            var over = target?.Id == entry.Id;entry.Indicator.Visibility = over ? Visibility.Visible : Visibility.Collapsed;
            if (over) entry.Indicator.VerticalAlignment = target!.Value.After ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        }
        var list = _list;
        var origin = list.TransformToVisual(this).TransformPoint(new Point());var y = _lastRulePointer.Y - origin.Y;
        if (y < 0 || y > list.ActualHeight || _lastRulePointer.X < origin.X || _lastRulePointer.X > origin.X + list.ActualWidth) return;
        var scroll = FindVisual<ScrollViewer>(list, _ => true);if (scroll == null) return;
        if (y < 28) scroll.ChangeView(null, scroll.VerticalOffset - 16, null, true);
        else if (y > list.ActualHeight - 28) scroll.ChangeView(null, scroll.VerticalOffset + 16, null, true);
    }
    private UIElement RuleItem(RuleRow rule)
    {
        var badgeText = rule.Badge;
        var direction = rule.Direction;
        var badgeLabel = Text(badgeText);badgeLabel.FontSize = 11;badgeLabel.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var badge = new Border { Child = badgeLabel, Style = Style("RuleBadge"), VerticalAlignment = VerticalAlignment.Center };
        var title = Text(rule.Name);title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;title.TextWrapping = TextWrapping.NoWrap;title.TextTrimming = TextTrimming.CharacterEllipsis;
        var titleAndAction = Stack(title, Text(direction, "Caption"));titleAndAction.Spacing = 2;
        var label = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        label.ColumnDefinitions.Add(new() { Width = GridLength.Auto });label.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        label.Children.Add(badge);label.Children.Add(titleAndAction);Grid.SetColumn(titleAndAction, 1);ToolTipService.SetToolTip(label, rule.MatchSummary + "\n" + rule.Source);
        var enabled = new ToggleSwitch { IsOn = rule.Enabled, OnContent = "", OffContent = "", Width = 40, MinWidth = 40, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(enabled, "Применять правило " + rule.Name);
        var syncingEnabled = false;
        enabled.Toggled += (_, _) =>
        {
            if (syncingEnabled || enabled.IsOn == rule.Enabled) return;
            if (rule.Toggle.CanExecute(null) && !_preview) rule.Toggle.Execute(null);
            else { syncingEnabled = true;enabled.IsOn = rule.Enabled;syncingEnabled = false; }
        };
        var edit = Button("Изменить", () => _ = _editRule(rule.Id));
        var delete = new MenuFlyoutItem { Text = "Удалить" };
        delete.Click += async (_, _) => { if (await _confirm("Удалить правило?", rule.Name + ": правило больше не будет применяться.") && rule.Delete.CanExecute(null)) rule.Delete.Execute(null); };
        var menu = new MenuFlyout();menu.Items.Add(delete);var more = new Button { Content = new FontIcon { Glyph = "\uE712", FontSize = 16 }, Flyout = menu, MinWidth = 36, MinHeight = 36 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, "Действия с правилом " + rule.Name);
        ToolTipService.SetToolTip(more, "Действия с правилом");
        // Capture the pointer locally, without handing a rule to the Windows shell.
        var gripText = Text("⠿", "Caption");gripText.FontSize = 20;
        var grip = new ContentControl { Content = gripText, Width = 24, MinHeight = 36, IsTabStop = true, UseSystemFocusVisuals = true, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, "Переместить правило " + rule.Name);
        ToolTipService.SetToolTip(grip, rule.CanReorder ? "Перетащите выше или ниже. При фокусе можно использовать клавиши ↑ и ↓." : "Порядок правил подписки задаётся подпиской.");
        grip.KeyDown += (_, e) => { var command = e.Key == VirtualKey.Up ? rule.MoveUp : e.Key == VirtualKey.Down ? rule.MoveDown : null;if (command?.CanExecute(null) == true) { DispatcherQueue.TryEnqueue(() => command.Execute(null));e.Handled = true; } };
        var shell = new Grid { ColumnSpacing = 8 };
        shell.ColumnDefinitions.Add(new() { Width = GridLength.Auto });shell.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });shell.Children.Add(grip);
        var content = Row(label, Actions(enabled, edit, more));shell.Children.Add(content);Grid.SetColumn(content, 1);
        var indicator = new Border { Style = Style("DropIndicator"), Visibility = Visibility.Collapsed, IsHitTestVisible = false };shell.Children.Add(indicator);Grid.SetColumnSpan(indicator, 2);
        shell.Loaded += (_, _) => _ruleDropTargets[shell] = (rule.Id, indicator, rule.CanReorder);
        shell.Unloaded += (_, _) => { _ruleDropTargets.Remove(shell);if (_ruleDragSource == shell) CancelRuleDrag(); };
        grip.PointerPressed += (_, e) =>
        {
            if (!rule.CanReorder || !Model.CanEditRules || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            CancelRuleDrag();grip.Focus(FocusState.Pointer);_draggedRuleId = rule.Id;_ruleDragSource = shell;_rulePointerOrigin = _lastRulePointer = e.GetCurrentPoint(this).Position;
            if (!grip.CapturePointer(e.Pointer)) CancelRuleDrag();e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (_ruleDragSource != shell) return;
            _lastRulePointer = e.GetCurrentPoint(this).Position;
            if (!_ruleDragging && Math.Abs(_lastRulePointer.Y - _rulePointerOrigin.Y) + Math.Abs(_lastRulePointer.X - _rulePointerOrigin.X) > 5)
            {
                _ruleDragging = true;shell.Opacity = .6;
                if (_ruleDragTimer == null) { _ruleDragTimer = DispatcherQueue.CreateTimer();_ruleDragTimer.Interval = TimeSpan.FromMilliseconds(50);_ruleDragTimer.Tick += (_, _) => UpdateRuleDrag(); }
                _ruleDragTimer.Start();
            }
            UpdateRuleDrag();e.Handled = true;
        };
        grip.PointerReleased += (_, e) =>
        {
            if (_ruleDragSource != shell) return;
            var source = _draggedRuleId;var target = _ruleDragging ? RuleDropAt(e.GetCurrentPoint(this).Position) : null;
            CancelRuleDrag();grip.ReleasePointerCapture(e.Pointer);e.Handled = true;
            if (source != null && target is { } drop) DispatcherQueue.TryEnqueue(() => Model.MoveRuleRelative(source, drop.Id, drop.After));
        };
        grip.PointerCaptureLost += (_, _) => { if (_ruleDragSource == shell) CancelRuleDrag(); };
        Observe(shell, Model, () => { enabled.IsEnabled = Model.CanEditRules && !_preview;edit.IsEnabled = rule.CanEdit && Model.CanEditRules;delete.IsEnabled = rule.CanDelete && Model.CanEditRules && !_preview;grip.IsEnabled = rule.CanReorder && Model.CanEditRules; });
        Observe(shell, rule, () => { syncingEnabled = true;enabled.IsOn = rule.Enabled;syncingEnabled = false; });
        return shell;
    }
    private void Observe(FrameworkElement element, System.ComponentModel.INotifyPropertyChanged source, Action update)
    {
        var stop = WatchElement(element, source, update);
        element.Loaded += (_, _) => { if (!_disposed) _subscriptions.Add(stop); };
        element.Unloaded += (_, _) => _subscriptions.Remove(stop);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;CancelRuleDrag();
        foreach (var stop in _subscriptions) stop();
        _subscriptions.Clear();
    }
}
