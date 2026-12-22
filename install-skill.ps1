# Builds snap and puts its Claude Code skill where every project's session finds it.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
dotnet build "$root\src\Snap\Snap.csproj" -c Release -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$target = Join-Path $env:USERPROFILE '.claude\skills\dalamud-snap'
New-Item -ItemType Directory -Force $target | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)
$text = [IO.File]::ReadAllText("$root\skill\dalamud-snap\SKILL.md", $utf8).Replace('{{SnapHome}}', $root)
# Notes of your own for the installed skill, kept out of the repository.
$local = "$root\skill\local.md"
if (Test-Path $local) { $text = $text.TrimEnd() + "`n`n" + [IO.File]::ReadAllText($local, $utf8) }
[IO.File]::WriteAllText("$target\SKILL.md", $text, $utf8)
"installed $target"
