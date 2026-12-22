using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud.Configuration;
using Dalamud.Game;
using Dalamud.Hooking;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using DalamudSnap.Cli;
using Lumina;
using Lumina.Data;
using Lumina.Excel;

namespace DalamudSnap.Host;

/// <summary>The game's sheets and files, read straight from its data. A class of its own: its generic methods are constrained in ways a stand-in cannot be.</summary>
internal sealed class SnapData(GameData? game, ClientLanguage language) : IDataManager
{
    private GameData Game => game ?? throw new InvalidOperationException("snap: the game's data was not found: pass --game <folder>");

    public ClientLanguage Language => language;
    public GameData GameData => Game;
    public ExcelModule Excel => Game.Excel;
    public bool HasModifiedGameDataFiles => false;

    public ExcelSheet<T> GetExcelSheet<T>(ClientLanguage? language = null, string? name = null) where T : struct, IExcelRow<T> => Excel.GetSheet<T>(null, name);
    public SubrowExcelSheet<T> GetSubrowExcelSheet<T>(ClientLanguage? language = null, string? name = null) where T : struct, IExcelSubrow<T> => Excel.GetSubrowSheet<T>(null, name);
    public FileResource? GetFile(string path) => Game.GetFile(path);
    public T? GetFile<T>(string path) where T : FileResource => Game.GetFile<T>(path);
    public Task<T> GetFileAsync<T>(string path, CancellationToken cancellationToken) where T : FileResource => Task.FromResult(Game.GetFile<T>(path)!);
    public bool FileExists(string path) => Game.FileExists(path);
}

/// <summary>Hooks that hook nothing: the plugin can hold them, and what they wait for never comes.</summary>
internal sealed unsafe class SnapHooks : IGameInteropProvider
{
    private static Hook<T> None<T>() where T : Delegate => (Hook<T>)RuntimeHelpers.GetUninitializedObject(typeof(Hook<T>).Assembly.GetTypes()
        .First(t => t is { IsAbstract: false, IsGenericTypeDefinition: true, BaseType: { IsGenericType: true } b } && b.GetGenericTypeDefinition() == typeof(Hook<>)).MakeGenericType(typeof(T)));

    public void InitializeFromAttributes(object self)
    {
        foreach (var field in self.GetType().GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            if (field.FieldType is { IsGenericType: true, Name: "Hook`1" } && field.GetValue(self) is null)
                field.SetValue(self, typeof(SnapHooks).GetMethod(nameof(None), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(field.FieldType.GetGenericArguments()).Invoke(null, null));
    }

    public Hook<T> HookFromFunctionPointerVariable<T>(nint address, T detour) where T : Delegate => None<T>();
    public Hook<T> HookFromImport<T>(System.Diagnostics.ProcessModule? module, string moduleName, string functionName, uint hintOrOrdinal, T detour) where T : Delegate => None<T>();
    public Hook<T> HookFromSymbol<T>(string moduleName, string exportName, T detour, IGameInteropProvider.HookBackend backend) where T : Delegate => None<T>();
    public Hook<T> HookFromAddress<T>(nint procAddress, T detour, IGameInteropProvider.HookBackend backend) where T : Delegate => None<T>();
    public Hook<T> HookFromAddress<T>(nuint procAddress, T detour, IGameInteropProvider.HookBackend backend) where T : Delegate => None<T>();
    public Hook<T> HookFromAddress<T>(void* procAddress, T detour, IGameInteropProvider.HookBackend backend) where T : Delegate => None<T>();
    public Hook<T> HookFromSignature<T>(string signature, T detour, IGameInteropProvider.HookBackend backend) where T : Delegate => None<T>();
}

/// <summary>Gives the stand-ins the answers most plugins ask for while they start and draw.</summary>
internal static class Services
{
    public static void Prepare(SnapHost host, Job job, FontSources fonts, SnapFontAtlas dalamudAtlas, SnapFontHandle[] standard, Assembly plugin, string internalName)
    {
        host.Provide<IDataManager>(new SnapData(host.GameData, Language(job)));
        new Textures(host.GameData).Answer(Fake.Behind(host.Service<ITextureProvider>())!);

        var ui = Fake.Behind(host.Service<IUiBuilder>())!;
        var pluginAtlas = new SnapFontAtlas(fonts, internalName, true);
        ui.On("FontAtlas", pluginAtlas);
        ui.On("CreateFontAtlas", (a, _) => new SnapFontAtlas(fonts, a.Length > 2 && a[2] is string name ? name : internalName, a.Length < 2 || a[1] is not false));
        string[] kinds = ["Default", "Icon", "Mono", "IconFixedWidth"];
        for (int i = 0; i < kinds.Length; i++)
        {
            var handle = standard[i];
            ui.On($"Font{kinds[i]}", (_, _) => handle.Font);
            ui.On(kinds[i] == "IconFixedWidth" ? "IconFontFixedWidthHandle" : $"{kinds[i]}FontHandle", handle);
        }
        ui.On("FontDefaultSizePx", fonts.Default.SizePx).On("FontDefaultSizePt", fonts.Default.SizePx * 3 / 4).On("UiPrepared", true).On("ShouldModifyUi", true)
            .On("RunWhenUiPrepared", (a, m) => Finished(((Delegate)a[0]!).DynamicInvoke(), m.ReturnType));

        var log = Fake.Behind(host.Service<IPluginLog>())!;
        foreach (string level in new[] { "Fatal", "Error", "Warning" })
            log.On(level, (a, _) =>
            {
                SnapLog.Problem($"the plugin logged {level.ToLowerInvariant()}: {Message(a)}");
                return null;
            });
        foreach (string level in new[] { "Information", "Info", "Debug", "Verbose" })
            log.On(level, (a, _) =>
            {
                if (SnapLog.Verbose)
                    Console.WriteLine($"  [{level}] {Message(a)}");
                return null;
            });

        var framework = Fake.Behind(host.Service<IFramework>())!;
        framework.On("IsInFrameworkUpdateThread", true).On("LastUpdate", (_, _) => DateTime.Now).On("LastUpdateUTC", (_, _) => DateTime.UtcNow).On("UpdateDelta", TimeSpan.FromSeconds(1 / 60.0));
        // On the framework thread already: done at once. What asks to wait is not done at all.
        foreach (string run in new[] { "Run", "RunOnFrameworkThread", "RunOnTick" })
            framework.On(run, (a, m) => a.Any(x => x is TimeSpan t && t > TimeSpan.Zero || x is int and > 0)
                ? Fake.Empty(m.ReturnType, false)
                : Finished(((Delegate)a[0]!).DynamicInvoke(), m.ReturnType));

        host.On<IClientState>("IsLoggedIn", (_, _) => host.LoggedIn);
        host.On<IClientState>("ClientLanguage", Language(job));
        host.On<ICommandManager>("AddHandler", true);
        host.On<ICommandManager>("RemoveHandler", true);

        host.Provide<IGameInteropProvider>(new SnapHooks());

        PluginInterface(host, job, plugin, internalName);
    }

    private static void PluginInterface(SnapHost host, Job job, Assembly plugin, string internalName)
    {
        var assemblyFile = new FileInfo(Path.Combine(job.PluginDir, job.PluginAssembly + ".dll"));
        var pi = Fake.Behind(host.Service<IDalamudPluginInterface>())!;
        pi.On("UiBuilder", (_, _) => host.Service<IUiBuilder>())
            .On("UiLanguage", Launcher.Setting(job, "LanguageOverride") ?? "en").On("InternalName", internalName).On("Assembly", plugin).On("AssemblyLocation", assemblyFile)
            .On("GetPluginLocDirectory", (_, _) => Path.Combine(job.DataDir, "loc")).On("GetPluginConfigDirectory", (_, _) => job.DataDir)
            .On("ConfigDirectory", new DirectoryInfo(job.DataDir)).On("ConfigFile", new FileInfo(host.ConfigFile))
            .On("DalamudAssetDirectory", new DirectoryInfo(Launcher.AssetDir(job))).On("LoadTime", DateTime.Now).On("LoadTimeUTC", DateTime.UtcNow).On("IsDev", true)
            .On("InstalledPlugins", Array.Empty<IExposedPlugin>());
        pi.On("GetPluginConfig", (_, _) => ConfigType(plugin) is { } type && File.Exists(host.ConfigFile) ? host.LoadConfig(type) : null);
        pi.On("SavePluginConfig", (_, _) => null);
        pi.On("Create", (a, m) =>
        {
            try
            {
                return host.Create(m.GetGenericArguments()[0], a[0] as object[] ?? []);
            }
            catch (Exception ex)
            {
                SnapLog.Problem($"making {m.GetGenericArguments()[0].Name}: {SnapLog.Short(ex)}");
                return null;
            }
        });
        pi.On("Inject", (a, _) =>
        {
            host.Inject(a[0]!.GetType(), a[0], a[1] as object[] ?? []);
            return true;
        });
        var data = new Dictionary<string, object?>();
        pi.On("GetOrCreateData", (a, _) => data.TryGetValue((string)a[0]!, out var known) ? known : data[(string)a[0]!] = ((Delegate)a[1]!).DynamicInvoke());
        // No other plugin is there: a call to one fails as it does in the game, which plugins are written to expect.
        pi.On("GetIpcSubscriber", (a, m) =>
        {
            string name = (string)a[0]!;
            object gate = Fake.Of(m.ReturnType);
            foreach (string call in new[] { "InvokeFunc", "InvokeAction" })
                Fake.Behind(gate)!.On(call, (_, _) => throw new IpcNotReadyError(name));
            return gate;
        });
        // Whoever keeps a provider of services by type.
        pi.On("GetService", (a, _) => a[0] is Type { IsInterface: true } t ? host.Service(t) : null);
    }

    internal static Type? ConfigType(Assembly plugin) => Types(plugin).FirstOrDefault(t => typeof(IPluginConfiguration).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false });

    internal static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            foreach (string reason in ex.LoaderExceptions.OfType<Exception>().Select(e => e.Message.Split('\n')[0]).Distinct().Take(3))
                SnapLog.Problem($"part of {assembly.GetName().Name} did not load: {reason}");
            return ex.Types.OfType<Type>();
        }
    }

    private static object? Finished(object? result, Type returns)
    {
        if (returns == typeof(void) || returns.IsInstanceOfType(result))
            return result;
        if (returns == typeof(Task))
            return Task.CompletedTask;
        return returns.IsGenericType && returns.GetGenericTypeDefinition() == typeof(Task<>)
            ? typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(returns.GetGenericArguments()).Invoke(null, [result])
            : result;
    }

    private static string Message(object?[] args)
    {
        var exception = args.OfType<Exception>().FirstOrDefault();
        string text = args.OfType<string>().FirstOrDefault() ?? "";
        var values = args.OfType<object[]>().FirstOrDefault() ?? [];
        int next = 0;
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\{[^{}]+\}", m => next < values.Length ? $"{values[next++]}" : m.Value);
        return exception is null ? text : $"{text} {SnapLog.Short(exception)}";
    }

    internal static ClientLanguage Language(Job job)
        => Launcher.IsKorean(job) && Enum.TryParse<ClientLanguage>("Korean", out var korean) ? korean : ClientLanguage.English;
}
