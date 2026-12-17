<#
Starts Micro Bridge 14 for ABRA.

  powershell -ExecutionPolicy Bypass -File robots\MicroBridge\start.ps1 -Folder "C:\mbridge14"

-Folder is the folder with NormalSet and TournametSet in it. Keep the window open while it plays; Ctrl+C stops it. docs/Robots.md tells more.
#>
param(
    [Parameter(Mandatory)] [string]$Folder,
    [int]$Port = 9101,                               # the Open room; the Closed room gets the next port
    [ValidateRange(1, 9)] [int]$PlayLevel = 8        # 9 plays a little better, and takes three times as long
)
$ErrorActionPreference = 'Stop'
foreach ($file in 'NormalSet\BIN\MBridge.exe', 'TournametSet\vsOtherRobot\Micro_N\MB.INI') {
    if (-not (Test-Path -LiteralPath (Join-Path $Folder $file))) { throw "There is no $file in $Folder. Write the folder that has NormalSet and TournametSet in it after -Folder." }
}
$Folder = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\')
$env:TM_ALERTS = '0'      # it opens a window when an opponent alerts; the explanation alone is fine
$env:TM_VERSION_FILE = Join-Path $Folder 'NormalSet\BIN\MBridge.exe'
$script = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File'
$env:TM_ALERT_TEXT_CMD = "$script `"$PSScriptRoot\explain.ps1`" {port} {seat} {call}"
& (Join-Path $PSScriptRoot '..\..\start-tm-robot.ps1') -Name MicroBridge -System MicroBridge -Port $Port `
    -Command "$script `"$PSScriptRoot\connect.ps1`" {port} {seat} `"$Folder`" $PlayLevel"
