#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("The current NuGet runtime preview is Windows x64 only.");

var godotExe = Path.GetFullPath(@"godot\bin\godot.windows.editor.x86_64.executable.mono.exe");
Directory.CreateDirectory(@"artifacts\packages");
Directory.CreateDirectory(@"artifacts\minimum");
var sdk = XDocument.Load(@"example\project\project.csproj").Root?.Attribute("Sdk")?.Value ?? "";
var sdkMatch = Regex.Match(sdk, @"^Godot\.NET\.Sdk/([0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?)$");
if (!sdkMatch.Success)
    throw new InvalidOperationException("The example project must specify a Godot.NET.Sdk version.");
var sdkVersion = sdkMatch.Groups[1].Value.ToLowerInvariant();
foreach (var id in new[] { "godot.net.sdk", "godot.sourcegenerators", "godotsharp", "godotsharpeditor" })
    DeleteDirectoryIfExists(Path.Combine("godot", "bin", "packages", id, sdkVersion));

if (!Path.Exists(@"godot\.git"))
{
    Console.WriteLine("Initializing and updating submodule 'godot'...");
    Run("git", ["submodule", "update", "--init", "godot"]);
}
else
    Console.WriteLine("Submodule 'godot' already checked out, skipping update.");

if (!args.Contains("--prebuilt"))
{
    var patch = Path.GetFullPath(@"patches\godot-libgodot-editor-deps.patch");
    string[] applyOptions = ["-C", "godot", "apply", "--ignore-space-change", "--ignore-whitespace"];
    if (Run("git", [.. applyOptions, "--check", patch], allowFailure: true, quiet: true) == 0)
        Run("git", [.. applyOptions, patch]);
    else
    {
        var plugins = File.ReadAllText(@"godot\modules\mono\glue\GodotSharp\GodotPlugins\GodotPlugins.csproj");
        var assemblyBuilder = File.ReadAllText(@"godot\modules\mono\build_scripts\build_assemblies.py");
        if (!plugins.Contains("GodotSharpEditor.csproj\" Condition=\" '$(Configuration)' == 'Debug' \"") ||
            !assemblyBuilder.Contains("\"GodotPlugins.deps.json\","))
            throw new InvalidOperationException("Godot submodule is neither clean for patching nor already patched for LibGodot.");
    }

    var options = new List<string>
    {
        "module_mono_enabled=yes", "target=editor", "dev_build=no", "optimize=speed",
        "debug_symbols=yes", "scu_build=yes", "d3d12=yes"
    };
    var angle = Environment.GetEnvironmentVariable("GODOT_ANGLE_LIBS");
    if (!string.IsNullOrEmpty(angle))
        options.Add("angle_libs=" + Path.GetFullPath(angle));

    Console.WriteLine("Building Godot executable with Mono support...");
    Run("scons", [.. options, "extra_suffix=executable"], workingDirectory: "godot");
    Console.WriteLine("Generating Mono glue files...");
    Run(godotExe, ["--headless", "--generate-mono-glue", "./modules/mono/glue"], workingDirectory: "godot");
    Directory.CreateDirectory(@"godot\bin\GodotSharp\Tools\nupkgs");
    Console.WriteLine("Building C# assemblies and NuGet packages...");
    Run("python", ["./modules/mono/build_scripts/build_assemblies.py", "--godot-output-dir", "./bin", "--no-deprecated"], workingDirectory: "godot");
    Console.WriteLine("Building Godot shared library with Mono support...");
    Run("scons", [.. options, "library_type=shared_library", "extra_suffix=shared_library"], workingDirectory: "godot");
}

Console.WriteLine("Packing Souchy.LibGodot packages...");
string[] projects =
[
    "LibGodot.Core/Souchy.LibGodot.GodotSharp.csproj",
    "LibGodot.Core/Souchy.LibGodot.Core.csproj",
    "LibGodot.Core/Souchy.LibGodot.Runtime.Win-x64.csproj"
];
var properties = XDocument.Load("Souchy.LibGodot.Version.props").Root?.Element("PropertyGroup");
string Version(string name) =>
    !string.IsNullOrWhiteSpace(properties?.Element(name)?.Value)
        ? properties!.Element(name)!.Value
        : throw new InvalidOperationException("Core, Godot fork, and minimum GodotSharp versions must all be declared.");
var coreVersion = Version("SouchyLibGodotVersion");
var forkVersion = Version("SouchyGodotForkVersion");
var minimumVersion = Version("SouchyGodotSharpMinimumVersion");
foreach (var (id, version) in new[]
{
    ("Souchy.LibGodot.GodotSharp", forkVersion), ("Souchy.LibGodot.Core", coreVersion),
    ("Souchy.LibGodot.Runtime.Win-x64", forkVersion)
})
{
    foreach (var extension in new[] { "nupkg", "snupkg" })
        File.Delete(Path.Combine("artifacts", "packages", $"{id}.{version}.{extension}"));
    DeleteDirectoryIfExists(Path.Combine("godot", "bin", "packages", id.ToLowerInvariant(), version));
}

Run("dotnet", ["pack", projects[0], "--configuration", "Release"]);
Run("dotnet", ["restore", projects[1]]);
using (var assets = JsonDocument.Parse(File.ReadAllText(@"LibGodot.Core\obj\Souchy.LibGodot.Core\project.assets.json")))
{
    const string prefix = "Souchy.LibGodot.GodotSharp/";
    var resolved = assets.RootElement.GetProperty("libraries").EnumerateObject()
        .Where(p => p.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        .Select(p => p.Name[prefix.Length..]).ToArray();
    if (resolved.Length != 1 || resolved[0] != minimumVersion)
        throw new InvalidOperationException(
            $"Core must build against its declared minimum GodotSharp {minimumVersion}; resolved [{string.Join(", ", resolved)}]. " +
            "Make the exact minimum package available in a configured NuGet source.");
}
Run("dotnet", ["pack", projects[1], "--configuration", "Release", "--no-restore"]);
Run("dotnet", ["pack", projects[2], "--configuration", "Release"]);
Console.WriteLine("Restoring game packages...");
Run("dotnet", ["restore", "example/project/project.csproj"]);
Console.WriteLine("Generating project UID cache...");
Run(godotExe, ["--path", "../example/project", "--import", "--headless"], workingDirectory: "godot");
Console.WriteLine("Restoring driver and test packages...");
Run("dotnet", ["restore", "LibGodot.sln"]);
Console.WriteLine("Building LibGodot solution...");
Run("dotnet", ["build", "LibGodot.sln"]);
if (args.Contains("--no-run"))
{
    Console.WriteLine("Build complete (skipping driver run)!");
    return;
}

Console.WriteLine("Running driver-cs...");
var path = Environment.GetEnvironmentVariable("PATH") + Path.PathSeparator + Path.GetFullPath(@"godot\bin");
Run(@"example\driver-cs\bin\Debug\net10.0\driver-cs.exe",
    args.Where(arg => arg != "--prebuilt").ToArray(), path: path);
Console.WriteLine("Done!");

static void DeleteDirectoryIfExists(string path)
{
    if (Directory.Exists(path))
        Directory.Delete(path, recursive: true);
}

static int Run(string file, string[] arguments, string? workingDirectory = null,
    bool allowFailure = false, bool quiet = false, string? path = null)
{
    var start = new ProcessStartInfo(file)
    {
        WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
        RedirectStandardOutput = quiet,
        RedirectStandardError = quiet
    };
    foreach (var argument in arguments)
        start.ArgumentList.Add(argument);
    if (path is not null)
        start.Environment["PATH"] = path;
    using var process = Process.Start(start) ?? throw new InvalidOperationException($"Unable to start {file}.");
    var stdout = quiet ? process.StandardOutput.ReadToEndAsync() : null;
    var stderr = quiet ? process.StandardError.ReadToEndAsync() : null;
    process.WaitForExit();
    if (quiet)
    {
        stdout!.GetAwaiter().GetResult();
        stderr!.GetAwaiter().GetResult();
    }
    if (process.ExitCode != 0 && !allowFailure)
        throw new InvalidOperationException($"{file} failed with exit code {process.ExitCode}.");
    return process.ExitCode;
}
