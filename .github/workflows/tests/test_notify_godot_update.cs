#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var script = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "..", "..",
    "godot", ".github", "workflows", "notify_libgodot_update.cs"));
var commit = new string('a', 40);
const string version = "4.6.0-fork.0.1.0";
var candidate = new JsonObject
{
    ["number"] = 42, ["merged_at"] = "2026-01-01T00:00:00Z", ["merge_commit_sha"] = commit,
    ["base"] = new JsonObject { ["ref"] = "libgodot", ["repo"] = new JsonObject { ["full_name"] = "Souchy/godot" } },
    ["head"] = new JsonObject { ["ref"] = "libgodot-4.7", ["repo"] = new JsonObject { ["full_name"] = "Souchy/godot" } }
};
var dispatches = new List<(string? Authorization, string Body)>();
var candidates = new JsonArray(candidate);
var paginate = false;
var draft = false;
var wrongTag = false;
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
            if (request.HttpMethod == "POST")
            {
                using var reader = new StreamReader(request.InputStream);
                dispatches.Add((request.Headers["Authorization"], await reader.ReadToEndAsync()));
                context.Response.StatusCode = 204;
                response = "";
            }
            else if (request.Headers["Authorization"] != "Bearer fixture-read")
            {
                context.Response.StatusCode = 401;
                response = "";
            }
            else if (request.Url!.AbsolutePath.Contains("/releases/tags/"))
                response = new JsonObject { ["draft"] = draft, ["tag_name"] = version }.ToJsonString();
            else if (request.Url.AbsolutePath.Contains("/git/ref/tags/"))
                response = new JsonObject { ["object"] = new JsonObject { ["type"] = "commit", ["sha"] = wrongTag ? new string('b', 40) : commit } }.ToJsonString();
            else if (request.Url.AbsolutePath.EndsWith("/pulls/42"))
                response = candidate.ToJsonString();
            else if (request.Url.AbsolutePath.EndsWith("/pulls"))
            {
                if (paginate && request.QueryString["page"] == "1")
                {
                    var batch = new JsonArray();
                    for (var i = 0; i < 100; i++)
                    {
                        var other = candidate.DeepClone();
                        other["merge_commit_sha"] = new string('b', 40);
                        batch.Add(other);
                    }
                    response = batch.ToJsonString();
                }
                else response = candidates.ToJsonString();
            }
            else
            {
                context.Response.StatusCode = 404;
                response = "";
            }
            var bytes = Encoding.UTF8.GetBytes(response);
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
    var environment = new Dictionary<string, string>
    {
        ["GITHUB_API_URL"] = $"http://127.0.0.1:{port}",
        ["GITHUB_REPOSITORY"] = "Souchy/godot",
        ["GH_TOKEN"] = "fixture-read",
        ["LIBGODOT_SYNC_SUBMODULE"] = "fixture-write"
    };
    async Task<(int ExitCode, string Output)> Notify(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Environment.CurrentDirectory, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "run", "--file", script, "--", commit, version }.Concat(args)) start.ArgumentList.Add(arg);
        foreach (var (key, value) in environment) start.Environment[key] = value;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start notification script.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }
    var result = await Notify();
    if (result.ExitCode != 0 || dispatches.Count != 1 || dispatches[0].Authorization != "Bearer fixture-write")
        throw new InvalidOperationException($"Valid notification failed: {result.Output}");
    using (var body = JsonDocument.Parse(dispatches[0].Body))
    {
        var payload = body.RootElement.GetProperty("client_payload");
        if (body.RootElement.GetProperty("event_type").GetString() != "libgodot-fork-release" ||
            payload.GetProperty("branch").GetString() != "libgodot-4.7" ||
            payload.GetProperty("package_version").GetString() != version ||
            payload.GetProperty("commit").GetString() != commit || payload.GetProperty("pull_request").GetInt32() != 42)
            throw new InvalidOperationException("Notification did not contain verified PR metadata.");
    }
    candidate["merge_commit_sha"] = new string('b', 40);
    result = await Notify("42");
    if (result.ExitCode == 0 || !result.Output.Contains("Expected one merged fork PR") || dispatches.Count != 1)
        throw new InvalidOperationException("Unrelated PR was not rejected before dispatch.");
    candidate["merge_commit_sha"] = commit;
    candidates.Add(candidate.DeepClone());
    result = await Notify();
    if (result.ExitCode == 0 || !result.Output.Contains("Expected one merged fork PR") || dispatches.Count != 1)
        throw new InvalidOperationException("Ambiguous PR association was not rejected before dispatch.");
    candidates.RemoveAt(1);
    draft = true;
    result = await Notify();
    if (result.ExitCode == 0 || !result.Output.Contains("not published") || dispatches.Count != 1)
        throw new InvalidOperationException("Draft release was not rejected before dispatch.");
    draft = false;
    wrongTag = true;
    result = await Notify("42");
    if (result.ExitCode == 0 || !result.Output.Contains("tag does not identify") || dispatches.Count != 1)
        throw new InvalidOperationException("A tag for another commit was not rejected.");
    wrongTag = false;
    candidate["head"]!["ref"] = "CSHARP";
    result = await Notify("42");
    if (result.ExitCode == 0 || !result.Output.Contains("invalid source branch") || dispatches.Count != 1)
        throw new InvalidOperationException("The destination branch was not rejected before dispatch.");
    candidate["head"]!["ref"] = "libgodot-4.7";
    paginate = true;
    result = await Notify();
    if (result.ExitCode != 0 || dispatches.Count != 2)
        throw new InvalidOperationException($"Paginated PR association failed: {result.Output}");
    Console.WriteLine("C# fork notification tests passed.");
}
finally
{
    stopping.Cancel();
    listener.Stop();
    await server;
}

static string SourcePath([CallerFilePath] string path = "") => path;
