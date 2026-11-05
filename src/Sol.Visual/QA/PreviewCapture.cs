using static Sol.Visual.Shared.UiElements;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
namespace Sol.Visual;
public sealed partial class MainWindow
{
    private Task CaptureCompactHeadersAsync(string directory) => CapturePreviewAsync(directory);
    private async Task CapturePreviewAsync(string directory)
    {
        Directory.CreateDirectory(directory);File.WriteAllText(Path.Combine(directory,"result.txt"),"RUNNING");
        try
        {
            Model.ConnectCommand.Execute(null);await Task.Delay(750);
            if(!Model.Connected)throw new InvalidOperationException("Demo connect state did not change.");
            Model.ApplyDisplayState("default");
            var rule=Model.Rules[0];var enabled=rule.Enabled;rule.Toggle.Execute(null);
            if(rule.Enabled==enabled)throw new InvalidOperationException("Demo rule toggle did not change.");rule.Toggle.Execute(null);
            var server=Model.Profiles[0];var favorite=Model.IsServerFavorite(server.Id);Model.FavoriteCommand.Execute(server);
            if(favorite==Model.IsServerFavorite(server.Id))throw new InvalidOperationException("Demo favorite did not change.");Model.FavoriteCommand.Execute(server);
            var yaml=Model.ExportRulesYaml();var disabled=Model.Rules.Count(row=>!row.Enabled);var count=Model.Rules.Count;
            Model.SaveRulesYaml(yaml,yaml);
            if(Model.Rules.Count!=count||Model.Rules.Count(row=>!row.Enabled)!=disabled)throw new InvalidOperationException("Demo YAML roundtrip changed rows or disabled state.");
            await VerifyRulesListAsync(directory);
            if (Environment.GetCommandLineArgs().Contains("--check-rules-only"))
            {
                await VerifyRuleAutoScrollAsync(directory);
                foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
                foreach (var width in new[] { 1160, 640, 480 })
                {
                    _root.RequestedTheme = theme;AppWindow.Resize(new SizeInt32(width, 900));await Task.Delay(100);
                    var target = Path.Combine(directory, $"{theme}-{width}");Directory.CreateDirectory(target);await VerifyRulesListAsync(target);
                }
                File.WriteAllText(Path.Combine(directory, "result.txt"), "PASS: floating row with stable insertion geometry, stationary-pointer stability, bounded time-based autoscroll under high-frequency input, rule toggle, release commit, cancel/outside rollback, filter/transition cancellation, model refresh and unload in Light/Dark at 1160/640/480. Demo data only.");return;
            }
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (!PostCloseMessage(handle, 0x0010, 0, 0)) throw new InvalidOperationException("Could not request window close.");
            await Task.Delay(150);
            if (AppWindow.IsVisible) throw new InvalidOperationException("Window close did not hide SOL to tray.");
            ShowWindow();
            foreach(var theme in new[]{ElementTheme.Light,ElementTheme.Dark})
            foreach(var width in new[]{1160,640,480})
            {
                _root.RequestedTheme=theme;AppWindow.Resize(new SizeInt32(width,900));await Task.Delay(200);
                foreach(var page in new[]{"home","servers","rules","zapret","telegram","domains","diagnostics","settings"})
                {
                    Model.Page=page;RefreshPage();await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-{page}.png"),_root);
                    if(page=="settings")
                    {
                        var scroll=(ScrollViewer)_pageHost.Content;scroll.ChangeView(null,scroll.ScrollableHeight,null,true);
                        await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-settings-bottom.png"),_root);
                    }
                }
                async Task DialogCapture(string name,Func<Task> show)
                {
                    var pending=show();await Task.Delay(280);
                    if(_activeDialog is not { IsLoaded:true, ActualWidth:>0, ActualHeight:>0 })throw new InvalidOperationException($"Dialog {name} was not visible.");
                    // ContentDialog is hosted in a popup, outside _root's render subtree.
                    await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-{name}.png"),_activeDialog);
                    _activeDialog?.Hide();await pending;
                }
                Model.Page="rules";RefreshPage();await Task.Delay(150);
                var ruleSearch=FindVisual<TextBox>(_pageHost, box=>box.PlaceholderText=="Поиск правил") ?? throw new InvalidOperationException("Rule search field missing.");ruleSearch.Text="no-match-ui-audit";await Task.Delay(100);
                if(Model.RulesView.Cast<object>().Any() || FindVisual<TextBlock>(_pageHost, text=>text.Text.StartsWith("Правила не найдены"))==null)
                    throw new InvalidOperationException("Rule search empty feedback did not update after collection refresh.");
                await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-rules-empty.png"),_root);ruleSearch.Text="";await Task.Delay(100);
                Model.Page="zapret";RefreshPage();await Task.Delay(150);
                var strategySearch=FindVisual<TextBox>(_pageHost, box=>box.PlaceholderText=="Поиск стратегий") ?? throw new InvalidOperationException("Strategy search field missing.");strategySearch.Text="no-match-ui-audit";await Task.Delay(100);
                if(Model.ZapretPresetsView.Cast<object>().Any() || FindVisual<TextBlock>(_pageHost, text=>text.Text.StartsWith("Стратегии не найдены"))==null)
                    throw new InvalidOperationException("Strategy search empty feedback did not update after collection refresh.");
                await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-strategies-empty.png"),_root);strategySearch.Text="";await Task.Delay(100);
                await DialogCapture("subscription",()=>SubscriptionDialogAsync());
                await DialogCapture("rule",()=>RuleDialogAsync());
                await DialogCapture("domain",()=>DomainDialogAsync());
                await DialogCapture("ping",()=>PingSettingsDialogAsync());
                await DialogCapture("strategy",()=>StrategyDialogAsync());
                await DialogCapture("proxy",async()=>{await ProxyConflictDialogAsync();});
                ShowRulesYamlEditor();await Task.Delay(200);await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-yaml.png"),_rulesYamlWindow!.Surface);
                _rulesYamlWindow.Editor.Text="rules:\n  - BAD,example.org,AUTO";await Task.Delay(100);_rulesYamlWindow.SaveEditor();await Task.Delay(100);
                if(FindVisual<InfoBar>(_rulesYamlWindow.Surface, bar=>bar.IsOpen && bar.Severity==InfoBarSeverity.Error)==null)
                    throw new InvalidOperationException("YAML validation error was not visible.");
                await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-yaml-error.png"),_rulesYamlWindow.Surface);_rulesYamlWindow.ForceClose();
                Model.Page="servers";_serversTab="Подписки";RefreshPage();await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-subscriptions.png"),_root);_serversTab="Серверы";
                Model.Page="zapret";
                foreach(var tab in new[]{"Подбор","Источники и настройки"}){_dpiTab=tab;RefreshPage();await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-{(tab=="Подбор"?"auto":"sources")}.png"),_root);}_dpiTab="Стратегии";
                Model.Page="domains";_domainsTab="GEOSITE / GEOIP";RefreshPage();await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-geo.png"),_root);_domainsTab="Свои наборы";
                foreach(var state in new[]{"connected","loading","error"}){Model.ApplyDisplayState(state);Model.Page="home";RefreshPage();await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-state-{state}.png"),_root);}
                var profiles=Model.Profiles.ToArray();var subscriptions=Model.Subscriptions.ToArray();var selected=Model.Selected;
                Model.ApplyDisplayState("empty");RefreshPage();await CaptureAsync(Path.Combine(directory,$"{theme}-{width}-state-empty.png"),_root);
                foreach(var item in profiles)Model.Profiles.Add(item);foreach(var item in subscriptions)Model.Subscriptions.Add(item);Model.Selected=selected;Model.ApplyDisplayState("default");
            }
            File.WriteAllText(Path.Combine(directory,"result.txt"),"PASS: 8 pages, settings scroll, all tabs, 6 visible dialogs, YAML window and connected/loading/error/empty states in Light/Dark at 1160/640/480. Connect, favorites, rule toggle, YAML roundtrip and live empty feedback for rules/strategies verified. Rules list UI toggle, busy state, order refresh, model synchronization and unload subscriptions verified. Demo network state only; real API diagnostics are not invoked by capture.");
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"result.txt"),error.ToString());}
        finally{_exiting=true;Close();Application.Current.Exit();}
    }
    private static IEnumerable<T> VisualElements<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T element) yield return element;
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in VisualElements<T>(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i))) yield return child;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool PostCloseMessage(nint window, uint message, nuint wParam, nint lParam);
    private async Task CaptureAsync(string path, UIElement? surface = null)
    {
        await Task.Delay(350);_root.UpdateLayout();
        var bitmap = new RenderTargetBitmap();await bitmap.RenderAsync(surface ?? _pageHost);
        var pixels = await bitmap.GetPixelsAsync();
        var data = pixels.ToArray();
        // RenderTargetBitmap omits composition backdrops. Composite its premultiplied
        // pixels on the theme's base surface so exported PNGs remain readable.
        var background = _root.ActualTheme == ElementTheme.Light ? 249 : 32;
        for (var i = 0; i < data.Length; i += 4)
        {
            var remaining = 255 - data[i + 3];
            for (var channel = 0; channel < 3; channel++) data[i + channel] = (byte)Math.Min(255, data[i + channel] + background * remaining / 255);
            data[i + 3] = 255;
        }
        await using var file = File.Create(path);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, file.AsRandomAccessStream());
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, data);
        await encoder.FlushAsync();
    }
}
