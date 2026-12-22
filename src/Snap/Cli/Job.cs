using System.Text.Json;

namespace DalamudSnap.Cli;

/// <summary>What the command line hands to the drawing process.</summary>
internal sealed class Job
{
    public required string DalamudHome { get; init; }
    public required string PatchedDir { get; init; }
    public required string PluginDir { get; init; }
    public required string PluginAssembly { get; init; }
    public string? ScenarioDir { get; init; }
    public string? ScenarioAssembly { get; init; }

    /// <summary>The project the plugin came from: relative paths in options start here.</summary>
    public required string ProjectDir { get; init; }

    /// <summary>A scratch copy of the plugin's config folder; whatever the plugin writes goes here.</summary>
    public required string DataDir { get; init; }

    /// <summary>The launcher's own folder (%AppData%\XIVLauncherKR), read only.</summary>
    public required string LauncherDir { get; init; }
    public string? GamePath { get; init; }
    public required string OutDir { get; init; }
    public Dictionary<string, string> Options { get; init; } = [];
    public List<string> Shots { get; init; } = [];

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this));

    public static Job Load(string path) => JsonSerializer.Deserialize<Job>(File.ReadAllText(path)) ?? throw new SnapException("the job file is empty");
}

/// <summary>snap.json beside a project: which plugin, its scenario, and the shots with names.</summary>
internal sealed class ProjectFile
{
    /// <summary>The plugin's .csproj, from this file's folder.</summary>
    public string Plugin { get; set; } = "";

    /// <summary>The scenario's .csproj, from this file's folder; left out for a plugin that loads as it is.</summary>
    public string? Scenario { get; set; }

    /// <summary>The plugin's internal name, when it is not the assembly's name (its config folder is found by it).</summary>
    public string? InternalName { get; set; }

    /// <summary>Copy the plugin's real config and data for the run (never written back).</summary>
    public bool UseRealConfig { get; set; } = true;

    /// <summary>Folders (or files) of the plugin's data that need not be copied, from its config folder: logs, caches.</summary>
    public List<string> LeaveOut { get; set; } = [];

    public Dictionary<string, string> Options { get; set; } = [];

    /// <summary>Shots by name: "window@WxH+action+action".</summary>
    public Dictionary<string, string> Shots { get; set; } = [];

    public static ProjectFile Load(string path)
        => JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        }) ?? throw new SnapException($"{path} is empty");
}
