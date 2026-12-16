namespace Airglide;

/// A request the conversation answers itself, without a model reading the screen.
abstract record ConversationTool
{
    public sealed record History(TaskOverviewSnapshot Snapshot) : ConversationTool;

    public bool ReadsSelection => false;

    /// What the person is asked to allow first, or nothing when no review is needed.
    public string? Review => this switch
    {
        History history => $"Show {history.Snapshot.Historical.Count} earlier tasks on screen",
        _ => null
    };

    public Result Perform(string prompt, Worker worker) => this switch
    {
        History history => new(history.Snapshot.FormattedReport(includeHistory: true)),
        _ => throw new UserIssue("That request isn’t available here.")
    };
}
