using System.Text.RegularExpressions;

namespace DalamudSnap.Host;

/// <summary>
/// One picture to take, as written: <c>name=window:part@WxH+action+action</c>. The part is for the scenario (a page or tab),
/// the size is the window's; without one it is as large as it makes itself.
/// </summary>
internal sealed record Shot(string Name, string Window, string Part, (int Width, int Height)? Size, IReadOnlyList<(string Verb, string Argument)> Actions)
{
    /// <summary>The window name for a shot of everything that is not a window.</summary>
    public const string Screen = "screen";

    public static Shot Parse(string name, string text)
    {
        // A plus inside an action's text is written \+.
        var pieces = Regex.Split(text, @"(?<!\\)\+").Select(p => p.Replace("\\+", "+")).ToArray();
        string head = pieces[0];
        (int, int)? size = null;
        if (Regex.Match(head, @"@(\d+)x(\d+)$") is { Success: true } m)
        {
            size = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
            head = head[..m.Index];
        }
        int colon = head.IndexOf(':');
        return new Shot(name, colon < 0 ? head : head[..colon], colon < 0 ? "" : head[(colon + 1)..], size,
            pieces.Skip(1).Select(p => p.IndexOf(':') is > 0 and var at ? (p[..at].Trim(), p[(at + 1)..]) : (p.Trim(), "")).ToList());
    }
}
