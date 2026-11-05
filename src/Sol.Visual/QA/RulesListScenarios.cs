using Microsoft.UI.Xaml.Controls;
using Sol.Presentation.Rules;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private async Task VerifyRulesListAsync(string? directory = null)
    {
        Model.Page = "rules";
        RefreshPage();
        await Task.Delay(150);
        _root.UpdateLayout();
        var list = FindVisual<ListView>(_pageHost, view => view.Name == "RulesList")
            ?? throw new InvalidOperationException("Rules list component missing.");
        if (list.Items.Count != Model.Rules.Count)
            throw new InvalidOperationException("Rules list did not display the supplied rows.");

        ToggleSwitch FirstToggle() => FindVisual<ToggleSwitch>(list.ContainerFromIndex(0), _ => true)
            ?? throw new InvalidOperationException("First rule toggle missing.");
        var first = (RuleRow)list.Items[0];
        var enabled = first.Enabled;
        var toggle = FirstToggle();
        toggle.IsOn = !enabled;
        if (first.Enabled == enabled)
            throw new InvalidOperationException("Rule UI toggle did not execute its command.");
        toggle.IsOn = enabled;

        Model.VpnTransition = true;
        if (toggle.IsEnabled)
            throw new InvalidOperationException("Rule editing remained enabled during connection transition.");
        Model.VpnTransition = false;
        if (!toggle.IsEnabled)
            throw new InvalidOperationException("Rule editing did not recover after connection transition.");

        var second = Model.Rules[1];
        Model.MoveRuleRelative(first.Id, second.Id, true);
        await Task.Delay(100);
        if (((RuleRow)list.Items[0]).Id != second.Id || ((RuleRow)list.Items[1]).Id != first.Id)
            throw new InvalidOperationException("Rules list did not reflect the reordered source.");
        Model.MoveRuleRelative(first.Id, second.Id, false);
        await Task.Delay(100);
        _root.UpdateLayout();

        var component = FindVisual<Features.Rules.RulesListView>(_pageHost, _ => true)!;
        Windows.Foundation.Point Position(int index, double fraction = .5)
        {
            var row = (ListViewItem)list.ContainerFromIndex(index);
            return row.TransformToVisual(component).TransformPoint(new(row.ActualWidth / 2, row.ActualHeight * fraction));
        }
        var original = Model.Rules.Select(r => r.Id).ToArray();
        var stationary = Position(1, .8);
        component.BeginRuleDrag(first.Id, Position(0));component.PreviewRuleDrag(stationary);await Task.Delay(150);
        if (component.PreviewOrder[0] != second.Id || component.PreviewOrder[1] != first.Id || !list.Items.Cast<RuleRow>().Select(r => r.Id).SequenceEqual(original) || !Model.Rules.Select(r => r.Id).SequenceEqual(original))
            throw new InvalidOperationException("Drag did not reorder the visible rows before release, or persisted its preview prematurely.");
        for (var i = 0; i < 30; i++) { component.PreviewRuleDrag(stationary);await Task.Delay(10); }
        if (component.PreviewOrder[1] != first.Id)
            throw new InvalidOperationException("A stationary pointer moved the rule repeatedly.");
        if (directory is not null) await CaptureAsync(Path.Combine(directory, "rule-drag-preview.png"), _root);
        component.CompleteRuleDrag(stationary);await Task.Delay(100);
        if (Model.Rules[0].Id != second.Id || Model.Rules[1].Id != first.Id)
            throw new InvalidOperationException("Drag release did not persist the preview order.");
        var committed = Model.Rules.Select(r => r.Id).ToArray();
        component.BeginRuleDrag(first.Id, Position(1));component.PreviewRuleDrag(Position(2, .8));await Task.Delay(100);
        component.CancelRuleDrag();
        if (!list.Items.Cast<RuleRow>().Select(r => r.Id).SequenceEqual(committed) || !Model.Rules.Select(r => r.Id).SequenceEqual(committed))
            throw new InvalidOperationException("Cancelled drag failed to restore the saved order.");
        await Task.Delay(100);_root.UpdateLayout();
        component.BeginRuleDrag(first.Id, Position(1));component.PreviewRuleDrag(Position(2, .8));await Task.Delay(100);
        component.CompleteRuleDrag(new(-20, -20));
        if (!list.Items.Cast<RuleRow>().Select(r => r.Id).SequenceEqual(committed))
            throw new InvalidOperationException("Releasing outside the list incorrectly committed its preview.");
        await Task.Delay(100);_root.UpdateLayout();
        Model.MoveRuleRelative(first.Id, second.Id, false);await Task.Delay(100);_root.UpdateLayout();
        component.BeginRuleDrag(first.Id, Position(0));component.PreviewRuleDrag(Position(1, .8));await Task.Delay(100);
        Model.VpnTransition = true;component.PreviewRuleDrag(Position(1));Model.VpnTransition = false;
        if (!list.Items.Cast<RuleRow>().Select(r => r.Id).SequenceEqual(original))
            throw new InvalidOperationException("A connection transition did not cancel the drag preview.");
        await Task.Delay(100);_root.UpdateLayout();
        component.BeginRuleDrag(first.Id, Position(0));component.PreviewRuleDrag(Position(1, .8));await Task.Delay(100);
        Model.RuleSearch = "telegram";await Task.Delay(100);
        if (list.Items.Count != 1 || ((RuleRow)list.Items[0]).Name != "telegram.org" || !Model.Rules.Select(r => r.Id).SequenceEqual(original))
            throw new InvalidOperationException("Filtering during drag overwrote the saved order or retained stale preview rows.");
        Model.RuleSearch = "";await Task.Delay(100);_root.UpdateLayout();
        if (directory is not null) await CaptureAsync(Path.Combine(directory, "rule-drag-restored.png"), _root);

        toggle = FirstToggle();
        first.Enabled = !enabled;
        if (toggle.IsOn != first.Enabled)
            throw new InvalidOperationException("Rule UI did not reflect the model change.");
        first.Enabled = enabled;

        Model.Page = "servers";
        await Task.Delay(150);
        if (toggle.IsLoaded)
            throw new InvalidOperationException("Old rules component remained loaded after navigation.");
        first.Enabled = !enabled;
        if (toggle.IsOn != enabled)
            throw new InvalidOperationException("Unloaded rule UI retained its model subscription.");
        first.Enabled = enabled;
    }
    private async Task VerifyRuleAutoScrollAsync(string directory)
    {
        var original = Model.Rules.Select(r => r.Id).ToHashSet();
        for (var i = 0; i < 30; i++) Model.SaveSingleConditionRule(null, Sol.Presentation.RuleValueKind.Domain, $"scroll-{i}.example", "direct");
        Model.Page = "rules";RefreshPage();await Task.Delay(150);_root.UpdateLayout();
        var component = FindVisual<Features.Rules.RulesListView>(_pageHost, _ => true)!;
        var list = FindVisual<ListView>(component, view => view.Name == "RulesList")!;
        var scroll = FindVisual<ScrollViewer>(list, _ => true)!;
        var source = (ListViewItem)list.ContainerFromIndex(0);
        var origin = source.TransformToVisual(component).TransformPoint(new(source.ActualWidth / 2, source.ActualHeight / 2));
        var top = list.TransformToVisual(component).TransformPoint(new());
        var edge = new Windows.Foundation.Point(top.X + list.ActualWidth / 2, top.Y + list.ActualHeight - 2);
        component.BeginRuleDrag(Model.Rules[0].Id, origin);component.PreviewRuleDrag(edge);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < 1.8)
        {
            for (var i = 0; i < 12; i++) component.PreviewRuleDrag(edge);
            await Task.Delay(8);
        }
        if (scroll.VerticalOffset <= 5 || scroll.VerticalOffset > 90 * clock.Elapsed.TotalSeconds + 5)
            throw new InvalidOperationException("Drag autoscroll is missing or depends on pointer-event frequency instead of its speed limit.");
        File.WriteAllText(Path.Combine(directory, "autoscroll.txt"), $"High-frequency pointer input: {clock.Elapsed.TotalSeconds:F2}s; scrolled {scroll.VerticalOffset:F2}px; limit 90px/s after 350ms dwell. No collection moves during preview.");
        var stopped = scroll.VerticalOffset;
        component.PreviewRuleDrag(new(edge.X, top.Y + list.ActualHeight / 2));await Task.Delay(250);
        if (Math.Abs(scroll.VerticalOffset - stopped) > 3) throw new InvalidOperationException("Drag autoscroll continued outside its edge zone.");
        component.CancelRuleDrag();
        foreach (var extra in Model.Rules.Where(r => !original.Contains(r.Id)).ToArray()) extra.Delete.Execute(null);
        await Task.Delay(100);
    }
}
