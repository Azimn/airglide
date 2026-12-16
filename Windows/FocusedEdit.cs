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

    static async Task<bool> InFront(nint window)
    {
        for (int i = 0; i < 20; i++)
        {
            if (FocusedEdit.Selection.FrontProcess() == Environment.ProcessId) return true;
            SetForegroundWindow(window);
            await Task.Delay(100);
        }
        return false;
    }

    static async Task Soon(Task work)
    {
        try { await work.WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (TimeoutException) { throw new Exception("Timed out editing the focused control"); }
    }

    static async Task<T> Soon<T>(Task<T> work)
    {
        try { return await work.WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (TimeoutException) { throw new Exception("Timed out reading the focused control"); }
    }

    [Check]
    static async Task TypingReplacesTheSelectionOfAnEditControl()
    {
        int pid = Environment.ProcessId;
        var box = new Forms.TextBox { Multiline = true, Dock = Forms.DockStyle.Fill, Text = "Dear team, hello there." };
        var form = new Forms.Form { Text = "Airglide edit check", Width = 420, Height = 200, Controls = { box },
            StartPosition = Forms.FormStartPosition.CenterScreen };
        try
        {
            form.Show();
            form.Activate();
            box.Focus();
            if (!await InFront(form.Handle))
            {
                Checks.Check(true, "SKIP  This desktop does not let a new window take the keyboard, so typing into the focused control is not checked");
                return;
            }
            box.Select(11, 5);
            var edit = FocusedEdit.Parse("Type “goodbye”")!;
            var selection = await Soon(Task.Run(() => new FocusedEdit.Selection(pid)));
            Checks.Check(selection is { Value: "Dear team, hello there.", Range: (11, 5), Route: "edit control" } &&
                edit.Review(selection.Range.Length, "Notepad") == "Replace selection with “goodbye” in Notepad",
                "The focused edit control reports its text and selection for review");
            await Soon(selection.Insert(edit.Text, pid));
            Checks.Check(box.Text == "Dear team, goodbye there." && box.SelectionStart == 18 && box.CanUndo,
                "Only the selection is replaced, and the control can undo it");

            box.Select(4, 0);
            var caret = await Soon(Task.Run(() => new FocusedEdit.Selection(pid)));
            box.Select(0, 4);
            string moved = "";
            try { await Soon(caret.Insert("old ", pid)); }
            catch (UserIssue issue) { moved = issue.Message; }
            Checks.Check(moved == "The selection changed. Check the document and try again." && box.Text == "Dear team, goodbye there.",
                "A selection that moved after review is refused and nothing is typed");

            box.ReadOnly = true;
            string locked = "";
            try { await Soon(Task.Run(() => new FocusedEdit.Selection(pid))); }
            catch (UserIssue issue) { locked = issue.Message; }
            Checks.Check(locked == "Place the caret in an editable document or text field, then try again.",
                "A read-only field is not offered for typing");
        }
        finally
        {
            form.Close();
            form.Dispose();
        }
        await Task.Delay(100);
        Checks.Check(form.IsDisposed, "The check's window closes and leaves the app running");
    }

    [Check]
    static async Task TypingSetsTheValueOfAnAutomationTextField()
    {
        // A failure inside the interface thread or another thread is reported instead of ending the app silently.
        Exception? stray = null;
        System.Windows.Threading.DispatcherUnhandledExceptionEventHandler onInterface = (_, e) => { stray ??= e.Exception; e.Handled = true; };
        UnhandledExceptionEventHandler elsewhere = (_, e) => Checks.Check(true, "Unhandled outside the interface thread: " + e.ExceptionObject);
        Application.Current.DispatcherUnhandledException += onInterface;
        AppDomain.CurrentDomain.UnhandledException += elsewhere;
        try { await AutomationTextField(); }
        finally
        {
            Application.Current.DispatcherUnhandledException -= onInterface;
            AppDomain.CurrentDomain.UnhandledException -= elsewhere;
        }
        if (stray != null) throw new Exception("The interface thread failed during the check: " + stray, stray);
    }

    static async Task AutomationTextField()
    {
        int pid = Environment.ProcessId;
        var box = new TextBox { Text = "Meet at noon", Margin = new(12), FontSize = 16 };
        var window = new Window { Title = "Airglide field check", Width = 420, Height = 140, Content = box,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        try
        {
            window.Show();
            window.Activate();
            box.Focus();
            if (!await InFront(new System.Windows.Interop.WindowInteropHelper(window).Handle))
            {
                Checks.Check(true, "SKIP  This desktop does not let a new window take the keyboard, so typing through UI Automation is not checked");
                return;
            }
            box.Select(8, 4);
            Checks.Check(box.IsKeyboardFocused && box.SelectedText == "noon", "A text field in a window of its own holds the keyboard");
            FocusedEdit.Selection selection;
            try { selection = await Soon(Task.Run(() => new FocusedEdit.Selection(pid))); }
            catch (UserIssue issue)
            {
                Checks.Check(true, "SKIP  UI Automation did not expose the focused text field here: " + issue.Message);
                return;
            }
            Checks.Check(selection is { Value: "Meet at noon", Range: (8, 4), Route: "value" },
                "A text field without a classic edit control is read through UI Automation");
            await Soon(selection.Insert("three", pid));
            Checks.Check(box.Text == "Meet at three", "Its selection is replaced through the value pattern and verified");

            var secret = new PasswordBox { Margin = new(12) };
            window.Content = secret;
            window.UpdateLayout();
            secret.Focus();
            await Task.Delay(150);
            string refused = "";
            try { await Soon(Task.Run(() => new FocusedEdit.Selection(pid))); }
            catch (UserIssue issue) { refused = issue.Message; }
            Checks.Check(refused.StartsWith("Place the caret"), "A password field is never read or typed into");
        }
        finally { window.Close(); }
    }
}
#endif
