namespace Airglide;

// The Windows half of the client: saved keys come from Credential Manager and the planner speaks the Windows tools grammar.
sealed partial class Provider
{
    static Provider() { ReadKey = Vault.Read; }

    /// Asks a tools profile for one Windows tool step, from the request and the last tool output.
    public async Task<Step> Plan(string prompt, string context, CancellationToken token = default)
    {
        string instruction = Tools.Instructions + "\nLast output: " + context + "\nUser: " + prompt;
        using var request = Request(instruction, Array.Empty<byte>());
        return Decode(await Send(request, token), true);
    }
}
