using System.Diagnostics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;

namespace DalamudSnap.Host;

/// <summary>
/// ImGui's own complaints (a push without its pop, an ID used twice, a call out of place), reported with the plugin's line
/// that caused them. In the game they are easy to miss.
/// </summary>
internal static unsafe class Asserts
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Callback(byte* expression, byte* file, int line);

    private static readonly Callback Handler = OnAssert;

    /// <summary>What ImGui closed by itself at the end of a frame: a Push or Begin without its Pop or End.</summary>
    public static readonly ImGuiErrorLogCallback Recovered = (_, format) =>
        SnapLog.Problem($"ImGui: {(Marshal.PtrToStringUTF8((nint)format) ?? "").Split(" in '")[0].Split(" for '")[0].Replace("Recovered from missing", "missing")}");

    public static void Watch(string dalamudHome)
    {
        nint library = NativeLibrary.Load(Path.Combine(dalamudHome, "cimgui.dll"));
        if (NativeLibrary.TryGetExport(library, "igCustom_SetAssertCallback", out nint set))
            ((delegate* unmanaged[Cdecl]<nint, void>)set)(Marshal.GetFunctionPointerForDelegate(Handler));
    }

    private static void OnAssert(byte* expression, byte* file, int line)
    {
        string said = Marshal.PtrToStringUTF8((nint)expression) ?? "";
        var from = new StackTrace(1, true).GetFrames().Select(f => (Method: f.GetMethod(), Frame: f))
            .FirstOrDefault(f => f.Method?.DeclaringType?.Namespace is { } n && !n.StartsWith("DalamudSnap") && !n.StartsWith("Dalamud") && !n.StartsWith("System"));
        string where = from.Method is null ? "" : $" in {from.Method.DeclaringType!.Name}.{from.Method.Name}" + (from.Frame.GetFileLineNumber() is > 0 and var l ? $" (line {l})" : "");
        SnapLog.Problem($"ImGui: {said.Trim('"')}{where}");
    }
}
