using System.ComponentModel;
using System.Windows.Input;

namespace Sol.Presentation.Rules;

public sealed class RuleRow : INotifyPropertyChanged
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string MatchSummary { get; init; } = "Демонстрационное условие";
    public string Source => "Локальное правило";
    public string Badge { get; init; } = "ПРАВИЛО";
    public string Direction { get; init; } = "PROXY";
    public bool UseZapret { get; init; }
    public bool TemporarilyDisabled { get; init; }
    public bool EffectiveEnabled => Enabled && !TemporarilyDisabled;
    private bool _enabled = true;
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            PropertyChanged?.Invoke(this, new(nameof(Enabled)));
        }
    }
    public bool CanEdit => true;public bool CanDelete => true;public bool CanReorder => true;
    public required ICommand Toggle { get; init; }public required ICommand Delete { get; init; }
    public required ICommand MoveUp { get; init; }public required ICommand MoveDown { get; init; }
}
