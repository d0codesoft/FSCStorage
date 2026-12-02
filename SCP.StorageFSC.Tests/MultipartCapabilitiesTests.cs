// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using scp.filestorage.Controllers;
using scp.filestorage.Data.Dto;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Checks that the multipart settings exposed to clients match the server's effective limits.
/// </summary>
public sealed class MultipartCapabilitiesTests
{
    /// <summary>
    /// Verifies that published multipart capability values reflect the active administrator configuration.
    /// </summary>
    [Fact]
    public void Capabilities_ReflectEffectiveAdminSettingsExactly()
    {
        var options = new SystemSettingsRuntimeOptions();
        options.UpdateMultipart(new() { MinPartSizeBytes = 524289, MaxPartSizeBytes = 1048577 });
        var controller = new MultipartController(null!, NullLogger<MultipartController>.Instance, options: options);
        var response = Assert.IsType<OkObjectResult>(controller.GetCapabilities().Result);
        var limits = Assert.IsType<MultipartCapabilitiesDto>(response.Value);
        Assert.Equal(524289, limits.MinPartSizeBytes);
        Assert.Equal(1048577, limits.MaxPartSizeBytes);
        Assert.Equal(10000, limits.MaxParts);
        Assert.Equal(134217728, limits.MaxSingleFileBytes);
    }
}
