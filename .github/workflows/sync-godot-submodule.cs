#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

if (args.Length != 4 || !int.TryParse(args[2], out var pullRequest) || pullRequest <= 0 ||
    !Regex.IsMatch(args[0], "^[0-9a-f]{40}$") || string.IsNullOrEmpty(args[1]) ||
    args[1].StartsWith('-') || args[1].Equals("csharp", StringComparison.OrdinalIgnoreCase) ||
    !Regex.IsMatch(args[3], @"^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?-fork\.[0-9]+\.[0-9]+\.[0-9]+$") ||
    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GH_TOKEN")))
    throw new ArgumentException("The event must provide a full commit SHA, source branch, PR number, package version and GitHub token.");
var (commit, branch) = (args[0], args[1]);
var packageVersion = args[3];
if (Run("git", ["check-ref-format", "--branch", branch]).ExitCode != 0)
    throw new ArgumentException("Invalid source branch.");
if (Git(["status", "--porcelain=v1", "--untracked-files=normal"]).Length != 0)
    throw new InvalidOperationException("The checkout must be clean before synchronizing.");

var forkPr = GhJson(["api", $"repos/Souchy/godot/pulls/{pullRequest}"]);
if (string.IsNullOrEmpty(StringValue(forkPr, "merged_at")) ||
    StringValue(forkPr, "merge_commit_sha") != commit || StringValue(forkPr, "base", "ref") != "libgodot" ||
    !string.Equals(StringValue(forkPr, "base", "repo", "full_name"), "Souchy/godot", StringComparison.OrdinalIgnoreCase) ||
    !string.Equals(StringValue(forkPr, "head", "repo", "full_name"), "Souchy/godot", StringComparison.OrdinalIgnoreCase) ||
    StringValue(forkPr, "head", "ref") != branch)
    throw new InvalidOperationException("The event does not match the merged fork PR.");
var release = GhJson(["api", $"repos/Souchy/godot/releases/tags/{packageVersion}"]);
if (release.GetProperty("draft").GetBoolean() || StringValue(release, "tag_name") != packageVersion)
    throw new InvalidOperationException("The fork release is not published.");
var reference = GhJson(["api", $"repos/Souchy/godot/git/ref/tags/{packageVersion}"]);
if (StringValue(reference, "object", "type") != "commit" || StringValue(reference, "object", "sha") != commit)
    throw new InvalidOperationException("The release tag does not identify the expected fork commit.");
var temp = Path.Combine(Path.GetTempPath(), $"libgodot-sync-{Guid.NewGuid():N}");
Directory.CreateDirectory(temp);
try
{
    var download = Run("gh", ["release", "download", packageVersion, "--repo", "Souchy/godot",
        "--dir", temp, "--pattern", "manifest.json"]);
    if (download.ExitCode != 0) throw new InvalidOperationException("Unable to download the fork release manifest.");
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp, "manifest.json")));
    var manifest = document.RootElement;
    var hash = StringValue(manifest, "sha256") ?? "";
    if (manifest.GetProperty("schemaVersion").GetInt32() != 1 || StringValue(manifest, "godotCommit") != commit ||
        StringValue(manifest, "platform") != "windows-x64" || StringValue(manifest, "configuration") != "editor-mono-speed" ||
        StringValue(manifest, "archive") != "libgodot-windows-x64.zip" || !Regex.IsMatch(hash, "^[0-9a-f]{64}$") ||
        StringValue(manifest, "packageVersion") != packageVersion ||
        packageVersion != $"{StringValue(manifest, "upstreamVersion")}-fork.{StringValue(manifest, "forkVersion")}" ||
        !Regex.IsMatch(packageVersion, @"^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?-fork\.[0-9]+\.[0-9]+\.[0-9]+$"))
        throw new InvalidDataException("The fork release manifest is invalid.");
}
finally { Directory.Delete(temp, recursive: true); }

Git(["fetch", "--no-tags", "origin", "+refs/heads/csharp:refs/remotes/origin/csharp"]);
var existingPrs = GhJson(["pr", "list", "--repo", "Souchy/libgodot_example", "--base", "csharp",
    "--head", branch, "--state", "open", "--json", "number,headRefName"]).EnumerateArray().ToArray();
if (existingPrs.Length > 1) throw new InvalidOperationException("Multiple matching PRs require manual inspection.");
var exists = Git(["ls-remote", "--heads", "origin", $"refs/heads/{branch}"]).Length > 0;
if (exists)
{
    Git(["fetch", "--no-tags", "origin", $"+refs/heads/{branch}:refs/remotes/origin/{branch}"]);
    Git(["switch", "-c", branch, "--track", $"origin/{branch}"]);
    if (existingPrs.Length == 0 &&
        !Regex.IsMatch(string.Join("\n", Git(["log", "--format=%B", "origin/csharp..HEAD"])),
            $@"(?m)^LibGodot-Fork-PR: {pullRequest}\s*$"))
        throw new InvalidOperationException("The existing branch has no matching open PR or prior sync commit; refusing to overwrite it.");
}
else Git(["switch", "-c", branch, "origin/csharp"]);

var basePin = Single(Git(["rev-parse", "origin/csharp:godot"]));
var oldPin = Single(Git(["rev-parse", "HEAD:godot"]));
Git(["submodule", "update", "--init", "godot"]);
Git(["-C", "godot", "fetch", "origin", "libgodot"]);
AssertAncestor(commit, "FETCH_HEAD", "The release commit is not on the fork libgodot branch.");
AssertAncestor(basePin, commit, "The event would downgrade the csharp branch fork pin.");
AssertAncestor(oldPin, commit, "The event would downgrade this upgrade branch fork pin.");

var path = Path.GetFullPath("Souchy.LibGodot.Version.props");
var text = File.ReadAllText(path);
const string pattern = "<SouchyGodotForkVersion>([^<]+)</SouchyGodotForkVersion>";
var current = Regex.Matches(text, pattern);
var baseFile = string.Join("\n", Git(["show", "origin/csharp:Souchy.LibGodot.Version.props"]));
var baseVersion = Regex.Matches(baseFile, pattern);
if (current.Count != 1 || baseVersion.Count != 1)
    throw new InvalidDataException("Unable to identify a unique Godot fork package version.");
if (current[0].Groups[1].Value != baseVersion[0].Groups[1].Value && current[0].Groups[1].Value != packageVersion)
{
    var versionCommit = Single(Git(["log", "-1", "--format=%H", "HEAD", "--", "Souchy.LibGodot.Version.props"]));
    var versionPin = Single(Git(["rev-parse", $"{versionCommit}:godot"]));
    var versionMessage = string.Join("\n", Git(["log", "-1", "--format=%B", versionCommit]));
    if (versionPin != oldPin || !Regex.IsMatch(versionMessage, @"(?m)^LibGodot-Fork-PR: [1-9][0-9]*\s*$"))
        throw new InvalidOperationException("The upgrade branch has a manually changed fork package version; update it manually.");
}
var updated = Regex.Replace(text, pattern, $"<SouchyGodotForkVersion>{packageVersion}</SouchyGodotForkVersion>");
Git(["-C", "godot", "checkout", "--detach", commit]);
if (updated != text) File.WriteAllText(path, updated, new UTF8Encoding(false));
Git(["add", "--", "godot", "Souchy.LibGodot.Version.props"]);
var diff = Run("git", ["diff", "--cached", "--quiet", "--exit-code"]);
if (diff.ExitCode == 1)
    Git(["-c", "user.name=github-actions[bot]", "-c", "user.email=41898282+github-actions[bot]@users.noreply.github.com",
        "commit", "-m", $"Update Godot to {commit}", "-m", $"LibGodot-Fork-PR: {pullRequest}"]);
else if (diff.ExitCode != 0) throw new InvalidOperationException("Unable to inspect staged changes.");
Git(["push", "--set-upstream", "origin", $"HEAD:refs/heads/{branch}"]);
if (existingPrs.Length == 0)
{
    var created = Run("gh", ["pr", "create", "--repo", "Souchy/libgodot_example", "--base", "csharp", "--head", branch,
        "--title", $"Update Godot from fork PR #{pullRequest}",
        "--body", $"Updates the Godot submodule to fork commit {commit}. Verify compatibility and package versions before merging."]);
    if (created.ExitCode != 0) throw new InvalidOperationException("Unable to create the PR; rerun the notification to retry.");
}
else Console.WriteLine($"Updated existing PR #{existingPrs[0].GetProperty("number").GetInt32()}.");

static string? StringValue(JsonElement element, params string[] path)
{
    foreach (var name in path)
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element)) return null;
    return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
}
static string Single(string[] lines) => lines.Length == 1 ? lines[0] : throw new InvalidDataException("Expected one Git result.");
static void AssertAncestor(string older, string newer, string message)
{
    var result = Run("git", ["-C", "godot", "merge-base", "--is-ancestor", older, newer]);
    if (result.ExitCode == 1) throw new InvalidOperationException(message);
    if (result.ExitCode != 0) throw new InvalidOperationException("Unable to verify fork commit ancestry.");
}
static string[] Git(string[] arguments)
{
    var result = Run("git", arguments);
    return result.ExitCode == 0 ? result.Lines :
        throw new InvalidOperationException($"git {string.Join(" ", arguments)} failed ({result.ExitCode}).");
}
static JsonElement GhJson(string[] arguments)
{
    var result = Run("gh", arguments);
    if (result.ExitCode != 0) throw new InvalidOperationException($"gh {string.Join(" ", arguments)} failed ({result.ExitCode}).");
    using var document = JsonDocument.Parse(string.Join("\n", result.Lines));
    return document.RootElement.Clone();
}
static (int ExitCode, string[] Lines) Run(string executable, string[] arguments)
{
    var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException($"Unable to start {executable}.");
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
}
