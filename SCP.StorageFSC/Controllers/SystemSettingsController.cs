// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;

namespace SCP.StorageFSC.Controllers
{
    /// <summary>Exposes named settings through the session-protected administration API.</summary>
    [ApiController]
    [Route("ui-api/system-settings")]
    [Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
    [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
    public sealed class SystemSettingsController : ControllerBase
    {
        /// <summary>Service supplying authorized settings reads and writes.</summary>
        private readonly ISystemSettingsService _systemSettingsService;
        /// <summary>Logger used for request-level operation diagnostics.</summary>
        private readonly ILogger<SystemSettingsController> _logger;

        /// <summary>Initializes a new instance of the SystemSettingsController class.</summary>
        /// <param name="logger">Logger used for diagnostics while reading the authenticated user context.</param>
        /// <param name="systemSettingsService">Service that reads and validates administrative settings.</param>
        public SystemSettingsController(
            ISystemSettingsService systemSettingsService,
            ILogger<SystemSettingsController> logger)
        {
            _systemSettingsService = systemSettingsService;
            _logger = logger;
        }

        /// <summary>Lists settings visible to the authenticated administrator.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The settings list or the applicable authorization failure.</returns>
        [HttpGet]
        [ProducesResponseType(typeof(IReadOnlyList<SystemSettingDto>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
        {
            try
            {
                var settings = await _systemSettingsService.GetAllAsync(cancellationToken);
                return Ok(settings);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while getting system settings.");
                return Forbid();
            }
        }

        /// <summary>Finds a persisted setting by its administrative name.</summary>
        /// <param name="name">Name of the entity or argument being resolved.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The selected setting, or the applicable lookup error.</returns>
        [HttpGet("{name}")]
        [ProducesResponseType(typeof(SystemSettingDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetByName(
            string name,
            CancellationToken cancellationToken)
        {
            try
            {
                var setting = await _systemSettingsService.GetByNameAsync(name, cancellationToken);
                return setting is null ? NotFound(Error("SettingNotFound", "System setting was not found.")) : Ok(setting);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while getting system setting {SettingName}.", name);
                return Forbid();
            }
        }

        /// <summary>Applies a validated replacement value to a writable named setting.</summary>
        /// <param name="name">Name of the entity or argument being resolved.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The updated value or the applicable validation, lookup or authorization error.</returns>
        [HttpPut("{name}")]
        [ProducesResponseType(typeof(SystemSettingDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Update(
            string name,
            [FromBody] UpdateSystemSettingRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var setting = await _systemSettingsService.UpdateAsync(name, request, cancellationToken);
                return Ok(setting);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while updating system setting {SettingName}.", name);
                return Forbid();
            }
            catch (ArgumentException ex) when (ex.ParamName == "name")
            {
                return NotFound(Error("SettingNotFound", ex.Message));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(Error("ValidationError", ex.Message));
            }
        }

        /// <summary>Creates a structured settings error associated with the current request.</summary>
        /// <param name="errorCode">Stable client-visible error code stored in the response envelope.</param>
        /// <param name="message">Operation context included in an error message.</param>
        /// <returns>The structured error body for the current request.</returns>
        private ApiErrorResponse Error(string errorCode, string message) =>
            ApiErrorResponse.Create(HttpContext, errorCode, message);
    }
}
