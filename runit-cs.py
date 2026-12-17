#!/usr/bin/env python3

import glob
import os
import platform
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

# Platform-specific settings
is_windows = platform.system() == "Windows"
if not is_windows:
    raise RuntimeError("The current NuGet runtime preview is Windows x64 only.")
if is_windows:
    godot_exe = os.path.abspath("godot/bin/godot.windows.editor.x86_64.executable.mono.exe")
    driver_exe = "driver-cs/bin/Debug/net10.0/driver-cs.exe"
    lib_path_var = "PATH"
    path_separator = ";"
else:
    godot_exe = "./bin/godot.linuxbsd.editor.x86_64.executable.mono"
    driver_exe = "./driver-cs/bin/Debug/net10.0/driver-cs"
    lib_path_var = "LD_LIBRARY_PATH"
    path_separator = ":"

def ensure_submodule(path):
    """Init and update a submodule only if it hasn't been checked out yet."""
    if not os.path.exists(os.path.join(path, ".git")):
        print(f"Initializing and updating submodule '{path}'...")
        subprocess.run(["git", "submodule", "update", "--init", path], check=True)
    else:
        print(f"Submodule '{path}' already checked out, skipping update.")

def ensure_godot_integration_patches():
    patch_path = os.path.abspath("patches/godot-libgodot-editor-deps.patch")
    check = subprocess.run(
        ["git", "-C", "godot", "apply", "--ignore-space-change", "--ignore-whitespace", "--check", patch_path],
        capture_output=True,
        check=False,
        text=True,
    )
    if check.returncode == 0:
        subprocess.run(["git", "-C", "godot", "apply", "--ignore-space-change", "--ignore-whitespace", patch_path], check=True)
        return

    plugin_project = Path("godot/modules/mono/glue/GodotSharp/GodotPlugins/GodotPlugins.csproj").read_text(encoding="utf-8")
    assembly_builder = Path("godot/modules/mono/build_scripts/build_assemblies.py").read_text(encoding="utf-8")
    if "GodotSharpEditor.csproj\" Condition=\" '$(Configuration)' == 'Debug' \"" not in plugin_project or '"GodotPlugins.deps.json",' not in assembly_builder:
        raise RuntimeError("Godot submodule is neither clean for patching nor already patched for LibGodot.")

ensure_submodule("godot")
ensure_godot_integration_patches()

native_build_options = ["module_mono_enabled=yes", "target=editor", "dev_build=no", "optimize=speed", "debug_symbols=yes", "scu_build=yes", "d3d12=yes"]
if os.getenv("GODOT_ANGLE_LIBS"):
    native_build_options.append("angle_libs=" + os.path.abspath(os.environ["GODOT_ANGLE_LIBS"]))

print("Building Godot executable with Mono support...")
# extra_suffix is just for compilation optimization, otherwise the binary and libgodot step on each other's feet and cause massively inflated iterative build times
# scu_build is just to make the build faster
subprocess.run(["scons", *native_build_options, "extra_suffix=executable"], cwd="godot", check=True)

print("Generating Mono glue files...")
subprocess.run([godot_exe, "--headless", "--generate-mono-glue", "./modules/mono/glue"], cwd="godot", check=True)

print("Making NuGet packages directory...")
os.makedirs("godot/bin/GodotSharp/Tools/nupkgs", exist_ok=True)
os.makedirs("artifacts/packages", exist_ok=True)

print("Building C# assemblies and NuGet packages...")
subprocess.run([
        "python",
        "./modules/mono/build_scripts/build_assemblies.py",
        "--godot-output-dir", "./bin",
        "--no-deprecated"
    ], cwd="godot", check=True)

print("Building Godot shared library with Mono support...")
subprocess.run(["scons", *native_build_options, "library_type=shared_library", "extra_suffix=shared_library"], cwd="godot", check=True)

print("Packing Souchy.LibGodot packages...")
package_projects = [
    "libgodot-managed/Souchy.LibGodot.GodotSharp.csproj",
    "libgodot-managed/Souchy.LibGodot.Core.csproj",
    "libgodot-managed/Souchy.LibGodot.Runtime.Win-x64.csproj",
]
package_ids = [
    "Souchy.LibGodot.GodotSharp",
    "Souchy.LibGodot.Core",
    "Souchy.LibGodot.Runtime.Win-x64",
]

for package_id in [*package_ids, "LibGodot.Managed"]:
    for extension in ["nupkg", "snupkg"]:
        for stale_package in glob.glob(os.path.join("artifacts", "packages", f"{package_id}.*.{extension}")):
            os.remove(stale_package)
for package_project in package_projects:
    subprocess.run(["dotnet", "pack", package_project, "--configuration", "Release"], check=True)

package_version = ET.parse("Souchy.LibGodot.Version.props").findtext("./PropertyGroup/SouchyLibGodotVersion")
if not package_version:
    raise RuntimeError("Souchy.LibGodot.Runtime.Win-x64 must declare a package version.")
for package_id in [package_id.lower() for package_id in package_ids]:
    package_cache = os.path.join("godot", "bin", "packages", package_id, package_version)
    if os.path.exists(package_cache):
        shutil.rmtree(package_cache)

print("Restoring game packages...")
subprocess.run(["dotnet", "restore", "project/project.csproj"], check=True)
print("Generating project UID cache...")
subprocess.run([godot_exe, "--path", "../project", "--import", "--headless"], cwd="godot", check=True)
print("Restoring driver and test packages...")
subprocess.run(["dotnet", "restore", "driver-cs/driver-cs.sln"], check=True)
print("Building driver-cs...")
subprocess.run(["dotnet", "build"], cwd="driver-cs", check=True)

# Check if --no-run parameter was passed; useful for debugging
if "--no-run" in sys.argv:
    print("Build complete (skipping driver run)!")
    sys.exit(0)

print("Running driver-cs...")
env = os.environ.copy()
lib_path = os.path.abspath("godot/bin")
# env[lib_path_var] = lib_path + path_separator + env.get(lib_path_var, "")
existing_path = env.get(lib_path_var, "")
env[lib_path_var] = existing_path + path_separator + lib_path
subprocess.run([driver_exe, *sys.argv[1:]], env=env, check=True)

print("Done!")
