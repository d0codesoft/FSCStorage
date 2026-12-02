using System.Net;
using Fsc.Client;

namespace fsc_adm_cli.Services;

public sealed class TransferRejectedException : HttpRequestException
{
    internal TransferRejectedException(string message, HttpResponseMessage response, string body)
        : base($"{message}. HTTP 429 TooManyRequests. {body}", null, HttpStatusCode.TooManyRequests)
    {
        RetryAfter = TransferRetry.RetryAfter(response);
        ErrorCode = TransferRetry.ErrorCode(body);
    }

    public TimeSpan? RetryAfter { get; }
    public string? ErrorCode { get; }
}

