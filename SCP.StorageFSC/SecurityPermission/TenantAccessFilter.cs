// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using scp.filestorage.Security;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.SecurityPermission
{
    /// <summary>
    /// Applies an action's tenant access mode and operation permission to web and API token requests.
    /// </summary>
    public sealed class TenantAccessFilter : IAsyncActionFilter
    {
        /// <summary>
        /// Service that enforces the authenticated tenant and its token privileges.
        /// </summary>
        private readonly ITenantAuthorizationService _authorizationService;
        /// <summary>
        /// Endpoint authorization mode, permission, and tenant route parameter configuration.
        /// </summary>
        private readonly TenantAccessOptions _options;

        /// <summary>
        /// Initializes a new instance of the tenant access action filter.
        /// </summary>
        /// <param name="authorizationService">Service used for tenant and token access checks.</param>
        /// <param name="options">Restriction attached to the endpoint.</param>
        public TenantAccessFilter(
            ITenantAuthorizationService authorizationService,
            TenantAccessOptions options)
        {
            _authorizationService = authorizationService;
            _options = options;
        }

        /// <summary>
        /// Checks the caller's authentication type and endpoint authorization before invoking the action.
        /// </summary>
        /// <param name="context">Action and request data, including route values and any response set by the filter.</param>
        /// <param name="next">Remainder of the action execution pipeline.</param>
        public async Task OnActionExecutionAsync(
            ActionExecutingContext context,
            ActionExecutionDelegate next)
        {
            var user = context.HttpContext.User;
            var authType = user!=null ? user.FindFirst("auth_type")?.Value : null;

            if (authType == AuthType.WebApp)
            {
                var isAdmin = user?.IsInRole("Admin") == true;
                var allowed = user?.Identity?.IsAuthenticated == true &&
                    _options.AccessMode is TenantAccessMode.Authenticated or TenantAccessMode.AdminOnly or TenantAccessMode.AdminOrSameTenant &&
                    (_options.AccessMode == TenantAccessMode.Authenticated || isAdmin) &&
                    (_options.RequiredPermission != TenantPermission.Admin || isAdmin);
                if (!allowed)
                {
                    context.Result = new ObjectResult(ApiErrorResponse.Create(context.HttpContext, "AccessDenied", "Insufficient permissions."))
                    {
                        StatusCode = StatusCodes.Status403Forbidden
                    };
                    return;
                }

                await next();
                return;
            }

            try
            {
                _authorizationService.DemandAuthenticated();
 
                if (_options.RequiredPermission != TenantPermission.None)
                {
                    _authorizationService.DemandPermission(_options.RequiredPermission);
                }

                switch (_options.AccessMode)
                {
                    case TenantAccessMode.Authenticated:
                        break;

                    case TenantAccessMode.AdminOnly:
                        _authorizationService.DemandAdmin();
                        break;

                    case TenantAccessMode.AdminOrSameTenant:
                        if (!string.IsNullOrWhiteSpace(_options.RouteParameterName))
                        {
                            if (!TryGetGuid(context, _options.RouteParameterName!, out var tenantId))
                            {
                                context.Result = new BadRequestObjectResult(
                                    ApiErrorResponse.Create(context.HttpContext, "ValidationError", $"Route parameter '{_options.RouteParameterName}' is missing or invalid."));
                                return;
                            }

                            await _authorizationService.DemandAdminOrSameTenantAsync(
                                tenantId,
                                context.HttpContext.RequestAborted);
                        }
                        else if (!string.IsNullOrWhiteSpace(_options.RouteParameterGuidName))
                        {
                            if (!TryGetGuid(context, _options.RouteParameterGuidName!, out var tenantGuid))
                            {
                                context.Result = new BadRequestObjectResult(
                                    ApiErrorResponse.Create(context.HttpContext, "ValidationError", $"Route parameter '{_options.RouteParameterGuidName}' is missing or invalid."));
                                return;
                            }

                            await _authorizationService.DemandAdminOrSameTenantGuidAsync(
                                tenantGuid,
                                context.HttpContext.RequestAborted);
                        }
                        else
                        {
                            context.Result = new BadRequestObjectResult(
                                ApiErrorResponse.Create(context.HttpContext, "ValidationError", "TenantAccessMode.AdminOrSameTenant requires route parameter configuration."));
                            return;
                        }

                        break;

                    default:
                        context.Result = new ForbidResult();
                        return;
                }

                await next();
            }
            catch (TenantAccessDeniedException ex)
            {
                context.Result = new ObjectResult(ApiErrorResponse.Create(
                    context.HttpContext,
                    "AccessDenied",
                    ex.Message))
                {
                    StatusCode = StatusCodes.Status403Forbidden
                };
            }
        }

        /// <summary>
        /// Parses a GUID from route data first, then from matching action arguments.
        /// </summary>
        /// <param name="context">Action context providing route values and bound arguments.</param>
        /// <param name="name">Name of the route value or action argument to read.</param>
        /// <param name="value">Parsed identifier on success, or the default GUID on failure.</param>
        /// <returns>True if a valid GUID was found. Otherwise, false.</returns>
        private static bool TryGetGuid(ActionExecutingContext context, string name, out Guid value)
        {
            value = default;

            if (context.RouteData.Values.TryGetValue(name, out var routeValue) &&
                Guid.TryParse(routeValue?.ToString(), out value))
            {
                return true;
            }

            if (context.ActionArguments.TryGetValue(name, out var argValue))
            {
                switch (argValue)
                {
                    case Guid g:
                        value = g;
                        return true;
                    case string s when Guid.TryParse(s, out value):
                        return true;
                }
            }

            return false;
        }
    }
}
