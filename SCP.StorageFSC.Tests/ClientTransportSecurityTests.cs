// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using fsc_adm_cli.Services;
using scp_fs_cli.Infrastructure;
using scp_fs_cli.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fsc.Client;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises CLI endpoint restrictions, certificate validation, and handling of redirect responses during authenticated transfers.
/// </summary>
public sealed class ClientTransportSecurityTests
{
    /// <summary>
    /// Verifies that both CLI clients reject addresses outside the permitted transport policy.
    /// </summary>
    /// <param name="url">Candidate service URL passed to each client.</param>
    [Theory]
    [InlineData("http://localhost:5770")]
    [InlineData("http://storage.example")]
    [InlineData("https://user:password@storage.example")]
    [InlineData("https://storage.example/?apiToken=secret")]
    [InlineData("https://storage.example/#secret")]
    public void Clients_RejectUnsafeServiceUrl(string url)
    {
        Assert.Throws<ArgumentException>(() => new FscAdminApiClient(url, "secret"));
        Assert.Throws<ArgumentException>(() => new FscFileStorageClient(new ClientConfig(url, "secret", Guid.NewGuid())));
    }

    /// <summary>
    /// Verifies that certificate validation fails before either client can transmit credentials to an untrusted endpoint.
    /// </summary>
    [Fact]
    public async Task Clients_RejectUntrustedCertificateBeforeSendingSecrets()
    {
        using var certificate = CreateCertificate();
        var requestCount = 0;
        await using var server = await StartServerAsync(certificate, context =>
        {
            Interlocked.Increment(ref requestCount);
            return context.Response.WriteAsync("{}");
        });
        var url = GetAddress(server);
        using var admin = new FscAdminApiClient(url, "admin-secret", "admin", "password-secret");
        using var files = new FscFileStorageClient(new ClientConfig(url, "file-secret", Guid.NewGuid()));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => admin.GetTenantsAsync(TestContext.Current.CancellationToken));
        Assert.IsType<System.Security.Authentication.AuthenticationException>(error.InnerException);
        var fileError = await Assert.ThrowsAsync<HttpRequestException>(() => files.GetMultipartStatusAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        Assert.IsType<System.Security.Authentication.AuthenticationException>(fileError.InnerException);

        Assert.Equal(0, requestCount);
    }

    /// <summary>
    /// Verifies that only the configured certificate permits an otherwise untrusted HTTPS connection.
    /// </summary>
    [Fact]
    public async Task FileClient_TrustsOnlyMatchingCertificatePin()
    {
        using var certificate = CreateCertificate();
        var requests = 0;
        var tenantGuid = Guid.NewGuid();
        string? tenantHeader = null;
        await using var server = await StartServerAsync(certificate, context =>
        {
            tenantHeader = context.Request.Headers["X-Tenant-Id"].ToString();
            Interlocked.Increment(ref requests);
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return Task.CompletedTask;
        });
        var config = new ClientConfig(GetAddress(server), "file-secret", Guid.NewGuid());
        using var matching = new FscFileStorageClient(config with
        {
            TenantGuid = tenantGuid,
            ServerCertificateSha256 = certificate.GetCertHashString(HashAlgorithmName.SHA256)
        }) { MaxReadRetries = 0 };
        using var different = new FscFileStorageClient(config with { ServerCertificateSha256 = new string('0', 64) });

        var rejected = await Assert.ThrowsAsync<HttpRequestException>(() =>
            different.GetMultipartStatusAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        Assert.IsType<System.Security.Authentication.AuthenticationException>(rejected.InnerException);
        Assert.Equal(0, requests);

        await Assert.ThrowsAsync<scp_fs_cli.Services.TransferRejectedException>(() =>
            matching.GetMultipartStatusAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        Assert.Equal(1, requests);
        Assert.Equal(tenantGuid.ToString(), tenantHeader);
    }

    /// <summary>
    /// Verifies that an HTTP redirect does not send the upload body or authentication token to the target.
    /// </summary>
    /// <param name="statusCode">Redirect status returned by the original endpoint.</param>
    [Theory]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Transport_DoesNotReplayApiTokenOrBodyToRedirectTarget(int statusCode)
    {
        using var certificate = CreateCertificate();
        var targetRequests = 0;
        await using var target = await StartServerAsync(certificate, _ =>
        {
            Interlocked.Increment(ref targetRequests);
            return Task.CompletedTask;
        });
        await using var source = await StartServerAsync(certificate, context =>
        {
            context.Response.StatusCode = statusCode;
            context.Response.Headers.Location = GetAddress(target) + "/capture";
            return Task.CompletedTask;
        });
        using var handler = ClientTransportSecurity.CreateHandler();
        // This fixture trusts only its own ephemeral certificate. Production uses platform validation.
        handler.ServerCertificateCustomValidationCallback = (_, presented, _, _) => presented?.Thumbprint == certificate.Thumbprint;
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Post, GetAddress(source))
        {
            Content = new StringContent("admin-secret")
        };
        request.Headers.Add("X-Api-Key", "file-secret");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(statusCode, (int)response.StatusCode);
        Assert.Equal(0, targetRequests);
    }

    /// <summary>
    /// Creates a self-signed certificate so that the transport client can exercise untrusted TLS.
    /// </summary>
    /// <returns>Certificate for the test loopback server, owned by the caller.</returns>
    internal static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
    }

    /// <summary>
    /// Starts the loopback endpoint that receives transport security requests.
    /// </summary>
    /// <param name="certificate">Certificate offered by the HTTPS endpoint.</param>
    /// <param name="handler">Delegate handling requests that pass the TLS handshake.</param>
    /// <returns>Started test application that the caller must stop or dispose.</returns>
    internal static async Task<WebApplication> StartServerAsync(X509Certificate2 certificate, RequestDelegate handler)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps(certificate)));
        var server = builder.Build();
        server.Run(handler);
        await server.StartAsync(TestContext.Current.CancellationToken);
        return server;
    }

    /// <summary>
    /// Reads the single address assigned to the test server.
    /// </summary>
    /// <param name="server">Application whose hosting address is queried.</param>
    /// <returns>Listening address as reported after startup.</returns>
    internal static string GetAddress(WebApplication server) => server.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
}
