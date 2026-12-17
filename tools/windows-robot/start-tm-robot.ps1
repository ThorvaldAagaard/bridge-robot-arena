<#
Starts a Table Manager robot for ABRA: two wrappers (Abra.TmSeatApi), one for each room. The wrappers start the
robot's program themselves. Keep this window open while the robot plays; Ctrl+C stops everything.

  powershell -ExecutionPolicy Bypass -File start-tm-robot.ps1 -Name "My robot" -System SAYC -Command "C:\MyRobot\MyRobot.exe Autoconnect {port}"

{port} is where the port number goes. {seatindex} (0-3) and {seat} (North, East, South, West) can be used too.
#>
param(
    [Parameter(Mandatory)] [string]$Name,
    [Parameter(Mandatory)] [string]$Command,
    [Parameter(Mandatory)] [string]$System,   # the convention card it plays, e.g. SAYC, 21GF, WBridge5-Sayc
    [int]$Port = 9101                         # the Open room; the Closed room gets the next port
)
$ErrorActionPreference = 'Stop'
if ($Command -notmatch '\{port\}') { throw 'The command must contain {port}, where the port number goes.' }

# From the download (abra-windows-robot.zip) the wrapper lies beside this file; from the source code it is built first.
$wrapper = Join-Path $PSScriptRoot 'Abra.TmSeatApi.exe'
if (-not (Test-Path $wrapper)) {
    $project = Join-Path $PSScriptRoot '..\..\src\Abra.TmSeatApi'
    if (-not (Test-Path $project)) { throw "Abra.TmSeatApi.exe is missing. Unpack the whole zip file, not only this script." }
    dotnet build $project -c Release -v quiet --nologo
    if ($LASTEXITCODE -ne 0) { throw 'The wrapper could not be built.' }
    $wrapper = Join-Path $project 'bin\Release\net10.0\Abra.TmSeatApi.exe'
}

$env:TM_COMMAND = $Command; $env:TM_NAME = $Name; $env:TM_SYSTEM = $System
$rooms = @()
try {
    foreach ($p in $Port, ($Port + 1)) {
        $env:ASPNETCORE_URLS = "http://0.0.0.0:$p"
        $rooms += Start-Process $wrapper -WorkingDirectory (Split-Path $wrapper) -PassThru -NoNewWindow
    }
    Start-Sleep -Seconds 3
    if ($rooms | Where-Object HasExited) { throw "A wrapper stopped at once. Is port $Port or $($Port + 1) in use?" }
    Write-Host "`n$Name is ready. In ABRA, open Robots and write this address:`n"
    Write-Host "  http://localhost:$Port"
    Write-Host "`nIf ABRA runs on another computer:  http://$($env:COMPUTERNAME):$Port  (or this computer's IP address)"
    Write-Host "`nKeep this window open while the robot plays. Ctrl+C stops the robot."
    while (-not ($rooms | Where-Object HasExited)) { Start-Sleep -Seconds 1 }
    Write-Host 'A wrapper has stopped, so the robot is stopped.'
}
finally {
    foreach ($r in $rooms) { if (-not $r.HasExited) { taskkill /PID $r.Id /T /F | Out-Null } }
}
