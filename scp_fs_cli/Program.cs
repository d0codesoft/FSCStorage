// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp_fs_cli;
using scp_fs_cli.Operations;
using Microsoft.Extensions.Hosting;
using Fsc.Client;
using System.Reflection;

const string AppName = "scp_fs_cli";
const string AppDescription = "scp_fs_cli client for scp.filestorage.";

var version = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
    ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
    ?? "unknown";

var builder = Host.CreateApplicationBuilder();
builder.Services.AddUnitOperations();

using var host = builder.Build();
var managerOperation = host.Services.BuildManagerOperation();

if (args.Length == 0 || args.Contains("-?") || args.Contains("-h") || args.Contains("--help"))
{
    PrintHelp.Print(AppName, AppDescription, managerOperation);
    return;
}

if (args.Contains("--version"))
{
    Console.WriteLine(version);
    return;
}

var operationKey = args[0];
if (!managerOperation.TryGet(operationKey, out var operation) || operation is null)
{
    PrintHelp.Print(AppName, AppDescription, managerOperation);
    Console.Error.WriteLine($"Unknown command: '{operationKey}'");
    Environment.ExitCode = 2;
    return;
}

Environment.ExitCode = await CliExecution.RunAsync(async cancellationToken =>
{
    return await operation.ExecuteAsync(host.Services, args[1..], cancellationToken).ConfigureAwait(false);
});
