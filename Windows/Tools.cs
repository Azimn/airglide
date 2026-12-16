global using System.Globalization;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Airglide;

class Tools
{
    public const string Instructions = """
    Pick one Windows tool using this request and previous data. Return only one JSON object.
    Chart {"action":"bar","title":"Visitors","labels":["Monday","Tuesday"],"values":[25,50]} or donut.
    Use 2-8 nonnegative values. Omit labels and values together to reuse the previous chart.
    Document {"action":"document","title":"Notes","text":"Complete prose based only on supplied facts."}
    Files {"action":"reveal"}; arithmetic {"action":"calculate","text":"45*9"}; other {"action":"answer","text":"Your reply"}.
    """;
    public static string Downloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
    readonly string folder=Path.Combine(Downloads,"Airglide "+Guid.NewGuid().ToString("N")[..6]);
    Step? chart;
    Step? last;
    public string Context {get;private set;}="";
    public Tools Fork() => (Tools)MemberwiseClone();

    public static Step? Direct(string words)
    {
        string clean=Regex.Replace(words.Trim().TrimEnd('.','!','?'),@"^(?i:(?:please |can you |could you )+)","");
        string s=clean.ToLowerInvariant();
        if (Regex.IsMatch(s,@"^(show (my |the )?files( in (file )?explorer)?|show in explorer|open (file )?explorer)$")) return new("reveal");
        var document=Regex.Match(clean,@"(?i)^(?:create (?:a )?(?:note|document)|write (?:a )?(?:note|document)|write in notepad)[: ]+(.+)$");
        if (document.Success) return new("document",Text:document.Groups[1].Value);
        if (s is "summarize the chart" or "write a summary in notepad" or "write a summary of the chart")
            return new("summary");
        string expression=Regex.Replace(s,@"^(calculate|what is|what's) ","")
            .Replace("times","*").Replace("multiplied by","*").Replace("×","*").Replace("x","*")
            .Replace("divided by","/").Replace("÷","/").Replace("plus","+").Replace("minus","-").Replace(" ","");
        if (IsExpression(expression)) return new("calculate",Text:expression);
        var match=Regex.Match(clean,@"(?i)^(?:(?:draw|make|create|show|change|turn) (?:it )?(?:to |into )?(?:a )?)?(bar|donut|doughnut|pie) chart(?: (?:of |for |with )?(.+))?$");
        if (!match.Success) return null;
        string kind=match.Groups[1].Value.Equals("bar",StringComparison.OrdinalIgnoreCase)?"bar":"donut";
        string data=match.Groups[2].Value;
        if (data=="") return new(kind);
        var pairs=Regex.Matches(data,@"([\p{L}][\p{L} _-]*?)\s*[:=]?\s+(\d+(?:\.\d+)?)");
        if (pairs.Count<2) return null;
        return new(kind,Labels:pairs.Select(m=>Regex.Replace(m.Groups[1].Value,@"^and ","")).ToArray(),
            Values:pairs.Select(m=>double.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture)).ToArray());
    }

    static bool IsExpression(string expression) => expression.Length<=32 && Regex.IsMatch(expression,@"\A[0-9]+([+*/-][0-9]+)+\z");
    public static decimal Calculate(string expression)
    {
        if (!IsExpression(expression)) throw new Exception("Use whole numbers with +, −, × or ÷.");
        var parts=Regex.Split(expression,@"([+*/-])");
        decimal sum=0,term=decimal.Parse(parts[0]);
        for (int i=1;i<parts.Length;i+=2)
        {
            decimal next=decimal.Parse(parts[i+1]);
            if (parts[i]=="*") term*=next;
            else if (parts[i]=="/") term/=next;
            else { sum+=term; term=parts[i]=="+"?next:-next; }
        }
        return sum+term;
    }

    public static Step Data(Step step,Step? prior)
    {
        var labels=step.Labels??prior?.Labels;
        var values=step.Values??prior?.Values;
        if ((step.Labels==null)!=(step.Values==null) || labels==null || values==null || labels.Length!=values.Length ||
            labels.Length is <2 or >8 || labels.Any(string.IsNullOrWhiteSpace) ||
            values.Any(v=>v<0) || values.Sum()<=0 || !double.IsFinite(values.Sum()))
            throw new Exception("Use 2–8 labels with nonnegative values, such as May 32, June 45.");
        return step with {Title=step.Title??prior?.Title??"Overview",Labels=labels,Values=values};
    }

    public async Task<Result> OnSide(string prompt,string lastReply,Profile? profile,SideDesk side,Desktop desktop,CancellationToken token)
    {
        if (Regex.IsMatch(prompt,@"(?i)^(open|show|move) (that|it)$"))
        {
            if (last==null && lastReply=="") throw new Exception("Select a reply, document or chart first.");
            side.Show(last??new("answer",Text:lastReply));
            return new("Opened on the other screen");
        }
        var step=SideDesk.Note(prompt,last)??Direct(prompt);
        if (step==null && profile?.Kind==Profile.Tools)
            step=await Provider.Next(profile,Instructions+"\n"+Context+"\nRequest: "+prompt,"",token);
        token.ThrowIfCancellationRequested();
        if (step==null || step.Action=="reveal") throw new Exception("Try a note, a chart or a calculation on the other screen.");
        return await Perform(step,desktop,token,side);
    }

    public async Task<Result> Perform(Step step,Desktop desktop,CancellationToken token,SideDesk? side=null)
    {
        if (step.Action=="answer") { last=step; side?.Show(step); return new(step.Text); }
        if (step.Action=="summary")
        {
            if (chart==null) throw new Exception("Make a chart first.");
            var values=chart.Values!;
            var labels=chart.Labels!;
            int high=Array.IndexOf(values,values.Max());
            step=new("document",Title:chart.Title,Text:$"{labels[high]} leads at {values[high]}. Total: {values.Sum()}.\n\n"+
                string.Join("\n",labels.Zip(values,(label,value)=>$"{label}    {value}")));
        }
        string message="";
        async Task Produce()
        {
            string file=Path.Combine(folder,"Airglide "+Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(folder);
            switch (step.Action)
            {
                case "calculate":
                    string expression=step.Text.Replace(" ","");
                    var value=Calculate(expression);
                    Context=message=$"{expression} = {value:G15}";
                    last=new("answer",Text:message,Title:"Calculator");
                    if (side!=null) { side.Show(last); break; }
                    OpenView("Airglide Calculator",new StackPanel {Margin=new(28),Children={
                        new TextBlock {Text=expression,Foreground=Ink("#566678"),FontSize=20},
                        new TextBlock {Text=$"{value:G15}",FontWeight=FontWeights.SemiBold,FontSize=43,TextWrapping=TextWrapping.Wrap}
                    }},490,220,desktop);
                    break;
                case "document":
                    if (string.IsNullOrWhiteSpace(step.Text)) throw new Exception("Provide some document text.");
                    string contents=(step.Title??"Notes")+"\r\n\r\n"+step.Text;
                    await File.WriteAllTextAsync(file+".txt",contents,Encoding.UTF8,token);
                    Context=contents[..Math.Min(1800,contents.Length)];
                    last=step;
                    if (side!=null) { side.Show(last); break; }
                    await Launch("notepad.exe",file+".txt",desktop,token);
                    message="Opened in Notepad";
                    break;
                case "reveal":
                    await Launch("explorer.exe",folder,desktop,token);
                    message="Here are your files";
                    break;
                case "bar": case "donut":
                    var data=Data(step,chart);
                    var bitmap=Render(data);
                    var png=new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using (var output=File.Open(file+".png",FileMode.CreateNew)) png.Save(output);
                    chart=data;
                    last=data;
                    Context=Provider.Json(data);
                    if (side!=null) { side.Show(last); break; }
                    OpenView(data.Title!,new Image {Source=bitmap},790,510,desktop);
                    message="Saved "+data.Action+" chart";
                    break;
                default: throw new Exception("Unknown tool.");
            }
        }
        if (side==null) await desktop.Exclusive(Produce,token);
        else { await Produce(); message="Opened on the other screen"; }
        return new(message);
    }
    static void OpenView(string title,UIElement view,int width,int height,Desktop desktop)
    {
        var window=new Window {Title=title,Content=view,Width=Math.Min(width,SystemParameters.WorkArea.Width),
            Height=Math.Min(height,SystemParameters.WorkArea.Height-120),WindowStartupLocation=WindowStartupLocation.CenterScreen};
        window.Show();
        desktop.MarkWindow(new WindowInteropHelper(window).Handle);
    }
    static async Task Launch(string app,string path,Desktop desktop,CancellationToken token)
    {
        var info=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),app));
        info.ArgumentList.Add(path);
        using var process=Process.Start(info)!;
        for (int i=0;i<12 && !process.HasExited;i++)
        {
            process.Refresh();
            if (process.MainWindowHandle!=0) { desktop.MarkWindow(process.MainWindowHandle); break; }
            await Task.Delay(50,token);
        }
    }

    public static BitmapSource Render(Step data)
    {
        var visual=new DrawingVisual();
        var values=data.Values!;
        var labels=data.Labels!;
        string[] colors={"#315CEF","#169E8C","#6E50C7","#E45579","#368FBA","#AC538B","#036C7B","#282B46"};
        using (var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White,null,new Rect(0,0,1200,700));
            void Text(string s,double x,double y,int size,double width,bool bold=false)
            {
                var font=new Typeface(bold?"Segoe UI Semibold":"Segoe UI");
                var text=new FormattedText(s,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,font,size,Ink("#172133"),1)
                    {MaxTextWidth=width,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
                dc.DrawText(text,new(x,y));
            }
            Text(data.Title!,65,46,48,1080,true);
            double angle=-Math.PI/2,slot=1060.0/values.Length;
            Point P(double a)=>new(337+225*Math.Cos(a),392+225*Math.Sin(a));
            for (int i=0;i<values.Length;i++)
            {
                var brush=Ink(colors[i]);
                if (data.Action=="bar")
                {
                    double x=72+i*slot,h=375*(values[i]/values.Max());
                    dc.DrawRoundedRectangle(brush,null,new Rect(x,565-h,slot*.76,h),9,9);
                    Text(values[i].ToString(),x,521-h,26,slot,true);
                    Text(labels[i],x,587,25,slot-5);
                }
                else
                {
                    double fraction=values[i]/values.Sum();
                    double end=angle+fraction*2*Math.PI;
                    if (fraction==1) dc.DrawEllipse(brush,null,new(337,392),225,225);
                    else if (fraction>0)
                    {
                        var wedge=new StreamGeometry();
                        using (var g=wedge.Open())
                        {
                            g.BeginFigure(new(337,392),true,true);
                            g.LineTo(P(angle),true,false);
                            g.ArcTo(P(end),new(225,225),0,fraction>.5,SweepDirection.Clockwise,true,false);
                        }
                        dc.DrawGeometry(brush,null,wedge);
                    }
                    angle=end;
                    double y=380-values.Length*28+i*56;
                    dc.DrawEllipse(brush,null,new(680,y+17),11,11);
                    Text(labels[i],708,y,25,238);
                    Text(values[i].ToString(),962,y,25,180,true);
                }
            }
            if (data.Action=="donut") dc.DrawEllipse(Brushes.White,null,new(337,392),125,125);
        }
        var bitmap=new RenderTargetBitmap(1200,700,96,96,PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
