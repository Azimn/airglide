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
