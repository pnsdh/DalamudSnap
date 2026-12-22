using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using DalamudSnap.Cli;

namespace DalamudSnap;

/// <summary>
/// snap: draws a Dalamud plugin's UI to pictures, with no game running. The command line builds the plugin into a folder
/// of its own and starts itself again as the drawing process, which loads the plugin and stands in for Dalamud.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            if (args is ["__draw", var job])
                return Draw(job);
            return Commands.Run(args);
        }
        catch (SnapException ex)
        {
            Console.Error.WriteLine($"snap: {ex.Message}");
            return 2;
        }
    }

    private static int Draw(string jobFile)
    {
        var job = Job.Load(jobFile);
        // Dalamud (the patched copy first), then the plugin and its libraries, then the scenario.
        string[] folders = [job.PatchedDir, job.PluginDir, job.ScenarioDir ?? job.PluginDir, job.DalamudHome];
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            foreach (string folder in folders)
            {
                string path = Path.Combine(folder, name.Name + ".dll");
                if (File.Exists(path))
                    return context.LoadFromAssemblyPath(path);
            }
            return null;
        };
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
        {
            foreach (string folder in folders)
                foreach (string file in new[] { name, name + ".dll" })
                    if (File.Exists(Path.Combine(folder, file)))
                        return System.Runtime.InteropServices.NativeLibrary.Load(Path.Combine(folder, file));
            return 0;
        };
        return Start(job);
    }

    // On its own, so nothing of Dalamud is asked for before the folders above are known.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Start(Job job) => new Host.Runner(job).Run();
}

/// <summary>Something the person or agent running snap can act on: said without a stack trace.</summary>
public sealed class SnapException(string message) : Exception(message);
