using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sol.Presentation;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual.Features.Rules;

public sealed record RuleTargetVisual(string Label, string Glyph)
{
    public Visibility IconVisibility => Glyph.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public override string ToString() => Label;
}

// The dialog and in-place editor share the same draft, validation and save path.
public sealed class RuleEditorView : StackPanel
{
    private static readonly DataTemplate TargetTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <StackPanel Orientation="Horizontal" Spacing="8">
                <FontIcon Glyph="{Binding Glyph}" Visibility="{Binding IconVisibility}" FontSize="15"
                    Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}" VerticalAlignment="Center" />
                <TextBlock Text="{Binding Label}" FontWeight="Normal" VerticalAlignment="Center" />
            </StackPanel>
        </DataTemplate>
        """);
    private readonly ComboBox _kind;
    private readonly ComboBox _action;
    private readonly AutoSuggestBox _value;
    private readonly CheckBox _combined;
    private readonly TextBlock _error;
    private readonly Action<RuleValueKind, string, string, bool> _save;

    public RuleEditorView(SiteRule? existing, RuleActionChoice[] targets, string[] domainSets,
        Action<RuleValueKind, string, string, bool> save, bool compact = false)
    {
        _save = save;Spacing = compact ? 8 : 12;
        var draft = new RuleEditorModel(existing);var condition = draft.Conditions[0];condition.CustomSuggestions = domainSets;
        _kind = new ComboBox { Header = compact ? null : "Тип условия", HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0, MinHeight = 36 };
        foreach (var choice in RuleConditionDraft.Choices)
        {
            var item = new ComboBoxItem { Content = choice.Label, Tag = choice };_kind.Items.Add(item);
            if (choice.Kind == condition.SelectedKind.Kind) _kind.SelectedItem = item;
        }
        _value = new AutoSuggestBox { Header = compact ? null : "Значение", Text = condition.Value, PlaceholderText = condition.Example, MinWidth = 0, MinHeight = 36 };
        var targetItems = targets.Select(target =>
        {
            var glyph = !target.Emphasized ? "" : target.Value switch
            {
                "direct" => "\uE774", "zapret" => "\uE945", "block" => "\uE733",
                _ => target.Label.Equals("PROXY", StringComparison.OrdinalIgnoreCase) || target.Label.StartsWith("PROXY ·", StringComparison.OrdinalIgnoreCase) ? "\uE8AB" : "\uE8F1"
            };
            var item = new ComboBoxItem { Tag = target, Content = new RuleTargetVisual(target.Label, glyph), ContentTemplate = TargetTemplate, FontWeight = Microsoft.UI.Text.FontWeights.Normal };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, target.Label);return item;
        }).ToArray();
        _action = new ComboBox { Header = compact ? null : "Действие", ItemsSource = targetItems, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0, MinHeight = 36,
            SelectedItem = targetItems.FirstOrDefault(item => ((RuleActionChoice)item.Tag).Value == existing?.Direction) ?? targetItems.First() };
        _combined = new CheckBox { Content = "Использовать также zapret", IsChecked = existing?.UseZapret == true || existing?.Direction == "vpn-zapret" };
        _error = Text("", "InlineError");_error.Visibility = Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_kind, "Тип условия");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_value, "Значение правила");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_action, "Назначение правила");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(_error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        ToolTipService.SetToolTip(_combined, "Используется выбранное назначение или zapret — по приоритету из настроек и включённым компонентам. IP, процессы и сложные условия остаются в VPN.");
        var hint = Text(condition.Hint, "Caption");
        var fields = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        fields.ColumnDefinitions.Add(new() { Width = new(170) });fields.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        fields.RowDefinitions.Add(new() { Height = GridLength.Auto });fields.RowDefinitions.Add(new() { Height = GridLength.Auto });
        if (compact) { fields.Children.Add(_kind);fields.Children.Add(_value);Grid.SetColumn(_value, 1); }
        fields.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 430;
            fields.ColumnDefinitions[0].Width = narrow ? new(1, GridUnitType.Star) : new(170);
            fields.ColumnDefinitions[1].Width = narrow ? new(0) : new(1, GridUnitType.Star);
            Grid.SetColumn(_value, narrow ? 0 : 1);Grid.SetRow(_value, narrow ? 1 : 0);
        };
        if (compact) { Children.Add(fields);Children.Add(_action);Children.Add(_combined); }
        else { Children.Add(_action);Children.Add(_combined);Children.Add(_kind);Children.Add(_value);Children.Add(hint); }
        Children.Add(_error);
        _kind.SelectionChanged += (_, _) =>
        {
            _error.Visibility = Visibility.Collapsed;
            if (_kind.SelectedItem is ComboBoxItem { Tag: RuleKindChoice choice })
            {
                condition.SelectedKind = choice;_value.PlaceholderText = choice.Example;hint.Text = condition.Hint;
                _value.ItemsSource = condition.Suggestions.Take(100).ToArray();
            }
        };
        _value.TextChanged += (_, args) =>
        {
            _error.Visibility = Visibility.Collapsed;
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                _value.ItemsSource = condition.Suggestions.Where(s => s.Contains(_value.Text, StringComparison.OrdinalIgnoreCase)).Take(100).ToArray();
        };
        _value.SuggestionChosen += (_, args) => _value.Text = args.SelectedItem.ToString() ?? "";
        void UpdateAction()
        {
            _error.Visibility = Visibility.Collapsed;
            var target = ((_action.SelectedItem as ComboBoxItem)?.Tag as RuleActionChoice)?.Value ?? "";
            _action.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
            _combined.Visibility = target == "vpn" || target.StartsWith("group:", StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
            foreach (ComboBoxItem item in _kind.Items)
            {
                var choice = (RuleKindChoice)item.Tag;
                item.IsEnabled = target != "zapret" || choice.Kind is RuleValueKind.Domain or RuleValueKind.FullDomain or RuleValueKind.Geosite or RuleValueKind.CustomGeosite;
            }
        }
        _action.SelectionChanged += (_, _) => UpdateAction();UpdateAction();
    }

    public bool TrySave()
    {
        try
        {
            var kind = ((RuleKindChoice)((ComboBoxItem)_kind.SelectedItem).Tag).Kind;
            var target = ((RuleActionChoice)((ComboBoxItem)_action.SelectedItem).Tag).Value;
            _save(kind, _value.Text, target, _combined.Visibility == Visibility.Visible && _combined.IsChecked == true);
            _error.Visibility = Visibility.Collapsed;return true;
        }
        catch (Exception failure) when (failure is InvalidOperationException or IOException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            _error.Text = failure is InvalidOperationException or InvalidDataException or ArgumentException ? failure.Message : "Не удалось сохранить правило. Попробуйте ещё раз.";
            _error.Visibility = Visibility.Visible;return false;
        }
    }

    public void AddInlineActions(Action close)
    {
        var save = Button("Сохранить", () => { if (TrySave()) close(); }, true);
        var cancel = Button("Отмена", close);
        Children.Remove(_action);
        var buttons = Actions(cancel, save);buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var row = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.Children.Add(_action);row.Children.Add(buttons);Grid.SetColumn(buttons, 1);
        row.SizeChanged += (_, args) =>
        {
            var narrow = args.NewSize.Width < 520;
            Grid.SetColumnSpan(_action, narrow ? 2 : 1);Grid.SetRow(buttons, narrow ? 1 : 0);
        };
        Children.Insert(1, row);
        KeyDown += (_, args) => { if (args.Key == Windows.System.VirtualKey.Escape) { close();args.Handled = true; } };
    }
}
