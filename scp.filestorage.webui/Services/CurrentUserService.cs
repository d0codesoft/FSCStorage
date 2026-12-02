// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Components.Authorization;
using System.Security.Claims;

namespace scp.filestorage.webui.Services
{
    /// <summary>Represents the account identity and tenant claims visible to web components.</summary>
    public sealed class CurrentUserContext
    {
        /// <summary>Gets or sets the identifier of the account associated with the record or form.</summary>
        public Guid UserId { get; set; }
        /// <summary>Gets or sets the authenticated account display name, when supplied.</summary>
        public string? Name { get; set; }
        /// <summary>Gets or sets whether the browser principal represents an authenticated session.</summary>
        public bool IsAuthenticated { get; set; }
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
        /// <summary>Gets or sets the internal tenant identifier used for administration.</summary>
        public Guid? TenantId { get; set; }
    }

    /// <summary>Provides the latest browser authentication context and tracks asynchronous state changes.</summary>
    public sealed class CurrentUserService : IDisposable
    {
        /// <summary>Provider used to retrieve and subscribe to browser authentication state.</summary>
        private readonly AuthenticationStateProvider _authenticationStateProvider;
        /// <summary>Logger used to inspect identifier claims in debug builds.</summary>
        private readonly ILogger<CurrentUserService> _logger;
        /// <summary>Lock protecting authentication notifications and the current state task.</summary>
        private readonly object _stateLock = new();
        /// <summary>Latest known task producing the current authentication state.</summary>
        private Task<AuthenticationState>? _stateTask;
        /// <summary>Counter used to detect when a provider notification supersedes a requested state.</summary>
        private long _stateVersion;
        /// <summary>Whether the service has stopped accepting lookups and notifications.</summary>
        private bool _disposed;

        /// <summary>Initializes a new instance of the CurrentUserService class.</summary>
        /// <param name="authenticationStateProvider">Provider supplying the latest browser principal and change notifications.</param>
        /// <param name="logger">Logger used for diagnostics while reading the authenticated user context.</param>
        public CurrentUserService(
            AuthenticationStateProvider authenticationStateProvider,
            ILogger<CurrentUserService> logger)
        {
            _authenticationStateProvider = authenticationStateProvider;
            _logger = logger;
            _authenticationStateProvider.AuthenticationStateChanged += OnAuthenticationStateChanged;
        }

        /// <summary>Records the latest reported state task and advances the version used to reject stale reads.</summary>
        /// <param name="state">Task containing the latest state announced by the authentication provider.</param>
        private void OnAuthenticationStateChanged(Task<AuthenticationState> state)
        {
            lock (_stateLock)
            {
                if (_disposed) return;
                _stateTask = state;
                _stateVersion++;
            }
        }

        /// <summary>Unsubscribes from provider notifications and prevents further lookups.</summary>
        public void Dispose()
        {
            lock (_stateLock) _disposed = true;
            _authenticationStateProvider.AuthenticationStateChanged -= OnAuthenticationStateChanged;
        }

        /// <summary>Reads the user identifier claim from the supplied principal.</summary>
        /// <param name="user">Principal whose name-identifier claim is inspected.</param>
        /// <returns>Account identifier from the principal, or the empty GUID when absent or invalid.</returns>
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

        /// <summary>Resolves the latest authentication task and maps the user claims into the UI context.</summary>
        /// <returns>Browser user context based on the latest known authentication state.</returns>
        public async Task<CurrentUserContext> GetAsync()
        {
            AuthenticationState state;
            Task<AuthenticationState> task;
            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                // A synchronous provider notification can supersede the state returned by this call.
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
