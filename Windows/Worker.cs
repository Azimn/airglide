namespace Airglide;

// The Windows packages one worker owns. Core keeps the task state.
sealed partial class Worker
{
    public Tools Tools = new();
    public SideDesk? Side { get; set; }

    partial void ForkPackages(Worker source)
    {
        Tools = source.Tools.Fork();
    }

    partial void CloseSide()
    {
        Side?.Close();
    }
}

partial class Bar
{
    // The bar's own view of a worker until it moves to the shared task state.
    sealed class Worker
    {
        public string Prompt = "", Status = "";
        public List<string> History = new();
        public Tools Tools = new();
        public SideDesk? Side;
        public CancellationTokenSource? Job;
        public string Reply = "";
        public ReplyStyle Style = new();
        public bool Busy => Job != null;
        public Worker Fork() => new() { History = new(History), Tools = Tools.Fork(), Reply = Reply, Style = Style };
    }
}
