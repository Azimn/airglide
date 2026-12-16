namespace Airglide;

class Worker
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
