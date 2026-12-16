using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Airglide;

sealed partial record FocusedEdit
{
    /// The editable selection of the control that has the keyboard focus, read through
    /// UI Automation. Classic edit controls are read and changed with their own messages,
    /// which replace exactly the selection and keep the control's undo.
    public sealed class Selection
    {
        public AutomationElement Field { get; }
        public string Value { get; }
        public (int Location, int Length) Range { get; }
        /// How the text gets in: the edit control itself, the field's value, or reviewed typing.
        public string Route { get; }
        readonly nint edit;

        const int WM_GETTEXT = 0x000D, WM_GETTEXTLENGTH = 0x000E, EM_GETSEL = 0x00B0, EM_REPLACESEL = 0x00C2;
        const int GWL_STYLE = -16, ES_PASSWORD = 0x0020, ES_READONLY = 0x0800, SMTO_ABORTIFHUNG = 0x0002;
        [DllImport("user32.dll")] static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder name, int count);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint window, int index);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
        static extern nint SendMessageTimeout(nint window, int message, nint w, nint l, int flags, int milliseconds, out nint result);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
        static extern nint SendMessageTimeout(nint window, int message, nint w, StringBuilder l, int flags, int milliseconds, out nint result);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
        static extern nint SendMessageTimeout(nint window, int message, nint w, string l, int flags, int milliseconds, out nint result);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
        static extern nint SendMessageTimeout(nint window, int message, out int w, out int l, int flags, int milliseconds, out nint result);

        static UserIssue Issue => new("Place the caret in an editable document or text field, then try again.");
        static UserIssue Uncertain => new("Couldn’t verify the edit. Check the document before retrying.");

        /// The process that owns the window in front.
        public static int FrontProcess()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out int process);
            return process;
        }

        static string Normal(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

        public Selection(int pid)
        {
            // The keyboard belongs to the app in front. Airglide never edits its own windows, and UI Automation
            // must not be turned on the process it runs in.
            if (pid == Environment.ProcessId || FrontProcess() != pid) throw Issue;
            try
            {
                var item = AutomationElement.FocusedElement;
                if (item == null) throw Issue;
                var now = item.Current;
                if (now.ProcessId != pid || !now.IsEnabled || now.IsPassword ||
                    now.ControlType != ControlType.Edit && now.ControlType != ControlType.Document) throw Issue;
                Field = item;
                nint window = now.NativeWindowHandle;
                if (window != 0 && Classic(window))
                {
                    long style = GetWindowLongPtr(window, GWL_STYLE);
                    if ((style & (ES_READONLY | ES_PASSWORD)) != 0) throw Issue;
                    edit = window;
                    Value = EditText(window);
                    Range = EditSelection(window, Value.Length);
                    Route = "edit control";
                }
                else
                {
                    if (!item.TryGetCurrentPattern(TextPattern.Pattern, out object found) || found is not TextPattern text) throw Issue;
                    var selected = text.GetSelection();
                    if (selected.Length != 1) throw Issue;
                    var document = text.DocumentRange;
                    Value = document.GetText(-1);
                    var before = document.Clone();
                    before.MoveEndpointByRange(TextPatternRangeEndpoint.End, selected[0], TextPatternRangeEndpoint.Start);
                    Range = (before.GetText(-1).Length, selected[0].GetText(-1).Length);
                    bool settable = item.TryGetCurrentPattern(ValuePattern.Pattern, out object value) &&
                        value is ValuePattern { Current.IsReadOnly: false };
                    if (!settable && selected[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute) is true) throw Issue;
                    Route = settable ? "value" : "typing";
                }
                if (!Fits(Value, Range.Location, Range.Length)) throw Issue;
            }
            catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException
                or TimeoutException or ArgumentException or UnauthorizedAccessException)
            {
                throw Issue;
            }
        }

        static bool Classic(nint window)
        {
            var name = new StringBuilder(128);
            GetClassName(window, name, name.Capacity);
            string kind = name.ToString();
            return kind.Equals("Edit", StringComparison.OrdinalIgnoreCase) || kind.Contains(".EDIT.", StringComparison.OrdinalIgnoreCase);
        }

        static string EditText(nint window)
        {
            if (SendMessageTimeout(window, WM_GETTEXTLENGTH, 0, 0, SMTO_ABORTIFHUNG, 1000, out nint length) == 0) throw Issue;
            var text = new StringBuilder((int)length + 2);
            if (SendMessageTimeout(window, WM_GETTEXT, text.Capacity, text, SMTO_ABORTIFHUNG, 1000, out _) == 0) throw Issue;
            return text.ToString();
        }

        static (int, int) EditSelection(nint window, int length)
        {
            int start, end;
            if (length < 0xFFFF)
            {
                // Short text fits in the answer itself, which needs no memory in the other process.
                if (SendMessageTimeout(window, EM_GETSEL, 0, 0, SMTO_ABORTIFHUNG, 1000, out nint packed) == 0) throw Issue;
                start = (int)(packed & 0xFFFF);
                end = (int)((packed >> 16) & 0xFFFF);
            }
            else if (SendMessageTimeout(window, EM_GETSEL, out start, out end, SMTO_ABORTIFHUNG, 1000, out _) == 0) throw Issue;
            return (Math.Min(start, end), Math.Abs(end - start));
        }

        public void Verify(int pid)
        {
            var current = new Selection(pid);
            bool same;
            try { same = Automation.Compare(Field, current.Field); }
            catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException) { same = false; }
            if (FrontProcess() != pid || !same || edit != current.edit || Range != current.Range ||
                !string.Equals(Value, current.Value, StringComparison.Ordinal))
                throw new UserIssue("The selection changed. Check the document and try again.");
        }

        /// Replaces the selection with the text and proves the field now holds the expected value.
        /// A field that only takes typed input uses `type`, the reviewed typing of the input lane.
        public async Task Insert(string text, int pid, Func<string, CancellationToken, Task>? type = null, CancellationToken token = default)
        {
            await Task.Run(() => Verify(pid), token);
            string expected = Replacing(Value, Range.Location, Range.Length, text);
            token.ThrowIfCancellationRequested();
            if (Route == "typing")
            {
                if (type == null) throw new UserIssue("This field only takes typed text. Allow actions, then try again.");
                await type(text, token);
            }
            else
            {
                bool sent = await Task.Run(() => Place(text, expected), token);
                if (!sent) throw Uncertain;
            }
            for (int i = 0; i < 10; i++)
            {
                token.ThrowIfCancellationRequested();
                string? now = await Task.Run(Read, token);
                if (now != null && Normal(now) == Normal(expected)) return;
                await Task.Delay(50, token);
            }
            throw Uncertain;
        }

        bool Place(string text, string expected)
        {
            try
            {
                if (edit != 0) return SendMessageTimeout(edit, EM_REPLACESEL, 1, text, SMTO_ABORTIFHUNG, 2000, out _) != 0;
                if (!Field.TryGetCurrentPattern(ValuePattern.Pattern, out object value)) return false;
                ((ValuePattern)value).SetValue(expected);
                // Leave the caret after the new text, where typing would have left it.
                if (Field.TryGetCurrentPattern(TextPattern.Pattern, out object found) && found is TextPattern pattern)
                {
                    var caret = pattern.DocumentRange.Clone();
                    caret.MoveEndpointByRange(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.Start);
                    caret.Move(TextUnit.Character, Range.Location + text.Length);
                    caret.Select();
                }
                return true;
            }
            catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException
                or ElementNotEnabledException or ArgumentException)
            {
                return false;
            }
        }

        string? Read()
        {
            try
            {
                if (edit != 0) return EditText(edit);
                if (Field.TryGetCurrentPattern(TextPattern.Pattern, out object found) && found is TextPattern text)
                    return text.DocumentRange.GetText(-1);
                return Field.TryGetCurrentPattern(ValuePattern.Pattern, out object value) ? ((ValuePattern)value).Current.Value : null;
            }
            catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException or UserIssue)
            {
                return null;
            }
        }
    }
}

#if DEBUG
static class FocusedEditChecks
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowEx(nint parent, nint after, string kind, string? title);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    static extern nint SendMessageTimeout(nint window, int message, nint w, nint l, int flags, int milliseconds, out nint result);
    const int EM_SETSEL = 0x00B1, EM_SETREADONLY = 0x00CF;

    static void Send(nint window, int message, nint w, nint l) => SendMessageTimeout(window, message, w, l, 2, 2000, out _);

    // Starts another app and waits until its window holds the keyboard. Nothing when this desktop will not allow it.
    static async Task<(Process? App, nint Window)> Front(ProcessStartInfo info)
    {
        Process? app = null;
        try
        {
            app = Process.Start(info);
            if (app == null) return (null, 0);
            nint window = 0;
            for (int i = 0; i < 100 && window == 0 && !app.HasExited; i++)
            {
                await Task.Delay(100);
                app.Refresh();
                window = app.MainWindowHandle;
            }
            for (int i = 0; i < 30 && window != 0 && FocusedEdit.Selection.FrontProcess() != app.Id; i++)
            {
                SetForegroundWindow(window);
                await Task.Delay(100);
            }
            if (window != 0 && FocusedEdit.Selection.FrontProcess() == app.Id) return (app, window);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
        Quit(app);
        return (null, 0);
    }

    static void Quit(Process? app)
    {
        if (app == null) return;
        try
        {
            if (!app.HasExited) app.Kill(true);
            app.WaitForExit(3000);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        app.Dispose();
    }

    static Task<FocusedEdit.Selection> Read(int pid) => Task.Run(() => new FocusedEdit.Selection(pid)).WaitAsync(TimeSpan.FromSeconds(15));

    static async Task<string> Refused(Func<Task> work)
    {
        try { await work().WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (UserIssue issue) { return issue.Message; }
        return "";
    }

    [Check]
    static async Task TypingReplacesTheSelectionInAnotherApp()
    {
        Checks.Check(await Refused(() => Read(Environment.ProcessId)) == "Place the caret in an editable document or text field, then try again.",
            "Airglide never offers its own windows for typing");
        var (app, window) = await Front(new ProcessStartInfo("notepad.exe") { UseShellExecute = false });
        if (app == null)
        {
            Checks.Check(true, "SKIP  Notepad did not take the keyboard on this desktop, so typing into another app's edit control is not checked");
            return;
        }
        try
        {
            int pid = app.Id;
            var empty = await Read(pid);
            nint field = FindWindowEx(window, 0, "Edit", null);
            if (empty.Route != "edit control" || field == 0)
            {
                Checks.Check(true, $"SKIP  This Notepad has no classic edit control (it takes text by {empty.Route}), so the edit control is not checked");
                return;
            }
            await empty.Insert("Dear team, hello there.", pid).WaitAsync(TimeSpan.FromSeconds(15));
            Send(field, EM_SETSEL, 11, 16);
            var selection = await Read(pid);
            var edit = FocusedEdit.Parse("Type “goodbye”")!;
            Checks.Check(selection is { Value: "Dear team, hello there.", Range: (11, 5) } &&
                edit.Review(selection.Range.Length, "Notepad") == "Replace selection with “goodbye” in Notepad",
                "Text placed at the caret of another app is read back with its selection for review");
            await selection.Insert(edit.Text, pid).WaitAsync(TimeSpan.FromSeconds(15));
            var after = await Read(pid);
            Checks.Check(after is { Value: "Dear team, goodbye there.", Range: (18, 0) }, "Only the reviewed selection is replaced");

            Send(field, EM_SETSEL, 0, 4);
            string moved = await Refused(() => after.Insert("old ", pid));
            Checks.Check(moved == "The selection changed. Check the document and try again." &&
                (await Read(pid)).Value == "Dear team, goodbye there.", "A selection that moved after review is refused and nothing is typed");

            Send(field, EM_SETREADONLY, 1, 0);
            Checks.Check((await Refused(() => Read(pid))).StartsWith("Place the caret"), "A read-only field is not offered for typing");
        }
        finally { Quit(app); }
    }

    [Check]
    static async Task TypingSetsTheValueOfAnAutomationTextField()
    {
        // A text field with no edit control behind it, in a process of its own.
        const string script = """
            Add-Type -AssemblyName PresentationFramework
            $t = New-Object Windows.Controls.TextBox
            $t.Text = 'Meet at noon'; $t.FontSize = 16; $t.Margin = 12
            $w = New-Object Windows.Window
            $w.Title = 'Airglide field check'; $w.Width = 420; $w.Height = 140; $w.Content = $t
            $w.Add_ContentRendered({ $w.Activate(); $t.Focus(); $t.Select(8, 4) })
            $w.ShowDialog() | Out-Null
            """;
        var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) } };
        var (app, _) = await Front(info);
        if (app == null)
        {
            Checks.Check(true, "SKIP  A text field in another process did not take the keyboard here, so typing through UI Automation is not checked");
            return;
        }
        try
        {
            int pid = app.Id;
            FocusedEdit.Selection? selection = null;
            string problem = "";
            for (int i = 0; i < 30 && selection?.Range != (8, 4); i++)
            {
                try { selection = await Read(pid); }
                catch (UserIssue issue) { problem = issue.Message; }
                if (selection?.Range != (8, 4)) await Task.Delay(100);
            }
            if (selection == null)
            {
                Checks.Check(true, "SKIP  UI Automation did not expose the focused text field here: " + problem);
                return;
            }
            Checks.Check(selection is { Value: "Meet at noon", Range: (8, 4), Route: "value" },
                "A text field without a classic edit control is read through UI Automation");
            await selection.Insert("three", pid).WaitAsync(TimeSpan.FromSeconds(15));
            Checks.Check((await Read(pid)).Value == "Meet at three", "Its selection is replaced through the value pattern and verified");
        }
        finally { Quit(app); }
    }
}
#endif
