using System.Globalization;
using System.Text.Json.Serialization;

namespace Airglide;

// A mirror of the limit types the client reports through, until the review port brings the full file.

enum AllowanceBucket { FiveHour, Weekly, Requests, Tokens }

enum CreditState { Unknown, None, Available, UsingCredits, Exhausted }

enum ProviderMetadataProvenance { ProviderHeaders, ProviderErrorBody, UsageEndpoint, LocalEstimate }

record TransportFailure(TransportFailure.FailureKind Kind, int? StatusCode, string Message, bool Retryable)
{
    public enum FailureKind { Offline, Timeout, TlsOrHost, Cancelled, Authentication, ServerError, MalformedResponse, Unknown }
}

record ProviderLimitMetadata(string Provider, int StatusCode, double? RetryAfterSeconds, int? RequestsLimit,
    int? RequestsRemaining, string? RequestsReset, int? TokensLimit, int? TokensRemaining, string? TokensReset,
    string? ErrorCode, string SanitizedMessage, ProviderMetadataProvenance Provenance)
{
    static int? Percent(int? limit, int? remaining)
    {
        if (limit is not > 0 || remaining is not int left) return null;
        int used = limit.Value - Math.Min(limit.Value, Math.Max(0, left));
        return (int)Math.Floor((double)used / limit.Value * 100.0);
    }

    [JsonIgnore] public int? RequestUsagePercent => Percent(RequestsLimit, RequestsRemaining);
    [JsonIgnore] public int? TokenUsagePercent => Percent(TokensLimit, TokensRemaining);

    [JsonIgnore] public (AllowanceBucket Bucket, int Percent)? HighestReportedUsage
    {
        get
        {
            (AllowanceBucket Bucket, int Percent)? best = null;
            if (RequestUsagePercent is int requests) best = (AllowanceBucket.Requests, requests);
            if (TokenUsagePercent is int tokens && (best == null || tokens >= best.Value.Percent)) best = (AllowanceBucket.Tokens, tokens);
            return best;
        }
    }

    [JsonIgnore] public bool IsQuotaExhaustedCode => ErrorCode?.ToLowerInvariant() is
        "insufficient_quota" or "billing_hard_limit_reached" or "quota_exceeded" or "out_of_usage" or "credit_balance_too_low";

    [JsonIgnore] public bool IsRateLimitCode => ErrorCode?.ToLowerInvariant() is
        "rate_limit_exceeded" or "rate_limit_error" or "resource_exhausted" or "too_many_requests" or "tokens_exceeded";
}

record ProviderLimitState(ProviderLimitState.StateKind Kind, AllowanceBucket? Bucket, int? UsagePercent, CreditState CreditState,
    double? RetryAfterSeconds, string Message, ProviderLimitMetadata? Metadata, bool CanResumeWithContinue)
{
    public enum StateKind { RateLimited, QuotaExhausted, ThresholdPaused, UsingCreditsWarning }
}

/// The outcomes a provider request can end in. The review port adds the consent and review cases.
abstract record ExecutionOutcome
{
    public sealed record ProviderQuota(ProviderLimitState State) : ExecutionOutcome;
    public sealed record TransportFailed(TransportFailure Failure) : ExecutionOutcome;
    public sealed record Success(string Detail) : ExecutionOutcome;
}

static class ProviderLimitSanitizer
{
    static readonly (string Pattern, string Replacement)[] redactionPatterns =
    {
        (@"(?i)\bbearer\s+[A-Za-z0-9._\-~+/]+=*", "Bearer [redacted]"),
        (@"\bsk-(?:proj-|ant-|live-|test-)?[A-Za-z0-9_\-]{12,}", "[redacted-key]"),
        (@"\bAIza[0-9A-Za-z\-_]{20,}", "[redacted-key]"),
        (@"(?i)\b(?:api[_-]?key|x-api-key|x-goog-api-key|authorization|token|secret)\s*[:=]\s*[^\s,;""']+", "[redacted-credential]"),
        (@"(?i)https?://[^/\s:@]+:[^/\s@]+@", "https://[redacted]@"),
        (@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b", "[redacted-email]")
    };

    public static string Sanitize(string raw, int maxLength = 220)
    {
        string text = Regex.Replace(raw, @"[\r\n\t]+", " ");
        text = new string(text.Where(c => !char.IsControl(c)).ToArray());
        foreach (var (pattern, replacement) in redactionPatterns) text = Regex.Replace(text, pattern, replacement);
        text = Regex.Replace(text, @"\s+", " ").Trim();
        var info = new StringInfo(text);
        if (info.LengthInTextElements > maxLength) text = info.SubstringByTextElements(0, maxLength).Trim() + "…";
        return text;
    }
}

static class ProviderLimitParser
{
    public static ProviderLimitMetadata ExtractMetadata(HttpResponseMessage response, byte[] data, string provider,
        DateTimeOffset? now = null)
    {
        var headers = LowercaseHeaders(response);
        double? retryAfter = ParseRetryAfter(headers.GetValueOrDefault("retry-after"), now ?? DateTimeOffset.UtcNow);

        int? requestsLimit = IntHeader(headers, "x-ratelimit-limit-requests", "anthropic-ratelimit-requests-limit", "x-ratelimit-limit");
        int? requestsRemaining = IntHeader(headers, "x-ratelimit-remaining-requests", "anthropic-ratelimit-requests-remaining", "x-ratelimit-remaining");
        string? requestsReset = StringHeader(headers, "x-ratelimit-reset-requests", "anthropic-ratelimit-requests-reset", "x-ratelimit-reset");
        int? tokensLimit = IntHeader(headers, "x-ratelimit-limit-tokens", "anthropic-ratelimit-tokens-limit");
        int? tokensRemaining = IntHeader(headers, "x-ratelimit-remaining-tokens", "anthropic-ratelimit-tokens-remaining");
        string? tokensReset = StringHeader(headers, "x-ratelimit-reset-tokens", "anthropic-ratelimit-tokens-reset");

        var (code, message) = ParseErrorBody(data);
        bool hasRateHeaders = requestsLimit != null || requestsRemaining != null || tokensLimit != null ||
            tokensRemaining != null || retryAfter != null;

        return new ProviderLimitMetadata(provider, (int)response.StatusCode, retryAfter, requestsLimit, requestsRemaining,
            requestsReset, tokensLimit, tokensRemaining, tokensReset,
            code == null ? null : ProviderLimitSanitizer.Sanitize(code, 64),
            ProviderLimitSanitizer.Sanitize(message ?? ""),
            hasRateHeaders ? ProviderMetadataProvenance.ProviderHeaders : ProviderMetadataProvenance.ProviderErrorBody);
    }

    public static ExecutionOutcome Classify(HttpResponseMessage response, byte[] data, string provider, DateTimeOffset? now = null)
    {
        int status = (int)response.StatusCode;
        if (status is >= 200 and <= 299) return new ExecutionOutcome.Success($"HTTP {status}");

        var metadata = ExtractMetadata(response, data, provider, now);
        bool silent = metadata.SanitizedMessage == "";

        if (status == 402 || metadata.IsQuotaExhaustedCode)
        {
            string detail = silent ? $"{provider} quota exhausted. Add credits or wait for reset."
                : $"{provider} quota exhausted: {metadata.SanitizedMessage}";
            return new ExecutionOutcome.ProviderQuota(new ProviderLimitState(ProviderLimitState.StateKind.QuotaExhausted,
                metadata.HighestReportedUsage?.Bucket, 100, CreditState.Exhausted, metadata.RetryAfterSeconds, detail, metadata, false));
        }

        if (status == 429 || metadata.IsRateLimitCode)
        {
            string retryHint;
            if (metadata.RetryAfterSeconds is > 0)
                retryHint = $" Retry after {(int)Math.Ceiling(metadata.RetryAfterSeconds.Value)}s.";
            else if ((metadata.RequestsReset ?? metadata.TokensReset) is { Length: > 0 } reset)
                retryHint = $" Resets in {ProviderLimitSanitizer.Sanitize(reset, 40)}.";
            else
                retryHint = " Wait briefly before retrying.";
            string detail = silent ? $"{provider} rate limit reached (HTTP {status}).{retryHint}"
                : $"{provider} rate limit reached: {metadata.SanitizedMessage}.{retryHint}";
            return new ExecutionOutcome.ProviderQuota(new ProviderLimitState(ProviderLimitState.StateKind.RateLimited,
                metadata.HighestReportedUsage?.Bucket ?? AllowanceBucket.Requests, metadata.HighestReportedUsage?.Percent,
                CreditState.Unknown, metadata.RetryAfterSeconds, detail, metadata, true));
        }

        if (status is 401 or 403)
            return Failure(TransportFailure.FailureKind.Authentication, status,
                $"{provider} rejected credentials (HTTP {status}). Check your API key and permissions in Manage Models.", false);

        if (status is >= 500 and <= 599)
            return Failure(TransportFailure.FailureKind.ServerError, status,
                silent ? $"{provider} server error (HTTP {status}). Try again shortly."
                    : $"{provider} server error (HTTP {status}): {metadata.SanitizedMessage}", true);

        return Failure(TransportFailure.FailureKind.Unknown, status,
            silent ? $"{provider} returned HTTP {status}. Check endpoint, model and key."
                : $"{provider} returned HTTP {status}: {metadata.SanitizedMessage}", false);
    }

    public static ExecutionOutcome Classify(Exception error, string provider)
    {
        if (error is TimeoutException || error is OperationCanceledException { InnerException: TimeoutException })
            return Failure(TransportFailure.FailureKind.Timeout, null,
                $"{provider} timed out. Check your connection and try again.", true);
        if (error is OperationCanceledException)
            return Failure(TransportFailure.FailureKind.Cancelled, null, "Request cancelled.", true);
        if (error is HttpRequestException http)
        {
            switch (http.HttpRequestError)
            {
                case HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError
                    or HttpRequestError.ProxyTunnelError:
                    return System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()
                        ? Failure(TransportFailure.FailureKind.TlsOrHost, null,
                            $"Could not reach {provider} securely. Check the endpoint URL.", false)
                        : Failure(TransportFailure.FailureKind.Offline, null,
                            $"No network connection while contacting {provider}.", true);
                case HttpRequestError.ResponseEnded:
                    return Failure(TransportFailure.FailureKind.Offline, null,
                        $"No network connection while contacting {provider}.", true);
                default:
                    return Failure(TransportFailure.FailureKind.Unknown, null, ProviderLimitSanitizer.Sanitize(http.Message), true);
            }
        }
        return Failure(TransportFailure.FailureKind.Unknown, null, ProviderLimitSanitizer.Sanitize(error.Message), false);
    }

    public static UserIssue? UserIssue(ExecutionOutcome outcome) => outcome switch
    {
        ExecutionOutcome.ProviderQuota quota => new(quota.State.Message),
        ExecutionOutcome.TransportFailed failed => new(failed.Failure.Message),
        _ => null
    };

    static ExecutionOutcome Failure(TransportFailure.FailureKind kind, int? status, string message, bool retryable) =>
        new ExecutionOutcome.TransportFailed(new TransportFailure(kind, status, message, retryable));

    static Dictionary<string, string> LowercaseHeaders(HttpResponseMessage response)
    {
        var result = new Dictionary<string, string>();
        foreach (var header in response.Headers.Concat(response.Content.Headers))
            result[header.Key.ToLowerInvariant()] = string.Join(", ", header.Value);
        return result;
    }

    static int? IntHeader(Dictionary<string, string> headers, params string[] keys)
    {
        foreach (string key in keys)
            if (headers.TryGetValue(key, out var value) &&
                int.TryParse(value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int parsed)) return parsed;
        return null;
    }

    static string? StringHeader(Dictionary<string, string> headers, params string[] keys)
    {
        foreach (string key in keys)
            if (headers.TryGetValue(key, out var value) && value.Trim() != "") return value.Trim();
        return null;
    }

    static double? ParseRetryAfter(string? raw, DateTimeOffset now)
    {
        string? value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)) return Math.Max(0, seconds);
        if (DateTimeOffset.TryParseExact(value, "ddd, dd MMM yyyy HH:mm:ss 'GMT'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var date)) return Math.Max(0, (date - now).TotalSeconds);
        return null;
    }

    static (string? Code, string? Message) ParseErrorBody(byte[] data)
    {
        if (data.Length == 0) return (null, null);
        JsonObject? root;
        try { root = JsonNode.Parse(data) as JsonObject; }
        catch (JsonException) { return (null, null); }
        if (root == null) return (null, null);
        static string? Text(JsonNode? node) =>
            node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
        if (root["error"] is JsonObject error)
            return (Text(error["code"]) ?? Text(error["type"]) ?? Text(error["status"]), Text(error["message"]));
        return (Text(root["code"]) ?? Text(root["type"]), Text(root["message"]) ?? Text(root["detail"]));
    }
}
