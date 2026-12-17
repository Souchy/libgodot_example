using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Godot;
using Environment = System.Environment;

namespace LibGodot;

public sealed class GodotHost : IDisposable
{
    private static int creationAttempted;
    private readonly int ownerThreadId = Environment.CurrentManagedThreadId;
    private IntPtr nativeInstance;
    private GodotInstance? instance;

    private GodotHost() { }

    public GodotInstance Instance
    {
        get
        {
            EnsureUsable();
            return instance!;
        }
    }

    public SceneTree SceneTree
    {
        get
        {
            EnsureUsable();
            return Engine.Singleton.GetMainLoop() as SceneTree
                ?? throw new InvalidOperationException("Godot's main loop is not a SceneTree.");
        }
    }

    public static GodotHost Start(string projectPath, bool headless = false, params string[] arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentNullException.ThrowIfNull(arguments);
        foreach (string argument in arguments)
        {
            if (argument is null)
                throw new ArgumentException("Godot arguments cannot contain null entries.", nameof(arguments));
            if (argument is "--editor" or "-e" or "--project-manager" or "-p")
                throw new ArgumentException("This package supports embedded games, not the Godot editor or project manager.", nameof(arguments));
        }
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("This package contains only the Windows x64 Godot runtime.");

        string fullProjectPath = Path.GetFullPath(projectPath);
        if (!File.Exists(Path.Combine(fullProjectPath, "project.godot")))
            throw new ArgumentException("The directory must contain project.godot.", nameof(projectPath));

        bool isHeadless = headless || Array.IndexOf(arguments, "--headless") >= 0;
        if (!isHeadless && Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("Windowed Godot requires an STA thread. Use [STAThread] or start on a dedicated STA thread.");

        if (Interlocked.CompareExchange(ref creationAttempted, 1, 0) != 0)
            throw new InvalidOperationException("Only one Godot initialization attempt is supported per process. Use a fresh process for another instance.");

        var godotArguments = new List<string>
        {
            Environment.ProcessPath ?? "libgodot-host",
            "--path", fullProjectPath
        };
        if (headless)
            godotArguments.Add("--headless");
        godotArguments.AddRange(arguments);

        var host = new GodotHost();
        try
        {
            host.nativeInstance = NativeGodot.libgodot_create_godot_instance(
                godotArguments.Count, godotArguments.ToArray(), NativeGodot.InitCallback);
            if (host.nativeInstance == IntPtr.Zero)
                throw new InvalidOperationException("Unable to create the Godot instance.");
            if (!NativeGodot.CallGodotInstanceStart(host.nativeInstance))
                throw new InvalidOperationException("Unable to start the Godot instance.");
            host.instance = NativeGodot.GetGodotInstanceFromPtr(host.nativeInstance)
                ?? throw new InvalidOperationException("Unable to retrieve the managed Godot instance.");
            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    public bool Iteration()
    {
        EnsureUsable();
        return instance!.Iteration();
    }

    public void Dispose()
    {
        EnsureOwnerThread();
        if (nativeInstance == IntPtr.Zero)
            return;
        IntPtr instanceToDestroy = nativeInstance;
        nativeInstance = IntPtr.Zero;
        instance = null;
        NativeGodot.libgodot_destroy_godot_instance(instanceToDestroy);
    }

    private void EnsureUsable()
    {
        EnsureOwnerThread();
        ObjectDisposedException.ThrowIf(nativeInstance == IntPtr.Zero, this);
    }

    private void EnsureOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != ownerThreadId)
            throw new InvalidOperationException("Access and dispose GodotHost on the thread that created it.");
    }
}
