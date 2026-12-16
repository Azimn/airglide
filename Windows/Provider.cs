global using System.Net.Http;
global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace Airglide;

static class Vault
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Credential
    {
        public int Flags, Type;
        public string Target;
        public nint Comment;
        public long Modified;
        public int Size;
        public nint Blob;
        public int Persist, Count;
        public nint Attributes, Alias;
        public string User;
    }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CredWrite(ref Credential credential,int flags);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CredRead(string name,int type,int flags,out nint pointer);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CredDelete(string name,int type,int flags);
    [DllImport("advapi32.dll")] static extern void CredFree(nint pointer);
    public static string Read(string name)
    {
        if (!CredRead("Airglide/"+name,1,0,out var ptr))
        {
            if (Marshal.GetLastWin32Error() == 1168) return "";
            throw new Win32Exception();
        }
        try
        {
            var c = Marshal.PtrToStructure<Credential>(ptr);
            return Marshal.PtrToStringUni(c.Blob,c.Size/2);
        }
        finally { CredFree(ptr); }
    }
    public static void Save(string name,string key)
    {
        if (key == "")
        {
            if (!CredDelete("Airglide/"+name,1,0) && Marshal.GetLastWin32Error() != 1168) throw new Win32Exception();
            return;
        }
        var c = new Credential { Target="Airglide/"+name, Type=1, Persist=2, User="Airglide",
            Blob=Marshal.StringToCoTaskMemUni(key), Size=key.Length*2 };
        try { if (!CredWrite(ref c,0)) throw new Win32Exception(); }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(c.Blob); }
    }
}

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
    static string FilePath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Airglide","profiles.json");
    public List<Profile> Profiles {get;set;} = new();
    public Guid? Selected {get;set;}
    public SpeechSettings Voice {get;set;} = new();
    [JsonIgnore] public Profile? Active => Profiles.Find(p=>p.Id == Selected);
    public static Preferences Load() => File.Exists(FilePath) ?
        JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new() : new();
    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath+".tmp",Provider.Json(this));
        File.Move(FilePath+".tmp",FilePath,true);
    }
    public void Select(Profile p) { Selected = p == Profile.Offline ? null : p.Id; Save(); }
}

record Step(string Action, string Message = "", double? X = null, double? Y = null, double? Width = null,
    double? Height = null,int? Pixels = null,string Text = "",ReplyStyle? Style = null,string? Title = null,
    string[]? Labels = null,double[]? Values = null,int? Control = null)
{
    public static readonly Dictionary<string,ushort> Keys = new()
    {
        ["return"]=13,["tab"]=9,["escape"]=27,["left"]=37,["right"]=39,["up"]=38,["down"]=40,["delete"]=46
    };
    public bool Input => Action is "type" or "click" or "scroll" or "key";
    public Step Validate(bool tools)
    {
        bool point = X is >=0 and <=1 && Y is >=0 and <=1;
        bool valid = tools ? Action is "bar" or "donut" or "document" or "reveal" or "calculate" or "answer"
            : Action switch
            {
                "point" or "click" => Control is >0 || point,
                "highlight" => point && Width > 0 && Height > 0 && X+Width <= 1 && Y+Height <= 1,
                "scroll" => point && Pixels is >=-1200 and <=1200 and not 0,
                "type" => Text is {Length: >0 and <=240} && !Text.Any(char.IsControl),
                "key" => Text != null && Keys.ContainsKey(Text),
                "done" => true,
                _ => false
            };
        if (Control != null && (Control is <1 or >48 || Action is not ("click" or "point") || X!=null || Y!=null))
            throw new Exception("Use one visible control number or a coordinate pair.");
        if (!valid || Message == null || Text == null) throw new Exception("Invalid model action.");
        return this;
    }
}

static class Provider
{
    public static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
        { Timeout=TimeSpan.FromSeconds(90), MaxResponseContentBufferSize=16*1024*1024 };
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static string Json(object value) => JsonSerializer.Serialize(value,Options);
    public static HttpRequestMessage Request(Profile p,string key,string prompt,string jpeg)
    {
        string url = "data:image/jpeg;base64," + jpeg;
        object text = new { type="text",text=prompt };
        var request = new HttpRequestMessage(HttpMethod.Post,p.Url);
        object body;
        string header = "Authorization";
        bool bearer = true;
        switch (p.Kind)
        {
            case Profile.Anthropic:
                header = "x-api-key"; bearer = false;
                request.Headers.Add("anthropic-version","2023-06-01");
                var image = new {type="image",source=new {type="base64",media_type="image/jpeg",data=jpeg}};
                body = new {model=p.Model,max_tokens=1200,messages=new[]{new {role="user",content=new[]{text,image}}}};
                break;
            case Profile.Gemini:
                header = "x-goog-api-key"; bearer = false;
                var parts = new object[]{new {text=prompt},new {inlineData=new {mimeType="image/jpeg",data=jpeg}}};
                body = new {contents=new[]{new {parts}},generationConfig=new {responseMimeType="application/json"}};
                break;
            case Profile.Custom:
                header = p.Header; bearer = p.Bearer;
                if (!Regex.IsMatch(header,@"^[A-Za-z0-9-]+$") || header.Equals("Host",StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Choose a valid authentication header.");
                var template = JsonNode.Parse(p.Template) as JsonObject ?? throw new Exception("Provide a JSON object.");
                var vars = new Dictionary<string,string>{{"$prompt",prompt},{"$model",p.Model},{"$jpeg",jpeg},{"$dataURL",url}};
                void Replace(JsonNode? node)
                {
                    if (node is JsonObject obj)
                        foreach (var field in obj.ToArray()) Replace(field.Value);
                    if (node is JsonArray arr)
                        foreach (var child in arr.ToArray()) Replace(child);
                    if (node is JsonValue v && v.TryGetValue<string>(out var k) && vars.TryGetValue(k,out var val))
                        node.ReplaceWith(val);
                }
                Replace(template);
                body=template;
                break;
            default:
                object content = p.Kind == Profile.Tools ? prompt : new[]{text,new {type="image_url",image_url=new {url}}};
                body = new {model=p.Model,messages=new[]{new {role="user",content}},response_format=new {type="json_object"}};
                break;
        }
        if (key != "") request.Headers.Add(header,(bearer ? "Bearer " : "")+key);
        request.Content = JsonContent.Create(body);
        return request;
    }

    public static Step Decode(Profile p,string data)
    {
        var root = JsonNode.Parse(data) ?? throw new Exception("Empty provider response.");
        JsonNode? node;
        if (p.Kind == Profile.Custom)
        {
            node = root;
            foreach (var part in p.Path.Split('.',StringSplitOptions.RemoveEmptyEntries))
                node = node is JsonArray && int.TryParse(part,out var i) ? node[i] : node?[part];
        }
        else if (p.Kind == Profile.Anthropic)
        {
            if (root["stop_reason"]?.ToString() == "max_tokens") throw new Exception("Incomplete response.");
            node = root["content"]?.AsArray().FirstOrDefault(n=>n?["type"]?.ToString()=="text")?["text"];
        }
        else if (p.Kind == Profile.Gemini)
        {
            var candidate = root["candidates"]?[0];
            if (candidate?["finishReason"]?.ToString() is string reason && reason != "STOP") throw new Exception("Incomplete response.");
            node = candidate?["content"]?["parts"]?[0]?["text"];
        }
        else
        {
            var first = root["choices"]?[0];
            if (first?["finish_reason"]?.ToString() is string reason && reason != "stop") throw new Exception("Incomplete response.");
            node = first?["message"]?["content"];
        }
        if (node == null) throw new Exception("Missing action in model response.");
        string json = Regex.Replace(node.ToString().Trim(),@"^" + "```" + @"(?:json)?\s*|```$","").Trim();
        return JsonSerializer.Deserialize<Step>(json,Options)?.Validate(p.Kind==Profile.Tools) ?? throw new Exception("Empty action.");
    }

    public static async Task<Step> Next(Profile p,string prompt,string image,CancellationToken token)
    {
        using var request = Request(p,Vault.Read(p.Account),prompt,image);
        using var response = await Http.SendAsync(request,token);
        response.EnsureSuccessStatusCode();
        return Decode(p,await response.Content.ReadAsStringAsync(token));
    }
}
