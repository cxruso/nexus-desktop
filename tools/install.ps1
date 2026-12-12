# Installs (or updates) the room into a permanent folder, with its own .NET 10 runtime (D67, D68).
#
#   powershell -ExecutionPolicy Bypass -File tools\install.ps1 [-Target C:\NexusDesktop] [-NoUserData]
#
# - Builds a Release copy, adds runtime\ (hostfxr + the .NET and Windows Desktop frameworks, copied from the
#   .NET 10 SDK on this PC, so the installed room needs no .NET of its own) and assets\ (from assets\ or devdata).
# - Mirrors it into -Target. Only a folder this script made (it holds .nexusdesktop-install) is ever replaced.
# - Gives the installed room the dev room's settings, but only where the user has none yet (never overwrites):
#   room.json -> %APPDATA%\NexusDesktop; light mode, feed panel layout, Twitch sign-in -> %LOCALAPPDATA%\NexusDesktop.
#   -NoUserData skips that; the room then starts from its built-in default room.
# - No registry change, no admin rights. Undo with tools\uninstall.ps1.
#
# Run it from outside the Claude app (Explorer, a normal terminal): inside the app, %APPDATA% and %LOCALAPPDATA% are a
# private copy that the installed room would never see.
param(
    [string]$Target = 'C:\NexusDesktop',
    [switch]$NoUserData,
    [string]$Log = ''
)
$ErrorActionPreference = 'Stop'
$app = Split-Path -Parent $PSScriptRoot
if ($Log -eq '') { $Log = Join-Path $PSScriptRoot 'install-last.log' }
Start-Transcript -Path $Log -Force | Out-Null
try {
    "install $(Get-Date -Format s) from $app to $Target"

    # .NET 10 SDK: DOTNET_ROOT, a normal install (Program Files or on PATH), or the author's private copy (seen at the
    # first path inside the Claude app, at the second from anywhere else). The first that has a 10.x SDK wins.
    $onPath = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    $dotnetRoot = @($env:DOTNET_ROOT, "$env:ProgramFiles\dotnet", $(if ($onPath) { Split-Path $onPath.Source }),
                    "$env:LOCALAPPDATA\Microsoft\dotnet10",
                    "$env:LOCALAPPDATA\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\Microsoft\dotnet10") |
        Where-Object { $_ -and (Test-Path (Join-Path $_ 'dotnet.exe')) -and (Get-ChildItem (Join-Path $_ 'sdk') -Directory -Filter '10.*' -ErrorAction SilentlyContinue) } |
        Select-Object -First 1
    if (-not $dotnetRoot) { throw '.NET 10 SDK not found: install it from https://dotnet.microsoft.com/download/dotnet/10.0' }
    # the room's graphics: assets\ next to src\ (unzipped from the GitHub release), or the dev data's copy
    $assets = @("$app\assets", "$app\devdata\data\assets") | Where-Object { Test-Path (Join-Path $_ 'command-manifest.json') } | Select-Object -First 1
    if (-not $assets) { throw "the room's assets are missing: unzip NexusDesktop-assets.zip from the GitHub release into $app\assets" }
    "dotnet: $dotnetRoot"
    $env:DOTNET_ROOT = $dotnetRoot

    $running = Get-Process NexusDesktop -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($Target, 'OrdinalIgnoreCase') }
    if ($running) { throw "the installed room is running (pid $($running.Id -join ', ')); exit it first (Ctrl+Alt+Shift+Q or the tray menu)" }

    $marker = '.nexusdesktop-install'
    if ((Test-Path $Target) -and -not (Test-Path (Join-Path $Target $marker)) -and (Get-ChildItem $Target -Force | Select-Object -First 1)) {
        throw "$Target exists, is not empty and was not made by this script; not touching it"
    }

    # 1. Release build into a staging folder
    $stage = Join-Path $env:TEMP 'NexusDesktop-stage'
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    & "$dotnetRoot\dotnet.exe" publish "$app\src\NexusDesktop.Host\NexusDesktop.Host.csproj" -c Release -o $stage --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "build failed ($LASTEXITCODE)" }
    # every local import of the page must resolve (D68: a copy without renderer\vendor left the room black)
    $missing = Get-ChildItem "$stage\renderer" -Recurse -Include *.js, *.html | ForEach-Object {
        $f = $_
        Select-String -Path $f.FullName -Pattern "(?:from|import)\s*\(?\s*['""](\.[^'""]+)['""]" -AllMatches | ForEach-Object { $_.Matches } |
            Where-Object { -not (Test-Path ([IO.Path]::GetFullPath((Join-Path $f.DirectoryName $_.Groups[1].Value)))) } |
            ForEach-Object { "$($_.Groups[1].Value) (from $($f.Name))" } }
    if ($missing) { throw "the page is incomplete, missing: $($missing -join '; ')" }
    'page: all imports present'

    # 2. runtime\: the newest 10.x of hostfxr and of both frameworks
    $newest = { param($dir) Get-ChildItem $dir -Directory | Where-Object { $_.Name -like '10.*' } |
                Sort-Object { [version]($_.Name -replace '-.*$', '') } | Select-Object -Last 1 }
    $parts = @(
        @{ From = 'host\fxr'; Item = (& $newest "$dotnetRoot\host\fxr") },
        @{ From = 'shared\Microsoft.NETCore.App'; Item = (& $newest "$dotnetRoot\shared\Microsoft.NETCore.App") },
        @{ From = 'shared\Microsoft.WindowsDesktop.App'; Item = (& $newest "$dotnetRoot\shared\Microsoft.WindowsDesktop.App") })
    foreach ($p in $parts) {
        if (-not $p.Item) { throw "no 10.x in $dotnetRoot\$($p.From)" }
        $to = Join-Path $stage "runtime\$($p.From)"
        New-Item -ItemType Directory $to -Force | Out-Null
        Copy-Item $p.Item.FullName (Join-Path $to $p.Item.Name) -Recurse
        "runtime: $($p.From)\$($p.Item.Name)"
    }

    # 3. assets\: the room's graphics
    Copy-Item $assets (Join-Path $stage 'assets') -Recurse
    "assets: $assets"
    Set-Content (Join-Path $stage $marker) "Installed by tools\install.ps1 on $(Get-Date -Format s). Remove with tools\uninstall.ps1." -Encoding UTF8

    # 4. into place: the folder becomes an exact copy of the staging folder
    New-Item -ItemType Directory $Target -Force | Out-Null
    robocopy $stage $Target /MIR /NFL /NDL /NJH /NP /R:2 /W:1 | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copy failed (robocopy $LASTEXITCODE)" }
    Remove-Item $stage -Recurse -Force
    $size = (Get-ChildItem $Target -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
    "installed: $Target ({0:N0} MB)" -f $size

    # 5. the user's settings, only where there are none yet
    if (-not $NoUserData) {
        $configDir = Join-Path $env:APPDATA 'NexusDesktop'
        $dataDir = Join-Path $env:LOCALAPPDATA 'NexusDesktop'
        $seed = @(
            @{ From = "$app\devdata\config\room.json"; To = "$configDir\room.json" },
            @{ From = "$app\devdata\data\light-mode.txt"; To = "$dataDir\light-mode.txt" },
            @{ From = "$app\devdata\data\hud-layout.json"; To = "$dataDir\hud-layout.json" },
            @{ From = "$app\devdata\data\twitch-auth.bin"; To = "$dataDir\twitch-auth.bin" })
        foreach ($s in $seed) {
            $name = Split-Path $s.To -Leaf
            if (Test-Path $s.To) { "settings: $name kept (already there)" }
            elseif (-not (Test-Path $s.From)) { "settings: $name skipped (none in the dev data)" }
            else { New-Item -ItemType Directory (Split-Path $s.To) -Force | Out-Null; Copy-Item $s.From $s.To; "settings: $name copied" }
        }
    }
    'done'
}
catch {
    "FAILED: $($_.Exception.Message)"
    exit 1
}
finally {
    Stop-Transcript | Out-Null
}
