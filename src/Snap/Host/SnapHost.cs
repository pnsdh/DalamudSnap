using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud.Configuration;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DalamudSnap.Cli;
using Lumina;

namespace DalamudSnap.Host;

/// <summary>What a scenario works with: stand-ins for Dalamud's services, the game's data, and the windows to draw.</summary>
public sealed class SnapHost
{
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private readonly Job job;
    private readonly Dictionary<Type, object> services = [];
    private readonly WindowSystem windowSystem = new("snap");
    private readonly Dictionary<string, Window> named = new(StringComparer.OrdinalIgnoreCase);

    internal SnapHost(Job job, GameData? game)
    {
        this.job = job;
        GameData = game;
        Options = job.Options;
    }

    /// <summary>The options given on the command line (--set name=value) and in snap.json.</summary>
    public IReadOnlyDictionary<string, string> Options { get; }

    public string Option(string name, string fallback = "") => Options.GetValueOrDefault(name, fallback);

    /// <summary>The game's data; null when the game was not found.</summary>
    public GameData? GameData { get; }

    /// <summary>The plugin's config folder for this run: a copy, free to be written to.</summary>
    public string DataDir => job.DataDir;

    /// <summary>The plugin's config file for this run (Name.json), whether or not it exists.</summary>
    public string ConfigFile => Path.Combine(job.DataDir, "..", "config.json");

    /// <summary>The folder of snap.json, for files kept beside it.</summary>
    public string ProjectDir => job.ProjectDir;

    /// <summary>The plugin's real config folder. Read only: copy out of it, never write.</summary>
    public string RealDataDir(string pluginName) => Path.Combine(job.LauncherDir, "pluginConfigs", pluginName);

    /// <summary>The logged-in state and name the services answer with.</summary>
    public bool LoggedIn { get; set; } = true;

    // ── Services ────────────────────────────────────────────────────────────

    /// <summary>Dalamud's service of a type, as a stand-in (the same one every time).</summary>
    public T Service<T>() where T : class => (T)Service(typeof(T));

    public object Service(Type type)
    {
        if (!services.TryGetValue(type, out var service))
            services[type] = service = Fake.Of(type);
        return service;
    }

    /// <summary>Uses a real object for a service.</summary>
    public void Provide<T>(T service) where T : class => services[typeof(T)] = service;

    /// <summary>Answers one member of a service: <c>host.On&lt;IClientState&gt;("TerritoryType", (ushort)144)</c>.</summary>
    public void On<T>(string member, object? value) where T : class => (Fake.Behind(Service<T>()) ?? throw new SnapException($"{typeof(T).Name} is a real object here")).On(member, value);

    public void On<T>(string member, Fake.Answer answer) where T : class => (Fake.Behind(Service<T>()) ?? throw new SnapException($"{typeof(T).Name} is a real object here")).On(member, answer);

    /// <summary>Raises an event of a service, such as IFramework's Update.</summary>
    public void Raise<T>(string name, params object?[] args) where T : class
    {
        if (Fake.Behind(Service<T>()) is not { } fake)
            return;
        foreach (var handler in fake.Handlers(name).ToList())
            Guard($"{typeof(T).Name}.{name}", () => handler.DynamicInvoke(args));
    }

    // ── Objects ─────────────────────────────────────────────────────────────

    /// <summary>Fills an object's (or, with <paramref name="target"/> null, a type's static) [PluginService] members.</summary>
    public void Inject(Type type, object? target = null, params object[] extra)
    {
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            foreach (var p in t.GetProperties(Any).Where(p => p.GetCustomAttribute<PluginServiceAttribute>() is not null))
                if (p.GetMethod!.IsStatic || target is not null)
                    Set(p.GetMethod.IsStatic ? null : target, t, p.Name, extra.FirstOrDefault(p.PropertyType.IsInstanceOfType) ?? Service(p.PropertyType));
            foreach (var f in t.GetFields(Any).Where(f => f.GetCustomAttribute<PluginServiceAttribute>() is not null))
                if (f.IsStatic || target is not null)
                    f.SetValue(f.IsStatic ? null : target, extra.FirstOrDefault(f.FieldType.IsInstanceOfType) ?? Service(f.FieldType));
        }
    }

    /// <summary>Makes an object as Dalamud does: services for its constructor's parameters and its [PluginService] members.</summary>
    public object Create(Type type, params object[] extra)
    {
        Inject(type, null, extra);
        var constructor = type.GetConstructors(Any).Where(c => !c.IsStatic).OrderByDescending(c => c.GetParameters().Length).FirstOrDefault() ?? throw new SnapException($"{type.Name} has no constructor");
        object made = RuntimeHelpers.GetUninitializedObject(type);
        Inject(type, made, extra);
        constructor.Invoke(made, constructor.GetParameters().Select(p => extra.FirstOrDefault(p.ParameterType.IsInstanceOfType)
            ?? (p.HasDefaultValue ? p.DefaultValue : p.ParameterType.IsInterface ? Service(p.ParameterType) : null)).ToArray());
        return made;
    }

    public T Create<T>(params object[] extra) where T : class => (T)Create(typeof(T), extra);

    /// <summary>
    /// An object whose constructor did not run, for a type that would reach into the game: give it what the windows read
    /// with <see cref="Set(object, string, object?)"/>. Its static [PluginService] members are filled.
    /// </summary>
    public T Blank<T>() where T : class
    {
        Inject(typeof(T));
        return (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    }

    /// <summary>Puts a value in a field or property, whatever its access; a get-only property is set through its field.</summary>
    public void Set(object target, string name, object? value) => Set(target, target.GetType(), name, value);

    public void SetStatic(Type type, string name, object? value) => Set(null, type, name, value);

    private static void Set(object? target, Type type, string name, object? value)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if ((t.GetField($"<{name}>k__BackingField", Any) ?? t.GetField(name, Any)) is { } field)
            {
                field.SetValue(field.IsStatic ? null : target, value);
                return;
            }
            if (t.GetProperty(name, Any) is { SetMethod: { } set })
            {
                set.Invoke(set.IsStatic ? null : target, [value]);
                return;
            }
        }
        throw new SnapException($"{type.Name} has no {name}");
    }

    /// <summary>The value of a field or property, whatever its access.</summary>
    public static object? Get(object target, string name)
    {
        for (var t = target.GetType(); t is not null; t = t.BaseType)
        {
            if (t.GetProperty(name, Any) is { GetMethod: { } get })
                return get.Invoke(target, null);
            if (t.GetField(name, Any) is { } field)
                return field.GetValue(target);
        }
        throw new SnapException($"{target.GetType().Name} has no {name}");
    }

    /// <summary>
    /// The plugin's configuration from this run's copy of the real file (or a new one), with every option whose name is one
    /// of its properties put in: --set TextScale=1.4.
    /// </summary>
    public T LoadConfig<T>() where T : class, IPluginConfiguration, new() => (T)LoadConfig(typeof(T));

    internal IPluginConfiguration LoadConfig(Type type)
    {
        object? config = null;
        if (File.Exists(ConfigFile))
            Guard("reading the config", () => config = Newtonsoft.Json.JsonConvert.DeserializeObject(File.ReadAllText(ConfigFile), type,
                new Newtonsoft.Json.JsonSerializerSettings { TypeNameHandling = Newtonsoft.Json.TypeNameHandling.Objects }));
        config ??= Activator.CreateInstance(type, true)!;
        ApplyOptions(config);
        return (IPluginConfiguration)config;
    }

    /// <summary>Puts the options named like a settable property of <paramref name="target"/> into it.</summary>
    public void ApplyOptions(object target)
    {
        foreach (var (name, text) in Options)
        {
            var property = target.GetType().GetProperties().FirstOrDefault(p => p.CanWrite && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (property is null)
                continue;
            usedOptions.Add(name);
            property.SetValue(target, Parse(text, property.PropertyType));
        }
    }

    private readonly HashSet<string> usedOptions = new(StringComparer.OrdinalIgnoreCase);
    internal bool Used(string option) => usedOptions.Contains(option);

    private static object Parse(string text, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum)
            return Enum.Parse(type, text, true);
        // A colour as RRGGBB, or four numbers.
        if (type == typeof(Vector4))
        {
            if (text.Contains(',') && text.Split(',').Select(float.Parse).ToArray() is { Length: 4 } v)
                return new Vector4(v[0], v[1], v[2], v[3]);
            uint c = Convert.ToUInt32(text.TrimStart('#'), 16);
            return new Vector4((c >> 16 & 255) / 255f, (c >> 8 & 255) / 255f, (c & 255) / 255f, 1f);
        }
        return Convert.ChangeType(text, type, System.Globalization.CultureInfo.InvariantCulture);
    }

    // ── Windows ─────────────────────────────────────────────────────────────

    /// <summary>A window to draw, under the name shots use for it.</summary>
    public void AddWindow(string name, Window window)
    {
        named[name] = window;
        if (!windowSystem.Windows.Contains(window))
            windowSystem.AddWindow(window);
    }

    /// <summary>Drawing that is not in a window (an overlay): called each frame, after the windows.</summary>
    public void AddDrawing(Action draw) => drawings.Add(draw);

    private readonly List<Action> drawings = [];

    internal IReadOnlyDictionary<string, Window> Named => named;

    internal void DrawAdded()
    {
        if (named.Count > 0)
            Guard("drawing the windows", windowSystem.Draw);
        foreach (var draw in drawings)
            Guard("drawing", draw);
    }

    internal static void Guard(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            SnapLog.Problem($"{what}: {SnapLog.Short(ex)}");
        }
    }
}
