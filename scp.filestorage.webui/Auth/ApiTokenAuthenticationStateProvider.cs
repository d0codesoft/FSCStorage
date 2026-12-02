// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Components.Authorization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace scp.filestorage.webui.Auth
{
    /// <summary>Tracks the browser's web session and notifies Blazor consumers after sign-in or sign-out.</summary>
    public sealed class ApiTokenAuthenticationStateProvider : AuthenticationStateProvider
    {
        /// <summary>Fallback browser authentication state when a session cannot be resolved.</summary>
        private static readonly ClaimsPrincipal Anonymous = new(new ClaimsIdentity());

        /// <summary>Injected HTTP client for browser authentication endpoints.</summary>
        private readonly HttpClient _httpClient;

        /// <summary>Initializes a new instance of the ApiTokenAuthenticationStateProvider class.</summary>
        /// <param name="httpClient">Injected HTTP client used to invoke the web API.</param>
        public ApiTokenAuthenticationStateProvider(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        /// <summary>Probes the current web session and constructs the user principal when authenticated.</summary>
        /// <returns>Authentication state for the current account, or an anonymous state.</returns>
        public override async Task<AuthenticationState> GetAuthenticationStateAsync()
        {
            try
            {
                var response = await _httpClient.GetAsync("auth/me");
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    return new AuthenticationState(Anonymous);

                response.EnsureSuccessStatusCode();

                var user = await response.Content.ReadFromJsonAsync<MeResponse>();
                return new AuthenticationState(user is null ? Anonymous : CreatePrincipal(user));
            }
            catch
            {
                return new AuthenticationState(Anonymous);
            }
        }

        /// <summary>Submits credentials and either activates the web session or presents a verification challenge.</summary>
        /// <param name="login">Account login identifier supplied to the sign-in endpoint.</param>
        /// <param name="password">Account password submitted for authentication.</param>
        /// <param name="remember">Whether the web session should persist beyond the current browser session.</param>
        /// <param name="twoFactorCode">Optional verification code submitted with the initial sign-in.</param>
        /// <returns>Sign-in outcome containing the account, a required challenge or a failure message.</returns>
        public async Task<SignInResult> SignInAsync(
            string login,
            string password,
            bool remember,
            string? twoFactorCode = null)
        {
            using var response = await _httpClient.PostAsJsonAsync(
                "auth/login",
                new LoginRequest(login, password, remember, twoFactorCode));

            var responseBody = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                var authenticationError = TryGetAuthenticationErrorMessage(response.StatusCode, responseBody);
                if (!string.IsNullOrWhiteSpace(authenticationError))
                    return SignInResult.Failed(authenticationError);

                throw CreateAuthenticationException(response.StatusCode, responseBody);
            }

            var challenge = TryReadJson<LoginChallengeResponse>(responseBody);
            if (challenge?.RequiresTwoFactor == true)
                return SignInResult.TwoFactorRequired(challenge);

            var user = TryReadJson<MeResponse>(responseBody)
                ?? throw new InvalidOperationException("Sign in response did not include user information.");

            NotifySignedIn(user);
            return SignInResult.SignedIn(user);
        }

        /// <summary>Verifies the challenge using the user's configured verification method.</summary>
        /// <param name="challengeToken">Identifier of the pending verification challenge.</param>
        /// <param name="code">Verification or recovery code provided for the selected operation.</param>
        /// <param name="remember">Whether the web session should persist beyond the current browser session.</param>
        /// <returns>Account information returned when verification completes sign-in.</returns>
        public async Task<MeResponse> VerifyTwoFactorAsync(
            string challengeToken,
            string code,
            bool remember)
        {
            return await VerifyTwoFactorCoreAsync(
                "auth/two-factor",
                challengeToken,
                code,
                remember);
        }

        /// <summary>Verifies the challenge by submitting an account recovery code.</summary>
        /// <param name="challengeToken">Identifier of the pending verification challenge.</param>
        /// <param name="code">Verification or recovery code provided for the selected operation.</param>
        /// <param name="remember">Whether the web session should persist beyond the current browser session.</param>
        /// <returns>Account information returned when the recovery code completes sign-in.</returns>
        public async Task<MeResponse> VerifyRecoveryCodeAsync(
            string challengeToken,
            string code,
            bool remember)
        {
            return await VerifyTwoFactorCoreAsync(
                "auth/recovery-code",
                challengeToken,
                code,
                remember);
        }

        /// <summary>Signs out through the HTTP API and updates the browser authentication state.</summary>
        public async Task SignOutAsync()
        {
            using var response = await _httpClient.PostAsync("auth/logout", null);
            if (response.StatusCode != HttpStatusCode.Unauthorized)
                response.EnsureSuccessStatusCode();

            NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(Anonymous)));
        }

        /// <summary>Builds browser claims from the account and scopes returned by the server.</summary>
        /// <param name="user">Account, roles and scopes received from the authenticated web session.</param>
        /// <returns>Claims principal representing the signed-in account.</returns>
        private static ClaimsPrincipal CreatePrincipal(MeResponse user)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, user.Identifier), // The actual user ID is not included in the response, so we use a random value here. The presence of this claim indicates an authenticated user.
                new(ClaimTypes.Name, user.Name),
                new("auth_type", "web_user")
            };

            if (user.IsAdmin)
                claims.Add(new Claim(ClaimTypes.Role, "Admin"));

            if (user.TenantId.HasValue)
                claims.Add(new Claim("tenant_id", user.TenantId.Value.ToString()));

            foreach (var scope in user.Scopes)
                claims.Add(new Claim("scope", scope));

            var identity = new ClaimsIdentity(claims, "Cookie");
            return new ClaimsPrincipal(identity);
        }

        /// <summary>Submits a challenge response to the selected verification endpoint.</summary>
        /// <param name="url">Relative route of the selected web API endpoint.</param>
        /// <param name="challengeToken">Identifier of the pending verification challenge.</param>
        /// <param name="code">Verification or recovery code provided for the selected operation.</param>
        /// <param name="remember">Whether the web session should persist beyond the current browser session.</param>
        /// <returns>Authenticated account information returned by the verification endpoint.</returns>
        private async Task<MeResponse> VerifyTwoFactorCoreAsync(
            string url,
            string challengeToken,
            string code,
            bool remember)
        {
            using var response = await _httpClient.PostAsJsonAsync(
                url,
                new VerifyTwoFactorLoginRequest(challengeToken, code, remember));

            await EnsureSuccessAsync(response);

            var responseBody = await response.Content.ReadAsStringAsync();
            var user = TryReadJson<MeResponse>(responseBody)
                ?? throw new InvalidOperationException("Two-factor response did not include user information.");

            NotifySignedIn(user);
            return user;
        }

        /// <summary>Publishes the updated principal after sign-in succeeds.</summary>
        /// <param name="user">Successful response containing the authenticated account.</param>
        private void NotifySignedIn(MeResponse user)
        {
            NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(CreatePrincipal(user))));
        }

        /// <summary>Checks the authentication response and reports failures using the authentication error mapping.</summary>
        /// <param name="response">HTTP response whose status, headers or content the operation reads.</param>
        private static async Task EnsureSuccessAsync(HttpResponseMessage response)
        {
            if (response.IsSuccessStatusCode)
                return;

            var responseBody = await response.Content.ReadAsStringAsync();
            throw CreateAuthenticationException(response.StatusCode, responseBody);
        }

        /// <summary>Converts a failed authentication response into the exception shown by the client.</summary>
        /// <param name="statusCode">HTTP response status used to classify the failure.</param>
        /// <param name="responseBody">Text response body examined for a displayable error.</param>
        /// <returns>Exception describing the authentication failure.</returns>
        private static InvalidOperationException CreateAuthenticationException(HttpStatusCode statusCode, string responseBody)
        {
            return new InvalidOperationException(TryGetAuthenticationErrorMessage(statusCode, responseBody) switch
            {
                { Length: > 0 } message => message,
                _ => $"Authentication request failed with status {(int)statusCode}."
            });
        }

        /// <summary>Selects a displayable authentication message from the response and status.</summary>
        /// <param name="statusCode">HTTP response status used to classify the failure.</param>
        /// <param name="responseBody">Text response body examined for a displayable error.</param>
        /// <returns>Error message suitable for the sign-in view, or null when unavailable.</returns>
        private static string? TryGetAuthenticationErrorMessage(HttpStatusCode statusCode, string responseBody)
        {
            var error = TryReadJson<ApiErrorResponse>(responseBody);
            if (!string.IsNullOrWhiteSpace(error?.Message))
                return error.Message;

            return statusCode switch
            {
                HttpStatusCode.Unauthorized => "Login, password, or verification code is invalid.",
                HttpStatusCode.Forbidden => "The current user is not allowed to sign in.",
                HttpStatusCode.BadRequest => "Check the entered sign-in details.",
                _ => null
            };
        }

        /// <summary>Attempts to parse an optional response without treating malformed JSON as a valid model.</summary>
        /// <param name="json">Optional JSON body to deserialize into the expected model.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>Parsed value or the default value when the body does not match the model.</returns>
        private static T? TryReadJson<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return default;

            try
            {
                return JsonSerializer.Deserialize<T>(json);
            }
            catch (JsonException)
            {
                return default;
            }
        }

        /// <summary>Carries credentials and session settings submitted to the sign-in endpoint.</summary>
        /// <param name="Login">Account name submitted for password authentication.</param>
        /// <param name="Password">The password entered for the requested account operation.</param>
        /// <param name="Remember">Whether the resulting web session should be remembered by the browser.</param>
        /// <param name="TwoFactorCode">An optional verification code submitted with the sign-in.</param>
        private sealed record LoginRequest(
            [property: JsonPropertyName("login")] string Login,
            [property: JsonPropertyName("password")] string Password,
            [property: JsonPropertyName("remember")] bool Remember,
            [property: JsonPropertyName("twoFactorCode")] string? TwoFactorCode);

        /// <summary>Carries the answer and remember setting for a pending sign-in challenge.</summary>
        /// <param name="ChallengeToken">Temporary challenge identifier returned by the sign-in step, if required.</param>
        /// <param name="Code">The code submitted to verify the pending challenge.</param>
        /// <param name="Remember">Whether the resulting web session should be remembered by the browser.</param>
        private sealed record VerifyTwoFactorLoginRequest(
            [property: JsonPropertyName("challengeToken")] string ChallengeToken,
            [property: JsonPropertyName("code")] string Code,
            [property: JsonPropertyName("remember")] bool Remember);

        /// <summary>Describes the verification challenge required before sign-in can complete.</summary>
        /// <param name="RequiresTwoFactor">Whether sign-in is waiting for a verification challenge to be completed.</param>
        /// <param name="TwoFactorMethod">The challenge delivery channel named by the server.</param>
        /// <param name="ChallengeToken">Temporary challenge identifier returned by the sign-in step, if required.</param>
        /// <param name="ChallengeExpiresUtc">UTC time when the pending challenge expires, if supplied.</param>
        public sealed record LoginChallengeResponse(
            [property: JsonPropertyName("requiresTwoFactor")] bool RequiresTwoFactor,
            [property: JsonPropertyName("twoFactorMethod")] string TwoFactorMethod,
            [property: JsonPropertyName("challengeToken")] string? ChallengeToken,
            [property: JsonPropertyName("challengeExpiresUtc")] DateTime? ChallengeExpiresUtc);

        /// <summary>Represents the authenticated account and web-session permissions returned by the service.</summary>
        /// <param name="Identifier">Authenticated account identifier declared by the sign-in response.</param>
        /// <param name="Name">Display name associated with the tenant, account or token record.</param>
        /// <param name="IsAdmin">Whether the response or requested token carries administrative privileges.</param>
        /// <param name="TenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="Scopes">Permission scope names reported for the token or account.</param>
        public sealed record MeResponse(
            [property: JsonPropertyName("identifier")] string Identifier,
            [property: JsonPropertyName("name")] string Name,
            [property: JsonPropertyName("isAdmin")] bool IsAdmin,
            [property: JsonPropertyName("tenantId")] Guid? TenantId,
            [property: JsonPropertyName("scopes")] string[] Scopes);

        /// <summary>Represents authenticated, challenged and rejected outcomes for the sign-in dialog.</summary>
        /// <param name="RequiresTwoFactor">Whether sign-in is waiting for a verification challenge to be completed.</param>
        /// <param name="Challenge">Details for the pending verification step, when required.</param>
        /// <param name="User">Authenticated account details, when sign-in has completed.</param>
        /// <param name="ErrorMessage">Server-supplied explanation of the operation failure, if present.</param>
        public sealed record SignInResult(
            bool RequiresTwoFactor,
            LoginChallengeResponse? Challenge,
            MeResponse? User,
            string? ErrorMessage)
        {
            /// <summary>Creates the result displayed after successful authentication.</summary>
            /// <param name="user">Authenticated account information to attach to the successful result.</param>
            /// <returns>Successful sign-in result carrying the account.</returns>
            public static SignInResult SignedIn(MeResponse user)
            {
                return new SignInResult(false, null, user, null);
            }

            /// <summary>Creates a result instructing the UI to display the verification step.</summary>
            /// <param name="challenge">Verification challenge to expose to the sign-in screen.</param>
            /// <returns>Pending sign-in result carrying the required challenge.</returns>
            public static SignInResult TwoFactorRequired(LoginChallengeResponse challenge)
            {
                return new SignInResult(true, challenge, null, null);
            }

            /// <summary>Creates a rejected sign-in result with an explanation for the UI.</summary>
            /// <param name="errorMessage">Safe failure message shown to the user.</param>
            /// <returns>Rejected sign-in result carrying the error explanation.</returns>
            public static SignInResult Failed(string errorMessage)
            {
                return new SignInResult(false, null, null, errorMessage);
            }
        }

        /// <summary>Represents the error envelope recognized by the authentication client.</summary>
        /// <param name="Success">Whether the server reports the operation succeeded.</param>
        /// <param name="ErrorCode">The machine-readable server error code, when present.</param>
        /// <param name="Message">Displayable server message accompanying the API error.</param>
        /// <param name="TraceId">Server trace identifier for correlating API errors with diagnostics.</param>
        private sealed record ApiErrorResponse(
            [property: JsonPropertyName("success")] bool Success,
            [property: JsonPropertyName("errorCode")] string ErrorCode,
            [property: JsonPropertyName("message")] string Message,
            [property: JsonPropertyName("traceId")] string? TraceId);
    }
}
