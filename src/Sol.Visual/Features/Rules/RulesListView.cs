using Sol.Presentation.Rules;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Sol.Visual.Shared.UiElements;
using VirtualKey = Windows.System.VirtualKey;

namespace Sol.Visual.Features.Rules;

public sealed partial class RulesListView : ContentControl, IDisposable
{
    private readonly HashSet<Action> _subscriptions = [];
    private bool _disposed;
    private readonly IRulesListModel Model;
    private readonly ListView _list;
    private readonly bool _preview;
    private readonly Func<string, Task> _editRule;
    private readonly Func<string, string, Task<bool>> _confirm;
    private readonly Func<string, Action, FrameworkElement?>? _inlineEditor;
    private Action? _closeEditor;

    public RulesListView(IRulesListModel model, Func<string, Task> editRule,
        Func<string, string, Task<bool>> confirm, bool preview = false, Func<string, Action, FrameworkElement?>? inlineEditor = null)
    {
        Model = model;
        _preview = preview;
        _editRule = editRule;
        _confirm = confirm;
        _inlineEditor = inlineEditor;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _list = List(_displayRows, item => RuleItem((RuleRow)item));
        _list.Name = "RulesList";
        _list.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        var host = new Grid();host.Children.Add(_list);host.Children.Add(_dragLayer);Content = host;
        InitializeReordering();
        Unloaded += (_, _) => CancelRuleDrag();
    }
    private UIElement RuleItem(RuleRow rule)
    {
        var badgeText = rule.Badge;
        var direction = rule.Direction + (rule.TemporarilyDisabled ? " · приостановлено Telegram" : "");
        var badgeLabel = Text(badgeText);badgeLabel.FontSize = 11;badgeLabel.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var badge = new Border { Child = badgeLabel, Style = Style("RuleBadge"), VerticalAlignment = VerticalAlignment.Center };
        var title = Text(rule.Name);title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;title.TextWrapping = TextWrapping.NoWrap;title.TextTrimming = TextTrimming.CharacterEllipsis;
        var actionLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        if (rule.UseZapret)
        {
            var zapret = new FontIcon { Glyph = "\uE945", FontSize = 12, Style = Style("PingSelectionIcon"), VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(zapret, "Использовать также zapret");actionLabel.Children.Add(zapret);
        }
        actionLabel.Children.Add(Text(direction, "Caption"));
        var titleAndAction = Stack(title, actionLabel);titleAndAction.Spacing = 2;
        var label = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        label.ColumnDefinitions.Add(new() { Width = GridLength.Auto });label.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        label.Children.Add(badge);label.Children.Add(titleAndAction);Grid.SetColumn(titleAndAction, 1);ToolTipService.SetToolTip(label, rule.MatchSummary + "\n" + rule.Source);
        var enabled = new ToggleSwitch { IsOn = rule.EffectiveEnabled, OnContent = "", OffContent = "", Width = 40, MinWidth = 40, VerticalAlignment = VerticalAlignment.Center };
        if (rule.TemporarilyDisabled) ToolTipService.SetToolTip(enabled, "Временно отключено, пока работает Telegram-прокси.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(enabled, "Применять правило " + rule.Name);
        var syncingEnabled = false;
        enabled.Toggled += (_, _) =>
        {
            if (syncingEnabled || rule.TemporarilyDisabled || enabled.IsOn == rule.EffectiveEnabled) return;
            if (rule.Toggle.CanExecute(null) && !_preview) rule.Toggle.Execute(null);
            else { syncingEnabled = true;enabled.IsOn = rule.Enabled;syncingEnabled = false; }
        };
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, IsTabStop = false };
        Grid? summary = null;
        void Edit()
        {
            if (_preview || !rule.CanEdit || !Model.CanEditRules) return;
            CancelRuleDrag();_closeEditor?.Invoke();
            void Close() { host.Content = summary;_closeEditor = null; }
            var editor = _inlineEditor?.Invoke(rule.Id, Close);
            if (editor is null) { _ = _editRule(rule.Id);return; }
            _closeEditor = Close;host.Content = editor;
        }
        var edit = Button("Изменить", Edit);
        label.Tapped += (_, args) => { Edit();args.Handled = true; };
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
        grip.KeyDown += (_, e) => { if (_draggedRuleId is not null) return;var command = e.Key == VirtualKey.Up ? rule.MoveUp : e.Key == VirtualKey.Down ? rule.MoveDown : null;if (command?.CanExecute(null) == true) { DispatcherQueue.TryEnqueue(() => command.Execute(null));e.Handled = true; } };
        var shell = new Grid { ColumnSpacing = 8 };
        summary = shell;host.Content = shell;
        shell.ColumnDefinitions.Add(new() { Width = GridLength.Auto });shell.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });shell.Children.Add(grip);
        var content = Row(label, Actions(enabled, edit, more));shell.Children.Add(content);Grid.SetColumn(content, 1);
        shell.Loaded += (_, _) => _ruleDropTargets[shell] = (rule.Id, rule.CanReorder);
        shell.Unloaded += (_, _) => ForgetDragSurface(shell);
        grip.PointerPressed += (_, e) =>
        {
            if (_preview || !rule.CanReorder || !Model.CanEditRules || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            grip.Focus(FocusState.Pointer);BeginRuleDrag(rule.Id, e.GetCurrentPoint(this).Position);
            // The list survives container moves/recycling, so it owns capture for the entire gesture.
            if (!_list.CapturePointer(e.Pointer)) CancelRuleDrag();e.Handled = true;
        };
        Observe(shell, Model, () => { enabled.IsEnabled = Model.CanEditRules && !_preview && !rule.TemporarilyDisabled;edit.IsEnabled = rule.CanEdit && Model.CanEditRules;delete.IsEnabled = rule.CanDelete && Model.CanEditRules && !_preview;grip.IsEnabled = rule.CanReorder && Model.CanEditRules; });
        Observe(shell, rule, () => { syncingEnabled = true;enabled.IsOn = rule.EffectiveEnabled;syncingEnabled = false; });
        return host;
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
        _disposed = true;CancelRuleDrag();_closeEditor = null;
        if (Model.Rows is System.Collections.Specialized.INotifyCollectionChanged changes) changes.CollectionChanged -= ModelRowsChanged;
        foreach (var stop in _subscriptions) stop();
        _subscriptions.Clear();
    }
}
