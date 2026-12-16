using System.Globalization;

namespace Airglide;

/// The front app and the windows on one display at one moment.
sealed class Workspace
{
    public int Front { get; }
    public string FrontName { get; }
    public string? FrontBundle { get; }
    public IReadOnlyList<AppWindowState> Windows { get; }
    public string Summary { get; }

    public Workspace(CGRect bounds)
    {
        var front = NativeControl.Front();
        var all = NativeControl.CurrentWindowDescriptors();
        Front = front.Pid;
        FrontName = all.FirstOrDefault(window => window.Pid == front.Pid)?.OwnerName ?? "unknown";
        FrontBundle = front.Pid > 0 ? FrontName : null;
        var visible = all.Where(window => window.Layer == 0 && window.Pid != Environment.ProcessId
            && !window.IsMinimized && window.Bounds.Intersects(bounds)).ToList();
        Windows = visible.Select(window => new AppWindowState(window.Pid, window.WindowID, window.Bounds, window.Title ?? "")).ToList();
        var stack = visible.Take(12).Where(_ => bounds.Width > 0 && bounds.Height > 0).Select(window =>
        {
            var rect = window.Bounds.Intersection(bounds);
            string title = string.IsNullOrEmpty(window.Title) ? "" :
                $" \"{new string(window.Title.Replace('"', '\'').Take(40).ToArray())}\"";
            return window.OwnerName + title + string.Format(CultureInfo.InvariantCulture, " [{0:F3},{1:F3},{2:F3},{3:F3}]",
                (rect.MinX - bounds.MinX) / bounds.Width, (rect.MinY - bounds.MinY) / bounds.Height,
                rect.Width / bounds.Width, rect.Height / bounds.Height);
        });
        var running = all.Where(window => window.Layer == 0 && window.Title is { Length: > 0 })
            .Select(window => window.OwnerName).Distinct().OrderBy(name => name, StringComparer.Ordinal).Take(40);
        Summary = $"Front app: {FrontName} ({FrontBundle ?? "unknown"}). Visible windows front to back [x,y,w,h]: " +
            $"[{string.Join(", ", stack)}]. Running apps: [{string.Join(", ", running)}].";
    }

    public Workspace(int front, string frontName, string? frontBundle, IReadOnlyList<AppWindowState> windows, string summary = "")
    {
        Front = front;
        FrontName = frontName;
        FrontBundle = frontBundle;
        Windows = windows;
        Summary = summary.Length == 0
            ? $"Front app: {frontName} ({frontBundle ?? "unknown"}). Visible windows: {windows.Count}."
            : summary;
    }

    public List<AppWindowState> VisibleWindows(int pid, double minimumSize = 40) =>
        Windows.Where(window => window.Pid == pid && window.Bounds.Width >= minimumSize
            && window.Bounds.Height >= minimumSize).ToList();

    public AppWindowState? PrimaryWindow(int pid, double minimumSize = 40) =>
        VisibleWindows(pid, minimumSize).FirstOrDefault() ?? Windows.FirstOrDefault(window => window.Pid == pid);

    public bool IsFrontmost(string bundle) =>
        FrontBundle != null && string.Equals(FrontBundle, bundle, StringComparison.OrdinalIgnoreCase);

    public bool Matches(Workspace other, Step step, CGRect bounds)
    {
        if (Front != other.Front || FrontBundle != other.FrontBundle || Front <= 0 || Front == Environment.ProcessId)
            return false;
        AppWindowState? Target(IReadOnlyList<AppWindowState> list)
        {
            if (step.Action is "type" or "key" || step.X == null) return list.FirstOrDefault(window => window.Pid == Front);
            var global = new CGPoint(
                Math.Min(bounds.Width - 1, (step.X ?? 0) * bounds.Width) + bounds.MinX,
                Math.Min(bounds.Height - 1, (step.Y ?? 0) * bounds.Height) + bounds.MinY);
            return list.FirstOrDefault(window => window.Bounds.Contains(global));
        }
        var window = Target(Windows);
        return window != null && window.Pid == Front && window.Equals(Target(other.Windows));
    }
}
