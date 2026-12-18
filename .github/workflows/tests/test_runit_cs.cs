#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;

var root = Path.Combine(Path.GetTempPath(), $"libgodot-runner-test-{Guid.NewGuid():N}");
var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "..", "..", "runit-cs.cs"));
var dotnet = FindDotnet();
try
{
    var tools = Path.Combine(root, "tools");
    var project = Path.Combine(root, "fake");
    Directory.CreateDirectory(project);
    var sdkVersion = Start(dotnet, ["--version"], Environment.CurrentDirectory);
    if (sdkVersion.ExitCode != 0) throw new InvalidOperationException(sdkVersion.Output);
    File.WriteAllText(Path.Combine(root, "global.json"),
        $"{{\"sdk\":{{\"version\":\"{sdkVersion.Output.Trim()}\",\"rollForward\":\"disable\"}}}}");
    File.WriteAllText(Path.Combine(project, "Fake.csproj"),
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>");
    File.WriteAllText(Path.Combine(project, "Program.cs"), """
        using System.Text.Json;
        var root = Environment.GetEnvironmentVariable("FAKE_ROOT")!;
        var program = Path.GetFileNameWithoutExtension(Environment.ProcessPath!);
        File.AppendAllText(Path.Combine(root, "commands.log"), JsonSerializer.Serialize(new { program, args }) + Environment.NewLine);
        if (program.Equals("dotnet", StringComparison.OrdinalIgnoreCase) && args.Length >= 2 &&
            args[0] == "restore" && args[1].Contains("Souchy.LibGodot.Core.csproj"))
        {
            var path = Path.Combine(root, "LibGodot.Core", "obj", "Souchy.LibGodot.Core", "project.assets.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new {
                libraries = new Dictionary<string, object> {
                    ["Souchy.LibGodot.GodotSharp/" + Environment.GetEnvironmentVariable("FAKE_RESOLVED")] = new { }
                }
            }));
        }
        """);
    var build = Start(dotnet, ["build", Path.Combine(project, "Fake.csproj"), "--nologo", "--verbosity", "quiet"], root);
    if (build.ExitCode != 0) throw new InvalidOperationException(build.Output);
    Directory.CreateDirectory(tools);
    var output = Path.Combine(project, "bin", "Debug", "net10.0");
    foreach (var file in Directory.GetFiles(output))
        File.Copy(file, Path.Combine(tools, Path.GetFileName(file)));
    foreach (var name in new[] { "dotnet.exe", "git.exe", "scons.exe", "python.exe" })
        File.Copy(Path.Combine(tools, "Fake.exe"), Path.Combine(tools, name));

    Directory.CreateDirectory(Path.Combine(root, "godot", ".git"));
    var godotBin = Path.Combine(root, "godot", "bin");
    Directory.CreateDirectory(godotBin);
    foreach (var file in Directory.GetFiles(output))
        File.Copy(file, Path.Combine(godotBin, Path.GetFileName(file)));
    File.Copy(Path.Combine(tools, "Fake.exe"), Path.Combine(godotBin, "godot.windows.editor.x86_64.executable.mono.exe"));
    Directory.CreateDirectory(Path.Combine(root, "example", "project"));
    File.WriteAllText(Path.Combine(root, "example", "project", "project.csproj"), "<Project Sdk=\"Godot.NET.Sdk/4.6.0\" />");
    File.WriteAllText(Path.Combine(root, "Souchy.LibGodot.Version.props"), """
        <Project><PropertyGroup><SouchyLibGodotVersion>0.1.0</SouchyLibGodotVersion><SouchyGodotForkVersion>4.6.0-fork.0.1.0</SouchyGodotForkVersion><SouchyGodotSharpMinimumVersion>4.6.0-fork.0.1.0</SouchyGodotSharpMinimumVersion></PropertyGroup></Project>
        """);
    var cache = new[]
    {
        ("godot.net.sdk", "4.6.0"), ("godot.sourcegenerators", "4.6.0"),
        ("godotsharp", "4.6.0"), ("godotsharpeditor", "4.6.0"),
        ("souchy.libgodot.godotsharp", "4.6.0-fork.0.1.0"),
        ("souchy.libgodot.core", "0.1.0"), ("souchy.libgodot.runtime.win-x64", "4.6.0-fork.0.1.0")
    }.Select(pair => Path.Combine(root, "godot", "bin", "packages", pair.Item1, pair.Item2)).ToArray();
    foreach (var directory in cache) Directory.CreateDirectory(directory);
    var environment = new Dictionary<string, string>
    {
        ["PATH"] = tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
        ["FAKE_ROOT"] = root,
        ["FAKE_RESOLVED"] = "4.6.0-fork.0.1.0"
    };
    var result = Start(dotnet, ["run", "--file", source, "--", "--no-run"], root, environment);
    if (result.ExitCode != 0) throw new InvalidOperationException($"Build runner failed: {result.Output}");
    if (cache.Any(Directory.Exists))
        throw new InvalidOperationException("Stale package caches were not cleared.");
    var commands = ReadCommands(root);
    var native = commands.Where(c => c.Program == "scons").ToArray();
    if (native.Length != 2 || native.Any(c => !new[] { "target=editor", "dev_build=no", "optimize=speed", "debug_symbols=yes" }.All(c.Args.Contains)))
        throw new InvalidOperationException("Native build options or build count changed.");
    var packs = commands.Where(c => c.Program == "dotnet" && c.Args.FirstOrDefault() == "pack").ToArray();
    if (packs.Length != 3 || packs.Any(c => !c.Args.Contains("Release")) ||
        !packs[0].Args[1].Contains("GodotSharp") || !packs[1].Args[1].Contains("Core.csproj") ||
        !packs[1].Args.Contains("--no-restore") || !packs[2].Args[1].Contains("Runtime"))
        throw new InvalidOperationException("Package build order or options changed.");
    if (commands.Count(c => c.Args.Contains("--generate-mono-glue")) != 1 ||
        commands.Count(c => c.Args.Contains("--import")) != 1 ||
        !commands.Any(c => c.Program == "dotnet" && c.Args.SequenceEqual(["restore", "example/project/project.csproj"])) ||
        !commands.Any(c => c.Program == "dotnet" && c.Args.SequenceEqual(["restore", "LibGodot.sln"])) ||
        commands.Last().Program != "dotnet" || !commands.Last().Args.SequenceEqual(["build", "LibGodot.sln"]))
        throw new InvalidOperationException("Expected glue, import, and solution build commands.");

    File.Delete(Path.Combine(root, "commands.log"));
    result = Start(dotnet, ["run", "--file", source, "--", "--prebuilt", "--no-run"], root, environment);
    commands = ReadCommands(root);
    if (result.ExitCode != 0 || commands.Any(c => c.Program == "scons" || c.Args.Contains("--generate-mono-glue")) ||
        commands.Count(c => c.Program == "dotnet" && c.Args.FirstOrDefault() == "pack") != 3)
        throw new InvalidOperationException($"Prebuilt runner failed: {result.Output}");

    File.Delete(Path.Combine(root, "commands.log"));
    environment["FAKE_RESOLVED"] = "99.0.0";
    result = Start(dotnet, ["run", "--file", source, "--", "--prebuilt", "--no-run"], root, environment);
    commands = ReadCommands(root);
    if (result.ExitCode == 0 || !result.Output.Contains("must build against its declared minimum", StringComparison.OrdinalIgnoreCase) ||
        commands.Any(c => c.Program == "scons" || c.Args.Contains("--generate-mono-glue")) ||
        commands.Count(c => c.Program == "dotnet" && c.Args.FirstOrDefault() == "pack") != 1)
        throw new InvalidOperationException($"Prebuilt runner failed to enforce the minimum: {result.Output}");
    var repo = Path.GetDirectoryName(source)!;
    var runtime = XDocument.Load(Path.Combine(repo, "LibGodot.Core", "Souchy.LibGodot.Runtime.Win-x64.csproj"));
    var runtimeFiles = runtime.Descendants("None")
        .Single(item => (string?)item.Attribute("PackagePath") == "runtimes/win-x64/native/")
        .Attribute("Include")!.Value.Split(';');
    if (!runtimeFiles.Contains("../godot/bin/godot.windows.editor.x86_64.shared_library.dll") ||
        runtimeFiles.Any(path => path.Contains('*') || path.Contains(".dev.") || path.EndsWith(".pdb")))
        throw new InvalidOperationException("The runtime package must contain only the optimized native runtime.");
    var godotSharp = XDocument.Load(Path.Combine(repo, "LibGodot.Core", "Souchy.LibGodot.GodotSharp.csproj"));
    var apiPaths = godotSharp.Descendants("None").Select(item => (string?)item.Attribute("PackagePath")).ToArray();
    if (!apiPaths.Contains("GodotSharp/Api/Debug/") || !apiPaths.Contains("GodotSharp/Api/Release/"))
        throw new InvalidOperationException("The GodotSharp package must contain both API configurations.");
    var core = XDocument.Load(Path.Combine(repo, "LibGodot.Core", "Souchy.LibGodot.Core.csproj"));
    var coreRef = core.Descendants("PackageReference").Single();
    var runtimeRef = runtime.Descendants("PackageReference").Single();
    if ((string?)coreRef.Attribute("Include") != "Souchy.LibGodot.GodotSharp" ||
        (string?)coreRef.Attribute("Version") != "$(SouchyGodotSharpMinimumVersion)" ||
        (string?)runtimeRef.Attribute("Include") != "Souchy.LibGodot.GodotSharp" ||
        (string?)runtimeRef.Attribute("Version") != "[$(SouchyGodotForkVersion)]")
        throw new InvalidOperationException("The package dependency graph or version constraints changed.");
    var game = XDocument.Load(Path.Combine(repo, "example", "project", "project.csproj"));
    if (game.Descendants("DisableImplicitGodotSharpReferences").Single().Value != "true" ||
        (string?)game.Descendants("PackageReference").Single().Attribute("Include") != "Souchy.LibGodot.Runtime.Win-x64" ||
        !File.ReadAllText(Path.Combine(repo, "LibGodot.Core", "NativeGodot.cs"))
            .Contains("const string LIBGODOT_LIBRARY_NAME = \"godot.windows.editor.x86_64.shared_library.dll\";"))
        throw new InvalidOperationException("The example or native binding no longer uses the expected runtime package.");
    Console.WriteLine("C# build runner tests passed.");
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}

static string SourcePath([CallerFilePath] string path = "") => path;
static string FindDotnet()
{
    var result = Start("where.exe", ["dotnet"], Environment.CurrentDirectory);
    if (result.ExitCode != 0) throw new InvalidOperationException("Unable to find dotnet.");
    return result.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0];
}
static (int ExitCode, string Output) Start(string file, string[] arguments, string directory, Dictionary<string, string>? environment = null)
{
    var start = new ProcessStartInfo(file) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    if (environment is not null) foreach (var (key, value) in environment) start.Environment[key] = value;
    using var process = Process.Start(start) ?? throw new InvalidOperationException($"Unable to start {file}.");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    return (process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
}
static Command[] ReadCommands(string root) => File.ReadAllLines(Path.Combine(root, "commands.log"))
    .Select(line =>
    {
        using var json = JsonDocument.Parse(line);
        return new Command(json.RootElement.GetProperty("program").GetString()!,
            json.RootElement.GetProperty("args").EnumerateArray().Select(arg => arg.GetString()!).ToArray());
    }).ToArray();
record Command(string Program, string[] Args);
