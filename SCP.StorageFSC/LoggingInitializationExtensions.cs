// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Serilog;
using Serilog.Core;

namespace SCP.StorageFSC;

/// <summary>Initializes application directories and configures startup and host logging.</summary>
public static class LoggingInitializationExtensions
{
    /// <summary>Registers Serilog logging with a runtime level switch, console output and daily rolling files.</summary>
    /// <param name="builder">Web host builder to initialize during application startup.</param>
    /// <param name="applicationPaths">Resolved server directories used to initialize paths and log destinations.</param>
    /// <returns>The builder configured with the application's logging pipeline.</returns>
    public static WebApplicationBuilder InitializeLogging(this WebApplicationBuilder builder, ApplicationPaths applicationPaths)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(applicationPaths);

        Serilog.Debugging.SelfLog.Enable(msg =>
        {
            File.AppendAllText(
                Path.Combine(AppContext.BaseDirectory, "serilog-selflog.txt"),
                msg);
        });

        builder.Host.UseSerilog((context, services, loggerConfiguration) =>
        {
            Directory.CreateDirectory(applicationPaths.LogsPath);

            var logFilePath = Path.Combine(applicationPaths.LogsPath, "app-.log");
            var levelSwitch = services.GetRequiredService<LoggingLevelSwitch>();

            loggerConfiguration
                .MinimumLevel.ControlledBy(levelSwitch)
                .ReadFrom.Configuration(context.Configuration)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .Enrich.WithMachineName()
                .Enrich.WithThreadId()
                .WriteTo.Console()
                .WriteTo.File(
                    logFilePath,
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 30);
        });

        return builder;
    }

    /// <summary>Creates the base, logs and data directories and records startup failures.</summary>
    /// <param name="builder">Web host builder to initialize during application startup.</param>
    /// <param name="applicationPaths">Resolved server directories used to initialize paths and log destinations.</param>
    /// <returns>The builder after required data folders are available.</returns>
    public static WebApplicationBuilder InitializeDataFolder(this WebApplicationBuilder builder, ApplicationPaths applicationPaths)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(applicationPaths);

        using var startupLogger = CreateStartupLogger(applicationPaths);

        try
        {
            Directory.CreateDirectory(applicationPaths.BasePath);
            Directory.CreateDirectory(applicationPaths.LogsPath);
            Directory.CreateDirectory(applicationPaths.DataPath);
        }
        catch (Exception ex)
        {
            startupLogger.Error(ex, "Failed to create application directories");
            throw;
        }

        return builder;
    }

    /// <summary>Creates a short-lived logger that retains console output if the startup file sink cannot be configured.</summary>
    /// <param name="applicationPaths">Resolved server directories used to initialize paths and log destinations.</param>
    /// <returns>A startup logger owned and disposed by the caller.</returns>
    private static Serilog.Core.Logger CreateStartupLogger(ApplicationPaths applicationPaths)
    {
        var loggerConfiguration = new LoggerConfiguration()
            .WriteTo.Console();

        try
        {
            var logFilePath = Path.Combine(applicationPaths.LogsPath, "startup-.log");

            loggerConfiguration.WriteTo.File(
                logFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7);
        }
        catch
        {
            // Keep console logging available even if the configured log path itself is invalid.
        }

        return loggerConfiguration.CreateLogger();
    }
}
