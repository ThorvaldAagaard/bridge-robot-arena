<#
Starts Q-Plus Bridge 17 for ABRA.

  powershell -ExecutionPolicy Bypass -File robots\QPlus\start.ps1 -Folder "C:\QBRIDGE"

-Folder is where QBRIDGE.EXE is. Q-Plus must be activated: start it by hand once first. Keep the window open while it plays; Ctrl+C
stops it. Do not use Q-Plus yourself while it plays here: both would use the same settings. docs/Robots.md tells more.
#>
param(
    [Parameter(Mandatory)] [string]$Folder,
    [int]$Port = 9101,                # the Open room; the Closed room gets the next port
    [string]$System = 'Q-SY2-X'       # what it plays: a file in CONFIG\BIDRULE, without .RCE
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath (Join-Path $Folder 'QBRIDGE.EXE'))) { throw "There is no QBRIDGE.EXE in $Folder." }
$Folder = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\')
if (-not (Test-Path -LiteralPath "$Folder\CONFIG\BIDRULE\$System.RCE")) { throw "There is no $System.RCE in $Folder\CONFIG\BIDRULE." }
$env:TM_VERSION_FILE = Join-Path $Folder 'QBRIDGE.EXE'

# The two settings files that connect.ps1 writes. Your own are kept beside them, and put back when the robot stops. If the computer
# stopped before that, the kept ones are still there, and they are yours.
$files = "$Folder\CONFIG\BIDRULE\DEFAULT.BRS", "$Folder\CONFIG\B-AUTO.CFB"
foreach ($file in $files) { if ((Test-Path -LiteralPath $file) -and -not (Test-Path -LiteralPath "$file.before-abra")) { Copy-Item -LiteralPath $file -Destination "$file.before-abra" } }
try {
    $connect = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$PSScriptRoot\connect.ps1`" {port} {seat} `"$Folder`" $System"
    & (Join-Path $PSScriptRoot '..\..\start-tm-robot.ps1') -Name QPlus -System QPlus-21GF -Port $Port -Command $connect
}
finally { foreach ($file in $files) { if (Test-Path -LiteralPath "$file.before-abra") { Move-Item -LiteralPath "$file.before-abra" -Destination $file -Force } } }
