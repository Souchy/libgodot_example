using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using LibGodot;
using Xunit;

namespace LibGodot.Tests;

public sealed class GodotHostTests
{
    [Theory]
    [InlineData("invalid-arguments")]
    [InlineData("thread-affinity")]
    [InlineData("single-instance")]
    [InlineData("disposal")]
    [InlineData("shared-script-state")]
    public async Task Host_contract_is_enforced_in_an_isolated_process(string scenario)
    {
        var startInfo = new ProcessStartInfo(
            Path.ChangeExtension(Assembly.GetExecutingAssembly().Location, ".exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = TestHost.RepositoryDirectory
        };
        startInfo.ArgumentList.Add(scenario);
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Unable to start the isolated test host.");
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException($"Godot test scenario '{scenario}' exceeded 60 seconds.");
        }
        string output = await outputTask;
        string errors = await errorTask;
        Assert.True(process.ExitCode == 0,
            $"Scenario '{scenario}' exited with {process.ExitCode}.\n{output}\n{errors}");
        Assert.Contains($"Passed: {scenario}", output);
    }
}

internal static class TestHost
{
    internal static string RepositoryDirectory
    {
        get
        {
            DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "example", "project", "project.godot")))
                    return directory.FullName;
                directory = directory.Parent;
            }
            throw new DirectoryNotFoundException("Run these tests from the libgodot_example repository.");
        }
    }

    [STAThread]
    private static int Main(string[] arguments)
    {
        try
        {
            Assert.Single(arguments);
            string scenario = arguments[0];
            string projectPath = Path.Combine(RepositoryDirectory, "example", "project");
            if (scenario == "invalid-arguments")
            {
                Assert.Throws<ArgumentException>(() => new GodotHost(
                    new[] { "godot", "--headless", null! }));
                Assert.Throws<ArgumentException>(() => new GodotHost(
                    new[] { "godot", "--headless", "--editor" }));
                Assert.Throws<ArgumentNullException>(() => new GodotHost(
                    (string[])null!));
            }
            else
            {
                using var host = new GodotHostBuilder()
                    .WithProjectPath(projectPath)
                    .WithHeadless()
                    .With("--disable-crash-handler")
                    .Build();
                host.Start();
                switch (scenario)
                {
                    case "thread-affinity":
                        Exception? error = Task.Run(() => Record.Exception(() =>
                        {
                            host.Iteration();
                        })).GetAwaiter().GetResult();
                        Assert.IsType<InvalidOperationException>(error);
                        Exception? disposalError = Task.Run(() => Record.Exception(() =>
                        {
                            host.Dispose();
                        })).GetAwaiter().GetResult();
                        Assert.IsType<InvalidOperationException>(disposalError);
                        break;
                    case "single-instance":
                        Assert.Throws<InvalidOperationException>(() => new GodotHostBuilder()
                            .WithProjectPath(projectPath)
                            .WithHeadless()
                            .Build());
                        host.Dispose();
                        Assert.Throws<InvalidOperationException>(() => new GodotHostBuilder()
                            .WithProjectPath(projectPath)
                            .WithHeadless()
                            .Build());
                        break;
                    case "disposal":
                        host.Dispose();
                        host.Dispose();
                        Assert.Throws<ObjectDisposedException>(() =>
                        {
                            host.Iteration();
                        });
                        Assert.Throws<ObjectDisposedException>(() =>
                        {
                            _ = host.Instance;
                        });
                        Assert.Throws<ObjectDisposedException>(() =>
                        {
                            _ = host.SceneTree;
                        });
                        break;
                    case "shared-script-state":
                        var scene = host.SceneTree.CurrentScene;
                        Assert.NotNull(scene);
                        var ticker = scene.GetNode<Ticker>("Ticker");
                        var label = scene.GetNode<Godot.Label>("TargetLabel");
                        for (int frameCount = 1; frameCount <= 30; frameCount++)
                        {
                            Assert.False(host.Iteration());
                            Assert.Equal(frameCount, ticker.localAccumulator);
                            Assert.Equal(frameCount, Ticker.staticAccumulator);
                            label.Text = $"Frame: {frameCount}";
                            Assert.Equal($"Frame: {frameCount}", label.Text);
                        }
                        break;
                    default:
                        throw new ArgumentException($"Unknown test scenario: {scenario}");
                }
            }
            Console.WriteLine($"Passed: {scenario}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }
}
