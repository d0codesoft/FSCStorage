// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using fsc_adm_cli.Services;
using System.Net;
using System.Text;
using System.Text.Json;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises the administrator CLI's authenticated requests, owner selection, and login failure handling.
/// </summary>
public sealed class AdminCliAuthenticationTests
{
    /// <summary>
    /// Verifies that the tenant creation request carries the selected owner and that the CLI reads the created tenant ID.
    /// </summary>
    /// <param name="explicitOwner">Whether to specify a user explicitly or use the authenticated administrator.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateTenant_SendsTheAuthenticatedOrExplicitOwner(bool explicitOwner)
    {
        var administrator = Guid.NewGuid();
        var owner = explicitOwner ? Guid.NewGuid() : administrator;
        var tenant = Guid.NewGuid();
        var token = TestContext.Current.CancellationToken;
        using var handler = new ResponseHandler(async request =>
        {
            if (request.RequestUri!.AbsolutePath == "/auth/login")
                return Json(JsonSerializer.Serialize(new { identifier = administrator, isAdmin = true }));

            Assert.Equal("/ui-api/tenants", request.RequestUri.AbsolutePath);
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(owner, payload.RootElement.GetProperty("userId").GetGuid());
            return Json(JsonSerializer.Serialize(new { id = tenant, name = "team", isActive = true }));
        });
        using var client = new FscAdminApiClient("https://localhost:5771", "", "admin", "password", null, false, handler);
        var created = explicitOwner
            ? await client.CreateTenantForUserAsync("team", owner, token)
            : await client.CreateTenantAsync("team", token);
        Assert.Equal(tenant, created.Id);
    }

    /// <summary>
    /// Verifies the login payload, interactive challenge submission, and omission of the API token from request bodies.
    /// </summary>
    /// <param name="requiresTwoFactor">Whether the server asks the client to complete a challenge.</param>
    /// <param name="recovery">Whether to submit a recovery code when a challenge is requested.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AdminClient_AuthenticatesWithPasswordAndCompletesTwoFactor(bool requiresTwoFactor, bool recovery)
    {
        var requests = new List<(string Path, string Body)>();
        var prompts = 0;
        using var handler = new ResponseHandler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            requests.Add((path, body));
            return Json(path switch
            {
                "/auth/login" when requiresTwoFactor => "{\"requiresTwoFactor\":true,\"challengeToken\":\"challenge\"}",
                "/auth/login" or "/auth/two-factor" or "/auth/recovery-code" => "{\"name\":\"admin\",\"isAdmin\":true}",
                _ => "[]"
            });
        });
        using var client = new FscAdminApiClient("https://storage.example", "api-secret", "admin", "password-secret", _ =>
        {
            prompts++;
            return Task.FromResult("123456");
        }, recovery, handler);

        await client.GetTenantsAsync(TestContext.Current.CancellationToken);
        await client.GetTenantsAsync(TestContext.Current.CancellationToken);

        using var login = JsonDocument.Parse(requests[0].Body);
        Assert.Equal("admin", login.RootElement.GetProperty("login").GetString());
        Assert.Equal("password-secret", login.RootElement.GetProperty("password").GetString());
        Assert.DoesNotContain("api-secret", string.Join(" ", requests.Select(request => request.Body)));
        Assert.Equal(requiresTwoFactor ? 1 : 0, prompts);
        Assert.Single(requests, request => request.Path == "/auth/login");
        if (requiresTwoFactor)
        {
            Assert.Equal(recovery ? "/auth/recovery-code" : "/auth/two-factor", requests[1].Path);
            using var challenge = JsonDocument.Parse(requests[1].Body);
            Assert.Equal("challenge", challenge.RootElement.GetProperty("challengeToken").GetString());
            Assert.Equal("123456", challenge.RootElement.GetProperty("code").GetString());
        }
    }

    /// <summary>
    /// Verifies that missing administrator credentials fail locally before an HTTP request is sent.
    /// </summary>
    [Fact]
    public async Task AdminClient_WithoutPassword_RejectsBeforeSendingRequest()
    {
        var requests = 0;
        using var handler = new ResponseHandler(_ =>
        {
            requests++;
            return Task.FromResult(Json("{}"));
        });
        using var client = new FscAdminApiClient("https://storage.example", "api-secret", null, null, null, false, handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetTenantsAsync(TestContext.Current.CancellationToken));

        Assert.Equal(0, requests);
    }

    /// <summary>
    /// Verifies that failed login prevents subsequent admin requests and keeps credentials out of the error message.
    /// </summary>
    /// <param name="responseBody">Content returned by the login endpoint for this case.</param>
    /// <param name="status">HTTP status returned by the login endpoint.</param>
    [Theory]
    [InlineData("{\"name\":\"user\",\"isAdmin\":false}", HttpStatusCode.OK)]
    [InlineData("password-secret api-secret", HttpStatusCode.Unauthorized)]
    public async Task AdminClient_FailedLogin_DoesNotCallAdminApiOrEchoSecret(string responseBody, HttpStatusCode status)
    {
        var requests = 0;
        using var handler = new ResponseHandler(_ =>
        {
            requests++;
            var response = Json(responseBody);
            response.StatusCode = status;
            return Task.FromResult(response);
        });
        using var client = new FscAdminApiClient("https://storage.example", "api-secret", "admin", "password-secret", null, false, handler);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetTenantsAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1, requests);
        Assert.DoesNotContain("password-secret", error.Message);
        Assert.DoesNotContain("api-secret", error.Message);
    }

    /// <summary>
    /// Creates the successful JSON response returned by the simulated admin endpoint.
    /// </summary>
    /// <param name="body">JSON payload supplied to the client.</param>
    /// <returns>HTTP 200 response containing the UTF-8 payload.</returns>
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    /// <summary>
    /// Supplies controlled HTTP responses so administrator CLI tests can inspect requests without a network server.
    /// </summary>
    /// <param name="respond">Callback that inspects the request and supplies the corresponding response.</param>
    private sealed class ResponseHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        /// <summary>
        /// Dispatches the outgoing administrator request to the test callback.
        /// </summary>
        /// <param name="request">Outgoing HTTP request observed by the callback.</param>
        /// <param name="cancellationToken">Token supplied by the HTTP client and unused by this wrapper.</param>
        /// <returns>Response returned by the callback.</returns>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
