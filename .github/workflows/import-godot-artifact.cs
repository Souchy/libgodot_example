#:property TargetFramework=net10.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

if (args.Length != 4)
    throw new ArgumentException("Usage: import-godot-artifact.cs <artifact-directory> <commit> <package-version> <destination>");

var (artifactDirectory, commit, version, destination) = (args[0], args[1], args[2], args[3]);
if (!Regex.IsMatch(commit, "^[0-9a-f]{40}$"))
    throw new ArgumentException("Expected commit must be a full lowercase commit SHA.");

var archivePath = Path.GetFullPath(Path.Combine(artifactDirectory, "libgodot-windows-x64.zip"));
using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(artifactDirectory, "manifest.json")));
var manifest = document.RootElement;
string Get(string name) => manifest.GetProperty(name).GetString() ?? throw new InvalidDataException($"Missing manifest field: {name}");
var hash = Get("sha256");
if (manifest.GetProperty("schemaVersion").GetInt32() != 1 ||
    Get("godotCommit") != commit ||
    Get("platform") != "windows-x64" ||
    Get("configuration") != "editor-mono-speed" ||
    Get("archive") != "libgodot-windows-x64.zip" ||
    Get("packageVersion") != $"{Get("upstreamVersion")}-fork.{Get("forkVersion")}" ||
    Get("packageVersion") != version ||
    !Regex.IsMatch(hash, "^[0-9a-f]{64}$"))
    throw new InvalidDataException("Fork artifact manifest does not match the expected commit, version or build.");

using (var file = File.OpenRead(archivePath))
{
    var actual = Convert.ToHexStringLower(SHA256.HashData(file));
    if (actual != hash)
        throw new InvalidDataException("Fork artifact checksum does not match its manifest.");
}
if (Path.Exists(destination))
    throw new IOException($"Artifact destination already exists: {destination}");

using var zip = ZipFile.OpenRead(archivePath);
var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
foreach (var entry in zip.Entries)
{
    var name = entry.FullName.Replace('\\', '/');
    if (name.StartsWith('/') || name.Contains(':') ||
        name.Split('/').Any(part => part is "." or "..") ||
        !(name.StartsWith("bin/", StringComparison.Ordinal) || name.StartsWith("agility_sdk/", StringComparison.Ordinal)) ||
        !names.Add(name))
        throw new InvalidDataException($"Unsafe or duplicate archive entry: {entry.FullName}");
}

string[] required =
[
    "bin/godot.windows.editor.x86_64.executable.mono.exe",
    "bin/godot.windows.editor.x86_64.shared_library.dll",
    "bin/D3D12Core.dll", "bin/d3d12SDKLayers.dll",
    "bin/GodotSharp/Api/Debug/GodotSharp.dll", "bin/GodotSharp/Api/Debug/GodotSharp.xml",
    "bin/GodotSharp/Api/Debug/GodotSharpEditor.dll", "bin/GodotSharp/Api/Debug/GodotSharpEditor.xml",
    "bin/GodotSharp/Api/Debug/GodotPlugins.runtimeconfig.json",
    "bin/GodotSharp/Api/Debug/GodotPlugins.deps.json",
    "bin/GodotSharp/Api/Release/GodotSharp.dll",
    "bin/GodotSharp/Api/Release/GodotPlugins.runtimeconfig.json",
    "bin/GodotSharp/Api/Release/GodotPlugins.deps.json",
    "agility_sdk/LICENSE.txt", "agility_sdk/LICENSE-CODE.txt", "agility_sdk/distributable files.txt"
];
foreach (var name in required)
    if (!names.Contains(name))
        throw new InvalidDataException($"Required artifact entry is missing: {name}");

if (!names.Any(name => Regex.IsMatch(name, @"^bin/GodotSharp/Tools/nupkgs/Godot\.NET\.Sdk\..+\.nupkg$", RegexOptions.IgnoreCase)))
    throw new InvalidDataException("Artifact does not contain a Godot.NET.Sdk package.");
if (!names.Any(name => Regex.IsMatch(name, @"^bin/GodotSharp/Tools/nupkgs/Godot\.SourceGenerators\..+\.nupkg$", RegexOptions.IgnoreCase)))
    throw new InvalidDataException("Artifact does not contain a Godot.SourceGenerators package.");
if (!names.Any(name => Regex.IsMatch(name, @"^bin/godot\.windows\.editor\.x86_64\.shared_library[^/]*\.pdb$", RegexOptions.IgnoreCase)))
    throw new InvalidDataException("Artifact does not contain native shared-library symbols.");

zip.ExtractToDirectory(Path.GetFullPath(destination));
Console.WriteLine($"Verified and extracted Godot artifact {commit} ({version}).");
