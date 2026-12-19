using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Godot;
using Environment = System.Environment;

namespace LibGodot;

public class GodotHost : IDisposable
{
    protected static int creationAttempted;
    protected readonly int ownerThreadId = Environment.CurrentManagedThreadId;
    protected IntPtr nativeInstance;
    protected GodotInstance? instance;

    public GodotHost(string[] args)
    {
        Validate(args);
        try
        {
            nativeInstance = NativeGodot.libgodot_create_godot_instance(args.Length, args, NativeGodot.InitCallback);
            if (nativeInstance == IntPtr.Zero)
                throw new InvalidOperationException("Unable to create the Godot instance.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public GodotHost(GodotHostBuilder builder) : this(builder.GetArgs())
    {
    }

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

    protected bool Validate(params string[] arguments)
    {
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

        bool isHeadless = Array.IndexOf(arguments, "--headless") >= 0;
        if (!isHeadless && Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("Windowed Godot requires an STA thread. Use [STAThread] or start on a dedicated STA thread.");

        if (Interlocked.CompareExchange(ref creationAttempted, 1, 0) != 0)
            throw new InvalidOperationException("Only one Godot initialization attempt is supported per process. Use a fresh process for another instance.");
        return true;
    }

    public void Start()
    {
        EnsureUsable();
        if (instance != null)
            throw new InvalidOperationException("Godot instance has already been started.");
        try
        {
            if (!NativeGodot.CallGodotInstanceStart(nativeInstance))
                throw new InvalidOperationException("Unable to start the Godot instance.");
            instance = NativeGodot.GetGodotInstanceFromPtr(nativeInstance)
                ?? throw new InvalidOperationException("Unable to retrieve the managed Godot instance.");
        }
        catch
        {
            Dispose();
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
