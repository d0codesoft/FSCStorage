// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using SCP.StorageFSC.Controllers;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.Services;
using scp.filestorage.Controllers;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises request-body accounting, upload binding, and response behavior at HTTP transfer boundaries.
/// </summary>
public sealed class HttpTransferBoundaryTests
{
    /// <summary>
    /// Verifies that a transfer failure aborts the connection after response headers go out.
    /// </summary>
    [Fact]
    public async Task FailureAfterResponseStarted_AbortsConnection()
    {
        var context = new DefaultHttpContext();
        var lifetime = new LifetimeFeature();
        context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
        context.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
        var middleware = new ExceptionHandlingMiddleware(_ => throw new IOException("Simulated mid-response failure."), NullLogger<ExceptionHandlingMiddleware>.Instance);
        await middleware.InvokeAsync(context);
        Assert.True(lifetime.Aborted);
    }

    /// <summary>
    /// Reports that the response has started so a failure must use the abort path.
    /// </summary>
    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        /// <summary>
        /// Gets a value indicating that response headers have already been sent.
        /// </summary>
        public override bool HasStarted => true;
    }
    /// <summary>
    /// Captures requests to abort an HTTP exchange.
    /// </summary>
    private sealed class LifetimeFeature : IHttpRequestLifetimeFeature
    {
        /// <summary>
        /// Gets or sets the cancellation token exposed to the simulated request.
        /// </summary>
        public CancellationToken RequestAborted { get; set; }
        /// <summary>
        /// Gets whether the transfer handler aborted the simulated request.
        /// </summary>
        public bool Aborted { get; private set; }
        /// <summary>
        /// Records that the caller aborted the request.
        /// </summary>
        public void Abort() => Aborted = true;
    }

    /// <summary>
    /// Verifies that a known request length charges only the remaining bytes of the last block and none for end of stream.
    /// </summary>
    [Fact]
    public async Task RequestBody_KnownLengthDoesNotOverchargeFinalBlockOrEof()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000000, 1000000);
        using var inner = new MemoryStream(new byte[17]);
        var stream = new TransferRequestBodyStream(inner, limiter, 17);
        Assert.Equal(17, await stream.ReadAsync(new byte[100], TestContext.Current.CancellationToken));
        Assert.Equal(0, await stream.ReadAsync(new byte[100], TestContext.Current.CancellationToken));
        Assert.Equal(17, limiter.GetSnapshot().Upload.GrantedBytes);
    }

    /// <summary>
    /// Verifies that reading an exhausted request stream again consumes no additional bandwidth reservation.
    /// </summary>
    [Fact]
    public async Task RequestBody_RepeatedEofDoesNotObtainAnotherGrant()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000000, 1000000);
        using var inner = new MemoryStream(new byte[17]);
        var stream = new TransferRequestBodyStream(inner, limiter);
        var buffer = new byte[100];
        Assert.Equal(17, await stream.ReadAsync(buffer, TestContext.Current.CancellationToken));
        Assert.Equal(0, await stream.ReadAsync(buffer, TestContext.Current.CancellationToken));
        var granted = limiter.GetSnapshot().Upload.GrantedBytes;
        Assert.Equal(0, await stream.ReadAsync(buffer, TestContext.Current.CancellationToken));
        Assert.Equal(granted, limiter.GetSnapshot().Upload.GrantedBytes);
    }

    /// <summary>
    /// Verifies that upload actions bypass form value providers so the request can be streamed.
    /// </summary>
    [Fact]
    public void UploadActions_DoNotBindOrBufferForms()
    {
        var methods = new[]
        {
            typeof(FileStorageController).GetMethod(nameof(FileStorageController.Upload))!,
            typeof(MultipartController).GetMethod(nameof(MultipartController.UploadPart))!,
            typeof(MultipartController).GetMethod(nameof(MultipartController.UploadPartByRoute))!
        };
        foreach (var method in methods)
        {
            Assert.DoesNotContain(method.GetParameters(), p => typeof(IFormFile).IsAssignableFrom(p.ParameterType));
            Assert.DoesNotContain(method.GetParameters(), p => p.GetCustomAttributes(typeof(FromFormAttribute), true).Length > 0);
        }
    }

    /// <summary>
    /// Verifies that transfer capacity rejection returns HTTP 429 and leaves the Retry-After header absent.
    /// </summary>
    /// <param name="direction">Capacity direction encoded in the rejection.</param>
    /// <param name="code">Expected API error code for that direction.</param>
    [Theory]
    [InlineData(TransferDirection.Upload, "UploadConcurrencyLimitExceeded")]
    [InlineData(TransferDirection.Download, "DownloadConcurrencyLimitExceeded")]
    public async Task ConcurrencyRejection_Is429WithoutInventedRetryAfter(TransferDirection direction, string code)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var middleware = new ExceptionHandlingMiddleware(_ => throw new TransferLimitExceededException(direction, "concurrency"), NullLogger<ExceptionHandlingMiddleware>.Instance);
        await middleware.InvokeAsync(context);
        Assert.Equal(429, context.Response.StatusCode);
        Assert.False(context.Response.Headers.ContainsKey("Retry-After"));
        context.Response.Body.Position = 0;
        using var result = await JsonDocument.ParseAsync(context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(code, result.RootElement.GetProperty("errorCode").GetString());
    }
}
