#:property TargetFramework=net10.0
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

var godot = Path.Combine(Path.GetDirectoryName(SourcePath())!, "godot");
try
{
    string? target = null;
    string? branch = null;
    var resume = false;
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--target" when i + 1 < args.Length && target is null:
                target = args[++i];
                break;
            case "--branch" when i + 1 < args.Length && branch is null:
                branch = args[++i];
                break;
            case "--resume" when !resume:
                resume = true;
                break;
            default:
                throw new ArgumentException("Usage: upgrade-godot.cs --target <tag-or-commit> [--branch <name>] [--resume]");
        }
    }
    if (string.IsNullOrWhiteSpace(target))
        throw new ArgumentException("Usage: upgrade-godot.cs --target <tag-or-commit> [--branch <name>] [--resume]");
    if (!Path.Exists(Path.Combine(godot, ".git")))
        throw new InvalidOperationException("Initialize the Godot submodule before running this script.");

    branch ??= "libgodot-" + Regex.Replace(target, "[^a-zA-Z0-9._-]", "-");
    if (string.Equals(branch, "libgodot", StringComparison.OrdinalIgnoreCase) || branch.StartsWith('-'))
        throw new InvalidOperationException("Choose an upgrade branch other than libgodot.");
    Git(["check-ref-format", "--branch", branch]);
    if (Git(["status", "--porcelain=v1", "--untracked-files=normal"]).Length != 0)
        throw new InvalidOperationException("The Godot worktree must be clean. Finish or abort any merge and preserve other changes first.");

    var originUrl = Single(Git(["remote", "get-url", "origin"]), "Unable to identify the origin remote.");
    var repoResult = Run("gh", ["repo", "view", originUrl, "--json", "nameWithOwner", "--jq", ".nameWithOwner"]);
    var repo = repoResult.ExitCode == 0
        ? Single(repoResult.Lines, "Unable to identify the fork with gh. Check GitHub authentication and remotes.")
        : throw new InvalidOperationException("Unable to identify the fork with gh. Check GitHub authentication and remotes.");
    Git(["fetch", "origin", "libgodot"]);
    Git(["fetch", "upstream", "--tags"]);
    var baseCommit = Single(Git(["rev-parse", "--verify", "refs/remotes/origin/libgodot^{commit}"]), "Unable to identify origin/libgodot.");
    var targetCommit = Single(Git(["rev-parse", "--verify", "--end-of-options", $"{target}^{{commit}}"]), "Unable to identify the target commit.");
    var currentBranch = string.Join("", Git(["branch", "--show-current"]));

    if (resume)
    {
        if (currentBranch != branch)
            throw new InvalidOperationException($"Check out '{branch}' and finish the merge before resuming.");
        AssertAncestor(baseCommit, "HEAD", "The upgrade branch does not contain the current origin/libgodot.");
        AssertAncestor(targetCommit, "HEAD", "The target has not been merged. Resolve and commit the merge before resuming.");
    }
    else
    {
        if (currentBranch != "libgodot" || Single(Git(["rev-parse", "HEAD"]), "Unable to identify HEAD.") != baseCommit)
            throw new InvalidOperationException("Check out local libgodot at the same commit as origin/libgodot before starting.");
        var ancestry = Run("git", ["-C", godot, "merge-base", "--is-ancestor", targetCommit, baseCommit]);
        if (ancestry.ExitCode == 0)
            throw new InvalidOperationException("The target is already contained in libgodot.");
        if (ancestry.ExitCode != 1)
            throw new InvalidOperationException("Unable to compare target ancestry.");
        Git(["merge-base", baseCommit, targetCommit]);
        if (Git(["ls-remote", "--heads", "origin", $"refs/heads/{branch}"]).Length != 0)
            throw new InvalidOperationException($"The remote branch '{branch}' already exists.");
        Console.WriteLine($"Fork base: {baseCommit}");
        Console.WriteLine($"Upstream target: {targetCommit}");
        Git(["switch", "-c", branch, "libgodot"]);
        Git(["merge", "--no-ff", "--no-edit", targetCommit]);
    }

    var candidate = Single(Git(["rev-parse", "HEAD"]), "Unable to identify the candidate.");
    AssertAncestor(baseCommit, candidate, "The candidate does not contain origin/libgodot.");
    AssertAncestor(targetCommit, candidate, "The candidate does not contain the requested upstream commit.");
    var upstreamFile = Path.Combine(godot, ".github", "libgodot-upstream.txt");
    if (!File.Exists(upstreamFile) || File.ReadAllText(upstreamFile).Trim() != targetCommit)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(upstreamFile)!);
        File.WriteAllText(upstreamFile, targetCommit + "\n");
        Git(["add", "--", ".github/libgodot-upstream.txt"]);
        Git(["commit", "-m", $"Record upstream Godot commit {targetCommit}"]);
    }
    Git(["push", "--set-upstream", "origin", branch]);
    var pulls = Run("gh", ["pr", "list", "--repo", repo, "--base", "libgodot", "--head", branch, "--state", "open", "--json", "url", "--jq", ".[].url"]);
    if (pulls.ExitCode != 0)
        throw new InvalidOperationException("Unable to check for an existing pull request. The branch was pushed; rerun with --resume.");
    if (pulls.Lines.Length > 1)
        throw new InvalidOperationException("More than one open PR matches this branch; inspect them manually.");
    if (pulls.Lines.Length == 1)
        Console.WriteLine($"Existing pull request: {pulls.Lines[0]}");
    else
    {
        var created = Run("gh", ["pr", "create", "--repo", repo, "--base", "libgodot", "--head", branch,
            "--title", $"Upgrade Godot to {target}",
            "--body", $"Merge upstream commit {targetCommit} into libgodot. Please use a regular merge to preserve upstream ancestry."]);
        if (created.ExitCode != 0)
            throw new InvalidOperationException("Unable to create the pull request. The branch was pushed; rerun with --resume.");
        foreach (var line in created.Lines) Console.WriteLine(line);
    }
}
catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine(error.Message);
    Console.Error.WriteLine("If a merge conflicted, resolve and commit it in godot, then rerun the same command with --resume.");
    return 1;
}
return 0;

string[] Git(string[] arguments)
{
    var result = Run("git", ["-C", godot, .. arguments]);
    if (result.ExitCode != 0)
        throw new InvalidOperationException($"git {string.Join(" ", arguments)} failed (exit {result.ExitCode}).");
    return result.Lines;
}

void AssertAncestor(string ancestor, string descendant, string message)
{
    var result = Run("git", ["-C", godot, "merge-base", "--is-ancestor", ancestor, descendant]);
    if (result.ExitCode == 1) throw new InvalidOperationException(message);
    if (result.ExitCode != 0) throw new InvalidOperationException($"git merge-base failed (exit {result.ExitCode}).");
}

(int ExitCode, string[] Lines) Run(string executable, string[] arguments)
{
    var start = new ProcessStartInfo(executable) { WorkingDirectory = godot, RedirectStandardOutput = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException($"Unable to start {executable}.");
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
}

static string Single(string[] lines, string message) =>
    lines.Length == 1 && !string.IsNullOrWhiteSpace(lines[0]) ? lines[0] : throw new InvalidOperationException(message);
static string SourcePath([CallerFilePath] string path = "") => path;
