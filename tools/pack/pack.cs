// Packs a finished build into one ProTransfer.exe, using the packer inside Microsoft's own .NET tools.
// Usage: pack <build folder> <output folder>
using System.Runtime.InteropServices;
using Microsoft.NET.HostModel.Bundle;

var bundler = new Bundler("ProTransfer.exe", args[1], BundleOptions.None, OSPlatform.Windows, Architecture.X64, new Version(10, 0), false, "ProTransfer");
var files = new[] { "ProTransfer.exe", "ProTransfer.dll", "ProTransfer.deps.json", "ProTransfer.runtimeconfig.json" }
    .Select(name => new FileSpec(Path.Combine(args[0], name), name)).ToList();
Console.WriteLine(bundler.GenerateBundle(files));
