---
name: dalamud-snap
description: See a Dalamud (FFXIV) plugin's UI without the game - builds the plugin, draws its ImGui windows and overlays to PNG with the real game fonts, clicks and types in them, and reports cut-off text, overlaps, draw exceptions and ImGui warnings. Use it whenever you change or review how a Dalamud plugin looks (windows, settings pages, overlays, RebornMaterial or plain ImGui), before telling the user a UI change is done, for before/after pictures, or when asked for screenshots of a plugin. Triggers include 플러그인 UI, 창 그려 봐, 화면 확인, 스크린샷, UI 재구성, 레이아웃, ImGui, 달라무드.
---

# Seeing a Dalamud plugin's UI

`{{SnapHome}}\bin\snap.exe` (written `snap` below) draws a plugin's real windows to pictures with no game running. A build that passes says nothing about how a window looks: look at it.

## Each time you change UI

1. In the repository: `snap run <shots> --label before` (skip when there is no earlier look to compare with).
2. Make the change.
3. `snap run <the same shots> --label after`. It builds the plugin itself, into a folder of its own: never into the folder the game loads from.
4. Read the lines starting with `!`, then **Read the PNG** of every shot you changed. Fix what looks wrong and repeat.
5. `snap compare before after` puts changed pictures side by side; `snap sheet after` puts six on one. Good to send to the user.

Look at the states people forget too: a narrow window (`@620x560`), large text (`--set <text scale setting>=1.4`, or `--scale 1.5`), empty data, a long name, a hovered tooltip, an open popup, another theme.

## A repository without snap.json

`snap windows --plugin path\to\Plugin.csproj` starts the plugin as it is and lists its windows.

- Windows listed: `snap run --plugin ... "main=MainWindow@900x700"`. To keep shots by name, `snap init path\to\Plugin.csproj` and fill `shots`.
- Not listed, empty, or it says a scenario is needed: `snap init path\to\Plugin.csproj --scenario`, then fill in `Scenario.cs`. Read `{{SnapHome}}\README.md` for what the host offers and `{{SnapHome}}\tests\SampleScenario` for a small working example. Build only the objects the windows read, with `host.Blank<T>()` for types that reach into the game, and give them realistic data: a picture of empty windows proves little.

Adding `snap.json` and a scenario to a repository is a change to it: say so, and commit it only as that project's rules allow.

## Shots

`name=window:part@WxH+action+action`, several at once. `part` goes to the scenario's `Show`. No size: as large as the window makes itself. `screen@1920x1080`: what is drawn outside windows.

Actions: `click:저장` (by the words on it; `#2` for the second from the top) or `click:120,300`, `dclick`, `rclick`, `hover`, `away`, `type:글`, `key:Enter`, `drag:a>b`, `wheel:-3`, `wait:60`, `until:완료`, `snap:middle` for a picture on the way. A plus inside words is `\+`.

- `--set Name=value` changes one setting of the plugin's config for the run (colours as RRGGBB). `--no-build` when only the shot changed.
- Beside each PNG is a `.txt` with every piece of text and where it is: enough to check wording or find what to click without opening the picture. Icons show as ▪.
- When words are not found, snap lists the words that are there.

## What it cannot show

Native game UI, values read from game memory, other plugins, hooks firing, background blur. Say so when a change depends on them: that part still needs the game.

Config and data are copies of the user's real ones, so pictures may hold character names. Keep them on this machine or in this conversation unless the user says otherwise.

If snap itself is wrong or lacks something, its source is `{{SnapHome}}` with tests in `tests/`: fix it there, run `dotnet test tests/Snap.Tests`, and tell the user.

That repository is public. Before pushing to it, read the whole diff and the commit message: no names or character names, no paths of this machine, nothing about other projects, and nothing of what the user said or decided. Examples use made-up words, and pictures from real plugins stay out. Comments say what the code does and why, nothing else.
