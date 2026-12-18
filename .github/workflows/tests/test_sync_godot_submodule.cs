#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Runtime.CompilerServices;

var root = Path.Combine(Path.GetTempPath(), $"libgodot-sync-test-{Guid.NewGuid():N}");
var script = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "sync-godot-submodule.cs"));
Directory.CreateDirectory(root);
try
{
    var sdk = Run("dotnet", ["--version"], Environment.CurrentDirectory);
    if (sdk.ExitCode != 0) throw new InvalidOperationException(sdk.Output);
    File.WriteAllText(Path.Combine(root, "global.json"), $"{{\"sdk\":{{\"version\":\"{sdk.Output.Trim()}\",\"rollForward\":\"disable\"}}}}");
    File.WriteAllText(Path.Combine(root, "gitconfig"), "");
    var fake = Path.Combine(root, "fake");
    Directory.CreateDirectory(fake);
    File.WriteAllText(Path.Combine(fake, "Fake.csproj"),
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>");
    File.WriteAllText(Path.Combine(fake, "Program.cs"), """
        using System.Text.Json;
        var root = Environment.GetEnvironmentVariable("MOCK_ROOT")!;
        var commit = Environment.GetEnvironmentVariable("MOCK_COMMIT")!;
        if (args.Length < 2) return 1;
        if (args[0] == "api" && args[1].Contains("/pulls/"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new {
                merged_at = "2026-01-01", merge_commit_sha = Environment.GetEnvironmentVariable("MOCK_BAD_PR") == "1" ? new string('b', 40) : commit,
                @base = new { @ref = "libgodot", repo = new { full_name = "Souchy/godot" } },
                head = new { @ref = "libgodot-4.7", repo = new { full_name = "Souchy/godot" } }
            }));
            return 0;
        }
        if (args[0] == "api" && args[1].Contains("/releases/tags/"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new { draft = false, tag_name = "4.7.0-fork.0.1.0" }));
            return 0;
        }
        if (args[0] == "api" && args[1].Contains("/git/ref/tags/"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new { @object = new { type = "commit", sha = Environment.GetEnvironmentVariable("MOCK_BAD_TAG") == "1" ? new string('b', 40) : commit } }));
            return 0;
        }
        if (args[0] == "release" && args[1] == "download")
        {
            var destination = args[Array.IndexOf(args, "--dir") + 1];
            File.WriteAllText(Path.Combine(destination, "manifest.json"), JsonSerializer.Serialize(new {
                schemaVersion = 1, godotCommit = commit, upstreamVersion = "4.7.0", forkVersion = "0.1.0",
                packageVersion = "4.7.0-fork.0.1.0", platform = "windows-x64", configuration = "editor-mono-speed",
                archive = "libgodot-windows-x64.zip", sha256 = new string('a', 64)
            }));
            return 0;
        }
        if (args[0] == "pr" && args[1] == "list")
        {
            Console.WriteLine(File.Exists(Path.Combine(root, "created.log")) ? "[{\"number\":1,\"headRefName\":\"libgodot-4.7\"}]" : "[]");
            return 0;
        }
        if (args[0] == "pr" && args[1] == "create")
        {
            File.AppendAllText(Path.Combine(root, "created.log"), "created\n");
            return 0;
        }
        return 1;
        """);
    Checked("dotnet", ["build", Path.Combine(fake, "Fake.csproj"), "--nologo", "--verbosity", "quiet"], root);
    var tools = Path.Combine(fake, "bin", "Debug", "net10.0");
    File.Copy(Path.Combine(tools, "Fake.exe"), Path.Combine(tools, "gh.exe"));
    var environment = new Dictionary<string, string>
    {
        ["PATH"] = tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
        ["GH_TOKEN"] = "fixture-token", ["GIT_ALLOW_PROTOCOL"] = "file", ["MOCK_ROOT"] = root,
        ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = Path.Combine(root, "gitconfig"),
        ["GIT_TERMINAL_PROMPT"] = "0"
    };
    void Git(params string[] args) => Checked("git", args, root, environment);
    var forkRemote = Path.Combine(root, "fork.git");
    var fork = Path.Combine(root, "fork");
    var remote = Path.Combine(root, "parent.git");
    var seed = Path.Combine(root, "seed");
    Git("init", "--bare", forkRemote);
    Git("init", "--initial-branch=libgodot", fork);
    Git("-C", fork, "config", "user.name", "Test");
    Git("-C", fork, "config", "user.email", "test@example.invalid");
    File.WriteAllText(Path.Combine(fork, "source.txt"), "old");
    Git("-C", fork, "add", "source.txt");
    Git("-C", fork, "commit", "-m", "old");
    var oldCommit = Checked("git", ["-C", fork, "rev-parse", "HEAD"], root, environment).Trim();
    File.WriteAllText(Path.Combine(fork, "source.txt"), "new");
    Git("-C", fork, "commit", "-am", "new");
    var commit = Checked("git", ["-C", fork, "rev-parse", "HEAD"], root, environment).Trim();
    environment["MOCK_COMMIT"] = commit;
    Git("-C", fork, "remote", "add", "origin", forkRemote);
    Git("-C", fork, "push", "origin", "libgodot");
    Git("--git-dir", forkRemote, "symbolic-ref", "HEAD", "refs/heads/libgodot");
    Git("init", "--bare", remote);
    Git("init", "--initial-branch=csharp", seed);
    Git("-C", seed, "config", "user.name", "Test");
    Git("-C", seed, "config", "user.email", "test@example.invalid");
    Git("-C", seed, "submodule", "add", forkRemote, "godot");
    Git("-C", Path.Combine(seed, "godot"), "checkout", "--detach", oldCommit);
    File.WriteAllText(Path.Combine(seed, "Souchy.LibGodot.Version.props"),
        "<Project><PropertyGroup><SouchyGodotForkVersion>4.6.0-fork.0.1.0</SouchyGodotForkVersion></PropertyGroup></Project>");
    Git("-C", seed, "add", ".");
    Git("-C", seed, "commit", "-m", "base");
    Git("-C", seed, "remote", "add", "origin", remote);
    Git("-C", seed, "push", "origin", "csharp");
    (int ExitCode, string Output) Sync(string directory, string sha) =>
        Run("dotnet", ["run", "--file", script, "--", sha, "libgodot-4.7", "42", "4.7.0-fork.0.1.0"], directory, environment);

    var first = Path.Combine(root, "first");
    Git("clone", "--branch", "csharp", remote, first);
    var invalid = Run("dotnet", ["run", "--file", script, "--", commit, "CSHARP", "42", "4.7.0-fork.0.1.0"], first, environment);
    if (invalid.ExitCode == 0 || File.Exists(Path.Combine(root, "created.log")))
        throw new InvalidOperationException($"The destination branch was not rejected: {invalid.Output}");
    environment["MOCK_BAD_PR"] = "1";
    var result = Sync(first, commit);
    if (result.ExitCode == 0 || !result.Output.Contains("does not match the merged fork PR") || File.Exists(Path.Combine(root, "created.log")))
        throw new InvalidOperationException($"Unrelated fork PR was not rejected: {result.Output}");
    environment.Remove("MOCK_BAD_PR");
    environment["MOCK_BAD_TAG"] = "1";
    result = Sync(first, commit);
    if (result.ExitCode == 0 || !result.Output.Contains("tag does not identify") || File.Exists(Path.Combine(root, "created.log")))
        throw new InvalidOperationException($"A tag for another commit was not rejected: {result.Output}");
    environment.Remove("MOCK_BAD_TAG");
    result = Sync(first, commit);
    if (result.ExitCode != 0 || File.ReadAllLines(Path.Combine(root, "created.log")).Length != 1 ||
        Checked("git", ["-C", first, "rev-parse", "HEAD:godot"], root, environment).Trim() != commit)
        throw new InvalidOperationException($"Initial synchronization failed: {result.Output}");
    File.WriteAllText(Path.Combine(first, "human.txt"), "keep");
    Git("-C", first, "add", "human.txt");
    Git("-C", first, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "commit", "-m", "human work");
    Git("-C", first, "push", "origin", "HEAD:refs/heads/libgodot-4.7");
    var retry = Path.Combine(root, "retry");
    Git("clone", "--branch", "csharp", remote, retry);
    result = Sync(retry, commit);
    if (result.ExitCode != 0 || File.ReadAllLines(Path.Combine(root, "created.log")).Length != 1 ||
        !File.Exists(Path.Combine(retry, "human.txt")))
        throw new InvalidOperationException($"Retry did not preserve human work or reused PR incorrectly: {result.Output}");
    var stale = Path.Combine(root, "stale");
    Git("clone", "--branch", "csharp", remote, stale);
    environment["MOCK_COMMIT"] = oldCommit;
    result = Sync(stale, oldCommit);
    if (result.ExitCode == 0 || !result.Output.Contains("downgrade this upgrade branch"))
        throw new InvalidOperationException($"A stale event was not rejected: {result.Output}");
    Console.WriteLine("C# submodule synchronization tests passed.");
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
