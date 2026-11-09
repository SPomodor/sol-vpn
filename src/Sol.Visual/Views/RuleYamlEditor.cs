using static Sol.Visual.Shared.UiElements;
using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Sol.Presentation;
using Windows.Graphics;



namespace Sol.Visual;

public sealed partial class MainWindow
{
    private RuleYamlEditorWindow? _rulesYamlWindow;
    private static string NormalizeYamlText(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
    private void ShowRulesYamlEditor()
    {
        if (_rulesYamlWindow == null)
        {
            var window = new RuleYamlEditorWindow(this);_rulesYamlWindow = window;
            window.Closed += (_, _) => { if (ReferenceEquals(_rulesYamlWindow, window)) _rulesYamlWindow = null; };
        }
        _rulesYamlWindow.RefreshIfClean();_rulesYamlWindow.Activate();_rulesYamlWindow.AppWindow.Show();
    }
    private sealed class RuleYamlEditorWindow : Window
    {
        private readonly MainWindow _owner;
        private ShellViewModel Model => _owner.Model;
        public Grid Root { get; } = new() { Padding = new(24), RowSpacing = 12 };
        public TextBox Editor { get; }
        private readonly InfoBar _status = new() { Name = "RulesYamlStatus", IsOpen = false, IsClosable = false };
        private readonly TextBlock _dirty = Text("", "Caption");
        private readonly Button _save;
        private readonly Border _surface;
        public Border Surface => _surface;
        private string _baseline;
        private Guid _baselineRevision;
        private string? _baselineSource;
        private bool _closed, _syncQueued, _allowClose, _closingPrompt;
        public RuleYamlEditorWindow(MainWindow owner)
        {
            _owner = owner;Title = "SOL · YAML-редактор правил";AppBrand.Apply(this);AppWindow.Resize(new SizeInt32(960, 800));
            _baseline = Model.ExportRulesYaml();
            _baselineRevision = Model.RulesRevision;_baselineSource = Model.SelectedSubscriptionId;
            Editor = new TextBox
            {
                Name = "RulesYamlEditor", AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13, MinHeight = 180,
                MaxLength = RuleYaml.MaxLength, Header = "TYPE,значение,действие", Text = _baseline
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(Editor, ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(Editor, ScrollBarVisibility.Auto);
            Editor.PreviewKeyDown += (_, args) =>
            {
                if (args.Key != Windows.System.VirtualKey.Tab) return;
                bool Down(Windows.System.VirtualKey key) => (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
                if (Down(Windows.System.VirtualKey.Control) || Down(Windows.System.VirtualKey.Menu)) return;
                args.Handled = true;IndentEditor(Down(Windows.System.VirtualKey.Shift));
            };
            Editor.TextChanged += (_, _) => { _status.IsOpen = false;UpdateState(); };
            var validate = Button("Проверить", () =>
            {
                try { Validated(Model.ValidateRulesYaml(Editor.Text), false); }
                catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException) { ShowError(error); }
            });
            _save = Button("Сохранить правила", SaveEditor, true);
            var reload = Button("Перечитать список", async () =>
            {
                if (IsDirty && !await ConfirmEditorAsync("Перечитать правила?", "Несохранённый YAML будет заменён текущим списком правил.")) return;
                LoadCurrent();
            });
            var open = Button("Открыть .yaml", OpenFileAsync);
            var export = Button("Сохранить .yaml", ExportFileAsync);
            open.IsEnabled = export.IsEnabled = !owner._preview;
            Root.RowDefinitions.Add(new() { Height = GridLength.Auto });Root.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });Root.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var heading = Label("YAML-редактор правил", "Правила выбранной подписки. Изменения применяются после проверки и сохранения.");
            var files = Actions(open, export, Button("Копировать", () => Sol.Visual.Infrastructure.Clipboard.SetText(Editor.Text)));
            var footer = Stack(_dirty, Actions(_save, validate, reload), _status,
                Text("Порядок строк задаёт приоритет. Сохранение заменяет правила только выбранной подписки.", "Caption"),
                new Expander { Header = "Формат YAML", HorizontalAlignment = HorizontalAlignment.Stretch,
                    Content = Text("Типы: GEOSITE, DOMAIN-SUFFIX, DOMAIN, DOMAIN-KEYWORD, GEOIP, IP-CIDR, IP-CIDR6, PROCESS-NAME, PROCESS-PATH, CUSTOM-GEOSITE. Назначение: название группы или сервера, DIRECT, REJECT, ZAPRET. Совместная работа: имя+ZAPRET, например SUB+ZAPRET. Старые строки AUTO и GROUP:id поддерживаются. Отключённая строка: # - TYPE,значение,действие.", "Caption") });
            Root.Children.Add(heading);Root.Children.Add(files);Root.Children.Add(Editor);Root.Children.Add(footer);
            Grid.SetRow(files, 1);Grid.SetRow(Editor, 2);Grid.SetRow(footer, 3);
            _surface = new Border { Child = Root, Style = Style("EditorWindowSurface") };
            Content = _surface;SyncTheme();UpdateState();
            Model.Rules.CollectionChanged += RulesChanged;Model.PropertyChanged += ModelChanged;
            owner._root.ActualThemeChanged += ThemeChanged;
            AppWindow.Closing += async (_, args) =>
            {
                if (_allowClose || !IsDirty) return;
                args.Cancel = true;if (_closingPrompt) return;_closingPrompt = true;
                try { if (await ConfirmEditorAsync("Закрыть YAML-редактор?", "Несохранённые изменения будут потеряны.")) ForceClose(); }
                finally { _closingPrompt = false; }
            };
            Closed += (_, _) =>
            {
                _closed = true;Model.Rules.CollectionChanged -= RulesChanged;Model.PropertyChanged -= ModelChanged;owner._root.ActualThemeChanged -= ThemeChanged;
            };
        }
        private async void OpenFileAsync()
        {
            try
            {
                if (IsDirty && !await ConfirmEditorAsync("Открыть файл?", "Несохранённый текст редактора будет заменён содержимым выбранного файла.")) return;
                var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
                picker.FileTypeFilter.Add(".yaml");picker.FileTypeFilter.Add(".yml");
                var file = await picker.PickSingleFileAsync();
                if (file is null || _closed) return;
                var text = await Infrastructure.SelectedTextFiles.ReadAsync(file.Path, RuleYaml.MaxLength * 4, RuleYaml.MaxLength);
                if (_closed) return;
                if (text.Length > RuleYaml.MaxLength) throw new InvalidOperationException("Файл YAML превышает допустимый размер.");
                Editor.Text = NormalizeYamlText(text);
                ShowStatus(InfoBarSeverity.Informational, "Файл открыт. Проверьте текст и сохраните правила, чтобы применить изменения.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException) { if (!_closed) ShowError(error); }
        }
        private async void ExportFileAsync()
        {
            try
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id) { SuggestedFileName = "SOL-rules", DefaultFileExtension = ".yaml" };
                picker.FileTypeChoices.Add("YAML", new List<string> { ".yaml" });
                var file = await picker.PickSaveFileAsync();
                if (file is null || _closed) return;
                await File.WriteAllTextAsync(file.Path, Editor.Text, new System.Text.UTF8Encoding(false));
                if (!_closed) ShowStatus(InfoBarSeverity.Success, "YAML записан в выбранный файл.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException) { if (!_closed) ShowError(error); }
        }
        private bool IsDirty => NormalizeYamlText(Editor.Text) != NormalizeYamlText(_baseline);
        public void IndentEditor(bool unindent)
        {
            var edit = YamlIndentation.Create(Editor.Text, Editor.SelectionStart, Editor.SelectionLength, unindent);
            if (Editor.Text.Length - edit.Length + edit.Text.Length > RuleYaml.MaxLength) return;
            Editor.Select(edit.Start, edit.Length);Editor.SelectedText = edit.Text;
            Editor.Select(edit.SelectionStart, edit.SelectionLength);
        }
        private void UpdateState()
        {
            _dirty.Text = IsDirty ? "Есть несохранённые изменения" : "Совпадает с сохранёнными правилами";
            _save.IsEnabled = !_owner._preview && Model.CanEditRules;
        }
        private void SyncTheme()
        {
            Root.RequestedTheme = _surface.RequestedTheme = _owner._root.ActualTheme;
            ApplyTitleBarTheme(this, Root.RequestedTheme);
        }
        private void ThemeChanged(FrameworkElement sender, object args) => SyncTheme();
        private void ModelChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(ShellViewModel.CanEditRules)) UpdateState();
            if (args.PropertyName is nameof(ShellViewModel.Rules) or nameof(ShellViewModel.SelectedSubscriptionId)) QueueRulesSync();
        }
        private void RulesChanged(object? sender, NotifyCollectionChangedEventArgs args)
            => QueueRulesSync();
        private void QueueRulesSync()
        {
            if (_syncQueued || _closed) return;_syncQueued = true;
            DispatcherQueue.TryEnqueue(() => { _syncQueued = false;if (!_closed) RefreshIfClean(); });
        }
        public void RefreshIfClean()
        {
            if (_baselineSource == Model.SelectedSubscriptionId && _baseline == Model.ExportRulesYaml()) return;
            if (!IsDirty) LoadCurrent();
            else ShowStatus(InfoBarSeverity.Warning, "Список правил изменился. Ваш текст сохранён в редакторе. Перед применением перечитайте список.");
        }
        private void LoadCurrent()
        {
            _baseline = Model.ExportRulesYaml();_baselineRevision = Model.RulesRevision;_baselineSource = Model.SelectedSubscriptionId;Editor.Text = _baseline;_status.IsOpen = false;UpdateState();
        }
        public void SaveEditor()
        {
            try { var count = Model.SaveRulesYaml(Editor.Text, _baseline, _baselineRevision, _baselineSource);LoadCurrent();Validated(count, true); }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException) { ShowError(error); }
        }
        private void Validated(int count, bool saved) => ShowStatus(InfoBarSeverity.Success,
            saved ? $"Сохранено правил: {count}. Список обновлён." : $"Ошибок нет. Правил: {count}. Можно сохранить.");
        private void ShowStatus(InfoBarSeverity severity, string message) { _status.Severity = severity;_status.Message = message;_status.IsOpen = true; }
        private void ShowError(Exception error)
        {
            ShowStatus(InfoBarSeverity.Error, error.Message);
            if (error is not RuleYamlException yaml) return;
            var offset = 0;var line = 1;
            while (offset < Editor.Text.Length && line < yaml.Line)
            {
                if (Editor.Text[offset] == '\n' || Editor.Text[offset] == '\r' && (offset + 1 >= Editor.Text.Length || Editor.Text[offset + 1] != '\n')) line++;
                offset++;
            }
            var end = offset;while (end < Editor.Text.Length && Editor.Text[end] is not ('\r' or '\n')) end++;
            Editor.Focus(FocusState.Programmatic);Editor.Select(offset, end - offset);
        }
        private async Task<bool> ConfirmEditorAsync(string title, string message)
        {
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = title, Content = Text(message), PrimaryButtonText = "Продолжить", CloseButtonText = "Отмена", DefaultButton = ContentDialogButton.Close };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        public void ForceClose() { _allowClose = true;Close(); }
    }
}
