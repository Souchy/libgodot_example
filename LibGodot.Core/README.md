# Souchy.LibGodot packages

The packages are built using the pinned Godot fork submodule:

- `Souchy.LibGodot.Core` contains the managed host API and has its own version.
- `Souchy.LibGodot.GodotSharp` contains this fork's GodotSharp and plugin assemblies.
- `Souchy.LibGodot.Runtime.Win-x64` supplies the optimized Windows x64 native
    runtime and depends on its exact matching GodotSharp package.

GodotSharp and Runtime share a fork version. Core declares its minimum supported
GodotSharp version, but compatibility with later fork versions must be tested.
The fork-version suffix makes those packages prereleases in NuGet.

```csharp
using LibGodot;

using var host = GodotHost.Start("path/to/project", headless: true);
var scene = host.SceneTree.CurrentScene;
while (!host.Iteration())
{
    // Application or test logic runs here.
}
```

Windowed applications must create the host on an STA thread, for example by
marking their entry point with `[STAThread]`. Create, access, iterate and dispose
the host on the same thread. Dispose the host explicitly before process exit.
Godot may change the process working directory during startup; capture absolute
paths before creating the host if your application needs to reuse them later.
There is no finalizer: native shutdown cannot safely run on the GC thread.

Godot supports only one initialization attempt per process, including after
disposal or failed native startup. For independent integration tests, start a
fresh process for each test. Native failures may terminate the process and cannot
be made recoverable by this wrapper. Managed Godot objects must not be used after
the host is disposed.

Projects using `Godot.NET.Sdk` must set `DisableImplicitGodotSharpReferences` to
`true` and reference the runtime package. This prevents the SDK's upstream
GodotSharp packages from competing with the fork-built assemblies. Keep the
Godot.NET.Sdk version aligned with this Godot fork. A project containing C# scripts
must already have been imported and built, and use the matching fork-built SDK.

The native editor-style library uses `dev_build=no optimize=speed debug_symbols=yes`.
Matching Debug and Release GodotSharp/plugin assemblies are included. Your C#
application's Debug/Release configuration is independent of native optimization.
Native PDB files remain in the Godot build output, separate from the runtime NuGet
package; use those matching symbols for native debugging. Optimized code may make
source stepping and inspecting locals less predictable.

Visual Studio may warn when stepping into the optimized `Souchy.LibGodot.Core`
NuGet assembly. This is expected with Just My Code enabled: leave that setting on
and continue when debugging only the game. To debug Core itself, build a matching
Debug Core assembly with its PDB and use that local development build; do not
disable Just My Code globally just to debug the driver.

The first runtime supports Windows x64 only and uses the optimized editor-capable
shared library. Linux, macOS, ARM64, and the non-editor native runtime are not yet
included. The workflow publishes to GitHub Packages, not nuget.org.
Third-party runtime notices are included under `licenses/`.
The managed wrapper is MIT-licensed; bundled components retain their own licenses.
In particular, the Direct3D12 runtime DLLs have Microsoft redistribution terms.
Packing includes the installed Agility SDK notices. If the SDK is installed outside
the default Godot build-dependency folder, set the `AgilitySdkDirectory` MSBuild
property to its distribution directory.

Build the matching Godot runtime and managed assemblies first, then pack locally:

```powershell
dotnet run --file .\runit-cs.cs -- --no-run
```

All three packages are written to `artifacts/packages/`.

The build requires the exact minimum GodotSharp version declared in
`Souchy.LibGodot.Version.props` to be available from a configured NuGet source.
It fails rather than compiling Core against a newer version if the minimum is
missing. A previously published minimum may need to be added to a local source
at `artifacts/minimum/`; CI downloads it from GitHub Packages when needed. The
repository's NuGet source mapping uses locally built Godot SDK and LibGodot
packages rather than substituting upstream packages of the same version.

The repository's `Build and publish LibGodot NuGet packages` GitHub Actions
workflow builds and tests on pushes and pull requests to `csharp`. After a push
to `csharp` passes the build and tests, it publishes new tested package versions
to this repository's GitHub Packages feed. Existing versions must have identical
package contents or publication fails. Pull requests never publish. If the
workflow is available on the default branch, a manual run can also publish by
setting `publish_packages` to `true`.
Consumers add `https://nuget.pkg.github.com/Souchy/index.json` as a source and
authenticate
with a GitHub token that has `read:packages` access. Do not publish a version
again with changed contents; bump the relevant version in
`Souchy.LibGodot.Version.props` first.

Add that directory as a NuGet source in a consuming project, then install
`Souchy.LibGodot.Core` and `Souchy.LibGodot.Runtime.Win-x64` at their respective
versions in `Souchy.LibGodot.Version.props`. The consumer needs no direct native
DLL references or GodotSharp copy targets. Build and publish
automatically copy the runtime assets. Keep a published version immutable; bump
the shared version property when changing any bundled binaries.

The repository's driver consumes the actual local packages and demonstrates scene
access and shared script state. Run its headless example:

```powershell
dotnet build example/driver-cs/driver-cs.csproj --output example/driver-cs/bin/package-smoke
./example/driver-cs/bin/package-smoke/driver-cs.exe --headless --disable-crash-handler --quit-after 30
```

Lifecycle assertions live in the separate xUnit test project:

```powershell
dotnet test LibGodot.Core.Tests/LibGodot.Core.Tests.csproj
```

Each test scenario launches a fresh headless process using the test project's
Windows apphost. This isolates native crashes and the one-instance-per-process
restriction from the test runner. The suite covers invalid arguments, thread
affinity, single-instance protection, disposal, and shared script state. These
native lifecycle checks are integration tests even though they use a unit-test
framework. The project requires the Windows x64 preview package and this
repository's built example project.

The driver exits with an error if counter state does not match its frame count.
The public low-level `NativeGodot` API remains available
for advanced use, but bypasses the managed host's lifecycle checks.
