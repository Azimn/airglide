using System.Runtime.InteropServices;
using System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;
using UICondition = System.Windows.Automation.Condition;

namespace Airglide;

sealed partial class SelectionImport
{
    /// Loads a selection for one conversation. A selected table is drawn by that conversation's chart tool.
    public Task<string> Load(string text, ProductivityTools productivity, Tools tools, Desktop display, CancellationToken token) =>
        Load(text, productivity, async step => (await tools.Perform(step, display, token)).Message);
}

/// Reads the selected text or table of a window through UI Automation. It works while
/// Airglide has the keyboard, because the app keeps its selection when it loses focus.
sealed class FocusedSelection : SelectionSource
{
    readonly nint window;
    readonly bool ownWindows;

    /// Reads from the given window, or from the foreground window when none is given.
    public FocusedSelection(nint window = 0) => this.window = window != 0 ? window : GetForegroundWindow();

    // Airglide's own windows are never a source for the person's selection. The checks read
    // their fixture windows this way to prove the table and password paths.
    internal FocusedSelection(nint window, bool ownWindows) : this(window) => this.ownWindows = ownWindows;

    public async Task<string> SelectedText(CancellationToken token)
    {
        GetWindowThreadProcessId(window, out int owner);
        if (owner == Environment.ProcessId && !ownWindows) return SelectionImport.Verify("");
        string text;
        // UI Automation calls run on a worker thread and are abandoned when an app does not answer.
        try { text = await Task.Run(Read, token).WaitAsync(TimeSpan.FromSeconds(3), token); }
        catch (TimeoutException) { throw new UserIssue("The app did not share its selection in time. Try again."); }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException)
        {
            text = "";
        }
        return SelectionImport.Verify(text);
    }

    string Read()
    {
        if (window == 0) return "";
        uint thread = GetWindowThreadProcessId(window, out int process);
        var root = Element.FromHandle(window);

        // The control with the keyboard, or the one that had it before Airglide took over.
        var held = new List<Element>();
        if (Attempt(() => Element.FocusedElement) is Element focused && focused.Current.ProcessId == process) held.Add(focused);
        var gui = new GuiThread { Size = Marshal.SizeOf<GuiThread>() };
        if (thread != 0 && GetGUIThreadInfo(thread, ref gui) && gui.Focus != window && IsChild(window, gui.Focus) &&
            Attempt(() => Element.FromHandle(gui.Focus)) is Element control) held.Add(control);
        foreach (var start in held)
        {
            // Only a control inside this window counts, however the app nests it.
            var chain = new List<Element>();
            Element? element = start;
            for (; element != null && element != root && chain.Count < 64; element = TreeWalker.ControlViewWalker.GetParent(element))
                chain.Add(element);
            if (element != root) continue;
            foreach (var candidate in chain)
                if (Selected(candidate) is { Length: > 0 } text) return text;
        }

        // Otherwise the first text or table in the window that reports a selection.
        var selectable = new OrCondition(new PropertyCondition(Element.IsTextPatternAvailableProperty, true),
            new PropertyCondition(Element.IsSelectionPatternAvailableProperty, true));
        foreach (Element element in root.FindAll(TreeScope.Subtree, selectable))
            if (Selected(element) is { Length: > 0 } text) return text;
        return "";
    }

    static Element? Attempt(Func<Element?> find)
    {
        try { return find(); }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException) { return null; }
    }

    static string Selected(Element element)
    {
        // What is typed into a password field is never read.
        if (element.Current.IsPassword) return "";
        if (element.TryGetCurrentPattern(TextPattern.Pattern, out object text))
        {
            string joined = string.Join("\n", ((TextPattern)text).GetSelection()
                .Select(range => range.GetText(200_001)).Where(part => part.Length > 0));
            if (joined.Length > 0) return joined;
        }
        return element.TryGetCurrentPattern(SelectionPattern.Pattern, out object selection)
            ? Table(((SelectionPattern)selection).Current.GetSelection()) : "";
    }

    /// Selected cells or rows as lines of tab-separated values, in reading order.
    static string Table(Element[] items)
    {
        var cells = new List<(int Row, int Column, string Text)>();
        var lines = new List<string>();
        foreach (var item in items)
        {
            if (item.TryGetCurrentPattern(GridItemPattern.Pattern, out object grid))
            {
                var place = ((GridItemPattern)grid).Current;
                cells.Add((place.Row, place.Column, Value(item)));
                continue;
            }
            var parts = item.FindAll(TreeScope.Children, UICondition.TrueCondition).Cast<Element>()
                .Where(part => part.Current.ControlType != ControlType.HeaderItem && part.Current.ControlType != ControlType.Header)
                .Select(Value).ToArray();
            lines.Add(parts.Length > 0 ? string.Join("\t", parts) : Value(item));
        }
        lines.AddRange(cells.GroupBy(cell => cell.Row).OrderBy(row => row.Key)
            .Select(row => string.Join("\t", row.OrderBy(cell => cell.Column).Select(cell => cell.Text))));
        return string.Join("\n", lines);
    }

    static string Value(Element element) =>
        !element.Current.IsPassword && element.TryGetCurrentPattern(ValuePattern.Pattern, out object value)
            ? ((ValuePattern)value).Current.Value : element.Current.IsPassword ? "" : element.Current.Name;

    [StructLayout(LayoutKind.Sequential)]
    struct GuiThread { public int Size, Flags; public nint Active, Focus, Capture, Menu, Move, Caret; public int L, T, R, B; }
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThread info);
    [DllImport("user32")] static extern bool IsChild(nint parent, nint window);
}

#if DEBUG
static class SelectionImportChecks
{
    const string Rows = "Andrew Chen\tandrew.chen@example.test\nLeah Brooks\tleah.brooks@example.test";

    static async Task<string> Read(Window window)
    {
        window.Show();
        await Task.Delay(400);
        return await new FocusedSelection(new System.Windows.Interop.WindowInteropHelper(window).Handle, true).SelectedText(default);
    }

    [Check]
    static async Task SelectedTextIsReadFromAnotherApp()
    {
        string folder = Path.Combine(Path.GetTempPath(), "airglide-selection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "contacts.txt");
        File.WriteAllText(file, Rows.Replace("\n", "\r\n"));
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe"));
        start.ArgumentList.Add(file);
        using var notepad = Process.Start(start)!;
        try
        {
            for (int i = 0; i < 50 && !notepad.HasExited && notepad.MainWindowHandle == 0; i++)
            {
                await Task.Delay(100);
                notepad.Refresh();
            }
            if (notepad.HasExited || notepad.MainWindowHandle == 0)
            {
                Checks.Check(true, "SKIP  Notepad did not stay open as its own process on this system");
                return;
            }
            nint window = notepad.MainWindowHandle;
            // Select everything the way a person would, without sending any input.
            bool selected = await Task.Run(() =>
            {
                var editor = Element.FromHandle(window).FindFirst(TreeScope.Subtree,
                    new PropertyCondition(Element.IsTextPatternAvailableProperty, true));
                if (editor == null || !editor.TryGetCurrentPattern(TextPattern.Pattern, out object text)) return false;
                ((TextPattern)text).DocumentRange.Select();
                return true;
            }).WaitAsync(TimeSpan.FromSeconds(5));
            if (!selected)
            {
                Checks.Check(true, "SKIP  Notepad does not expose its text on this system");
                return;
            }
            string selection = (await new FocusedSelection(window).SelectedText(default)).ReplaceLineEndings("\n");
            Checks.Check(selection == Rows, "Selected text is read from another app" + (selection == Rows ? "" : ": " + selection));
            var tools = new ProductivityTools(folder);
            string reply = await SelectionImport.From("use selected contacts")!.Load(selection, tools, _ => Task.FromResult(""));
            Checks.Check(reply == "Loaded 2 local rows for this task." && tools.Contacts[1].Email == "leah.brooks@example.test",
                "Contacts selected in another app become local contacts");

            await Task.Run(() =>
            {
                var editor = Element.FromHandle(window).FindFirst(TreeScope.Subtree,
                    new PropertyCondition(Element.IsTextPatternAvailableProperty, true));
                var caret = ((TextPattern)editor.GetCurrentPattern(TextPattern.Pattern)).DocumentRange;
                caret.MoveEndpointByRange(System.Windows.Automation.Text.TextPatternRangeEndpoint.End, caret,
                    System.Windows.Automation.Text.TextPatternRangeEndpoint.Start);
                caret.Select();
            }).WaitAsync(TimeSpan.FromSeconds(5));
            string empty = "";
            try { await new FocusedSelection(window).SelectedText(default); }
            catch (UserIssue issue) { empty = issue.Message; }
            Checks.Check(empty == "Select between 1 and 200,000 characters in an editable document.", "An empty selection is refused");
        }
        finally
        {
            try { if (!notepad.HasExited) { notepad.Kill(); await notepad.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); } }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException) { }
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [Check]
    static async Task AirglideWindowsAreNotASelectionSource()
    {
        var box = new TextBox { Text = Rows, AcceptsReturn = true, AcceptsTab = true };
        var window = new Window { Content = box, Width = 420, Height = 200, Topmost = true, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        try
        {
            box.SelectAll();
            window.Show();
            await Task.Delay(200);
            string refused = "";
            try { await new FocusedSelection(new System.Windows.Interop.WindowInteropHelper(window).Handle).SelectedText(default); }
            catch (UserIssue issue) { refused = issue.Message; }
            Checks.Check(refused == "Select between 1 and 200,000 characters in an editable document.",
                "Text selected in Airglide itself is not taken as the selection");
        }
        finally { window.Close(); }
    }

    [Check]
    static async Task SelectedTableRowsAreReadAsTabSeparatedText()
    {
        var grid = new DataGrid { AutoGenerateColumns = true, IsReadOnly = true, CanUserAddRows = false,
            ItemsSource = new[] { new { Name = "Andrew Chen", Email = "andrew.chen@example.test" },
                new { Name = "Leah Brooks", Email = "leah.brooks@example.test" } } };
        var window = new Window { Content = grid, Width = 460, Height = 220, Topmost = true, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        try
        {
            window.Show();
            await Task.Delay(300);
            grid.SelectAll();
            string selection = await Read(window);
            Checks.Check(selection == Rows, "Selected table rows are read as tab-separated text" + (selection == Rows ? "" : ": " + selection));
        }
        finally { window.Close(); }
    }

    [Check]
    static async Task PasswordsAreNeverReadAsASelection()
    {
        var secret = new PasswordBox { Password = "fixture-secret" };
        var window = new Window { Content = secret, Width = 320, Height = 120, Topmost = true, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        try
        {
            secret.SelectAll();
            string refused = "";
            try { await Read(window); }
            catch (UserIssue issue) { refused = issue.Message; }
            Checks.Check(refused.StartsWith("Select between 1 and 200,000"), "A password field never yields a selection");
        }
        finally { window.Close(); }
    }
}
#endif
