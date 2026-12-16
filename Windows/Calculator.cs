using System.Runtime.InteropServices;
using System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;
using UICondition = System.Windows.Automation.Condition;

namespace Airglide;

/// Presses the keys of a calculation in the Windows Calculator, one visible step at a time.
/// Buttons are pressed through UI Automation, so no keystroke or click reaches another window.
static partial class Calculator
{
    // Button names in the current Calculator and in the classic one.
    static readonly Dictionary<char, string[]> keys = new()
    {
        ['0'] = new[] { "num0Button", "130" }, ['1'] = new[] { "num1Button", "131" }, ['2'] = new[] { "num2Button", "132" },
        ['3'] = new[] { "num3Button", "133" }, ['4'] = new[] { "num4Button", "134" }, ['5'] = new[] { "num5Button", "135" },
        ['6'] = new[] { "num6Button", "136" }, ['7'] = new[] { "num7Button", "137" }, ['8'] = new[] { "num8Button", "138" },
        ['9'] = new[] { "num9Button", "139" }, ['+'] = new[] { "plusButton", "93" }, ['-'] = new[] { "minusButton", "94" },
        ['*'] = new[] { "multiplyButton", "92" }, ['/'] = new[] { "divideButton", "91" }, ['='] = new[] { "equalButton", "121" },
        ['C'] = new[] { "clearButton", "81" }
    };
    static readonly string[] displays = { "CalculatorResults", "150" };
    static nint opened;

    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern bool IsWindow(nint window);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32")] static extern bool PostMessage(nint window, uint message, nint w, nint l);

    static async Task<T?> Bounded<T>(Func<T?> read, int milliseconds, CancellationToken token) where T : class
    {
        try { return await Task.Run(read, token).WaitAsync(TimeSpan.FromMilliseconds(milliseconds), token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is TimeoutException or ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException) { return null; }
    }

    static Dictionary<char, Element>? FindButtons(nint window, string needed)
    {
        var root = Element.FromHandle(window);
        var found = new Dictionary<char, Element>();
        foreach (char key in needed.Distinct())
        {
            var names = keys[key].Select(id => (UICondition)new PropertyCondition(Element.AutomationIdProperty, id)).ToArray();
            var button = root.FindFirst(TreeScope.Descendants, new AndCondition(new OrCondition(names),
                new PropertyCondition(Element.ControlTypeProperty, ControlType.Button)));
            if (button == null) return null;
            found[key] = button;
        }
        return found;
    }

    /// The window Calculator opened, once its buttons can be found.
    static async Task<(nint Window, Dictionary<char, Element> Buttons)?> Open(string needed, CancellationToken token)
    {
        // A Calculator opened for an earlier request is used again instead of opening another.
        if (opened != 0 && IsWindow(opened) && await Bounded(() => FindButtons(opened, needed), 1500, token) is { } ready)
            return (opened, ready);
        string app = Path.Combine(Environment.SystemDirectory, "calc.exe");
        if (!File.Exists(app)) return null;
        nint before = GetForegroundWindow();
        try { Process.Start(new ProcessStartInfo(app) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { return null; }
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(75, token);
            nint window = GetForegroundWindow();
            GetWindowThreadProcessId(window, out int process);
            if (window == 0 || window == before || process == Environment.ProcessId) continue;
            if (await Bounded(() => FindButtons(window, needed), 1500, token) is { } buttons) return (window, buttons);
        }
        return null;
    }

    /// Enters the calculation in Calculator. False means Calculator could not be used here,
    /// and the caller shows the answer itself.
    public static async Task<bool> Enter(string expression, Desktop display, CancellationToken token)
    {
        string sequence = "C" + expression + "=";
        if (await Open(sequence, token) is not var (window, buttons)) return false;
        opened = window;
        GetWindowThreadProcessId(window, out int owner);
        foreach (char key in sequence)
        {
            token.ThrowIfCancellationRequested();
            var button = buttons[key];
            // Check the target again right before each press.
            var place = await Bounded(() => !IsWindow(window) || !button.Current.IsEnabled ? null : (object)button.Current.BoundingRectangle, 800, token);
            GetWindowThreadProcessId(window, out int current);
            if (place is not Rect bounds || current != owner)
                throw new UserIssue("Keep Calculator in front while entering a calculation.");
            var centre = new System.Drawing.Point((int)(bounds.Left + bounds.Width / 2), (int)(bounds.Top + bounds.Height / 2));
            if (!bounds.IsEmpty && display.Screen.Contains(centre))
            {
                display.Show(new("point", "", (centre.X - display.Screen.X + .5) / display.Screen.Width, (centre.Y - display.Screen.Y + .5) / display.Screen.Height));
                await Task.Delay(95, token);
            }
            object? pressed = await Bounded(() =>
            {
                if (!button.TryGetCurrentPattern(InvokePattern.Pattern, out object pattern)) return null;
                ((InvokePattern)pattern).Invoke();
                return pattern;
            }, 1500, token);
            if (pressed == null) throw new UserIssue("Keep Calculator in front while entering a calculation.");
            await Task.Delay(55, token);
        }
        return true;
    }

#if DEBUG
    /// What the Calculator opened by Enter shows now, then closes it.
    internal static async Task<string?> ReadAndClose(CancellationToken token)
    {
        nint window = opened;
        if (window == 0 || !IsWindow(window)) return null;
        string? shown = await Bounded(() =>
        {
            var names = displays.Select(id => (UICondition)new PropertyCondition(Element.AutomationIdProperty, id)).ToArray();
            return Element.FromHandle(window).FindFirst(TreeScope.Descendants, new OrCondition(names))?.Current.Name;
        }, 1500, token);
        PostMessage(window, 0x0010, 0, 0);
        return shown;
    }

    /// Ends any Calculator a check started, so it cannot come to the front later.
    internal static void CloseStartedSince(DateTime began)
    {
        if (opened != 0 && IsWindow(opened)) PostMessage(opened, 0x0010, 0, 0);
        opened = 0;
        foreach (string name in new[] { "win32calc", "CalculatorApp", "Calculator", "calc" })
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                {
                    try { if (process.StartTime >= began) process.Kill(); }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                }
    }
#endif
}
