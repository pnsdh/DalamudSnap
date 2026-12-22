using Dalamud;
using Dalamud.Interface.GameFonts;
using DalamudSnap.Cli;
using Newtonsoft.Json.Linq;

namespace DalamudSnap.Host;

/// <summary>What the user set in Dalamud itself (font, scale, style, language), read from the launcher's folder and never written.</summary>
internal static class Launcher
{
    private static JObject? config;

    public static JObject Config(Job job)
    {
        if (config is not null)
            return config;
        string path = Path.Combine(job.LauncherDir, "dalamudConfig.json");
        try
        {
            return config = File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : [];
        }
        catch (Exception ex)
        {
            SnapLog.Problem($"Dalamud's settings could not be read: {ex.Message}");
            return config = [];
        }
    }

    public static string? Setting(Job job, string name) => Config(job)[name] is JValue { Value: not null } v ? v.ToString() : null;

    public static bool IsKorean(Job job) => Path.GetFileName(job.LauncherDir).Contains("KR", StringComparison.OrdinalIgnoreCase);

    public static string AssetDir(Job job)
    {
        string root = Path.Combine(job.LauncherDir, "dalamudAssets"), dev = Path.Combine(root, "dev");
        bool Whole(string d) => File.Exists(Path.Combine(d, "UIRes", "NotoSansCJK-Regular.ttc"));
        if (Whole(dev))
            return dev;
        return Directory.Exists(root) ? Directory.GetDirectories(root).Where(Whole).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault() ?? dev : dev;
    }

    /// <summary>The default font as chosen in Dalamud's settings; Noto Sans at 16px when it is something snap does not know.</summary>
    public static DefaultFont Font(Job job)
    {
        if (Config(job)["DefaultFontSpec"] is not JObject spec)
            return DefaultFont.Fallback;
        float size = spec.Value<float?>("SizePx") ?? 16f;
        var id = spec["FontId"] as JObject;
        string kind = id?.Value<string>("$type") ?? "";
        var found = DefaultFont.Fallback with { SizePx = size, FontNo = spec.Value<int?>("FontNo") ?? 0 };
        if (kind.Contains("DalamudAssetFont") && id!.Value<int?>("Asset") is { } asset)
            return found with { Asset = (DalamudAsset)asset };
        if (kind.Contains("GameFont") && id!.Value<int?>("GameFontFamily") is { } family)
            return found with { Game = (GameFontFamily)family };
        if (id?.Value<string>("Path") is { } path && File.Exists(path))
            return found with { File = path };
        return found;
    }

    /// <summary>Puts the colours and shapes of the style chosen in Dalamud on ImGui, or Dalamud's standard one.</summary>
    public static void ApplyStyle(Job job)
    {
        string chosen = Setting(job, "ChosenStyle") ?? "";
        Dalamud.Interface.Style.StyleModel style = Dalamud.Interface.Style.StyleModelV1.DalamudStandard;
        if ((Config(job)["SavedStylesVersioned"] as JObject)?["$values"] is JArray styles)
            foreach (var saved in styles.OfType<JObject>())
                if (saved.Properties().Any(p => p.Name.Equals("name", StringComparison.OrdinalIgnoreCase) && (string?)p.Value == chosen))
                    SnapHost.Guard("Dalamud's style", () => style = saved.ToObject<Dalamud.Interface.Style.StyleModelV1>(
                        Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings { TypeNameHandling = Newtonsoft.Json.TypeNameHandling.Objects }))!);
        style.Apply();
    }
}
