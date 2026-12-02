using fsc_adm_cli.Services;
using System.Net;
using System.Text;
using System.Text.Json;

namespace SCP.StorageFSC.Tests;

public sealed class AdminCliAuthenticationTests
{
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

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed class ResponseHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
