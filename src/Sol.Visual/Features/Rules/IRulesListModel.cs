using System.Collections;
using System.ComponentModel;

namespace Sol.Visual.Features.Rules;

// Presentation boundary: the list does not know how rules are stored or executed.
public interface IRulesListModel : INotifyPropertyChanged
{
    IEnumerable Rows { get; }
    bool CanEditRules { get; }
    void MoveRuleRelative(string id, string target, bool after);
}
