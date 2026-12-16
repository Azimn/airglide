namespace Airglide;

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

record Result(string Message, ReplyStyle? Style = null);
