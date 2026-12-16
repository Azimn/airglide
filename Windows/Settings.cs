namespace Airglide;

sealed class Settings : Window
{
    readonly Preferences prefs;
    readonly Voice voice;
    readonly StackPanel fields = new();
    readonly StackPanel sidebar = new();
    public bool ModelChanged {get;private set;}
    public Settings(Preferences prefs, Voice voice,bool audio)
    {
        this.prefs=prefs;
        this.voice=voice;
        Title="Airglide Settings";
        Width=800;
        Height=Math.Min(675,SystemParameters.WorkArea.Height-60);
        MinWidth=670;
        MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=Brushes.White;
        FontSize=14;
        Topmost=true;
        var grid = new DockPanel();
        var rail = new Border { Background=Ink("#EFF2F6"), Width=208, Padding=new(14),
            Child=new ScrollViewer { Content=sidebar,VerticalScrollBarVisibility=ScrollBarVisibility.Auto } };
        DockPanel.SetDock(rail,Dock.Left);
        grid.Children.Add(rail);
        grid.Children.Add(new ScrollViewer { Content=fields, Padding=new(26,18,26,18),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        Content=grid;
        sidebar.Children.Add(Row(new Mark(35),new TextBlock {Text="Airglide",FontSize=21,FontWeight=FontWeights.SemiBold,Margin=new(8)}));
        sidebar.Children.Add(new Separator {Margin=new(0,16,0,10)});
        foreach (var p in prefs.Profiles) sidebar.Children.Add(Btn((prefs.Active==p?"✓ ":"")+p.Title,()=>Model(p)));
        sidebar.Children.Add(Btn("+  Add model",()=>Model(new())));
        sidebar.Children.Add(new Separator {Margin=new(0,12,0,12)});
        sidebar.Children.Add(Btn("Voice",Audio));
        SourceInitialized += (_,_) => Desktop.Exclude(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        if (audio) Audio(); else Model(prefs.Active ?? new());
    }

    void Label(string text,int size=13)
    {
        fields.Children.Add(new TextBlock {Text=text,FontSize=size,Margin=new(2,10,2,6),TextWrapping=TextWrapping.Wrap,
            FontWeight=size>16?FontWeights.Bold:FontWeights.SemiBold,Foreground=Ink("#28303C")});
    }
    T Field<T>(string label,T control) where T:Control
    {
        if (label!="") Label(label);
        control.Padding=new(8,6,8,6);
        control.BorderBrush=Ink("#D6DEE7");
        fields.Children.Add(control);
        return control;
    }
    TextBox Input(string label,string text) => Field(label,new TextBox {Text=text});
    static void Try(Action action)
    {
        try { action(); } catch (Exception e) { MessageBox.Show(e.Message,"Airglide"); }
    }
    void Actions(Action save,Action? remove=null)
    {
        var confirm = Btn("Save and use",()=>Try(save));
        confirm.Background=Ink("#15171C"); confirm.Foreground=Brushes.White;
        var row = Row(Btn("Cancel",Close),confirm);
        if (remove!=null) row.Children.Insert(0,Btn("Delete",()=>Try(remove)));
        row.Margin=new(0,18,0,0);
        row.HorizontalAlignment=HorizontalAlignment.Right;
        fields.Children.Add(row);
    }

    void Model(Profile p)
    {
        fields.Children.Clear();
        bool exists=prefs.Profiles.Contains(p);
        Label(exists?"Edit model":"Add a model",22);
        var kind=Field("Provider",new ComboBox {ItemsSource=Profile.Endpoints.Keys,SelectedItem=p.Kind});
        var name=Input("Display name (optional)",p.Name);
        var endpoint=Input("POST endpoint",p.Endpoint);
        var model=Input("Model ID",p.Model);
        var key=Field("API key · leave blank to keep the key for this destination",new PasswordBox());
        var clear=Field("",new CheckBox {Content="Remove saved key",Margin=new(0,6,0,0)});
        var control=Field("",new CheckBox {Content="Review individual desktop inputs",IsChecked=p.Control,Margin=new(0,6,0,0)});
        int start=fields.Children.Count;
        var template=Input("Request template",p.Template);
        template.TextWrapping=TextWrapping.Wrap; template.AcceptsReturn=true;
        var path=Input("Response path · e.g. results.0.text",p.Path);
        var header=Input("Authentication header",p.Header);
        var bearer=Field("",new CheckBox {Content="Use Bearer prefix",IsChecked=p.Bearer});
        int end=fields.Children.Count;
        var note = new TextBlock { TextWrapping=TextWrapping.Wrap,Foreground=Ink("#5C6573"),Margin=new(0,10,0,0) };
        fields.Children.Add(note);
        void Reveal()
        {
            string selected=(string)kind.SelectedItem;
            for (int i=start;i<end;i++) fields.Children[i].Visibility=selected==Profile.Custom?Visibility.Visible:Visibility.Collapsed;
            control.Visibility=selected==Profile.Tools?Visibility.Collapsed:Visibility.Visible;
            note.Text=selected==Profile.Tools?"Sends commands and recent context. Supported Windows tools run directly.":
                "Vision requests send this display and recent context to the selected endpoint. Keys use Windows Credential Manager.";
        }
        kind.SelectionChanged+=(_,_)=>{ endpoint.Text=Profile.Endpoints[(string)kind.SelectedItem]; key.Clear(); Reveal(); };
        Reveal();
        Actions(()=>
        {
            var next=p with { Kind=(string)kind.SelectedItem,Name=name.Text.Trim(),Endpoint=endpoint.Text.Trim(),
                Model=model.Text.Trim(),Control=control.IsChecked==true,Template=template.Text,Header=header.Text.Trim(),
                Path=path.Text.Trim(),Bearer=bearer.IsChecked==true };
            if (next.Model.Length==0 && next.Kind!=Profile.Custom) throw new Exception("Enter a model ID.");
            if (next.Title=="") next=next with {Name="Custom JSON"};
            using var validate=Provider.Request(next,"","sample","");
            if (clear.IsChecked==true || key.Password!="") Vault.Save(next.Account,clear.IsChecked==true?"":key.Password.Trim());
            if (exists) prefs.Profiles[prefs.Profiles.IndexOf(p)]=next;
            else prefs.Profiles.Add(next);
            prefs.Select(next);
            ModelChanged=true;
            if (exists && next.Account!=p.Account) Vault.Save(p.Account,"");
            Close();
        },exists ? ()=>
        {
            Vault.Save(p.Account,"");
            prefs.Profiles.Remove(p);
            if (prefs.Selected==p.Id) prefs.Selected=null;
            prefs.Save();
            ModelChanged=true;
            Close();
        }:null);
    }

    void Audio()
    {
        fields.Children.Clear();
        Label("Voice",22);
        var enabled=Field("",new CheckBox {Content="Speak replies",IsChecked=prefs.Voice.Enabled,Margin=new(0,16,0,0)});
        Label("ElevenLabs receives final reply text. Microphone input pauses during playback.");
        var key=Field("API key · leave blank to keep the saved key",new PasswordBox());
        var clear=Field("",new CheckBox {Content="Remove saved key",Margin=new(0,8,0,0)});
        var picker=Field("Voice ID",new ComboBox {IsEditable=true,Text=prefs.Voice.Id});
        var model=Field("Speech model",new ComboBox {ItemsSource=new[]{"eleven_flash_v2_5","eleven_turbo_v2_5","eleven_multilingual_v2"},SelectedItem=prefs.Voice.Model});
        string Key() => clear.IsChecked==true?"":key.Password==""?Vault.Read(Voice.Account):key.Password.Trim();
        SpeechSettings Read()=>new(){Enabled=enabled.IsChecked==true,Id=picker.Text.Split(' ')[0],Model=(string)model.SelectedItem};
        var load=Btn("Load voices",async ()=>
        {
            try { picker.ItemsSource=await voice.Voices(Key()); picker.IsDropDownOpen=true; }
            catch (Exception e) { MessageBox.Show(e.Message,"Airglide"); }
        });
        fields.Children.Add(Row(load,Btn("Preview voice",()=>Try(()=>voice.Queue("Hello, I'm Airglide. Can you hear me?",Read(),Key())))));
        Actions(()=>
        {
            var next=Read();
            if (clear.IsChecked==true) next.Enabled=false;
            if (next.Enabled) Voice.Validate(Key(),next);
            if (clear.IsChecked==true || key.Password!="") Vault.Save(Voice.Account,Key());
            voice.Stop();
            prefs.Voice=next;
            prefs.Save();
            Close();
        });
    }
}
