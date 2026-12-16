namespace Airglide;

// Mirror of the Mac `Assignment` in Worker.swift, kept here until the workers port lands.
sealed record Assignment
{
    // ICU's whitespace class and word boundary, spelled out so .NET matches the same text.
    const string S = @"[\t\n\f\r\p{Z}]";
    const string W = @"[\p{L}\p{M}\p{Nd}\p{Nl}\p{Pc}‌‍]";
    const string B = "(?:(?<=" + W + ")(?!" + W + ")|(?<!" + W + ")(?=" + W + "))";
    const string Sep = @"[,.\t\n\f\r\p{Z}]";
    const string Tail = @"[,.\t\n\f\r\p{Z}:–—-]*";
    const RegexOptions Options = RegexOptions.CultureInvariant;

    static readonly Regex keepPattern = new(
        "(?i)^(?:(?:please|hey|okay|ok|and)" + Sep + "+)*(?:keep" + S + "+[a-z]+ing|don['’]t" + S + "+stop(?:" + S
        + "+[a-z]+ing)?|do" + S + "+not" + S + "+stop(?:" + S + "+[a-z]+ing)?)(?:" + S + "+(?:that|this|it))?(?:" + S
        + "+though)?" + B + Tail + "(?:(?:and|but)" + S + "+)?", Options);
    static readonly Regex cue = new(
        "(?i)^(?:(?:hey|okay|ok|and)" + Sep + "+)*(?:while (?:you(?:['’]re| are) (?:doing|working on)|you do|you work on) (?:that|this)"
        + "|in parallel|meanwhile|also|at the same time|another task|new task|second task|on the side|separately"
        + "|in the background|/parallel)" + B + Tail + "(?:(?:can|could|would) (?:you|u) (?:also )?)?", Options);
    static readonly Regex too = new(@"(?i)[, ]+too[?!.]*(?=(?:\r\n|[\n\r\u0085  ])?\z)", Options);

    public string Prompt { get; }
    public bool Parallel { get; }
    public bool KeepExistingRunning { get; }

    public Assignment(string input)
    {
        string text = input.Trim();
        var keepPrefix = keepPattern.Match(text);
        if (keepPrefix.Success)
        {
            string remainder = text[(keepPrefix.Index + keepPrefix.Length)..].Trim();
            KeepExistingRunning = true;
            Prompt = remainder.Length == 0 ? text : remainder;
            Parallel = remainder.Length != 0;
            return;
        }
        var prefix = cue.Match(text);
        if (!prefix.Success)
        {
            Prompt = text;
            return;
        }
        string task = too.Replace(text[(prefix.Index + prefix.Length)..], "").Trim();
        Prompt = task.Length == 0 ? text : task;
        Parallel = task.Length != 0;
        KeepExistingRunning = task.Length != 0;
    }
}
