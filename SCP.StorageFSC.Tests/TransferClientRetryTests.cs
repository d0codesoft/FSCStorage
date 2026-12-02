using System.Net;
using System.Net.Http.Headers;
using fsc_adm_cli.Services;
using scp_fs_cli.Infrastructure;
using scp_fs_cli.Services;

namespace SCP.StorageFSC.Tests;

public sealed class TransferClientRetryTests
{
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

    [Fact]
    public async Task MultipartRetry_DoesNotReplayAmbiguousServerFailure()
    {
        var calls=0;
        using var handler=new Handler(_=>{calls++;return new HttpResponseMessage(HttpStatusCode.InternalServerError){Content=new StringContent("{}")};});
        using var client=new FscFileStorageClient(new ClientConfig("https://storage.example","secret",Guid.NewGuid()),handler);
        var path=Path.GetTempFileName();
        try{await File.WriteAllBytesAsync(path,new byte[10],TestContext.Current.CancellationToken);await Assert.ThrowsAsync<InvalidOperationException>(()=>InvokePartRetry(client,new FileInfo(path),Guid.CreateVersion7(),3));Assert.Equal(1,calls);}finally{File.Delete(path);}
    }

    [Fact]
    public async Task CompletionPost429_IsReportedWithoutAutomaticReplay()
    {
        var calls=0;
        using var handler=new Handler(_=>{calls++;return Limit(0);});
        using var client=new FscFileStorageClient(new ClientConfig("https://storage.example","secret",Guid.NewGuid()),handler);
        await Assert.ThrowsAsync<scp_fs_cli.Services.TransferRejectedException>(()=>client.CompleteMultipartAsync(Guid.CreateVersion7(),TestContext.Current.CancellationToken));Assert.Equal(1,calls);
    }

    private static Task InvokePartRetry(FscFileStorageClient client,FileInfo file,Guid uploadId,int retries)
    {
        var method=typeof(FileUploadService).GetMethod("UploadSinglePartWithRetryAsync",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
        return (Task)method.Invoke(null,new object[]{client,file,uploadId,2,5L,(Action<long>)(_=>{}),retries,TestContext.Current.CancellationToken})!;
    }
    private sealed class AsyncHandler(Func<HttpRequestMessage,Task<HttpResponseMessage>> response):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>response(request);
    }

    private static HttpResponseMessage Limit(int? retryAfterSeconds = null)
    {
        var result = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{\"errorCode\":\"UploadConcurrencyExceeded\",\"message\":\"Transfer limit reached.\"}") };
        if (retryAfterSeconds.HasValue) result.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfterSeconds.Value));
        return result;
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(response(request));
    }
}
