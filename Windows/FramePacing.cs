using System.Windows.Threading;

namespace Airglide;

/// Measures how evenly frames arrive, and how long the interface thread keeps a
/// waiting message, while one transition runs. Start it, let the motion play, stop it.
sealed class FramePacing
{
    readonly FrameProbe probe;
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly Thread watchdog;
    TimeSpan shown = TimeSpan.MinValue;
    volatile bool running = true;

    FramePacing(string name)
    {
        probe = new(name);
        CompositionTarget.Rendering += Frame;
        watchdog = new Thread(Watch) { IsBackground = true, Name = "Airglide stall watchdog" };
        watchdog.Start();
    }

    public static FramePacing Start(string name) => new(name);

    void Frame(object? sender, EventArgs args)
    {
        // Rendering can be raised more than once for a frame. Count each frame once, at the time it arrived.
        var time = ((RenderingEventArgs)args).RenderingTime;
        if (time == shown) return;
        shown = time;
        probe.Frame(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
    }

    // Posts a message every few milliseconds and times how long the interface thread takes to reach it.
    void Watch()
    {
        using var answered = new ManualResetEventSlim();
        while (running)
        {
            long asked = Stopwatch.GetTimestamp();
            answered.Reset();
            try { dispatcher.BeginInvoke(DispatcherPriority.Send, () => answered.Set()); }
            catch (InvalidOperationException) { return; }
            while (running && !answered.Wait(50)) { }
            if (answered.IsSet) lock (probe) probe.Stall(Stopwatch.GetElapsedTime(asked).TotalSeconds);
            Thread.Sleep(4);
        }
    }

    public FrameSummary Stop()
    {
        CompositionTarget.Rendering -= Frame;
        running = false;
        watchdog.Join(500);
        lock (probe) return probe.Summary;
    }

    /// Runs one transition for a fixed time and returns its pacing.
    public static async Task<FrameSummary> Measure(string name, double seconds, Action? begin = null)
    {
        var pacing = Start(name);
        try
        {
            begin?.Invoke();
            await Task.Delay(TimeSpan.FromSeconds(seconds));
        }
        catch { pacing.Stop(); throw; }
        return pacing.Stop();
    }
}
