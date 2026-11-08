using Sol.Core.Routing;

namespace Sol.Presentation;

public sealed partial class ShellViewModel
{
    private bool _suspendTelegramRules, _telegramRulesPaused;
    public bool SuspendTelegramRules
    {
        get => _suspendTelegramRules;
        set { if (_suspendTelegramRules == value) return;_suspendTelegramRules = value;RefreshTelegramRulePolicy();Changed(null); }
    }
    private bool TelegramRulePaused(RouteRule rule) => rule.Enabled && _telegramRulesPaused && rule.Value.Contains("telegram", StringComparison.OrdinalIgnoreCase);
    private RouteRule[] EffectiveRules(IEnumerable<RouteRule> rules) => rules.Select(rule => TelegramRulePaused(rule) ? rule with { Enabled = false } : rule).ToArray();
    private void RefreshTelegramRulePolicy()
    {
        var paused = SuspendTelegramRules && TelegramProxyRunning;
        if (paused == _telegramRulesPaused) return;
        _telegramRulesPaused = paused;
        if (_ruleBook is null) return;
        SyncRules();RequestRulesApply();RequestZapretRefresh();
    }
}
