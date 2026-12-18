#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

if (args.Length != 2)
    throw new ArgumentException("Usage: build-from-godot-artifact.cs <artifact-directory> <extract-directory>");

var scriptDir = Path.GetDirectoryName(SourcePath())!;
Directory.SetCurrentDirectory(Path.GetFullPath(Path.Combine(scriptDir, "..", "..")));
var artifact = Path.GetFullPath(args[0]);
var extract = Path.GetFullPath(args[1]);
var commit = Run("git", ["rev-parse", "--verify", "HEAD:godot"], capture: true);
if (!Regex.IsMatch(commit, "^[0-9a-f]{40}$"))
    throw new InvalidOperationException("Unable to identify the committed Godot submodule SHA.");
if (Run("git", ["-C", "godot", "rev-parse", "--verify", "HEAD"], capture: true) != commit)
    throw new InvalidOperationException("Check out the Godot submodule at the committed SHA before building.");

var version = XDocument.Load("Souchy.LibGodot.Version.props").Root?
    .Element("PropertyGroup")?.Element("SouchyGodotForkVersion")?.Value;
if (string.IsNullOrWhiteSpace(version))
    throw new InvalidOperationException("The Godot fork package version is missing.");
if (Path.Exists(Path.Combine("godot", "bin")))
    throw new IOException(@"godot\bin already exists; preserve or remove it explicitly before importing the release build.");

Run("dotnet", ["run", "--file", Path.Combine(scriptDir, "import-godot-artifact.cs"), "--", artifact, commit, version, extract]);
var packages = Path.Combine(extract, "bin", "GodotSharp", "Tools", "nupkgs");
var sdkPackages = Directory.GetFiles(packages, "Godot.NET.Sdk.*.nupkg");
if (sdkPackages.Length != 1)
    throw new InvalidDataException("Expected exactly one fork-built Godot.NET.Sdk package.");
var sdkVersion = Path.GetFileNameWithoutExtension(sdkPackages[0])["Godot.NET.Sdk.".Length..];
var exampleSdk = XDocument.Load(Path.Combine("example", "project", "project.csproj")).Root?.Attribute("Sdk")?.Value;
if (!string.Equals(exampleSdk, $"Godot.NET.Sdk/{sdkVersion}", StringComparison.OrdinalIgnoreCase))
    throw new InvalidDataException($"The example project must use the fork-built Godot.NET.Sdk/{sdkVersion}.");
if (!File.Exists(Path.Combine(packages, $"Godot.SourceGenerators.{sdkVersion}.nupkg")))
    throw new FileNotFoundException($"The matching fork-built Godot.SourceGenerators/{sdkVersion} package is missing.");

CopyDirectory(Path.Combine(extract, "bin"), Path.Combine("godot", "bin"));
var env = new Dictionary<string, string>
{
    ["AgilitySdkDirectory"] = Path.GetFullPath(Path.Combine(extract, "agility_sdk")),
    ["SouchyGodotCommit"] = commit
};
Run("dotnet", ["run", "--file", "runit-cs.cs", "--", "--prebuilt", "--no-run"], environment: env);

static string SourcePath([CallerFilePath] string path = "") => path;

static string Run(string file, string[] arguments, bool capture = false, Dictionary<string, string>? environment = null)
{
    var start = new ProcessStartInfo(file) { RedirectStandardOutput = capture };
    foreach (var argument in arguments)
        start.ArgumentList.Add(argument);
    if (environment is not null)
        foreach (var (key, value) in environment)
            start.Environment[key] = value;
    using var process = Process.Start(start) ?? throw new InvalidOperationException($"Unable to start {file}.");
    var output = capture ? process.StandardOutput.ReadToEnd().Trim() : "";
    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"{file} failed with exit code {process.ExitCode}.");
    return output;
}

static void CopyDirectory(string source, string destination)
{
    Directory.CreateDirectory(destination);
    foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
}
