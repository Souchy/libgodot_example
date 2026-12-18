# Godot fork upgrade and CI plan

## Current implementation status

- Independent package versions, dependency declarations and the upgrade
  script are implemented locally. The script has isolated Git tests.
- The fork has a Windows build-and-upload workflow, artifact build script and
  versioned release job. Their tests use mocks; an actual engine build and
  GitHub release have not yet been verified. The release tag is the combined
  Godot and fork version. Existing tags and releases block builds and
  publication, including reruns; the tag binds the version to one commit.
- The fork notification and receiving workflow verify merged PR metadata,
  preserve existing shared-branch commits and reject stale pins. Local tests
  exercise those operations with mock GitHub APIs and temporary Git repos.
- NuGet CI can consume the verified release artifact after bootstrap by setting
  the repository variable `LIBGODOT_USE_RELEASE_ARTIFACT` to `true`. Until then
  it retains the existing native-build path. Core's build rejects a resolved
  GodotSharp above its declared minimum. Source mapping keeps fork-built SDK
  and LibGodot packages separate from similarly named upstream packages.
- Publication checks all existing versions before uploading anything. It
  compares package entries, excluding ZIP timestamps and NuGet signatures;
  unchanged packages are kept and changed existing versions fail. These checks
  have local mock tests, but live package publication has not been tested.
- The new fork files are currently uncommitted inside the `godot` submodule.
  They must first be committed and merged in the fork before updating the
  parent repository's submodule pin and relying on its release artifacts.
- Cross-repository automation uses the `LIBGODOT_SYNC_SUBMODULE` Actions secret
  in both repositories. The fork's built-in workflow token is sufficient for
  releases in that fork; the personal access token sends the dispatch and
  creates the package branch and PR.
- The native build, live cross-repository dispatch and package publication
  still require verification on GitHub Actions. The local integration test
  project cannot run until the native binaries and local packages are built.

## Desired workflow

1. Run an upgrade script with an upstream commit or tag, for example
   `4.7-stable`. The script creates `libgodot-4.7-stable` from the fork's
   `libgodot`, merges the upstream target into it, pushes the branch and opens
   a pull request against `libgodot`.
2. The Godot fork's pull request workflow builds and checks the proposed
   engine. Resolve merge conflicts manually; the script must stop rather than
   discard or overwrite changes. Merge the upgrade PR with a regular merge,
   not a squash, to preserve upstream ancestry.
3. A push to `libgodot` builds that exact final commit and publishes its build
   outputs as a uniquely identified GitHub release. The fork workflow must
   publish only after its build and checks succeed.
4. After publication succeeds, the Godot workflow notifies this repository
   with the final commit and the merged PR's source branch. A workflow here
   creates or updates a PR from a shared branch with that same name: for
   example, `libgodot-4.7-stable`. It pins the Godot submodule to the final
   commit. Its CI downloads the matching release assets, builds the NuGet
   packages and runs the example and integration tests. Add managed binding
   or wrapper fixes to this shared branch if the engine API changed.
5. Merge the NuGet PR only after its checks pass. Publish new versions for
   packages whose contents or dependency metadata changed; never replace a
   previously published version with different contents.

The Godot fork PR validates the engine before merge. Package compatibility is
validated after the engine merge and before the NuGet PR merge. If earlier
cross-repository validation is needed later, add a separate pre-merge check
that consumes a fork PR build, then repeat validation against the final merge
commit. A PR artifact is not a substitute for the final commit's release.

## Overlapping upgrades

Each Godot upgrade gets its own branch and PR here, so a 4.6 upgrade can remain
in progress while a 4.7 upgrade starts. Either merge and verify the PRs in
order, or merge the 4.6 branch into the 4.7 branch and finish the combined
changes there. Merging one branch into another does not automatically close
the earlier PR.

When combining them, resolve any submodule conflict to the intended Godot
commit and verify that it contains the earlier fork changes; version numbers
alone do not prove Git ancestry. Run CI again after resolving conflicts. If the
4.7 PR merges first, do not subsequently merge a stale 4.6 submodule pin: close
the earlier PR or incorporate its remaining fixes without downgrading.

## Implementation

### 1. Make fork builds self-contained

- Move the changes currently in `patches/godot-libgodot-editor-deps.patch` into
  the Godot fork, or otherwise make the fork build apply them at a pinned
  revision. Remove the parent build's patch application only once the fork
  build contains the same changes; never apply them twice.
- Build the existing Windows x64 editor executable and shared library with
  Mono, the generated GodotSharp and plugin assemblies in both configurations,
  the matching Godot SDK packages and runtime dependencies. Include symbols
  and the required Godot and third-party license notices.
- Define a versioned artifact layout and manifest containing the full Godot
  commit SHA, build configuration, relevant tool/dependency versions and
  checksums. Pin build dependencies where practical.

### 2. Add Godot fork workflows

- On PRs to `libgodot`, build and run relevant engine checks. Upload workflow
  artifacts for inspection, but do not publish releases or use write tokens.
- Before push builds, reject an existing release, including drafts, or tag for
  the combined version. PR builds check with a read-only token, which may not
  see drafts. On pushes to `libgodot`, publish the verified build under that
  immutable version tag only after successful checks; never reuse an existing
  tag, even on a rerun.
- After successful publication, send a `repository_dispatch` event to this
  repository with the version, full commit SHA and source branch of the merged fork PR.
  Resolve the source branch from the PR associated with the final commit; a
  push to `libgodot` alone only identifies the destination branch. If the
  source PR is missing or ambiguous, report the failure and allow a manual
  retry with explicitly supplied, verified metadata.
- Configure branch protection and required checks separately in GitHub.
  Keep permissions minimal; do not run untrusted PR code with release
  credentials.

### 3. Add the upgrade script

- Implement a .NET file-based command accepting an upstream commit-ish and an
  optional upgrade branch name. Fetch the upstream target and fork branch,
  resolve the target to a commit, and show both commits before changes.
- Require a clean Godot worktree and an up-to-date `libgodot` base. Reject an
  invalid target, an existing incompatible branch or PR, unrelated histories,
  or a target already contained in `libgodot`.
- Create the version branch from `libgodot`, merge the target, push only the
  version branch, and open a fork PR using `gh`. Do not merge the PR or push
  `libgodot` automatically.
- Support resuming after conflicts are manually resolved and committed. Check
  that the resulting branch still contains both the intended base and target;
  retries must not overwrite remote work or create duplicate PRs.
- Document authentication, prerequisites, recovery after a failed push or PR
  creation, and the distinction between feature squash merges and regular
  upstream upgrade merges.

### 4. Consume the release in NuGet CI

- Version GodotSharp and Runtime together as
  `<upstream-version>-fork.<fork-version>`, and version Core independently.
  Runtime requires the exact matching GodotSharp version; Core declares a
  minimum GodotSharp version. Remove Runtime's dependency on Core, and update
  consumers to reference both packages. Bump Core's minimum only when it needs
  a newer GodotSharp API. Test each proposed engine build against Core: a
  minimum version is not a guarantee of future binary compatibility.
- NuGet treats the `-fork.*` packages as prereleases. Suppress pack-time NU5104
  in Core when intentionally publishing a stable Core with a prerelease
  GodotSharp dependency; do not suppress restore compatibility warnings.
- Handle the dispatch event using a suitably scoped personal access token. Verify
  that the commit and release exist, validate the supplied source branch name,
  and use that name for the shared branch in this repository. Open a PR to
  `csharp` if one does not exist, or update the existing PR for that branch.
  Keep separate upgrades on separate branches and PRs.
- Check out the existing shared branch before updating its submodule; preserve
  human commits, never force-push, and retry safely if a concurrent push occurs.
  Prevent older notifications from rolling a PR's pin back, without blocking
  independent in-progress upgrade branches. Report conflicts rather than
  silently overwriting changes. Use credentials that trigger the resulting
  PR checks; the default workflow token normally does not.
- Resolve the Godot SHA from the submodule entry committed in the NuGet PR,
  not from a moving `latest` tag. Download only that commit's release assets;
  validate the manifest, SHA, build configuration and checksums, and fail
  explicitly if they are missing or mismatched.
- Extract the binaries and SDK into the paths needed by the package projects
  and example import. Refactor `runit-cs.cs` so packaging and integration
  validation can use these inputs without rebuilding the native engine.
- Pack the independently versioned packages, import the example project, and run
  the existing configuration and isolated-process integration tests. Keep
  publishing restricted to the existing approved branch/manual triggers and
  use a new version for changed package contents.
- Use standard NuGet description and release-notes metadata to show the
  upstream Godot version, fork version and fork commit. Generate these values
  from the verified fork build metadata so they match the packaged binaries.
  Core's NuGet package version remains the LibGodot version; GodotSharp and
  Runtime package versions identify the upstream and fork versions. The build
  manifest is for CI verification; a separate JSON file inside the NuGet
  package is not required.
- Do not merge the NuGet PR or publish from the dispatch workflow. Require a
  package version bump before merging when the release changes package
  contents. Authenticate cross-repository operations using appropriately
  scoped credentials; the default workflow token should not be assumed to
  write to another repository.

## Verification

- Exercise the script with local temporary Git repositories: successful merge,
  conflict and resume, duplicate branch/PR, stale base and failed push.
- Check that fork CI does not publish on PRs or failed builds and that the
  release identifies the actual final `libgodot` commit.
- Check that NuGet CI rejects a missing, corrupt or wrong-commit artifact.
- Verify dispatch retries reuse the matching PR, preserve human commits, and
  reject stale, invalid or ambiguous source-branch metadata.
- Run the full package build and integration tests using only the downloaded
  inputs, then verify the published packages contain the matching binaries and
  license files.
