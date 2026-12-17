#if DEBUG
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Airglide;

/// Charts made from a table selected in another app, on a real desktop.
static class ChartChecks
{
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string cls, string? title);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint SendMessageW(nint window, int message, nint wide, string text);
    [DllImport("user32")] static extern nint SendMessageW(nint window, int message, nint wide, nint low);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    const int WM_SETTEXT = 0x000C, EM_SETSEL = 0x00B1;

    static List<Window> Charts() =>
        Application.Current.Windows.Cast<Window>().Where(window => Equals(window.Tag, Tools.Content) && window.Content is Image).ToList();

    // Where the review is aimed now, so a failed check says what moved.
    static string Aim(Bar bar)
    {
        var state = new Workspace(bar.Display);
        return $"{state.FrontName} {state.Front} {state.Windows.FirstOrDefault(window => window.Pid == state.Front)?.Id} " +
            $"in front {GetForegroundWindow()}";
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

    // The chart in its window has one bar of the palette's colour for each row of the table.
    static bool ShowsBars(Tools tools, int count) => tools.LastChart is { } chart && tools.LastImage is { } image &&
        new ChartArt(chart).Bars() is var bars && bars.Count == count &&
        bars.Select((bar, i) => VisualChecks.Shows(image, new(bar.MidX, bar.MidY), ChartArt.Colors[i])).All(shown => shown);

    [Check]
    static async Task ASelectedTableInNotepadBecomesAChart()
    {
        var started = new List<Process>();
        var bar = new Bar(new());
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "airglide-table-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        string? output = Tools.OutputFolder;
        Tools.OutputFolder = folder;
        try
        {
            if (await ActionExecutionChecks.OpenNotepad(started) is not var (_, window))
            {
                Checks.Skip("No classic Notepad opened a window in front");
                return;
            }
            var session = bar.Session;
            bar.Display.Screen = Forms.Screen.FromHandle(window).Bounds;
            nint field = FindWindowExW(window, 0, "Edit", null);
            SendMessageW(field, WM_SETTEXT, 0, "Status\tCount\r\nLive\t2\r\nFixture\t44\r\nPartial\t20");
            SendMessageW(field, EM_SETSEL, 0, -1);

            // Typed: the person clicks the mark, so the bar has the keyboard, and asks.
            bar.Open();
            await Checks.Until(() => bar.IsActive);
            bar.Submit("Chart selected table");
            await Checks.Until(() => session.Pending != null || !session.Running, 15000);
            string asked = Aim(bar);
            Checks.Check(session.Pending?.Message == "Read the selected text and use it locally · Chart selected table",
                "Charting a selected table asks once before the selection is used (" + (session.Pending?.Message ?? session.Status) + ")");
            session.Approve();
            await Checks.Until(() => !session.Running, 15000);
            await Task.Delay(200);
            var tools = session.Current.Tools;
            Checks.Check(session.Reply?.Text == "Opened Count in Airglide" && Charts().Count == 1 && Charts()[0].Title == "Count" &&
                tools.LastChart is { Action: "bar" } chart && chart.Labels.SequenceEqual(new[] { "Live", "Fixture", "Partial" }) &&
                chart.Values.SequenceEqual(new[] { 2d, 44, 20 }) && ShowsBars(tools, 3),
                $"A table selected in Notepad becomes a bar chart in its own window once allowed ({session.Reply?.Text ?? session.Status} · asked at {asked} · now {Aim(bar)})");

            // Spoken while Notepad is in front: clicking Allow once gives the bar the keyboard.
            foreach (var view in Charts()) view.Close();
            SendMessageW(field, WM_SETTEXT, 0, "Live, 2\r\nFixture, 44\r\nPartial, 20\r\nReference, 3\r\nBlocked, 1");
            SendMessageW(field, EM_SETSEL, 0, -1);
            SetForegroundWindow(window);
            await Checks.Until(() => GetForegroundWindow() == window);
            await Task.Delay(300);
            bar.Submit("Chart selected table.", true);
            await Checks.Until(() => session.Pending != null || !session.Running, 15000);
            asked = Aim(bar);
            await Checks.Until(() => Find(bar, "Allow once") != null);
            // The review grows out of the bar. It is clicked where it rests.
            await Task.Delay(1000);
            var allow = Find(bar, "Allow once");
            if (allow == null)
            {
                Checks.Check(false, "The review shows Allow once on the bar (" + session.Status + ")");
                return;
            }
            var centre = allow.PointToScreen(new Point(allow.ActualWidth / 2, allow.ActualHeight / 2));
            new LiveDesktopDriver().PostMouseClick(new CGPoint(centre.X, centre.Y), PointerButton.Left, 1, KeyModifiers.None);
            await Checks.Until(() => !session.Running, 15000);
            await Task.Delay(200);
            string clicked = $"clicked {centre.X:0},{centre.Y:0}{(session.Pending != null ? ", still asking" : "")}";
            Checks.Check(session.Reply?.Text == "Opened Selected table in Airglide" && Charts().Count == 1 && ShowsBars(tools, 5) &&
                tools.LastChart!.Values.SequenceEqual(new[] { 2d, 44, 20, 3, 1 }),
                $"A spoken request is charted after a click on Allow once ({session.Reply?.Text ?? session.Status} · asked at {asked} · {clicked} · now {Aim(bar)})");

            // A selection without numbers says so and opens nothing.
            foreach (var view in Charts()) view.Close();
            SendMessageW(field, WM_SETTEXT, 0, "Live\r\nFixture");
            SendMessageW(field, EM_SETSEL, 0, -1);
            SetForegroundWindow(window);
            await Checks.Until(() => GetForegroundWindow() == window);
            bar.Submit("Chart selected table");
            await Checks.Until(() => session.Pending != null || !session.Running, 15000);
            if (session.Pending != null) session.Approve();
            await Checks.Until(() => !session.Running, 15000);
            Checks.Check(session.Status == ChartText.NoNumbers && Charts().Count == 0,
                "A selection without numbers says so and draws nothing (" + session.Status + ")");
        }
        finally
        {
            foreach (var view in Charts()) view.Close();
            bar.Dispose();
            ActionExecutionChecks.CloseNotepads(started);
            Tools.OutputFolder = output;
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}
#endif
