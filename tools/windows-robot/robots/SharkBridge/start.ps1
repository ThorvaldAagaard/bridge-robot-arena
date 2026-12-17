<#
Starts Shark Bridge (PowerShark) for ABRA.

  powershell -ExecutionPolicy Bypass -File robots\SharkBridge\start.ps1

-Folder is where SharkBridge.exe is, if it is not in the usual place. It plays the system you have chosen in Shark Bridge.
Keep the window open while it plays; Ctrl+C stops it. docs/Robots.md tells more.
#>
param(
    [string]$Folder = "${env:ProgramFiles(x86)}\Shark Bridge",
    [int]$Port = 9101        # the Open room; the Closed room gets the next port
)
$ErrorActionPreference = 'Stop'
foreach ($file in 'SharkBridge.exe', 'systemns.xml') {
    if (-not (Test-Path -LiteralPath (Join-Path $Folder $file))) { throw "There is no $file in $Folder. Write the right folder after -Folder." }
}
$Folder = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\')
$env:TM_VERSION_FILE = Join-Path $Folder 'SharkBridge.exe'
$connect = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$PSScriptRoot\connect.ps1`" {port} {seat} `"$Folder`""
& (Join-Path $PSScriptRoot '..\..\start-tm-robot.ps1') -Name PowerShark -System Shark-Sayc -Port $Port -Command $connect
