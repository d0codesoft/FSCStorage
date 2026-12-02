using FscStorage.Security;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

internal sealed class NginxProxySession : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task<string> _stdout, _stderr;
    private readonly string _root;
    public Uri Address { get; }
    public string ClientTempPath => Path.Combine(_root,"client-temp");
    public string ResponseTempPath => Path.Combine(_root,"response-temp");
    public int ProcessId => _process.Id;

    private NginxProxySession(Process process,string root,Uri address)
    {
        _process=process;_root=root;Address=address;
        _stdout=process.StandardOutput.ReadToEndAsync();_stderr=process.StandardError.ReadToEndAsync();
    }

    public static async Task<NginxProxySession> StartAsync(string executable,Uri upstream,X509Certificate2 certificate,RSA rsa,string workspace,CancellationToken cancellationToken)
    {
        var root=Path.Combine(workspace,"nginx");Directory.CreateDirectory(root);Directory.CreateDirectory(Path.Combine(root,"logs"));Directory.CreateDirectory(Path.Combine(root,"temp"));Directory.CreateDirectory(Path.Combine(root,"client-temp"));Directory.CreateDirectory(Path.Combine(root,"response-temp"));
        var certificatePath=Path.Combine(root,"certificate.pem");var keyPath=Path.Combine(root,"private-key.pem");
        await WritePrivate(certificatePath,certificate.ExportCertificatePem(),cancellationToken);await WritePrivate(keyPath,rsa.ExportPkcs8PrivateKeyPem(),cancellationToken);
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        static string PathText(string value)=>value.Replace('\\','/').Replace("\"","\\\"").Replace("$","\\$");
        var config=$$"""
            worker_processes 1;
            master_process off;
            daemon off;
            pid "{{PathText(Path.Combine(root,"nginx.pid"))}}";
            error_log "{{PathText(Path.Combine(root,"error.log"))}}" notice;
            events { worker_connections 256; }
            http {
                access_log off;
                client_body_temp_path "{{PathText(Path.Combine(root,"client-temp"))}}";
                proxy_temp_path "{{PathText(Path.Combine(root,"response-temp"))}}";
                server {
                    listen 127.0.0.1:{{port}} ssl;
                    http2 on;
                    server_name localhost;
                    ssl_certificate "{{PathText(certificatePath)}}";
                    ssl_certificate_key "{{PathText(keyPath)}}";
                    ssl_protocols TLSv1.2 TLSv1.3;
                    ssl_session_tickets off;
                    client_max_body_size 0;
                    client_body_buffer_size 16k;
                    client_body_timeout 300s;
                    location / {
                        proxy_pass {{upstream.GetLeftPart(UriPartial.Authority)}};
                        proxy_http_version 1.1;
                        proxy_request_buffering off;
                        proxy_buffering off;
                        proxy_max_temp_file_size 0;
                        proxy_read_timeout 300s;
                        proxy_send_timeout 300s;
                        proxy_set_header Host $host;
                        proxy_set_header X-Forwarded-For $remote_addr;
                        proxy_set_header X-Forwarded-Proto $scheme;
                        proxy_ssl_server_name on;
                        proxy_ssl_name localhost;
                        proxy_ssl_verify on;
                        proxy_ssl_verify_depth 1;
                        proxy_ssl_trusted_certificate "{{PathText(certificatePath)}}";
                    }
                }
            }
            """;
        var configPath=Path.Combine(root,"nginx.conf");await WritePrivate(configPath,config,cancellationToken);
        var start=new ProcessStartInfo(Path.GetFullPath(executable)){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root,RedirectStandardOutput=true,RedirectStandardError=true};
        start.ArgumentList.Add("-p");start.ArgumentList.Add(root.Replace('\\','/')+"/");start.ArgumentList.Add("-c");start.ArgumentList.Add(configPath.Replace('\\','/'));
        var process=Process.Start(start)??throw new InvalidOperationException("Nginx fixture did not start.");
        return new(process,root,new Uri($"https://localhost:{port}/"));
    }

    public void EnsureRunning(){if(_process.HasExited)throw new InvalidOperationException("Nginx fixture exited; inspect its private error log.");}
    public async ValueTask DisposeAsync(){if(!_process.HasExited)_process.Kill(entireProcessTree:true);await _process.WaitForExitAsync();await File.WriteAllTextAsync(Path.Combine(_root,"stdout.log"),await _stdout);await File.WriteAllTextAsync(Path.Combine(_root,"stderr.log"),await _stderr);_process.Dispose();}
    private static async Task WritePrivate(string path,string value,CancellationToken token){await using var file=SecretFilePermissions.CreateNewFile(path);await file.WriteAsync(Encoding.UTF8.GetBytes(value),token);}
}
