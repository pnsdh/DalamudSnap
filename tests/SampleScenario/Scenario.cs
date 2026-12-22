using SamplePlugin;

/// <summary>The sample's window without its plugin's constructor, and a private field of it set.</summary>
public sealed class Scenario : SnapScenario
{
    private SoundWindow window = null!;

    public override void Setup(SnapHost host)
    {
        var plugin = host.Blank<Plugin>();
        host.Set(plugin, "Config", host.LoadConfig<Configuration>());
        host.Set(plugin, "Title", host.Service<Dalamud.Plugin.IDalamudPluginInterface>().UiBuilder.DefaultFontHandle);
        host.AddWindow("sound", window = new SoundWindow(plugin));
    }

    public override void Show(SnapHost host, string name, string part) => window.presses = part == "three" ? 3 : 0;
}
