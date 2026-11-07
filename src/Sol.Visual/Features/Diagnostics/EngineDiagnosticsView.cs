using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual.Features.Diagnostics;

public sealed class EngineDiagnosticsView : ContentControl
{
    public EngineDiagnosticsView(FoundationViewModel model)
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var state = Text(model.EngineStatus);
        var storage = Text(model.StorageStatus, "Caption");
        var check = Button("Проверить API mihomo", async () => await model.CheckAsync());
        check.Name = "CheckMihomoApi";
        var settings = Button("Настроить API", async () =>
        {
            var port = new NumberBox { Header = "Локальный порт контроллера", Value = model.Preferences.ControllerPort,
                Minimum = 1, Maximum = 65535, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var secret = new PasswordBox { Header = "Ключ API (secret)", Password = model.Preferences.ControllerSecret, MaxLength = 4096 };
            var error = Text("", "InlineError");
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "Локальный API mihomo",
                Content = Stack(Text("Адрес: 127.0.0.1. Настройте такой же порт и secret в mihomo.", "Caption"), port, secret, error),
                PrimaryButtonText = "Сохранить", CloseButtonText = "Отмена", DefaultButton = ContentDialogButton.Close,
                IsPrimaryButtonEnabled = model.CanSave && !model.HasManagedController
            };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                try
                {
                    if (!double.IsFinite(port.Value) || port.Value != Math.Truncate(port.Value))
                        throw new ArgumentException("Введите целый номер порта.");
                    model.SavePreferences(model.Preferences with { ControllerPort = (int)port.Value, ControllerSecret = secret.Password });
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
                { args.Cancel = true; error.Text = exception.Message; }
            };
            try { await dialog.ShowAsync(); }
            finally { secret.Password = ""; }
        });
        Content = new Border { Style = Style("Panel"), Child = Stack(Text("Ядро mihomo", "SectionTitle"), state,
            Actions(check, settings), storage, Text("Проверка API не подтверждает VPN-подключение и не меняет настройки сети.", "Caption")) };
        settings.Visibility = model.IsServiceManaged ? Visibility.Collapsed : Visibility.Visible;
        WatchElement(this, model, () =>
        {
            state.Text = model.EngineStatus;
            storage.Text = model.StorageStatus;
            check.IsEnabled = !model.IsChecking;
        });
        Unloaded += (_, _) => model.CancelCheck();
    }
}
