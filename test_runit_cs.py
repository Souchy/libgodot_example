import os
from pathlib import Path
import runpy
import sys
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET


class BuildConfigurationTests(unittest.TestCase):
    def test_optimized_native_builds_and_package_order(self):
        with patch.object(sys, "argv", ["runit-cs.py", "--no-run"]), \
                patch("platform.system", return_value="Windows"), \
                patch("subprocess.run") as run, \
                patch("shutil.rmtree") as remove, \
                patch("glob.glob", return_value=[]), \
                patch("os.remove"), \
                patch("os.path.exists", return_value=True), \
                patch("builtins.print"):
            with self.assertRaises(SystemExit) as exit_result:
                runpy.run_path("runit-cs.py", run_name="__main__")
        self.assertEqual(exit_result.exception.code, 0)
        commands = [call.args[0] for call in run.call_args_list]
        native_builds = [command for command in commands if command[0] == "scons"]
        self.assertEqual(len(native_builds), 2)
        for command in native_builds:
            for option in ("target=editor", "dev_build=no", "optimize=speed", "debug_symbols=yes"):
                self.assertIn(option, command)
            self.assertNotIn("dev_build=yes", command)
        editor_calls = [command for command in commands if "--generate-mono-glue" in command or "--import" in command]
        self.assertEqual(len(editor_calls), 2)
        for command in editor_calls:
            self.assertTrue(command[0].endswith("godot.windows.editor.x86_64.executable.mono.exe"))
        pack_commands = [command for command in commands if command[:2] == ["dotnet", "pack"]]
        self.assertEqual(len(pack_commands), 3)
        self.assertTrue(all("--configuration" in command and "Release" in command for command in pack_commands))
        version = ET.parse("Souchy.LibGodot.Version.props").findtext("./PropertyGroup/SouchyLibGodotVersion")
        removed_packages = {call.args[0] for call in remove.call_args_list}
        self.assertEqual(removed_packages, {
            os.path.join("godot", "bin", "packages", "souchy.libgodot.godotsharp", version),
            os.path.join("godot", "bin", "packages", "souchy.libgodot.core", version),
            os.path.join("godot", "bin", "packages", "souchy.libgodot.runtime.win-x64", version),
        })
        self.assertLess(commands.index(pack_commands[0]), commands.index(["dotnet", "build"]))
        self.assertEqual(commands[-1], ["dotnet", "build"])

    def test_runtime_package_contains_only_the_optimized_native_runtime(self):
        project = ET.parse("libgodot-managed/Souchy.LibGodot.Runtime.Win-x64.csproj")
        native_items = [item for item in project.findall("./ItemGroup/None")
                        if item.get("PackagePath") == "runtimes/win-x64/native/"]
        self.assertEqual(len(native_items), 1)
        runtime_files = native_items[0].get("Include").split(";")
        self.assertIn("../godot/bin/godot.windows.editor.x86_64.shared_library.dll", runtime_files)
        self.assertFalse(any("*" in path or ".dev." in path or path.endswith(".pdb") for path in runtime_files))
        godotsharp = ET.parse("libgodot-managed/Souchy.LibGodot.GodotSharp.csproj")
        package_paths = [item.get("PackagePath") for item in godotsharp.findall("./ItemGroup/None")]
        self.assertIn("GodotSharp/Api/Debug/", package_paths)
        self.assertIn("GodotSharp/Api/Release/", package_paths)
        core = ET.parse("libgodot-managed/Souchy.LibGodot.Core.csproj")
        core_dependencies = [item.get("Include") for item in core.findall("./ItemGroup/PackageReference")]
        self.assertEqual(core_dependencies, ["Souchy.LibGodot.GodotSharp"])
        runtime_dependencies = [item.get("Include") for item in project.findall("./ItemGroup/PackageReference")]
        self.assertEqual(runtime_dependencies, ["Souchy.LibGodot.Core", "Souchy.LibGodot.GodotSharp"])
        game_project = ET.parse("project/project.csproj")
        self.assertEqual(game_project.findtext("./PropertyGroup/DisableImplicitGodotSharpReferences"), "true")
        self.assertEqual(game_project.find("./ItemGroup/PackageReference").get("Include"), "Souchy.LibGodot.Runtime.Win-x64")
        binding = Path("driver-cs/LibGodot.cs").read_text(encoding="utf-8")
        self.assertIn('const string LIBGODOT_LIBRARY_NAME = "godot.windows.editor.x86_64.shared_library.dll";', binding)


if __name__ == "__main__":
    unittest.main()
