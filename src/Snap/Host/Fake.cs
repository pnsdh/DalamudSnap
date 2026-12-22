using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;

namespace DalamudSnap.Host;

/// <summary>
/// Stands in for any interface of Dalamud. A member nobody gave an answer for returns the emptiest value that will not
/// crash the caller: an empty string or list, a finished task, another stand-in; null where the interface says it may be.
/// Events keep their handlers, so they can be raised.
/// </summary>
public class Fake : DispatchProxy
{
    /// <summary>An answer to a call: its arguments (which it may set, for out and ref) and the method, for its type arguments.</summary>
    public delegate object? Answer(object?[] args, MethodInfo method);

    private static readonly MethodInfo CreateMethod = typeof(DispatchProxy).GetMethods().First(m => m is { Name: "Create", IsGenericMethodDefinition: true });
    private static readonly ConcurrentDictionary<MethodInfo, bool> Nullable = new();

    private readonly Dictionary<string, Answer> answers = [];
    private readonly Dictionary<string, List<Delegate>> events = [];
    private readonly Dictionary<string, object?> made = [];
    private Type type = typeof(object);

    public static object Of(Type type)
    {
        object proxy = CreateMethod.MakeGenericMethod(type, typeof(Fake)).Invoke(null, null)!;
        ((Fake)proxy).type = type;
        return proxy;
    }

    public static T Of<T>() where T : class => (T)Of(typeof(T));

    /// <summary>The stand-in behind an interface value, to give it answers; null when it is a real object.</summary>
    public static Fake? Behind(object value) => value as Fake;

    /// <summary>Answers a method, or a property by its name.</summary>
    public Fake On(string member, Answer answer)
    {
        answers[member] = answer;
        answers["get_" + member] = answer;
        return this;
    }

    public Fake On(string member, object? value) => On(member, (_, _) => value);

    public IReadOnlyList<Delegate> Handlers(string name) => events.GetValueOrDefault(name) ?? [];

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        args ??= [];
        string name = method!.Name;
        if (answers.TryGetValue(name, out var answer))
            return answer(args, method);
        if (name.StartsWith("add_", StringComparison.Ordinal))
        {
            if (!events.TryGetValue(name[4..], out var list))
                events[name[4..]] = list = [];
            if (args[0] is Delegate d)
                list.Add(d);
            return null;
        }
        if (name.StartsWith("remove_", StringComparison.Ordinal))
        {
            events.GetValueOrDefault(name[7..])?.Remove((Delegate)args[0]!);
            return null;
        }
        // A property keeps what was put in it.
        if (name.StartsWith("set_", StringComparison.Ordinal))
        {
            object? value = args[^1];
            answers["get_" + name[4..]] = (_, _) => value;
            return null;
        }
        for (int i = 0; i < args.Length; i++)
            if (method.GetParameters()[i] is { IsOut: true } p)
                args[i] = Empty(p.ParameterType.GetElementType()!, false);
        if (method.ReturnType == typeof(void))
            return null;
        string key = name + (method.IsGenericMethod ? string.Join(",", method.GetGenericArguments().Select(t => t.FullName)) : "");
        if (!made.TryGetValue(key, out var result))
            made[key] = result = Empty(method.ReturnType, Nullable.GetOrAdd(method, MayBeNull));
        return result;
    }

    private static bool MayBeNull(MethodInfo method)
    {
        try
        {
            return new NullabilityInfoContext().Create(method.ReturnParameter).ReadState == NullabilityState.Nullable;
        }
        catch
        {
            return false;
        }
    }

    internal static object? Empty(Type t, bool nullable)
    {
        if (t.IsValueType)
            return t == typeof(void) ? null : t == typeof(ValueTask) ? default(ValueTask) : Activator.CreateInstance(t);
        if (nullable)
            return null;
        if (t == typeof(string))
            return "";
        if (t == typeof(Task))
            return Task.CompletedTask;
        if (t.IsArray)
            return Array.CreateInstance(t.GetElementType()!, new int[t.GetArrayRank()]);
        if (t.IsGenericType)
        {
            var definition = t.GetGenericTypeDefinition();
            var a = t.GetGenericArguments();
            if (definition == typeof(Task<>))
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(a).Invoke(null, [Empty(a[0], false)]);
            if (a.Length == 1 && t.IsAssignableFrom(a[0].MakeArrayType()))
                return Array.CreateInstance(a[0], 0);
            if (a.Length == 1 && t.IsAssignableFrom(typeof(HashSet<>).MakeGenericType(a)))
                return Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(a));
            if (a.Length == 2 && t.IsAssignableFrom(typeof(Dictionary<,>).MakeGenericType(a)))
                return Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(a));
        }
        if (typeof(Delegate).IsAssignableFrom(t) || typeof(Type).IsAssignableFrom(t))
            return null;
        if (t.IsInterface)
        {
            if (t.IsAssignableFrom(typeof(object[])))
                return Array.Empty<object>();
            try
            {
                return Of(t);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }
}

/// <summary>What the run noticed, said at the end: the plugin's own warnings and errors, and what snap could not stand in for.</summary>
public static class SnapLog
{
    private static readonly Dictionary<string, int> Seen = [];
    private static readonly List<string> Fresh = [];

    /// <summary>Everything the plugin logs is printed, not only warnings and errors.</summary>
    public static bool Verbose { get; set; }

    public static void Problem(string message)
    {
        lock (Seen)
        {
            Seen[message] = Seen.GetValueOrDefault(message) + 1;
            if (Seen[message] == 1)
                Fresh.Add(message);
        }
    }

    /// <summary>The problems first seen since the last call.</summary>
    internal static List<string> Take()
    {
        lock (Seen)
        {
            var taken = Fresh.ToList();
            Fresh.Clear();
            return taken;
        }
    }

    /// <summary>An exception as a few lines: what it says and the first frames that are not snap's or the runtime's.</summary>
    public static string Short(Exception ex)
    {
        while (ex is TargetInvocationException or AggregateException && ex.InnerException is { } inner)
            ex = inner;
        var frames = (ex.StackTrace ?? "").Split('\n').Select(f => f.Trim()).Where(f => f.StartsWith("at ") && !f.Contains("System.") && !f.Contains("DalamudSnap."))
            .Take(4).Select(f => "\n      " + (f.Length > 220 ? f[..220] : f));
        return $"{ex.GetType().Name}: {ex.Message.Split('\n')[0]}{string.Concat(frames)}";
    }
}
