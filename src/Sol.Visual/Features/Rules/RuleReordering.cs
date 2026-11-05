using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Sol.Presentation.Collections;
using Sol.Presentation.Rules;
using System.Collections.Specialized;
using System.Diagnostics;
using Windows.Foundation;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual.Features.Rules;

public sealed partial class RulesListView
{
    private readonly BulkObservableCollection<RuleRow> _displayRows = [];
    private readonly Dictionary<Grid, (string Id, bool Movable)> _ruleDropTargets = [];
    private readonly Canvas _dragLayer = new() { IsHitTestVisible = false };
    private readonly Dictionary<string, DragRow> _dragRows = [];
    private readonly Dictionary<FrameworkElement, Shift> _shifts = [];
    private sealed record DragRow(string Id, int Index, double Left, double Top, double Width, double Height, bool Movable);
    private sealed class Shift(FrameworkElement item, Grid surface)
    {
        public FrameworkElement Item = item;
        public Grid Surface = surface;
        public Transform Original = item.RenderTransform;
        public double Opacity = item.Opacity, Target;
        public TranslateTransform Translation = new();
        public Storyboard? Animation;
    }
    private string? _draggedRuleId;
    private Point _rulePointerOrigin, _lastRulePointer;
    private bool _ruleDragging, _syncQueued;
    private DispatcherQueueTimer? _ruleDragTimer;
    private ScrollViewer? _dragScroll;
    private DragRow? _sourceRow;
    private Border? _dragCard, _dragSlot;
    private int _dropIndex, _edgeDirection;
    private double _initialScroll, _edgeDwell;
    private long _lastFrame;
    private int _dragGeneration;

    internal string[] PreviewOrder
    {
        get
        {
            var order = _displayRows.Select(r => r.Id).ToList();
            if (_ruleDragging && _draggedRuleId is { } id) { order.Remove(id);order.Insert(_dropIndex, id); }
            return order.ToArray();
        }
    }
    private void InitializeReordering()
    {
        SyncModelRows();
        if (Model.Rows is INotifyCollectionChanged changes) changes.CollectionChanged += ModelRowsChanged;
        _list.PointerMoved += (_, e) => { if (_draggedRuleId is null) return;PreviewRuleDrag(e.GetCurrentPoint(this).Position);e.Handled = true; };
        _list.PointerReleased += (_, e) => { if (_draggedRuleId is null) return;CompleteRuleDrag(e.GetCurrentPoint(this).Position);e.Handled = true; };
        _list.PointerCaptureLost += (_, _) => { if (_draggedRuleId is not null) CancelRuleDrag(); };
        _list.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape && _draggedRuleId is not null) { CancelRuleDrag();e.Handled = true; } };
        _list.SizeChanged += (_, e) => { if (_ruleDragging && (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1 || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 1)) CancelRuleDrag(); };
    }
    private void ModelRowsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        _closeEditor?.Invoke();
        EndRuleDrag();
        if (_syncQueued || _disposed) return;
        _syncQueued = true;DispatcherQueue.TryEnqueue(() => { _syncQueued = false;if (!_disposed) SyncModelRows(); });
    }
    private void SyncModelRows()
    {
        var rows = Model.Rows.Cast<RuleRow>().ToArray();
        if (_displayRows.SequenceEqual(rows)) return;
        if (_displayRows.Select(r => r.Id).SequenceEqual(rows.Select(r => r.Id)))
        { for (var i = 0; i < rows.Length; i++) if (!ReferenceEquals(_displayRows[i], rows[i])) _displayRows[i] = rows[i]; }
        else _displayRows.ReplaceAll(rows);
    }
    internal void BeginRuleDrag(string id, Point origin)
    {
        _closeEditor?.Invoke();UpdateLayout();
        CancelRuleDrag();
        if (_preview || !Model.CanEditRules || !_displayRows.Any(r => r.Id == id && r.CanReorder)) return;
        _draggedRuleId = id;_rulePointerOrigin = _lastRulePointer = origin;
    }
    internal void PreviewRuleDrag(Point point)
    {
        if (_draggedRuleId is null) return;
        _lastRulePointer = point;
        if (!_ruleDragging && Math.Abs(point.Y - _rulePointerOrigin.Y) + Math.Abs(point.X - _rulePointerOrigin.X) > 5) StartRuleDrag();
        UpdateRuleDrag(); // Pointer frequency never controls scroll speed.
    }
    private void StartRuleDrag()
    {
        _dragScroll = FindVisual<ScrollViewer>(_list, _ => true);_initialScroll = ScrollOffset;
        RegisterDragRows();
        if (!_dragRows.TryGetValue(_draggedRuleId!, out var source)) { CancelRuleDrag();return; }
        _sourceRow = source;_dropIndex = source.Index;_ruleDragging = true;_list.Focus(FocusState.Pointer);
        _dragLayer.Clip = new RectangleGeometry { Rect = new(0, 0, ActualWidth, ActualHeight) };
        _dragSlot = new Border { Style = Style("RuleDragSlot"), Width = source.Width, Height = source.Height,
            Child = new TextBlock { Text = "Новое место", Style = Style("Caption"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        _dragCard = new Border { Style = Style("RuleDragCard"), Width = source.Width, Height = source.Height };
        _dragLayer.Children.Add(_dragSlot);_dragLayer.Children.Add(_dragCard);
        _ = CaptureDragCardAsync(_dragGeneration, source);
        _lastFrame = Stopwatch.GetTimestamp();
        _ruleDragTimer ??= DispatcherQueue.CreateTimer();_ruleDragTimer.Stop();_ruleDragTimer.Interval = TimeSpan.FromMilliseconds(16);
        _ruleDragTimer.Tick -= DragTimerTick;_ruleDragTimer.Tick += DragTimerTick;_ruleDragTimer.Start();
    }
    private double ScrollOffset => _dragScroll?.VerticalOffset ?? 0;
    private static FrameworkElement? Container(Grid surface)
    {
        DependencyObject? node = surface;
        while (node is not null && node is not ListViewItem) node = VisualTreeHelper.GetParent(node);
        return node as FrameworkElement;
    }
    private void RegisterDragRows()
    {
        foreach (var (surface, entry) in _ruleDropTargets)
        {
            if (_dragRows.ContainsKey(entry.Id) || !surface.IsLoaded || Container(surface) is not { } item) continue;
            var index = _displayRows.ToList().FindIndex(r => r.Id == entry.Id);
            if (index < 0) continue;
            var point = item.TransformToVisual(this).TransformPoint(new());
            _dragRows[entry.Id] = new(entry.Id, index, point.X, point.Y + ScrollOffset, item.ActualWidth, item.ActualHeight, entry.Movable);
        }
    }
    private async Task CaptureDragCardAsync(int generation, DragRow source)
    {
        var surface = _ruleDropTargets.FirstOrDefault(p => p.Value.Id == source.Id).Key;
        if (surface is null || Container(surface) is not { } item) return;
        try
        {
            var bitmap = new RenderTargetBitmap();await bitmap.RenderAsync(item);
            if (generation != _dragGeneration || !_ruleDragging || _dragCard is null) return;
            if (bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0) throw new InvalidOperationException("Empty drag snapshot.");
            _dragCard.Child = new Image { Source = bitmap, Stretch = Stretch.Fill };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (generation != _dragGeneration || _dragCard is null) return;
            _dragCard.Child = new TextBlock { Text = _displayRows.First(r => r.Id == source.Id).Name, Margin = new(16), VerticalAlignment = VerticalAlignment.Center };
        }
        if (generation == _dragGeneration) UpdateRuleDrag();
    }
    private Rect ListBounds()
    { var origin = _list.TransformToVisual(this).TransformPoint(new());return new(origin.X, origin.Y, _list.ActualWidth, _list.ActualHeight); }
    private bool InsideList(Point point) => ListBounds().Contains(point);
    private void DragTimerTick(DispatcherQueueTimer sender, object args)
    {
        var now = Stopwatch.GetTimestamp();var elapsed = Math.Clamp(Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds, 0, .05);_lastFrame = now;
        if (!_ruleDragging) return;
        AutoScroll(elapsed);UpdateRuleDrag();
    }
    private void AutoScroll(double seconds)
    {
        var bounds = ListBounds();var point = _lastRulePointer;var distance = Math.Min(point.Y - bounds.Top, bounds.Bottom - point.Y);
        var direction = bounds.Contains(point) && distance < 28 ? point.Y < bounds.Top + 28 ? -1 : 1 : 0;
        if (direction != _edgeDirection) { _edgeDirection = direction;_edgeDwell = 0; }
        if (direction == 0 || _dragScroll is null) return;
        _edgeDwell += seconds;
        if (_edgeDwell < .35) return;
        var speed = 90 * Math.Clamp((28 - distance) / 28, 0, 1);
        _dragScroll.ChangeView(null, ScrollOffset + direction * speed * seconds, null, true);
    }
    private void UpdateRuleDrag()
    {
        if (!_ruleDragging || _sourceRow is not { } source) return;
        if (!Model.CanEditRules) { CancelRuleDrag();return; }
        RegisterDragRows();
        var center = source.Top - _initialScroll + _lastRulePointer.Y - _rulePointerOrigin.Y + source.Height / 2;
        var candidate = source.Index;
        if (InsideList(_lastRulePointer))
        {
            foreach (var row in _dragRows.Values.Where(r => r.Movable && r.Id != source.Id))
            {
                var midpoint = row.Top - ScrollOffset + row.Height / 2;
                if (row.Index > source.Index && center > midpoint + (row.Index > _dropIndex ? 7 : -7)) candidate = Math.Max(candidate, row.Index);
                if (row.Index < source.Index && center < midpoint - (row.Index < _dropIndex ? 7 : -7)) candidate = Math.Min(candidate, row.Index);
            }
            _dropIndex = candidate;
        }
        foreach (var (surface, entry) in _ruleDropTargets.ToArray())
        {
            if (!surface.IsLoaded || Container(surface) is not { } item || !_dragRows.TryGetValue(entry.Id, out var row)) continue;
            if (!_shifts.TryGetValue(item, out var state))
            { state = new(item, surface);_shifts[item] = state;item.RenderTransform = state.Translation; }
            if (row.Id == source.Id) { item.Opacity = _dragCard?.Child is null ? state.Opacity : 0;continue; }
            var shift = row.Index > source.Index && row.Index <= _dropIndex ? -source.Height : row.Index >= _dropIndex && row.Index < source.Index ? source.Height : 0;
            AnimateShift(state, shift);
        }
        if (_dragCard is not null)
        {
            var bounds = ListBounds();var top = source.Top - _initialScroll + _lastRulePointer.Y - _rulePointerOrigin.Y;
            Canvas.SetLeft(_dragCard, source.Left);Canvas.SetTop(_dragCard, Math.Clamp(top, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - source.Height)));
        }
        var slotTop = source.Top;
        if (_dropIndex != source.Index && _dragRows.Values.FirstOrDefault(r => r.Index == _dropIndex) is { } target)
            slotTop = _dropIndex > source.Index ? target.Top + target.Height - source.Height : target.Top;
        if (_dragSlot is not null) { Canvas.SetLeft(_dragSlot, source.Left);Canvas.SetTop(_dragSlot, slotTop - ScrollOffset); }
    }
    private static void AnimateShift(Shift state, double target)
    {
        if (Math.Abs(target - state.Target) < .1) return;
        var from = state.Translation.Y;state.Animation?.Stop();state.Target = target;state.Translation.Y = target;
        var animation = new DoubleAnimation { From = from, To = target, Duration = TimeSpan.FromMilliseconds(120), EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(animation, state.Translation);Storyboard.SetTargetProperty(animation, "Y");
        state.Animation = new Storyboard();state.Animation.Children.Add(animation);state.Animation.Begin();
    }
    private static void Restore(Shift state) { state.Animation?.Stop();state.Item.RenderTransform = state.Original;state.Item.Opacity = state.Opacity; }
    private void ForgetDragSurface(Grid surface)
    {
        _ruleDropTargets.Remove(surface);
        foreach (var pair in _shifts.Where(p => p.Value.Surface == surface).ToArray()) { Restore(pair.Value);_shifts.Remove(pair.Key); }
    }
    internal void CompleteRuleDrag(Point point)
    {
        if (_draggedRuleId is null) return;
        PreviewRuleDrag(point);
        var source = _draggedRuleId;var order = PreviewOrder;var index = Array.IndexOf(order, source);
        var commit = _ruleDragging && Model.CanEditRules && InsideList(point) && index >= 0 && !order.SequenceEqual(_displayRows.Select(r => r.Id));
        var target = index > 0 ? order[index - 1] : order.Skip(1).FirstOrDefault();
        EndRuleDrag();
        if (commit && target is not null)
        {
            var row = _displayRows.First(r => r.Id == source);_displayRows.Move(_displayRows.IndexOf(row), index);
            Model.MoveRuleRelative(source, target, index > 0);
        }
        SyncModelRows();
    }
    internal void CancelRuleDrag() { EndRuleDrag();SyncModelRows(); }
    private void EndRuleDrag()
    {
        _dragGeneration++;_draggedRuleId = null;_ruleDragging = false;_ruleDragTimer?.Stop();_edgeDwell = 0;_edgeDirection = 0;
        foreach (var state in _shifts.Values) Restore(state);
        _shifts.Clear();_dragRows.Clear();_dragLayer.Children.Clear();_dragCard = _dragSlot = null;_sourceRow = null;_dragScroll = null;
        _list.ReleasePointerCaptures();
    }
}
