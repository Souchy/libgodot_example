## What This Is

This is the C# branch of the Libgodot Example. If you haven't read the readme [on the main branch](https://github.com/zorbathut/libgodot_example) you should start with that.

## How To Run C#

With the .NET 10 SDK installed, run `dotnet run --file .\runit-cs.cs`.
The Godot build also requires Python and SCons.

It will take a while; it has to build the entire Godot engine twice, plus some more stuff.

Godot is started from C#, then the label text is updated from the same C#. There *is* scripting in this project; there's a script that counts frames, both as a local and as a static, and the label text is updated *based on the data in that count*. This shows that you can access within-Godot objects from the outside. While this example doesn't call functions on those objects, that works too.

## How To Use In Your Own Project

The local `Souchy.LibGodot` NuGet preview is split into Core, fork-built GodotSharp,
and Windows x64 runtime packages. The build runner creates all three before
building the driver. See [the package notes](LibGodot.Core/README.md) for
consumption requirements and integration tests. The first runtime is Windows x64
only and uses the optimized editor-capable Godot shared library.

The package projects and managed/native bindings are in `LibGodot.Core/`. The
sample driver and Godot game are in `example/`; lifecycle tests are in
`LibGodot.Core.Tests/`. Open `LibGodot.sln` for all projects.

## Prepare a Godot upgrade

On Windows, with the .NET 10 SDK installed, `gh` authenticated, and `origin`
and `upstream` configured in the Godot submodule, run:

```powershell
dotnet run --file .\upgrade-godot.cs -- --target 4.7-stable
```

Replace the example with an upstream tag or commit. The script requires a clean
Godot worktree and a local `libgodot` branch matching `origin/libgodot`. It
fetches upstream, creates an upgrade branch, merges the target, records its
commit in `godot\.github\libgodot-upstream.txt`, pushes the branch, and opens
a PR. This file is managed by the script so later CI runs know which upstream
commit was selected; it is not the manually edited fork version. It does not
merge or publish. If there are conflicts,
resolve and commit the merge in `godot`, then rerun the command with `--resume`.
Pass `--branch` to choose a different branch name.

### Fork CI bootstrap

The fork's new workflow must be committed to the Godot submodule separately.
Install the receiving workflow on this repository's default branch before
merging the fork workflow: dispatch events sent before it exists are lost.
Add the same personal access token as the Actions secret
`LIBGODOT_SYNC_SUBMODULE` in both repositories. The token needs access to both
repositories, including Contents read/write and Pull requests read/write on
this repository, and read access to the fork. Grant package access separately
to this repository's workflow `GITHUB_TOKEN` if needed.

Each release needs a unique combined Godot and `libgodot-version.txt` version.
If the parent workflow already published the same GodotSharp or Runtime
version from the older submodule commit, increment the fork version before
merging the new fork workflow; published package versions cannot be reused.
The release tag is the combined version, for example `4.6.0-fork.0.1.0`.
If the recorded upstream commit is not the matching official Godot release
tag, its first 12 SHA characters are included, for example
`4.6.0-commit.0123456789ab-fork.0.1.0`. For manual upgrades, update
`godot\.github\libgodot-upstream.txt` with the full upstream commit SHA.

On pushes, the fork workflow rejects an existing tag or release, including a
draft, before building and checks again before publication. PR builds also
check, but their read-only token may not see draft releases. If publication fails
after creating its tag, inspect the tag and any release before recovering; a
rerun will not overwrite them. After a fork PR is merged, its workflow publishes
the release and sends a notification to create or update the matching PR here.
To retry notification, use the fork workflow's **Run workflow** option with the
published commit SHA, package version, and, if needed, merged fork PR number.
GitHub only offers manual runs for
workflows present on the fork's default branch; if `libgodot` is not that
branch, the workflow must also be available on the default branch. Direct
pushes with no associated merged PR require manual handling.

Once a release exists for the exact submodule commit in this repository, set
the repository Actions variable `LIBGODOT_USE_RELEASE_ARTIFACT` to `true` to
build packages from verified fork release assets instead of rebuilding Godot.
Before enabling it, check that the receiving workflow and fork release job have
both been committed, and that the runtime build and package integration tests
pass. For local artifact builds, download `manifest.json` and
`libgodot-windows-x64.zip` from the versioned release for the pinned commit, then run:

```powershell
dotnet run --file .\.github\workflows\build-from-godot-artifact.cs -- C:\path\to\assets C:\path\to\new-extraction
```

The extraction directory and `godot\bin` must not already exist. The build
checks the commit, fork version and archive checksum before using the binaries.
After a Godot upgrade, update the example project's Godot.NET.Sdk version to the
fork-built SDK version if the build reports a mismatch.

Note that this relies on a number of small patches to Godot, which are included in the code that it builds. You can find them with Git; I'm not going to give you a commandline because you will *need* to understand Git reasonably well to get this working on your own project.

I somewhat-maintain [an example framework for vendoring Godot](github.com/zorbathut/dieselhorse_godot_framework) and I recommend at least using it as a reference; it's designed to make it as easy as possible to build and it handles a *lot* of weird corner cases and annoyances. If you don't at least reference it, you're going to spend a lot of time stubbing your toes on the same issues I did. My toes are already stubbed; take advantage of that fact.

## License

This is dual-licensed under the MIT License and the Unlicense. You're welcome to treat it as under public domain, if such a thing is legal. Go wild.
