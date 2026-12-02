using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using scp.filestorage.webui.Auth;
using scp.filestorage.webui.Services;
using System.Security.Claims;

namespace SCP.StorageFSC.Tests;

public sealed class UiInteropStateTests
{
    [Fact]
    public async Task CurrentUser_UsesNewStateWhenInitialRequestFinishesLate()
    {
        var initial = new TaskCompletionSource<AuthenticationState>();
        var provider = new Provider(initial.Task);
        var service = new CurrentUserService(provider, NullLogger<CurrentUserService>.Instance);
        var pending = service.GetAsync();
        provider.Change(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
        initial.SetResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Role, "Admin")], "test"))));
        Assert.False((await pending).IsAdmin);
        Assert.False((await service.GetAsync()).IsAuthenticated);
        ((object)service as IDisposable)?.Dispose();
    }

    [Fact]
    public async Task TokenReadFailure_IsAnonymousAndCanRetry()
    {
        var js = new StorageJs { Fail = true };
        var store = new ApiTokenStore(js);
        Assert.Null(await store.GetTokenAsync());
        js.Fail = false;
        Assert.Equal("stored-token", await store.GetTokenAsync());
    }

    [Fact]
    public async Task TokenWriteFailure_DoesNotCacheUnpersistedSecretOrExposeIt()
    {
        var js = new StorageJs { Fail = true };
        var store = new ApiTokenStore(js);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.SetTokenAsync("new-secret"));
        Assert.DoesNotContain("new-secret", error.ToString());
        js.Fail = false;
        Assert.Equal("stored-token", await store.GetTokenAsync());
    }

    private sealed class Provider(Task<AuthenticationState> initial) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => initial;
        public void Change(AuthenticationState state)
        {
            initial = Task.FromResult(state);
            NotifyAuthenticationStateChanged(initial);
        }
    }

    private sealed class StorageJs : IJSRuntime
    {
        public bool Fail { get; set; }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => Fail ? ValueTask.FromException<TValue>(new JSException("storage failed: new-secret"))
                : ValueTask.FromResult(identifier == "localStorage.getItem" ? (TValue)(object)"stored-token" : default!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => Fail ? ValueTask.FromException<TValue>(new JSException("storage failed: new-secret"))
                : ValueTask.FromResult(identifier == "localStorage.getItem" ? (TValue)(object)"stored-token" : default!);

    }
}
