// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Net;
using System.Text.Json;

namespace Fsc.Client;

/// <summary>Calculates retry delays and replays eligible storage reads after an HTTP 429 response.</summary>
internal static class TransferRetry
{
    /// <summary>Maximum number of attempts after the initial request permitted by client retry validation.</summary>
    public const int MaximumRetries = 10;
    /// <summary>Largest server delay the GET helper waits for before returning control to the caller.</summary>
    private static readonly TimeSpan MaximumDelay = TimeSpan.FromSeconds(30);

    /// <summary>Converts the server retry header to a nonnegative relative delay.</summary>
    /// <param name="response">HTTP response whose status, headers or content the operation reads.</param>
    /// <returns>The server delay, or null if the response supplies no retry hint.</returns>
    public static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var hint = response.Headers.RetryAfter;
        if (hint?.Delta is { } delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (hint?.Date is { } date)
        {
            var remaining = date - DateTimeOffset.UtcNow;
            return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }
        return null;
    }

    /// <summary>Uses the server delay if present, or computes jittered exponential backoff.</summary>
    /// <param name="attempt">One-based number used to compute the exponential backoff.</param>
    /// <param name="retryAfter">Server-provided wait duration, or null to calculate local backoff.</param>
    /// <returns>The wait duration to apply before making another attempt.</returns>
    public static TimeSpan Delay(int attempt, TimeSpan? retryAfter)
    {
        if (retryAfter is { } hint) return hint;
        var capMilliseconds = Math.Min(5000d, 200d * Math.Pow(2, Math.Clamp(attempt - 1, 0, MaximumRetries)));
        return TimeSpan.FromMilliseconds(capMilliseconds * (0.5 + Random.Shared.NextDouble() * 0.5));
    }

    /// <summary>Extracts the machine-readable error code from a JSON error body.</summary>
    /// <param name="body">HTTP error response body to parse for the machine-readable code.</param>
    /// <returns>The error code, or null if the body does not contain a valid code.</returns>
    public static string? ErrorCode(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("errorCode", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Sends fresh GET requests after eligible throttling responses without buffering the response body.</summary>
    /// <param name="client">Storage HTTP client used for this operation.</param>
    /// <param name="requestFactory">Factory that creates a new GET message for each attempt.</param>
    /// <param name="maxRetries">Maximum number of retries after the initial attempt, from zero through the client retry limit.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The final HTTP response. The caller owns and disposes it.</returns>
    /// <remarks>Each attempt owns its request. Intermediate throttled responses are disposed before waiting. A server delay above the supported limit is returned to the caller rather than shortened.</remarks>
    /// <exception cref="System.ArgumentOutOfRangeException">The retry count falls outside the supported range.</exception>
    public static async Task<HttpResponseMessage> SendGetAsync(HttpClient client, Func<HttpRequestMessage> requestFactory, int maxRetries, CancellationToken cancellationToken)
    {
        if (maxRetries < 0 || maxRetries > MaximumRetries) throw new ArgumentOutOfRangeException(nameof(maxRetries), $"Retry count must be between 0 and {MaximumRetries}.");
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var request = requestFactory();
            if (request.Method != HttpMethod.Get) throw new ArgumentException("Only GET requests can use automatic read retries.", nameof(requestFactory));
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt >= maxRetries) return response;
            var delay = Delay(attempt + 1, RetryAfter(response));
            // Do not shorten a server hint or wait without a practical upper bound. Let the caller schedule a later retry.
            if (delay > MaximumDelay) return response;
            response.Dispose();
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }
}
