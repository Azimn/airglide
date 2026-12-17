#if DEBUG
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Input;

namespace Airglide;

/// Requests spoken, heard from a recording or typed into the bar, allowed with a real click on Allow once or with
/// Alt+A from the keyboard, reach the window that was in front when they were made and no other.
static class FocusChecks
{
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string cls, string? title);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint SendMessageW(nint window, int message, nint wide, string text);
    [DllImport("user32")] static extern nint SendMessageW(nint window, int message, nint wide, nint low);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint window, StringBuilder text, int count);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint window, StringBuilder text, int count);
    [DllImport("user32")] static extern int GetSystemMetrics(int index);
    [DllImport("user32")] static extern uint SendInput(uint count, Injection[] inputs, int size);
    const int WM_SETTEXT = 0x000C, EM_GETSEL = 0x00B0, EM_SETSEL = 0x00B1;

    // One INPUT for SendInput, 40 bytes on 64-bit Windows. Nothing marks it as Airglide's own, as for the person's hands.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Injection
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(8)] public int Dx;
        [FieldOffset(12)] public int Dy;
        [FieldOffset(20)] public uint MouseFlags;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint KeyFlags;
    }

    static void Send(params Injection[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Injection>());

    // A click of the left button at a point on the screen, as from a mouse.
    static void Click(Point at)
    {
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77), width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        Send(new Injection { Type = 0, Dx = (int)Math.Ceiling((at.X - left) * 65536.0 / width), Dy = (int)Math.Ceiling((at.Y - top) * 65536.0 / height),
            MouseFlags = 0x0001 | 0x4000 | 0x8000 });
        Send(new Injection { Type = 0, MouseFlags = 0x0002 }, new Injection { Type = 0, MouseFlags = 0x0004 });
    }

    // A chord such as Alt+A, as from a keyboard.
    static void Chord(params ushort[] keys) =>
        Send(keys.Select(key => new Injection { Type = 1, Key = key }).Concat(keys.Reverse().Select(key => new Injection { Type = 1, Key = key, KeyFlags = 2 })).ToArray());

    // Text typed character by character, then Enter, as from a keyboard.
    static void Type(string text)
    {
        foreach (char unit in text)
            Send(new Injection { Type = 1, Scan = unit, KeyFlags = 4 }, new Injection { Type = 1, Scan = unit, KeyFlags = 4 | 2 });
        Chord(0x0D);
    }

    static string Describe(nint window)
    {
        if (window == 0) return "none";
        GetWindowThreadProcessId(window, out int pid);
        var kind = new StringBuilder(64);
        GetClassNameW(window, kind, kind.Capacity);
        var title = new StringBuilder(64);
        GetWindowTextW(window, title, title.Capacity);
        string name = title.Length > 20 ? title.ToString()[..20] : title.ToString();
        return (pid == Environment.ProcessId ? "Airglide" : "pid " + pid) + " " + kind + " “" + name + "”";
    }

    // Every change of the window in front while a request runs, in milliseconds from its start.
    sealed class Timeline : IDisposable
    {
        readonly List<string> seen = new();
        readonly Thread thread;
        volatile bool done;
        public Timeline()
        {
            var clock = Stopwatch.StartNew();
            thread = new Thread(() =>
            {
                nint last = -1;
                while (!done)
                {
                    nint now = GetForegroundWindow();
                    if (now != last)
                    {
                        lock (seen) seen.Add(clock.ElapsedMilliseconds + "ms " + Describe(now));
                        last = now;
                    }
                    Thread.Sleep(1);
                }
            }) { IsBackground = true, Name = "Foreground timeline" };
            thread.Start();
        }
        public override string ToString() { lock (seen) return string.Join(" > ", seen); }
        public void Dispose() { done = true; thread.Join(500); }
    }

    static Button? Find(DependencyObject parent, string name)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button button && AutomationProperties.GetName(button) == name && button.IsVisible) return button;
            if (Find(child, name) is { } found) return found;
        }
        return null;
    }

    enum Ask { Spoken, Typed, Heard }
    enum Allow { Click, Keys, None }

    static nint Field(nint window) => FindWindowExW(window, 0, "Edit", null);

    static (int Start, int End) Selection(nint window)
    {
        long packed = SendMessageW(Field(window), EM_GETSEL, 0, 0);
        return ((int)(packed & 0xFFFF), (int)((packed >> 16) & 0xFFFF));
    }

    static string Title(nint window)
    {
        var text = new StringBuilder(256);
        GetWindowTextW(window, text, text.Capacity);
        return text.ToString();
    }

    static async Task Front(nint window)
    {
        SetForegroundWindow(window);
        await Checks.Until(() => GetForegroundWindow() == window);
        await Task.Delay(300);
    }

    // Makes one request the way a person does, allows it the way given and says what happened. Ok when the target
    // changed as asked and the window behind did not.
    static async Task<(bool Ok, string Line)> Request(Bar bar, Session session, Ask ask, string words, Allow allow,
        Func<bool> reached, Func<string> seen, Func<bool> untouched)
    {
        using var timeline = new Timeline();
        var clock = Stopwatch.StartNew();
        if (ask == Ask.Typed)
        {
            // The person clicks the mark, so the bar takes the keyboard, then types the request and presses Enter.
            bar.Open();
            await Checks.Until(() => bar.IsActive && Keyboard.FocusedElement is TextBox);
            await Task.Delay(200);
            Type(words);
        }
        else if (ask == Ask.Spoken) bar.Submit(words, true);
        await Checks.Until(() => session.Pending != null || session.Running, ask == Ask.Heard ? 30000 : 3000);
        await Checks.Until(() => session.Pending != null || !session.Running, 15000);
        string asked = session.Pending?.Message ?? "no review";
        string approval = "";
        if (session.Pending != null)
        {
            await Checks.Until(() => bar.Team.Exists(agent => agent.Asking && Find(agent, "Allow once") != null));
            // The review grows out of the bar, and a person reads it first.
            await Task.Delay(900);
            if (allow == Allow.Click)
            {
                var asking = bar.Team.Find(agent => agent.Asking);
                if (asking == null || Find(asking, "Allow once") is not { } button) approval = "no Allow once on a bar";
                else
                {
                    var centre = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                    Click(centre);
                    approval = $"clicked Allow once at {centre.X:0},{centre.Y:0}";
                }
            }
            else if (allow == Allow.Keys)
            {
                Chord(0x12, 0x41);
                approval = "pressed Alt+A";
            }
            else approval = "asked though none was expected";
            await Checks.Until(() => session.Pending == null, 4000);
            if (session.Pending != null)
            {
                approval += ", still asking";
                session.DenyReview();
            }
        }
        else if (allow != Allow.None) approval = "no review to allow";
        await Checks.Until(() => !session.Running, 15000);
        bool ok = await Checks.Until(reached, 2000) && untouched() && session.Current.Error == null;
        string line = $"{(ok ? "OK " : "BAD")} {ask} “{words}” · {asked} · {approval} · " +
            $"{session.Reply?.Text ?? session.Status} · {seen()} · {clock.ElapsedMilliseconds} ms · front: {timeline}";
        return (ok, line);
    }

    [Check(Order = -1)]
    static async Task RequestsReachTheWindowThatWasInFrontAfterAllowOnce()
    {
        var started = new List<Process>();
        var lines = new List<string>();
        bool all = true;
        nint front = GetForegroundWindow();
        Bar? bar = null;
        Process? edge = null;
        string profile = Path.Combine(Path.GetTempPath(), "airglide-focus-" + Guid.NewGuid().ToString("N"));
        string? recording = null;
        IDisposable? watch = null;
        try
        {
            // A second Notepad sits right behind the one the requests are for, so input that goes to the wrong window shows.
            if (await ActionExecutionChecks.OpenNotepad(started) is not var (_, behind))
            {
                Checks.Skip("No classic Notepad opened a window in front");
                return;
            }
            SendMessageW(Field(behind), WM_SETTEXT, 0, "behind");
            if (await ActionExecutionChecks.OpenNotepad(started) is not var (_, notepad))
            {
                Checks.Skip("Notepad did not open a second window in front");
                return;
            }
            bool Untouched() => ActionExecutionChecks.NotepadText(behind) == "behind";
            string Text() => ActionExecutionChecks.NotepadText(notepad).Replace("\r\n", "⏎");
            void Reset(string text, int start, int end)
            {
                SendMessageW(Field(notepad), WM_SETTEXT, 0, text);
                SendMessageW(Field(notepad), EM_SETSEL, start, end);
            }
            bar = new Bar(new());
            bar.Open(expand: false);
            await Checks.Until(() => bar.IsActive);
            bar.Display.Screen = Forms.Screen.FromHandle(notepad).Bounds;
            var session = bar.Session;
            // The person's own mouse and keyboard are watched as in the running app, so desktop work yields to them.
            watch = HumanInput.Attach(Desktop.Takeover, _ => { });
            async Task Run(Ask ask, string words, Allow allow, Func<bool> reached, Func<string>? seen = null, nint target = 0)
            {
                if (ask != Ask.Typed) await Front(target == 0 ? notepad : target);
                var (ok, line) = await Request(bar, session, ask, words, allow, reached, seen ?? Text, Untouched);
                all &= ok;
                lines.Add(line);
            }

            Reset("", 0, 0);
            await Run(Ask.Spoken, "Type hello world.", Allow.Click, () => Text().StartsWith("hello world"));
            Reset("one", 3, 3);
            await Run(Ask.Spoken, "Press enter.", Allow.Click, () => Text() == "one⏎");
            for (int attempt = 0; attempt < 5; attempt++)
                try { Clipboard.SetText("pasted"); break; }
                catch (COMException) { await Task.Delay(100); }
            Reset("", 0, 0);
            await Run(Ask.Spoken, "Paste.", Allow.Click, () => Text() == "pasted");
            await Run(Ask.Spoken, "Undo.", Allow.Click, () => Text() == "");
            Reset("all of it", 0, 0);
            await Run(Ask.Spoken, "Select all.", Allow.None, () => Selection(notepad) == (0, 9));
            Reset("two", 3, 3);
            await Run(Ask.Spoken, "Press enter.", Allow.Keys, () => Text() == "two⏎");
            await Front(notepad);
            Reset("", 0, 0);
            await Run(Ask.Typed, "type hello world", Allow.Click, () => Text() == "hello world");
            await Front(notepad);
            Reset("three", 5, 5);
            await Run(Ask.Typed, "press enter", Allow.Keys, () => Text() == "three⏎");
            await Front(notepad);
            Reset("typed all", 0, 0);
            await Run(Ask.Typed, "select all", Allow.None, () => Selection(notepad) == (0, 9));

            // Edge with a profile of its own and two tabs.
            string edgePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe");
            if (!File.Exists(edgePath)) lines.Add("SKIP Microsoft Edge is not installed here");
            else
            {
                Directory.CreateDirectory(profile);
                string first = Path.Combine(profile, "first.html"), second = Path.Combine(profile, "second.html");
                File.WriteAllText(first, "<title>First page</title><p>First page</p>");
                File.WriteAllText(second, "<title>Second page</title><p>Second page</p>");
                var info = new ProcessStartInfo(edgePath) { UseShellExecute = false };
                foreach (var part in new[] { "--user-data-dir=" + Path.Combine(profile, "data"), "--no-first-run", "--no-default-browser-check",
                             "--disable-features=msEdgeWelcomePage", "--new-window", new Uri(first).AbsoluteUri, new Uri(second).AbsoluteUri })
                    info.ArgumentList.Add(part);
                edge = Process.Start(info);
                nint window = 0;
                if (edge == null || !await Checks.Until(() =>
                    {
                        edge.Refresh();
                        window = edge.HasExited ? 0 : edge.MainWindowHandle;
                        return window != 0 && Title(window) is var shown && (shown.StartsWith("First page") || shown.StartsWith("Second page"));
                    }, 20000)) lines.Add("SKIP No Microsoft Edge window opened here with its two tabs: " + (window == 0 ? "none" : Title(window)));
                else
                {
                    await Task.Delay(1500);
                    string Shown() => Title(window);
                    // Closing the tab in front shows the other one.
                    string other = Shown().StartsWith("Second page") ? "First page" : "Second page";
                    await Run(Ask.Spoken, "Close this tab.", Allow.Click, () => Shown().StartsWith(other), Shown, window);
                    await Run(Ask.Spoken, "Open a new tab.", Allow.None, () => !Shown().StartsWith(other), Shown, window);
                    await Run(Ask.Spoken, "Close this tab.", Allow.Keys, () => Shown().StartsWith(other), Shown, window);
                }
            }

            // Words a recording says, heard by the Windows recognizer in the bar's own session.
            if (!Speech.IsAvailable) lines.Add("SKIP No Windows speech recognizer is installed here");
            else if ((recording = VoiceChecks.Say("Type hello world.")) == null) lines.Add("SKIP Windows has no voice to read a recording here");
            else
            {
                bar.Dispose();
                bar.Hide();
                Bar.Hearing = sounds => new Speech(sounds, new WindowsSpeechBackend(recording));
                try { bar = new Bar(new()); }
                finally { Bar.Hearing = null; }
                bar.Open(expand: false);
                await Checks.Until(() => bar.IsActive);
                bar.Display.Screen = Forms.Screen.FromHandle(notepad).Bounds;
                session = bar.Session;
                watch.Dispose();
                watch = HumanInput.Attach(Desktop.Takeover, _ => { });
                Reset("", 0, 0);
                await Front(notepad);
                session.ToggleMic();
                var (ok, line) = await Request(bar, session, Ask.Heard, "Type hello world.", Allow.Click,
                    () => Text().StartsWith("hello world", StringComparison.OrdinalIgnoreCase), Text, Untouched);
                if (session.Listening) session.ToggleMic();
                if (!ok && session.Current.Title is { } heard && FocusedEdit.Parse(heard) == null)
                    lines.Add("SKIP The recognizer heard “" + heard + "”, not a request to type: " + line);
                else
                {
                    all &= ok;
                    lines.Add(line);
                }
            }
        }
        finally
        {
            string folder = Path.Combine(Environment.CurrentDirectory, "artifacts");
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder, "focus-after-review.txt"), lines);
            watch?.Dispose();
            if (bar != null)
            {
                bar.Dispose();
                bar.Hide();
            }
            ActionExecutionChecks.CloseNotepads(started);
            try { if (edge is { HasExited: false }) edge.Kill(true); } catch (InvalidOperationException) { }
            edge?.Dispose();
            try { await Task.Delay(500); Directory.Delete(profile, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (recording != null) File.Delete(recording);
            if (front != 0) SetForegroundWindow(front);
        }
        Checks.Check(all, "Requests reach the window that was in front once allowed with a click on Allow once or with Alt+A:\n  " +
            string.Join("\n  ", lines));
    }
}
#endif
