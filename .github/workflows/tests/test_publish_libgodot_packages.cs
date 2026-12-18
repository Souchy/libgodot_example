#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Runtime.CompilerServices;

var root = Path.Combine(Path.GetTempPath(), $"libgodot-publish-test-{Guid.NewGuid():N}");
var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "publish-libgodot-packages.cs"));
Directory.CreateDirectory(root);
try
{
    var code = File.ReadAllText(source);
    File.WriteAllText(Path.Combine(root, "PackagePublisher.cs"), code[(code.IndexOf('\n') + 1)..]);
    File.WriteAllText(Path.Combine(root, "Tests.csproj"), """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
          <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><StartupObject>PublishTests</StartupObject></PropertyGroup>
        </Project>
        """);
    File.WriteAllText(Path.Combine(root, "Tests.cs"), """
        using System.IO.Compression;
        using System.Net;
        using System.Text;
        internal static class PublishTests
        {
            public static async Task Main()
            {
                var dir = Path.Combine(Path.GetTempPath(), "publish-fixture-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    var remote = Package(dir, "remote", "Existing", "same", true);
                    var same = Package(dir, "same", "Existing", "same");
                    var changed = Package(dir, "changed", "Existing", "changed");
                    var fresh = Package(dir, "new", "NewPackage", "new");
                    var duplicate = Package(dir, "duplicate", "Existing", "same", duplicateEntry: true);
                    using var handler = new MockFeed(remote);
                    using var client = new HttpClient(handler);
                    var source = new Uri("https://example.invalid/owner");
                    var pushed = new List<string>();
                    Task Push(string path) { pushed.Add(path); return Task.CompletedTask; }
                    await PackagePublisher.PublishAsync(client, source, [same, fresh], Push);
                    if (!pushed.SequenceEqual([fresh])) throw new Exception("Only the new package should be pushed.");
                    pushed.Clear();
                    try { await PackagePublisher.PublishAsync(client, source, [fresh, changed], Push); throw new Exception("Conflicting package accepted."); }
                    catch (InvalidDataException error) when (error.Message.Contains("differs from this build")) { }
                    if (pushed.Count != 0) throw new Exception("A package was pushed before all packages were checked.");
                    try { await PackagePublisher.PublishAsync(client, source, [same, same], Push); throw new Exception("Duplicate package accepted."); }
                    catch (InvalidOperationException error) when (error.Message.Contains("Duplicate package requested")) { }
                    try { await PackagePublisher.PublishAsync(client, source, [duplicate], Push); throw new Exception("Duplicate ZIP entry accepted."); }
                    catch (InvalidDataException error) when (error.Message.Contains("Duplicate package entry")) { }
                    handler.Fail = true;
                    try { await PackagePublisher.PublishAsync(client, source, [fresh], Push); throw new Exception("Feed failure accepted."); }
                    catch (HttpRequestException) { }
                    if (pushed.Count != 0) throw new Exception("A package was pushed after a failed preflight.");
                    Console.WriteLine("C# package publication tests passed.");
                }
                finally { Directory.Delete(dir, true); }
            }
            private static string Package(string dir, string filename, string id, string content, bool signed = false, bool duplicateEntry = false)
            {
                var path = Path.Combine(dir, filename + ".nupkg");
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                void Add(string name, string value)
                {
                    using var stream = zip.CreateEntry(name).Open();
                    using var writer = new StreamWriter(stream, Encoding.UTF8);
                    writer.Write(value);
                }
                Add(id + ".nuspec", $"<package><metadata><id>{id}</id><version>1.0.0</version></metadata></package>");
                Add("content.txt", content);
                if (signed) Add(".signature.p7s", "signature");
                if (duplicateEntry) Add("content.txt", content);
                return path;
            }
            private sealed class MockFeed(string remote) : HttpMessageHandler
            {
                public bool Fail { get; set; }
                protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    if (Fail) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                    var path = request.RequestUri!.AbsolutePath;
                    if (path.EndsWith("/existing/index.json"))
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"versions\":[\"1.0.0\"]}") });
                    if (path.EndsWith("/existing/1.0.0/existing.1.0.0.nupkg"))
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(remote)) });
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                }
            }
        }
        """);
    var start = new ProcessStartInfo("dotnet") { WorkingDirectory = Environment.CurrentDirectory };
    foreach (var argument in new[] { "run", "--project", Path.Combine(root, "Tests.csproj") }) start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start publication tests.");
    process.WaitForExit();
    if (process.ExitCode != 0) throw new InvalidOperationException($"Publication tests failed (exit {process.ExitCode}).");
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}
static string SourcePath([CallerFilePath] string path = "") => path;
