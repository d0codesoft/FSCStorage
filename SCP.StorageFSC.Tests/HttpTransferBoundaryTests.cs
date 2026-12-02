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

public sealed class HttpTransferBoundaryTests
{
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

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }
    private sealed class LifetimeFeature : IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; }
        public bool Aborted { get; private set; }
        public void Abort() => Aborted = true;
    }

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
