using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Airglide;

record Profile
{
    public const string Chat="OpenAI compatible", Anthropic="Anthropic", Gemini="Gemini",
        Tools="Windows tools · Chat Completions", Custom="Custom JSON";
    public static readonly Dictionary<string,string> Endpoints = new()
    {
        [Chat]="https://api.openai.com/v1/chat/completions",
        [Anthropic]="https://api.anthropic.com/v1/messages",
        [Gemini]="https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent",
        [Tools]="http://127.0.0.1:8080/v1/chat/completions",
        [Custom]="http://127.0.0.1:1234/step"
    };
    public static readonly Profile Offline = new(){Name="Offline · local commands"};
    public static Profile Local => new(){Kind=Tools,Endpoint=Endpoints[Tools],Model="local"};
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name {get;init;} = "";
    public string Kind {get;init;} = Chat;
    public string Endpoint {get;init;} = Endpoints[Chat];
    public string Model {get;init;} = "";
    public string Header {get;init;} = "Authorization";
    public bool Bearer {get;init;} = true;
    public bool Control {get;init;}
    public string Template {get;init;} = """{"model":"$model","prompt":"$prompt","image":"$dataURL"}""";
    public string Path {get;init;} = "";
    [JsonIgnore] public string Title => Name == "" ? Model : Name;
    [JsonIgnore] public Uri Url
    {
        get
        {
            var url = new Uri(Endpoint.Replace("{model}",Uri.EscapeDataString(Model)),UriKind.Absolute);
            if ((url.Scheme != "https" && !(url.Scheme == "http" && url.IsLoopback))
                || url.UserInfo != "" || url.Fragment != "")
                throw new Exception("Use HTTPS or loopback HTTP, with credentials in the key field.");
            return url;
        }
    }
    [JsonIgnore] public string Account => Id+"/"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Kind+" "+Url.AbsoluteUri)));
}

class Preferences
{
    static string FilePath => System.IO.Path.Combine(AppPaths.Data,"profiles.json");
    public List<Profile> Profiles {get;set;} = new();
    public Guid? Selected {get;set;}
    public SpeechSettings Voice {get;set;} = new();
    [JsonIgnore] public Profile? Active => Profiles.Find(p=>p.Id == Selected);
    public static Preferences Load() => File.Exists(FilePath) ?
        Json.Decode<Preferences>(File.ReadAllText(FilePath)) ?? new() : new();
    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath+".tmp",Json.Encode(this));
        File.Move(FilePath+".tmp",FilePath,true);
    }
    public void Select(Profile p) { Selected = p == Profile.Offline ? null : p.Id; Save(); }
}
