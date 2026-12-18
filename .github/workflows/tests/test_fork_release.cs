#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var root = Path.Combine(Path.GetTempPath(), $"libgodot-release-test-{Guid.NewGuid():N}");
var script = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "..", "..",
    "godot", ".github", "workflows", "publish_libgodot_release.cs"));
Directory.CreateDirectory(root);
var tags = new Dictionary<string, string>(StringComparer.Ordinal);
var draftExists = false;
var race = false;
var socket = new TcpListener(IPAddress.Loopback, 0);
socket.Start();
var port = ((IPEndPoint)socket.LocalEndpoint).Port;
socket.Stop();
using var listener = new HttpListener();
using var stopping = new CancellationTokenSource();
listener.Prefixes.Add($"http://127.0.0.1:{port}/");
listener.Start();
var published = Path.Combine(root, "published");
Directory.CreateDirectory(published);
var server = Task.Run(async () =>
{
    try
    {
        while (true)
        {
            var context = await listener.GetContextAsync();
            var request = context.Request;
            JsonNode? response = null;
            if (request.Headers["Authorization"] != "Bearer fixture-token")
                context.Response.StatusCode = 401;
            else if (request.HttpMethod == "POST" && request.Url!.AbsolutePath.EndsWith("/git/refs"))
            {
                using var body = await JsonDocument.ParseAsync(request.InputStream);
                var name = body.RootElement.GetProperty("ref").GetString()!["refs/tags/".Length..];
                var sha = body.RootElement.GetProperty("sha").GetString()!;
                if (race) context.Response.StatusCode = 422;
                else
                {
                    tags.Add(name, sha);
                    response = Ref(sha);
                    context.Response.StatusCode = 201;
                }
            }
            else if (request.Url!.AbsolutePath.Contains("/git/ref/tags/"))
            {
                var tag = request.Url.AbsolutePath.Split("/git/ref/tags/")[1];
                if (tags.TryGetValue(tag, out var sha)) response = Ref(sha);
                else context.Response.StatusCode = 404;
            }
            else if (request.Url.AbsolutePath.EndsWith("/releases"))
            {
                var marker = Path.Combine(published, "tag.txt");
                response = File.Exists(marker) ? new JsonArray(new JsonObject { ["tag_name"] = File.ReadAllText(marker) }) :
                    draftExists ? new JsonArray(new JsonObject { ["tag_name"] = "4.6.0-fork.0.1.0", ["draft"] = true }) :
                    new JsonArray();
            }
            else context.Response.StatusCode = 404;
            var bytes = Encoding.UTF8.GetBytes(response?.ToJsonString() ?? "");
            context.Response.ContentType = "application/json";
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
    var fake = Path.Combine(root, "fake");
    Directory.CreateDirectory(fake);
    File.WriteAllText(Path.Combine(fake, "Fake.csproj"),
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>");
    File.WriteAllText(Path.Combine(fake, "Program.cs"), """
        var published = Environment.GetEnvironmentVariable("MOCK_PUBLISHED")!;
        if (args.Length < 3 || args[0] != "release") return 1;
        if (args[1] == "create")
        {
            File.AppendAllText(Path.Combine(published, "created.log"), "created\n");
            File.Copy(args[3], Path.Combine(published, "libgodot-windows-x64.zip"));
            File.Copy(args[4], Path.Combine(published, "manifest.json"));
            File.WriteAllText(Path.Combine(published, "tag.txt"), args[2]);
            File.WriteAllText(Path.Combine(published, "title.txt"), args[Array.IndexOf(args, "--title") + 1]);
            return 0;
        }
        if (args[1] == "download")
        {
            var destination = args[Array.IndexOf(args, "--dir") + 1];
            File.Copy(Path.Combine(published, "manifest.json"), Path.Combine(destination, "manifest.json"));
            File.Copy(Path.Combine(published, "libgodot-windows-x64.zip"), Path.Combine(destination, "libgodot-windows-x64.zip"));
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
        ["MOCK_PUBLISHED"] = published, ["RUNNER_TEMP"] = root,
        ["GITHUB_REPOSITORY"] = "example/fork", ["GITHUB_API_URL"] = $"http://127.0.0.1:{port}",
        ["GH_TOKEN"] = "fixture-token"
    };
    var commit = new string('a', 40);
    var artifact = Path.Combine(root, "artifact");
    Directory.CreateDirectory(artifact);
    var archive = Path.Combine(artifact, "libgodot-windows-x64.zip");
    var manifestPath = Path.Combine(artifact, "manifest.json");
    File.WriteAllText(archive, "first build");
    var manifest = new JsonObject
    {
        ["schemaVersion"] = 1, ["godotCommit"] = commit, ["upstreamVersion"] = "4.6.0", ["upstreamCommit"] = new string('c', 40),
        ["forkVersion"] = "0.1.0", ["packageVersion"] = "4.6.0-fork.0.1.0",
        ["platform"] = "windows-x64", ["configuration"] = "editor-mono-speed",
        ["archive"] = "libgodot-windows-x64.zip", ["sha256"] = Hash(archive)
    };
    void Save() => File.WriteAllText(manifestPath, manifest.ToJsonString());
    (int ExitCode, string Output) Publish() => Run("dotnet", ["run", "--file", script, "--", artifact, commit], root, environment);
    Save();
    draftExists = true;
    var result = Publish();
    if (result.ExitCode == 0 || !result.Output.Contains("release for 4.6.0-fork.0.1.0 already exists") || tags.Count != 0)
        throw new InvalidOperationException($"Existing draft release was not rejected: {result.Output}");
    draftExists = false;
    result = Publish();
    if (result.ExitCode != 0 || !File.Exists(Path.Combine(published, "created.log")) ||
        tags.Count != 1 || tags["4.6.0-fork.0.1.0"] != commit ||
        File.ReadAllText(Path.Combine(published, "title.txt")) != "LibGodot 4.6.0-fork.0.1.0")
        throw new InvalidOperationException($"Initial publication failed: {result.Output}");
    result = Publish();
    if (result.ExitCode == 0 || !result.Output.Contains("already exists") ||
        File.ReadAllLines(Path.Combine(published, "created.log")).Length != 1)
        throw new InvalidOperationException($"Existing release was not rejected: {result.Output}");
    File.Delete(Path.Combine(published, "tag.txt"));
    result = Publish();
    if (result.ExitCode == 0 || !result.Output.Contains("Tag 4.6.0-fork.0.1.0 already exists"))
        throw new InvalidOperationException($"Existing version tag was not rejected: {result.Output}");
    tags.Clear();
    race = true;
    result = Publish();
    if (result.ExitCode == 0 || File.ReadAllLines(Path.Combine(published, "created.log")).Length != 1)
        throw new InvalidOperationException($"A concurrent tag claim did not stop publication: {result.Output}");
    Console.WriteLine("C# fork release tests passed.");
}
finally
{
    stopping.Cancel();
    listener.Stop();
    await server;
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}
static JsonObject Ref(string sha) => new() { ["object"] = new JsonObject { ["type"] = "commit", ["sha"] = sha } };
static string SourcePath([CallerFilePath] string path = "") => path;
static string Hash(string path)
{
    using var stream = File.OpenRead(path);
    return Convert.ToHexStringLower(SHA256.HashData(stream));
}
static void Checked(string executable, string[] arguments, string directory)
{
    var result = Run(executable, arguments, directory);
    if (result.ExitCode != 0) throw new InvalidOperationException(result.Output);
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
