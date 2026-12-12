# Sends one command to a running Nexus Desktop started with --dev and prints the answer.
# Usage: .\ctl.ps1 status     .\ctl.ps1 "viewpoint 0 monitoring"
param([Parameter(Mandatory, Position = 0, ValueFromRemainingArguments)][string[]]$Command)
$TimeoutMs = 5000
$pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'NexusDesktopCtl', [System.IO.Pipes.PipeDirection]::InOut)
try { $pipe.Connect($TimeoutMs) } catch { Write-Output "error: not running (no control pipe)"; exit 2 }
$enc = New-Object System.Text.UTF8Encoding($false)
$w = New-Object System.IO.StreamWriter($pipe, $enc); $w.AutoFlush = $true
$r = New-Object System.IO.StreamReader($pipe, $enc)
$w.WriteLine(($Command -join ' '))
$answer = $r.ReadLine()
$pipe.Dispose()
Write-Output ([regex]::Replace($answer, '\\(\\|n)', { param($m) if ($m.Groups[1].Value -eq 'n') { "`n" } else { '\' } }))


