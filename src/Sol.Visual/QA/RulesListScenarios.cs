using Microsoft.UI.Xaml.Controls;
using Sol.Visual.Features.Rules;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private async Task VerifyRulesListAsync()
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
}
