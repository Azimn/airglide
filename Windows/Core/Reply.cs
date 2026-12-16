namespace Airglide;

record ReplyStyle(string? Color = null, double? Scale = null, bool? Bold = null, bool? Underline = null, bool? Italic = null)
{
    public ReplyStyle Apply(ReplyStyle edit)
    {
        string? ink = Color;
        if (edit.Color != null)
        {
            // Replies sit on a black pill, so near-black ink becomes white.
            if (Hex.TryParse(edit.Color,out var c))
                ink = c.R+c.G+c.B < 120 ? "#FFFFFF" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        return new(ink, Math.Clamp(edit.Scale ?? Scale ?? 1,.75,4), edit.Bold ?? Bold,
            edit.Underline ?? Underline,edit.Italic ?? Italic);
    }

    public static ReplyStyle? Edit(string words)
    {
        var match = Regex.Match(words, @"^(?:(?:okay|ok|please|actually|can you|could you|would you|write|make|show|that|this|it|the|text|reply|answer|in|really|way|much|a lot|more|change|to|color|turn|say|draw|do) )*(red|blue|green|pink|purple|white|yellow|#[0-9a-f]{6}|big(?:ger)?|larger|huge|smaller|tiny|bold|underline[d]?|italic[s]?|normal|reset|3x)(?: please)?$");
        return match.Groups[1].Value switch
        {
            "" => null,
            "bigger" or "big" or "larger" or "huge" or "3x" => new(Scale:3),
            "smaller" or "tiny" => new(Scale:.8),
            "normal" or "reset" => new("white",1,false,false,false),
            "bold" => new(Bold:true),
            "underline" or "underlined" => new(Underline:true),
            "italics" or "italic" => new(Italic:true),
            "red" => new("#FF334F"),
            "blue" => new("#65BFFF"),
            "green" => new("#75F4AE"),
            var name => new(name)
        };
    }
}
