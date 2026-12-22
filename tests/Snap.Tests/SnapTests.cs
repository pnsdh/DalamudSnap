using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;

namespace DalamudSnap.Tests;

/// <summary>Runs snap on the sample plugin, as one would by hand, and reads what it says and draws. Needs Dalamud and the game installed.</summary>
public sealed class SnapTests
{
    private static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
    private static readonly string Sample = Path.Combine(Root(), "tests", "SamplePlugin", "SamplePlugin.csproj");
    private static readonly string Scenario = Path.Combine(Root(), "tests", "SampleScenario");

    private static (int Code, string Said) Snap(params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Root(), "bin", "snap.exe")) { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (string a in args)
            info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        string said = process.StandardOutput.ReadToEnd() + errors.Result;
        process.WaitForExit();
        return (process.ExitCode, said);
    }

    /// <summary>The words a shot's text file has, from the picture's path in what snap said.</summary>
    private static string Words(string said, string shot)
    {
        var line = said.Split('\n').FirstOrDefault(l => l.StartsWith(shot + ": ")) ?? throw new AssertionException($"no shot {shot} in:\n{said}");
        string picture = line[(shot.Length + 2)..line.LastIndexOf(" (", StringComparison.Ordinal)];
        Assert.That(File.Exists(picture), picture);
        return File.ReadAllText(Path.ChangeExtension(picture, ".txt"));
    }

    private static string plain = "", scenario = "";
    private static int plainCode, scenarioCode;

    [OneTimeSetUp]
    public void TakeThem()
    {
        (plainCode, plain) = Snap("run", "--plugin", Sample, "--label", "test",
            "first=Sound@420x360", "again=Sound@420x360", "pressed=Sound@420x360+click:누르기+click:누르기", "tip=Sound@420x360+hover:누르기",
            "typed=Sound@420x360+click:여기에 쓰기+type:물약", "natural=Sound", "faulty=Faulty@300x200", "throwing=Throwing@300x200", "over=screen@800x600");
        (scenarioCode, scenario) = Snap("run", "--project", Scenario, "--label", "test");
    }

    [Test]
    public void AnUnpreparedPluginDrawsWithTheGamesFontsSheetsAndIcons()
    {
        Assert.That(plainCode, Is.Zero, plain);
        string words = Words(plain, "first");
        // The title through the game's font, a sheet's row, the default font, an event of the framework.
        Assert.That(words, Does.Contain("게임 글꼴 제목").And.Contain("안녕하세요").And.Contain("길").And.Contain("framework runs"));
        Assert.That(plain, Does.Not.Contain("no picture"));
    }

    [Test]
    public void WordsCanBePressedHoveredAndTypedInto()
    {
        Assert.That(Words(plain, "pressed"), Does.Contain("2번 눌림"));
        Assert.That(Words(plain, "first"), Does.Contain("0번 눌림"));
        Assert.That(Words(plain, "tip"), Does.Contain("이 버튼의 설명"));
        Assert.That(Words(plain, "typed"), Does.Contain("쓴 말: 물약"));
    }

    [Test]
    public void WithoutASizeThePictureIsAsLargeAsTheWindow()
        => Assert.That(plain, Does.Match(@"natural: .*\(460x400,"));

    [Test]
    public void FaultsAreReported()
    {
        Assert.That(plain, Does.Contain("cut off on the right: \"this sentence is"));
        Assert.That(plain, Does.Contain("overlapping: \"under the other\" and \"over the first\""));
        Assert.That(plain, Does.Contain("thrown on purpose"));
        Assert.That(plain, Does.Contain("ImGui: missing PopStyleColor()"));
    }

    [Test]
    public void DrawingOutsideWindowsIsAShotOfItsOwn()
        => Assert.That(Words(plain, "over"), Does.Contain("over the game").And.Not.Contain("안녕하세요"));

    [Test]
    public void TheSameShotIsTheSamePicture()
    {
        string first = plain.Split('\n').First(l => l.StartsWith("first: "))[7..], folder = Path.GetDirectoryName(first[..first.LastIndexOf(" (", StringComparison.Ordinal)])!;
        Assert.That(File.ReadAllBytes(Path.Combine(folder, "first.png")), Is.EqualTo(File.ReadAllBytes(Path.Combine(folder, "again.png"))));
    }

    [Test]
    public void AScenarioReachesPrivatesAndOptionsAndShotsDoNotMix()
    {
        Assert.That(scenarioCode, Is.Zero, scenario);
        Assert.That(Words(scenario, "greeting"), Does.Contain("시나리오에서 온 인사").And.Contain("3번 눌림"));
        Assert.That(Words(scenario, "pressed"), Does.Contain("1번 눌림"));
    }

    [Test]
    public void MistakesAreSaidPlainly()
    {
        var (code, said) = Snap("run", "--no-build", "--project", Scenario, "--label", "mistakes", "a=sound+click:없는 글자", "b=nowhere");
        Assert.That(code, Is.Not.Zero);
        Assert.That(said, Does.Contain("\"없는 글자\" is not on the picture. It says:").And.Contain("누르기"));
        Assert.That(said, Does.Contain("no window \"nowhere\". There are: sound"));
        Assert.That(Snap("run", "--project", Scenario, "nope").Said, Does.Contain("no shot \"nope\" in snap.json: there are greeting, pressed"));
    }
}
