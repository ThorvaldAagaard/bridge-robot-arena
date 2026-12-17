<#
Starts BBA for ABRA.

  powershell -ExecutionPolicy Bypass -File robots\BBA\start.ps1 -Folder "C:\BBA"

-Folder is where BBA.exe is. Keep the window open while it plays; Ctrl+C stops it. docs/Robots.md tells more.

A BBA from December 2026 or later answers the Seat Robot API itself. It answers one question at a time, so two are started, one for
each room. An older one plays through ABRA's wrapper, as a Table Manager robot: it then plays the one system in -System.

The folder "cards" has the systems BBA itself plays: BBA-21GF, BBA-Sayc and GIB-BBO. A file of the same name in BBA's folder is used first.
#>
param(
    [Parameter(Mandatory)] [string]$Folder,
    [int]$Port = 9101,           # the Open room; the Closed room gets the next port
    [string]$System = 'BBA-21GF', # a .bbsa file in BBA's folder or in "cards"; only for the Table Manager
    [switch]$TableManager        # through the wrapper, also when BBA can answer itself
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $Folder 'BBA.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "There is no BBA.exe in $Folder." }
$Folder = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\'); $exe = Join-Path $Folder 'BBA.exe'
$version = (Get-Item -LiteralPath $exe).VersionInfo.FilePrivatePart   # 0.00.8745
$cards = Join-Path $PSScriptRoot 'cards'

function Start-ThroughWrapper {
    $card = $Folder, $cards | ForEach-Object { Join-Path $_ "$System.bbsa" } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $card) {
        $known = ($Folder, $cards | ForEach-Object { Get-ChildItem -LiteralPath $_ -Filter *.bbsa }).BaseName | Sort-Object -Unique
        throw "There is no $System.bbsa. Choose one of: $($known -join ', ')."
    }
    $env:TM_VERSION_FILE = $exe
    $command = "`"$exe`" --CC1 `"$card`" --CC2 `"$card`" --TM_MEMBER {seatindex} --SERVER 127.0.0.1 --PORT {port} --ALERTS 2"
    & (Join-Path $PSScriptRoot '..\..\start-tm-robot.ps1') -Name BBA -System $System -Port $Port -Command $command
}

if ($TableManager -or $version -lt 8745) { Start-ThroughWrapper; return }

# BBA reads its systems from its own folder. Those it lacks are copied there; a file that is there is never changed.
foreach ($file in Get-ChildItem -LiteralPath $cards -Filter *.bbsa) {
    if (Test-Path -LiteralPath (Join-Path $Folder $file.Name)) { continue }
    Copy-Item -LiteralPath $file.FullName -Destination $Folder
    Write-Host "Copied the system $($file.BaseName) to $Folder."
}

$rooms = @()
$answer = $null
try {
    foreach ($p in $Port, ($Port + 1)) { $rooms += Start-Process -FilePath $exe -WorkingDirectory $Folder -PassThru -ArgumentList "--TM_SEAT_API 2 --SERVER 0.0.0.0 --PORT $p --PD 1" }
    Write-Host "Waiting for BBA to answer."
    $until = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $until) {
        if ($rooms | Where-Object HasExited) { throw "BBA stopped at once. Is port $Port or $($Port + 1) in use?" }
        try { $answer = Invoke-RestMethod "http://127.0.0.1:$Port/" -TimeoutSec 5; break } catch { Start-Sleep -Seconds 1 }
    }
    if ($answer) {
        Write-Host "`nBBA $($answer.version) is ready. In ABRA, open Robots and write these addresses:`n"
        Write-Host "  Open room:    http://localhost:$Port"
        Write-Host "  Closed room:  http://localhost:$($Port + 1)"
        Write-Host "`nIf ABRA runs on another computer, write $($env:COMPUTERNAME) (or this computer's IP address) instead of localhost."
        Write-Host "`nKeep this window open while the robot plays. Ctrl+C stops the robot."
        while (-not ($rooms | Where-Object HasExited)) { Start-Sleep -Seconds 1 }
        Write-Host 'One BBA has stopped, so the robot is stopped.'
    }
}
finally { foreach ($r in $rooms) { if (-not $r.HasExited) { taskkill /PID $r.Id /T /F | Out-Null } } }

# The first builds numbered 8745 cannot answer by themselves: they only open their window.
if (-not $answer) {
    Write-Host 'This BBA cannot answer ABRA by itself, so it plays through the wrapper.'
    Start-ThroughWrapper
}
