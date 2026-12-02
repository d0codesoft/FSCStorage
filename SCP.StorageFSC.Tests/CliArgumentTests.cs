// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises CLI argument consumption and validation before a command can run.
/// </summary>
public sealed class CliArgumentTests
{
    /// <summary>
    /// Verifies that the client can report a leftover command-line argument after parsing its expected options.
    /// </summary>
    /// <param name="extra">Argument name whose consumption is checked.</param>
    /// <param name="value">Optional value supplied for the extra argument.</param>
    [Theory]
    [InlineData("--threads", "4")]
    [InlineData("another.bin", null)]
    public void ClientDetectsUnconsumedArguments(string extra, string? value)
    {
        string[] args = value is null ? ["data.bin", "--threads", "2", extra] : ["data.bin", "--threads", "2", extra, value];
        var reader = new scp_fs_cli.Infrastructure.CliArgReader(args);
        Assert.Equal(2, reader.ReadInt("--threads", 1));
        Assert.Equal("data.bin", reader.ReadRequiredValue("file"));
        Assert.True(reader.HasUnconsumedArguments());
    }

    /// <summary>
    /// Verifies that an invalid explicit tenant is rejected before the CLI can choose a default tenant.
    /// </summary>
    /// <param name="value">Invalid tenant argument supplied to the command.</param>
    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("--keep-token")]
    public void AdminRejectsInvalidTenantInsteadOfFallingBack(string value)
    {
        Assert.Throws<ArgumentException>(() => fsc_adm_cli.Infrastructure.CliArgReader.GetGuid(["--tenant-id", value], "--tenant-id"));
    }

    /// <summary>
    /// Verifies that malformed token expiry input prevents the CLI from issuing a token with indefinite validity.
    /// </summary>
    [Fact]
    public void AdminRejectsMalformedExpirationInsteadOfIssuingNonExpiringToken()
    {
        Assert.Throws<ArgumentException>(() => fsc_adm_cli.Infrastructure.CliArgReader.GetDateTimeOffset(["--expires-utc", "tomorrow"], "--expires-utc"));
    }
}
