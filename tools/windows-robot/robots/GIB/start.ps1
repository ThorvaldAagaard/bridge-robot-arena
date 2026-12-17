<#
Starts GIB 6.2 for ABRA. GIB itself does not know the Table Manager, so TMGib.exe speaks for it. It is in
https://github.com/ThorvaldAagaard/Bridge-Robot-Utilities

  powershell -ExecutionPolicy Bypass -File robots\GIB\start.ps1 -Folder "C:\GIB" -TMGib "C:\Utilities\TMGib.exe"

-Folder is where GIB's bridge.exe, EVAL.DAT and MB.TXT are, together. Keep the window open while it plays; Ctrl+C stops it. docs/Robots.md tells more.

GIB bids as sys.ns and sys.ew in its folder say. If it has neither, the two in "cards" are copied there.
#>
param(
    [Parameter(Mandatory)] [string]$Folder,
    [Parameter(Mandatory)] [string]$TMGib,
    [int]$Port = 9101,       # the Open room; the Closed room gets the next port
    [int]$Deals = 100,       # how many hands it imagines for each card: fewer is faster and weaker
    [switch]$BuiltIn         # bid as GIB does by itself, without sys.ns and sys.ew
)
$ErrorActionPreference = 'Stop'
foreach ($file in 'bridge.exe', 'EVAL.DAT', 'MB.TXT') {
    if (Test-Path -LiteralPath (Join-Path $Folder $file)) { continue }
    $there = Get-ChildItem -LiteralPath $Folder -Recurse -Filter $file -ErrorAction SilentlyContinue | Select-Object -First 1
    throw "There is no $file in $Folder. GIB needs bridge.exe, EVAL.DAT and MB.TXT in one folder.$(if ($there) { " There is one at $($there.FullName): copy it there." })"
}
if (-not (Test-Path -LiteralPath $TMGib)) { throw "There is no TMGib.exe at $TMGib." }
$Folder = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\'); $TMGib = (Resolve-Path -LiteralPath $TMGib).Path
$files = 'sys.ns', 'sys.ew'
if (-not $BuiltIn -and -not ($files | Where-Object { Test-Path -LiteralPath (Join-Path $Folder $_) })) {
    foreach ($file in $files) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot "cards\$file") -Destination $Folder }
    Write-Host "Copied GIB's system, sys.ns and sys.ew, to $Folder."
}
$asked = if (-not $BuiltIn -and (Test-Path -LiteralPath (Join-Path $Folder 'sys.ns'))) { 'true' } else { 'false' }
# The opponents are told the card that describes GIB best: 6.2 with the two files, or GIB as it plays on BBO.
$system = if ($asked -eq 'true') { 'GIB-21GF' } else { 'GIB-BBO' }
$command = "`"$TMGib`" -s {seat} -p {port} -n GIB -g `"$Folder`" -b $asked -t 300 --simdecl {deals} --simdef $Deals -o 1"
# GIB's bridge.exe stops on some hands. The wrapper then starts it again with fewer deals and finishes the board.
$env:TM_CRASH_PATTERN = 'GIB exited'
$env:TM_FALLBACK_COMMAND = $command -replace '\{deals\}', '50'
$env:TM_VERSION = '6.2'
& (Join-Path $PSScriptRoot '..\..\start-tm-robot.ps1') -Name GIB -System $system -Port $Port -Command ($command -replace '\{deals\}', "$Deals")
