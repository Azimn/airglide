using System.Net;
using System.Net.Sockets;

namespace Airglide;

/// How long Airglide waits for one model request, and what it says while it waits and when it stops waiting.
/// A model on this PC or the local network gets longer than a cloud service: it runs on whatever hardware is
/// there, and a small vision model on a CPU can need a minute for one screenshot.
static class ModelWait
{
    /// Cloud services return one action within seconds, reasoning models within about half a minute.
    public static readonly TimeSpan Cloud = TimeSpan.FromSeconds(90);
    /// Three times the minute a small local vision model needed for one screenshot on an 8-core PC.
    public static readonly TimeSpan Local = TimeSpan.FromSeconds(180);

    /// The limit for a profile's endpoint.
    public static TimeSpan Limit(Profile settings) => IsLocal(settings) ? Local : Cloud;

    public static bool IsLocal(Profile settings) =>
        Uri.TryCreate(settings.Endpoint.Trim().Replace("{model}", "model"), UriKind.Absolute, out var url) && IsLocal(url);

    /// True for this PC and the private network: loopback, private and link-local addresses, and local names.
    public static bool IsLocal(Uri url)
    {
        if (url.IsLoopback) return true;
        string host = url.DnsSafeHost.ToLowerInvariant();
        if (IPAddress.TryParse(host, out var address))
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
                return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
            byte[] part = address.GetAddressBytes();
            return part[0] == 10 || part[0] == 172 && part[1] is >= 16 and <= 31 || part[0] == 192 && part[1] == 168 ||
                part[0] == 169 && part[1] == 254 || part[0] == 100 && part[1] is >= 64 and <= 127;
        }
        return !host.Contains('.') || host.EndsWith(".local", StringComparison.Ordinal) || host.EndsWith(".lan", StringComparison.Ordinal) ||
            host.EndsWith(".internal", StringComparison.Ordinal) || host.EndsWith(".home.arpa", StringComparison.Ordinal);
    }

    /// What the bar says while a request is out. Only the seconds move: nothing streams back to show more.
    public static string Waiting(bool local, TimeSpan elapsed) =>
        (local ? "Local model is working · " : "Waiting for the model · ") + (int)elapsed.TotalSeconds + " s";

    /// What the person reads when a model took longer than its limit.
    public static string TimedOut(Profile settings, TimeSpan limit, bool picture)
    {
        string seconds = Math.Max(1, (int)Math.Round(limit.TotalSeconds)) + " s";
        if (!IsLocal(settings)) return $"{Profile.DisplayName(settings.Kind)} didn’t answer within {seconds}. Check your connection and try again.";
        return $"The local model took longer than {seconds}. " +
            (picture ? "A smaller model, or turning off Use screen context, answers faster on this PC." : "A smaller model answers faster on this PC.");
    }

    /// What the person reads when nothing listens at a local endpoint.
    public static string Unreachable(Uri url) =>
        $"Nothing answers at {url.GetLeftPart(UriPartial.Authority)}. Start your local model server, then try again.";
}
