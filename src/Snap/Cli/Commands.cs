using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using DalamudSnap.Render;

namespace DalamudSnap.Cli;

internal static class Commands
{
    private const string Help = """
        snap: draws a Dalamud plugin's UI to pictures, without the game.

          snap run [shot ...]          build the plugin and take the shots (all of snap.json's, or those named)
          snap windows                 the windows the plugin has
          snap compare <label> <label> two runs side by side, with what changed
          snap sheet [label]           all pictures of a run on one
          snap init [plugin.csproj]    make snap.json (--scenario: and a scenario to fill in)
          snap clean                   throw away this project's working files

        A shot is a name from snap.json, or name=window:part@WxH+action+action
          actions: click:Save  click:120,300  dclick:  rclick:  hover:  drag:a>b  type:text  key:Enter  wheel:-3
                   away  wait:60  until:Done  snap:halfway

        Options
          --label <name>      keep the pictures under this name (default: last)
          --set <name>=<v>    a setting of the plugin's config, or an option the scenario reads
          --scale <x>         Dalamud's global scale     --font-size <px>  its default font size
          --plugin <csproj>   a project without snap.json
          --project <path>    where snap.json is         --game <folder>   the game's "game" folder
          --no-build          use the last build         --verbose         print all the plugin logs
          --background <rrggbb>
        """;

    public static int Run(string[] args)
    {
        var words = new List<string>();
        var options = new Dictionary<string, string>();
        var settings = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (!a.StartsWith("--"))
            {
                words.Add(a);
                continue;
            }
            string name = a[2..], value = "1";
            if (name.IndexOf('=') is > 0 and var at)
                (name, value) = (name[..at], name[(at + 1)..]);
            else if (name is "label" or "set" or "scale" or "font-size" or "plugin" or "project" or "game" or "background")
                value = i + 1 < args.Length ? args[++i] : throw new SnapException($"--{name} needs a value");
            if (name == "set")
            {
                var pair = value.Split('=', 2);
                settings[pair[0]] = pair.Length > 1 ? pair[1] : "true";
            }
            else
                options[name] = value;
        }
        string command = words.Count > 0 ? words[0] : "help";
        var rest = words.Skip(1).ToList();
        return command switch
        {
            "run" => Shoot(rest, options, settings, false),
            "windows" => Shoot([], options, settings, true),
            "compare" => Compare(rest, options),
            "sheet" => Sheet(rest, options),
            "init" => Init(rest, options),
            "clean" => Clean(options),
            _ => Usage(command),
        };
    }

    private static int Usage(string command)
    {
        Console.WriteLine(Help);
        return command is "help" ? 0 : 2;
    }

    // ── Where things are ────────────────────────────────────────────────────

    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DalamudSnap");
    private static string SnapHome => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));

    private sealed record Project(ProjectFile File, string Dir, string Work);

    private static Project FindProject(Dictionary<string, string> options)
    {
        if (options.TryGetValue("plugin", out var plugin))
        {
            string full = Path.GetFullPath(plugin);
            if (!File.Exists(full))
                throw new SnapException($"no project {full}");
            return new Project(new ProjectFile { Plugin = full }, Path.GetDirectoryName(full)!, WorkOf(full));
        }
        string start = Path.GetFullPath(options.GetValueOrDefault("project", "."));
        if (File.Exists(start))
            return new Project(ProjectFile.Load(start), Path.GetDirectoryName(start)!, WorkOf(start));
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            foreach (string place in new[] { "snap.json", "snap/snap.json", "tools/snap/snap.json" })
                if (Path.Combine(dir.FullName, place) is var file && File.Exists(file))
                    return new Project(ProjectFile.Load(file), Path.GetDirectoryName(Path.GetFullPath(file))!, WorkOf(Path.GetFullPath(file)));
        throw new SnapException("no snap.json here or above. Make one with: snap init <plugin.csproj>");
    }

    /// <summary>A project's own working folder, outside its repository.</summary>
    private static string WorkOf(string path)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..8];
        var dir = new DirectoryInfo(Path.GetDirectoryName(path)!);
        while (dir.Name is "snap" or "tools" or "src" && dir.Parent is { } parent)
            dir = parent;
        return Path.Combine(Root, "work", $"{dir.Name}-{hash}");
    }

    private static string DalamudHome()
    {
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (string? place in new[] { Environment.GetEnvironmentVariable("DALAMUD_HOME"), Path.Combine(roaming, "XIVLauncherKR", "addon", "Hooks", "dev"), Path.Combine(roaming, "XIVLauncher", "addon", "Hooks", "dev") })
            if (place is { Length: > 0 } && File.Exists(Path.Combine(place, "Dalamud.dll")))
                return Path.GetFullPath(place);
        throw new SnapException("no Dalamud was found. Start the game once through the launcher, or set DALAMUD_HOME.");
    }

    /// <summary>The launcher's folder a Dalamud is in: %AppData%\XIVLauncherKR for ...\XIVLauncherKR\addon\Hooks\dev.</summary>
    private static string LauncherDir(string dalamudHome)
    {
        for (var dir = new DirectoryInfo(dalamudHome); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "dalamudConfig.json")))
                return dir.FullName;
        return Path.GetFullPath(Path.Combine(dalamudHome, "..", "..", ".."));
    }

    private static string? GamePath(string? given, string launcherDir)
    {
        bool Is(string? p) => p is { Length: > 0 } && Directory.Exists(Path.Combine(p, "sqpack"));
        if (given is not null)
            return Is(given) ? given : Is(Path.Combine(given, "game")) ? Path.Combine(given, "game") : throw new SnapException($"no game in {given}");
        // The launcher's own note of it.
        var candidates = new List<string>();
        foreach (string file in new[] { "launcherConfigV3.json", "launcherConfigV2.json" })
            if (Path.Combine(launcherDir, file) is var path && File.Exists(path))
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(path), "\"GamePath\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""))
                    candidates.Add(System.Text.RegularExpressions.Regex.Unescape(m.Groups[1].Value));
        string x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        candidates.Add(Path.Combine(x86, launcherDir.Contains("KR") ? "FINAL FANTASY XIV - KOREA" : @"SquareEnix\FINAL FANTASY XIV - A Realm Reborn"));
        return candidates.SelectMany(c => new[] { c, Path.Combine(c, "game") }).FirstOrDefault(Is);
    }

    // ── run, windows ────────────────────────────────────────────────────────

    private static int Shoot(List<string> asked, Dictionary<string, string> options, Dictionary<string, string> settings, bool list)
    {
        var project = FindProject(options);
        string home = DalamudHome(), launcher = LauncherDir(home);
        string plugin = Path.GetFullPath(Path.Combine(project.Dir, project.File.Plugin));
        if (!File.Exists(plugin))
            throw new SnapException($"snap.json names a plugin that is not there: {plugin}");
        string pluginDir = Path.Combine(project.Work, "plugin"), scenarioDir = Path.Combine(project.Work, "scenario");
        string name = AssemblyName(plugin);
        string? scenario = project.File.Scenario is { } s ? Path.GetFullPath(Path.Combine(project.Dir, s)) : null;
        if (!options.ContainsKey("no-build"))
        {
            // Never the project's own output: for a dev plugin that is the folder the game loads from.
            Build(plugin, pluginDir, home, []);
            if (scenario is not null)
                Build(scenario, scenarioDir, home,
                    [$"-p:SnapHome={SnapHome}", $"-p:SnapPluginDir={pluginDir}", $"-p:SnapPluginAssembly={name}", $"-p:BaseIntermediateOutputPath={Path.Combine(project.Work, "obj")}\\"]);
        }
        if (!File.Exists(Path.Combine(pluginDir, name + ".dll")))
            throw new SnapException($"the build made no {name}.dll in {pluginDir}");

        var all = new Dictionary<string, string>(project.File.Options);
        foreach (var (key, value) in settings)
            all[key] = value;
        foreach (string key in new[] { "scale", "font-size", "background", "verbose" })
            if (options.TryGetValue(key, out var value))
                all[key] = value;
        if (list)
            all["list"] = "1";
        string internalName = all["internal-name"] = project.File.InternalName ?? name;

        string patched = Patcher.Prepare(home, Root), output = Path.Combine(project.Work, "out", options.GetValueOrDefault("label", "last"));
        string root = Path.Combine(project.Work, "runs");
        Remove(root);
        var shots = list ? [] : Shots(asked, project.File);
        if (!list)
            ForgetPictures(output, shots, asked.Count == 0);

        Job JobFor(int run, List<string> these) => new()
        {
            DalamudHome = home,
            PatchedDir = patched,
            PluginDir = pluginDir,
            PluginAssembly = name,
            ScenarioDir = scenario is null ? null : scenarioDir,
            ScenarioAssembly = scenario is null ? null : Path.Combine(scenarioDir, "SnapScenario.dll"),
            ProjectDir = project.Dir,
            DataDir = CopyData(project, launcher, internalName, Path.Combine(root, run.ToString())),
            LauncherDir = launcher,
            GamePath = GamePath(options.GetValueOrDefault("game"), launcher),
            OutDir = output,
            Options = all,
            Shots = these,
        };

        // Each shot in a process of its own, a few at once: what one presses or types is never there in the next, and
        // a shot looks the same alone as among others. With no shots named there is one run, of every window.
        var runs = shots.Count == 0 ? [[]] : shots.Select(s => new List<string> { s }).ToList();
        var said = new string[runs.Count];
        int code = 0;
        Parallel.For(0, runs.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) }, i =>
        {
            var job = JobFor(i, runs[i]);
            string file = Path.Combine(root, $"{i}.json");
            job.Save(file);
            var lines = new StringBuilder();
            int result = Start(Environment.ProcessPath!, ["__draw", file], home, line => lines.AppendLine(line));
            if (result != 0)
                Interlocked.Exchange(ref code, result == Crashed ? 1 : result);
            if (result == Crashed)
                lines.AppendLine($"{(runs[i].Count > 0 ? runs[i][0].Split('=')[0] + ": " : "")}the plugin reached into the game's memory, which is not there, and the run ended. Its windows need a scenario: snap init --scenario");
            said[i] = lines.ToString();
        });
        // What every shot says of the plugin's start is said once.
        var seen = new HashSet<string>();
        foreach (string text in said)
            foreach (string note in System.Text.RegularExpressions.Regex.Split(text.ReplaceLineEndings("\n").TrimEnd('\n'), @"\n(?!      )").Where(n => n.Length > 0))
                if (!note.Contains("while starting") && !note.StartsWith("  note:") || seen.Add(note))
                    Console.WriteLine(note);
        Remove(root);
        return code;
    }

    private const int Crashed = unchecked((int)0xC0000005);

    private static void Remove(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch (IOException)
        {
            // Something of it is still open; the next run takes it away.
        }
    }

    /// <summary>Pictures about to be taken again go first, so a shot that fails leaves no old picture that looks like its result.</summary>
    private static void ForgetPictures(string output, List<string> shots, bool everything)
    {
        if (!Directory.Exists(output))
            return;
        foreach (string file in Directory.GetFiles(output))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (everything || name.StartsWith("sheet") || shots.Any(s => name == s.Split('=')[0] || name.StartsWith(s.Split('=')[0] + "-")))
                File.Delete(file);
        }
    }

    private static List<string> Shots(List<string> asked, ProjectFile file)
    {
        if (asked.Count == 0)
            return file.Shots.Select(s => $"{s.Key}={s.Value}").ToList();
        return asked.Select(a => a.Contains('=') ? a : file.Shots.TryGetValue(a, out var text) ? $"{a}={text}"
            : throw new SnapException($"no shot \"{a}\" in snap.json{(file.Shots.Count > 0 ? ": there are " + string.Join(", ", file.Shots.Keys) : "")}. A new one is written name=window@WxH")).ToList();
    }

    private static string AssemblyName(string project)
    {
        var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(project), @"<AssemblyName>\s*([^<$]+?)\s*</AssemblyName>");
        return m.Success ? m.Groups[1].Value : Path.GetFileNameWithoutExtension(project);
    }

    /// <summary>The plugin's config and data as they are now, in a folder it may write to; the real ones are only read.</summary>
    private static string CopyData(Project project, string launcher, string internalName, string root)
    {
        string data = Path.Combine(root, internalName);
        Directory.CreateDirectory(data);
        if (!project.File.UseRealConfig)
            return data;
        string real = Path.Combine(launcher, "pluginConfigs");
        if (File.Exists(Path.Combine(real, internalName + ".json")))
            File.Copy(Path.Combine(real, internalName + ".json"), Path.Combine(root, "config.json"));
        // Large files (logs, databases, captures) are left out: a scenario that wants one reads it from RealDataDir.
        if (Path.Combine(real, internalName) is var from && Directory.Exists(from))
            foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Where(f => new FileInfo(f).Length < 300_000 && !f.EndsWith(".gz")
                         && !project.File.LeaveOut.Any(l => Path.GetRelativePath(from, f).StartsWith(l, StringComparison.OrdinalIgnoreCase))).Take(3000))
            {
                string to = Path.Combine(data, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                try
                {
                    File.Copy(file, to);
                }
                catch (IOException)
                {
                    // In use by the game: the run does without it.
                }
            }
        return data;
    }

    private static void Build(string project, string output, string dalamudHome, string[] properties)
    {
        var said = new StringBuilder();
        int code = Start("dotnet", ["build", project, "-c", "Debug", "-o", output, "-v", "q", "-nologo", "-clp:NoSummary", .. properties], dalamudHome, line => said.AppendLine(line));
        if (code == 0)
            return;
        var errors = said.ToString().Split('\n').Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).Select(l => System.Text.RegularExpressions.Regex.Replace(l.Trim(), @"\s*\[[^\]]+\]$", "")).Distinct().Take(20);
        throw new SnapException($"{Path.GetFileName(project)} does not build:\n  {string.Join("\n  ", errors)}");
    }

    private static int Start(string file, string[] args, string dalamudHome, Action<string>? output)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = output is not null, RedirectStandardError = output is not null };
        foreach (string a in args)
            info.ArgumentList.Add(a);
        if (output is not null)
            info.StandardOutputEncoding = info.StandardErrorEncoding = Encoding.UTF8;
        info.Environment["DALAMUD_HOME"] = dalamudHome;
        info.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        using var process = Process.Start(info) ?? throw new SnapException($"could not start {file}");
        if (output is not null)
        {
            process.OutputDataReceived += (_, e) => { if (e.Data is { } line) lock (output) output(line); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) lock (output) output(line); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        process.WaitForExit();
        return process.ExitCode;
    }

    // ── compare, sheet ──────────────────────────────────────────────────────

    private static int Compare(List<string> labels, Dictionary<string, string> options)
    {
        if (labels.Count != 2)
            throw new SnapException("snap compare <before> <after>");
        string root = Path.Combine(FindProject(options).Work, "out");
        string before = Path.Combine(root, labels[0]), after = Path.Combine(root, labels[1]), output = Path.Combine(root, $"{labels[0]}-{labels[1]}");
        foreach (string dir in new[] { before, after })
            if (!Directory.Exists(dir))
                throw new SnapException($"no run is labelled {Path.GetFileName(dir)}");
        Directory.CreateDirectory(output);
        foreach (string file in Directory.GetFiles(after, "*.png").Order())
        {
            string name = Path.GetFileName(file), old = Path.Combine(before, name);
            if (!File.Exists(old))
            {
                Console.WriteLine($"{name}: new");
                continue;
            }
            Texture a = Read(old), b = Read(file);
            double changed = Pictures.Changed(a, b);
            if (changed == 0)
            {
                Console.WriteLine($"{name}: the same");
                continue;
            }
            string to = Path.Combine(output, name);
            Pictures.Sheet([a, b], 2, 1f).SavePng(to);
            Console.WriteLine($"{name}: {changed * 100:0.0}% changed, {to}");
        }
        return 0;
    }

    private static int Sheet(List<string> labels, Dictionary<string, string> options)
    {
        string dir = Path.Combine(FindProject(options).Work, "out", labels.FirstOrDefault() ?? options.GetValueOrDefault("label", "last"));
        var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.png").Where(f => !Path.GetFileName(f).StartsWith("sheet")).Order().ToList() : [];
        if (files.Count == 0)
            throw new SnapException($"no pictures in {dir}");
        // Six to a sheet, so the text on it can still be read.
        int number = 0;
        foreach (var some in files.Chunk(6))
        {
            string to = Path.Combine(dir, files.Count > 6 ? $"sheet{++number}.png" : "sheet.png");
            Pictures.Sheet(some.Select(Read).ToList(), Math.Min(some.Length, some.Length is 2 or 4 ? 2 : 3), 0.6f).SavePng(to);
            Console.WriteLine($"{to}: {string.Join(", ", some.Select(Path.GetFileNameWithoutExtension))}");
        }
        return 0;
    }

    private static Texture Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Texture.FromImage(stream);
    }

    // ── init, clean ─────────────────────────────────────────────────────────

    private static int Init(List<string> words, Dictionary<string, string> options)
    {
        string plugin = Path.GetFullPath(words.FirstOrDefault() ?? options.GetValueOrDefault("plugin") ?? FindPluginProject());
        if (!File.Exists(plugin))
            throw new SnapException($"no project {plugin}");
        // Beside the solution when there is one: tools/snap where a repository keeps tools, else snap.
        var root = new DirectoryInfo(Path.GetDirectoryName(plugin)!);
        for (var dir = root; dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
            {
                root = dir;
                break;
            }
        string folder = Directory.Exists(Path.Combine(root.FullName, "tools")) ? Path.Combine(root.FullName, "tools", "snap") : Path.Combine(root.FullName, "snap");
        Directory.CreateDirectory(folder);
        string name = AssemblyName(plugin), relative = Path.GetRelativePath(folder, plugin).Replace('\\', '/');
        bool scenario = options.ContainsKey("scenario");
        void Write(string file, string template)
        {
            string path = Path.Combine(folder, file);
            if (File.Exists(path))
            {
                Console.WriteLine($"kept {path}");
                return;
            }
            File.WriteAllText(path, File.ReadAllText(Path.Combine(SnapHome, "templates", template)).Replace("{{Plugin}}", name).Replace("{{PluginProject}}", relative).Replace("{{SnapHome}}", SnapHome)
                .Replace("{{Scenario}}", scenario ? "\"scenario\": \"Snap.csproj\"," : "").Replace("\r\n", "\n"));
            Console.WriteLine($"wrote {path}");
        }
        Write("snap.json", "snap.json");
        if (scenario)
        {
            Write("Snap.csproj", "Snap.csproj");
            Write("Scenario.cs", "Scenario.cs");
        }
        return 0;
    }

    private static string FindPluginProject()
    {
        var found = Directory.EnumerateFiles(".", "*.csproj", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4 })
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}") && File.ReadAllText(f).Contains("Dalamud.NET.Sdk")).ToList();
        return found.Count == 1 ? found[0] : throw new SnapException($"say which project is the plugin: {string.Join(", ", found)}");
    }

    private static int Clean(Dictionary<string, string> options)
    {
        string work = FindProject(options).Work;
        if (Directory.Exists(work))
            Directory.Delete(work, true);
        Console.WriteLine($"removed {work}");
        return 0;
    }
}
