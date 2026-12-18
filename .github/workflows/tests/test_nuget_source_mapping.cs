#:property TargetFramework=net10.0
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

var root = Path.Combine(Path.GetTempPath(), $"libgodot-nuget-test-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
try
{
    var versionStart = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true };
    versionStart.ArgumentList.Add("--version");
    using (var versionProcess = Process.Start(versionStart) ?? throw new InvalidOperationException("Unable to identify the .NET SDK."))
    {
        var sdk = versionProcess.StandardOutput.ReadToEnd().Trim();
        versionProcess.WaitForExit();
        if (versionProcess.ExitCode != 0) throw new InvalidOperationException("Unable to identify the .NET SDK.");
        File.WriteAllText(Path.Combine(root, "global.json"), $"{{\"sdk\":{{\"version\":\"{sdk}\",\"rollForward\":\"disable\"}}}}");
    }
    var local = Path.Combine(root, "local");
    var minimum = Path.Combine(root, "minimum");
    var godot = Path.Combine(root, "godot");
    var upstream = Path.Combine(root, "upstream");
    foreach (var directory in new[] { local, minimum, godot, upstream }) Directory.CreateDirectory(directory);
    Package(godot, "Godot.SourceGenerators", "fork");
    Package(upstream, "Godot.SourceGenerators", "upstream");
    Package(minimum, "Souchy.LibGodot.GodotSharp", "minimum");
    Package(upstream, "Souchy.LibGodot.GodotSharp", "wrong");
    var configPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "..", "..", "nuget.config"));
    var config = XDocument.Load(configPath);
    var sources = config.Root?.Element("packageSources")?.Elements("add")
        ?? throw new InvalidDataException("NuGet package sources are missing.");
    foreach (var source in sources)
    {
        var path = (string?)source.Attribute("key") switch
        {
            "Souchy LibGodot Packages" => local,
            "GodotSharp Minimum" => minimum,
            "Godot Packages" => godot,
            "nuget.org" => upstream,
            _ => null
        };
        if (path is not null) source.SetAttributeValue("value", path);
    }
    var configCopy = Path.Combine(root, "nuget.config");
    config.Save(configCopy);
    var project = Path.Combine(root, "test.csproj");
    File.WriteAllText(project, """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net8.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Godot.SourceGenerators" Version="[1.0.0]" />
            <PackageReference Include="Souchy.LibGodot.GodotSharp" Version="[1.0.0]" />
          </ItemGroup>
        </Project>
        """);
    var cache = Path.Combine(root, "cache");
    var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root };
    foreach (var argument in new[] { "restore", project, "--configfile", configCopy, "--packages", cache, "--verbosity", "quiet" })
        start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start dotnet restore.");
    process.WaitForExit();
    if (process.ExitCode != 0) throw new InvalidOperationException("Fixture restore failed.");
    foreach (var (path, expected) in new[]
    {
        (@"godot.sourcegenerators\1.0.0\lib\net8.0\marker.txt", "fork"),
        (@"souchy.libgodot.godotsharp\1.0.0\lib\net8.0\marker.txt", "minimum")
    })
        if (File.ReadAllText(Path.Combine(cache, path)) != expected)
            throw new InvalidOperationException($"Package source mapping selected the wrong source for {path}.");
    Console.WriteLine("C# NuGet source mapping tests passed.");

    void Package(string source, string id, string marker)
    {
        var directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
        var lib = Path.Combine(directory, "lib", "net8.0");
        Directory.CreateDirectory(lib);
        File.WriteAllText(Path.Combine(directory, $"{id}.nuspec"),
            $"<package><metadata><id>{id}</id><version>1.0.0</version><authors>Test</authors><description>fixture</description></metadata></package>");
        File.WriteAllText(Path.Combine(lib, "marker.txt"), marker);
        File.WriteAllText(Path.Combine(lib, "_._"), "");
        ZipFile.CreateFromDirectory(directory, Path.Combine(source, $"{id}.1.0.0.nupkg"));
    }
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}
static string SourcePath([CallerFilePath] string path = "") => path;
