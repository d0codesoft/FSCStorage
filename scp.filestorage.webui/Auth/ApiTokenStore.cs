// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.JSInterop;

namespace scp.filestorage.webui.Auth
{
    /// <summary>Loads, persists and clears the browser API token through JavaScript storage interop.</summary>
    public sealed class ApiTokenStore
    {
        /// <summary>Browser storage key under which the API token is kept.</summary>
        private const string TokenKey = "scp.filestorage.webui.apiToken";

        /// <summary>JavaScript runtime used to access browser storage.</summary>
        private readonly IJSRuntime _jsRuntime;
        /// <summary>In-memory token read from or written to browser storage.</summary>
        private string? _cachedToken;
        /// <summary>Whether the token has been loaded into the local cache.</summary>
        private bool _isLoaded;

        /// <summary>Initializes a new instance of the ApiTokenStore class.</summary>
        /// <param name="jsRuntime">JavaScript runtime used to read and update browser storage.</param>
        public ApiTokenStore(IJSRuntime jsRuntime)
        {
            _jsRuntime = jsRuntime;
        }

        /// <summary>Loads the token on demand or returns the value currently cached in memory.</summary>
        /// <returns>Stored token, or null when no token is available.</returns>
        public async ValueTask<string?> GetTokenAsync()
        {
            if (_isLoaded)
                return _cachedToken;

            try
            {
                _cachedToken = await _jsRuntime.InvokeAsync<string?>("localStorage.getItem", TokenKey);
            }
            catch (JSException)
            {
                return null;
            }
            _isLoaded = true;
            return _cachedToken;
        }

        /// <summary>Updates the cached token and stores it through JavaScript interop.</summary>
        /// <param name="token">API credential to persist in browser storage.</param>
        public async ValueTask SetTokenAsync(string token)
        {
            try
            {
                await _jsRuntime.InvokeVoidAsync("localStorage.setItem", TokenKey, token);
                _cachedToken = token;
                _isLoaded = true;
            }
            catch (JSException)
            {
                _cachedToken = null;
                _isLoaded = false;
                throw new InvalidOperationException("Browser storage is unavailable. The token was not saved.");
            }
        }

        /// <summary>Clears the cached token and removes the browser storage entry.</summary>
        public async ValueTask ClearTokenAsync()
        {
            _cachedToken = null;
            _isLoaded = false;
            try
            {
                await _jsRuntime.InvokeVoidAsync("localStorage.removeItem", TokenKey);
                _isLoaded = true;
            }
            catch (JSException)
            {
                throw new InvalidOperationException("Browser storage is unavailable. The stored token could not be removed.");
            }
        }
    }
}
