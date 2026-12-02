using Microsoft.AspNetCore.Components.Authorization;
using System.Security.Claims;

namespace scp.filestorage.webui.Services
{
    public sealed class CurrentUserContext
    {
        public Guid UserId { get; set; }
        public string? Name { get; set; }
        public bool IsAuthenticated { get; set; }
        public bool IsAdmin { get; set; }
        public Guid? TenantId { get; set; }
    }

    public sealed class CurrentUserService : IDisposable
    {
        private readonly AuthenticationStateProvider _authenticationStateProvider;
        private readonly ILogger<CurrentUserService> _logger;
        private readonly object _stateLock = new();
        private Task<AuthenticationState>? _stateTask;
        private long _stateVersion;
        private bool _disposed;

        public CurrentUserService(
            AuthenticationStateProvider authenticationStateProvider,
            ILogger<CurrentUserService> logger)
        {
            _authenticationStateProvider = authenticationStateProvider;
            _logger = logger;
            _authenticationStateProvider.AuthenticationStateChanged += OnAuthenticationStateChanged;
        }

        private void OnAuthenticationStateChanged(Task<AuthenticationState> state)
        {
            lock (_stateLock)
            {
                if (_disposed) return;
                _stateTask = state;
                _stateVersion++;
            }
        }

        public void Dispose()
        {
            lock (_stateLock) _disposed = true;
            _authenticationStateProvider.AuthenticationStateChanged -= OnAuthenticationStateChanged;
        }

        private Guid GetUserId(ClaimsPrincipal user)
        {
#if DEBUG
            foreach (var claim in user.Claims)
            {
                _logger.LogDebug(
                    "ClaimsPrincipal claim: Type={ClaimType}; Value={ClaimValue}; ValueType={ClaimValueType}; Issuer={ClaimIssuer}",
                    claim.Type,
                    claim.Value,
                    claim.ValueType,
                    claim.Issuer);
            }
#endif

            var value = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            return Guid.TryParse(value, out var userId) ? userId : Guid.Empty;
        }

        public async Task<CurrentUserContext> GetAsync()
        {
            AuthenticationState state;
            Task<AuthenticationState> task;
            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var version = _stateVersion;
                var requested = _authenticationStateProvider.GetAuthenticationStateAsync();
                if (version == _stateVersion) _stateTask = requested;
                task = _stateTask!;
            }
            while (true)
            {
                state = await task;
                lock (_stateLock)
                {
                    if (ReferenceEquals(task, _stateTask)) break;
                    task = _stateTask!;
                }
            }
            var user = state.User;

            return new CurrentUserContext
            {
                IsAuthenticated = user.Identity?.IsAuthenticated == true,
                Name = user.Identity?.Name,
                IsAdmin = user.IsInRole("Admin"),
                UserId = GetUserId(user),
                TenantId = Guid.TryParse(user.FindFirst("tenant_id")?.Value, out var tenantId)
                    ? tenantId
                    : null
            };
        }
    }
}
