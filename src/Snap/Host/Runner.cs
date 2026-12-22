using System.Diagnostics;
using System.Reflection;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DalamudSnap.Cli;
using DalamudSnap.Render;
using Lumina;

namespace DalamudSnap.Host;

/// <summary>The drawing process: stands up ImGui and the services, gets the plugin's windows, and takes the shots.</summary>
internal sealed unsafe class Runner(Job job)
{
    private const int Margin = 20;
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private FontSources fonts = null!;
    private SnapFontHandle[] standardFonts = [];
    private SnapHost host = null!;
    private SnapScenario? scenario;
    private readonly Dictionary<string, Window> windows = new(StringComparer.OrdinalIgnoreCase);
    private Vector2 screen = new(1600, 1000), mouse = new(-1000, -1000);
    private double drawing;
    private int frames;

    public int Run()
    {
        SnapLog.Verbose = job.Options.ContainsKey("verbose");
        var game = Game();
        Asserts.Watch(job.DalamudHome);
        Clock("game data");
        ImGui.CreateContext();
        var io = ImGui.GetIO();
        io.IniFilename = null;
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
        io.ConfigInputTextCursorBlink = false;

        float scale = float.TryParse(job.Options.GetValueOrDefault("scale") ?? Launcher.Setting(job, "GlobalUiScale"), out float s) && s > 0 ? s : 1f;
        var font = Launcher.Font(job);
        if (float.TryParse(job.Options.GetValueOrDefault("font-size"), out float px))
            font = font with { SizePx = px };
        fonts = new FontSources(Launcher.AssetDir(job), font, scale, new GameFonts(game), Launcher.IsKorean(job) || Launcher.Setting(job, "LanguageOverride") == "ko");
        SetHelper("GlobalScale", scale);
        io.FontGlobalScale = scale;
        var atlas = StandardFonts();
        Launcher.ApplyStyle(job);
        ProvideConfiguration(scale);

        host = new SnapHost(job, game);
        var plugin = Assembly.LoadFrom(Path.Combine(job.PluginDir, job.PluginAssembly + ".dll"));
        Services.Prepare(host, job, fonts, atlas, standardFonts, plugin, job.Options.GetValueOrDefault("internal-name") ?? job.PluginAssembly);
        BuildFonts();
        Clock("standard fonts");

        if (job.ScenarioAssembly is { } file)
        {
            // Static service members anywhere in the plugin are filled before the scenario touches it.
            foreach (var type in Services.Types(plugin).Where(t => !t.ContainsGenericParameters))
                host.Inject(type);
            StartScenario(Assembly.LoadFrom(file));
        }
        else
            StartPlugin(plugin);
        Clock("plugin");
        // A few frames first: some plugins make their windows, or their fonts, when they first draw.
        Frames(null, null, 3);
        FindWindows();
        Clock("first frames");
        foreach (string option in job.Options.Keys.Where(k => k is not ("scale" or "font-size" or "verbose" or "internal-name" or "background" or "list") && !host.Used(k) && scenario is null))
            Console.WriteLine($"  note: no setting is named {option}");
        Report("while starting");

        if (job.Options.ContainsKey("list") || windows.Count == 0 && job.Shots.Count == 0)
        {
            Console.WriteLine(windows.Count == 0 ? "no windows were found" : "windows:");
            foreach (var (name, window) in windows)
                Console.WriteLine($"  {name}  \"{Title(window)}\"");
            return windows.Count == 0 ? 1 : 0;
        }

        Directory.CreateDirectory(job.OutDir);
        var shots = job.Shots.Select(t => t.Split('=', 2)).Select(p => Shot.Parse(p[0], p[1])).ToList();
        if (shots.Count == 0)
            shots = windows.Keys.Select(n => Shot.Parse(n, n)).ToList();
        bool failed = false;
        foreach (var shot in shots)
        {
            try
            {
                Take(shot);
            }
            catch (SnapException ex)
            {
                Console.WriteLine($"{shot.Name}: {ex.Message}");
                failed = true;
            }
        }
        Console.Out.Flush();
        // Not through the finalizers: the plugin may have left threads, and ImGui's memory needs no tidying now.
        Environment.Exit(failed ? 1 : 0);
        return 0;
    }

    private static readonly Stopwatch Since = Stopwatch.StartNew();

    /// <summary>With --verbose, how long each part of a run takes.</summary>
    private static void Clock(string what)
    {
        if (SnapLog.Verbose)
            Console.WriteLine($"  [{Since.ElapsedMilliseconds,5} ms] {what}");
    }

    private GameData? Game()
    {
        if (job.GamePath is null)
        {
            SnapLog.Problem("the game was not found, so its icons, sheets and fonts are missing: pass --game <folder>");
            return null;
        }
        return new GameData(Path.Combine(job.GamePath, "sqpack"), new LuminaOptions
        {
            DefaultExcelLanguage = Launcher.IsKorean(job) ? Lumina.Data.Language.Korean : Lumina.Data.Language.English,
            PanicOnSheetChecksumMismatch = false,
        });
    }

    /// <summary>Dalamud's own four fonts, on the atlas ImGui itself uses.</summary>
    private SnapFontAtlas StandardFonts()
    {
        var atlas = new SnapFontAtlas(fonts, "Dalamud", true);
        float size = fonts.Default.SizePx;
        standardFonts =
        [
            (SnapFontHandle)atlas.NewDelegateFontHandle(e => { if (e is SnapToolkit { BuildStep: Dalamud.Interface.ManagedFontAtlas.FontAtlasBuildStep.PreBuild } tk) tk.AddDalamudDefaultFont(-1); }),
            (SnapFontHandle)atlas.NewDelegateFontHandle(e => { if (e is SnapToolkit { BuildStep: Dalamud.Interface.ManagedFontAtlas.FontAtlasBuildStep.PreBuild } tk) tk.AddFontAwesomeIconFont(new() { SizePx = size, GlyphMinAdvanceX = size, GlyphMaxAdvanceX = size }); }),
            (SnapFontHandle)atlas.NewDelegateFontHandle(e => { if (e is SnapToolkit { BuildStep: Dalamud.Interface.ManagedFontAtlas.FontAtlasBuildStep.PreBuild } tk) tk.AddDalamudAssetFont(Dalamud.DalamudAsset.InconsolataRegular, new() { SizePx = size }); }),
            (SnapFontHandle)atlas.NewDelegateFontHandle(e =>
            {
                if (e is not SnapToolkit tk)
                    return;
                if (tk.BuildStep == Dalamud.Interface.ManagedFontAtlas.FontAtlasBuildStep.PreBuild)
                    tk.AddFontAwesomeIconFont(new() { SizePx = size });
                else
                    tk.FitRatio(tk.Font);
            }),
        ];
        return atlas;
    }

    private void BuildFonts()
    {
        bool built = false;
        foreach (var atlas in fonts.Atlases.ToList())
            built |= atlas.BuildIfNeeded();
        if (!built)
            return;
        settled = false;
        Clock("fonts built");
        var io = ImGui.GetIO();
        io.Handle->Fonts = fonts.Atlases[0].ImAtlas.Handle;
        io.FontDefault = standardFonts[0].Font;
        var manager = typeof(IUiBuilder).Assembly.GetType("Dalamud.Interface.Internal.InterfaceManager")!;
        string[] names = ["DefaultFont", "IconFont", "MonoFont", "IconFontFixedWidth"];
        for (int i = 0; i < names.Length; i++)
            manager.GetField(Patcher.FontFieldPrefix + names[i])?.SetValue(null, standardFonts[i].Font);
    }

    /// <summary>Fonts changed this frame: a shot waits for the layout to follow.</summary>
    private bool settled;

    private static void SetHelper(string name, object value)
    {
        var type = typeof(ImGuiHelpers);
        if (type.GetProperty(name, Any)?.GetSetMethod(true) is { } set)
            set.Invoke(null, [value]);
        else
            foreach (var field in type.GetFields(Any).Where(f => f.FieldType == value.GetType() && !f.IsLiteral && f.Name.Contains(name, StringComparison.OrdinalIgnoreCase)))
                field.SetValue(null, value);
    }

    /// <summary>Dalamud's settings object, for its own helpers: no sounds, no fades (a shot would catch a window half faded in).</summary>
    private static void ProvideConfiguration(float scale)
    {
        var dalamud = typeof(IUiBuilder).Assembly;
        var type = dalamud.GetType("Dalamud.Configuration.Internal.DalamudConfiguration");
        if (type is null)
            return;
        SnapHost.Guard("Dalamud's settings", () =>
        {
            object configuration = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            foreach (var (name, value) in new (string, object)[]
                     { ("ReduceMotions", true), ("EnablePluginUISoundEffects", false), ("GlobalUiScale", scale), ("IsFocusManagementEnabled", false), ("LanguageOverride", "ko") })
                if (type.GetProperty(name, Any) is { SetMethod: not null } p)
                    p.SetValue(configuration, value);
            var service = dalamud.GetType("Dalamud.Service`1")!.MakeGenericType(type);
            service.GetMethod("Provide", Any)!.Invoke(null, [configuration]);
        });
    }

    // ── The plugin ──────────────────────────────────────────────────────────

    private void StartScenario(Assembly assembly)
    {
        var type = Services.Types(assembly).FirstOrDefault(t => typeof(SnapScenario).IsAssignableFrom(t) && !t.IsAbstract)
                   ?? throw new SnapException($"the scenario project has no class deriving from SnapScenario{string.Concat(SnapLog.Take().Select(p => "\n  " + p))}");
        scenario = (SnapScenario)Activator.CreateInstance(type, true)!;
        try
        {
            scenario.Setup(host);
        }
        catch (Exception ex)
        {
            throw new SnapException($"the scenario's Setup failed: {SnapLog.Short(ex)}");
        }
        foreach (var (name, window) in host.Named)
            windows[name] = window;
    }

    private void StartPlugin(Assembly assembly)
    {
        var type = Services.Types(assembly).FirstOrDefault(t => t is { IsClass: true, IsAbstract: false } && t.GetInterfaces().Any(i => i.Name is "IDalamudPlugin" or "IAsyncDalamudPlugin"))
                   ?? throw new SnapException($"{assembly.GetName().Name} has no plugin class");
        try
        {
            object plugin = host.Create(type);
            // Newer plugins do their starting in LoadAsync.
            if (type.GetInterfaces().FirstOrDefault(i => i.Name == "IAsyncDalamudPlugin")?.GetMethod("LoadAsync") is { } load
                && load.Invoke(plugin, [CancellationToken.None]) is Task loading && !loading.Wait(TimeSpan.FromSeconds(20)))
                SnapLog.Problem("the plugin's LoadAsync was still not done after 20 seconds");
        }
        catch (Exception ex)
        {
            // Often late enough that the windows exist.
            SnapLog.Problem($"the plugin did not start outside the game: {SnapLog.Short(ex)}\n      If its windows are missing or empty, write a scenario: snap init --scenario");
        }
    }

    private void FindWindows()
    {
        var all = typeof(WindowSystem).GetField(Patcher.WindowSystemsField)?.GetValue(null) as List<object>;
        foreach (var system in all?.OfType<WindowSystem>() ?? [])
            foreach (var window in system.Windows.OfType<Window>().Where(w => !windows.ContainsValue(w)))
            {
                string name = window.GetType().Name;
                for (int n = 2; windows.ContainsKey(name); n++)
                    name = $"{window.GetType().Name}{n}";
                windows[name] = window;
            }
    }

    private static string Title(Window window) => window.WindowName.Split("##")[0];

    private Window Find(string name)
    {
        FindWindows();
        if (windows.TryGetValue(name, out var window))
            return window;
        var close = windows.Where(w => w.Key.Contains(name, StringComparison.OrdinalIgnoreCase) || Title(w.Value).Contains(name, StringComparison.OrdinalIgnoreCase)).Select(w => w.Value).Distinct().ToList();
        return close.Count == 1 ? close[0] : throw new SnapException($"no window \"{name}\". There are: {string.Join(", ", windows.Keys)}");
    }

    // ── Shots ───────────────────────────────────────────────────────────────

    private void Take(Shot shot)
    {
        SnapLog.Take();
        mouse = new Vector2(-1000, -1000);
        var window = shot.Window.Equals(Shot.Screen, StringComparison.OrdinalIgnoreCase) ? null : Find(shot.Window);
        foreach (var other in windows.Values)
            other.IsOpen = other == window;
        if (scenario is not null)
            try
            {
                scenario.Show(host, shot.Window, shot.Part);
            }
            catch (Exception ex) when (ex is not SnapException)
            {
                throw new SnapException($"the scenario's Show failed: {SnapLog.Short(ex)}");
            }
        else if (shot.Part.Length > 0)
            throw new SnapException($"\"{shot.Part}\" needs a scenario: without one a shot can only click its way there");

        screen = shot.Size is { } size ? new Vector2(size.Width, size.Height) + (window is null ? Vector2.Zero : new Vector2(2 * Margin)) : new Vector2(window is null ? 1280 : 1600, window is null ? 720 : 1000);
        drawing = frames = 0;
        Frames(window, shot.Size, 40, place: true);
        if (window is not null && shot.Size is null)
        {
            // As large as it made itself: the picture is cut to it.
            var drawn = ImGuiP.FindWindowByName(window.WindowName);
            if (!drawn.IsNull)
                screen = Vector2.Clamp(drawn.Size + new Vector2(2 * Margin), new Vector2(120, 80), new Vector2(2400, 2000));
            Frames(window, null, 10, place: true);
        }
        Clock("frames");
        foreach (var (verb, argument) in shot.Actions)
            Act(shot, window, verb, argument);
        Save(shot.Name);
    }

    private void Act(Shot shot, Window? window, string verb, string argument)
    {
        var io = ImGui.GetIO();
        void Press(int button, int times)
        {
            for (int i = 0; i < times; i++)
            {
                io.AddMouseButtonEvent(button, true);
                Frames(window, shot.Size, 2);
                io.AddMouseButtonEvent(button, false);
                Frames(window, shot.Size, 2);
            }
            Frames(window, shot.Size, 30);
        }

        switch (verb.ToLowerInvariant())
        {
            case "click" or "rclick" or "dclick" or "hover":
                mouse = Point(argument);
                Frames(window, shot.Size, verb == "hover" ? 45 : 3);
                if (verb != "hover")
                    Press(verb == "rclick" ? 1 : 0, verb == "dclick" ? 2 : 1);
                break;
            case "drag":
                var ends = argument.Split('>');
                if (ends.Length != 2)
                    throw new SnapException("drag is written drag:from>to");
                Vector2 from = Point(ends[0]), to = Point(ends[1]);
                mouse = from;
                Frames(window, shot.Size, 3);
                io.AddMouseButtonEvent(0, true);
                for (int i = 1; i <= 10; i++)
                {
                    mouse = Vector2.Lerp(from, to, i / 10f);
                    Frames(window, shot.Size, 1);
                }
                io.AddMouseButtonEvent(0, false);
                Frames(window, shot.Size, 20);
                break;
            case "type":
                foreach (char c in argument)
                    io.AddInputCharacter(c);
                Frames(window, shot.Size, 30);
                break;
            case "key":
                var key = Enum.TryParse<ImGuiKey>(argument, true, out var k) ? k : throw new SnapException($"no key {argument}");
                io.AddKeyEvent(key, true);
                Frames(window, shot.Size, 2);
                io.AddKeyEvent(key, false);
                Frames(window, shot.Size, 20);
                break;
            case "wheel":
                // Where the mouse is, or over the middle when it is nowhere.
                if (mouse.X < 0)
                    mouse = screen * new Vector2(0.6f, 0.6f);
                float turns = float.Parse(argument, System.Globalization.CultureInfo.InvariantCulture);
                for (int i = 0; i < 8; i++)
                {
                    io.AddMouseWheelEvent(0, turns / 8);
                    Frames(window, shot.Size, 2);
                }
                Frames(window, shot.Size, 20);
                break;
            case "away":
                mouse = new Vector2(-1000, -1000);
                Frames(window, shot.Size, 30);
                break;
            case "wait":
                Frames(window, shot.Size, int.TryParse(argument, out int n) ? n : 60);
                break;
            case "until":
                var clock = Stopwatch.StartNew();
                while (!Read().Any(r => r.Visible && r.Text.Contains(argument, StringComparison.OrdinalIgnoreCase)))
                {
                    if (clock.Elapsed.TotalSeconds > 90)
                        throw new SnapException($"\"{argument}\" did not appear in 90 seconds");
                    Thread.Sleep(50);
                    Frames(window, shot.Size, 2);
                }
                Frames(window, shot.Size, 20);
                break;
            case "snap":
                Save($"{shot.Name}-{argument}");
                break;
            default:
                throw new SnapException($"no action \"{verb}\": there are click, dclick, rclick, hover, drag, type, key, wheel, away, wait, until and snap");
        }
    }

    private static List<TextRun> Read() => TextMap.Read(ImGui.GetDrawData());

    /// <summary>"x,y", or words on the picture: the middle of the text that says it (the last of several, or #n of them, from the top).</summary>
    private Vector2 Point(string where)
    {
        where = where.Trim();
        if (System.Text.RegularExpressions.Regex.Match(where, @"^(-?\d+(?:\.\d+)?),(-?\d+(?:\.\d+)?)$") is { Success: true } m)
            return new Vector2(float.Parse(m.Groups[1].Value), float.Parse(m.Groups[2].Value));
        int which = 0;
        if (System.Text.RegularExpressions.Regex.Match(where, @"#(\d+)$") is { Success: true } n)
        {
            which = int.Parse(n.Groups[1].Value);
            where = where[..n.Index];
        }
        var runs = Read().Where(r => r.Visible).ToList();
        static string Plain(string t) => t.Replace("\u25AA", "").Trim();
        var found = runs.Where(r => Plain(r.Text).Equals(where, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0)
            found = runs.Where(r => r.Text.Contains(where, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0)
            throw new SnapException($"\"{where}\" is not on the picture. It says: {string.Join(" | ", runs.Select(r => Plain(r.Text)).Where(t => t.Length > 0).Take(60))}");
        if (which > found.Count)
            throw new SnapException($"\"{where}\" is on the picture {found.Count} times");
        return which == 0 ? found.OrderBy(r => r.List).Last().Centre : found.OrderBy(r => r.Min.Y).ThenBy(r => r.Min.X).ElementAt(which - 1).Centre;
    }

    private void Frames(Window? window, (int Width, int Height)? size, int count, bool place = false)
    {
        for (int i = 0; i < count; i++)
        {
            BuildFonts();
            if (!settled)
            {
                // The first frames with new fonts measure anew.
                settled = true;
                count = Math.Max(count, i + 25);
            }
            Frame(window, size, place);
        }
    }

    private void Frame(Window? window, (int Width, int Height)? size, bool place)
    {
        var io = ImGui.GetIO();
        io.DisplaySize = screen;
        io.DeltaTime = 1 / 60f;
        io.AddFocusEvent(true);
        io.AddMousePosEvent(mouse.X, mouse.Y);
        ImGui.NewFrame();
        SetHelper("MainViewport", ImGui.GetMainViewport());
        if (window is not null && place)
        {
            ImGui.SetWindowPos(window.WindowName, new Vector2(Margin), ImGuiCond.Always);
            if (size is { } s)
                ImGui.SetWindowSize(window.WindowName, new Vector2(s.Width, s.Height), ImGuiCond.Always);
        }
        long start = Stopwatch.GetTimestamp();
        host.Raise<IFramework>("Update", host.Service<IFramework>());
        if (scenario is not null)
            SnapHost.Guard("the scenario's BeforeFrame", () => scenario.BeforeFrame(host));
        host.Raise<IUiBuilder>("Draw");
        host.DrawAdded();
        drawing += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        frames++;
        WindowErrors();
        // Whatever was left open, by an exception or for want of its other half, is closed and said.
        ImGuiP.ErrorCheckEndFrameRecover(Asserts.Recovered, null);
        ImGui.Render();
    }

    /// <summary>Dalamud keeps a window's exception to itself and draws a notice in its place: it is read out of the window.</summary>
    private static void WindowErrors()
    {
        foreach (var system in (typeof(WindowSystem).GetField(Patcher.WindowSystemsField)?.GetValue(null) as List<object> ?? []).OfType<WindowSystem>())
            // By what they hold, not by name: Dalamud renames its fields.
            foreach (var hosts in typeof(WindowSystem).GetFields(Any).Where(f => !f.IsStatic).Select(f => f.GetValue(system)).OfType<System.Collections.IList>())
                foreach (object host in hosts)
                    foreach (var field in host.GetType().GetFields(Any).Where(f => f.FieldType == typeof(Exception)))
                        if (field.GetValue(host) is Exception ex)
                            SnapLog.Problem($"drawing the window failed: {SnapLog.Short(ex)}");
    }

    private void Save(string name)
    {
        var back = job.Options.GetValueOrDefault("background") is { Length: 6 } b ? Convert.ToUInt32(b, 16) : 0x2A3833u;
        var data = ImGui.GetDrawData();
        string path = Path.Combine(job.OutDir, name + ".png");
        Rasterizer.Draw(data, (int)screen.X, (int)screen.Y, new Vector3((back >> 16 & 255) / 255f, (back >> 8 & 255) / 255f, (back & 255) / 255f)).SavePng(path);
        Clock("picture drawn");
        var text = TextMap.Read(data);
        var lines = new StringBuilder();
        foreach (var r in text.Where(r => r.Visible).OrderBy(r => r.List).ThenBy(r => MathF.Round(r.Min.Y / 6)).ThenBy(r => r.Min.X))
            lines.Append($"{r.Min.X:0},{r.Min.Y:0} {r.Max.X - r.Min.X:0}x{r.Max.Y - r.Min.Y:0}\t{r.Text}\n");
        File.WriteAllText(Path.Combine(job.OutDir, name + ".txt"), lines.ToString());
        Console.WriteLine($"{name}: {path} ({screen.X:0}x{screen.Y:0}, {drawing / Math.Max(1, frames):0.0} ms a frame)");
        foreach (string problem in TextMap.Problems(text, screen).Distinct().Take(12))
            Console.WriteLine($"  ! {problem}");
        Report(null);
    }

    private static void Report(string? when)
    {
        foreach (string problem in SnapLog.Take())
            Console.WriteLine($"  ! {(when is null ? "" : when + ": ")}{problem}");
    }
}
