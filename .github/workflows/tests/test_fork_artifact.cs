#:property TargetFramework=net10.0
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var root = Path.Combine(Path.GetTempPath(), $"libgodot-artifact-test-{Guid.NewGuid():N}");
var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "..", "..",
    "godot", ".github", "workflows", "build_libgodot_artifact.cs"));
Directory.CreateDirectory(root);
var takenTag = false;
var takenRelease = false;
var socket = new TcpListener(IPAddress.Loopback, 0);
socket.Start();
var port = ((IPEndPoint)socket.LocalEndpoint).Port;
socket.Stop();
using var listener = new HttpListener();
using var stopping = new CancellationTokenSource();
listener.Prefixes.Add($"http://127.0.0.1:{port}/");
listener.Start();
var server = Task.Run(async () =>
{
    try
    {
        while (true)
        {
            var context = await listener.GetContextAsync();
            var request = context.Request;
            string response;
            if (request.Headers["Authorization"] != "Bearer fixture-token")
            {
                context.Response.StatusCode = 401;
                response = "";
            }
            else if (request.Url!.AbsolutePath.Contains("/git/ref/tags/"))
            {
                context.Response.StatusCode = takenTag ? 200 : 404;
                response = takenTag ? "{}" : "";
            }
            else if (request.Url.AbsolutePath.EndsWith("/releases"))
                response = takenRelease ? "[{\"tag_name\":\"4.6.0-fork.0.1.0\",\"draft\":true}]" : "[]";
            else
            {
                context.Response.StatusCode = 404;
                response = "";
            }
            var bytes = Encoding.UTF8.GetBytes(response);
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
    }
    catch (HttpListenerException) when (stopping.IsCancellationRequested) { }
    catch (ObjectDisposedException) when (stopping.IsCancellationRequested) { }
});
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
        var program = Path.GetFileNameWithoutExtension(Environment.ProcessPath!);
        File.AppendAllText(Environment.GetEnvironmentVariable("MOCK_COMMANDS")!, program + " " + string.Join(" ", args) + Environment.NewLine);
        if (program == "python" && args.Length > 0 && args[0] == "-c") Console.WriteLine("4.6.0\n4.6-stable");
        """);
    Checked("dotnet", ["build", Path.Combine(fake, "Fake.csproj"), "--nologo", "--verbosity", "quiet"], root);
    var tools = Path.Combine(fake, "bin", "Debug", "net10.0");
    File.Copy(Path.Combine(tools, "Fake.exe"), Path.Combine(tools, "scons.exe"));
    File.Copy(Path.Combine(tools, "Fake.exe"), Path.Combine(tools, "python.exe"));
    var fork = Path.Combine(root, "fork");
    var local = Path.Combine(root, "local");
    var environment = new Dictionary<string, string>
    {
        ["PATH"] = tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
        ["LOCALAPPDATA"] = local,
        ["GODOT_ANGLE_LIBS"] = tools,
        ["MOCK_COMMANDS"] = Path.Combine(root, "commands.log"),
        ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_CONFIG_GLOBAL"] = Path.Combine(root, "gitconfig"),
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GITHUB_REPOSITORY"] = "example/fork",
        ["GITHUB_API_URL"] = $"http://127.0.0.1:{port}",
        ["GH_TOKEN"] = "fixture-token"
    };
    void Git(params string[] args) => Checked("git", args, root, environment);
    Git("init", "--initial-branch=libgodot", fork);
    Git("-C", fork, "config", "user.name", "Test");
    Git("-C", fork, "config", "user.email", "test@example.invalid");
    var workflows = Path.Combine(fork, ".github", "workflows");
    Directory.CreateDirectory(workflows);
    File.Copy(source, Path.Combine(workflows, "build_libgodot_artifact.cs"));
    File.WriteAllText(Path.Combine(fork, "libgodot-version.txt"), "0.1.0\n");
    File.WriteAllText(Path.Combine(fork, ".gitignore"), "/bin/\n");
    Git("-C", fork, "add", ".");
    Git("-C", fork, "commit", "-m", "fixture");
    var upstreamCommit = Checked("git", ["-C", fork, "rev-parse", "HEAD"], root, environment).Trim();
    Git("-C", fork, "tag", "-a", "4.6-stable", "-m", "fixture release");
    var upstream = Path.Combine(root, "upstream.git");
    Git("init", "--bare", upstream);
    Git("-C", fork, "remote", "add", "upstream", upstream);
    Git("-C", fork, "push", "upstream", "libgodot", "--tags");
    File.WriteAllText(Path.Combine(fork, ".github", "libgodot-upstream.txt"), upstreamCommit + "\n");
    Git("-C", fork, "add", ".github/libgodot-upstream.txt");
    Git("-C", fork, "commit", "-m", "record upstream");
    var commit = Checked("git", ["-C", fork, "rev-parse", "HEAD"], root, environment).Trim();
    var bin = Path.Combine(fork, "bin");
    Directory.CreateDirectory(bin);
    foreach (var file in Directory.GetFiles(tools))
        File.Copy(file, Path.Combine(bin, Path.GetFileName(file)));
    File.Copy(Path.Combine(tools, "Fake.exe"), Path.Combine(bin, "godot.windows.editor.x86_64.executable.mono.exe"));
    string[] files =
    [
        @"godot.windows.editor.x86_64.shared_library.dll", @"godot.windows.editor.x86_64.shared_library.pdb",
        @"D3D12Core.dll", @"d3d12SDKLayers.dll", @"GodotSharp\Api\Debug\GodotSharp.dll",
        @"GodotSharp\Api\Debug\GodotSharp.xml", @"GodotSharp\Api\Debug\GodotSharpEditor.dll",
        @"GodotSharp\Api\Debug\GodotSharpEditor.xml", @"GodotSharp\Api\Debug\GodotPlugins.runtimeconfig.json",
        @"GodotSharp\Api\Debug\GodotPlugins.deps.json", @"GodotSharp\Api\Release\GodotSharp.dll",
        @"GodotSharp\Api\Release\GodotPlugins.runtimeconfig.json", @"GodotSharp\Api\Release\GodotPlugins.deps.json",
        @"GodotSharp\Tools\nupkgs\Godot.NET.Sdk.4.6.0.nupkg", @"GodotSharp\Tools\nupkgs\Godot.SourceGenerators.4.6.0.nupkg",
        @"packages\excluded.txt"
    ];
    foreach (var file in files)
    {
        var path = Path.Combine(bin, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "fixture");
    }
    var agility = Path.Combine(local, "Godot", "build_deps", "agility_sdk");
    Directory.CreateDirectory(agility);
    foreach (var name in new[] { "LICENSE.txt", "LICENSE-CODE.txt", "distributable files.txt" })
        File.WriteAllText(Path.Combine(agility, name), "notice");
    (int ExitCode, string Output) Build(string directory) => Run("dotnet",
        ["run", "--file", Path.Combine(workflows, "build_libgodot_artifact.cs"), "--", Path.Combine(root, directory)], root, environment);
    var result = Build("artifact");
    if (result.ExitCode != 0) throw new InvalidOperationException($"Artifact build failed: {result.Output}");
    using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "artifact", "manifest.json"))))
    {
        var archive = Path.Combine(root, "artifact", manifest.RootElement.GetProperty("archive").GetString()!);
        using var stream = File.OpenRead(archive);
        if (manifest.RootElement.GetProperty("godotCommit").GetString() != commit ||
            manifest.RootElement.GetProperty("upstreamCommit").GetString() != upstreamCommit ||
            manifest.RootElement.GetProperty("packageVersion").GetString() != "4.6.0-fork.0.1.0" ||
            manifest.RootElement.GetProperty("sha256").GetString() != Convert.ToHexStringLower(SHA256.HashData(stream)))
            throw new InvalidOperationException("Artifact metadata does not match the built files.");
        using var zip = ZipFile.OpenRead(archive);
        var names = zip.Entries.Select(entry => entry.FullName).ToArray();
        if (!names.Contains("bin/godot.windows.editor.x86_64.shared_library.dll") ||
            !names.Contains("agility_sdk/LICENSE.txt") || names.Contains("bin/packages/excluded.txt"))
            throw new InvalidOperationException("Archive contents are incorrect.");
    }
    var importer = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "import-godot-artifact.cs"));
    var imported = Run("dotnet", ["run", "--file", importer, "--", Path.Combine(root, "artifact"),
        commit, "4.6.0-fork.0.1.0", Path.Combine(root, "extracted")], root, environment);
    if (imported.ExitCode != 0)
        throw new InvalidOperationException($"The generated artifact could not be imported: {imported.Output}");
    foreach (var (file, message) in new[]
    {
        (@"GodotSharp\Tools\nupkgs\Godot.NET.Sdk.4.6.0.nupkg", "Godot.NET.Sdk NuGet package is missing"),
        ("godot.windows.editor.x86_64.shared_library.pdb", "native shared-library symbols are missing")
    })
    {
        var path = Path.Combine(bin, file);
        File.Delete(path);
        result = Build(Guid.NewGuid().ToString("N"));
        if (result.ExitCode == 0 || !result.Output.Contains(message))
            throw new InvalidOperationException($"Missing output was not rejected: {result.Output}");
        File.WriteAllText(path, "fixture");
    }
    File.Delete(Path.Combine(root, "commands.log"));
    takenTag = true;
    result = Build("taken-tag");
    if (result.ExitCode == 0 || !result.Output.Contains("already exists") ||
        File.ReadAllLines(Path.Combine(root, "commands.log")).Any(line => line.StartsWith("scons ")))
        throw new InvalidOperationException($"Existing tag did not stop the build: {result.Output}");
    takenTag = false;
    takenRelease = true;
    result = Build("taken-release");
    if (result.ExitCode == 0 || !result.Output.Contains("already exists") ||
        File.ReadAllLines(Path.Combine(root, "commands.log")).Any(line => line.StartsWith("scons ")))
        throw new InvalidOperationException($"Existing draft release did not stop the build: {result.Output}");
    takenRelease = false;
    Git("-C", fork, "push", "upstream", "HEAD:refs/heads/untagged");
    File.WriteAllText(Path.Combine(fork, ".github", "libgodot-upstream.txt"), commit + "\n");
    Git("-C", fork, "add", ".github/libgodot-upstream.txt");
    Git("-C", fork, "commit", "-m", "record untagged upstream");
    result = Build("untagged");
    if (result.ExitCode != 0) throw new InvalidOperationException($"Untagged build failed: {result.Output}");
    using (var untagged = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "untagged", "manifest.json"))))
        if (untagged.RootElement.GetProperty("packageVersion").GetString() != $"4.6.0-commit.{commit[..12]}-fork.0.1.0")
            throw new InvalidOperationException("The untagged upstream commit was not included in the version.");
    File.WriteAllText(Path.Combine(fork, "libgodot-version.txt"), "0.2.0\n");
    result = Build("dirty");
    if (result.ExitCode == 0 || !result.Output.Contains("checkout must be clean") || Directory.Exists(Path.Combine(root, "dirty")))
        throw new InvalidOperationException($"Dirty checkout was not rejected: {result.Output}");
    Console.WriteLine("C# fork artifact tests passed.");
}
finally
{
    stopping.Cancel();
    listener.Stop();
    server.GetAwaiter().GetResult();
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
