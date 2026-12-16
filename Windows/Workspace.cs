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
    string Summary()
    {
        var windows=Windows();
        var stack=windows.Where(w=>!w.Minimized && Screen.IntersectsWith(Drawing.Rectangle.FromLTRB(w.Rect.L,w.Rect.T,w.Rect.R,w.Rect.B)));
        return $"Front app: {windows.Find(w=>w.Handle==previous)?.Name}. Visible front to back: {string.Join(", ",stack.Take(12).Select(w=>w.Name))}. Running: {string.Join(", ",windows.Select(w=>w.Name).Distinct().Take(40))}. Reuse open apps. Avoid repeating failed steps.";
    }
    public static string? App(string prompt)
    {
        var m=Regex.Match(prompt.ToLowerInvariant().TrimEnd('!','.','?'),@"^(?:(?:please|can you|could you) )?(?:open|launch|switch to|show|bring up|focus) (.+?)(?: please)?$");
        return m.Groups[1].Value switch
        {
            "notepad"=>"notepad","file explorer" or "explorer"=>"explorer","calculator"=>"CalculatorApp",
            "google chrome" or "chrome"=>"chrome","edge" or "microsoft edge"=>"msedge",
            "visual studio code" or "vs code"=>"Code","paint"=>"mspaint",_=>null
        };
    }
    public async Task<Result> OpenApp(string app,CancellationToken token)
    {
        string message="";
        await Exclusive(async ()=>
        {
            var match=Windows().FirstOrDefault(w=>string.Equals(w.Name,app,StringComparison.OrdinalIgnoreCase));
            if (match!=null)
            {
                if (match.Minimized) { ShowWindowAsync(match.Handle,9); await Task.Delay(140,token); }
                if (GetForegroundWindow()!=match.Handle && !SetForegroundWindow(match.Handle))
                    throw new Exception("Windows couldn't focus the existing window.");
                MarkWindow(match.Handle);
                message="Switched to "+app;
                return;
            }
            string exe=app=="CalculatorApp"?"calc.exe":app+".exe";
            if (app is "explorer" or "notepad") exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),exe);
            if (app is "CalculatorApp" or "mspaint") exe=Path.Combine(Environment.SystemDirectory,exe);
            Process.Start(new ProcessStartInfo(exe){UseShellExecute=true})?.Dispose();
            message="Opened "+app;
        },token);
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
