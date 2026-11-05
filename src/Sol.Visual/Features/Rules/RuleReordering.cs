using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sol.Presentation.Collections;
using Sol.Presentation.Rules;
using System.Collections.Specialized;
using Windows.Foundation;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual.Features.Rules;

public sealed partial class RulesListView
{
    private readonly BulkObservableCollection<RuleRow> _displayRows = [];
    private readonly Dictionary<Grid, (string Id, bool Movable)> _ruleDropTargets = [];
    private string? _draggedRuleId;
    private Point _rulePointerOrigin, _lastRulePointer;
    private bool _ruleDragging;
    private DispatcherQueueTimer? _ruleDragTimer;
    private bool _syncQueued;

    private void InitializeReordering()
    {
        SyncModelRows();
        if (Model.Rows is INotifyCollectionChanged changes) changes.CollectionChanged += ModelRowsChanged;
        _list.PointerMoved += (_, e) =>
        {
            if (_draggedRuleId is null) return;
            PreviewRuleDrag(e.GetCurrentPoint(this).Position);e.Handled = true;
        };
        _list.PointerReleased += (_, e) =>
        {
            if (_draggedRuleId is null) return;
            CompleteRuleDrag(e.GetCurrentPoint(this).Position);e.Handled = true;
        };
        _list.PointerCaptureLost += (_, _) => { if (_draggedRuleId is not null) CancelRuleDrag(); };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && _draggedRuleId is not null) { CancelRuleDrag();e.Handled = true; }
        };
    }
    private void ModelRowsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        EndRuleDrag();
        if (_syncQueued || _disposed) return;
        _syncQueued = true;
        DispatcherQueue.TryEnqueue(() => { _syncQueued = false;if (!_disposed) SyncModelRows(); });
    }
    private void SyncModelRows()
    {
        var rows = Model.Rows.Cast<RuleRow>().ToArray();
        if (_displayRows.SequenceEqual(rows)) return;
        if (_displayRows.Select(r => r.Id).SequenceEqual(rows.Select(r => r.Id)))
        {
            for (var i = 0; i < rows.Length; i++)
                if (!ReferenceEquals(_displayRows[i], rows[i])) _displayRows[i] = rows[i];
        }
        else _displayRows.ReplaceAll(rows);
    }
    internal void BeginRuleDrag(string id, Point origin)
    {
        CancelRuleDrag();
        if (_preview || !Model.CanEditRules || !_displayRows.Any(r => r.Id == id && r.CanReorder)) return;
        _draggedRuleId = id;_rulePointerOrigin = _lastRulePointer = origin;
    }
    internal void PreviewRuleDrag(Point point)
    {
        if (_draggedRuleId is null) return;
        _lastRulePointer = point;
        if (!_ruleDragging && Math.Abs(point.Y - _rulePointerOrigin.Y) + Math.Abs(point.X - _rulePointerOrigin.X) > 5)
        {
            _ruleDragging = true;
            _list.Focus(FocusState.Pointer);
            _ruleDragTimer ??= DispatcherQueue.CreateTimer();
            _ruleDragTimer.Interval = TimeSpan.FromMilliseconds(50);_ruleDragTimer.Stop();
            _ruleDragTimer.Tick -= DragTimerTick;_ruleDragTimer.Tick += DragTimerTick;_ruleDragTimer.Start();
        }
        UpdateRuleDrag();
    }
    private void DragTimerTick(DispatcherQueueTimer sender, object args) => UpdateRuleDrag();
    private bool InsideList(Point point)
    {
        var origin = _list.TransformToVisual(this).TransformPoint(new());
        return point.X >= origin.X && point.X <= origin.X + _list.ActualWidth && point.Y >= origin.Y && point.Y <= origin.Y + _list.ActualHeight;
    }
    private void UpdateRuleDrag()
    {
        if (!_ruleDragging) return;
        if (!Model.CanEditRules) { CancelRuleDrag();return; }
        if (!InsideList(_lastRulePointer)) return;
        foreach (var (surface, entry) in _ruleDropTargets.ToArray())
        {
            surface.Opacity = entry.Id == _draggedRuleId ? .65 : 1;
            if (!entry.Movable || entry.Id == _draggedRuleId || !surface.IsLoaded) continue;
            var position = surface.TransformToVisual(this).TransformPoint(new());
            if (_lastRulePointer.Y < position.Y - 8 || _lastRulePointer.Y > position.Y + surface.ActualHeight + 8) continue;
            var source = _displayRows.FirstOrDefault(r => r.Id == _draggedRuleId);var target = _displayRows.FirstOrDefault(r => r.Id == entry.Id);
            if (source is null || target is null) break;
            var from = _displayRows.IndexOf(source);var to = _displayRows.IndexOf(target);
            if (_lastRulePointer.Y > position.Y + surface.ActualHeight / 2) to++;
            if (from < to) to--;
            // This is a local preview only. Persistence and hot rule application happen once, on release.
            if (from != to) { _displayRows.Move(from, to);_list.UpdateLayout(); }
            break;
        }
        var origin = _list.TransformToVisual(this).TransformPoint(new());var y = _lastRulePointer.Y - origin.Y;
        var scroll = FindVisual<ScrollViewer>(_list, _ => true);
        if (scroll is null) return;
        if (y < 28) scroll.ChangeView(null, scroll.VerticalOffset - 16, null, true);
        else if (y > _list.ActualHeight - 28) scroll.ChangeView(null, scroll.VerticalOffset + 16, null, true);
    }
    internal void CompleteRuleDrag(Point point)
    {
        if (_draggedRuleId is null) return;
        PreviewRuleDrag(point);
        var source = _displayRows.FirstOrDefault(r => r.Id == _draggedRuleId);var index = source is null ? -1 : _displayRows.IndexOf(source);
        var commit = _ruleDragging && Model.CanEditRules && InsideList(point) && index >= 0 &&
            !_displayRows.Select(r => r.Id).SequenceEqual(Model.Rows.Cast<RuleRow>().Select(r => r.Id));
        var target = index > 0 ? _displayRows[index - 1] : _displayRows.Skip(1).FirstOrDefault();
        EndRuleDrag();
        if (commit && source is not null && target is not null)
        {
            Model.MoveRuleRelative(source.Id, target.Id, index > 0);
        }
        SyncModelRows();
    }
    internal void CancelRuleDrag() { EndRuleDrag();SyncModelRows(); }
    private void EndRuleDrag()
    {
        _draggedRuleId = null;_ruleDragging = false;_ruleDragTimer?.Stop();
        foreach (var surface in _ruleDropTargets.Keys) surface.Opacity = 1;
        _list.ReleasePointerCaptures();
    }
}
