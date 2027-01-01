# Starts one WBridge5 for one seat. Abra.TmSeatApi runs it, through start.ps1 or the Dockerfile:  seat.ps1 {port} {seat} <folder>
#
# WBridge5 reads how both sides play from WBRIDGE5.INI when it starts: Ns... is North-South, EO... is East-West, and so
# are ...NS and ...EO (SignalNS, SignalEO: how the side signals and leads). The files in "cards" hold WBridge5's own system under
# Ns and an opponent's under EO. Abra.TmSeatApi starts WBridge5 again when it meets another opponent, and says which in
# ABRA_OPPONENT; the file is then written for the side WBridge5 sits on this time.
param([Parameter(Mandatory)] [int]$Port, [Parameter(Mandatory)] [string]$Seat, [Parameter(Mandatory)] [string]$Folder)
$ErrorActionPreference = 'Stop'
$side = if ($Seat -match '^[NS]') { 'NS' } else { 'EW' }

# Both rooms play at once, and WBridge5 sits on the other side in the second: each side needs a folder, with an INI, of its own.
$dir = Join-Path $(if ($env:LOCALAPPDATA) { $env:LOCALAPPDATA } else { $env:TEMP }) "ABRA\WBridge5-$side"
$mutex = New-Object Threading.Mutex($false, "Global\abra-wbridge5-$side")
[void]$mutex.WaitOne(60000)
try {
    $mine = Join-Path $dir 'Wbridge5.exe'; $yours = Join-Path $Folder 'Wbridge5.exe'
    if (-not (Test-Path -LiteralPath $mine) -or (Get-Item -LiteralPath $mine).LastWriteTimeUtc -ne (Get-Item -LiteralPath $yours).LastWriteTimeUtc) {
        New-Item -ItemType Directory -Force $dir | Out-Null
        Copy-Item -Path (Join-Path $Folder '*') -Destination $dir -Recurse -Force
    }

    # A robot there is no file for is read as GIB, whose 2/1 is the most common.
    $card = Join-Path $PSScriptRoot "cards\WBridge5-$($env:ABRA_OPPONENT).INI"
    if (-not $env:ABRA_OPPONENT -or -not (Test-Path -LiteralPath $card)) { $card = Join-Path $PSScriptRoot 'cards\WBridge5-GIB.INI' }

    $latin1 = [Text.Encoding]::GetEncoding(28591)
    # A side's setting: NsMic / EoMic in [Ench], SignalNS / SignalEO in [WBR5]. "*" stands for the side, so the two kinds stay apart.
    function Get-SideKey([string]$line) {
        if ($line -match '^(ns|eo)([^=]+)=') { @{ Side = $Matches[1].ToLowerInvariant(); Name = "*$($Matches[2])".ToLowerInvariant() } }
        elseif ($line -match '^([^=]+?)(ns|eo)=') { @{ Side = $Matches[2].ToLowerInvariant(); Name = "$($Matches[1])*".ToLowerInvariant() } }
    }
    $values = @{}
    $lines = [IO.File]::ReadAllText($card, $latin1) -split "`r?`n"
    foreach ($l in $lines) { if ($k = Get-SideKey $l) { $values["$($k.Side)|$($k.Name)"] = $l.Substring($l.IndexOf('=') + 1) } }
    $out = foreach ($l in $lines) {
        if ($env:ABRA_SCORING -and $l -match '^Agres=') { "Agres=$(if ($env:ABRA_SCORING -eq 'MP') { 1 } else { 0 })"; continue }   # matchpoints or IMPs
        if ($side -eq 'EW' -and ($k = Get-SideKey $l)) {
            $other = "$(if ($k.Side -eq 'ns') { 'eo' } else { 'ns' })|$($k.Name)"
            if ($values.ContainsKey($other)) { $l.Substring(0, $l.IndexOf('=') + 1) + $values[$other]; continue }
        }
        $l
    }
    [IO.File]::WriteAllText((Join-Path $dir 'WBRIDGE5.INI'), ($out -join "`r`n"), $latin1)
    Write-Host "WBridge5 $Seat plays with $(Split-Path -Leaf $card)"
    $p = Start-Process -FilePath $mine -ArgumentList "Autoconnect $Port" -WorkingDirectory $dir -PassThru
    Start-Sleep -Milliseconds 700   # it has read the INI before the next seat may write it
}
finally { $mutex.ReleaseMutex() }
$p.WaitForExit()
exit $p.ExitCode
