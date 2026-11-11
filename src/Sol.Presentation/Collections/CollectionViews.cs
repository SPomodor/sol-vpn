using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;

namespace Sol.Presentation.Collections;

public sealed record SortDescription(string PropertyName, System.ComponentModel.ListSortDirection Direction);
public interface ICollectionView : IEnumerable, INotifyCollectionChanged
{
    Predicate<object>? Filter { get; set; }
    ObservableCollection<SortDescription> SortDescriptions { get; }
    void Refresh();
}
public sealed class ListCollectionView : ObservableCollection<object>, ICollectionView
{
    private readonly IEnumerable _source;
    private Predicate<object>? _filter;
    private IComparer? _sort;
    public Predicate<object>? Filter { get => _filter;set { _filter = value;Refresh(); } }
    public ObservableCollection<SortDescription> SortDescriptions { get; } = [];
    public IComparer? CustomSort { get => _sort;set { _sort = value;Refresh(); } }
    public ListCollectionView(IEnumerable source)
    {
        _source = source;
        if (source is INotifyCollectionChanged changes) changes.CollectionChanged += (_, _) => Refresh();
        SortDescriptions.CollectionChanged += (_, _) => Refresh();
        Refresh();
    }
    public void Refresh()
    {
        var items = _source.Cast<object>().Where(o => _filter?.Invoke(o) ?? true).ToList();
        if (_sort != null) items = items.OrderBy(o => o, Comparer<object>.Create((a, b) => _sort.Compare(a, b))).ToList();
        else if (SortDescriptions.Count > 0) items = items.OrderBy(o => o, Comparer<object>.Create((a, b) =>
        {
            foreach (var sort in SortDescriptions)
            {
                var first = a.GetType().GetProperty(sort.PropertyName)?.GetValue(a);
                var second = b.GetType().GetProperty(sort.PropertyName)?.GetValue(b);
                var comparison = Comparer.DefaultInvariant.Compare(first, second);
                if (comparison != 0) return sort.Direction == System.ComponentModel.ListSortDirection.Descending ? -comparison : comparison;
            }
            return 0;
        })).ToList();
        if (Items.SequenceEqual(items, ReferenceEqualityComparer.Instance)) return;
        Items.Clear();foreach (var item in items) Items.Add(item);
        OnPropertyChanged(new(nameof(Count)));OnPropertyChanged(new("Item[]"));
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
    }
}
public static class CollectionViewSource
{
    private static readonly ConditionalWeakTable<IEnumerable, ListCollectionView> Views = new();
    public static ListCollectionView GetDefaultView(IEnumerable source) => Views.GetValue(source, s => new(s));
}
