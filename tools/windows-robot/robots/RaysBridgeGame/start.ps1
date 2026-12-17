<#
Starts Ray's Bridge Game for ABRA.

  powershell -ExecutionPolicy Bypass -File robots\RaysBridgeGame\start.ps1 -Folder "C:\raysbb"

-Folder is where raysbb.jar is. It needs Java 25 or newer. Keep the window open while it plays; Ctrl+C stops it. docs/Robots.md tells more.
#>
param(
    [Parameter(Mandatory)] [string]$Folder,
    [int]$Port = 9101,       # the Open room; the Closed room gets the next port
    [string]$Java            # java.exe, if the script does not find the right one
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath (Join-Path $Folder 'raysbb.jar'))) { throw "There is no raysbb.jar in $Folder." }
$Folder = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\')

# Java's version is in the file "release", in the folder above bin.
function Get-JavaVersion([string]$exe) {
    $release = Join-Path (Split-Path (Split-Path $exe)) 'release'
    if ((Test-Path -LiteralPath $release) -and (Get-Content -LiteralPath $release -Raw) -match 'JAVA_VERSION="(\d+)') { [int]$Matches[1] } else { 0 }
}
$places = @($Java, "$Folder\jre\bin\java.exe", $(if ($env:JAVA_HOME) { "$env:JAVA_HOME\bin\java.exe" })) +
    @(Get-Command java.exe -All -ErrorAction SilentlyContinue | ForEach-Object Source) +
    @(Get-ChildItem "$env:ProgramFiles\Eclipse Adoptium\*\bin\java.exe", "$env:ProgramFiles\Java\*\bin\java.exe" -ErrorAction SilentlyContinue | ForEach-Object FullName)
$found = $places | Where-Object { $_ -and (Test-Path -LiteralPath $_) -and (Get-JavaVersion $_) -ge 25 } | Select-Object -First 1
if (-not $found) { throw 'Ray''s Bridge Game needs Java 25 or newer. Get it, free, from https://adoptium.net, or write where java.exe is after -Java.' }

$env:TM_VERSION_FILE = Join-Path $Folder 'raysbb.jar'
$connect = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$PSScriptRoot\connect.ps1`" {port} {seat} `"$Folder`" `"$found`""
& (Join-Path $PSScriptRoot '..\..\start-tm-robot.ps1') -Name RaysBridgeGame -System Rays-Sayc -Port $Port -Command $connect
