using {{Plugin}};

/// <summary>Gets the plugin's windows on screen without the game. See DalamudSnap's README for what the host offers.</summary>
public sealed class Scenario : SnapScenario
{
    public override void Setup(SnapHost host)
    {
        // The plugin object without its constructor, given only what the windows read:
        //   var plugin = host.Blank<Plugin>();
        //   host.Set(plugin, "Config", host.LoadConfig<Configuration>());
        //   host.AddWindow("main", new MainWindow(plugin));
        throw new SnapException("fill in Setup in Scenario.cs");
    }

    public override void Show(SnapHost host, string window, string part)
    {
        // "main:settings" comes here as window "main", part "settings".
    }
}
