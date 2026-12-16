using System.Runtime.InteropServices;
using System.Windows.Interop;
using Drawing=System.Drawing;

namespace Airglide;

sealed class SideDesk
{
    Window? panel;
    readonly Desktop pointer=new();
    readonly Forms.Screen screen;
    readonly Drawing.Rectangle bounds;
    public SideDesk(Forms.Screen display) { screen=display; bounds=display.Bounds; }

    public static string? Request(string words)
    {
        var match=Regex.Match(words,@"(?i)\b(?:over on|on|onto|to) (?:the |my |your )?(?:other|second|secondary|external) (?:screen|monitor|display)\b");
        if (!match.Success) return null;
        return (words[..match.Index].Trim(' ',',','.',':')+" "+words[(match.Index+match.Length)..].Trim(' ',',','.',':','?','!')).Trim();
    }
    public static Step? Note(string words,Step? previous)
    {
        var match=Regex.Match(words,@"(?i)^(?:please )?(write|type|append|add)(?: a note(?: saying| that says)?)?[: ]+(.+)$");
        if (!match.Success) return null;
        string body=match.Groups[2].Value;
        if (match.Groups[1].Value.ToLowerInvariant() is "append" or "add")
        {
            if (previous?.Action!="document") throw new Exception("Write a note on the other screen first.");
            body=previous.Text+"\n"+body;
        }
        return new("document",Title:"Notes",Text:body);
    }

    public void Close() { panel?.Close(); pointer.Clear(); }
    public void Show(Step content)
    {
        if (!Forms.Screen.AllScreens.Any(s=>s.DeviceName==screen.DeviceName && s.Bounds==bounds))
            throw new Exception("The display changed. Ask again.");
        var area=screen.WorkingArea;
        bool fresh=panel==null;
        if (fresh)
        {
            panel=new Window { ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None,
                ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,Background=Brushes.Transparent,Topmost=true };
            panel.Closed+=(_,_)=>{panel=null; pointer.Clear();};
            panel.SourceInitialized+=(_,_)=>Desktop.NoActivate(new WindowInteropHelper(panel).Handle);
        }
        var window=panel!;
        double scale=VisualTreeHelper.GetDpi(Application.Current.MainWindow).DpiScaleX;
        window.Width=Math.Min(960,area.Width*.82/scale);
        window.Height=Math.Min(680,area.Height*.8/scale);
        window.Left=(area.Left+area.Width/2)/scale-window.Width/2;
        window.Top=(area.Top+area.Height/2)/scale-window.Height/2;
        var view=new DockPanel {Margin=new(28)};
        var heading=new DockPanel {Margin=new(0,0,0,22)};
        var close=Glyph("\uE711",Close,"Close");
        DockPanel.SetDock(close,Dock.Right);
        heading.Children.Add(close);
        heading.Children.Add(new Mark(32));
        heading.Children.Add(new TextBlock {Text=content.Title??"Airglide",FontSize=20,Margin=new(12,1,0,0),FontWeight=FontWeights.SemiBold});
        DockPanel.SetDock(heading,Dock.Top);
        view.Children.Add(heading);
        if (content.Action is "bar" or "donut") view.Children.Add(new Image {Source=Tools.Render(content)});
        else view.Children.Add(new ScrollViewer {Content=new TextBlock {Text=content.Text,TextWrapping=TextWrapping.Wrap,
            FontSize=24,LineHeight=34},VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        window.Content=new Border {Child=view,Background=Brushes.White,CornerRadius=new(24)};
        window.Show();
        var move=new TranslateTransform();
        view.RenderTransform=move;
        Ease(move,TranslateTransform.YProperty,16,0,300);
        pointer.Screen=bounds;
        pointer.Show(new("point","",.73,.25));
    }
}

record Attempt(Step Step,byte[] Pixels,int Process)
{
    public bool Repeats(Attempt other)
    {
        var b=other.Step;
        if (Process!=other.Process || Step.Action!=b.Action || Step.Text!=b.Text ||
            Math.Sign(Step.Pixels??0)!=Math.Sign(b.Pixels??0) || Math.Abs((Step.X??0)-(b.X??0))>=.015 ||
            Math.Abs((Step.Y??0)-(b.Y??0))>=.015 || Pixels.Length==0 || Pixels.Length!=other.Pixels.Length) return false;
        int changed=0;
        for (int i=0;i<Pixels.Length;i++)
            if (Math.Abs(Pixels[i]-other.Pixels[i])>12) changed++;
        return changed*100<Pixels.Length;
    }
}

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
