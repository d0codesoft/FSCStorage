// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
if (args.Length != 2)
{
 Console.Error.WriteLine("Usage: StoragePublicationVerification <built-server.dll> <writable-directory-on-another-volume>");
 return 2;
}
var sourceRoot=Path.Combine(Path.GetTempPath(),"fsc-crossvolume-"+Guid.NewGuid().ToString("N"));
var destinationRoot=Path.Combine(args[1],"fsc-crossvolume-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sourceRoot); Directory.CreateDirectory(destinationRoot);
try {
 var assemblyPath=Path.GetFullPath(args[0]);
 AssemblyLoadContext.Default.Resolving+=(_,name)=>File.Exists(Path.Combine(Path.GetDirectoryName(assemblyPath)!,name.Name+".dll"))?AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(Path.GetDirectoryName(assemblyPath)!,name.Name+".dll")):null;
 var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
 var mover=Activator.CreateInstance(assembly.GetType("SCP.StorageFSC.Services.NativeAtomicFileMover",true)!,true)!;
 // Check the native rename result first so the fixture exercises the cross-volume publication fallback.
 var nativeProbe=Path.Combine(sourceRoot,"probe");File.WriteAllText(nativeProbe,"probe");
 var moved=(bool)mover.GetType().GetMethod("TryMove")!.Invoke(mover,[nativeProbe,Path.Combine(destinationRoot,"probe")])!;
 if(moved) throw new Exception("Selected directories are on the same native rename volume; cross-volume behavior was not tested.");
 var payload=RandomNumberGenerator.GetBytes(512*1024+17);var stageType=assembly.GetType("scp.filestorage.Common.StagedFile",true)!;
 // Stage through the built server implementation to verify the production publication path.
 var factory=stageType.GetMethod("CreateAsync",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!;
 var creating=(Task)factory.Invoke(null,[new MemoryStream(payload),sourceRoot,(long)payload.Length,(long?)payload.Length,CancellationToken.None])!;
 await creating;var staged=creating.GetType().GetProperty("Result")!.GetValue(creating)!;
 try {
  var destination=Path.Combine(destinationRoot,"content.bin");
  var publisher=assembly.GetType("SCP.StorageFSC.Services.StorageFilePublisher",true)!.GetMethod("PublishAsync",BindingFlags.Static|BindingFlags.NonPublic)!;
  await (Task)publisher.Invoke(null,[staged,destination,CancellationToken.None,null,null])!;
  var actual=await File.ReadAllBytesAsync(destination);
  if(!payload.AsSpan().SequenceEqual(actual))throw new Exception("Cross-volume publication bytes differ.");
  if(Directory.GetFiles(destinationRoot,".publish-*.tmp").Length!=0)throw new Exception("Cross-volume publication left a sibling.");
  Console.WriteLine(JsonSerializer.Serialize(new {timestampUtc=DateTime.UtcNow,passed=true,sourceVolume=Path.GetPathRoot(sourceRoot),destinationVolume=Path.GetPathRoot(destinationRoot),nativeCrossDeviceDetected=true,payloadBytes=payload.Length,sha256=Convert.ToHexString(SHA256.HashData(payload)),remainingPublicationSiblings=0}));
 } finally {await ((IAsyncDisposable)staged).DisposeAsync();}
} finally {Directory.Delete(sourceRoot,true);Directory.Delete(destinationRoot,true);}
return 0;
