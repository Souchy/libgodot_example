#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Runtime.CompilerServices;

var root = Path.Combine(Path.GetTempPath(), $"libgodot-prebuilt-test-{Guid.NewGuid():N}");
var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "build-from-godot-artifact.cs"));
Directory.CreateDirectory(root);
try
{
    var sdk = Run("dotnet", ["--version"], Environment.CurrentDirectory);
    if (sdk.ExitCode != 0) throw new InvalidOperationException(sdk.Output);
    File.WriteAllText(Path.Combine(root, "global.json"), $"{{\"sdk\":{{\"version\":\"{sdk.Output.Trim()}\",\"rollForward\":\"disable\"}}}}");
    File.WriteAllText(Path.Combine(root, "gitconfig"), "");
    var environment = new Dictionary<string, string>
    {
        ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_CONFIG_GLOBAL"] = Path.Combine(root, "gitconfig"),
        ["GIT_TERMINAL_PROMPT"] = "0"
    };
    void Git(params string[] arguments)
    {
        var result = Run("git", arguments, root, environment);
        if (result.ExitCode != 0) throw new InvalidOperationException($"Git fixture failed: {result.Output}");
    }
    var fork = Path.Combine(root, "fork");
    var repo = Path.Combine(root, "repo");
    Git("init", "--initial-branch=libgodot", fork);
    Git("-C", fork, "config", "user.name", "Test");
    Git("-C", fork, "config", "user.email", "test@example.invalid");
    File.WriteAllText(Path.Combine(fork, "source.txt"), "fixture");
    Git("-C", fork, "add", ".");
    Git("-C", fork, "commit", "-m", "fixture");
    var commitResult = Run("git", ["-C", fork, "rev-parse", "HEAD"], root, environment);
    if (commitResult.ExitCode != 0) throw new InvalidOperationException(commitResult.Output);
    environment["EXPECTED_COMMIT"] = commitResult.Output.Trim();
    Git("init", "--initial-branch=csharp", repo);
    Git("-C", repo, "config", "user.name", "Test");
    Git("-C", repo, "config", "user.email", "test@example.invalid");
    Git("-C", repo, "-c", "protocol.file.allow=always", "submodule", "add", fork, "godot");
    var projectDirectory = Path.Combine(repo, "example", "project");
    Directory.CreateDirectory(projectDirectory);
    var project = Path.Combine(projectDirectory, "project.csproj");
    File.WriteAllText(project, "<Project Sdk=\"Godot.NET.Sdk/4.6.0\" />");
    File.WriteAllText(Path.Combine(repo, "Souchy.LibGodot.Version.props"),
        "<Project><PropertyGroup><SouchyGodotForkVersion>4.7.0-fork.0.1.0</SouchyGodotForkVersion></PropertyGroup></Project>");
    var workflows = Path.Combine(repo, ".github", "workflows");
    Directory.CreateDirectory(workflows);
    File.Copy(source, Path.Combine(workflows, "build-from-godot-artifact.cs"));
    File.WriteAllText(Path.Combine(workflows, "import-godot-artifact.cs"), """
        #:property TargetFramework=net10.0
        if (args.Length != 4 || args[1] != Environment.GetEnvironmentVariable("EXPECTED_COMMIT") ||
            args[2] != "4.7.0-fork.0.1.0") throw new InvalidOperationException("Wrong artifact identity.");
        var packages = Path.Combine(args[3], "bin", "GodotSharp", "Tools", "nupkgs");
        Directory.CreateDirectory(packages);
        Directory.CreateDirectory(Path.Combine(args[3], "agility_sdk"));
        File.WriteAllText(Path.Combine(packages, "Godot.NET.Sdk.4.7.0.nupkg"), "fixture");
        File.WriteAllText(Path.Combine(packages, "Godot.SourceGenerators.4.7.0.nupkg"), "fixture");
        """);
    File.WriteAllText(Path.Combine(repo, "runit-cs.cs"), """
        #:property TargetFramework=net10.0
        if (!args.SequenceEqual(["--prebuilt", "--no-run"]) ||
            Environment.GetEnvironmentVariable("SouchyGodotCommit") != Environment.GetEnvironmentVariable("EXPECTED_COMMIT") ||
            !Directory.Exists(Environment.GetEnvironmentVariable("AgilitySdkDirectory")))
            throw new InvalidOperationException("Prebuilt build received incorrect inputs.");
        File.WriteAllText("runner-invoked.txt", "ok");
        """);
    Git("-C", repo, "add", ".");
    Git("-C", repo, "commit", "-m", "fixture");
    (int ExitCode, string Output) Build(string directory) => Run("dotnet",
        ["run", "--file", Path.Combine(workflows, "build-from-godot-artifact.cs"), "--", root, Path.Combine(root, directory)], root, environment);
    var result = Build("mismatch");
    if (result.ExitCode == 0 || !result.Output.Contains("must use the fork-built Godot.NET.Sdk/4.7.0") ||
        Directory.Exists(Path.Combine(repo, "godot", "bin")))
        throw new InvalidOperationException($"Mismatched SDK was not rejected before installing binaries: {result.Output}");
    File.WriteAllText(project, "<Project Sdk=\"Godot.NET.Sdk/4.7.0\" />");
    result = Build("match");
    if (result.ExitCode != 0 || !File.Exists(Path.Combine(repo, "runner-invoked.txt")) ||
        !File.Exists(Path.Combine(repo, "godot", "bin", "GodotSharp", "Tools", "nupkgs", "Godot.NET.Sdk.4.7.0.nupkg")))
        throw new InvalidOperationException($"Verified prebuilt package path was not used: {result.Output}");
    result = Build("existing");
    if (result.ExitCode == 0 || !result.Output.Contains(@"godot\bin already exists"))
        throw new InvalidOperationException($"Existing binaries were not preserved: {result.Output}");
    Console.WriteLine("C# prebuilt package build tests passed.");
}
finally
{
    if (Directory.Exists(root))
    {
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        Directory.Delete(root, recursive: true);
    }
}

static string SourcePath([CallerFilePath] string path = "") => path;
static (int ExitCode, string Output) Run(string executable, string[] arguments, string directory, Dictionary<string, string>? environment = null)
{
    var start = new ProcessStartInfo(executable) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    if (environment is not null) foreach (var (key, value) in environment) start.Environment[key] = value;
    using var process = Process.Start(start) ?? throw new InvalidOperationException($"Unable to start {executable}.");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    return (process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
}
