// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Net;
using System.Net.Http.Headers;
using fsc_adm_cli.Services;
using scp_fs_cli.Infrastructure;
using scp_fs_cli.Services;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises client transfer retry policy, response parsing, and the distinction between replay-safe and ambiguous requests.
/// </summary>
public sealed class TransferClientRetryTests
{
    /// <summary>
    /// Verifies that a throttled single-file upload reports the typed error and server retry delay without repeating the POST.
    /// </summary>
    [Fact]
    public async Task WholeUpload_ReportsTyped429AndRetryAfterWithoutReplayingPost()
    {
        var calls = 0;
        using var handler = new Handler(_ => { calls++; return Limit(7); });
        using var client = new FscFileStorageClient(new ClientConfig("https://storage.example", "secret", Guid.NewGuid()), handler);
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "payload", TestContext.Current.CancellationToken);
            var error = await Assert.ThrowsAsync<scp_fs_cli.Services.TransferRejectedException>(() =>
                client.UploadWholeFileAsync(new FileInfo(path), null, null, _ => { }, TestContext.Current.CancellationToken));
            Assert.Equal(TimeSpan.FromSeconds(7), error.RetryAfter);
            Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
            Assert.Equal("UploadConcurrencyExceeded", error.ErrorCode);
            Assert.Equal(1, calls);
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// Verifies that read retries respect their attempt limit and preserve the absence of a server-specified retry delay.
    /// </summary>
    [Fact]
    public async Task Read_Retries429WithinConfiguredLimit_AndDoesNotInventRetryAfter()
    {
        var calls = 0;
        using var handler = new Handler(_ => { calls++; return Limit(); });
        using var client = new FscFileStorageClient(new ClientConfig("https://storage.example", "secret", Guid.NewGuid()), handler) { MaxReadRetries = 1 };
        var error = await Assert.ThrowsAsync<scp_fs_cli.Services.TransferRejectedException>(() =>
            client.GetMultipartStatusAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        Assert.Null(error.RetryAfter);
        Assert.Equal(2, calls);
    }

    /// <summary>
    /// Verifies that canceling a read during its retry wait prevents the next request.
    /// </summary>
    [Fact]
    public async Task Read_RetryAfterCancellation_DoesNotSendAnotherRequest()
    {
        var calls = 0;
        using var cancellation = new CancellationTokenSource();
        using var handler = new Handler(_ => { calls++; cancellation.Cancel(); return Limit(1); });
        using var client = new FscFileStorageClient(new ClientConfig("https://storage.example", "secret", Guid.NewGuid()), handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetMultipartStatusAsync(Guid.NewGuid(), cancellation.Token));
        Assert.Equal(1, calls);
    }

    /// <summary>
    /// Verifies that an administrator download can retry the GET and stream its successful response to the destination.
    /// </summary>
    [Fact]
    public async Task AdminDownload_StreamsIntoDestinationAndRetriesOnlyGet()
    {
        var calls = 0;
        using var handler = new Handler(request => {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("secret", request.Headers.GetValues("X-Api-Key").Single());
            calls++;
            return calls == 1 ? Limit(0) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("payload") };
        });
        using var client = new FscAdminApiClient("https://storage.example", "", null, null, null, false, handler);
        using var destination = new MemoryStream();
        await client.DownloadFileToAsync("secret", Guid.NewGuid(), destination, TestContext.Current.CancellationToken);
        Assert.Equal("payload", System.Text.Encoding.UTF8.GetString(destination.ToArray()));
        Assert.Equal(2, calls);
        Assert.True(destination.CanWrite);
    }

    /// <summary>
    /// Verifies that a throttled administrator upload does not automatically resend the body.
    /// </summary>
    [Fact]
    public async Task AdminUpload429_IsNotReplayed()
    {
        var calls = 0;
        using var handler = new Handler(_ => { calls++; return Limit(); });
        using var client = new FscAdminApiClient("https://storage.example", "", null, null, null, false, handler);
        await Assert.ThrowsAsync<fsc_adm_cli.Services.TransferRejectedException>(() =>
            client.UploadBytesAsync("secret", "file.bin", new byte[8], null, null, TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
    }

    /// <summary>
    /// Verifies that a retry delay beyond policy is reported as supplied and does not trigger a wait or another request.
    /// </summary>
    [Fact]
    public async Task ExcessiveServerRetryAfter_IsReportedWithoutShorteningOrWaiting()
    {
        var calls = 0;
        using var handler = new Handler(_ => { calls++; return Limit(120); });
        using var client = new FscFileStorageClient(new ClientConfig("https://storage.example", "secret", Guid.NewGuid()), handler);
        var error = await Assert.ThrowsAsync<scp_fs_cli.Services.TransferRejectedException>(() =>
            client.GetMultipartStatusAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        Assert.Equal(TimeSpan.FromMinutes(2), error.RetryAfter);
        Assert.Equal(1, calls);
    }

    /// <summary>
    /// Verifies that an invalid retry policy is rejected before sending a request.
    /// </summary>
    /// <param name="limit">Retry count supplied to the client.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(11)]
    public async Task InvalidRetryLimit_RejectsBeforeRequest(int limit)
    {
        var calls = 0;
        using var handler = new Handler(_ => { calls++; return Limit(); });
        using var client = new FscFileStorageClient(new ClientConfig("https://storage.example", "secret", Guid.NewGuid()), handler) { MaxReadRetries = limit };
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetMultipartStatusAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        Assert.Equal(0, calls);
    }

    /// <summary>
    /// Verifies that the client uses the multipart bounds reported by the server.
    /// </summary>
    [Fact]
    public async Task MultipartCapabilities_ReadsPublishedPolicyWithoutHardcodedSizes()
    {
        using var handler = new Handler(request => {
            Assert.Equal("/api/multipart/capabilities", request.RequestUri!.AbsolutePath);
            Assert.Equal("secret", request.Headers.GetValues("X-Api-Key").Single());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"minPartSizeBytes\":7,\"maxPartSizeBytes\":19,\"maxParts\":3,\"maxSingleFileBytes\":128}") };
        });
        using var client = new FscFileStorageClient(new ClientConfig("https://storage.example", "secret", Guid.NewGuid()), handler);
        var capabilities = await client.GetMultipartCapabilitiesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new MultipartUploadCapabilities(7,19,3,128), capabilities);
    }

    /// <summary>
    /// Verifies that status parsing handles the public file GUID for a completed upload and explicit retryability for a failed one.
    /// </summary>
    /// <param name="completed">Whether the response represents a completed session.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MultipartStatus_ExposesPublicFileGuidAndExplicitRetryability(bool completed)
    {
        var id = Guid.CreateVersion7();
        using var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
            System.Text.Json.JsonSerializer.Serialize(new { uploadId = id, status = completed ? 3 : 5,
                fileGuid = completed ? id : (Guid?)null, canRetryCompletion = !completed })) });
        using var client = new FscFileStorageClient(new ClientConfig("https://storage.example", "secret", Guid.NewGuid()), handler);
        var status = await client.GetMultipartStatusAsync(id, TestContext.Current.CancellationToken);
        Assert.Equal(completed ? id : (Guid?)null, status.FileGuid);
        Assert.Equal(!completed, status.CanRetryCompletion);
    }

    /// <summary>
    /// Verifies that the administrator upload client reads the numeric status and the compression value from successful JSON.
    /// </summary>
    [Fact]
    public async Task AdminSuccessfulUpload_ReadsNumericStatusAndActualCompressionProperty()
    {
        using var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
            "{\"success\":true,\"status\":0,\"file\":{\"stateCompress\":1}}") });
        using var client = new FscAdminApiClient("https://storage.example", "", null, null, null, false, handler);
        var result = await client.UploadBytesAsync("secret", "file.bin", new byte[1], null, null, TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        Assert.Equal("Success", result.Status);
        Assert.Equal(fsc_adm_cli.Services.FilestoreStateCompress.CanBeCompressed, result.File!.FilestoreStateCompress);
    }

    /// <summary>
    /// Verifies that the file client reads the compression value from the successful upload response.
    /// </summary>
    [Fact]
    public async Task FileSuccessfulUpload_ReadsActualCompressionProperty()
    {
        using var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
            "{\"success\":true,\"status\":0,\"file\":{\"stateCompress\":1}}") });
        using var client = new FscFileStorageClient(new ClientConfig("https://storage.example", "secret", Guid.NewGuid()), handler);
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, new byte[1], TestContext.Current.CancellationToken);
            var result = await client.UploadWholeFileAsync(new FileInfo(path), null, null, _ => { }, TestContext.Current.CancellationToken);
            Assert.Equal(scp_fs_cli.Services.FilestoreStateCompress.CanBeCompressed, result.File!.FilestoreStateCompress);
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// Verifies that a permitted part retry reads the same file slice and keeps the same session and part identities.
    /// </summary>
    [Fact]
    public async Task MultipartRetry_ReopensSameFileSliceAndPreservesSessionAndPartIdentity()
    {
        var calls=0;var id=Guid.CreateVersion7();var bodies=new List<byte[]>();
        using var handler=new AsyncHandler(async request=>{
            Assert.Equal($"/api/multipart/{id}/parts/2",request.RequestUri!.AbsolutePath);
            var file=Assert.Single((MultipartFormDataContent)request.Content!);
            bodies.Add(await file.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
            calls++;
            return calls==1?Limit(0):new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{}")};
        });
        using var client=new FscFileStorageClient(new ClientConfig("https://storage.example","secret",Guid.NewGuid()),handler);
        var path=Path.GetTempFileName();
        try{
            await File.WriteAllBytesAsync(path,"abcdefghij"u8.ToArray(),TestContext.Current.CancellationToken);
            await InvokePartRetry(client,new FileInfo(path),id,1);
            Assert.Equal(2,calls);Assert.All(bodies,body=>Assert.Equal("fghij"u8.ToArray(),body));
        }finally{File.Delete(path);}
    }

    /// <summary>
    /// Verifies that an ambiguous multipart response does not cause automatic resubmission of the part.
    /// </summary>
    [Fact]
    public async Task MultipartRetry_DoesNotReplayAmbiguousServerFailure()
    {
        var calls=0;
        using var handler=new Handler(_=>{calls++;return new HttpResponseMessage(HttpStatusCode.InternalServerError){Content=new StringContent("{}")};});
        using var client=new FscFileStorageClient(new ClientConfig("https://storage.example","secret",Guid.NewGuid()),handler);
        var path=Path.GetTempFileName();
        try{await File.WriteAllBytesAsync(path,new byte[10],TestContext.Current.CancellationToken);await Assert.ThrowsAsync<InvalidOperationException>(()=>InvokePartRetry(client,new FileInfo(path),Guid.CreateVersion7(),3));Assert.Equal(1,calls);}finally{File.Delete(path);}
    }

    /// <summary>
    /// Verifies that the multipart completion POST reports throttling without attempting another completion request.
    /// </summary>
    [Fact]
    public async Task CompletionPost429_IsReportedWithoutAutomaticReplay()
    {
        var calls=0;
        using var handler=new Handler(_=>{calls++;return Limit(0);});
        using var client=new FscFileStorageClient(new ClientConfig("https://storage.example","secret",Guid.NewGuid()),handler);
        await Assert.ThrowsAsync<scp_fs_cli.Services.TransferRejectedException>(()=>client.CompleteMultipartAsync(Guid.CreateVersion7(),TestContext.Current.CancellationToken));Assert.Equal(1,calls);
    }

    /// <summary>
    /// Invokes the client's internal retry path to test replay of an individual file segment.
    /// </summary>
    /// <param name="client">Client used to submit the part.</param>
    /// <param name="file">File whose segment is read.</param>
    /// <param name="uploadId">Multipart upload session ID retained between attempts.</param>
    /// <param name="retries">Number of retries allowed for the part.</param>
    private static Task InvokePartRetry(FscFileStorageClient client,FileInfo file,Guid uploadId,int retries)
    {
        var method=typeof(FileUploadService).GetMethod("UploadSinglePartWithRetryAsync",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
        return (Task)method.Invoke(null,new object[]{client,file,uploadId,2,5L,(Action<long>)(_=>{}),retries,TestContext.Current.CancellationToken})!;
    }
    /// <summary>
    /// Provides asynchronous simulated HTTP responses so transfer tests can coordinate concurrent events.
    /// </summary>
    /// <param name="response">Callback that supplies the response to each request.</param>
    private sealed class AsyncHandler(Func<HttpRequestMessage,Task<HttpResponseMessage>> response):HttpMessageHandler
    {
        /// <summary>
        /// Invokes the test's response callback for the outgoing request.
        /// </summary>
        /// <param name="request">Outgoing HTTP request supplied to the callback.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this handler.</param>
        /// <returns>HTTP response provided by the test callback.</returns>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>response(request);
    }

    /// <summary>
    /// Builds the HTTP 429 response used to test reporting and retry decisions.
    /// </summary>
    /// <param name="retryAfterSeconds">Server-provided retry delay in seconds, or null to omit the header.</param>
    /// <returns>Simulated capacity rejection with the standard error body.</returns>
    private static HttpResponseMessage Limit(int? retryAfterSeconds = null)
    {
        var result = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{\"errorCode\":\"UploadConcurrencyExceeded\",\"message\":\"Transfer limit reached.\"}") };
        if (retryAfterSeconds.HasValue) result.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfterSeconds.Value));
        return result;
    }
    /// <summary>
    /// Supplies a synchronous simulated response for each request in the retry tests.
    /// </summary>
    /// <param name="response">Callback that supplies the response to each request.</param>
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        /// <summary>
        /// Invokes the test's response callback for the outgoing request.
        /// </summary>
        /// <param name="request">Outgoing HTTP request supplied to the callback.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this handler.</param>
        /// <returns>HTTP response provided by the test callback.</returns>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(response(request));
    }
}
