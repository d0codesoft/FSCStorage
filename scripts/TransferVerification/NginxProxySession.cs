// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using FscStorage.Security;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

/// <summary>Owns an isolated Nginx fixture for testing transfer streaming over a verified HTTPS upstream connection.</summary>
internal sealed class NginxProxySession : IAsyncDisposable
{
    /// <summary>Nginx process serving the loopback fixture endpoint.</summary>
    private readonly Process _process;
    /// <summary>Tasks draining Nginx standard output and standard error, respectively.</summary>
    private readonly Task<string> _stdout, _stderr;
    /// <summary>Private fixture directory containing Nginx configuration, certificates, logs, and temporary files.</summary>
    private readonly string _root;
    /// <summary>Gets the loopback HTTPS endpoint assigned to the proxy fixture.</summary>
    public Uri Address { get; }
    /// <summary>Gets the proxy directory used to sample request-body spooling.</summary>
    public string ClientTempPath => Path.Combine(_root,"client-temp");
    /// <summary>Gets the proxy directory used to sample upstream response spooling.</summary>
    public string ResponseTempPath => Path.Combine(_root,"response-temp");
    /// <summary>Gets the operating-system process identifier of the fixture Nginx instance.</summary>
    public int ProcessId => _process.Id;

    /// <summary>Initializes a session around a started Nginx process and begins draining its logs.</summary>
    /// <param name="process">Nginx process with redirected output and error streams.</param>
    /// <param name="root">Private fixture directory containing Nginx artifacts.</param>
    /// <param name="address">Loopback HTTPS endpoint configured for verification traffic.</param>
    private NginxProxySession(Process process,string root,Uri address)
    {
        _process=process;_root=root;Address=address;
        _stdout=process.StandardOutput.ReadToEndAsync();_stderr=process.StandardError.ReadToEndAsync();
    }

    /// <summary>Writes the private TLS and proxy configuration, then launches Nginx with request and response buffering disabled.</summary>
    /// <param name="executable">Path to the Nginx executable.</param>
    /// <param name="upstream">HTTPS address of the fixture server.</param>
    /// <param name="certificate">Fixture certificate served by Nginx and trusted for the upstream connection.</param>
    /// <param name="rsa">Private key paired with the fixture certificate.</param>
    /// <param name="workspace">Directory under which the proxy fixture stores its artifacts.</param>
    /// <param name="cancellationToken">Token used to cancel writes of the private fixture files.</param>
    /// <returns>The started session configured with its loopback address.</returns>
    public static async Task<NginxProxySession> StartAsync(string executable,Uri upstream,X509Certificate2 certificate,RSA rsa,string workspace,CancellationToken cancellationToken)
    {
        var root=Path.Combine(workspace,"nginx");Directory.CreateDirectory(root);Directory.CreateDirectory(Path.Combine(root,"logs"));Directory.CreateDirectory(Path.Combine(root,"temp"));Directory.CreateDirectory(Path.Combine(root,"client-temp"));Directory.CreateDirectory(Path.Combine(root,"response-temp"));
        var certificatePath=Path.Combine(root,"certificate.pem");var keyPath=Path.Combine(root,"private-key.pem");
        await WritePrivate(certificatePath,certificate.ExportCertificatePem(),cancellationToken);await WritePrivate(keyPath,rsa.ExportPkcs8PrivateKeyPem(),cancellationToken);
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        // Escape generated paths for quoted Nginx configuration values.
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

    /// <summary>Checks whether the Nginx process is still running.</summary>
    /// <exception cref="System.InvalidOperationException">The Nginx process has exited.</exception>
    public void EnsureRunning(){if(_process.HasExited)throw new InvalidOperationException("Nginx fixture exited; inspect its private error log.");}
    /// <summary>Stops the Nginx process tree if necessary and saves both captured process logs before releasing the process.</summary>
    public async ValueTask DisposeAsync(){if(!_process.HasExited)_process.Kill(entireProcessTree:true);await _process.WaitForExitAsync();await File.WriteAllTextAsync(Path.Combine(_root,"stdout.log"),await _stdout);await File.WriteAllTextAsync(Path.Combine(_root,"stderr.log"),await _stderr);_process.Dispose();}
    /// <summary>Creates a private fixture file and writes the supplied text as UTF-8.</summary>
    /// <param name="path">Destination for the private artifact.</param>
    /// <param name="value">Text to write to the new file.</param>
    /// <param name="token">Token used to cancel the write.</param>
    private static async Task WritePrivate(string path,string value,CancellationToken token){await using var file=SecretFilePermissions.CreateNewFile(path);await file.WriteAsync(Encoding.UTF8.GetBytes(value),token);}
}
