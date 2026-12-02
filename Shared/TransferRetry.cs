using System.Net;
using System.Text.Json;

namespace Fsc.Client;

internal static class TransferRetry
{
    public const int MaximumRetries = 10;
    private static readonly TimeSpan MaximumDelay = TimeSpan.FromSeconds(30);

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

    public static TimeSpan Delay(int attempt, TimeSpan? retryAfter)
    {
        if (retryAfter is { } hint) return hint;
        var capMilliseconds = Math.Min(5000d, 200d * Math.Pow(2, Math.Clamp(attempt - 1, 0, MaximumRetries)));
        return TimeSpan.FromMilliseconds(capMilliseconds * (0.5 + Random.Shared.NextDouble() * 0.5));
    }

    public static string? ErrorCode(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("errorCode", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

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
