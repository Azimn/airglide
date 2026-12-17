using System.Globalization;

namespace Airglide;

/// Chart data written as text, such as a table selected in another app.
static class ChartText
{
    public const string NoNumbers = "The selection has no numbers to chart. Select rows with a label and a number, such as “May 32”.";
    public const string RowCount = "Select two to eight rows with a label and a number each.";

    static string NoPair(string row) =>
        $"“{Characters.Prefix(Regex.Replace(row.Trim(), @"\s+", " "), 40)}” needs a label and a number. Select rows such as “May 32”.";

    const string Amount = @"[-+]?[$€£]?(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d+)?\s*%?";
    static readonly Regex amount = new(@"\A" + Amount + @"\z", RegexOptions.CultureInvariant);
    // A label, a separator and one number that ends the row: "May 32", "May, 32", "May: 1,234.5", "Live 45%".
    static readonly Regex pair = new(@"\A(?<label>.*?\S)(?:\s*[,;:|=]\s*|\s+)(?<value>" + Amount + @")\z", RegexOptions.CultureInvariant);

    /// A number as a table or a person writes it, with thousands commas, a currency sign or a percent sign.
    public static double? Number(string text)
    {
        string cell = text.Trim();
        if (!amount.IsMatch(cell)) return null;
        string digits = new(cell.Where(c => c is not (',' or '$' or '€' or '£' or '%') && !char.IsWhiteSpace(c)).ToArray());
        return double.TryParse(digits, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
            out double value) && double.IsFinite(value) ? value : null;
    }

    /// A selected table as a bar chart. Each row holds a label and a number, split by tabs, or by a comma,
    /// semicolon, colon or spaces before the number. A first row without a number is the heading, and the
    /// heading of the number column names the chart.
    public static Step Table(string text)
    {
        var lines = text.Split(new[] { '\n', '\r', '\u000B', '\u000C', '\u0085', (char)0x2028, (char)0x2029 },
            StringSplitOptions.RemoveEmptyEntries).Where(line => line.Trim().Length > 0).ToList();
        if (lines.Count == 0) throw new UserIssue("Select some text first.");
        if (!lines.Any(line => line.Any(char.IsAsciiDigit))) throw new UserIssue(NoNumbers);
        var rows = lines.Select(Cells).ToList();
        // The number column is the first after the labels with a number on every row below the first.
        int width = rows.Max(cells => cells.Length);
        int column = Enumerable.Range(1, width - 1).FirstOrDefault(index =>
            rows.Skip(1).All(cells => index < cells.Length && Number(cells[index]) != null));
        if (column == 0)
        {
            int first = lines[0].Any(char.IsAsciiDigit) ? 0 : 1;
            int missing = Enumerable.Range(first, rows.Count - first)
                .FirstOrDefault(index => rows[index].Length < 2 || Number(rows[index][1]) == null);
            throw new UserIssue(NoPair(lines[missing]));
        }
        // A first row without any number is the heading. Every other row needs its label and number.
        bool heading = rows[0].All(cell => Number(cell) == null);
        var data = rows.Skip(heading ? 1 : 0).ToList();
        if (data.FirstOrDefault(cells => cells[0].Length == 0 || Number(cells.ElementAtOrDefault(column) ?? "") == null) is { } bad)
            throw new UserIssue(NoPair(string.Join(" ", bad)));
        if (data.Count is < 2 or > 8) throw new UserIssue(RowCount);
        string? title = heading ? Heading(lines[0], rows[0], column) : null;
        return new Step("bar", Title: string.IsNullOrWhiteSpace(title) ? "Selected table" : title,
            Labels: data.Select(cells => cells[0]).ToArray(), Values: data.Select(cells => Number(cells[column])!.Value).ToArray());
    }

    // Tabs split a row into columns. Without tabs, the number at the end is split from the label before it.
    static string[] Cells(string line)
    {
        if (line.Contains('\t')) return line.Split('\t').Select(cell => cell.Trim()).ToArray();
        var match = pair.Match(line.Trim());
        return match.Success ? new[] { match.Groups["label"].Value.Trim(), match.Groups["value"].Value } : new[] { line.Trim() };
    }

    // The name of the number column from a heading split by tabs or commas, or else the whole heading.
    static string? Heading(string line, string[] cells, int column)
    {
        if (line.Contains('\t')) return cells.ElementAtOrDefault(column);
        string[] parts = Regex.Split(line.Trim(), @"\s*[,;|]\s*");
        return parts.Length == 1 ? parts[0] : parts.Length == column + 1 ? parts[column] : null;
    }
}
