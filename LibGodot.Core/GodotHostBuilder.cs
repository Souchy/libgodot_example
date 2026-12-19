using System;
using System.Collections.Generic;
using System.Text;

namespace LibGodot;

public class GodotHostBuilder
{
    protected readonly List<string> _args = [];

    /// <summary>
    /// Uses the default godot executable "godot"
    /// </summary>
    public GodotHostBuilder()
    {
        _args.Add("godot");
    }

    /// <summary>
    /// Uses the specified godot executable
    /// </summary>
    /// <param name="executable"></param>
    public GodotHostBuilder(string executable)
    {
        _args.Add(executable);
    }

    /// <summary>
    /// Must include the name of the godot executable as the first argument
    /// </summary>
    /// <param name="args"></param>
    public GodotHostBuilder(string[] args)
    {
        _args = [.. args];
    }

	public GodotHostBuilder(string executable, string[] args)
	{
		_args.Add(executable);
		_args.AddRange(args);
	}
    
    public GodotHostBuilder WithExecutable(string executable)
    {
        _args[0] = executable;
        return this;
    }

    public GodotHostBuilder WithHeadless(bool enabled = true)
    {
        if (enabled) _args.Add("--headless");
        return this;
    }

    public GodotHostBuilder WithProjectPath(string path)
    {
        _args.Add("--path");
        _args.Add(path);
        return this;
    }

    public GodotHostBuilder WithMainPack(string pckPath)
    {
        _args.Add("--main-pack");
        _args.Add(pckPath);
        return this;
    }

    public GodotHostBuilder WithDisplayDriver(string driver)
    {
        _args.Add("--display-driver");
        _args.Add(driver);
        return this;
    }

    public GodotHostBuilder WithRenderingDriver(string driver)
    {
        _args.Add("--rendering-driver");
        _args.Add(driver);
        return this;
    }

    public GodotHostBuilder WithRenderingMethod(string method)
    {
        _args.Add("--rendering-method");
        _args.Add(method);
        return this;
    }
    
    public GodotHostBuilder WithAudioDriver(string driver)
    {
        _args.Add("--audio-driver");
        _args.Add(driver);
        return this;
    }

    public GodotHostBuilder WithVerbose(bool enabled = true)
    {
        if (enabled) _args.Add("--verbose");
        return this;
    }

    /// <summary>
    /// Overrides a specific project setting (e.g. key: "display/window/size/viewport_width", value: "1920")
    /// </summary>
    public GodotHostBuilder WithProjectSetting(string key, string value)
    {
        _args.Add($"{key}={value}");
        return this;
    }

    public GodotHostBuilder With(string key, string value)
    {
        _args.Add(key);
        _args.Add(value);
        return this;
    }
    
    public GodotHostBuilder With(params string[] args)
    {
        _args.AddRange(args);
        return this;
    }

    public string[] GetArgs() => [.. _args];

    public GodotHost Build() => new GodotHost(this);
}
