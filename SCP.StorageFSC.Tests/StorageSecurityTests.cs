// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using scp.filestorage.Common;
using SCP.StorageFSC.Data;
using System.Net;
using scp.filestorage.Services.Auth;
using Microsoft.AspNetCore.Builder;
using SCP.StorageFSC.Security;
using System.Security.AccessControl;
using Microsoft.Extensions.Logging.Abstractions;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises storage path validation, secret file protections, tenant context, and secure handling of network and SQL metadata.
/// </summary>
public sealed class StorageSecurityTests
{
    /// <summary>
    /// Verifies that an action requiring a tenant context returns forbidden when none is available.
    /// </summary>
    [Fact]
    public async Task MissingTenantContext_IsRejectedAsForbidden()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var accessor = new CurrentTenantAccessor(new HttpContextAccessor { HttpContext = context });
        var middleware = new ExceptionHandlingMiddleware(_ =>
        {
            accessor.GetRequired();
            return Task.CompletedTask;
        }, NullLogger<ExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(403, context.Response.StatusCode);
    }

    /// <summary>
    /// Gets whether Linux-specific assertions should run on the current host.
    /// </summary>
    public static bool IsLinux => OperatingSystem.IsLinux();

    /// <summary>
    /// Verifies that writing bootstrap credentials protects the destination and replaces existing credentials atomically.
    /// </summary>
    [Fact]
    public async Task BootstrapCredentials_AreWrittenPrivatelyAndReplaceAtomically()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fsc-bootstrap-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "admin.conf");
        try
        {
            await ApplicationAdminBootstrapExtensions.WriteAdminConfigAsync(path, "old-value", TestContext.Current.CancellationToken);
            await ApplicationAdminBootstrapExtensions.WriteAdminConfigAsync(path, "new-value", TestContext.Current.CancellationToken);
            Assert.Equal("new-value", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            Assert.Single(Directory.EnumerateFiles(directory));
            if (OperatingSystem.IsWindows())
            {
                var acl = new FileInfo(path).GetAccessControl();
                Assert.True(acl.AreAccessRulesProtected);
                foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)))
                    Assert.False(rule.IsInherited);
            }
            else
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>
    /// Verifies that the secret key directory has restricted permissions on Linux.
    /// </summary>
    [Fact(SkipUnless = nameof(IsLinux), Skip = "Requires Linux filesystem permissions.")]
    public void SecretKeyDirectory_IsPrivateOnLinux()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException();
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.RegisterAuthenticationSecretProtection(new ApplicationPaths
            {
                BasePath = root, DataPath = root, LogsPath = root, TempPath = root
            });
            var keyDirectory = Path.Combine(root, "DataProtectionKeys");
            var mode = File.GetUnixFileMode(keyDirectory);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, mode);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// Verifies that a checksum outside the accepted format cannot be used to build a storage path.
    /// </summary>
    /// <param name="checksum">Checksum supplied to the path builder.</param>
    [Theory]
    [InlineData("../../outside")]
    [InlineData("ABC")]
    [InlineData("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
    public void BuildStorageRelativePath_RejectsInvalidChecksum(string checksum)
    {
        Assert.Throws<ArgumentException>(() => FileStoragePathBuilder.BuildStorageRelativePath(checksum, "file.bin"));
    }

    /// <summary>
    /// Verifies that an unsafe name cannot be used in the managed storage path.
    /// </summary>
    /// <param name="fileName">File name supplied to the path builder.</param>
    [Theory]
    [InlineData("file.txt:payload")]
    [InlineData("file.\u0001txt")]
    [InlineData("folder/")]
    public void BuildStorageRelativePath_RejectsUnsafeFileName(string fileName)
    {
        Assert.Throws<ArgumentException>(() => FileStoragePathBuilder.BuildStorageRelativePath(new string('A', 64), fileName));
    }

    /// <summary>
    /// Verifies that client address selection rejects forwarding metadata from an untrusted connection.
    /// </summary>
    [Fact]
    public void ClientIp_IgnoresForwardingHeadersFromUntrustedPeer()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        context.Request.Headers["X-Forwarded-For"] = "127.0.0.1";
        context.Request.Headers["X-Real-IP"] = "127.0.0.2";

        var result = ClientIpHelper.GetClientIp(context);

        Assert.Equal("203.0.113.7", result.Ip);
        Assert.False(result.IsLocal);
        Assert.Equal("RemoteIpAddress", result.Source);
    }

    /// <summary>
    /// Verifies that SQL logging omits parameter values whether the operation completes or fails.
    /// </summary>
    /// <param name="fail">Whether to make the logged SQL operation fail.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SqlLogs_DoNotExposeParameterValues(bool fail)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(cancellationToken);
        var logger = new RecordingLogger();
        await using var inner = connection.CreateCommand();
        inner.CommandText = fail ? "INSERT INTO missing VALUES (@Value)" : "SELECT @Value";
        inner.Parameters.AddWithValue("@Value", "plaintext-secret-that-must-never-be-logged");
        await using var command = new LoggingDbCommand(inner, connection, logger);

        if (fail)
            await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteScalarAsync(cancellationToken));
        else
            await command.ExecuteScalarAsync(cancellationToken);

        Assert.NotEmpty(logger.Messages);
        Assert.DoesNotContain(logger.Messages, message => message.Contains("plaintext-secret-that-must-never-be-logged", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, message => message.Contains("@Value", StringComparison.Ordinal));
    }

    /// <summary>
    /// Collects log text for assertions that SQL diagnostics do not expose parameter values.
    /// </summary>
    private sealed class RecordingLogger : ILogger
    {
        /// <summary>
        /// Gets the text of captured SQL diagnostic messages.
        /// </summary>
        public List<string> Messages { get; } = [];
        /// <summary>
        /// Accepts scope creation without retaining a logging scope.
        /// </summary>
        /// <typeparam name="TState">Type of the scope state supplied by the caller.</typeparam>
        /// <param name="state">Scope state supplied by the logging caller.</param>
        /// <returns>Null because this test logger does not track scope state.</returns>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        /// <summary>
        /// Enables every level so the test logger can observe events regardless of severity.
        /// </summary>
        /// <param name="logLevel">Severity of the log event.</param>
        /// <returns>True for every log level.</returns>
        public bool IsEnabled(LogLevel logLevel) => true;
        /// <summary>
        /// Formats the supplied event and records its text for inspection.
        /// </summary>
        /// <typeparam name="TState">Type of the state passed to the formatter.</typeparam>
        /// <param name="logLevel">Severity of the log event.</param>
        /// <param name="eventId">Event ID supplied with the message.</param>
        /// <param name="state">State supplied with the log message.</param>
        /// <param name="exception">Optional exception associated with the log message.</param>
        /// <param name="formatter">Function supplied to render the state and exception.</param>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }
}
