// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using scp.filestorage.webui.Auth;
using scp.filestorage.webui.Services;
using System.Security.Claims;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises asynchronous authentication state and browser token storage failure handling.
/// </summary>
public sealed class UiInteropStateTests
{
    /// <summary>
    /// Verifies that an older authentication result cannot overwrite a newer user notification.
    /// </summary>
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

    /// <summary>
    /// Verifies that a browser token read failure yields anonymous state and permits a later storage read.
    /// </summary>
    [Fact]
    public async Task TokenReadFailure_IsAnonymousAndCanRetry()
    {
        var js = new StorageJs { Fail = true };
        var store = new ApiTokenStore(js);
        Assert.Null(await store.GetTokenAsync());
        js.Fail = false;
        Assert.Equal("stored-token", await store.GetTokenAsync());
    }

    /// <summary>
    /// Verifies that a failed token write leaves the unpersisted value uncached and omits it from the reported error.
    /// </summary>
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

    /// <summary>
    /// Lets the authentication tests arrange the completion order of the initial state and later notifications.
    /// </summary>
    /// <param name="initial">Pending initial authentication response.</param>
    private sealed class Provider(Task<AuthenticationState> initial) : AuthenticationStateProvider
    {
        /// <summary>
        /// Supplies the authentication state task currently installed in the fixture.
        /// </summary>
        /// <returns>Pending or completed authentication state configured by the test.</returns>
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => initial;
        /// <summary>
        /// Replaces the fixture authentication state and publishes a change notification.
        /// </summary>
        /// <param name="state">State sent to subscribed UI consumers.</param>
        public void Change(AuthenticationState state)
        {
            initial = Task.FromResult(state);
            NotifyAuthenticationStateChanged(initial);
        }
    }

    /// <summary>
    /// Simulates browser token storage operations and allows their failures to be injected.
    /// </summary>
    private sealed class StorageJs : IJSRuntime
    {
        /// <summary>
        /// Gets or sets whether the simulated browser operation throws instead of accessing stored data.
        /// </summary>
        public bool Fail { get; set; }
        /// <summary>
        /// Simulates token retrieval and update, or returns the configured browser error.
        /// </summary>
        /// <typeparam name="TValue">Expected return type requested by the interop caller.</typeparam>
        /// <param name="identifier">JavaScript operation requested by the token store.</param>
        /// <param name="args">Operation arguments accepted but unused by this browser fake.</param>
        /// <returns>Fixed token for a storage read and the default result for other successful operations.</returns>
        /// <exception cref="JSException">Reported by the returned operation when the test enables browser storage failure.</exception>
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => Fail ? ValueTask.FromException<TValue>(new JSException("storage failed: new-secret"))
                : ValueTask.FromResult(identifier == "localStorage.getItem" ? (TValue)(object)"stored-token" : default!);
        /// <summary>
        /// Simulates token retrieval and update, or returns the configured browser error.
        /// </summary>
        /// <typeparam name="TValue">Expected return type requested by the interop caller.</typeparam>
        /// <param name="identifier">JavaScript operation requested by the token store.</param>
        /// <param name="cancellationToken">Token supplied by the caller and unused by this browser fake.</param>
        /// <param name="args">Operation arguments accepted but unused by this browser fake.</param>
        /// <returns>Fixed token for a storage read and the default result for other successful operations.</returns>
        /// <exception cref="JSException">Reported by the returned operation when the test enables browser storage failure.</exception>
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => Fail ? ValueTask.FromException<TValue>(new JSException("storage failed: new-secret"))
                : ValueTask.FromResult(identifier == "localStorage.getItem" ? (TValue)(object)"stored-token" : default!);

    }
}
