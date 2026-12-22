using Mono.Cecil;
using Mono.Cecil.Cil;

namespace DalamudSnap.Cli;

/// <summary>
/// A copy of Dalamud.dll that can run without Dalamud around it. The installed file is never touched; the copy is made once
/// per Dalamud version. Four things change:
/// the static fonts (UiBuilder.IconFont and the like) read a field the drawing process sets;
/// an internal service can be put in place, and asking for one that is not there fails at once, where it would wait for ever;
/// every WindowSystem is noted, so a plugin's windows can be found;
/// and a hook that was never made can be switched on, off and thrown away.
/// </summary>
internal static class Patcher
{
    public const string FontFieldPrefix = "__snap_";
    public const string WindowSystemsField = "__snap_all";
    private const string Revision = "4";

    public static string Prepare(string dalamudHome, string cacheRoot)
    {
        string source = Path.Combine(dalamudHome, "Dalamud.dll");
        if (!File.Exists(source))
            throw new SnapException($"no Dalamud.dll in {dalamudHome}. Start the game once through the launcher, or set DALAMUD_HOME.");
        var info = new FileInfo(source);
        string dir = Path.Combine(cacheRoot, "dalamud", $"{info.LastWriteTimeUtc:yyyyMMddHHmmss}-{info.Length}-{Revision}");
        string target = Path.Combine(dir, "Dalamud.dll");
        if (File.Exists(target))
            return dir;
        Directory.CreateDirectory(dir);

        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(dalamudHome);
        resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
        using var assembly = AssemblyDefinition.ReadAssembly(source, new ReaderParameters { AssemblyResolver = resolver });
        var module = assembly.MainModule;
        StaticFonts(module);
        MissingServices(module);
        WindowSystems(module);
        Hooks(module);
        // Written aside and moved in, so two runs at once never read half a file.
        string temporary = target + $".{Environment.ProcessId}";
        assembly.Write(temporary);
        try
        {
            File.Move(temporary, target);
        }
        catch (IOException) when (File.Exists(target))
        {
            File.Delete(temporary);
        }
        return dir;
    }

    private static TypeDefinition Type(ModuleDefinition module, string name)
        => module.GetType(name) ?? throw new SnapException($"this Dalamud has no {name}: snap's Patcher needs a look");

    private static void StaticFonts(ModuleDefinition module)
    {
        var manager = Type(module, "Dalamud.Interface.Internal.InterfaceManager");
        foreach (string font in new[] { "DefaultFont", "IconFont", "IconFontFixedWidth", "MonoFont" })
        {
            var getter = manager.Properties.FirstOrDefault(p => p.Name == font && p.GetMethod is { IsStatic: true })?.GetMethod;
            if (getter is null)
                continue;
            var field = new FieldDefinition(FontFieldPrefix + font, FieldAttributes.Public | FieldAttributes.Static, getter.ReturnType);
            manager.Fields.Add(field);
            Replace(getter, il =>
            {
                il.Emit(OpCodes.Ldsfld, field);
                il.Emit(OpCodes.Ret);
            });
        }
    }

    private static void MissingServices(ModuleDefinition module)
    {
        var service = Type(module, "Dalamud.Service`1");
        // The static constructor registers the type with a container that is not there: only the field it starts with is kept.
        var start = service.Methods.First(m => m is { IsConstructor: true, IsStatic: true });
        var kept = start.Body.Instructions.First(i => i.OpCode == OpCodes.Stsfld);
        var write = start.Body.GetILProcessor();
        while (kept.Next is { } rest)
            write.Remove(rest);
        write.Emit(OpCodes.Ret);
        start.Body.ExceptionHandlers.Clear();

        var get = service.Methods.First(m => m.Name == "Get" && m.Parameters.Count == 0);
        var nullable = service.Methods.First(m => m.Name == "GetNullable");
        var type = new GenericInstanceType(service);
        type.GenericArguments.Add(service.GenericParameters[0]);
        var call = new MethodReference(nullable.Name, nullable.ReturnType, type);
        foreach (var p in nullable.Parameters)
            call.Parameters.Add(new ParameterDefinition(p.ParameterType));
        var exception = module.ImportReference(typeof(InvalidOperationException).GetConstructor([typeof(string)]));
        Replace(get, il =>
        {
            var found = il.Create(OpCodes.Ret);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, call);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Box, service.GenericParameters[0]);
            il.Emit(OpCodes.Brtrue, found);
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldstr, "snap: this part of Dalamud needs one of its internal services, which does not exist outside the game");
            il.Emit(OpCodes.Newobj, exception);
            il.Emit(OpCodes.Throw);
            il.Append(found);
        });
    }

    private static void WindowSystems(ModuleDefinition module)
    {
        var system = Type(module, "Dalamud.Interface.Windowing.WindowSystem");
        var list = module.ImportReference(typeof(List<object>));
        var field = new FieldDefinition(WindowSystemsField, FieldAttributes.Public | FieldAttributes.Static, list);
        system.Fields.Add(field);
        var create = module.ImportReference(typeof(List<object>).GetConstructor([]));
        var add = module.ImportReference(typeof(List<object>).GetMethod("Add"));
        foreach (var constructor in system.Methods.Where(m => m is { IsConstructor: true, IsStatic: false }))
        {
            var il = constructor.Body.GetILProcessor();
            foreach (var ret in constructor.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
            {
                // if (all == null) all = new(); all.Add(this);
                var have = il.Create(OpCodes.Ldsfld, field);
                il.InsertBefore(ret, il.Create(OpCodes.Ldsfld, field));
                il.InsertBefore(ret, il.Create(OpCodes.Brtrue, have));
                il.InsertBefore(ret, il.Create(OpCodes.Newobj, create));
                il.InsertBefore(ret, il.Create(OpCodes.Stsfld, field));
                il.InsertBefore(ret, have);
                il.InsertBefore(ret, il.Create(OpCodes.Ldarg_0));
                il.InsertBefore(ret, il.Create(OpCodes.Callvirt, add));
            }
        }
    }

    private static void Hooks(ModuleDefinition module)
    {
        var hook = Type(module, "Dalamud.Hooking.Hook`1");
        foreach (var type in module.GetTypes().Where(t => t == hook || t.BaseType is GenericInstanceType g && g.ElementType.FullName == hook.FullName))
            foreach (var method in type.Methods.Where(m => m is { IsStatic: false, HasBody: true } && m.Name is "Enable" or "Disable" or "Dispose"))
                if (method.ReturnType.FullName == "System.Void")
                    Replace(method, il => il.Emit(OpCodes.Ret));
    }

    private static void Replace(MethodDefinition method, Action<ILProcessor> write)
    {
        method.Body = new MethodBody(method);
        write(method.Body.GetILProcessor());
    }
}
