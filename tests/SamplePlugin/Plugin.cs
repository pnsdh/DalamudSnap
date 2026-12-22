using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration;
using Dalamud.Hooking;
using Dalamud.Interface;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace SamplePlugin;

public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public string Greeting { get; set; } = "안녕하세요";
}

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static ITextureProvider Textures { get; private set; } = null!;

    private delegate void Nothing();
    private readonly Hook<Nothing> hook;
    private readonly WindowSystem windows = new("SamplePlugin");
    internal Configuration Config { get; }
    internal IFontHandle Title { get; }
    internal int Updates { get; private set; }

    public Plugin(IDalamudPluginInterface plugin, IFramework framework, IGameInteropProvider interop)
    {
        Config = plugin.GetPluginConfig() as Configuration ?? new Configuration();
        Title = plugin.UiBuilder.FontAtlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.Axis, 24));
        hook = interop.HookFromAddress<Nothing>(1, () => { });
        hook.Enable();
        framework.Update += _ => Updates++;
        windows.AddWindow(new SoundWindow(this));
        windows.AddWindow(new FaultyWindow());
        windows.AddWindow(new ThrowingWindow());
        plugin.UiBuilder.Draw += windows.Draw;
        plugin.UiBuilder.Draw += () => ImGui.GetBackgroundDrawList().AddText(new Vector2(30, 60), 0xFFFFFFFF, "over the game");
    }

    public void Dispose() => hook.Dispose();
}

internal sealed class SoundWindow : Window
{
    private readonly Plugin plugin;
    private int presses;
    private string typed = "";

    public SoundWindow(Plugin plugin) : base("Sound window###sound")
    {
        this.plugin = plugin;
        Size = new Vector2(420, 360);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        using (plugin.Title.Push())
            ImGui.TextUnformatted("게임 글꼴 제목");
        ImGui.TextUnformatted(plugin.Config.Greeting);
        ImGui.TextUnformatted(Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRow(1).Name.ExtractText());
        ImGui.Image(Plugin.Textures.GetFromGameIcon(new GameIconLookup(65002)).GetWrapOrEmpty().Handle, new Vector2(32));
        ImGui.SameLine();
        using (Dalamud.Interface.Utility.Raii.ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextUnformatted(FontAwesomeIcon.Cog.ToIconString());
        if (ImGui.Button("누르기"))
            presses++;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("이 버튼의 설명");
        ImGui.TextUnformatted($"{presses}번 눌림");
        ImGui.InputTextWithHint("##typed", "여기에 쓰기", ref typed, 64);
        ImGui.TextUnformatted(typed.Length > 0 ? $"쓴 말: {typed}" : "아직 쓴 말 없음");
        ImGui.TextUnformatted(plugin.Updates > 0 ? "framework runs" : "framework stands still");
    }
}

/// <summary>Text cut off by its column, text on text, and a colour pushed and never popped.</summary>
internal sealed class FaultyWindow() : Window("Faulty window###faulty")
{
    public override void Draw()
    {
        if (ImGui.BeginChild("narrow", new Vector2(90, 40)))
            ImGui.TextUnformatted("this sentence is far too long for its place");
        ImGui.EndChild();
        var at = ImGui.GetCursorPos();
        ImGui.TextUnformatted("under the other");
        ImGui.SetCursorPos(at + new Vector2(6, 3));
        ImGui.TextUnformatted("over the first");
        ImGui.PushStyleColor(ImGuiCol.Text, 0xFFFFFFFF);
    }
}

internal sealed class ThrowingWindow() : Window("Throwing window###throwing")
{
    public override void Draw() => throw new InvalidOperationException("thrown on purpose");
}
