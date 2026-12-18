#:property TargetFramework=net10.0
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class PublicationCli
{
    public static async Task Main(string[] args)
    {
        var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        var actor = Environment.GetEnvironmentVariable("GITHUB_ACTOR");
        var owner = Environment.GetEnvironmentVariable("GITHUB_REPOSITORY_OWNER") ?? "";
        if (args.Length == 0 || string.IsNullOrEmpty(token) || string.IsNullOrEmpty(actor) ||
            !Regex.IsMatch(owner, "^[A-Za-z0-9-]+$"))
            throw new ArgumentException("Package paths, GITHUB_TOKEN, GITHUB_ACTOR and a valid GITHUB_REPOSITORY_OWNER are required.");
        var source = new Uri($"https://nuget.pkg.github.com/{owner}");
        using var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LibGodot-package-publisher");
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{actor}:{token}"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        await PackagePublisher.PublishAsync(client, source, args, async path =>
        {
            var start = new ProcessStartInfo("dotnet");
            foreach (var argument in new[] { "nuget", "push", path, "--source", $"{source}/index.json", "--api-key", token })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start dotnet.");
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Failed to publish {path} (exit {process.ExitCode}).");
        });
    }
}

internal static class PackagePublisher
{
    internal static async Task PublishAsync(HttpClient client, Uri source, IReadOnlyList<string> paths, Func<string, Task> push)
    {
        var pending = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var temp = Path.Combine(Path.GetTempPath(), $"libgodot-packages-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var path in paths)
            {
                var package = ReadPackage(path);
                var id = package.Id.ToLowerInvariant();
                var version = package.Version.ToLowerInvariant();
                var key = $"{id}/{version}";
                if (!seen.Add(key)) throw new InvalidOperationException($"Duplicate package requested: {key}");
                using var versionsResponse = await client.GetAsync($"{source}/download/{id}/index.json");
                var exists = false;
                if (versionsResponse.StatusCode != HttpStatusCode.NotFound)
                {
                    versionsResponse.EnsureSuccessStatusCode();
                    using var versions = JsonDocument.Parse(await versionsResponse.Content.ReadAsStreamAsync());
                    exists = versions.RootElement.GetProperty("versions").EnumerateArray()
                        .Any(item => string.Equals(item.GetString(), version, StringComparison.OrdinalIgnoreCase));
                }
                if (!exists)
                {
                    pending.Add(path);
                    continue;
                }
                var existingPath = Path.Combine(temp, $"{id}.{version}.nupkg");
                using (var response = await client.GetAsync($"{source}/download/{id}/{version}/{id}.{version}.nupkg",
                    HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    await using var target = File.Create(existingPath);
                    await response.Content.CopyToAsync(target);
                }
                var existing = ReadPackage(existingPath);
                if (!string.Equals(existing.Id, id, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(existing.Version, version, StringComparison.OrdinalIgnoreCase) ||
                    existing.Files.Count != package.Files.Count ||
                    package.Files.Any(pair => !existing.Files.TryGetValue(pair.Key, out var hash) || hash != pair.Value))
                    throw new InvalidDataException($"Published package {key} differs from this build; increment its version.");
                Console.WriteLine($"Published package {key} matches; leaving it unchanged.");
            }
            foreach (var path in pending) await push(path);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    private static Package ReadPackage(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? id = null;
        string? version = null;
        var hasNuspec = false;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.Equals(".signature.p7s", StringComparison.OrdinalIgnoreCase))
                continue;
            using (var stream = entry.Open())
                if (!files.TryAdd(entry.FullName, Convert.ToBase64String(SHA256.HashData(stream))))
                    throw new InvalidDataException($"Duplicate package entry: {entry.FullName}");
            if (Regex.IsMatch(entry.FullName, @"^[^/\\]+\.nuspec$", RegexOptions.IgnoreCase))
            {
                if (hasNuspec) throw new InvalidDataException("Package contains multiple nuspec files.");
                hasNuspec = true;
                using var stream = entry.Open();
                var metadata = XDocument.Load(stream).Root?.Elements().SingleOrDefault(e => e.Name.LocalName == "metadata");
                id = metadata?.Elements().SingleOrDefault(e => e.Name.LocalName == "id")?.Value;
                version = metadata?.Elements().SingleOrDefault(e => e.Name.LocalName == "version")?.Value;
            }
        }
        if (id is null || version is null || !Regex.IsMatch(id, "^[A-Za-z0-9_.-]+$") ||
            !Regex.IsMatch(version, @"^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?$"))
            throw new InvalidDataException($"Package has an invalid or missing identity: {path}");
        return new Package(id, version, files);
    }

    private sealed record Package(string Id, string Version, Dictionary<string, string> Files);
}
