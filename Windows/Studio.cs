using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Airglide;

record Edit(string Name,double Amount=0,bool Relative=false,string Title="Sequence")
{
    public static readonly Dictionary<string,(double min,double max,string unit)> Controls=new()
    {
        ["zoom"]=(100,400,"%"), ["saturation"]=(0,300,"%"), ["exposure"]=(-3,3," EV"), ["volume"]=(-60,12," dB")
    };
    public static Edit? Parse(string words)
    {
        string s=Regex.Replace(words.ToLowerInvariant(),"[,!?“”\"]","").Trim(' ','.');
        if (Regex.IsMatch(s,@"\b(stop|don't|don’t|dont|never|not)\b")) return null;
        if (s is "open editor" or "open video editor" || s.EndsWith("open the editor")) return new("open");
        if (s is "cut there" or "cut here" or "trim to playhead" or "cut at the playhead") return new("cut");
        if (s is "undo" or "go back" or "actually go back" or "undo that") return new("undo");
        if (s is "play" or "play it" or "play that" or "play the clip" or "play the export") return new("play");
        if (Regex.IsMatch(s,@"^export( |$)"))
        {
            string title=Regex.Replace(s.Split(" as ").ElementAtOrDefault(1)??"sequence",@"[^\p{L}0-9 ]","").Trim();
            return new("export",Title:CultureInfo.InvariantCulture.TextInfo.ToTitleCase(title[..Math.Min(64,title.Length)]));
        }
        string[] names="zero one two three four five six seven eight nine ten".Split(' ');
        var amounts=new List<double>();
        foreach (string word in s.Split(' '))
        {
            int i=Array.IndexOf(names,word);
            if (i>=0) amounts.Add(i);
            else if (double.TryParse(word.TrimEnd('%'),NumberStyles.Float,CultureInfo.InvariantCulture,out double value)
                && double.IsFinite(value)) amounts.Add(value);
        }
        if (s.Contains("playhead") || s.StartsWith("seek ") || s.StartsWith("jump to "))
            return amounts.Count==0?null:new("seek",s.Contains("minute") ? amounts[0]*60+amounts.ElementAtOrDefault(1) : amounts[0]);
        bool Has(string pattern)=>Regex.IsMatch(s,@"\b("+pattern+@")\b");
        string? name=Controls.Keys.FirstOrDefault(Has);
        if (name==null && !Regex.IsMatch(s,@"^(go |put it at )?(\w+ )?(more|less)$|^put it at ")) return null;
        bool down=Has("down|less|lower|out|decrease");
        bool relative=!Has("to|at") && (down || Has("up|more|raise|increase|by|zoom in"));
        if (amounts.Count==0 && !(name=="zoom" && relative)) return null;
        return new(name??"last",(down||Has("minus")?-1:1)*amounts.FirstOrDefault(15),relative);
    }
}

record Movie(double Position=0,double Start=0,double Zoom=100,double Saturation=100,double Exposure=0,double Volume=0,string Last="")
{
    public double Value(string key) => key switch
    {
        "zoom"=>Zoom,"volume"=>Volume,"saturation"=>Saturation,"exposure"=>Exposure,
        _=>throw new Exception("Choose a control first.")
    };
    public Movie Apply(Edit edit,double duration)
    {
        if (edit.Name=="cut")
            return Position>Start ? this with {Start=Position} : throw new Exception("Move the playhead forward first.");
        if (edit.Name=="seek")
            return edit.Amount>=Start && edit.Amount<duration ? this with {Position=edit.Amount} : throw new Exception("Outside this clip.");
        string name=edit.Name=="last"?Last:edit.Name;
        double amount=edit.Amount+(edit.Relative?Value(name):0);
        if (!Edit.Controls.TryGetValue(name,out var range) || amount<range.min || amount>range.max)
            throw new Exception($"Choose {range.min} to {range.max} for {name}.");
        return name switch
        {
            "zoom"=>this with {Zoom=amount,Last=name},
            "saturation"=>this with {Saturation=amount,Last=name},
            "volume"=>this with {Volume=amount,Last=name},
            _=>this with {Exposure=amount,Last=name}
        };
    }
    public string Filter => FormattableString.Invariant($"crop=trunc(iw*100/{Zoom}/2)*2:trunc(ih*100/{Zoom}/2)*2,eq=saturation={Saturation/100}")+
        (Exposure==0?"":FormattableString.Invariant($",exposure=exposure={Exposure}"));
}

sealed class Studio : IDisposable
{
    readonly SemaphoreSlim lane=new(1);
    readonly Stack<Movie> history=new();
    readonly string cache=Path.Combine(Path.GetTempPath(),"Airglide-"+Guid.NewGuid().ToString("N"));
    Movie state=new();
    double duration;
    int width,height;
    string? file,export;
    Window? window;
    readonly Image image=new(){Stretch=Stretch.Uniform};
    readonly Slider timeline=new(){Margin=new(4,14,4,4)};
    readonly TextBlock time=new(){Foreground=Brushes.White,Margin=new(6)};
    readonly Dictionary<string,(TextBlock label,Slider slider)> sliders=new();
    readonly CancellationTokenSource lifetime=new();
    static string Num(double value)=>value.ToString("0.####",CultureInfo.InvariantCulture);
    public async Task<string> Run(Edit edit,CancellationToken cancel)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,cancel);
        var token=linked.Token;
        await lane.WaitAsync(token);
        try
        {
            if (edit.Name=="open" || file==null)
            {
                var path=Program.Option("--movie");
                if (path==null)
                {
                    var picker=new OpenFileDialog {Filter="Movie|*.mp4;*.mov;*.mkv;*.avi;*.webm"};
                    if (picker.ShowDialog()!=true) return "No clip selected";
                    path=picker.FileName;
                }
                path=Path.GetFullPath(path);
                Directory.CreateDirectory(cache);
                if (file!=path)
                {
                    var json=await External.Run("ffprobe.exe",token,"-v","error","-select_streams","v:0",
                        "-show_entries","stream=width,height:format=duration","-of","json",path);
                    var info=JsonNode.Parse(json)!;
                    var video=info["streams"]![0]!;
                    var length=double.Parse(info["format"]!["duration"]!.ToString(),CultureInfo.InvariantCulture);
                    if (!double.IsFinite(length) || length<=0) throw new Exception("Invalid movie duration.");
                    width=video["width"]!.GetValue<int>()/2*2;
                    height=video["height"]!.GetValue<int>()/2*2;
                    duration=length;
                    file=path;
                    state=new();
                    export=null;
                    history.Clear();
                }
            }
            if (window==null) Build();
            window!.Title="Airglide Studio    /    "+Path.GetFileName(file);
            window.Show();
            if (edit.Name=="export")
            {
                Directory.CreateDirectory(Tools.Downloads);
                string title=string.IsNullOrEmpty(edit.Title)?"Sequence":edit.Title;
                if (Regex.IsMatch(title,@"(?i)^(con|nul|aux|prn|com\d|lpt\d)$")) title+=" movie";
                string path=Path.Combine(Tools.Downloads,title+".mp4");
                string temp=Path.Combine(Tools.Downloads,Guid.NewGuid()+".mp4");
                try
                {
                    await Encode(temp,token);
                    for (int i=2;File.Exists(path);i++) path=Path.Combine(Tools.Downloads,$"{title} {i}.mp4");
                    token.ThrowIfCancellationRequested();
                    File.Move(temp,path);
                    export=path;
                    return "Exported "+Path.GetFileName(path);
                }
                finally { File.Delete(temp); }
            }
            if (edit.Name=="play")
            {
                string clip=export??Path.Combine(cache,"preview.mp4");
                if (export==null) await Encode(clip,token);
                var info=new ProcessStartInfo(clip){UseShellExecute=true};
                try
                {
                    info=new(External.Find("ffplay.exe")){CreateNoWindow=true,UseShellExecute=false};
                    info.ArgumentList.Add("-autoexit");
                    info.ArgumentList.Add(clip);
                }
                catch (Exception) { /* Windows default media player */ }
                Process.Start(info)?.Dispose();
                return "Playing "+Path.GetFileName(clip);
            }
            var next=edit.Name switch
            {
                "undo"=>history.Count==0?throw new Exception("Nothing to undo."):history.Peek(),
                "open"=>state,
                _=>state.Apply(edit,duration)
            };
            string frame=Path.Combine(cache,"frame.jpg");
            await External.Run("ffmpeg.exe",token,"-loglevel","error","-y","-ss",Num(next.Position),"-i",file!,
                "-vf",next.Filter+",scale=960:-2","-frames:v","1","-update","1",frame);
            using var stream=File.OpenRead(frame);
            var bitmap=BitmapFrame.Create(stream,BitmapCreateOptions.IgnoreImageCache,BitmapCacheOption.OnLoad);
            if (edit.Name=="undo") history.Pop();
            else if (edit.Name!="open") history.Push(state);
            if (next!=state) export=null;
            state=next;
            image.Source=bitmap;
            Update();
            return edit.Name switch
            {
                "open"=>"Editor ready","undo"=>"Undone","cut"=>$"Trimmed to {duration-state.Start:0.0} seconds",
                "seek"=>$"Playhead at {state.Position:0.##} seconds",_=>sliders[state.Last].label.Text
            };
        }
        finally { lane.Release(); }
    }
    Task Encode(string output,CancellationToken token)=>External.Run("ffmpeg.exe",token,"-loglevel","error","-y",
        "-ss",Num(state.Start),"-i",file!,"-map","0:v:0","-map","0:a:0?","-vf",state.Filter+$",scale={width}:{height}",
        "-af","volume="+Num(state.Volume)+"dB","-c:v","libx264","-preset","veryfast","-pix_fmt","yuv420p","-crf","18",
        "-c:a","aac","-movflags","+faststart",output);

    async void Change(Edit edit)
    {
        try { time.Text=await Run(edit,lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Update(); time.Text=e.Message; }
    }
    void Update()
    {
        timeline.Maximum=Math.Max(0,duration-.05);
        timeline.Minimum=state.Start;
        timeline.Value=state.Position;
        time.Text=$"Sequence     {state.Position:0.00}   /   {duration:0.00} s      ·      In   {state.Start:0.00} s";
        foreach (var (key,control) in sliders)
        {
            control.label.Text=$"{CultureInfo.CurrentCulture.TextInfo.ToTitleCase(key)}    {state.Value(key):0.##}{Edit.Controls[key].unit}";
            control.slider.Value=state.Value(key);
        }
    }
    void Build()
    {
        var panel=new DockPanel {Margin=new(18)};
        var inspector=new StackPanel {Width=185,Margin=new(20,6,0,6)};
        inspector.Children.Add(new TextBlock {Text="Inspector",FontSize=19,Foreground=Brushes.White,FontWeight=FontWeights.SemiBold});
        foreach (var (key,range) in Edit.Controls)
        {
            var label=new TextBlock {Foreground=Brushes.White,Margin=new(0,22,0,10)};
            var slider=new Slider {Minimum=range.min,Maximum=range.max};
            slider.PreviewMouseLeftButtonUp+=(_,_)=>Change(new(key,Math.Round(slider.Value,1)));
            sliders[key]=(label,slider);
            inspector.Children.Add(label);
            inspector.Children.Add(slider);
        }
        DockPanel.SetDock(inspector,Dock.Right);
        panel.Children.Add(inspector);
        var buttons=Row();
        foreach (var command in new[]{"Cut","Undo","Play","Export"})
        {
            var button=Btn(command,()=>Change(new(command.ToLowerInvariant())));
            button.Foreground=Brushes.White;
            buttons.Children.Add(button);
        }
        timeline.PreviewMouseLeftButtonUp+=(_,_)=>Change(new("seek",timeline.Value));
        timeline.IsMoveToPointEnabled=true;
        var controls=new StackPanel {Children={timeline,time,buttons}};
        DockPanel.SetDock(controls,Dock.Bottom);
        panel.Children.Add(controls);
        panel.Children.Add(new Border {Background=Brushes.Black,Child=image});
        window=new Window {Width=Math.Min(1050,SystemParameters.WorkArea.Width-60),
            Height=Math.Min(670,SystemParameters.WorkArea.Height-152),WindowStartupLocation=WindowStartupLocation.CenterScreen,
            Background=Ink("#181B20"),Content=panel};
        window.Closing+=(_,e)=>{if (!lifetime.IsCancellationRequested) {e.Cancel=true; window.Hide();}};
    }
    public void Dispose()
    {
        lifetime.Cancel();
        try { if (Directory.Exists(cache)) Directory.Delete(cache,true); } catch(IOException) { }
    }
}
