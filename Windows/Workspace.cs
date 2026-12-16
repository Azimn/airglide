using System.Runtime.InteropServices;
using System.Windows.Interop;
using Drawing=System.Drawing;

namespace Airglide;

sealed partial class Desktop
{
#if DEBUG
    public static nint Foreground() => GetForegroundWindow();
#endif
    internal static void NoActivate(nint handle) => SetWindowLong(handle,-20,GetWindowLong(handle,-20)|0x08000000|0x80);
    public void ReleaseBar()
    {
        if (Pid(GetForegroundWindow())==Environment.ProcessId && previous!=0 && !IsIconic(previous))
            SetForegroundWindow(previous);
    }
    public Forms.Screen Other()=>Forms.Screen.AllScreens.FirstOrDefault(s=>!s.Bounds.IntersectsWith(Screen))
        ?? throw new Exception("Connect a second display in extended desktop mode.");

    record AppWindow(nint Handle,string Name,bool Minimized,Bounds Rect);
    delegate bool Visit(nint hwnd,nint arg);
    [DllImport("user32")] static extern bool EnumWindows(Visit visit,nint arg);
    [DllImport("user32")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] static extern bool ShowWindowAsync(nint hwnd,int command);
    [DllImport("user32")] static extern int GetWindowTextLengthW(nint hwnd);
    static List<AppWindow> Windows()
    {
        List<AppWindow> list=new();
        EnumWindows((hwnd,_)=>
        {
            if (!IsWindowVisible(hwnd) || GetWindowTextLengthW(hwnd)==0 || !GetWindowRect(hwnd,out var rect)) return true;
            int pid=Pid(hwnd);
            if (pid==0 || pid==Environment.ProcessId) return true;
            try
            {
                using var app=Process.GetProcessById(pid);
                list.Add(new(hwnd,app.ProcessName,IsIconic(hwnd),rect));
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return true;
        },0);
        return list;
    }
    /// The window the next step is aimed at: the one in front, or the one that was in front
    /// before the bar took the keyboard.
    internal nint FrontWindow
    {
        get
        {
            nint front = GetForegroundWindow();
            return Pid(front) == Environment.ProcessId && previous != 0 ? previous : front;
        }
    }
    /// This display in the coordinates windows are measured in.
    internal CGRect DisplayBounds => new(Screen.X, Screen.Y, Screen.Width, Screen.Height);

    string Summary() => new Workspace(this).Summary + " Reuse open apps. Avoid repeating failed steps.";

    // The apps named by recent prompts, by the process name callers compare against.
    static readonly Dictionary<string, AppTarget> named = new(StringComparer.OrdinalIgnoreCase);

    /// The process name of the app a prompt asks to open, or nothing when the prompt is
    /// not a plain request for one installed app.
    public static string? App(string prompt)
    {
        if (AppTarget.Resolve(prompt) is not { } target) return null;
        string key = target.ProcessName;
        named[key] = target;
        return key;
    }

    public Task<Result> OpenApp(string app, CancellationToken token) =>
        OpenApp(named.GetValueOrDefault(app) ?? AppTarget.ResolveOrFail("open " + app)
            ?? throw new UserIssue($"Couldn’t find an installed app named “{app}”."), token);

    /// Brings an app to the front of this display and marks its window.
    public async Task<Result> OpenApp(AppTarget target, CancellationToken token)
    {
        string message = "";
        await Exclusive(async () =>
        {
            // The bar keeps the foreground until the app takes it: Windows only lets the
            // foreground process hand the foreground to the window it opens.
            var outcome = await target.OpenWithOutcome(this, token: token);
            if (outcome.Content is WindowContentState.ExistingTabMismatch mismatch)
                throw new UserIssue($"{target.Name} is open to “{mismatch.ActualTitle}” instead of “{mismatch.ExpectedTitle}”.");
            if (outcome.Content is WindowContentState.Usable usable)
            {
                Remember(usable.Window.Id);
                MarkWindow(usable.Window.Id);
            }
            message = (outcome.ReusedProcess ? "Switched to " : "Opened ") + target.Name;
        }, token);
        return new(message);
    }

    static byte[] Sample(Drawing.Bitmap image)
    {
        using var small=new Drawing.Bitmap(image,64,40);
        var values=new byte[64*40];
        for (int y=0;y<40;y++)
            for (int x=0;x<64;x++)
            {
                var c=small.GetPixel(x,y);
                values[64*y+x]=(byte)((c.R+2*c.G+c.B)/4);
            }
        return values;
    }
}

sealed partial class Workspace
{
    /// Reads the desktop as one Airglide window sees it. While the bar has the keyboard,
    /// the app in front is the one that was in front before.
    public Workspace(Desktop display) : this(Read(display.DisplayBounds, display.FrontWindow)) { }

    public Workspace(CGRect bounds) : this(Read(bounds, AppWindows.Foreground)) { }

    Workspace((int Front, string Name, string? Bundle, List<AppWindowState> Windows, string Summary) state)
        : this(state.Front, state.Name, state.Bundle, state.Windows, state.Summary) { }

    public bool Matches(Workspace other, Step step, Desktop display) => Matches(other, step, display.DisplayBounds);

    static (int, string, string?, List<AppWindowState>, string) Read(CGRect bounds, nint front)
    {
        int pid = AppWindows.OwnerPid(front);
        string identity = front == 0 ? "" : ShellAppIndex.WindowIdentity(front, pid);
        string name = front == 0 ? "unknown" : ShellAppIndex.DisplayName(pid, identity);
        var all = AppWindows.All();
        var visible = all.Where(w => !w.Minimized && w.Bounds.Width > 0 && w.Bounds.Height > 0 && w.Bounds.Intersects(bounds))
            .Select(w => new AppWindowState(w.Pid, w.Handle, w.Bounds, w.Title)).ToList();
        var names = new Dictionary<int, string>();
        foreach (var window in all)
            if (!names.ContainsKey(window.Pid))
                names[window.Pid] = ShellAppIndex.DisplayName(window.Pid, ShellAppIndex.WindowIdentity(window.Handle, window.Pid));
        return (pid, name.Length > 0 ? name : "unknown", identity.Length > 0 ? identity : null, visible,
            Describe(name, identity.Length > 0 ? identity : null, visible, names, bounds));
    }
}

sealed partial record AppTarget
{
    // Process names of packaged apps, where the identity does not carry one.
    static readonly Dictionary<string, string> packagedProcesses = new(StringComparer.Ordinal)
    {
        ["calc.exe"] = "CalculatorApp", ["microsoft.windowsterminal_8wekyb3d8bbwe!app"] = "WindowsTerminal",
        [AppIdentity.Settings] = "SystemSettings"
    };

    /// The same target under the identity the catalog uses on this computer, with what
    /// to launch filled in. A target made from a known identity such as calc.exe becomes
    /// the installed Calculator.
    public AppTarget Canonical()
    {
        string bundle = ShellAppIndex.Canonical(Bundle);
        return this with { Bundle = bundle, Url = Url ?? ShellAppIndex.Entry(bundle)?.Url };
    }

    /// The name of the process this app runs as, the way Process.ProcessName reports it.
    public string ProcessName
    {
        get
        {
            string fallback;
            if (AppIdentity.IsShortcut(Bundle)) fallback = Name;
            else if (!AppIdentity.IsPackaged(Bundle)) fallback = AppIdentity.Stem(Bundle);
            else
            {
                string family = AppIdentity.Family(Bundle);
                fallback = packagedProcesses.GetValueOrDefault(family) ??
                    (family.EndsWith(".exe", StringComparison.Ordinal) ? family[..^4] : Name);
            }
            if (new LiveWorkspaceDriver().RunningApps(Bundle).FirstOrDefault() is not { } running) return fallback;
            string actual = Path.GetFileNameWithoutExtension(AppWindows.ProcessPath(running.Pid));
            return actual.Length == 0 || string.Equals(actual, fallback, StringComparison.OrdinalIgnoreCase) ? fallback : actual;
        }
    }

    /// Brings the app to the front of a display and returns its running process.
    public async Task<RunningAppHandle> Open(Desktop display, CancellationToken token = default)
    {
        var outcome = await OpenWithOutcome(display, token: token);
        var running = new LiveWorkspaceDriver().RunningApps(outcome.Target.Bundle);
        return running.FirstOrDefault(app => app.Pid == outcome.Handle.Pid) ?? running.FirstOrDefault(app => app.IsActive)
            ?? running.FirstOrDefault() ?? throw new UserIssue($"Couldn’t locate running instance of {Name}.");
    }

    public Task<AppLaunchOutcome> OpenWithOutcome(Desktop display, string? prompt = null, AppLaunchPolicy? policy = null,
        CancellationToken token = default) =>
        AppLaunchCoordinator.Shared.Open(Canonical(), display.DisplayBounds, prompt, policy, new LiveWorkspaceDriver(), token);

    public WindowContentState VerifyDestination(Desktop display, string? expectedTitle = null, double minimumWindowSize = 40)
    {
        var target = Canonical();
        var driver = new LiveWorkspaceDriver();
        var workspace = driver.Snapshot(display.DisplayBounds);
        var running = driver.RunningApps(target.Bundle);
        var handle = running.FirstOrDefault(app => app.IsActive) ?? running.FirstOrDefault()
            ?? new RunningAppHandle(workspace.Front, workspace.FrontBundle ?? "", workspace.FrontName,
                IsActive: false, IsHidden: false, IsFinishedLaunching: false);
        return driver.InspectContent(target, handle, workspace, minimumWindowSize, expectedTitle);
    }
}
