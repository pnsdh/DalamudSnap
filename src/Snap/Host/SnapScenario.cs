namespace DalamudSnap.Host;

/// <summary>
/// How to get a plugin's UI on screen when it cannot simply be started: build the objects its windows need, with whatever
/// data makes the picture worth looking at. A scenario project holds one of these; everything in the plugin is open to it,
/// internal and private included.
/// </summary>
public abstract class SnapScenario
{
    /// <summary>Makes the plugin's objects and hands its windows over: <c>host.AddWindow("main", window)</c>.</summary>
    public abstract void Setup(SnapHost host);

    /// <summary>
    /// Gets a window ready for one shot: "main:records" asks for window "main" with <paramref name="part"/> "records" (a
    /// page, a tab, an item to select). Called before the shot's first frame.
    /// </summary>
    public virtual void Show(SnapHost host, string window, string part)
    {
        if (part.Length > 0)
            throw new SnapException($"this scenario does not know \"{part}\": override Show");
    }

    /// <summary>Before every frame, inside ImGui's frame: for what a plugin does at the start of its draw.</summary>
    public virtual void BeforeFrame(SnapHost host)
    {
    }
}
