// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using FscStorage.Security;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: TransferVerification <published-server-executable> [--p1|--p2|--p3|--health|--verify|--proxy-quick|--ui-smoke-hold]. Optional: --counters <dotnet-counters-executable>. Omit the mode only for the legacy baseline.");
    Environment.ExitCode = 2;
    return;
}

using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(args.Contains("--ui-smoke-hold") ? 10 : 8));
var cancellationToken = timeout.Token;
var prefix = args.Contains("--ui-smoke-hold") ? "fsc-transfer-ui-" : args.Contains("--proxy-quick") ? "fsc-transfer-proxy-" : args.Contains("--health") ? "fsc-transfer-health-" : args.Contains("--verify") ? "fsc-transfer-verification-" : args.Contains("--p3") ? "fsc-transfer-p3-" : args.Contains("--p2") ? "fsc-transfer-p2-" : args.Contains("--p1") ? "fsc-transfer-p1-" : "fsc-transfer-baseline-";
var root = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
if (OperatingSystem.IsWindows())
{
    Directory.CreateDirectory(root);
    var security = new DirectorySecurity();
    security.SetAccessRuleProtection(true, false);
    using var identity = WindowsIdentity.GetCurrent();
    foreach (var sid in new[] { identity.User!, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
        security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
    new DirectoryInfo(root).SetAccessControl(security);
}
else
{
    Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
}
var httpPort = FreePort();
var httpsPort = FreePort();
using var rsa = RSA.Create(2048);
var certificateRequest = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
var names = new SubjectAlternativeNameBuilder();
names.AddDnsName("localhost");
names.AddIpAddress(IPAddress.Loopback);
certificateRequest.CertificateExtensions.Add(names.Build());
using var certificate = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
var pfxPassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
var pfxPath = Path.Combine(root, "test.pfx");
await using (var certificateFile = SecretFilePermissions.CreateNewFile(pfxPath))
    await certificateFile.WriteAsync(certificate.Export(X509ContentType.Pfx, pfxPassword), cancellationToken);
var storageRoot = Path.Combine(root, "storage");
var configPath = Path.Combine(root, "appsettings.json");
var configuration = new
{
    Paths = new { BasePath = storageRoot, LogsPath = "{Root}/logs", DataPath = "{Root}/data", TempPath = "{Root}/temp" },
    ForwardedHeaders = new { Enabled = args.Contains("--proxy-quick"), KnownProxies = new[] { "127.0.0.1", "::1" } },
    Kestrel = new { Endpoints = new
    {
        Http = new { Url = $"http://127.0.0.1:{httpPort}" },
        Https = new { Url = $"https://127.0.0.1:{httpsPort}", Certificate = new { Path = pfxPath, Password = pfxPassword } }
    } }
};
await using (var configurationFile = SecretFilePermissions.CreateNewFile(configPath))
    await JsonSerializer.SerializeAsync(configurationFile, configuration, cancellationToken: cancellationToken);
var executable = Path.GetFullPath(args[0]);
var start = new ProcessStartInfo(executable)
{
    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)!,
    RedirectStandardOutput = true, RedirectStandardError = true
};
start.ArgumentList.Add("--config"); start.ArgumentList.Add(configPath);
start.ArgumentList.Add("--base_dir"); start.ArgumentList.Add(storageRoot);
start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
start.Environment["DOTNET_ENVIRONMENT"] = "Production";
start.Environment["ASPNETCORE_TEMP"] = Path.Combine(root, "aspnet-temp");
Directory.CreateDirectory(start.Environment["ASPNETCORE_TEMP"]!);
var binaryFiles = new List<object>();
foreach (var path in new[] { executable, Path.ChangeExtension(executable, ".dll"), Path.ChangeExtension(executable, ".deps.json"), Path.ChangeExtension(executable, ".runtimeconfig.json") }.Where(File.Exists))
{
    await using var input = File.OpenRead(path);
    binaryFiles.Add(new { file = Path.GetFileName(path), sha256 = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellationToken)), bytes = input.Length, lastWriteUtc = File.GetLastWriteTimeUtc(path) });
}
var versionPath = File.Exists(Path.ChangeExtension(executable, ".dll")) ? Path.ChangeExtension(executable, ".dll") : executable;
var binaryVersion = FileVersionInfo.GetVersionInfo(versionPath);
await File.WriteAllTextAsync(Path.Combine(root, "server-binary.json"), JsonSerializer.Serialize(new { capturedUtc = DateTime.UtcNow, fileVersion = binaryVersion.FileVersion, productVersion = binaryVersion.ProductVersion, files = binaryFiles }, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
using var process = Process.Start(start) ?? throw new InvalidOperationException("Server did not start.");
var stdout = process.StandardOutput.ReadToEndAsync();
var stderr = process.StandardError.ReadToEndAsync();
var hash = certificate.GetCertHashString(HashAlgorithmName.SHA256);
using var handler = new HttpClientHandler
{
    AllowAutoRedirect = false,
    ServerCertificateCustomValidationCallback = (_, actual, _, _) => actual?.GetCertHashString(HashAlgorithmName.SHA256) == hash
};
RuntimeCounterSession? runtimeCounters = null;
NginxProxySession? proxy = null;
HttpClient? proxyClient = null;
using var directClient = new HttpClient(handler) { BaseAddress = new Uri($"https://localhost:{httpsPort}/"), Timeout = TimeSpan.FromMinutes(3) };
var client = directClient;
try
{
    var counterIndex = Array.IndexOf(args, "--counters");
    if (counterIndex >= 0)
    {
        if (counterIndex + 1 >= args.Length) throw new ArgumentException("--counters requires the collector executable path.");
        runtimeCounters = new RuntimeCounterSession(args[counterIndex + 1], process.Id, root);
    }
    var ready = false;
    for (var attempt = 0; attempt < 100; attempt++)
    {
        if (process.HasExited) throw new InvalidOperationException("Server exited during startup. Private logs: " + root);
        try
        {
            using var probe = await client.GetAsync("auth/me", cancellationToken);
            if (probe.StatusCode == HttpStatusCode.Unauthorized) { ready = true; break; }
        }
        catch (HttpRequestException) { }
        await Task.Delay(100, cancellationToken);
    }
    Require(ready, "Server readiness");
    using (var plain = await client.GetAsync($"http://127.0.0.1:{httpPort}/auth/me", cancellationToken))
        Require(plain.StatusCode == HttpStatusCode.BadRequest, "HTTP must be rejected");
    if (args.Contains("--proxy-quick"))
    {
        var index = Array.IndexOf(args, "--nginx");
        if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("--proxy-quick requires --nginx <portable-nginx-executable>.");
        proxy = await NginxProxySession.StartAsync(args[index + 1], client.BaseAddress!, certificate, rsa, root, cancellationToken);
        proxyClient = new HttpClient(handler, disposeHandler: false) { BaseAddress = proxy.Address, Timeout = TimeSpan.FromMinutes(3) };
        client = proxyClient;
        var proxyReady = false;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            proxy.EnsureRunning();
            try { using var probe = await client.GetAsync("auth/me", cancellationToken); if (probe.StatusCode == HttpStatusCode.Unauthorized) { proxyReady = true; break; } }
            catch (HttpRequestException) { }
            await Task.Delay(100, cancellationToken);
        }
        Require(proxyReady, "Verified TLS Nginx upstream readiness");
    }
    using var credentials = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(storageRoot, "admin.conf"), cancellationToken));
    var login = credentials.RootElement.GetProperty("Name").GetString()!;
    var password = credentials.RootElement.GetProperty("Password").GetString()!;
    var key = credentials.RootElement.GetProperty("Key").GetString()!;
    using (var signedIn = await client.PostAsJsonAsync("auth/login", new { Login = login, Password = password }, cancellationToken))
        Require(signedIn.IsSuccessStatusCode, "Password login");
    Require(handler.CookieContainer.GetCookies(client.BaseAddress).Cast<Cookie>().Any(cookie => cookie.Name == "__Host-FscStorage" && cookie.Secure && cookie.HttpOnly), "Secure cookie");
    using (var settings = await client.GetAsync("ui-api/system-settings", cancellationToken))
        Require(settings.IsSuccessStatusCode, "Administrator settings access");
    using var tenants = await client.GetFromJsonAsync<JsonDocument>("ui-api/tenants", cancellationToken);
    var tenant = tenants!.RootElement.EnumerateArray().First();
    var tenantId = tenant.GetProperty("id").GetGuid();
    var tenantGuid = tenant.GetProperty("tenantGuid").GetGuid();
    client.DefaultRequestHeaders.Add("X-Api-Key", key);
    client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantGuid.ToString());

    if (args.Contains("--ui-smoke-hold"))
    {
        var cookiePath = Path.Combine(root, "browser-storage-state.json");
        var cookies = handler.CookieContainer.GetCookies(client.BaseAddress!).Cast<Cookie>().Select(cookie => new
        { name = cookie.Name, value = cookie.Value, domain = cookie.Domain, path = cookie.Path, httpOnly = cookie.HttpOnly, secure = cookie.Secure, sameSite = "Strict" }).ToArray();
        await using (var state = SecretFilePermissions.CreateNewFile(cookiePath))
            await JsonSerializer.SerializeAsync(state, new { cookies, origins = Array.Empty<object>() }, cancellationToken: cancellationToken);
        var stopPath = Path.Combine(root, "stop-ui.flag");
        await File.WriteAllTextAsync(Path.Combine(root, "ui-fixture.json"), JsonSerializer.Serialize(new { baseUrl = client.BaseAddress!.ToString(), cookieFile = cookiePath, stopFile = stopPath }));
        Console.WriteLine("UI_FIXTURE_MANIFEST=" + Path.Combine(root, "ui-fixture.json"));
        Console.WriteLine("UI_FIXTURE_URL=" + client.BaseAddress);
        Console.WriteLine("UI_FIXTURE_STATE=" + cookiePath);
        Console.WriteLine("UI_FIXTURE_STOP=" + stopPath);
        var hold = Stopwatch.StartNew();
        while (hold.Elapsed < TimeSpan.FromMinutes(8) && !File.Exists(stopPath)) await Task.Delay(500, cancellationToken);
        return;
    }
    if (args.Contains("--proxy-quick"))
    {
        await NetworkVerification.RunProxyAsync(client, key, tenantGuid, hash, root, proxy!, cancellationToken);
        return;
    }
    if (args.Contains("--p1"))
    {
        await NetworkVerification.RunP1Async(client, key, tenantId, tenantGuid, hash, root, storageRoot, process, cancellationToken);
        return;
    }
    if (args.Contains("--p2"))
    {
        await NetworkVerification.RunP2Async(client, root, process, cancellationToken);
        return;
    }
    if (args.Contains("--p3"))
    {
        await NetworkVerification.RunP1Async(client, key, tenantId, tenantGuid, hash, root, storageRoot, process, cancellationToken, atomicSettings: true);
        return;
    }
    if (args.Contains("--health"))
    {
        await NetworkVerification.RunHealthAsync(client, key, tenantGuid, hash, root, cancellationToken);
        return;
    }
    if (args.Contains("--verify"))
    {
        await NetworkVerification.RunAsync(client, key, tenantId, tenantGuid, hash, root, storageRoot, process, cancellationToken);
        return;
    }
    var results = new List<object>();
    long peakWorkingSet=0, peakPrivate=0, peakTemp=0, peakTempFiles=0;
    using var monitorStop = new CancellationTokenSource();
    var monitoring = Task.Run(async () => {
        while (!monitorStop.IsCancellationRequested) {
            try {
                process.Refresh(); peakWorkingSet=Math.Max(peakWorkingSet,process.WorkingSet64); peakPrivate=Math.Max(peakPrivate,process.PrivateMemorySize64);
                var tempFiles = new[]{Path.Combine(root,"aspnet-temp"),Path.Combine(storageRoot,"temp")}.Where(Directory.Exists).SelectMany(d=>Directory.EnumerateFiles(d,"*",SearchOption.AllDirectories)).ToArray();
                peakTempFiles=Math.Max(peakTempFiles,tempFiles.Length); peakTemp=Math.Max(peakTemp,tempFiles.Sum(f=>new FileInfo(f).Length));
                await Task.Delay(20,monitorStop.Token);
            } catch(OperationCanceledException){break;} catch(IOException){} catch(InvalidOperationException){break;}
        }
    });
    // Update scenario settings through the fixture administrator API before measuring each workload.
    async Task Setting(string name,long value) {
        using var response = await client.PutAsJsonAsync("ui-api/system-settings/FileTransferLimiter."+name,new { Value=value.ToString(System.Globalization.CultureInfo.InvariantCulture)},cancellationToken);
        Require(response.IsSuccessStatusCode,"setting "+name);
    }
    async Task<(Guid Id,int Status,double Seconds,double SendSeconds,long Bytes)> Upload(string name,long size) {
        var watch=Stopwatch.StartNew();
        using var content = new TimedContent(size,watch);
        using var uploadForm=new MultipartFormDataContent(); uploadForm.Add(content,"file",name+".bin");
        using var response=await client.PostAsync("api/files",uploadForm,cancellationToken);
        Guid id=Guid.Empty;
        if(response.IsSuccessStatusCode){ using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken)); id=json.RootElement.GetProperty("file").GetProperty("fileGuid").GetGuid(); }
        return (id,(int)response.StatusCode,watch.Elapsed.TotalSeconds,content.SendSeconds,size);
    }
    // Normalize scenario duration and payload size into the performance report.
    void Record(string scenario,long rate,int concurrency,long bytes,double seconds,object details) {
        var row=new {scenario,configuredBytesPerSecond=rate,concurrency,payloadBytes=bytes,seconds,clientPayloadBytesPerSecond=bytes/seconds,protocol="HTTPS HTTP/1.1",details};
        results.Add(row); Console.WriteLine(JsonSerializer.Serialize(row));
    }
    await Setting("MaxConcurrentUploads",4); await Setting("MaxConcurrentDownloads",20);
    await Setting("UploadBytesPerSecond",512*1024); await Setting("DownloadBytesPerSecond",512*1024);
    var low=await Upload("low",8*1024*1024); Record("single-upload-low",512*1024,1,low.Bytes,low.Seconds,new{status=low.Status,sendSeconds=low.SendSeconds});
    var dw=Stopwatch.StartNew(); using(var response=await client.GetAsync("api/files/"+low.Id,HttpCompletionOption.ResponseHeadersRead,cancellationToken)){await response.Content.CopyToAsync(Stream.Null,cancellationToken);Record("single-download-low",512*1024,1,low.Bytes,dw.Elapsed.TotalSeconds,new{status=(int)response.StatusCode});}
    await Setting("UploadBytesPerSecond",5*1024*1024); await Setting("DownloadBytesPerSecond",10*1024*1024);
    var high=await Upload("high",32*1024*1024); Record("single-upload-high",5*1024*1024,1,high.Bytes,high.Seconds,new{status=high.Status,sendSeconds=high.SendSeconds});
    dw.Restart(); var downloads=Enumerable.Range(0,4).Select(async _=>{using var response=await client.GetAsync("api/files/"+high.Id,HttpCompletionOption.ResponseHeadersRead,cancellationToken);await response.Content.CopyToAsync(Stream.Null,cancellationToken);return (int)response.StatusCode;}).ToArray(); var statuses=await Task.WhenAll(downloads);Record("four-downloads",10*1024*1024,4,high.Bytes*4,dw.Elapsed.TotalSeconds,new{statuses});
    var uw=Stopwatch.StartNew();var uploads=await Task.WhenAll(Enumerable.Range(0,4).Select(i=>Upload("parallel"+i,8*1024*1024)));Record("four-uploads",5*1024*1024,4,uploads.Sum(u=>u.Bytes),uw.Elapsed.TotalSeconds,new{statuses=uploads.Select(u=>u.Status).ToArray(),sendSeconds=uploads.Select(u=>u.SendSeconds).ToArray()});
    await Setting("MaxConcurrentUploads",1); await Setting("UploadBytesPerSecond",512*1024);
    var active=Upload("active",8*1024*1024);await Task.Delay(1000,cancellationToken);
    var rejected=await Upload("rejected",8*1024*1024);Record("occupied-upload-rejection",512*1024,2,rejected.Bytes,rejected.Seconds,new{status=rejected.Status,sendSeconds=rejected.SendSeconds});
    await Setting("UploadBytesPerSecond",512*1024);
    var reset=Upload("after-settings-reset",8*1024*1024);var resetResult=await reset;var activeResult=await active;
    Record("settings-reset-admits-second",512*1024,2,resetResult.Bytes+activeResult.Bytes,Math.Max(resetResult.Seconds,activeResult.Seconds),new{statuses=new[]{activeResult.Status,resetResult.Status},activeSeconds=activeResult.Seconds,newSeconds=resetResult.Seconds,newSendSeconds=resetResult.SendSeconds});
    monitorStop.Cancel(); await monitoring;
    var report = new {timestampUtc=DateTime.UtcNow,executable,framework=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,os=System.Runtime.InteropServices.RuntimeInformation.OSDescription,cpu=Environment.ProcessorCount,results,resources=new{peakWorkingSet,peakPrivate,peakTemp,peakTempFiles},measurementNotes=new[]{"Client payload bytes / full operation elapsed. Upload sendSeconds observes HttpContent serialization completion into transport, not server body consumption.","Baseline server lacks granted/body-byte metrics. Logical processing amplification is source audit; physical disk/wire throughput and managed allocations unavailable without ETW/EventPipe instrumentation.","Loopback pinned self-signed HTTPS, actual production Kestrel. Private isolated storage/config and ASPNETCORE_TEMP; no user data."}};
    await File.WriteAllTextAsync(Path.Combine(root,"results.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine("ARTIFACT_ROOT="+root);

}
finally
{
    proxyClient?.Dispose();
    if (proxy is not null) await proxy.DisposeAsync();
    if (!process.HasExited) process.Kill(entireProcessTree: true);
    await process.WaitForExitAsync();
    await File.WriteAllTextAsync(Path.Combine(root, "stdout.log"), await stdout);
    await File.WriteAllTextAsync(Path.Combine(root, "stderr.log"), await stderr);
    if (runtimeCounters is not null) await runtimeCounters.DisposeAsync();
}

static void Require(bool condition, string check)
{
    if (!condition) throw new InvalidOperationException("Smoke check failed: " + check);
}
// Ask the OS for a loopback port and release it before starting the fixture server.
static int FreePort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}

/// <summary>Streams a fixed-size HTTP request body for transfer throughput timing.</summary>
/// <param name="length">Payload length in bytes advertised to the HTTP transport.</param>
/// <param name="watch">Stopwatch supplied by the scenario to time outgoing payload serialization.</param>
sealed class TimedContent(long length,Stopwatch watch):HttpContent {
    /// <summary>Gets the stopwatch reading in seconds when serialization last completed.</summary>
    public double SendSeconds {get;private set;}
    /// <summary>Supplies the configured payload size to the HTTP transport.</summary>
    /// <param name="value">Exact payload length in bytes.</param>
    /// <returns>Always true because the payload length is configured in advance.</returns>
    protected override bool TryComputeLength(out long value){value=length;return true;}
    /// <summary>Writes the request in chunks using one reusable random buffer and records the elapsed send time.</summary>
    /// <param name="stream">Transport stream receiving the request body.</param>
    /// <param name="context">Optional transport context supplied by HTTP content serialization.</param>
    protected override async Task SerializeToStreamAsync(Stream stream,TransportContext? context){
        var buffer=new byte[64*1024];RandomNumberGenerator.Fill(buffer);long left=length;
        while(left>0){var n=(int)Math.Min(buffer.Length,left);await stream.WriteAsync(buffer.AsMemory(0,n));left-=n;}
        SendSeconds=watch.Elapsed.TotalSeconds;
    }
}
