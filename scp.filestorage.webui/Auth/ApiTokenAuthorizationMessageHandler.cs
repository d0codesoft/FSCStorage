// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Net.Http.Headers;

namespace scp.filestorage.webui.Auth
{
    /// <summary>Adds the browser's stored API credential to outgoing requests when a token is available.</summary>
    public sealed class ApiTokenAuthorizationMessageHandler : DelegatingHandler
    {
        /// <summary>Source of the browser token used to authorize outgoing API requests.</summary>
        private readonly ApiTokenStore _tokenStore;

        /// <summary>Initializes a new instance of the ApiTokenAuthorizationMessageHandler class.</summary>
        /// <param name="tokenStore">Browser store queried for the current API token.</param>
        public ApiTokenAuthorizationMessageHandler(ApiTokenStore tokenStore)
        {
            _tokenStore = tokenStore;
        }

        /// <summary>Resolves the current stored token and forwards the request through the HTTP handler pipeline.</summary>
        /// <param name="request">HTTP request that may receive the API token header before forwarding.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Response produced by the next HTTP handler.</returns>
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var token = await _tokenStore.GetTokenAsync();
            if (!string.IsNullOrWhiteSpace(token))
            {
                request.Headers.Remove("X-Api-Key");
                request.Headers.Add("X-Api-Key", token);
            }

            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
