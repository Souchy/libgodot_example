#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Runtime.CompilerServices;

var root = Path.Combine(Path.GetTempPath(), $"libgodot-upgrade-test-{Guid.NewGuid():N}");
var script = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "..", "..", "upgrade-godot.cs"));
Directory.CreateDirectory(root);
try
{
    var dotnet = Run("where.exe", ["dotnet"], root).Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0];
    var sdkVersion = Checked(dotnet, ["--version"], root).Trim();
    File.WriteAllText(Path.Combine(root, "global.json"), $"{{\"sdk\":{{\"version\":\"{sdkVersion}\",\"rollForward\":\"disable\"}}}}");
    File.WriteAllText(Path.Combine(root, "gitconfig"), "");
    var toolProject = Path.Combine(root, "fake-gh");
    Directory.CreateDirectory(toolProject);
    File.WriteAllText(Path.Combine(toolProject, "Fake.csproj"),
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>");
    File.WriteAllText(Path.Combine(toolProject, "Program.cs"), """
        File.AppendAllText(Environment.GetEnvironmentVariable("MOCK_GH_LOG")!, string.Join(" ", args) + Environment.NewLine);
        if (args.Length >= 2 && args[0] == "repo" && args[1] == "view") { Console.WriteLine("Souchy/godot"); return 0; }
        if (args.Length >= 2 && args[0] == "pr" && args[1] == "list")
        {
            if (Environment.GetEnvironmentVariable("MOCK_EXISTING_PR") == "1") Console.WriteLine("https://example.invalid/pr/1");
            return 0;
        }
        if (args.Length >= 2 && args[0] == "pr" && args[1] == "create") { Console.WriteLine("https://example.invalid/pr/1"); return 0; }
        return 1;
        """);
    Checked(dotnet, ["build", Path.Combine(toolProject, "Fake.csproj"), "--nologo", "--verbosity", "quiet"], root);
    var tools = Path.Combine(toolProject, "bin", "Debug", "net10.0");
    File.Copy(Path.Combine(tools, "Fake.exe"), Path.Combine(tools, "gh.exe"));
    var environment = new Dictionary<string, string>
    {
        ["PATH"] = tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
        ["MOCK_GH_LOG"] = Path.Combine(root, "gh.log"),
        ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_CONFIG_GLOBAL"] = Path.Combine(root, "gitconfig"),
        ["GIT_TERMINAL_PROMPT"] = "0"
    };

    void Git(string[] arguments) => Checked("git", arguments, root, environment);
    string Fixture(string name, bool conflict)
    {
        var directory = Path.Combine(root, name);
        var origin = Path.Combine(directory, "origin.git");
        var upstream = Path.Combine(directory, "upstream.git");
        var seed = Path.Combine(directory, "seed");
        var checkout = Path.Combine(directory, "godot");
        Directory.CreateDirectory(directory);
        Git(["init", "--bare", origin]);
        Git(["init", "--bare", upstream]);
        Git(["init", "--initial-branch=libgodot", seed]);
        Git(["-C", seed, "config", "user.name", "Test"]);
        Git(["-C", seed, "config", "user.email", "test@example.invalid"]);
        File.WriteAllText(Path.Combine(seed, "base.txt"), "base\n");
        Git(["-C", seed, "add", "base.txt"]);
        Git(["-C", seed, "commit", "-m", "base"]);
        Git(["-C", seed, "remote", "add", "origin", origin]);
        Git(["-C", seed, "remote", "add", "upstream", upstream]);
        Git(["-C", seed, "switch", "-c", "upstream-change"]);
        File.WriteAllText(Path.Combine(seed, conflict ? "base.txt" : "upstream.txt"), "upstream\n");
        Git(["-C", seed, "add", "."]);
        Git(["-C", seed, "commit", "-m", "upstream"]);
        Git(["-C", seed, "tag", "4.7-stable"]);
        Git(["-C", seed, "push", "upstream", "upstream-change", "--tags"]);
        Git(["-C", seed, "switch", "libgodot"]);
        File.WriteAllText(Path.Combine(seed, conflict ? "base.txt" : "fork.txt"), "fork\n");
        Git(["-C", seed, "add", "."]);
        Git(["-C", seed, "commit", "-m", "fork"]);
        Git(["-C", seed, "push", "origin", "libgodot"]);
        Git(["--git-dir", origin, "symbolic-ref", "HEAD", "refs/heads/libgodot"]);
        Git(["clone", origin, checkout]);
        Git(["-C", checkout, "config", "user.name", "Test"]);
        Git(["-C", checkout, "config", "user.email", "test@example.invalid"]);
        Git(["-C", checkout, "remote", "add", "upstream", upstream]);
        File.Copy(script, Path.Combine(directory, "upgrade-godot.cs"));
        return directory;
    }

    (int ExitCode, string Output) Upgrade(string directory, params string[] options) =>
        Run(dotnet, ["run", "--file", Path.Combine(directory, "upgrade-godot.cs"), "--", "--target", "4.7-stable", .. options], directory, environment);
    var success = Fixture("success", false);
    var invalid = Upgrade(success, "--branch", "LIBGODOT");
    if (invalid.ExitCode == 0 || !invalid.Output.Contains("Choose an upgrade branch"))
        throw new InvalidOperationException($"The fork base branch was not rejected: {invalid.Output}");
    var dirty = Path.Combine(success, "godot", "dirty.txt");
    File.WriteAllText(dirty, "preserve");
    var result = Upgrade(success);
    if (result.ExitCode == 0 || !result.Output.Contains("worktree must be clean") || !File.Exists(dirty))
        throw new InvalidOperationException($"Dirty worktree was not safely rejected: {result.Output}");
    File.Delete(dirty);
    result = Upgrade(success);
    if (result.ExitCode != 0) throw new InvalidOperationException($"Clean upgrade failed: {result.Output}");
    var godot = Path.Combine(success, "godot");
    var target = Checked("git", ["-C", godot, "rev-parse", "4.7-stable^{commit}"], root, environment).Trim();
    if (File.ReadAllText(Path.Combine(godot, ".github", "libgodot-upstream.txt")).Trim() != target)
        throw new InvalidOperationException("The selected upstream commit was not recorded.");
    Git(["-C", godot, "merge-base", "--is-ancestor", "4.7-stable", "origin/libgodot-4.7-stable"]);
    Git(["-C", godot, "merge-base", "--is-ancestor", "origin/libgodot", "origin/libgodot-4.7-stable"]);
    environment["MOCK_EXISTING_PR"] = "1";
    result = Upgrade(success, "--resume");
    if (result.ExitCode != 0 || File.ReadAllLines(environment["MOCK_GH_LOG"]).Count(line => line.StartsWith("pr create ")) != 1)
        throw new InvalidOperationException($"Resume failed or created a duplicate PR: {result.Output}");
    environment.Remove("MOCK_EXISTING_PR");

    var conflict = Fixture("conflict", true);
    result = Upgrade(conflict);
    if (result.ExitCode == 0) throw new InvalidOperationException("A conflicting merge unexpectedly succeeded.");
    godot = Path.Combine(conflict, "godot");
    File.WriteAllText(Path.Combine(godot, "base.txt"), "resolved\n");
    Git(["-C", godot, "add", "base.txt"]);
    Git(["-C", godot, "commit", "--no-edit"]);
    result = Upgrade(conflict, "--resume");
    if (result.ExitCode != 0) throw new InvalidOperationException($"Conflict resume failed: {result.Output}");
    Git(["-C", godot, "merge-base", "--is-ancestor", "4.7-stable", "origin/libgodot-4.7-stable"]);
    Console.WriteLine("C# Godot upgrade tests passed.");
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
static string Checked(string executable, string[] arguments, string directory, Dictionary<string, string>? environment = null)
{
    var result = Run(executable, arguments, directory, environment);
    return result.ExitCode == 0 ? result.Output : throw new InvalidOperationException($"{executable} failed: {result.Output}");
}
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
