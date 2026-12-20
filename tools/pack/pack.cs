// Packs a finished build into one ProTransfer.exe, using the packer inside Microsoft's own .NET tools.
// Usage: pack <build folder> <output folder>
using System.Runtime.InteropServices;
using Microsoft.NET.HostModel.Bundle;

var bundler = new Bundler("ProTransfer.exe", args[1], BundleOptions.None, OSPlatform.Windows, Architecture.X64, new Version(10, 0), false, "ProTransfer");
var files = Directory.GetFiles(args[0])
    .Where(path => Path.GetExtension(path) is ".dll" or ".exe" or ".json")
    .Select(path => new FileSpec(path, Path.GetFileName(path))).ToList();
Console.WriteLine(bundler.GenerateBundle(files));
