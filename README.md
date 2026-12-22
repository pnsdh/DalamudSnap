# DalamudSnap

Dalamud 플러그인의 UI를 **게임을 켜지 않고** 그림 파일로 뽑는 명령줄 도구입니다. 플러그인을 빌드해 실제 코드로 창을 그리므로, 고친 화면을 바로 눈으로 확인할 수 있습니다.

- **실제에 가깝게:** 설치된 Dalamud를 그대로 쓰고, 게임 파일의 글꼴(한국판 KrnAxis 포함), 아이콘, 시트를 읽습니다. Dalamud 설정에서 고른 기본 글꼴, 크기, 스타일도 따릅니다.
- **조작도 됩니다:** 글자로 누르고(`click:기록`), 입력하고, 끌고, 휠을 굴린 뒤의 화면을 찍습니다.
- **흠을 알려 줍니다:** 옆이 잘린 글자, 겹친 글자, 그리다 난 예외, ImGui 경고(닫지 않은 Push, 겹친 ID)를 그림마다 말합니다.
- **안전합니다:** 플러그인은 따로 둔 폴더에 빌드하고(배포 폴더에 쓰지 않음), 설정과 데이터는 복사본을 씁니다. 게임에 접속하지 않습니다.

## 쓰는 법

```
bin\snap.exe windows --plugin <플러그인.csproj>     # 창 목록
bin\snap.exe run     --plugin <플러그인.csproj>     # 모든 창
bin\snap.exe run --plugin <플러그인.csproj> "설정=ConfigWindow@600x500+click:일반"
```

그림마다 `.png`와, 화면의 글자와 위치를 적은 `.txt`가 나옵니다. 경로는 실행하면 나옵니다.

자주 쓰는 프로젝트에는 `snap init`으로 `snap.json`을 만들어 그림에 이름을 붙입니다. 그 뒤에는 저장소 어디서든 `snap run <이름>`입니다.

```json
{
  "plugin": "../../src/MyPlugin/MyPlugin.csproj",
  "scenario": "Snap.csproj",
  "leaveOut": ["logs"],
  "options": {},
  "shots": { "settings": "main:settings@900x700", "search": "main@900x700+click:검색+type:물약" }
}
```

| 명령 | 하는 일 |
|---|---|
| `snap run [이름 또는 이름=그림 ...]` | 빌드하고 찍습니다. 아무것도 안 적으면 `snap.json`의 전부 |
| `snap windows` | 플러그인의 창 목록 |
| `snap compare <라벨> <라벨>` | 두 번 찍은 것을 나란히 붙이고 얼마나 바뀌었는지 말합니다 |
| `snap sheet [라벨]` | 여러 장을 여섯 장씩 한 그림으로 |
| `snap init [csproj] [--scenario]` | `snap.json`(과 시나리오)을 만듭니다. `tools` 폴더가 있으면 `tools/snap`, 없으면 `snap` |
| `snap clean` | 이 프로젝트의 작업 파일을 지웁니다 |

**그림 하나**는 `이름=창:부분@너비x높이+동작+동작`입니다. 크기를 빼면 창이 스스로 정한 크기로 찍습니다. 창이 아닌 것(오버레이)은 `screen@1920x1080`입니다.

| 동작 | |
|---|---|
| `click:글자` `click:120,300` | 누르기. 같은 글자가 여럿이면 `click:저장#2`(위에서 두 번째). `dclick` `rclick`도 같음 |
| `hover:글자` | 마우스 올리기(툴팁). `away`는 치우기 |
| `type:글` `key:Enter` | 입력, 키 |
| `drag:가>나` `wheel:-3` | 끌기, 휠(음수가 아래로) |
| `wait:60` `until:글자` | 프레임 수만큼, 또는 글자가 나올 때까지(90초) 기다리기 |
| `snap:이름` | 중간에 한 장 더 |

글자 속의 `+`는 `\+`로 씁니다. 그림마다 프로세스가 따로라서, 한 그림에서 한 조작이 다른 그림에 남지 않습니다.

옵션: `--label <이름>`(결과를 따로 보관), `--set <설정>=<값>`(플러그인 설정 하나를 바꿔서), `--scale`(Dalamud 전체 배율), `--font-size`, `--no-build`, `--verbose`, `--game <폴더>`, `--background <rrggbb>`

## 플러그인이 그대로 안 뜰 때: 시나리오

생성자에서 게임 메모리를 읽는 플러그인은 혼자 뜨지 못합니다. `snap init --scenario`로 만든 `Scenario.cs`에서 창에 필요한 것만 만들어 줍니다. 플러그인의 `internal`과 `private`이 모두 열려 있습니다.

```csharp
public sealed class Scenario : SnapScenario
{
    private MainWindow main = null!;

    public override void Setup(SnapHost host)
    {
        var plugin = host.Blank<Plugin>();                          // 생성자를 부르지 않은 객체
        host.Set(plugin, "Config", host.LoadConfig<Configuration>()); // 실제 설정의 복사본, --set 반영
        host.AddWindow("main", main = new MainWindow(plugin));
    }

    // "main:settings"의 settings가 part로 옵니다.
    public override void Show(SnapHost host, string window, string part) => main.SelectTab(part);
}
```

| `SnapHost` | |
|---|---|
| `Service<T>()` `Provide<T>(값)` | Dalamud 서비스. 답을 정하지 않은 것은 빈 값을 줍니다 |
| `On<T>("이름", 값 또는 함수)` | 서비스의 답 정하기: `host.On<IClientState>("TerritoryType", (ushort)144)` |
| `Raise<T>("이벤트", ...)` | 서비스의 이벤트 일으키기 |
| `Create<T>()` `Blank<T>()` | 서비스를 넣어 생성자까지 부르기, 생성자 없이 만들기 |
| `Set` `SetStatic` `Get` | 접근 제한과 상관없이 값 넣고 읽기 |
| `LoadConfig<T>()` `ApplyOptions(객체)` | 설정 읽기, `--set` 값 넣기 |
| `Option("이름")` | 시나리오가 직접 쓰는 옵션 |
| `DataDir` `RealDataDir("이름")` | 이번 실행의 데이터 복사본, 실제 폴더(읽기만) |
| `GameData` | 게임 데이터(Lumina) |
| `AddWindow` `AddDrawing` | 그릴 창, 창이 아닌 그리기 |

## 알아 둘 점

- 게임의 네이티브 UI(애드온)와 게임 메모리에서 읽는 값은 없습니다. 그 값이 필요한 화면은 시나리오에서 데이터를 넣습니다.
- 다른 플러그인은 설치되지 않은 것으로 보입니다. IPC 호출은 실제처럼 `IpcNotReadyError`가 납니다.
- 한국 서버 클라이언트에서만 확인했습니다. 글로벌판 경로도 찾지만 시험해 보지 못했습니다.
- 배경 흐림은 그리지 않고, 창의 나타남과 사라짐 효과는 끕니다.
- 후킹은 걸리지 않습니다. 후킹한 함수는 불리지 않습니다.
- Dalamud 내부 서비스가 필요한 기능(SeString 그리기 등)은 예외로 알려 줍니다.

## 구조

Dalamud.dll의 사본을 만들어 게임 밖에서 돌게 네 군데만 고쳐 씁니다(`src/Snap/Cli/Patcher.cs`). 설치된 파일은 건드리지 않습니다. 작업 파일은 `%LocalAppData%\DalamudSnap`에 있습니다.

- `src/Snap/Cli`: 명령, 빌드, 비교
- `src/Snap/Host`: 서비스 대역, 글꼴, 그림, 시나리오, 찍기
- `src/Snap/Render`: 소프트웨어 렌더러, 화면의 글자 읽기
- `tests`: 흠을 일부러 넣은 견본 플러그인과 테스트 (`dotnet test tests/Snap.Tests`)
- `skill`: Claude Code 스킬 (`install-skill.ps1`)

빌드: `dotnet build src/Snap/Snap.csproj -c Release` (결과는 `bin`)
