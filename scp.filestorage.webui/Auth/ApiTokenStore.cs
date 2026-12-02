using Microsoft.JSInterop;

namespace scp.filestorage.webui.Auth
{
    public sealed class ApiTokenStore
    {
        private const string TokenKey = "scp.filestorage.webui.apiToken";

        private readonly IJSRuntime _jsRuntime;
        private string? _cachedToken;
        private bool _isLoaded;

        public ApiTokenStore(IJSRuntime jsRuntime)
        {
            _jsRuntime = jsRuntime;
        }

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
