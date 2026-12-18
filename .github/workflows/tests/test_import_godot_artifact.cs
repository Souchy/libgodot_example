#:property TargetFramework=net10.0
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

var root = Path.Combine(Path.GetTempPath(), $"libgodot-import-test-{Guid.NewGuid():N}");
var artifact = Path.Combine(root, "artifact");
var content = Path.Combine(root, "content");
var commit = new string('a', 40);
const string version = "4.6.0-fork.0.1.0";
var importer = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "import-godot-artifact.cs"));
try
{
    Directory.CreateDirectory(artifact);
    Directory.CreateDirectory(content);
    string[] files =
    [
        "bin/godot.windows.editor.x86_64.executable.mono.exe",
        "bin/godot.windows.editor.x86_64.shared_library.dll",
        "bin/godot.windows.editor.x86_64.shared_library.pdb",
        "bin/D3D12Core.dll", "bin/d3d12SDKLayers.dll",
        "bin/GodotSharp/Api/Debug/GodotSharp.dll", "bin/GodotSharp/Api/Debug/GodotSharp.xml",
        "bin/GodotSharp/Api/Debug/GodotSharpEditor.dll", "bin/GodotSharp/Api/Debug/GodotSharpEditor.xml",
        "bin/GodotSharp/Api/Debug/GodotPlugins.runtimeconfig.json", "bin/GodotSharp/Api/Debug/GodotPlugins.deps.json",
        "bin/GodotSharp/Api/Release/GodotSharp.dll", "bin/GodotSharp/Api/Release/GodotPlugins.runtimeconfig.json",
        "bin/GodotSharp/Api/Release/GodotPlugins.deps.json",
        "bin/GodotSharp/Tools/nupkgs/Godot.NET.Sdk.4.6.0.nupkg",
        "bin/GodotSharp/Tools/nupkgs/Godot.SourceGenerators.4.6.0.nupkg",
        "agility_sdk/LICENSE.txt", "agility_sdk/LICENSE-CODE.txt", "agility_sdk/distributable files.txt"
    ];
    foreach (var name in files)
    {
        var path = Path.Combine(content, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "fixture");
    }
    var archive = Path.Combine(artifact, "libgodot-windows-x64.zip");
    ZipFile.CreateFromDirectory(content, archive);
    var manifestPath = Path.Combine(artifact, "manifest.json");
    var manifest = new JsonObject
    {
        ["schemaVersion"] = 1, ["godotCommit"] = commit, ["upstreamVersion"] = "4.6.0",
        ["forkVersion"] = "0.1.0", ["packageVersion"] = version, ["platform"] = "windows-x64",
        ["configuration"] = "editor-mono-speed", ["archive"] = "libgodot-windows-x64.zip",
        ["sha256"] = Hash(archive)
    };
    void SaveManifest() => File.WriteAllText(manifestPath, manifest.ToJsonString());
    (int ExitCode, string Output) Import(string destination)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "run", "--file", importer, "--", artifact, commit, version, destination })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start importer.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
    }
    void Reject(string expected)
    {
        var result = Import(Path.Combine(root, Guid.NewGuid().ToString("N")));
        if (result.ExitCode == 0 || !result.Output.Contains(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected rejection '{expected}', got: {result.Output}");
    }
    SaveManifest();
    var destination = Path.Combine(root, "extracted");
    var success = Import(destination);
    if (success.ExitCode != 0 || !File.Exists(Path.Combine(destination, "bin", "GodotSharp", "Api", "Debug", "GodotSharp.dll")))
        throw new InvalidOperationException($"Valid artifact was not extracted: {success.Output}");

    manifest["godotCommit"] = new string('b', 40); SaveManifest(); Reject("manifest does not match");
    manifest["godotCommit"] = commit;
    manifest["packageVersion"] = "4.6.0-fork.0.2.0"; SaveManifest(); Reject("manifest does not match");
    manifest["packageVersion"] = version;
    manifest["sha256"] = new string('0', 64); SaveManifest(); Reject("checksum");
    manifest["sha256"] = Hash(archive); SaveManifest();
    var existing = Import(destination);
    if (existing.ExitCode == 0 || !existing.Output.Contains("destination already exists", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"Expected existing destination rejection: {existing.Output}");
    using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        zip.GetEntry("bin/D3D12Core.dll")!.Delete();
    manifest["sha256"] = Hash(archive); SaveManifest(); Reject("Required artifact entry is missing");
    using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        zip.CreateEntry("bin/D3D12Core.dll");
    using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        zip.CreateEntry("bin/../../escape.txt");
    manifest["sha256"] = Hash(archive); SaveManifest(); Reject("Unsafe or duplicate");
    Console.WriteLine("Godot artifact import tests passed.");
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}

static string SourcePath([CallerFilePath] string path = "") => path;
static string Hash(string file)
{
    using var stream = File.OpenRead(file);
    return Convert.ToHexStringLower(SHA256.HashData(stream));
}
