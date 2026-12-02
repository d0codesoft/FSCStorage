// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using fsc_adm_cli;
using fsc_adm_cli.Infrastructure;
using fsc_adm_cli.Operations;
using Microsoft.Extensions.Hosting;
using Fsc.Client;
using System.Reflection;

const string AppName = "fsc_adm_cli";
const string AppDescription = "Administrative console utility for scp.filestorage.";

var version = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
    ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
    ?? "unknown";

var builder = Host.CreateApplicationBuilder();
builder.Services.AddUnitOperations();

using var host = builder.Build();
var managerOperation = host.Services.BuildManagerOperation();

if (args.Length == 0 || args.Contains("-h") || args.Contains("--help") || args.Contains("/?"))
{
    PrintHelp.Print(AppName, version, AppDescription, managerOperation);
    return;
}

var operationKey = args[0];
if (!managerOperation.TryGet(operationKey, out var operation) || operation is null)
{
    PrintHelp.Print(AppName, version, AppDescription, managerOperation);
    Console.Error.WriteLine($"Unknown operation: '{operationKey}'");
    Environment.ExitCode = 2;
    return;
}

Environment.ExitCode = await CliExecution.RunAsync(async cancellationToken =>
{
    try
    {
        return await operation.ExecuteAsync(host.Services, args[1..], cancellationToken).ConfigureAwait(false);
    }
    catch (AdminConfException error)
    {
        Console.Error.WriteLine($"Failed to read admin configuration: {error.Message}");
        return 2;
    }
});
