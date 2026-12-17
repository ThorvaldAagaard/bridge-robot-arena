<#
Starts WBridge5 for ABRA, with the settings file that fits each opponent (the folder "cards").

  powershell -ExecutionPolicy Bypass -File robots\WBridge5\start.ps1 -Folder "C:\WBridge5"

-Folder is where Wbridge5.exe is. Your own copy is not touched: WBridge5 plays from copies of it.
Keep the window open while it plays; Ctrl+C stops it. docs/Robots.md tells more.
#>
param(
    [Parameter(Mandatory)] [string]$Folder,
    [int]$Port = 9101        # the Open room; the Closed room gets the next port
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $Folder 'Wbridge5.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "There is no Wbridge5.exe in $Folder." }
$Folder = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\')
$env:TM_VERSION_FILE = Join-Path $Folder 'Wbridge5.exe'
$seat = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$PSScriptRoot\seat.ps1`" {port} {seat} `"$Folder`""
& (Join-Path $PSScriptRoot '..\..\start-tm-robot.ps1') -Name WBridge5 -System WBridge5-Sayc -Port $Port -Command $seat
