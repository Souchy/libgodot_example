using System;
using System.Diagnostics;
using System.IO;
using Godot;
using LibGodot;

namespace DriverCS;

class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "example", "project", "project.godot")))
            directory = directory.Parent;
        if (directory == null)
            throw new DirectoryNotFoundException("Unable to find the example Godot project.");

        System.Environment.CurrentDirectory = directory.FullName;
        
        Console.WriteLine("Starting Godot instance...");

        string projectPath = Path.GetFullPath(Path.Combine("example", "project"));
        var builder = new GodotHostBuilder()
            .WithProjectPath(projectPath);
        using var host = builder.Build();
        host.Start();

        Console.WriteLine("Godot started successfully!");

        SceneTree tree = host.SceneTree;

        // Get the current scene
        Node? currentScene = tree.CurrentScene;
        if (currentScene == null)
        {
            Console.Error.WriteLine("No current scene loaded");
            return 1;
        }

        // Find the TargetLabel node
        Label? targetLabel = currentScene.GetNode<Label>("TargetLabel");
        if (targetLabel == null)
        {
            Console.Error.WriteLine("TargetLabel not found in scene");
            return 1;
        }
        
        // Find the Ticker node
        // This is here to demonstrate that we can access C# stuff properly
        Ticker? ticker = currentScene.GetNode<Ticker>("Ticker");
        if (ticker == null)
        {
            Console.Error.WriteLine("Ticker not found in scene");
            return 1;
        }

        // Run for 10 seconds, updating the label text each frame
        Stopwatch stopwatch = Stopwatch.StartNew();
        int frameCount = 0;
        int mismatchCount = 0;

        while (!host.Iteration())
        {
            double secondsRemaining = 10.0 - stopwatch.Elapsed.TotalSeconds;

            if (secondsRemaining <= 0)
                break;

            frameCount++;

            string match;
            if (ticker.localAccumulator == frameCount && Ticker.staticAccumulator == frameCount)
            {
                match = "(matches!)";
            }
            else
            {
                mismatchCount++;
                match = "(does not match! something is broken)";
            }
            targetLabel.Text = $"Frame: {frameCount} - Ticker values {ticker.localAccumulator} and {Ticker.staticAccumulator} {match} - Shutting down in {secondsRemaining:F2} seconds";
        }

        Console.WriteLine("Godot running complete.");
        Console.WriteLine($"Processed {frameCount} frames; counter mismatches: {mismatchCount}.");

        // Clean up
        host.Dispose();
        Console.WriteLine("Godot instance destroyed.");

        return frameCount > 0 && mismatchCount == 0 ? 0 : 1;
    }
}
