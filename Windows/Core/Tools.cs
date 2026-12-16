using System.Globalization;

namespace Airglide;

/// The platform-neutral half of the local tools: the planner contract, the spoken
/// grammar, chart data and the files each result leaves behind. Tools.cs beside
/// the project opens the windows.
partial class Tools
{
    public const string Instructions = """
    You operate Windows apps. Choose ONE action based on the latest user request.
    Output only one JSON object matching one of the examples. Replace example content with user data.
    Bar chart: {"action":"bar","title":"Visitors","labels":["Mon","Tue"],"values":[40,90]}
    Donut or pie chart: {"action":"donut","title":"Visits","labels":["North","South"],"values":[80,20]}
    For a chart revision preserve the title, labels and values unless the user changes them.
    Write or summarize in Notepad: {"action":"document","title":"Title","text":"Actual complete prose for the requested document."}
    Use previous data for follow-ups. Include only supplied facts. Omit invented dates, signatures, placeholders and markdown.
    Show files or folder in File Explorer: {"action":"reveal"}
    Use Calculator: {"action":"calculate","text":"45*9"} (digits and + - * / only, no equals).
    Other: {"action":"answer","text":"Short reply"}
    """;

    /// What the bar says while a tool runs.
    public static string Progress(string action) => action switch
    {
        "bar" or "donut" => "Drawing chart",
        "document" or "summary" => "Writing in Notepad",
        "reveal" => "Opening files in File Explorer",
        "calculate" => "Entering calculation",
        _ => "Answering"
    };

    public static string Downloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// Tests point this at a scratch folder.
    public static string? OutputFolder { get; set; }

    /// Where charts, notes, captures and drawings are saved.
    public static string AirglideOutputFolder()
    {
        string directory = OutputFolder ?? Path.Combine(Downloads, "Airglide");
        Directory.CreateDirectory(directory);
        return directory;
    }

    public static Step? Direct(string words)
    {
        var note = Regex.Match(words, @"(?i)^(?:please )?write a note (?:saying|that says) +");
        if (note.Success) return new("document", Title: "Notes", Text: words[note.Length..]);
        switch (words.ToLowerInvariant().Trim('.', '!', '?', ' '))
        {
            case "show my files": case "show the files": case "show in explorer": case "show in file explorer":
            case "show my files in explorer": case "show my files in file explorer":
                return new("reveal");
            case "make it a donut chart": case "change it to a donut chart": case "make it a pie chart":
                return new("donut");
            case "make it a bar chart": case "change it to a bar chart":
                return new("bar");
        }

        string clean = Regex.Replace(words.Trim().TrimEnd('.', '!', '?'), @"^(?i:(?:please |can you |could you )+)", "");
        string s = clean.ToLowerInvariant();
        if (Regex.IsMatch(s, @"^(show (my |the )?files( in (file )?explorer)?|show in explorer|open (file )?explorer)$")) return new("reveal");
        var document = Regex.Match(clean, @"(?i)^(?:create (?:a )?(?:note|document)|write (?:a )?(?:note|document)|write in notepad)[: ]+(.+)$");
        if (document.Success) return new("document", Text: document.Groups[1].Value);
        if (s is "summarize the chart" or "write a summary in notepad" or "write a summary of the chart")
            return new("summary");
        string expression = Regex.Replace(s, @"^(calculate|what is|what's) ", "")
            .Replace("times", "*").Replace("multiplied by", "*").Replace("×", "*").Replace("x", "*")
            .Replace("divided by", "/").Replace("÷", "/").Replace("plus", "+").Replace("minus", "-").Replace("−", "-").Replace(" ", "");
        if (IsExpression(expression)) return new("calculate", Text: expression);
        var match = Regex.Match(clean, @"(?i)^(?:(?:draw|make|create|show|change|turn) (?:it )?(?:to |into )?(?:a )?)?(bar|donut|doughnut|pie) chart(?: (?:of |for |with )?(.+))?$");
        if (!match.Success) return null;
        string kind = match.Groups[1].Value.Equals("bar", StringComparison.OrdinalIgnoreCase) ? "bar" : "donut";
        string data = match.Groups[2].Value;
        if (data == "") return new(kind);
        var pairs = Regex.Matches(data, @"([\p{L}][\p{L} _-]*?)\s*[:=]?\s+(\d+(?:\.\d+)?)");
        if (pairs.Count < 2) return null;
        return new(kind, Labels: pairs.Select(m => Regex.Replace(m.Groups[1].Value, @"^and ", "")).ToArray(),
            Values: pairs.Select(m => double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)).ToArray());
    }

    static bool IsExpression(string expression) =>
        expression.Length <= 32 && Regex.IsMatch(expression, @"\A[0-9]+([+*/-][0-9]+)+\z");

    /// Removes spaces and accepts only whole numbers joined by + - * /.
    public static string Expression(string text)
    {
        string expression = text.Replace(" ", "");
        if (!IsExpression(expression)) throw new UserIssue("Use whole numbers and +, −, × or ÷.");
        return expression;
    }

    public static decimal Calculate(string expression) => Calculator.Value(Expression(expression));

    /// Fills in whatever a chart request leaves out from the chart before it.
    public static Step Data(Step step, Step? prior)
    {
        var chart = new ChartData(step, prior == null ? null : new ChartData(prior, null));
        return step with { Title = chart.Title, Labels = chart.Labels, Values = chart.Values };
    }

    public string Context { get; private set; } = "";
    string? folder;
    ChartData? lastChart;
    (string Url, string Hash)? chartFile;
    public DraftTransfer? LastChartDraft { get; private set; }
    public Step? LastOutput { get; private set; }

    /// The folder this conversation saves into, once it has saved something.
    public string? Folder => folder;
    public ChartData? LastChart => lastChart;
    public string? ChartFile => chartFile?.Url;

    public Tools Fork()
    {
        var copy = (Tools)MemberwiseClone();
        copy.LastChartDraft = null;
        Forked(copy);
        return copy;
    }

    partial void Forked(Tools copy);

    /// Saves an unsent email with the last chart inline. Nothing is sent.
    public DraftTransfer DraftChart(string recipient)
    {
        if (chartFile is not var (url, hash) || lastChart == null || folder == null || !File.Exists(url) ||
            VisualGeometry.Sha256Hex(File.ReadAllBytes(url)) != hash)
            throw new UserIssue("Create a chart first, or render it again if the file changed.");
        var draft = MailDraftBuilder.WriteUnsentDraft(recipient, lastChart.Title, "Here is the chart for review.",
            url, "image/png", true, new HashSet<string>(), folder);
        if (draft.AttachmentSHA256 != hash)
        {
            try { File.Delete(draft.DraftURL); } catch (IOException) { }
            throw new UserIssue("Chart changed. Render it again.");
        }
        LastChartDraft = draft;
        return draft;
    }

    /// The chart a request describes, completed from the previous chart. Nothing changes yet.
    public ChartData Chart(Step command) => new(command, lastChart);

    /// Saves a rendered chart and makes it the one that revisions and drafts refer to.
    public string KeepChart(Step command, ChartData chart, byte[] png)
    {
        string url = Save(png, command.Action == "bar" ? "Bar chart" : "Donut chart", "png");
        lastChart = chart;
        chartFile = (url, VisualGeometry.Sha256Hex(png));
        LastChartDraft = null;
        LastOutput = command with { Title = chart.Title, Labels = chart.Labels, Values = chart.Values };
        Context = Json.Encode(chart);
        return url;
    }

    /// Saves a note as UTF-8 text and returns its title and file.
    public (string Title, string Url) KeepDocument(Step command)
    {
        if (string.IsNullOrEmpty(command.Text)) throw new UserIssue("No document text received.");
        string title = Prefix(command.Title ?? "Notes", 80);
        string url = Save(new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(title + "\r\n\r\n" +
            command.Text.ReplaceLineEndings("\r\n"))).ToArray(), "Notes", "txt");
        LastOutput = command with { Title = title };
        Context = Prefix(title + "\n" + command.Text, 1800);
        return (title, url);
    }

    /// Checks a calculation and remembers it. Returns the expression and the answer line.
    public (string Expression, string Result) KeepCalculation(Step command)
    {
        string expression = Expression(command.Text ?? "");
        string result = Calculator.Evaluate(expression);
        Context = expression;
        LastOutput = null;
        return (expression, result);
    }

    public string KeepAnswer(Step command)
    {
        LastOutput = command;
        return string.IsNullOrEmpty(command.Text) ? "Try a chart, a document or a calculation." : command.Text;
    }

    /// The last chart as a note: the leader, the total and every row.
    public Step Summary()
    {
        if (lastChart == null) throw new UserIssue("Make a chart first.");
        var (labels, values) = (lastChart.Labels, lastChart.Values);
        int high = Array.IndexOf(values, values.Max());
        return new("document", Title: lastChart.Title,
            Text: $"{labels[high]} leads at {ChartData.Number(values[high])}. Total: {ChartData.Number(values.Sum())}.\n\n" +
                string.Join("\n", labels.Zip(values, (label, value) => $"{label}    {ChartData.Number(value)}")));
    }

    public string RevealFolder() => folder ?? throw new UserIssue("Create a chart or document first.");

    string Save(byte[] bytes, string name, string ext)
    {
        if (folder == null)
        {
            string directory = Path.Combine(AirglideOutputFolder(), "Airglide " + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(directory);
            folder = directory;
        }
        string url = Path.Combine(folder, $"{name} {Guid.NewGuid().ToString("N")[..4]}.{ext}");
        using var file = new FileStream(url, FileMode.CreateNew, FileAccess.Write);
        file.Write(bytes);
        return url;
    }

    static string Prefix(string text, int count) => text.Length <= count ? text : text[..count];
}
