using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private async Task VerifyQuietPagesAsync(string directory)
    {
        const string notice = "QA: subscription notice belongs in diagnostics";
        Model.Notice(notice);
        if (!Model.Events.Any(line => line.Contains(notice))) throw new InvalidOperationException("Notice was not retained in diagnostics.");
        var domainsTab = _domainsTab;var previousError = Model.VpnHasError;
        foreach (var page in new[] { "home", "servers", "rules", "domains", "settings", "telegram", "zapret" })
        {
            Model.Page = page;if (page == "zapret") _dpiTab = "Каталоги и настройки";if (page == "domains") _domainsTab = "GEOSITE / GEOIP";
            if (page == "home") Model.VpnHasError = true;RefreshPage();await Task.Delay(50);
            if (VisualElements<InfoBar>(_pageHost).Any(bar => bar.IsOpen && bar.Message == notice)) throw new InvalidOperationException("Notice banner remains on " + page);
            if (VisualElements<TextBlock>(_pageHost).Any(text => text.Text.StartsWith("VPN, обход DPI и Telegram включаются независимо") ||
                text.Text.StartsWith("Для правил с zapret:") || text.Text == "Встроенные и сохранённые стратегии доступны офлайн" ||
                text.Text.StartsWith("Проверки переписки и медиа выполняются отдельно") || text.Text.StartsWith("Для zapret2 извлекаются обычные домены")))
                throw new InvalidOperationException("An unwanted explanatory footer remains on " + page);
            if (FindVisual<Expander>(_pageHost, control => control.Name == "CatalogLoadReport") is not null) throw new InvalidOperationException("Catalog report expander remains visible.");
            Model.VpnHasError = previousError;
        }
        Model.Page = "rules";RefreshPage();await Task.Delay(100);
        var count = FindVisual<TextBlock>(_pageHost, text => text.Name == "RulesCount")!;
        var list = FindVisual<ListView>(_pageHost, control => control.Name == "RulesList")!;
        var originalCount = Model.RulesView.Cast<object>().Count();
        if (count.Text != "Правил: " + originalCount || count.TransformToVisual(_pageHost).TransformPoint(new(0, count.ActualHeight)).Y > list.TransformToVisual(_pageHost).TransformPoint(new(0, 0)).Y + 1)
            throw new InvalidOperationException("Rules count is not above the list.");
        Model.RuleSearch = "__qa_no_matching_rules__";await Task.Delay(100);
        if (count.Text != "Правил: 0") throw new InvalidOperationException("Rules count did not update with the filter.");
        Model.RuleSearch = "";await Task.Delay(50);
        await CaptureAsync(Path.Combine(directory, "rules-count-above-list.png"), _root);
        Model.Page = "diagnostics";RefreshPage();await Task.Delay(100);
        var logs = FindVisual<ListView>(_pageHost, view => view.Name == "DiagnosticLogList")!;
        if (!logs.Items.Cast<string>().Any(line => line.Contains(notice))) throw new InvalidOperationException("Notice is absent from the diagnostics log.");
        await CaptureAsync(Path.Combine(directory, "notice-in-diagnostics.png"), _root);
        _dpiTab = "Стратегии";_domainsTab = domainsTab;
        File.WriteAllText(Path.Combine(directory, "page-cleanup-result.txt"), "PASS: no shared notice banners, requested footers/report removed, notices retained in diagnostics, rule count above list and reactive to filtering. Isolated storage; no network capture.");
    }
}
