// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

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

/// <summary>Runs fixture transfer, settings, health, and proxy scenarios and writes measurements for each verification phase.</summary>
internal static class NetworkVerification
{
    /// <summary>Number of bytes in one mebibyte, used to express transfer sizes and rates.</summary>
    private const long MiB = 1024 * 1024;
    /// <summary>Web-style JSON options that make verification result artifacts readable.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Runs checkpoint transfer scenarios for throttling, admission, integrity, and multipart behavior.</summary>
    /// <param name="client">Fixture client used for transfer requests and administrator settings calls.</param>
    /// <param name="apiKey">Fixture API key used by direct connection probes.</param>
    /// <param name="tenantId">Tenant identifier submitted to multipart initialization.</param>
    /// <param name="tenantGuid">Public tenant identifier sent to the fixture server by direct probes.</param>
    /// <param name="certificateHash">Expected SHA-256 hash of the fixture TLS certificate.</param>
    /// <param name="root">Directory for checkpoint progress and result artifacts.</param>
    /// <param name="storageRoot">Server storage directory sampled for temporary files.</param>
    /// <param name="process">Fixture server process sampled during the checkpoint.</param>
    /// <param name="cancellationToken">Token used to cancel verification requests and progress writes.</param>
    /// <param name="atomicSettings">Uses the typed settings endpoint and P3 reporting when true. Uses legacy updates and P1 reporting when false.</param>
    public static async Task RunP1Async(HttpClient client, string apiKey, Guid tenantId, Guid tenantGuid,
        string certificateHash, string root, string storageRoot, Process process, CancellationToken cancellationToken, bool atomicSettings = false)
    {
        var checks = new List<object>(); var measurements = new List<object>(); var failures = new List<string>();
        var phase = atomicSettings ? "p3" : "p1";
        using var resources = new ServerResourceMonitor(process, root, storageRoot);
        // Use the same scenario setting names against either the atomic or legacy fixture API.
        async Task Setting(string name,long value)
        {
            if (atomicSettings)
            {
                const string path="ui-api/settings/file-transfer";
                var current=await client.GetFromJsonAsync<JsonObject>(path,cancellationToken)??throw new InvalidOperationException("Missing typed settings.");
                var settings=(JsonObject)current["settings"]!.DeepClone();settings[char.ToLowerInvariant(name[0])+name[1..]]=value;
                using var response=await client.PutAsJsonAsync(path,new{expectedRevision=current["persistedRevision"]!.GetValue<long>(),settings},cancellationToken);
                Require(response.IsSuccessStatusCode,"Atomic checkpoint setting "+name+" "+(int)response.StatusCode);
            }
            else
            {
                using var response=await client.PutAsJsonAsync("ui-api/system-settings/FileTransferLimiter."+name,new{value=value.ToString(System.Globalization.CultureInfo.InvariantCulture)},cancellationToken);
                Require(response.IsSuccessStatusCode,"Legacy setting update "+name+" "+(int)response.StatusCode);
            }
        }
        async Task Check(string name,Func<Task> operation){var watch=Stopwatch.StartNew();try{await operation();checks.Add(new{name,passed=true,seconds=watch.Elapsed.TotalSeconds});Console.WriteLine("PASS: "+name);}catch(Exception error){failures.Add(name);checks.Add(new{name,passed=false,seconds=watch.Elapsed.TotalSeconds,error=error.Message});Console.WriteLine("FAIL: "+name+": "+error.Message);}await File.WriteAllTextAsync(Path.Combine(root,phase+"-progress.json"),JsonSerializer.Serialize(new{checks,measurements},Json),cancellationToken);}
        async Task<Guid> Upload(long size,bool chunked=false,bool before=false,Version? version=null){using var form=new MultipartFormDataContent();if(before)form.Add(new StringContent("before"),"category");using var content=new PatternContent(size,chunked);form.Add(content,"file","checkpoint.bin");if(!before)form.Add(new StringContent("after"),"category");using var request=new HttpRequestMessage(HttpMethod.Post,"api/files"){Content=form,Version=version??HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact};using var response=await client.SendAsync(request,cancellationToken);var text=await response.Content.ReadAsStringAsync(cancellationToken);Require(response.IsSuccessStatusCode,"Upload "+(int)response.StatusCode+" "+text);Require(response.Version==request.Version,"Upload protocol.");using var json=JsonDocument.Parse(text);var file=json.RootElement.GetProperty("file");Require(file.GetProperty("sha256").GetString()!.Equals(PatternContent.Hash(size),StringComparison.OrdinalIgnoreCase),"Upload SHA256.");lock(measurements)measurements.Add(new{name="upload-client-transport-serialization",payloadBytes=size,serializationSeconds=content.SerializationSeconds,note="Transport serialization completion, not exact server consumption; TLS/socket buffering remains relevant."});return file.GetProperty("fileGuid").GetGuid();}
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
                using var completed=await client.PostAsync($"api/multipart/{id}/complete",null,cancellationToken);Require(completed.IsSuccessStatusCode,"Multipart completion.");var merged=false;for(var i=0;i<200;i++){using var status=await client.GetFromJsonAsync<JsonDocument>($"api/multipart/{id}/status",cancellationToken);if(status!.RootElement.GetProperty("status").GetInt32()==3){Require(status.RootElement.GetProperty("finalChecksumSha256").GetString()!.Equals(PatternContent.Hash(10*MiB),StringComparison.OrdinalIgnoreCase),"Merged SHA256.");if(atomicSettings){Require(status.RootElement.GetProperty("fileGuid").GetGuid()==id,"Completed multipart exposes stable public file identity.");await Download(id,10*MiB);}merged=true;break;}await Task.Delay(50,cancellationToken);}Require(merged,"Multipart merge finished.");
            });
            if(atomicSettings){
                await Setting("UploadBytesPerSecond",50*MiB);await Setting("DownloadBytesPerSecond",100*MiB);
                await Check("concurrent-first-seen-deduplication-and-reference-isolation",async()=>{
                    var ids=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Upload(7*MiB)));Require(ids.Distinct().Count()==4,"Separate tenant references.");var metadata=await Task.WhenAll(ids.Select(id=>client.GetFromJsonAsync<JsonObject>($"api/files/{id}/metadata",cancellationToken)));Require(metadata.Select(item=>item!["storedFileId"]!.GetValue<Guid>()).Distinct().Count()==1,"First-seen duplicate uploads share one stored object.");using(var deleted=await client.DeleteAsync("api/files/"+ids[0],cancellationToken))Require(deleted.IsSuccessStatusCode,"Delete one reference.");await Task.WhenAll(ids.Skip(1).Select(id=>Download(id,7*MiB)));
                });
                await Check("external-key-replacement-and-same-content-retry",async()=>{
                    async Task<Guid> Replace(long length,string key){using var form=new MultipartFormDataContent();form.Add(new PatternContent(length),"file","replace.bin");form.Add(new StringContent(key),"externalKey");using var response=await client.PostAsync("api/files",form,cancellationToken);Require(response.IsSuccessStatusCode,"Replace file.");using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));return json.RootElement.GetProperty("file").GetProperty("fileGuid").GetGuid();}
                    var key=Guid.NewGuid().ToString();var first=await Replace(6*MiB,key);var second=await Replace(4*MiB,key);var third=await Replace(4*MiB,key);Require(first==second&&second==third,"Replacement preserves public file identity.");await Download(second,4*MiB);
                });
            }

        }
        finally{
            var report=new{timestampUtc=DateTime.UtcNow,checks,measurements,resources=resources.Snapshot(),failures,limitations=new[]{"Direct Windows Kestrel pinned HTTPS only. Physical wire/disk I/O and managed allocation counters unavailable.","This checkpoint does not query administrative metrics; scheduler grants and application body counters are unavailable here, so throughput is client payload per complete operation elapsed.","TLS/socket buffers are not interpreted as application consumption; admission proof withholds the entire second request body and requires429 from headers alone."}};
            await File.WriteAllTextAsync(Path.Combine(root,phase+"-results.json"),JsonSerializer.Serialize(report,Json));Console.WriteLine("ARTIFACT_ROOT="+root);
        }
        Require(failures.Count==0,"Failed checkpoint scenarios: "+string.Join(", ",failures));
    }

    /// <summary>Checks atomic transfer settings updates, revision conflicts, runtime capabilities, and persistence after a fixture restart.</summary>
    /// <param name="client">Authenticated fixture client used to read and update transfer settings.</param>
    /// <param name="root">Directory for progress, results, and restart logs.</param>
    /// <param name="process">Fixture server stopped and restarted to confirm persistence.</param>
    /// <param name="cancellationToken">Token used to cancel fixture requests and restart polling.</param>
    public static async Task RunP2Async(HttpClient client, string root, Process process, CancellationToken cancellationToken)
    {
        const string path="ui-api/settings/file-transfer";
        var checks=new List<object>();var failures=new List<string>();Task<string>? restartStdout=null,restartStderr=null;
        async Task<JsonObject> Get()=>await client.GetFromJsonAsync<JsonObject>(path,cancellationToken)??throw new InvalidOperationException("Settings response missing.");
        // Submit the full settings snapshot using the current persisted revision unless the scenario supplies one.
        async Task<JsonObject> Save(JsonObject settings,long? expected=null){var current=await Get();using var response=await client.PutAsJsonAsync(path,new{expectedRevision=expected??current["persistedRevision"]!.GetValue<long>(),settings},cancellationToken);Require(response.IsSuccessStatusCode,"Atomic save "+(int)response.StatusCode+" "+await response.Content.ReadAsStringAsync(cancellationToken));return await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken)??throw new InvalidOperationException("Save response missing.");}
        async Task Check(string name,Func<Task> action){var watch=Stopwatch.StartNew();try{await action();checks.Add(new{name,passed=true,seconds=watch.Elapsed.TotalSeconds});Console.WriteLine("PASS: "+name);}catch(Exception error){failures.Add(name);checks.Add(new{name,passed=false,seconds=watch.Elapsed.TotalSeconds,error=error.Message});Console.WriteLine("FAIL: "+name+": "+error.Message);}await File.WriteAllTextAsync(Path.Combine(root,"p2-progress.json"),JsonSerializer.Serialize(new{checks},Json),cancellationToken);}
        var initial=await Get();var initialSettings=(JsonObject)initial["settings"]!.DeepClone();var desired=(JsonObject)initialSettings.DeepClone();
        desired["maxConcurrentUploads"]=3;desired["maxConcurrentDownloads"]=7;desired["uploadBytesPerSecond"]=524288L;desired["downloadBytesPerSecond"]=1048577L;desired["minPartSizeBytes"]=5*MiB;desired["maxPartSizeBytes"]=6*MiB;desired["cleanupEnabled"]=false;desired["completedTaskRetentionDays"]=31;desired["multipartUploadSessionRetentionDays"]=32;desired["cleanupInitialDelay"]="00:00:01.2340000";desired["cleanupInterval"]="00:00:02.3450000";desired["logLevelDefault"]="Information";
        try{
            await Check("complete-12-field-snapshot-persisted-and-applied",async()=>{var saved=await Save(desired);Require(((JsonObject)saved["settings"]!).Count==12&&JsonNode.DeepEquals(saved["settings"],desired),"All12 values match exactly.");Require(saved["status"]!.GetValue<string>()=="Applied"&&saved["persistedRevision"]!.GetValue<long>()==saved["appliedRevision"]!.GetValue<long>(),"Persisted/applied revisions agree.");var read=await Get();Require(JsonNode.DeepEquals(saved["settings"],read["settings"]),"Database-backed GET round-trip.");});
            await Check("authenticated-multipart-capabilities-reflect-runtime-settings",async()=>{
                using var response=await client.GetAsync("api/multipart/capabilities",cancellationToken);Require(response.IsSuccessStatusCode,"Capabilities response.");using var document=JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));var caps=document.RootElement;Require(caps.GetProperty("minPartSizeBytes").GetInt64()==5*MiB&&caps.GetProperty("maxPartSizeBytes").GetInt64()==6*MiB,"Runtime multipart size bounds are advertised exactly.");Require(caps.GetProperty("maxParts").GetInt32()==10000&&caps.GetProperty("maxSingleFileBytes").GetInt64()==134217728,"Part-count and standard upload policy advertised.");
            });
            await Check("invalid-complete-update-atomic-no-partial-save",async()=>{var before=await Get();var invalid=(JsonObject)before["settings"]!.DeepClone();invalid["uploadBytesPerSecond"]=5*MiB;invalid["minPartSizeBytes"]=7*MiB;using var response=await client.PutAsJsonAsync(path,new{expectedRevision=before["persistedRevision"]!.GetValue<long>(),settings=invalid},cancellationToken);Require(response.StatusCode==HttpStatusCode.BadRequest,"Coupled invalid multipart settings400.");var after=await Get();Require(JsonNode.DeepEquals(before["settings"],after["settings"])&&before["persistedRevision"]!.GetValue<long>()==after["persistedRevision"]!.GetValue<long>(),"Invalid snapshot leaves all12 values/revision unchanged.");});
            await Check("stale-revision409",async()=>{using var response=await client.PutAsJsonAsync(path,new{expectedRevision=initial["persistedRevision"]!.GetValue<long>(),settings=desired},cancellationToken);Require(response.StatusCode==HttpStatusCode.Conflict,"Stale revision409.");});
            await Check("all-managed-generic-setting-writes-blocked",async()=>{
                var keys=new Dictionary<string,string>{["FileTransferLimiter.MaxConcurrentUploads"]="maxConcurrentUploads",["FileTransferLimiter.MaxConcurrentDownloads"]="maxConcurrentDownloads",["FileTransferLimiter.UploadBytesPerSecond"]="uploadBytesPerSecond",["FileTransferLimiter.DownloadBytesPerSecond"]="downloadBytesPerSecond",["MultipartSetting.MinPartSizeBytes"]="minPartSizeBytes",["MultipartSetting.MaxPartSizeBytes"]="maxPartSizeBytes",["FileStorageCleanup.Enabled"]="cleanupEnabled",["FileStorageCleanup.CompletedTaskRetentionDays"]="completedTaskRetentionDays",["FileStorageCleanup.MultipartUploadSessionRetentionDays"]="multipartUploadSessionRetentionDays",["FileStorageCleanup.InitialDelay"]="cleanupInitialDelay",["FileStorageCleanup.Interval"]="cleanupInterval",["Logging.LogLevel.Default"]="logLevelDefault"};
                var before=await Get();foreach(var key in keys){using var response=await client.PutAsJsonAsync("ui-api/system-settings/"+key.Key,new{value=before["settings"]![key.Value]!.ToString()},cancellationToken);Require(response.StatusCode==HttpStatusCode.BadRequest,"Generic managed write blocked: "+key.Key);}var after=await Get();Require(JsonNode.DeepEquals(before["settings"],after["settings"])&&before["persistedRevision"]!.GetValue<long>()==after["persistedRevision"]!.GetValue<long>(),"Generic attempts cannot mutate snapshot/revision.");
            });
            await Check("512KiB-MiB-plus-one-long-max-exact-roundtrip",async()=>{foreach(var rate in new[]{524288L,1048577L,long.MaxValue}){var values=(JsonObject)desired.DeepClone();values["uploadBytesPerSecond"]=rate;values["downloadBytesPerSecond"]=rate;var saved=await Save(values);Require(saved["settings"]!["uploadBytesPerSecond"]!.GetValue<long>()==rate&&saved["settings"]!["downloadBytesPerSecond"]!.GetValue<long>()==rate,"64-bit exact saved value.");var read=await Get();Require(read["settings"]!["uploadBytesPerSecond"]!.GetValue<long>()==rate&&read["settings"]!["downloadBytesPerSecond"]!.GetValue<long>()==rate,"64-bit exact persisted value.");}await Save(desired);});
            await Check("concurrent-CAS-updates-exactly-one-winner",async()=>{var current=await Get();var revision=current["persistedRevision"]!.GetValue<long>();var first=(JsonObject)desired.DeepClone();var second=(JsonObject)desired.DeepClone();first["uploadBytesPerSecond"]=786432L;second["uploadBytesPerSecond"]=2097153L;var tasks=new[]{client.PutAsJsonAsync(path,new{expectedRevision=revision,settings=first},cancellationToken),client.PutAsJsonAsync(path,new{expectedRevision=revision,settings=second},cancellationToken)};var responses=await Task.WhenAll(tasks);try{Require(responses.Count(r=>r.IsSuccessStatusCode)==1&&responses.Count(r=>r.StatusCode==HttpStatusCode.Conflict)==1,"One CAS winner, one conflict.");var read=await Get();Require(JsonNode.DeepEquals(read["settings"],first)||JsonNode.DeepEquals(read["settings"],second),"Complete winner snapshot persisted.");}finally{foreach(var response in responses)response.Dispose();}await Save(desired);});
            await Check("process-restart-restores-all12-and-applied-revision",async()=>{
                var before=await Get();process.Kill(entireProcessTree:true);await process.WaitForExitAsync(cancellationToken);Require(process.Start(),"Restart application.");restartStdout=process.StandardOutput.ReadToEndAsync();restartStderr=process.StandardError.ReadToEndAsync();JsonObject? restored=null;
                for(var i=0;i<150;i++){if(process.HasExited)throw new InvalidOperationException("Restart exited; inspect private restart logs.");try{using var response=await client.GetAsync(path,cancellationToken);if(response.IsSuccessStatusCode){restored=await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);break;}}catch(HttpRequestException){}await Task.Delay(100,cancellationToken);}Require(restored is not null,"Restart readiness.");Require(JsonNode.DeepEquals(before["settings"],restored!["settings"]),"All12 settings restored exactly.");Require(before["persistedRevision"]!.GetValue<long>()==restored["persistedRevision"]!.GetValue<long>()&&restored["persistedRevision"]!.GetValue<long>()==restored["appliedRevision"]!.GetValue<long>()&&restored["status"]!.GetValue<string>()=="Applied","Persisted revision applied before readiness.");
            });
        }
        finally{
            JsonObject? final=null;if(!process.HasExited){try{await Save(initialSettings);final=await Get();}catch(Exception error){failures.Add("restore-initial-settings: "+error.Message);}}
            var report=new{timestampUtc=DateTime.UtcNow,checks,initial,final,failures,limitations=new[]{"Real Windows Kestrel pinned HTTPS and isolated SQLite. P2 gate does not require P4 metrics.","Atomic validation rollback, CAS and restart are observable public-API checks; injected mid-transaction/publication failures remain separate repository integration tests."}};await File.WriteAllTextAsync(Path.Combine(root,"p2-results.json"),JsonSerializer.Serialize(report,Json));
            if(restartStdout is not null){if(!process.HasExited)process.Kill(entireProcessTree:true);await process.WaitForExitAsync();await File.WriteAllTextAsync(Path.Combine(root,"restart-stdout.log"),await restartStdout);await File.WriteAllTextAsync(Path.Combine(root,"restart-stderr.log"),await restartStderr!);}Console.WriteLine("ARTIFACT_ROOT="+root);
        }
        Require(failures.Count==0,"Failed P2 scenarios: "+string.Join(", ",failures));
    }

    /// <summary>Checks public liveness and readiness alongside occupied transfer capacity, and verifies monitoring history and access rules.</summary>
    /// <param name="client">Administrator fixture client used for settings and transfer monitoring.</param>
    /// <param name="apiKey">Fixture API key used to test monitoring access with an API token.</param>
    /// <param name="tenantGuid">Public tenant identifier used by the stalled transfer and API-token requests.</param>
    /// <param name="certificateHash">Expected SHA-256 hash of the fixture TLS certificate.</param>
    /// <param name="root">Directory where the health results are written.</param>
    /// <param name="cancellationToken">Token used to cancel requests, polling, and the results write.</param>
    public static async Task RunHealthAsync(HttpClient client,string apiKey,Guid tenantGuid,string certificateHash,string root,CancellationToken cancellationToken)
    {
        var results=new List<object>();var failures=new List<string>();
        async Task Check(string name,Func<Task> action){try{await action();results.Add(new{name,passed=true});Console.WriteLine("PASS: "+name);}catch(Exception error){failures.Add(name);results.Add(new{name,passed=false,error=error.Message});Console.WriteLine("FAIL: "+name+": "+error.Message);}}
        var current=await client.GetFromJsonAsync<JsonObject>("ui-api/settings/file-transfer",cancellationToken)??throw new InvalidOperationException("Settings missing.");var settings=(JsonObject)current["settings"]!.DeepClone();settings["maxConcurrentUploads"]=1;settings["maxConcurrentDownloads"]=1;
        using(var response=await client.PutAsJsonAsync("ui-api/settings/file-transfer",new{expectedRevision=current["persistedRevision"]!.GetValue<long>(),settings},cancellationToken))Require(response.IsSuccessStatusCode,"Set private probe capacity.");
        using var anonymousHandler=new HttpClientHandler{AllowAutoRedirect=false,ServerCertificateCustomValidationCallback=(_,presented,_,_)=>presented?.GetCertHashString(HashAlgorithmName.SHA256)==certificateHash};using var anonymous=new HttpClient(anonymousHandler){BaseAddress=client.BaseAddress};
        using(var active=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken)){
            await active.SendPrefix(cancellationToken);var admitted=false;
            for(var i=0;i<100;i++){var snapshot=await client.GetFromJsonAsync<JsonObject>("ui-api/transfers",cancellationToken);if(Number(Direction(snapshot!,"upload"),"activeTransfers")==1){admitted=true;break;}await Task.Delay(30,cancellationToken);}Require(admitted,"Probe owns the single upload slot.");
            await Check("public-health-ready-and-live-under-occupied-capacity",async()=>{using var live=await anonymous.GetAsync("health/live",cancellationToken);using var ready=await anonymous.GetAsync("health/ready",cancellationToken);Require(live.IsSuccessStatusCode&&ready.IsSuccessStatusCode,"Occupied normal capacity remains live and ready.");});
            await Task.Delay(1600,cancellationToken);
            foreach(var window in new[]{60,300,900})await Check("history-window-"+window,async()=>{
                var snapshot=await client.GetFromJsonAsync<JsonObject>("ui-api/transfers?windowSeconds="+window,cancellationToken)??throw new InvalidOperationException("History missing.");Require(snapshot["scope"]!.GetValue<string>()=="Process","Process scope.");var history=snapshot["history"]!.AsArray();Require(history.Count is >0 and <=60,"Bounded populated history.");DateTimeOffset? previous=null;var moving=false;
                foreach(var point in history.OfType<JsonObject>()){var timestamp=DateTimeOffset.Parse(point["timestampUtc"]!.GetValue<string>(),System.Globalization.CultureInfo.InvariantCulture);Require(timestamp.Offset==TimeSpan.Zero&&(!previous.HasValue||timestamp>=previous.Value),"UTC ordered history.");previous=timestamp;var up=point["uploadBytesPerSecond"]!.GetValue<double>();var down=point["downloadBytesPerSecond"]!.GetValue<double>();Require(up>=0&&down>=0&&point["uploadLimit"]!.GetValue<long>()>0&&point["downloadLimit"]!.GetValue<long>()>0,"Measured throughput with configured limit lines.");moving|=up>0||down>0;}Require(moving,"History records actual request-body consumption.");
            });
            await Check("unsupported-history-window400",async()=>{using var response=await client.GetAsync("ui-api/transfers?windowSeconds=61",cancellationToken);Require(response.StatusCode==HttpStatusCode.BadRequest,"Unsupported window rejected.");});
            await Check("anonymous-monitoring-denied",async()=>{using var response=await anonymous.GetAsync("ui-api/transfers",cancellationToken);Require(response.StatusCode==HttpStatusCode.Unauthorized||response.StatusCode==HttpStatusCode.Forbidden,"Anonymous monitoring denied.");});
            anonymous.DefaultRequestHeaders.Add("X-Api-Key",apiKey);anonymous.DefaultRequestHeaders.Add("X-Tenant-Id",tenantGuid.ToString());
            await Check("api-token-monitoring-denied-even-admin-token",async()=>{using var response=await anonymous.GetAsync("ui-api/transfers",cancellationToken);Require(response.StatusCode==HttpStatusCode.Unauthorized||response.StatusCode==HttpStatusCode.Forbidden,"Monitoring requires web administrator session.");});
        }
        await File.WriteAllTextAsync(Path.Combine(root,"health-results.json"),JsonSerializer.Serialize(new{timestampUtc=DateTime.UtcNow,checks=results,failures},Json),cancellationToken);Console.WriteLine("ARTIFACT_ROOT="+root);Require(failures.Count==0,"Health probe failures: "+string.Join(", ",failures));
    }

    /// <summary>Checks transfer integrity, budget accounting, backpressure, and temporary-file spooling through the configured proxy fixture.</summary>
    /// <param name="client">Authenticated HTTP client configured to send requests through the fixture proxy.</param>
    /// <param name="apiKey">Fixture API key for direct admission probes through the proxy.</param>
    /// <param name="tenantGuid">Public tenant identifier sent by direct proxy probes.</param>
    /// <param name="certificateHash">Expected SHA-256 hash of the proxy fixture TLS certificate.</param>
    /// <param name="root">Directory where the proxy verification report is written.</param>
    /// <param name="proxy">Running proxy fixture whose temporary directories are sampled.</param>
    /// <param name="token">Token used to cancel proxied requests and polling.</param>
    public static async Task RunProxyAsync(HttpClient client,string apiKey,Guid tenantGuid,string certificateHash,string root,NginxProxySession proxy,CancellationToken token)
    {
        var checks=new List<object>();var measurements=new List<object>();var failures=new List<string>();long peakClientTemp=0,peakResponseTemp=0;
        using var monitoringStop=new CancellationTokenSource();var monitoring=Task.Run(async()=>{while(!monitoringStop.IsCancellationRequested){try{long Size(string path)=>Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories).Sum(file=>new FileInfo(file).Length);peakClientTemp=Math.Max(peakClientTemp,Size(proxy.ClientTempPath));peakResponseTemp=Math.Max(peakResponseTemp,Size(proxy.ResponseTempPath));await Task.Delay(20,monitoringStop.Token);}catch(OperationCanceledException){break;}catch(IOException){}}});
        async Task<JsonObject> Stats()=>await client.GetFromJsonAsync<JsonObject>("ui-api/transfers",token)??throw new InvalidOperationException("Proxy monitoring missing.");
        async Task Configure(int slots,long up,long down){var current=await client.GetFromJsonAsync<JsonObject>("ui-api/settings/file-transfer",token)??throw new InvalidOperationException("Proxy settings missing.");var settings=(JsonObject)current["settings"]!.DeepClone();settings["maxConcurrentUploads"]=slots;settings["maxConcurrentDownloads"]=20;settings["uploadBytesPerSecond"]=up;settings["downloadBytesPerSecond"]=down;using var response=await client.PutAsJsonAsync("ui-api/settings/file-transfer",new{expectedRevision=current["persistedRevision"]!.GetValue<long>(),settings},token);Require(response.IsSuccessStatusCode,"Proxy settings update.");}
        async Task Check(string name,Func<Task> operation){try{await operation();checks.Add(new{name,passed=true});Console.WriteLine("PASS: "+name);}catch(Exception error){failures.Add(name);checks.Add(new{name,passed=false,error=error.Message});Console.WriteLine("FAIL: "+name+": "+error.Message);}}
        async Task<(Guid Id,double SendSeconds)> Upload(long length,Version? version=null,bool chunked=false){using var form=new MultipartFormDataContent();using var source=new PatternContent(length,chunked);form.Add(source,"file","proxy.bin");form.Add(new StringContent("proxy-after"),"category");using var request=new HttpRequestMessage(HttpMethod.Post,"api/files"){Content=form,Version=version??HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact};using var response=await client.SendAsync(request,token);Require(response.IsSuccessStatusCode,"Proxied upload "+(int)response.StatusCode);Require(response.Version==request.Version,"Frontend protocol negotiated.");using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));var file=json.RootElement.GetProperty("file");Require(file.GetProperty("sha256").GetString()!.Equals(PatternContent.Hash(length),StringComparison.OrdinalIgnoreCase)&&file.GetProperty("category").GetString()=="proxy-after","Proxied integrity and trailing metadata.");return(file.GetProperty("fileGuid").GetGuid(),source.SerializationSeconds);}
        async Task Download(Guid id,long length){using var response=await client.GetAsync("api/files/"+id,HttpCompletionOption.ResponseHeadersRead,token);Require(response.IsSuccessStatusCode,"Proxied download.");await using var stream=await response.Content.ReadAsStreamAsync(token);using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=new byte[64*1024];long total=0;while(true){var count=await stream.ReadAsync(buffer,token);if(count==0)break;hash.AppendData(buffer,0,count);total+=count;}Require(total==length&&Convert.ToHexString(hash.GetHashAndReset()).Equals(PatternContent.Hash(length),StringComparison.OrdinalIgnoreCase),"Proxied download SHA256/length.");}
        // Compare scheduler grants with the configured rate plus burst and outstanding capacity over the monitoring window.
        async Task Measure(string name,string direction,long rate,long payload,int concurrency,Func<Task> action){var observation=Stopwatch.StartNew();var before=await Stats();var clientWatch=Stopwatch.StartNew();await action();var clientSeconds=clientWatch.Elapsed.TotalSeconds;var after=await Stats();var seconds=observation.Elapsed.TotalSeconds;var first=Direction(before,direction);var last=Direction(after,direction);var granted=Number(last,"grantedBytes")-Number(first,"grantedBytes");var consumed=Number(last,"consumedBytes")-Number(first,"consumedBytes");var burst=Number(last,"burstCapacityBytes");var outstanding=Number(first,"outstandingBytes");var ceiling=rate*seconds+burst+outstanding;measurements.Add(new{name,configuredBytesPerSecond=rate,payloadBytes=payload,concurrency,seconds=clientSeconds,observationWindowSeconds=seconds,clientPayloadBytesPerSecond=payload/clientSeconds,applicationBodyBytes=consumed,schedulerGrantedBytes=granted,burstCapacityBytes=burst,startingOutstandingBytes=outstanding,budgetCeilingBytes=ceiling,grantedBudgetPassed=granted<=ceiling});Require(granted<=ceiling,"Proxy grant envelope.");}
        Guid low=Guid.Empty;double send=0;
        try{
            await Configure(4,512*1024,512*1024);
            await Check("proxy-single-upload-budget-integrity-backpressure",()=>Measure("proxy-single-upload","upload",512*1024,8*MiB,1,async()=>{var saved=await Upload(8*MiB);low=saved.Id;send=saved.SendSeconds;Require(send>1,"Streaming proxy must show observable backpressure compared with the sub-second buffered baseline.");}));
            await Check("proxy-single-download-budget-integrity",()=>Measure("proxy-single-download","download",512*1024,8*MiB,1,()=>Download(low,8*MiB)));
            await Configure(4,5*MiB,10*MiB);Guid[] files=[];
            await Check("proxy-four-uploads-share-aggregate-budget",()=>Measure("proxy-four-uploads","upload",5*MiB,8*MiB,4,async()=>{var saved=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Upload(2*MiB)));files=saved.Select(item=>item.Id).ToArray();}));
            await Check("proxy-four-downloads-share-aggregate-budget",()=>Measure("proxy-four-downloads","download",10*MiB,8*MiB,4,()=>Task.WhenAll(files.Select(id=>Download(id,2*MiB)))));
            await Check("proxy-http2-chunked-frontend-streaming",async()=>{var saved=await Upload(256*1024,HttpVersion.Version20,chunked:true);await Download(saved.Id,256*1024);});
            await Check("proxy-occupied-slot-rejects-headers-with-zero-body",async()=>{
                await Configure(1,512*1024,MiB);
                using(var active=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,token)){
                    await active.SendPrefix(token);var admitted=false;for(var i=0;i<100;i++){if(Number(Direction(await Stats(),"upload"),"activeTransfers")==1){admitted=true;break;}await Task.Delay(30,token);}Require(admitted,"Proxied stalled request admitted.");
                    using var rejected=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,token);Require(await rejected.ReadStatus(token)==429,"Proxy returns admission429 without receiving the rejected body.");
                }
                for(var i=0;i<100;i++){if(Number(Direction(await Stats(),"upload"),"activeTransfers")==0)break;await Task.Delay(50,token);}Require(Number(Direction(await Stats(),"upload"),"activeTransfers")==0,"Proxy disconnect releases admission.");
            });
            await Check("proxy-does-not-spool-request-or-response-bodies",()=>{Require(peakClientTemp==0&&peakResponseTemp==0,"Proxy temporary body files must remain empty with buffering disabled.");return Task.CompletedTask;});
        }
        finally{
            monitoringStop.Cancel();await monitoring;
            await File.WriteAllTextAsync(Path.Combine(root,"proxy-results.json"),JsonSerializer.Serialize(new{timestampUtc=DateTime.UtcNow,checks,measurements,lowUploadSerializationSeconds=send,peakClientBodyTemporaryBytes=peakClientTemp,peakResponseTemporaryBytes=peakResponseTemp,frontend="Pinned HTTPS HTTP/1.1 and HTTP/2",upstream="Verified HTTPS with fixture certificate trust and SNI localhost; HTTP/1.1",requestBuffering=false,responseBuffering=false,failures,limitations=new[]{"Windows portable Nginx is a beta implementation with one effective worker; this does not verify Linux Nginx/IIS/ARR.","Application grant/body accounting is distinct from transport buffering and physical-wire throughput. Client serialization timing is backpressure evidence, not exact server consumption.","Proxy body spooling is sampled every20ms; short zero-length file lifetimes may be missed."}},Json));Console.WriteLine("ARTIFACT_ROOT="+root);
        }
        Require(failures.Count==0,"Proxy failures: "+string.Join(", ",failures));
    }

    /// <summary>Runs the full transfer verification suite and writes scenario outcomes, metering windows, and resource observations.</summary>
    /// <param name="client">Authenticated client targeting the verification server.</param>
    /// <param name="apiKey">Fixture API key used by direct connection scenarios.</param>
    /// <param name="tenantId">Tenant identifier submitted to the multipart API.</param>
    /// <param name="tenantGuid">Public tenant identifier sent with direct transfer probe requests.</param>
    /// <param name="certificateHash">Expected SHA-256 hash of the server TLS certificate.</param>
    /// <param name="root">Directory for scenario reports and restart logs.</param>
    /// <param name="storageRoot">Fixture storage root sampled for temporary files.</param>
    /// <param name="process">Fixture server used for process monitoring and restart scenarios.</param>
    /// <param name="cancellationToken">Token used to cancel verification requests, waits, and report writes.</param>
    public static async Task RunAsync(HttpClient client, string apiKey, Guid tenantId, Guid tenantGuid,
        string certificateHash, string root, string storageRoot, Process process, CancellationToken cancellationToken)
    {
        var checks = new List<object>();
        var measurements = new List<object>();
        var failures = new List<string>();
        using var resources = new ServerResourceMonitor(process, root, storageRoot);
        Task<string>? restartStdout = null, restartStderr = null;
        JsonObject? firstProcessLastStatistics = null;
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
        // Wait for the observed transfer counters to satisfy the scenario condition.
        async Task Until(Func<JsonObject, bool> predicate, string message)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if (predicate(await Stats())) return;
                await Task.Delay(50, cancellationToken);
            }
            throw new InvalidOperationException(message);
        }
        // Capture the streamed request size and negotiated protocol alongside the file identity and digest.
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
            Require(file.GetProperty("category").GetString() == (metadataAfter ? "network-after" : "network-before"), "Multipart metadata preserved.");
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
        // Use monitoring snapshots to separate application-side transfer accounting from client elapsed time.
        async Task Measure(string name, string direction, long rate, int concurrency, long payload, Func<Task> operation)
        {
            var watch = Stopwatch.StartNew(); var before = await Stats();var clientWatch=Stopwatch.StartNew();await operation();var clientSeconds=clientWatch.Elapsed.TotalSeconds;
            await Until(snapshot=>Number(Direction(snapshot,direction),"activeTransfers")==0&&Number(Direction(snapshot,direction),"outstandingReservations")==0,"Measured transfer must finish accounting and release admission.");
            var after = await Stats(); var seconds = watch.Elapsed.TotalSeconds;
            var first = Direction(before, direction); var last = Direction(after, direction);
            var body = Number(last, "consumedBytes") - Number(first, "consumedBytes");
            var granted = Number(last, "grantedBytes") - Number(first, "grantedBytes");
            var burst = Number(last, "burstCapacityBytes");
            var allowance = Number(first, "outstandingBytes");
            var ceiling = rate * seconds + burst + allowance;
            measurements.Add(new { name, configuredBytesPerSecond = rate, concurrency, payloadBytes = payload, seconds=clientSeconds, observationWindowSeconds=seconds, clientPayloadBytesPerSecond = payload / clientSeconds, applicationBodyBytes = body, schedulerGrantedBytes = granted, burstCapacityBytes = burst, startingOutstandingBytes = allowance, budgetCeilingBytes = ceiling, grantedBudgetPassed = granted <= ceiling, protocol = "HTTPS HTTP/1.1", measurementWindow = "Before statistics request through after statistics response; includes application processing and loopback observations." });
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
        await Check("existing-range-disabled-semantics-remain-throttled",async()=>{
            var saved=await Upload(64*1024);using var request=new HttpRequestMessage(HttpMethod.Get,"api/files/"+saved.Id);request.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(0,1023);
            await Until(snapshot=>Number(Direction(snapshot,"download"),"activeTransfers")==0,"Prior download accounting completes.");
            var before=await Stats();using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellationToken);Require(response.StatusCode==HttpStatusCode.OK,"Existing range support remains disabled; complete representation returned.");Require(response.Content.Headers.ContentLength==64*1024,"Complete body length preserved.");await response.Content.CopyToAsync(Stream.Null,cancellationToken);await Until(snapshot=>Number(Direction(snapshot,"download"),"activeTransfers")==0&&Number(Direction(snapshot,"download"),"outstandingReservations")==0,"Range response accounting completes.");var after=await Stats();Require(Number(Direction(after,"download"),"consumedBytes")-Number(Direction(before,"download"),"consumedBytes")==64*1024,"Range header cannot bypass response byte accounting.");
        });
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
                using(var live=await client.GetAsync("health/live",cancellationToken))Require(live.IsSuccessStatusCode,"Normal occupied capacity preserves liveness.");
                using(var ready=await client.GetAsync("health/ready",cancellationToken))Require(ready.IsSuccessStatusCode,"Normal occupied capacity preserves readiness.");
                using(var rejected=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken))Require(await rejected.ReadStatus(cancellationToken)==429,"Occupied upload must reject429 without request body.");
                var updatesStartedUtc=DateTime.UtcNow;
                for(var i=0;i<1000;i++)await Configure(1,1,i%2==0?512*1024:1024*1024,MiB);
                var during=await Stats();process.Refresh();Require(Number(Direction(during,"upload"),"activeTransfers")==1,"Settings preserve active lease.");
                using(var rejected=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken))Require(await rejected.ReadStatus(cancellationToken)==429,"Updates must not reset admission.");
                measurements.Add(new{name="1000-live-updates",startedUtc=updatesStartedUtc,endedUtc=DateTime.UtcNow,before,during,serverProcessHandlesBefore=startHandles,serverProcessHandlesAfter=process.HandleCount,serverPrivateBytesBefore=startPrivate,serverPrivateBytesAfter=process.PrivateMemorySize64});
            }
            await Until(s=>Number(Direction(s,"upload"),"activeTransfers")==0 && Number(Direction(s,"upload"),"outstandingReservations")==0,"Disconnected upload must release lease and reservations.");
            process.Refresh();measurements.Add(new{name="1000-updates-after-disconnect-cleanup",statistics=await Stats(),serverHandleCount=process.HandleCount,serverPrivateBytes=process.PrivateMemorySize64});
        });
        await Check("unauthorized-upload-download-no-admission",async()=>{
            foreach(var window in new[]{60,300,900}){
                var snapshot=await client.GetFromJsonAsync<JsonObject>(statsPath+"?windowSeconds="+window,cancellationToken)??throw new InvalidOperationException("History response missing.");Require(snapshot["scope"]!.GetValue<string>()=="Process","Document process-only scope.");var history=snapshot["history"]!.AsArray();Require(history.Count is >0 and <=60,"History aggregation has bounded populated output.");DateTimeOffset? previous=null;var moving=false;
                foreach(var point in history.OfType<JsonObject>()){var timestamp=DateTimeOffset.Parse(point["timestampUtc"]!.GetValue<string>(),System.Globalization.CultureInfo.InvariantCulture);Require(timestamp.Offset==TimeSpan.Zero&&(!previous.HasValue||timestamp>=previous.Value),"History timestamps are UTC and ordered.");previous=timestamp;var up=point["uploadBytesPerSecond"]!.GetValue<double>();var down=point["downloadBytesPerSecond"]!.GetValue<double>();Require(up>=0&&down>=0&&point["uploadLimit"]!.GetValue<long>()>0&&point["downloadLimit"]!.GetValue<long>()>0,"History includes measured rates and configured limit lines.");moving|=up>0||down>0;}Require(moving,"History observes actual transfer activity.");
            }
            using(var invalidWindow=await client.GetAsync(statsPath+"?windowSeconds=61",cancellationToken))Require(invalidWindow.StatusCode==HttpStatusCode.BadRequest,"Unsupported history window400.");
            var before=await Stats();using var anonymousHandler=new HttpClientHandler{ServerCertificateCustomValidationCallback=(_,presented,_,_)=>presented?.GetCertHashString(HashAlgorithmName.SHA256)==certificateHash};using var anonymous=new HttpClient(anonymousHandler){BaseAddress=client.BaseAddress};
            using(var monitoring=await anonymous.GetAsync(statsPath,cancellationToken))Require(monitoring.StatusCode==HttpStatusCode.Unauthorized||monitoring.StatusCode==HttpStatusCode.Forbidden,"Anonymous monitoring denied.");
            using var invalid=new StringContent("not multipart");using var upload=await anonymous.PostAsync("api/files",invalid,cancellationToken);using var download=await anonymous.GetAsync("api/files/"+low,cancellationToken);Require(upload.StatusCode==HttpStatusCode.Unauthorized&&download.StatusCode==HttpStatusCode.Unauthorized,"Unauthorized endpoints401.");var after=await Stats();Require(Number(Direction(before,"upload"),"admitted")==Number(Direction(after,"upload"),"admitted")&&Number(Direction(before,"download"),"admitted")==Number(Direction(after,"download"),"admitted"),"Unauthorized operations must not acquire a transfer.");
        });
        await Check("tenant-part-ownership-and-token-permissions-before-admission",async()=>{
            using var tenantDocument=await client.GetFromJsonAsync<JsonDocument>("ui-api/tenants/"+tenantId,cancellationToken);var userId=tenantDocument!.RootElement.GetProperty("userId").GetGuid();
            using var created=await client.PostAsJsonAsync("ui-api/tenants",new{userId,name="network-isolation"},cancellationToken);Require(created.IsSuccessStatusCode,"Create isolated second tenant.");using var createdJson=JsonDocument.Parse(await created.Content.ReadAsStringAsync(cancellationToken));var otherId=createdJson.RootElement.GetProperty("id").GetGuid();var otherGuid=createdJson.RootElement.GetProperty("tenantGuid").GetGuid();
            async Task<string> Token(Guid id,bool write){using var response=await client.PostAsJsonAsync($"ui-api/tenants/{id}/api-tokens",new{name="network-test",canRead=true,canWrite=write,canDelete=true,isAdmin=false},cancellationToken);Require(response.IsSuccessStatusCode,"Create constrained token.");using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));return json.RootElement.GetProperty("token").GetString()!;}
            var otherToken=await Token(otherId,true);var readOnly=await Token(tenantId,false);var writer=await Token(tenantId,true);
            using var isolatedHandler=new HttpClientHandler{AllowAutoRedirect=false,ServerCertificateCustomValidationCallback=(_,presented,_,_)=>presented?.GetCertHashString(HashAlgorithmName.SHA256)==certificateHash};using var isolated=new HttpClient(isolatedHandler){BaseAddress=client.BaseAddress};isolated.DefaultRequestHeaders.Add("X-Api-Key",otherToken);isolated.DefaultRequestHeaders.Add("X-Tenant-Id",otherGuid.ToString());
            using var initialized=await client.PostAsJsonAsync("api/multipart/init",new{tenantId,fileName="owned.bin",fileSize=MiB,partSize=5*MiB},cancellationToken);Require(initialized.IsSuccessStatusCode,"Owned session initialization.");using var initializedJson=JsonDocument.Parse(await initialized.Content.ReadAsStringAsync(cancellationToken));var uploadId=initializedJson.RootElement.GetProperty("uploadId").GetGuid();
            using(var sdkHandler=new HttpClientHandler{AllowAutoRedirect=false,ServerCertificateCustomValidationCallback=(_,presented,_,_)=>presented?.GetCertHashString(HashAlgorithmName.SHA256)==certificateHash})
            using(var sdk=new scp_fs_cli.Services.FscFileStorageClient(new scp_fs_cli.Infrastructure.ClientConfig(client.BaseAddress!.ToString(),writer,tenantId),sdkHandler)){
                var sdkPath=Path.Combine(root,"sdk-input.bin");await File.WriteAllBytesAsync(sdkPath,new byte[1024*1024],cancellationToken);
                var saved=await sdk.UploadWholeFileAsync(new FileInfo(sdkPath),"sdk",null,_=>{},cancellationToken);Require(saved.Success&&saved.File is not null,"Actual SDK upload contract.");
                using var destination=new MemoryStream();await sdk.DownloadFileToAsync(saved.File!.FileGuid,destination,cancellationToken);Require(destination.Length==MiB&&destination.GetBuffer().AsSpan(0,(int)destination.Length).IndexOfAnyExcept((byte)0)<0,"Actual SDK streamed download integrity.");
                // Fixture-only constructor injection trusts exactly the ephemeral test certificate;
                // production clients retain their normal platform certificate validation.
                using(var adminHandler=new HttpClientHandler{AllowAutoRedirect=false,ServerCertificateCustomValidationCallback=(_,presented,_,_)=>presented?.GetCertHashString(HashAlgorithmName.SHA256)==certificateHash})
                {
                    var constructor=typeof(fsc_adm_cli.Services.FscAdminApiClient).GetConstructors(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Single(c=>c.GetParameters().Length==7);
                    using var admin=(fsc_adm_cli.Services.FscAdminApiClient)constructor.Invoke(new object?[]{client.BaseAddress.ToString(),"",null,null,null,false,adminHandler});
                    var adminSaved=await admin.UploadStreamAsync(writer,"admin-stream.bin",File.OpenRead(sdkPath),"sdk",null,cancellationToken);
                    Require(adminSaved.Success&&adminSaved.Status=="Success"&&adminSaved.File is not null,"Actual admin SDK numeric upload-status contract.");
                    Require((int)adminSaved.File!.FilestoreStateCompress==(int)saved.File!.FilestoreStateCompress,"Both SDKs read the actual stateCompress response field.");
                    var adminPath=Path.Combine(root,"sdk-admin-download.bin");
                    await using(var output=File.Create(adminPath))await admin.DownloadFileToAsync(writer,adminSaved.File.FileGuid,output,cancellationToken);
                    await using var downloaded=File.OpenRead(adminPath);var digest=await SHA256.HashDataAsync(downloaded,cancellationToken);
                    Require(downloaded.Length==MiB&&Convert.ToHexString(digest)==Convert.ToHexString(SHA256.HashData(new byte[1024*1024])),"Actual admin SDK streamed file download integrity.");
                }
                var part=await sdk.UploadPartAsync(new FileInfo(sdkPath),uploadId,1,5*MiB,_=>{},cancellationToken);Require(part.UploadId==uploadId&&part.PartNumber==1,"Actual SDK multipart identity.");var status=await sdk.GetMultipartStatusAsync(uploadId,cancellationToken);Require(status.UploadedPartCount==1,"Actual SDK multipart status contract.");
            }
            var before=await Stats();
            using(var status=await isolated.GetAsync($"api/multipart/{uploadId}/status",cancellationToken))Require(status.StatusCode==HttpStatusCode.Forbidden,"Other tenant cannot read multipart ownership.");
            using(var file=await isolated.GetAsync("api/files/"+low,HttpCompletionOption.ResponseHeadersRead,cancellationToken))Require(file.StatusCode==HttpStatusCode.NotFound||file.StatusCode==HttpStatusCode.Forbidden,"Other tenant cannot download file.");
            using(var denied=await RawUpload.Connect(client.BaseAddress!,otherToken,otherGuid,certificateHash,8*MiB,cancellationToken,$"/api/multipart/{uploadId}/parts/1","PUT"))Require(await denied.ReadStatus(cancellationToken)==403,"Cross-tenant part rejected before body.");
            using(var denied=await RawUpload.Connect(client.BaseAddress!,readOnly,tenantGuid,certificateHash,8*MiB,cancellationToken))Require(await denied.ReadStatus(cancellationToken)==403,"Read-only token upload rejected before body.");
            using(var admin=await isolated.GetAsync(statsPath,cancellationToken))Require(admin.StatusCode==HttpStatusCode.Unauthorized||admin.StatusCode==HttpStatusCode.Forbidden,"Token cannot enter web admin monitoring.");
            var after=await Stats();Require(Number(Direction(before,"upload"),"admitted")==Number(Direction(after,"upload"),"admitted")&&Number(Direction(before,"download"),"admitted")==Number(Direction(after,"download"),"admitted"),"Denied operations do not acquire slots.");
            using var aborted=await client.PostAsync($"api/multipart/{uploadId}/abort",null,cancellationToken);Require(aborted.IsSuccessStatusCode,"Clean up owned idle session.");
        });
        await Check("live-speed-reduction-and-increase",async()=>{
            await Configure(4,20,5*MiB,10*MiB);var transfer=Upload(32*MiB);await Until(s=>Number(Direction(s,"upload"),"activeTransfers")>0,"Upload active.");
            await Configure(4,20,512*1024,10*MiB);var watch=Stopwatch.StartNew();var before=await Stats();await Task.Delay(2200,cancellationToken);var after=await Stats();var seconds=watch.Elapsed.TotalSeconds;
            var granted=Number(Direction(after,"upload"),"grantedBytes")-Number(Direction(before,"upload"),"grantedBytes");var burst=Number(Direction(before,"upload"),"burstCapacityBytes");Require(granted<=512*1024*seconds+burst,"Active transfer respects reduced rate.");
            await Configure(4,20,5*MiB,10*MiB);watch.Restart();var beforeIncrease=await Stats();await Task.Delay(1200,cancellationToken);var afterIncrease=await Stats();var increaseSeconds=watch.Elapsed.TotalSeconds;
            var increaseGranted=Number(Direction(afterIncrease,"upload"),"grantedBytes")-Number(Direction(beforeIncrease,"upload"),"grantedBytes");
            Require(increaseGranted>512*1024*increaseSeconds+512*1024/10,"An existing transfer must exceed the old low-rate envelope after increase.");
            Require(increaseGranted<=5*MiB*increaseSeconds+Number(Direction(afterIncrease,"upload"),"burstCapacityBytes"),"Increased rate still obeys its grant envelope.");
            var saved=await transfer;await Download(saved.Id,32*MiB);measurements.Add(new{name="live-rate-change",reducedWindowSeconds=seconds,reducedGrantedBytes=granted,increasedWindowSeconds=increaseSeconds,increasedGrantedBytes=increaseGranted,before,after,beforeIncrease,afterIncrease});
        });
        await Check("stalled-clients-do-not-block-unrelated-transfer",async()=>{
            await Configure(2,2,MiB,MiB);
            using(var stalled=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken)){
                await stalled.SendPrefix(cancellationToken);await Until(s=>Number(Direction(s,"upload"),"activeTransfers")==1,"Stalled upload admitted.");
                using var bounded=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);bounded.CancelAfter(TimeSpan.FromSeconds(10));await Upload(2*MiB,token:bounded.Token);
                Require(Number(Direction(await Stats(),"upload"),"activeTransfers")==1,"Unrelated upload completes while stalled request retains its own slot.");
            }
            await Until(s=>Number(Direction(s,"upload"),"activeTransfers")==0,"Stalled upload cleanup.");
            using(var stalled=await client.GetAsync("api/files/"+high,HttpCompletionOption.ResponseHeadersRead,cancellationToken)){
                Require(stalled.IsSuccessStatusCode,"Stalled download starts.");
                using var bounded=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);bounded.CancelAfter(TimeSpan.FromSeconds(15));await Download(low,8*MiB,token:bounded.Token);
            }
            await Until(s=>Number(Direction(s,"download"),"activeTransfers")==0,"Stalled download cleanup.");
        });
        await Check("download-rejection-and-disconnect-release",async()=>{
            await Configure(4,1,5*MiB,512*1024);
            using(var response=await client.GetAsync("api/files/"+high,HttpCompletionOption.ResponseHeadersRead,cancellationToken)){
                Require(response.IsSuccessStatusCode,"First download starts.");using var rejected=await client.GetAsync("api/files/"+high,HttpCompletionOption.ResponseHeadersRead,cancellationToken);Require(rejected.StatusCode==HttpStatusCode.TooManyRequests,"Download admission429.");
            }
            await Until(s=>Number(Direction(s,"download"),"activeTransfers")==0,"Aborted download releases capacity.");
        });
        await Check("legacy-multipart-identity-after-file-counted-once",async()=>{
            await Configure(4,20,5*MiB,10*MiB);
            using var initialized=await client.PostAsJsonAsync("api/multipart/init",new{tenantId,fileName="legacy.bin",fileSize=MiB,partSize=5*MiB},cancellationToken);Require(initialized.IsSuccessStatusCode,"Legacy session init.");using var initial=JsonDocument.Parse(await initialized.Content.ReadAsStringAsync(cancellationToken));var id=initial.RootElement.GetProperty("uploadId").GetGuid();
            using var form=new MultipartFormDataContent();form.Add(new PatternContent(MiB),"file","legacy-part.bin");form.Add(new StringContent(id.ToString()),"uploadId");form.Add(new StringContent("1"),"partNumber");form.Add(new StringContent(PatternContent.Hash(MiB)),"partChecksumSha256");var expectedBody=form.Headers.ContentLength!.Value;
            var before=await Stats();using var response=await client.PostAsync("api/multipart/part",form,cancellationToken);Require(response.IsSuccessStatusCode,"Legacy metadata-after part upload.");var after=await Stats();Require(Number(Direction(after,"upload"),"consumedBytes")-Number(Direction(before,"upload"),"consumedBytes")==expectedBody,"HTTP body including framing counted exactly once.");Require(Number(Direction(after,"upload"),"admitted")-Number(Direction(before,"upload"),"admitted")==1,"Exactly one request admission.");
            using var status=await client.GetFromJsonAsync<JsonDocument>($"api/multipart/{id}/status",cancellationToken);Require(status!.RootElement.GetProperty("uploadedPartCount").GetInt32()==1,"Legacy part registered.");using var aborted=await client.PostAsync($"api/multipart/{id}/abort",null,cancellationToken);Require(aborted.IsSuccessStatusCode,"Legacy fixture cleanup.");
        });
        await Check("parallel-resumable-parts-share-budget-complete-retry",async()=>{
            await Configure(4,20,5*MiB,10*MiB);
            var partSize=5*MiB;using var initialized=await client.PostAsJsonAsync("api/multipart/init",new{tenantId,fileName="parallel.bin",fileSize=partSize*4,partSize,expectedChecksumSha256=PatternContent.Hash(partSize*4)},cancellationToken);Require(initialized.IsSuccessStatusCode,"Initialize multipart.");using var document=JsonDocument.Parse(await initialized.Content.ReadAsStringAsync(cancellationToken));var uploadId=document.RootElement.GetProperty("uploadId").GetGuid();
            async Task Part(int number){using var form=new MultipartFormDataContent();form.Add(new PatternContent(partSize),"file","part.bin");using var response=await client.PutAsync($"api/multipart/{uploadId}/parts/{number}",form,cancellationToken);Require(response.IsSuccessStatusCode,"Multipart part "+number+" "+(int)response.StatusCode);}
            await Measure("parallel-multipart-parts","upload",5*MiB,4,partSize*4,()=>Task.WhenAll(Enumerable.Range(1,4).Select(Part)));
            await Part(1);using var completed=await client.PostAsync($"api/multipart/{uploadId}/complete",null,cancellationToken);Require(completed.IsSuccessStatusCode,"Multipart completion queue.");
            var done=false;for(var i=0;i<200;i++){using var status=await client.GetFromJsonAsync<JsonDocument>($"api/multipart/{uploadId}/status",cancellationToken);if(status!.RootElement.GetProperty("status").GetInt32()==3){Require(status.RootElement.GetProperty("finalChecksumSha256").GetString()!.Equals(PatternContent.Hash(partSize*4),StringComparison.OrdinalIgnoreCase),"Multipart final hash.");Require(status.RootElement.GetProperty("fileGuid").GetGuid()==uploadId,"Completed session exposes public file ID.");await Download(uploadId,partSize*4);done=true;break;}await Task.Delay(50,cancellationToken);}Require(done,"Multipart merge completes.");
        });
        await Check("concurrent-first-seen-duplicates-share-storage-and-reference-isolation",async()=>{
            await Configure(4,20,50*MiB,100*MiB);
            var saved=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Upload(7*MiB)));
            Require(saved.Select(item=>item.Id).Distinct().Count()==4,"Duplicate content retains separate file references.");
            var metadata=await Task.WhenAll(saved.Select(item=>client.GetFromJsonAsync<JsonObject>($"api/files/{item.Id}/metadata",cancellationToken)));
            Require(metadata.Select(item=>item!["storedFileId"]!.GetValue<Guid>()).Distinct().Count()==1,"Concurrent first-seen duplicates converge on one stored object.");
            using(var deleted=await client.DeleteAsync("api/files/"+saved[0].Id,cancellationToken))Require(deleted.IsSuccessStatusCode,"Delete one duplicate reference.");
            await Task.WhenAll(saved.Skip(1).Select(item=>Download(item.Id,7*MiB)));
        });
        await Check("external-key-replacement-preserves-file-id-and-new-content",async()=>{
            async Task<Guid> Replace(long length,string externalKey){using var form=new MultipartFormDataContent();form.Add(new PatternContent(length),"file","replace.bin");form.Add(new StringContent(externalKey),"externalKey");using var response=await client.PostAsync("api/files",form,cancellationToken);Require(response.IsSuccessStatusCode,"External-key replacement.");using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));return json.RootElement.GetProperty("file").GetProperty("fileGuid").GetGuid();}
            var key=Guid.NewGuid().ToString();var first=await Replace(6*MiB,key);var second=await Replace(4*MiB,key);var unchanged=await Replace(4*MiB,key);Require(first==second&&second==unchanged,"External-key replacement preserves public file ID.");await Download(second,4*MiB);
        });
        await Check("filesystem-staging-failure-releases-lease-and-registers-nothing",async()=>{
            var temporaryRoot=Path.GetFullPath(Path.Combine(storageRoot,"temp"));var staging=Path.GetFullPath(Path.Combine(temporaryRoot,"http-staging"));Require(staging.StartsWith(temporaryRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Fault injection remains inside isolated temporary storage.");
            Require(!Directory.Exists(staging)||!Directory.EnumerateFileSystemEntries(staging).Any(),"Only empty staging directory can be obstructed.");if(Directory.Exists(staging))Directory.Delete(staging,recursive:false);
            await File.WriteAllTextAsync(staging,"test-owned directory collision",cancellationToken);
            try{
                var before=await client.GetStringAsync("api/files",cancellationToken);using var form=new MultipartFormDataContent();form.Add(new PatternContent(64*1024),"file","failure.bin");using var response=await client.PostAsync("api/files",form,cancellationToken);Require((int)response.StatusCode>=500,"Filesystem failure has server error semantics.");var error=await response.Content.ReadAsStringAsync(cancellationToken);Require(!error.Contains(root,StringComparison.OrdinalIgnoreCase),"Public error must not disclose private filesystem path.");Require(before==await client.GetStringAsync("api/files",cancellationToken),"Filesystem failure registers no file.");await Until(s=>Number(Direction(s,"upload"),"activeTransfers")==0&&Number(Direction(s,"upload"),"outstandingReservations")==0,"Filesystem failure releases admission and grants.");
            }
            finally{File.Delete(staging);Directory.CreateDirectory(staging);}
            await Upload(64*1024);
        });
        await Check("representative-20-upload-and-50-download-clients",async()=>{
            await Configure(20,50,50*MiB,100*MiB);
            Guid[] ids=[];
            await Measure("20-short-uploads","upload",50*MiB,20,20*64*1024,async()=>{var results=await Task.WhenAll(Enumerable.Range(0,20).Select(_=>Upload(64*1024)));ids=results.Select(item=>item.Id).ToArray();});
            await Measure("50-short-downloads","download",100*MiB,50,50*64*1024,()=>Task.WhenAll(Enumerable.Range(0,50).Select(i=>Download(ids[i%ids.Length],64*1024))));
        });
        await Check("128MiB-standard-and-256MiB-multipart",async()=>{
            await Configure(4,20,50*MiB,100*MiB);
            await Measure("standard-128MiB","upload",50*MiB,1,128*MiB,async()=>{var saved=await Upload(128*MiB);Require(saved.Hash.Equals(PatternContent.Hash(128*MiB),StringComparison.OrdinalIgnoreCase),"128MiB exact limit integrity.");});
            var partSize=64*MiB;using var initialized=await client.PostAsJsonAsync("api/multipart/init",new{tenantId,fileName="large.bin",fileSize=partSize*4,partSize,expectedChecksumSha256=PatternContent.Hash(partSize*4)},cancellationToken);Require(initialized.IsSuccessStatusCode,"Large multipart init.");using var json=JsonDocument.Parse(await initialized.Content.ReadAsStringAsync(cancellationToken));var id=json.RootElement.GetProperty("uploadId").GetGuid();
            async Task Part(int number){using var form=new MultipartFormDataContent();form.Add(new PatternContent(partSize),"file","large-part.bin");using var response=await client.PutAsync($"api/multipart/{id}/parts/{number}",form,cancellationToken);Require(response.IsSuccessStatusCode,"Large part "+(int)response.StatusCode);}
            await Measure("multipart-256MiB","upload",50*MiB,4,256*MiB,()=>Task.WhenAll(Enumerable.Range(1,4).Select(Part)));
            var assembly=Stopwatch.StartNew();using var completed=await client.PostAsync($"api/multipart/{id}/complete",null,cancellationToken);Require(completed.IsSuccessStatusCode,"Large multipart complete.");var merged=false;
            for(var i=0;i<400;i++){using var status=await client.GetFromJsonAsync<JsonDocument>($"api/multipart/{id}/status",cancellationToken);if(status!.RootElement.GetProperty("status").GetInt32()==3){Require(status.RootElement.GetProperty("finalChecksumSha256").GetString()!.Equals(PatternContent.Hash(256*MiB),StringComparison.OrdinalIgnoreCase),"Large multipart integrity.");Require(status.RootElement.GetProperty("fileGuid").GetGuid()==id,"Large multipart public file identity.");await Download(id,256*MiB);merged=true;break;}await Task.Delay(50,cancellationToken);}Require(merged,"Large multipart merged.");measurements.Add(new{name="multipart-256MiB-completion-observation",seconds=assembly.Elapsed.TotalSeconds,note="Queue request through first completed status; includes queue/polling/hash validation and is not pure assembly CPU time."});
        });
        await Check("1GiB-multipart-bounded-parallel-parts-and-streamed-download",async()=>{
            await Configure(4,20,50*MiB,100*MiB);
            const long total=1024*MiB;const long partSize=64*MiB;var expected=PatternContent.Hash(total);
            using var initialized=await client.PostAsJsonAsync("api/multipart/init",new{tenantId,fileName="gigabyte.bin",fileSize=total,partSize,expectedChecksumSha256=expected},cancellationToken);Require(initialized.IsSuccessStatusCode,"1GiB session init.");using var document=JsonDocument.Parse(await initialized.Content.ReadAsStringAsync(cancellationToken));var id=document.RootElement.GetProperty("uploadId").GetGuid();
            using var parallelism=new SemaphoreSlim(4);
            async Task Part(int number){await parallelism.WaitAsync(cancellationToken);try{using var form=new MultipartFormDataContent();form.Add(new PatternContent(partSize),"file","gigabyte-part.bin");using var response=await client.PutAsync($"api/multipart/{id}/parts/{number}",form,cancellationToken);Require(response.IsSuccessStatusCode,"1GiB part "+number+" "+(int)response.StatusCode);}finally{parallelism.Release();}}
            await Measure("multipart-1GiB-upload","upload",50*MiB,4,total,()=>Task.WhenAll(Enumerable.Range(1,16).Select(Part)));
            var completion=Stopwatch.StartNew();using var completed=await client.PostAsync($"api/multipart/{id}/complete",null,cancellationToken);Require(completed.IsSuccessStatusCode,"1GiB completion accepted.");var merged=false;double observedCompletion=0;
            for(var i=0;i<1200;i++){using var status=await client.GetFromJsonAsync<JsonDocument>($"api/multipart/{id}/status",cancellationToken);if(status!.RootElement.GetProperty("status").GetInt32()==3){observedCompletion=completion.Elapsed.TotalSeconds;Require(status.RootElement.GetProperty("finalChecksumSha256").GetString()!.Equals(expected,StringComparison.OrdinalIgnoreCase)&&status.RootElement.GetProperty("fileGuid").GetGuid()==id,"1GiB public identity and final SHA256.");merged=true;break;}await Task.Delay(50,cancellationToken);}Require(merged,"1GiB assembly completes.");measurements.Add(new{name="multipart-1GiB-completion-observation",seconds=observedCompletion,note="Queue acceptance through first completed status; includes queue/polling, not a pure assembly CPU measurement."});
            await Measure("multipart-1GiB-download","download",100*MiB,1,total,()=>Download(id,total));
        });
        await Check("crash-restart-restores-settings-cleans-staging-resets-connections",async()=>{
            await Configure(2,3,786432,1572864);
            var persisted=await client.GetFromJsonAsync<JsonObject>(settingsPath,cancellationToken)??throw new InvalidOperationException("Persisted settings missing.");
            using(var interrupted=await RawUpload.Connect(client.BaseAddress!,apiKey,tenantGuid,certificateHash,8*MiB,cancellationToken)){
                await interrupted.SendPrefix(cancellationToken);await Until(s=>Number(Direction(s,"upload"),"activeTransfers")==1,"Crash fixture has one active transfer.");
                firstProcessLastStatistics=await Stats();
                process.Kill(entireProcessTree:true);await process.WaitForExitAsync(cancellationToken);
            }
            Require(process.Start(),"Restart actual application process.");restartStdout=process.StandardOutput.ReadToEndAsync();restartStderr=process.StandardError.ReadToEndAsync();
            JsonObject? restored=null;
            for(var i=0;i<150;i++){
                if(process.HasExited)throw new InvalidOperationException("Restarted server exited; inspect private restart logs.");
                try{using var response=await client.GetAsync(settingsPath,cancellationToken);if(response.IsSuccessStatusCode){restored=await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);break;}}catch(HttpRequestException){}
                await Task.Delay(100,cancellationToken);
            }
            Require(restored is not null,"Restart readiness.");Require(JsonNode.DeepEquals(persisted["settings"],restored!["settings"]),"Settings preserved exactly after restart.");Require(restored["persistedRevision"]!.GetValue<long>()==persisted["persistedRevision"]!.GetValue<long>()&&restored["appliedRevision"]!.GetValue<long>()==restored["persistedRevision"]!.GetValue<long>(),"Persisted revision restored and applied.");
            var statistics=await Stats();Require(Number(Direction(statistics,"upload"),"activeTransfers")==0&&Number(Direction(statistics,"download"),"activeTransfers")==0,"Restart counters reset because old connections no longer exist.");
            var temporary=Path.Combine(storageRoot,"temp");var files=Directory.Exists(temporary)?Directory.GetFiles(temporary,"*",SearchOption.AllDirectories):[];Require(files.Length==0,"Crash-orphaned standard-upload staging files recovered on startup (remaining "+files.Length+").");
            var saved=await Upload(128*1024);await Download(saved.Id,128*1024);measurements.Add(new{name="restart-recovery",persistedRevision=restored["persistedRevision"]!.GetValue<long>(),configurationStatus=restored["status"]!.GetValue<string>(),orphanTempFilesAfterRestart=files.Length});
        });
        await Until(s=>new[]{"upload","download"}.All(d=>Number(Direction(s,d),"activeTransfers")==0&&Number(Direction(s,d),"waitingOperations")==0&&Number(Direction(s,d),"outstandingReservations")==0),"Resource counters return to zero.");
        var final=await Stats();var tempFiles=Directory.Exists(Path.Combine(storageRoot,"temp"))?Directory.GetFiles(Path.Combine(storageRoot,"temp"),"*",SearchOption.AllDirectories):[];
        var report=new{timestampUtc=DateTime.UtcNow,checks,measurements,firstProcessLastStatistics,finalStatistics=final,resources=resources.Snapshot(),runtimeCounterEvidenceFile=File.Exists(Path.Combine(root,"runtime-counters.json"))?"runtime-counters.json":null,remainingApplicationTempFiles=tempFiles.Select(Path.GetFileName).ToArray(),failures,limitations=new[]{"Direct Windows loopback Kestrel HTTPS only; reverse proxy, Linux execution and MSI install/upgrade are not established by this harness.","Client payload, application body bytes and prepaid scheduler grants are measured separately; physical wire/disk I/O and managed allocations unavailable.","Empirical static grant ceiling uses the complete statistics observation window plus declared burst and pre-existing outstanding grants; no broad percentage tolerance."}};
        await File.WriteAllTextAsync(Path.Combine(root,"verification-results.json"),JsonSerializer.Serialize(report,Json),cancellationToken);
        if (restartStdout is not null)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(root, "restart-stdout.log"), await restartStdout, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(root, "restart-stderr.log"), await restartStderr!, cancellationToken);
        }
        Console.WriteLine("ARTIFACT_ROOT="+root);Require(failures.Count==0,"Failed scenarios: "+string.Join(", ",failures));
    }

    /// <summary>Finds the transfer counters for one direction in a monitoring snapshot.</summary>
    /// <param name="value">Monitoring JSON containing direct or nested direction counters.</param>
    /// <param name="direction">Requested transfer direction, such as upload or download.</param>
    /// <returns>The JSON object containing counters for the requested direction.</returns>
    /// <exception cref="System.InvalidOperationException">The requested direction is absent.</exception>
    private static JsonObject Direction(JsonObject value,string direction)
    {
        if(value[direction] is JsonObject found)return found;
        foreach(var child in value.Select(p=>p.Value).OfType<JsonObject>())if(child[direction] is JsonObject nested)return nested;
        throw new InvalidOperationException("Statistics missing direction "+direction);
    }
    /// <summary>Reads a required integer counter from a monitoring object.</summary>
    /// <param name="value">Object containing the counters.</param>
    /// <param name="property">Name of the integer counter to read.</param>
    /// <returns>The counter value as a signed 64-bit number.</returns>
    /// <exception cref="System.InvalidOperationException">The requested counter is absent.</exception>
    private static long Number(JsonObject value,string property)=>value[property]?.GetValue<long>()??throw new InvalidOperationException("Statistics missing "+property);
    /// <summary>Fails the current verification scenario if a required condition is false.</summary>
    /// <param name="condition">Observed outcome of the assertion.</param>
    /// <param name="message">Diagnostic recorded on failure.</param>
    /// <exception cref="System.InvalidOperationException">The observed condition is false.</exception>
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}

    /// <summary>Supplies repeatable request payloads and reference hashes without allocating a whole transfer in memory.</summary>
    /// <param name="length">Payload length in bytes.</param>
    /// <param name="chunked">Whether the transport must frame the payload without a known content length.</param>
    private sealed class PatternContent(long length,bool chunked=false):HttpContent
    {
        /// <summary>Stopwatch started when the fixture payload is constructed.</summary>
        private readonly Stopwatch _watch=Stopwatch.StartNew();
        /// <summary>Gets the elapsed seconds from payload construction through completed serialization.</summary>
        public double SerializationSeconds { get; private set; }
        /// <summary>Supplies a content length for scenarios that request known-length framing.</summary>
        /// <param name="value">Configured payload size in bytes.</param>
        /// <returns>True if the transport can use the value as a content length.</returns>
        protected override bool TryComputeLength(out long value){value=length;return !chunked;}
        /// <summary>Streams the deterministic payload when no cancellation token is supplied.</summary>
        /// <param name="stream">Transport stream receiving the payload.</param>
        /// <param name="context">Optional transport context passed by the HTTP stack.</param>
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>SerializeToStreamAsync(stream,context,CancellationToken.None);
        /// <summary>Writes repeated slices of the deterministic pattern and records the serialization duration.</summary>
        /// <param name="stream">Transport stream receiving the payload.</param>
        /// <param name="context">Optional transport context passed by the HTTP stack.</param>
        /// <param name="token">Token used to cancel transport writes.</param>
        protected override async Task SerializeToStreamAsync(Stream stream,TransportContext? context,CancellationToken token){var buffer=Pattern();long remaining=length;while(remaining>0){var count=(int)Math.Min(remaining,buffer.Length);await stream.WriteAsync(buffer.AsMemory(0,count),token);remaining-=count;}SerializationSeconds=_watch.Elapsed.TotalSeconds;}
        /// <summary>Computes the expected SHA-256 digest for a payload generated from the fixture pattern.</summary>
        /// <param name="length">Number of payload bytes to hash.</param>
        /// <returns>The hexadecimal SHA-256 digest of the generated bytes.</returns>
        public static string Hash(long length){using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=Pattern();while(length>0){var count=(int)Math.Min(length,buffer.Length);hash.AppendData(buffer,0,count);length-=count;}return Convert.ToHexString(hash.GetHashAndReset());}
        /// <summary>Creates the deterministic random block reused by fixture uploads and hash calculations.</summary>
        /// <returns>The seeded sixty-four kibibyte payload block.</returns>
        private static byte[] Pattern(){var buffer=new byte[64*1024];new Random(37).NextBytes(buffer);return buffer;}
    }

    /// <summary>Owns a direct HTTPS fixture connection that can pause between sending request headers and its multipart body.</summary>
    /// <param name="tcp">Connected socket owned by the probe.</param>
    /// <param name="tls">Authenticated stream owned by the probe.</param>
    private sealed class RawUpload(TcpClient tcp,SslStream tls):IDisposable
    {
        /// <summary>Opens a pinned HTTPS connection to the fixture and submits the request headers for an admission check.</summary>
        /// <param name="address">HTTPS address of the fixture endpoint.</param>
        /// <param name="key">Fixture API key included in the probe request.</param>
        /// <param name="tenant">Public tenant identifier included in the probe request.</param>
        /// <param name="hash">Expected SHA-256 hash of the certificate presented by the endpoint.</param>
        /// <param name="declaredLength">Advertised request body length in bytes.</param>
        /// <param name="token">Token used to cancel connection, authentication, or writes.</param>
        /// <param name="path">Request path exercised by the scenario.</param>
        /// <param name="method">HTTP method exercised by the scenario.</param>
        /// <returns>An open probe connection ready to send a body prefix or read the response status.</returns>
        public static async Task<RawUpload> Connect(Uri address,string key,Guid tenant,string hash,long declaredLength,CancellationToken token,string path="/api/files",string method="POST")
        {
            var tcp=new TcpClient();await tcp.ConnectAsync(address.Host,address.Port,token);var tls=new SslStream(tcp.GetStream(),false,(_,presented,_,_)=>presented?.GetCertHashString(HashAlgorithmName.SHA256)==hash);await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=address.Host},token);
            var request=$"{method} {path} HTTP/1.1\r\nHost: {address.Authority}\r\nX-Api-Key: {key}\r\nX-Tenant-Id: {tenant}\r\nContent-Type: multipart/form-data; boundary=probe\r\nContent-Length: {declaredLength}\r\nConnection: close\r\n\r\n";await tls.WriteAsync(Encoding.ASCII.GetBytes(request),token);return new(tcp,tls);
        }
        /// <summary>Sends only the initial multipart payload to leave a fixture transfer in progress.</summary>
        /// <param name="token">Token used to cancel writing the prefix.</param>
        public async Task SendPrefix(CancellationToken token){await tls.WriteAsync(Encoding.ASCII.GetBytes("--probe\r\nContent-Disposition: form-data; name=\"file\"; filename=\"stalled.bin\"\r\nContent-Type: application/octet-stream\r\n\r\n"),token);await tls.WriteAsync(new byte[64*1024],token);}
        /// <summary>Reads the HTTP response status with a three-second observation timeout.</summary>
        /// <param name="token">Caller cancellation token linked to the observation timeout.</param>
        /// <returns>The integer HTTP status code from the response line.</returns>
        public async Task<int> ReadStatus(CancellationToken token){using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(3));using var reader=new StreamReader(tls,Encoding.ASCII,false,1024,leaveOpen:true);var line=await reader.ReadLineAsync(timeout.Token);return int.Parse(line!.Split(' ')[1],System.Globalization.CultureInfo.InvariantCulture);}
        /// <summary>Closes the TLS stream and underlying fixture connection.</summary>
        public void Dispose(){tls.Dispose();tcp.Dispose();}
    }
}

