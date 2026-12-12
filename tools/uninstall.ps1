# Removes the installed room (tools\install.ps1).
#
#   powershell -ExecutionPolicy Bypass -File tools\uninstall.ps1 [-Target C:\NexusDesktop] [-RemoveUserData]
#
# - Removes the install folder, only if install.ps1 made it (it holds .nexusdesktop-install).
# - Removes the room's start-with-Windows entry, if there is one.
# - Keeps the user's settings and data (%APPDATA%\NexusDesktop, %LOCALAPPDATA%\NexusDesktop) unless
#   -RemoveUserData is given. The source project is never touched.
# Run it from outside the Claude app, like install.ps1.
param(
    [string]$Target = 'C:\NexusDesktop',
    [switch]$RemoveUserData
)
$ErrorActionPreference = 'Stop'
try {
    $running = Get-Process NexusDesktop -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($Target, 'OrdinalIgnoreCase') }
    if ($running) { throw "the installed room is running (pid $($running.Id -join ', ')); exit it first (Ctrl+Alt+Shift+Q or the tray menu)" }

    if (Test-Path $Target) {
        if (-not (Test-Path (Join-Path $Target '.nexusdesktop-install'))) { throw "$Target was not made by install.ps1; not touching it" }
        Remove-Item $Target -Recurse -Force
        "removed $Target"
    } else { "$Target is not there" }

    # the sign-in task (D80), only if it starts this install's exe
    $task = (schtasks.exe /Query /TN NexusDesktop /XML 2>$null) -join "`n"
    if ($LASTEXITCODE -eq 0 -and $task -match [regex]::Escape((Join-Path $Target 'NexusDesktop.exe'))) {
        schtasks.exe /Delete /TN NexusDesktop /F | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'could not delete the NexusDesktop sign-in task' }
        'removed the start-with-Windows task'
    }
    # the older Run value (D69), if a copy from before D80 left one
    $run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (Get-ItemProperty $run -Name NexusDesktop -ErrorAction SilentlyContinue) {
        Remove-ItemProperty $run -Name NexusDesktop
        'removed the start-with-Windows Run value'
    }
    $approved = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
    if (Get-ItemProperty $approved -Name NexusDesktop -ErrorAction SilentlyContinue) {
        Remove-ItemProperty $approved -Name NexusDesktop   # Task Manager's on/off record for it
    }

    if ($RemoveUserData) {
        foreach ($d in (Join-Path $env:APPDATA 'NexusDesktop'), (Join-Path $env:LOCALAPPDATA 'NexusDesktop')) {
            if (Test-Path $d) { Remove-Item $d -Recurse -Force; "removed $d" }
        }
    } else { 'settings and data kept' }
    'done'
}
catch {
    "FAILED: $($_.Exception.Message)"
    exit 1
}
