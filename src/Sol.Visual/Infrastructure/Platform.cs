using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;

namespace Sol.Visual.Infrastructure;

// The shared view models use this small platform seam instead of loading WPF.
public sealed class Dispatcher
{
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();
    public static Dispatcher CurrentDispatcher => new();
    public void BeginInvoke(Action action) => _queue.TryEnqueue(() => action());
}
public sealed class DispatcherTimer
{
    private readonly DispatcherQueueTimer _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
    public DispatcherTimer() => _timer.Tick += (_, _) => Tick?.Invoke(this, EventArgs.Empty);
    public TimeSpan Interval { get => _timer.Interval; set => _timer.Interval = value; }
    public event EventHandler? Tick;
    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();
}
public static class Clipboard
{
    public static void SetText(string text)
    {
        var data = new DataPackage();data.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
    }
}
