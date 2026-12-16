using System.Net.Http.Json;

namespace Airglide;

static class Provider
{
    public static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
        { Timeout=TimeSpan.FromSeconds(90), MaxResponseContentBufferSize=16*1024*1024 };
    static readonly JsonSerializerOptions Options = Airglide.Json.Options;
    public static string Json(object value) => Airglide.Json.Encode(value);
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
