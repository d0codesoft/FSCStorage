using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class NetworkVerification
{
    private const long MiB = 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task RunP1Async(HttpClient client, string apiKey, Guid tenantId, Guid tenantGuid,
        string certificateHash, string root, string storageRoot, Process process, CancellationToken cancellationToken)
    {
        var checks = new List<object>(); var measurements = new List<object>(); var failures = new List<string>();
        long peakWorkingSet=0,peakPrivate=0,peakAspNetTemp=0,peakApplicationTemp=0;
        using var monitorStop = new CancellationTokenSource();
        var monitor=Task.Run(async()=>{while(!monitorStop.IsCancellationRequested){try{process.Refresh();peakWorkingSet=Math.Max(peakWorkingSet,process.WorkingSet64);peakPrivate=Math.Max(peakPrivate,process.PrivateMemorySize64);long Size(string path)=>Directory.Exists(path)?Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories).Sum(f=>new FileInfo(f).Length):0;peakAspNetTemp=Math.Max(peakAspNetTemp,Size(Path.Combine(root,"aspnet-temp")));peakApplicationTemp=Math.Max(peakApplicationTemp,Size(Path.Combine(storageRoot,"temp")));await Task.Delay(20,monitorStop.Token);}catch(OperationCanceledException){break;}catch(IOException){}}});
        async Task Setting(string name,long value){using var response=await client.PutAsJsonAsync("ui-api/system-settings/FileTransferLimiter."+name,new{value=value.ToString(System.Globalization.CultureInfo.InvariantCulture)},cancellationToken);Require(response.IsSuccessStatusCode,"Legacy setting update "+name+" "+(int)response.StatusCode);}
        async Task Check(string name,Func<Task> operation){var watch=Stopwatch.StartNew();try{await operation();checks.Add(new{name,passed=true,seconds=watch.Elapsed.TotalSeconds});Console.WriteLine("PASS: "+name);}catch(Exception error){failures.Add(name);checks.Add(new{name,passed=false,seconds=watch.Elapsed.TotalSeconds,error=error.Message});Console.WriteLine("FAIL: "+name+": "+error.Message);}await File.WriteAllTextAsync(Path.Combine(root,"p1-progress.json"),JsonSerializer.Serialize(new{checks,measurements},Json),cancellationToken);}
        async Task<Guid> Upload(long size,bool chunked=false,bool before=false,Version? version=null){using var form=new MultipartFormDataContent();if(before)form.Add(new StringContent("before"),"category");form.Add(new PatternContent(size,chunked),"file","p1.bin");if(!before)form.Add(new StringContent("after"),"category");using var request=new HttpRequestMessage(HttpMethod.Post,"api/files"){Content=form,Version=version??HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact};using var response=await client.SendAsync(request,cancellationToken);var text=await response.Content.ReadAsStringAsync(cancellationToken);Require(response.IsSuccessStatusCode,"Upload "+(int)response.StatusCode+" "+text);Require(response.Version==request.Version,"Upload protocol.");using var json=JsonDocument.Parse(text);var file=json.RootElement.GetProperty("file");Require(file.GetProperty("sha256").GetString()!.Equals(PatternContent.Hash(size),StringComparison.OrdinalIgnoreCase),"Upload SHA256.");return file.GetProperty("fileGuid").GetGuid();}
        async Task Download(Guid id,long size,Version? version=null){using var request=new HttpRequestMessage(HttpMethod.Get,"api/files/"+id){Version=version??HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact};using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellationToken);Require(response.IsSuccessStatusCode,"Download "+(int)response.StatusCode);Require(response.Version==request.Version,"Download protocol.");await using var stream=await response.Content.ReadAsStreamAsync(cancellationToken);using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=new byte[64*1024];long total=0;while(true){var count=await stream.ReadAsync(buffer,cancellationToken);if(count==0)break;hash.AppendData(buffer,0,count);total+=count;}Require(total==size&&Convert.ToHexString(hash.GetHashAndReset()).Equals(PatternContent.Hash(size),StringComparison.OrdinalIgnoreCase),"Download SHA256/length.");}
        async Task Measure(string name,long rate,int concurrency,long bytes,Func<Task> action){var watch=Stopwatch.StartNew();await action();var seconds=watch.Elapsed.TotalSeconds;measurements.Add(new{name,configuredBytesPerSecond=rate,concurrency,payloadBytes=bytes,seconds,clientPayloadBytesPerSecond=bytes/seconds,protocol="HTTPS HTTP/1.1",schedulerGrantedBytes=(long?)null,applicationBodyBytes=(long?)null});}
        Guid low=Guid.Empty,high=Guid.Empty;
        try{
            await Setting("MaxConcurrentUploads",4);await Setting("MaxConcurrentDownloads",20);await Setting("UploadBytesPerSecond",512*1024);await Setting("DownloadBytesPerSecond",512*1024);
            await Check("single-upload-512KiB",()=>Measure("single-upload-low",512*1024,1,8*MiB,async()=>low=await Upload(8*MiB)));
            await Check("single-download-512KiB",()=>Measure("single-download-low",512*1024,1,8*MiB,()=>Download(low,8*MiB)));
            await Setting("UploadBytesPerSecond",5*MiB);await Setting("DownloadBytesPerSecond",10*MiB);
            await Check("single-upload-5MiB",()=>Measure("single-upload-high",5*MiB,1,32*MiB,async()=>high=await Upload(32*MiB)));
            await Check("four-upload-aggregate",()=>Measure("four-uploads",5*MiB,4,32*MiB,async()=>{await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Upload(8*MiB)));}));
            await Check("four-download-aggregate",()=>Measure("four-downloads",10*MiB,4,128*MiB,()=>Task.WhenAll(Enumerable.Range(0,4).Select(_=>Download(high,32*MiB)))));
            await Check("raw-headers-rejected-before-body-and-identical-settings-preserve-lease",async()=>{
                await Setting("MaxConcurrentUploads",1);await Setting("UploadBytesPerSecond",512*1024);
                using(var active=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken)){
                    await active.SendPrefix(cancellationToken);await Task.Delay(500,cancellationToken);
                    using(var rejected=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken))Require(await rejected.ReadStatus(cancellationToken)==429,"Occupied request429 without any body sent.");
                    await Setting("UploadBytesPerSecond",512*1024);
                    using(var rejected=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken))Require(await rejected.ReadStatus(cancellationToken)==429,"Unchanged setting preserves occupied lease.");
                }
                await Task.Delay(400,cancellationToken);await Upload(64*1024);
            });
            await Setting("MaxConcurrentUploads",4);await Setting("UploadBytesPerSecond",5*MiB);
            await Check("chunked-metadata-before-file",async()=>{var id=await Upload(256*1024,chunked:true,before:true);await Download(id,256*1024);});
            await Check("https-http2-integrity",async()=>{var id=await Upload(MiB,version:HttpVersion.Version20);await Download(id,MiB,HttpVersion.Version20);});
            await Check("malformed-body400-no-file-record",async()=>{var before=await client.GetStringAsync("api/files",cancellationToken);using var body=new StringContent("--broken\r\nContent-Disposition: form-data; name=\"file\"; filename=\"bad.bin\"\r\n\r\nincomplete");body.Headers.ContentType=System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/form-data; boundary=broken");using var response=await client.PostAsync("api/files",body,cancellationToken);Require(response.StatusCode==HttpStatusCode.BadRequest,"Malformed400.");Require(before==await client.GetStringAsync("api/files",cancellationToken),"Malformed request creates no record.");});
            await Check("declared-oversize413-no-body",async()=>{using var request=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,256*MiB,cancellationToken);Require(await request.ReadStatus(cancellationToken)==413,"Oversize413.");});
            await Check("resumable-parallel-part-budget-and-merge-integrity",async()=>{
                var partSize=5*MiB;using var initialized=await client.PostAsJsonAsync("api/multipart/init",new{tenantId,fileName="p1-multipart.bin",fileSize=2*partSize,partSize,expectedChecksumSha256=PatternContent.Hash(2*partSize)},cancellationToken);Require(initialized.IsSuccessStatusCode,"Multipart init.");using var json=JsonDocument.Parse(await initialized.Content.ReadAsStringAsync(cancellationToken));var id=json.RootElement.GetProperty("uploadId").GetGuid();
                async Task Part(int number){using var form=new MultipartFormDataContent();form.Add(new PatternContent(partSize),"file","part.bin");form.Add(new StringContent(PatternContent.Hash(partSize)),"partChecksumSha256");using var response=await client.PutAsync($"api/multipart/{id}/parts/{number}",form,cancellationToken);Require(response.IsSuccessStatusCode,"Multipart part "+(int)response.StatusCode);}
                await Measure("parallel-multipart-parts",5*MiB,2,10*MiB,()=>Task.WhenAll(Part(1),Part(2)));
                using var completed=await client.PostAsync($"api/multipart/{id}/complete",null,cancellationToken);Require(completed.IsSuccessStatusCode,"Multipart completion.");var merged=false;for(var i=0;i<200;i++){using var status=await client.GetFromJsonAsync<JsonDocument>($"api/multipart/{id}/status",cancellationToken);if(status!.RootElement.GetProperty("status").GetInt32()==3){Require(status.RootElement.GetProperty("finalChecksumSha256").GetString()!.Equals(PatternContent.Hash(10*MiB),StringComparison.OrdinalIgnoreCase),"Merged SHA256.");merged=true;break;}await Task.Delay(50,cancellationToken);}Require(merged,"Multipart merge finished.");
            });
        }
        finally{
            monitorStop.Cancel();await monitor;
            var report=new{timestampUtc=DateTime.UtcNow,checks,measurements,resources=new{peakWorkingSet,peakPrivate,peakAspNetTemp,peakApplicationTemp},failures,limitations=new[]{"Direct Windows Kestrel pinned HTTPS only. Physical wire/disk I/O and managed allocation counters unavailable.","This P1 checkpoint predates the administrative metrics/settings endpoint; scheduler grants and application body counters unavailable, so throughput is client payload per complete operation elapsed.","TLS/socket buffers are not interpreted as application consumption; admission proof withholds the entire second request body and requires429 from headers alone."}};
            await File.WriteAllTextAsync(Path.Combine(root,"p1-results.json"),JsonSerializer.Serialize(report,Json));Console.WriteLine("ARTIFACT_ROOT="+root);
        }
        Require(failures.Count==0,"Failed P1 scenarios: "+string.Join(", ",failures));
    }

    public static async Task RunAsync(HttpClient client, string apiKey, Guid tenantId, Guid tenantGuid,
        string certificateHash, string root, string storageRoot, Process process, CancellationToken cancellationToken)
    {
        var checks = new List<object>();
        var measurements = new List<object>();
        var failures = new List<string>();
        using var resources = new ServerResourceMonitor(process, root, storageRoot);
        string statsPath = "ui-api/transfers";
        string settingsPath = "ui-api/settings/file-transfer";
        async Task<JsonObject> Stats() => await client.GetFromJsonAsync<JsonObject>(statsPath, cancellationToken) ?? throw new InvalidOperationException("Missing statistics.");
        async Task Configure(int uploads, int downloads, long uploadRate, long downloadRate)
        {
            var current = await client.GetFromJsonAsync<JsonObject>(settingsPath, cancellationToken) ?? throw new InvalidOperationException("Missing settings.");
            var revision = current["persistedRevision"]!.GetValue<long>();
            var settings = (JsonObject)current["settings"]!.DeepClone();
            settings["maxConcurrentUploads"] = uploads;
            settings["maxConcurrentDownloads"] = downloads;
            settings["uploadBytesPerSecond"] = uploadRate;
            settings["downloadBytesPerSecond"] = downloadRate;
            using var response = await client.PutAsJsonAsync(settingsPath,
                new { expectedRevision = revision, settings }, cancellationToken);
            Require(response.IsSuccessStatusCode, "Atomic settings update " + (int)response.StatusCode);

        }
        async Task Check(string name, Func<Task> action)
        {
            var watch = Stopwatch.StartNew();
            try { await action(); checks.Add(new { name, passed = true, seconds = watch.Elapsed.TotalSeconds }); Console.WriteLine("PASS: " + name); }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            { failures.Add(name); checks.Add(new { name, passed = false, seconds = watch.Elapsed.TotalSeconds, error = error.Message }); Console.WriteLine("FAIL: " + name + ": " + error.Message); }
            await File.WriteAllTextAsync(Path.Combine(root, "verification-progress.json"), JsonSerializer.Serialize(new { checks, measurements }, Json), cancellationToken);
        }
        async Task Until(Func<JsonObject, bool> predicate, string message)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if (predicate(await Stats())) return;
                await Task.Delay(50, cancellationToken);
            }
            throw new InvalidOperationException(message);
        }
        async Task<(Guid Id, long BodyBytes, string Hash, Version Version)> Upload(long size, Version? version = null, bool metadataAfter = true, bool chunked = false, CancellationToken token = default)
        {
            if (token == default) token = cancellationToken;
            using var content = new PatternContent(size, chunked);
            using var form = new MultipartFormDataContent();
            if (!metadataAfter) { form.Add(new StringContent("network-before"), "category"); form.Add(new StringContent(Guid.NewGuid().ToString()), "externalKey"); }
            form.Add(content, "file", "network.bin");
            if (metadataAfter) form.Add(new StringContent("network-after"), "category");
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/files") { Content = form, Version = version ?? HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            using var response = await client.SendAsync(request, token);
            Require(response.IsSuccessStatusCode, "Upload " + (int)response.StatusCode + " " + await response.Content.ReadAsStringAsync(token));
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            var file = document.RootElement.GetProperty("file");
            return (file.GetProperty("fileGuid").GetGuid(), form.Headers.ContentLength ?? -1, file.GetProperty("sha256").GetString()!, response.Version);
        }
        async Task Download(Guid id, long size, Version? version = null, CancellationToken token = default)
        {
            if (token == default) token = cancellationToken;
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/files/" + id) { Version = version ?? HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            Require(response.IsSuccessStatusCode, "Download " + (int)response.StatusCode);
            Require(response.Version == request.Version, "Requested protocol must be negotiated.");
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024]; long total = 0;
            while (true) { var count = await stream.ReadAsync(buffer, token); if (count == 0) break; hash.AppendData(buffer, 0, count); total += count; }
            Require(total == size && Convert.ToHexString(hash.GetHashAndReset()).Equals(PatternContent.Hash(size), StringComparison.OrdinalIgnoreCase), "Download integrity.");
        }
        async Task Measure(string name, string direction, long rate, int concurrency, long payload, Func<Task> operation)
        {
            var watch = Stopwatch.StartNew(); var before = await Stats(); await operation(); var after = await Stats(); var seconds = watch.Elapsed.TotalSeconds;
            var first = Direction(before, direction); var last = Direction(after, direction);
            var body = Number(last, "consumedBytes") - Number(first, "consumedBytes");
            var granted = Number(last, "grantedBytes") - Number(first, "grantedBytes");
            var burst = Number(last, "burstCapacityBytes");
            var allowance = Number(first, "outstandingBytes");
            var ceiling = rate * seconds + burst + allowance;
            measurements.Add(new { name, configuredBytesPerSecond = rate, concurrency, payloadBytes = payload, seconds, clientPayloadBytesPerSecond = payload / seconds, applicationBodyBytes = body, schedulerGrantedBytes = granted, burstCapacityBytes = burst, startingOutstandingBytes = allowance, budgetCeilingBytes = ceiling, grantedBudgetPassed = granted <= ceiling, protocol = "HTTPS HTTP/1.1", measurementWindow = "Before statistics request through after statistics response; includes application processing and loopback observations." });
            Require(granted <= ceiling, "Grant budget exceeded: " + granted + " > " + ceiling);
        }

        await Check("atomic-settings-precision-validation-stale-bypass",async()=>{
            var initial=await client.GetFromJsonAsync<JsonObject>(settingsPath,cancellationToken)??throw new InvalidOperationException("Settings missing.");
            var revision=initial["persistedRevision"]!.GetValue<long>();var desired=(JsonObject)initial["settings"]!.DeepClone();desired["uploadBytesPerSecond"]=512*1024;desired["downloadBytesPerSecond"]=0;
            using(var invalid=await client.PutAsJsonAsync(settingsPath,new{expectedRevision=revision,settings=desired},cancellationToken))Require(invalid.StatusCode==HttpStatusCode.BadRequest,"Invalid atomic update400.");
            var afterInvalid=await client.GetFromJsonAsync<JsonObject>(settingsPath,cancellationToken);Require(afterInvalid!["persistedRevision"]!.GetValue<long>()==revision&&JsonNode.DeepEquals(initial["settings"],afterInvalid["settings"]),"Invalid update rolls back all values.");
            desired["downloadBytesPerSecond"]=1572864;using(var saved=await client.PutAsJsonAsync(settingsPath,new{expectedRevision=revision,settings=desired},cancellationToken))Require(saved.IsSuccessStatusCode,"Fractional-MiB update.");
            var roundtrip=await client.GetFromJsonAsync<JsonObject>(settingsPath,cancellationToken);Require(roundtrip!["settings"]!["uploadBytesPerSecond"]!.GetValue<long>()==524288&&roundtrip["settings"]!["downloadBytesPerSecond"]!.GetValue<long>()==1572864,"Exact fractional settings round-trip.");
            using(var stale=await client.PutAsJsonAsync(settingsPath,new{expectedRevision=revision,settings=desired},cancellationToken))Require(stale.StatusCode==HttpStatusCode.Conflict,"Stale revision409.");
            using(var bypass=await client.PutAsJsonAsync("ui-api/system-settings/FileTransferLimiter.UploadBytesPerSecond",new{value="1"},cancellationToken))Require(bypass.StatusCode==HttpStatusCode.BadRequest,"Generic managed-key bypass400.");
        });
        await Configure(4, 20, 512 * 1024, 512 * 1024);
        Guid low = Guid.Empty, high = Guid.Empty;
        await Check("single-upload-512KiB", () => Measure("single-upload-low", "upload", 512 * 1024, 1, 8 * MiB, async () => { var saved = await Upload(8 * MiB); low = saved.Id; Require(saved.Hash.Equals(PatternContent.Hash(8 * MiB), StringComparison.OrdinalIgnoreCase), "Single-pass hash compatibility."); }));
        await Check("single-download-512KiB", () => Measure("single-download-low", "download", 512 * 1024, 1, 8 * MiB, () => Download(low, 8 * MiB)));
        await Configure(4, 20, 5 * MiB, 10 * MiB);
        await Check("single-upload-5MiB", () => Measure("single-upload-high", "upload", 5 * MiB, 1, 32 * MiB, async () => high = (await Upload(32 * MiB)).Id));
        await Check("four-upload-aggregate", () => Measure("four-uploads", "upload", 5 * MiB, 4, 32 * MiB, async () => { await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Upload(8 * MiB))); }));
        await Check("four-download-aggregate", () => Measure("four-downloads", "download", 10 * MiB, 4, 128 * MiB, () => Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Download(high, 32 * MiB)))));
        await Check("upload-download-independent", async () => {
            await Configure(4, 20, MiB, MiB);
            var watch = Stopwatch.StartNew(); var before = await Stats();
            await Task.WhenAll(Upload(8 * MiB), Download(low, 8 * MiB));
            var after = await Stats(); var seconds = watch.Elapsed.TotalSeconds;
            var upload = Number(Direction(after,"upload"),"consumedBytes") - Number(Direction(before,"upload"),"consumedBytes");
            var download = Number(Direction(after,"download"),"consumedBytes") - Number(Direction(before,"download"),"consumedBytes");
            measurements.Add(new{name="independent-directions",seconds,uploadBodyBytes=upload,downloadBodyBytes=download});
            Require(seconds < 15, "Separate 1MiB budgets should complete simultaneous 8MiB directions within the combined-budget minimum window.");
        });
        await Configure(4, 20, 5 * MiB, 10 * MiB);
        await Check("metadata-before-chunked-no-content-length", async () => { var saved = await Upload(256 * 1024, metadataAfter:false,chunked:true); Require(saved.BodyBytes == -1,"Chunked multipart has no Content-Length."); await Download(saved.Id,256*1024); });
        await Check("https-http2-negotiation-and-integrity", async () => { var saved=await Upload(MiB,HttpVersion.Version20);Require(saved.Version==HttpVersion.Version20,"HTTP/2 upload.");await Download(saved.Id,MiB,HttpVersion.Version20); });
        await Check("malformed-multipart-no-record", async () => {
            using var body = new StringContent("--broken\r\nContent-Disposition: form-data; name=\"file\"; filename=\"bad.bin\"\r\n\r\nincomplete");body.Headers.ContentType=System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/form-data; boundary=broken");
            var before=await client.GetStringAsync("api/files",cancellationToken);using var response=await client.PostAsync("api/files",body,cancellationToken);Require(response.StatusCode==HttpStatusCode.BadRequest,"Malformed request400.");var after=await client.GetStringAsync("api/files",cancellationToken);Require(before==after,"Malformed request must not register a file.");
        });
        await Check("oversized-declared-request-413-without-body",async()=>{using var probe=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,256*MiB,cancellationToken);Require(await probe.ReadStatus(cancellationToken)==413,"Oversized request413.");});
        await Check("live-concurrency-reduction-preserves-both-transfers",async()=>{
            await Configure(2,20,MiB,10*MiB);
            using(var first=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken)){
                await first.SendPrefix(cancellationToken);
                using(var second=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken)){
                    await second.SendPrefix(cancellationToken);await Until(s=>Number(Direction(s,"upload"),"activeTransfers")==2,"Two stalled transfers admitted.");
                    await Configure(1,20,MiB,10*MiB);Require(Number(Direction(await Stats(),"upload"),"activeTransfers")==2,"Limit reduction must preserve two active transfers.");
                    using var rejected=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken);Require(await rejected.ReadStatus(cancellationToken)==429,"Above reduced concurrency rejects.");
                }
                await Until(s=>Number(Direction(s,"upload"),"activeTransfers")==1,"Second disconnect releases exactly one lease.");
                using var stillRejected=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken);Require(await stillRejected.ReadStatus(cancellationToken)==429,"Equal to reduced limit still rejects.");
            }
            await Until(s=>Number(Direction(s,"upload"),"activeTransfers")==0,"First disconnect releases remaining lease.");await Upload(64*1024);
        });
        await Check("admission-before-body-and-1000-active-updates",async()=>{
            await Configure(1,1,512*1024,MiB);
            var before=await Stats();process.Refresh();var startHandles=process.HandleCount;var startPrivate=process.PrivateMemorySize64;
            using(var active=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken)){
                await active.SendPrefix(cancellationToken);await Until(s=>Number(Direction(s,"upload"),"activeTransfers")==1,"Stalled request did not acquire admission before full body.");
                using(var rejected=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken))Require(await rejected.ReadStatus(cancellationToken)==429,"Occupied upload must reject429 without request body.");
                for(var i=0;i<1000;i++)await Configure(1,1,i%2==0?512*1024:1024*1024,MiB);
                var during=await Stats();process.Refresh();Require(Number(Direction(during,"upload"),"activeTransfers")==1,"Settings preserve active lease.");
                using(var rejected=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken))Require(await rejected.ReadStatus(cancellationToken)==429,"Updates must not reset admission.");
                measurements.Add(new{name="1000-live-updates",before,during,serverProcessHandlesBefore=startHandles,serverProcessHandlesAfter=process.HandleCount,serverPrivateBytesBefore=startPrivate,serverPrivateBytesAfter=process.PrivateMemorySize64});
            }
            await Until(s=>Number(Direction(s,"upload"),"activeTransfers")==0 && Number(Direction(s,"upload"),"outstandingReservations")==0,"Disconnected upload must release lease and reservations.");
        });
        await Check("unauthorized-upload-download-no-admission",async()=>{
            var before=await Stats();using var anonymousHandler=new HttpClientHandler{ServerCertificateCustomValidationCallback=(_,presented,_,_)=>presented?.GetCertHashString(HashAlgorithmName.SHA256)==certificateHash};using var anonymous=new HttpClient(anonymousHandler){BaseAddress=client.BaseAddress};
            using var invalid=new StringContent("not multipart");using var upload=await anonymous.PostAsync("api/files",invalid,cancellationToken);using var download=await anonymous.GetAsync("api/files/"+low,cancellationToken);Require(upload.StatusCode==HttpStatusCode.Unauthorized&&download.StatusCode==HttpStatusCode.Unauthorized,"Unauthorized endpoints401.");var after=await Stats();Require(Number(Direction(before,"upload"),"admitted")==Number(Direction(after,"upload"),"admitted")&&Number(Direction(before,"download"),"admitted")==Number(Direction(after,"download"),"admitted"),"Unauthorized operations must not acquire a transfer.");
        });
        await Check("live-speed-reduction-and-increase",async()=>{
            await Configure(4,20,5*MiB,10*MiB);var transfer=Upload(32*MiB);await Until(s=>Number(Direction(s,"upload"),"activeTransfers")>0,"Upload active.");
            await Configure(4,20,512*1024,10*MiB);var watch=Stopwatch.StartNew();var before=await Stats();await Task.Delay(2200,cancellationToken);var after=await Stats();var seconds=watch.Elapsed.TotalSeconds;
            var granted=Number(Direction(after,"upload"),"grantedBytes")-Number(Direction(before,"upload"),"grantedBytes");var burst=Number(Direction(before,"upload"),"burstCapacityBytes");Require(granted<=512*1024*seconds+burst,"Active transfer respects reduced rate.");
            await Configure(4,20,5*MiB,10*MiB);var saved=await transfer;await Download(saved.Id,32*MiB);measurements.Add(new{name="live-rate-change",reducedWindowSeconds=seconds,reducedGrantedBytes=granted,before,after});
        });
        await Check("download-rejection-and-disconnect-release",async()=>{
            await Configure(4,1,5*MiB,512*1024);
            using(var response=await client.GetAsync("api/files/"+high,HttpCompletionOption.ResponseHeadersRead,cancellationToken)){
                Require(response.IsSuccessStatusCode,"First download starts.");using var rejected=await client.GetAsync("api/files/"+high,HttpCompletionOption.ResponseHeadersRead,cancellationToken);Require(rejected.StatusCode==HttpStatusCode.TooManyRequests,"Download admission429.");
            }
            await Until(s=>Number(Direction(s,"download"),"activeTransfers")==0,"Aborted download releases capacity.");
        });
        await Check("parallel-resumable-parts-share-budget-complete-retry",async()=>{
            await Configure(4,20,5*MiB,10*MiB);
            var partSize=5*MiB;using var initialized=await client.PostAsJsonAsync("api/multipart/init",new{tenantId,fileName="parallel.bin",fileSize=partSize*4,partSize,expectedChecksumSha256=PatternContent.Hash(partSize*4)},cancellationToken);Require(initialized.IsSuccessStatusCode,"Initialize multipart.");using var document=JsonDocument.Parse(await initialized.Content.ReadAsStringAsync(cancellationToken));var uploadId=document.RootElement.GetProperty("uploadId").GetGuid();
            async Task Part(int number){using var form=new MultipartFormDataContent();form.Add(new PatternContent(partSize),"file","part.bin");using var response=await client.PutAsync($"api/multipart/{uploadId}/parts/{number}",form,cancellationToken);Require(response.IsSuccessStatusCode,"Multipart part "+number+" "+(int)response.StatusCode);}
            await Measure("parallel-multipart-parts","upload",5*MiB,4,partSize*4,()=>Task.WhenAll(Enumerable.Range(1,4).Select(Part)));
            await Part(1);using var completed=await client.PostAsync($"api/multipart/{uploadId}/complete",null,cancellationToken);Require(completed.IsSuccessStatusCode,"Multipart completion queue.");
            var done=false;for(var i=0;i<200;i++){using var status=await client.GetFromJsonAsync<JsonDocument>($"api/multipart/{uploadId}/status",cancellationToken);if(status!.RootElement.GetProperty("status").GetInt32()==3){Require(status.RootElement.GetProperty("finalChecksumSha256").GetString()!.Equals(PatternContent.Hash(partSize*4),StringComparison.OrdinalIgnoreCase),"Multipart final hash.");done=true;break;}await Task.Delay(50,cancellationToken);}Require(done,"Multipart merge completes.");
        });
        await Check("128MiB-standard-and-256MiB-multipart",async()=>{
            await Configure(4,20,50*MiB,100*MiB);
            await Measure("standard-128MiB","upload",50*MiB,1,128*MiB,async()=>{var saved=await Upload(128*MiB);Require(saved.Hash.Equals(PatternContent.Hash(128*MiB),StringComparison.OrdinalIgnoreCase),"128MiB exact limit integrity.");});
            var partSize=64*MiB;using var initialized=await client.PostAsJsonAsync("api/multipart/init",new{tenantId,fileName="large.bin",fileSize=partSize*4,partSize,expectedChecksumSha256=PatternContent.Hash(partSize*4)},cancellationToken);Require(initialized.IsSuccessStatusCode,"Large multipart init.");using var json=JsonDocument.Parse(await initialized.Content.ReadAsStringAsync(cancellationToken));var id=json.RootElement.GetProperty("uploadId").GetGuid();
            async Task Part(int number){using var form=new MultipartFormDataContent();form.Add(new PatternContent(partSize),"file","large-part.bin");using var response=await client.PutAsync($"api/multipart/{id}/parts/{number}",form,cancellationToken);Require(response.IsSuccessStatusCode,"Large part "+(int)response.StatusCode);}
            await Measure("multipart-256MiB","upload",50*MiB,4,256*MiB,()=>Task.WhenAll(Enumerable.Range(1,4).Select(Part)));
            var assembly=Stopwatch.StartNew();using var completed=await client.PostAsync($"api/multipart/{id}/complete",null,cancellationToken);Require(completed.IsSuccessStatusCode,"Large multipart complete.");var merged=false;
            for(var i=0;i<400;i++){using var status=await client.GetFromJsonAsync<JsonDocument>($"api/multipart/{id}/status",cancellationToken);if(status!.RootElement.GetProperty("status").GetInt32()==3){Require(status.RootElement.GetProperty("finalChecksumSha256").GetString()!.Equals(PatternContent.Hash(256*MiB),StringComparison.OrdinalIgnoreCase),"Large multipart integrity.");merged=true;break;}await Task.Delay(50,cancellationToken);}Require(merged,"Large multipart merged.");measurements.Add(new{name="multipart-256MiB-completion-observation",seconds=assembly.Elapsed.TotalSeconds,note="Queue request through first completed status; includes queue/polling/hash validation and is not pure assembly CPU time."});
        });
        await Until(s=>new[]{"upload","download"}.All(d=>Number(Direction(s,d),"activeTransfers")==0&&Number(Direction(s,d),"waitingOperations")==0&&Number(Direction(s,d),"outstandingReservations")==0),"Resource counters return to zero.");
        var final=await Stats();var tempFiles=Directory.Exists(Path.Combine(storageRoot,"temp"))?Directory.GetFiles(Path.Combine(storageRoot,"temp"),"*",SearchOption.AllDirectories):[];
        var report=new{timestampUtc=DateTime.UtcNow,checks,measurements,finalStatistics=final,resources=resources.Snapshot(),remainingApplicationTempFiles=tempFiles.Select(Path.GetFileName).ToArray(),failures,limitations=new[]{"Direct Windows loopback Kestrel HTTPS only; reverse proxy, Linux execution and MSI install/upgrade are not established by this harness.","Client payload, application body bytes and prepaid scheduler grants are measured separately; physical wire/disk I/O and managed allocations unavailable.","Empirical static grant ceiling uses the complete statistics observation window plus declared burst and pre-existing outstanding grants; no broad percentage tolerance."}};
        await File.WriteAllTextAsync(Path.Combine(root,"verification-results.json"),JsonSerializer.Serialize(report,Json),cancellationToken);
        Console.WriteLine("ARTIFACT_ROOT="+root);Require(failures.Count==0,"Failed scenarios: "+string.Join(", ",failures));
    }

    private static JsonObject Direction(JsonObject value,string direction)
    {
        if(value[direction] is JsonObject found)return found;
        foreach(var child in value.Select(p=>p.Value).OfType<JsonObject>())if(child[direction] is JsonObject nested)return nested;
        throw new InvalidOperationException("Statistics missing direction "+direction);
    }
    private static long Number(JsonObject value,string property)=>value[property]?.GetValue<long>()??throw new InvalidOperationException("Statistics missing "+property);
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}

    private sealed class PatternContent(long length,bool chunked=false):HttpContent
    {
        protected override bool TryComputeLength(out long value){value=length;return !chunked;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>SerializeToStreamAsync(stream,context,CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream,TransportContext? context,CancellationToken token){var buffer=Pattern();long remaining=length;while(remaining>0){var count=(int)Math.Min(remaining,buffer.Length);await stream.WriteAsync(buffer.AsMemory(0,count),token);remaining-=count;}}
        public static string Hash(long length){using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=Pattern();while(length>0){var count=(int)Math.Min(length,buffer.Length);hash.AppendData(buffer,0,count);length-=count;}return Convert.ToHexString(hash.GetHashAndReset());}
        private static byte[] Pattern(){var buffer=new byte[64*1024];new Random(37).NextBytes(buffer);return buffer;}
    }

    private sealed class RawUpload(TcpClient tcp,SslStream tls):IDisposable
    {
        public static async Task<RawUpload> Connect(Uri address,string key,Guid tenant,string hash,long declaredLength,CancellationToken token)
        {
            var tcp=new TcpClient();await tcp.ConnectAsync(address.Host,address.Port,token);var tls=new SslStream(tcp.GetStream(),false,(_,presented,_,_)=>presented?.GetCertHashString(HashAlgorithmName.SHA256)==hash);await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=address.Host},token);
            var request=$"POST /api/files HTTP/1.1\r\nHost: {address.Authority}\r\nX-Api-Key: {key}\r\nX-Tenant-Id: {tenant}\r\nContent-Type: multipart/form-data; boundary=probe\r\nContent-Length: {declaredLength}\r\nConnection: close\r\n\r\n";await tls.WriteAsync(Encoding.ASCII.GetBytes(request),token);return new(tcp,tls);
        }
        public async Task SendPrefix(CancellationToken token){await tls.WriteAsync(Encoding.ASCII.GetBytes("--probe\r\nContent-Disposition: form-data; name=\"file\"; filename=\"stalled.bin\"\r\nContent-Type: application/octet-stream\r\n\r\n"),token);await tls.WriteAsync(new byte[64*1024],token);}
        public async Task<int> ReadStatus(CancellationToken token){using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(3));using var reader=new StreamReader(tls,Encoding.ASCII,false,1024,leaveOpen:true);var line=await reader.ReadLineAsync(timeout.Token);return int.Parse(line!.Split(' ')[1],System.Globalization.CultureInfo.InvariantCulture);}
        public void Dispose(){tls.Dispose();tcp.Dispose();}
    }
}

