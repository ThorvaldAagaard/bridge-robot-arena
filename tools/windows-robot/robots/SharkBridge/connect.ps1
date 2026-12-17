# One seat of Shark Bridge (PowerShark). ABRA's helper starts this with the port, the seat and the folder of Shark Bridge; start.ps1 does
# the rest. Shark Bridge can only join a table from the window "Connect as Robot", so this script fills it in and presses Connect.
#
# Shark plays from a folder of its own for each seat, with two files that say how each side bids and signals: systemns.xml and systemew.xml.
# Its own side gets the file from your Shark Bridge, so it plays the system you have chosen there. The opponents' side gets the one in
# "cards" that is nearest to what the opponent plays.
param([Parameter(Mandatory)][int]$Port, [Parameter(Mandatory)][string]$Seat, [Parameter(Mandatory)][string]$Folder)
$Robot = 'SharkBridge'
. (Join-Path $PSScriptRoot '..\shared.ps1')

# The opponent's name in ABRA: the file in "cards", and the name in Shark's own list "Opponents are".
# A file named '' is Shark's own.
$opponents = @{
    BridgeBaron = 'GIB', 'Bridge Baron';      Lia = 'Lia', 'Lia';                    WBridge5 = 'WBridge5', 'Wbridge5'
    BRL = 'Natural', 'Wbridge5';              'BRL-WBridge' = 'Natural', 'Wbridge5'; 'BRL-StrongPass' = '', 'Shark Bridge'
    RoboBridge = 'SAYC', 'Robobridge';        MicroBridge = 'SAYC', 'Micro Bridge';  RaysBridgeGame = 'SAYC', 'Shark Bridge'
    QPlus = 'WBridge5', 'Q-Plus';             Pidgin = 'Natural', 'Shark Bridge';    PowerShark = '', 'Shark Bridge'
    Brill = 'Brill', 'GIB'
}
$opponent = if ($env:ABRA_OPPONENT) { $env:ABRA_OPPONENT } else { 'GIB' }
# Any other robot is read as GIB, which plays the most common 2/1.
$card, $known = if ($opponents.ContainsKey($opponent)) { $opponents[$opponent] } else { 'GIB', 'GIB' }

# ---- The seat's folder -------------------------------------------------------------------------------------------------------
# Shark finds its files from the folder it is started in, so that folder gets links to the folders of the installation.
$seatFolder = New-SeatFolder $Port $Seat
$appData = Join-Path $seatFolder 'appdata'
New-Item -ItemType Directory -Force (Join-Path $appData 'Shark Bridge') | Out-Null
foreach ($sub in Get-ChildItem -LiteralPath $Folder -Directory) { New-Item -ItemType Junction -Path (Join-Path $seatFolder $sub.Name) -Target $sub.FullName | Out-Null }
Get-ChildItem -LiteralPath $Folder -File | Where-Object { $_.Extension -in '.xml', '.csv', '.txt' } | Copy-Item -Destination $seatFolder
$own, $other = if ($Seat -in 'North', 'South') { 'ns', 'ew' } else { 'ew', 'ns' }
$ownCard = Join-Path $Folder 'systemns.xml'
$theirCard = if ($card) { Join-Path $PSScriptRoot "cards\$card.xml" } else { $ownCard }
Copy-Item -LiteralPath $ownCard -Destination (Join-Path $seatFolder "system$own.xml") -Force
Copy-Item -LiteralPath $theirCard -Destination (Join-Path $seatFolder "system$other.xml") -Force

# How the opponents lead and signal, as far as Shark's choices can say it.
$carding = Find-Carding $opponent
if ($carding) {
    $length = @{ thirdFifth = '1-3-5'; thirdAndLowest = '1-3-5'; count = '1-3-5'; fourthBest = '2-4'; secondFourth = '2-4'; fourthBestFromHonours = '4FromHonours' }
    $signals = $carding.signals
    $given = @($signals.onPartnersLead.suit, $signals.onPartnersLead.notrump, $signals.onDeclarersLead.suit, $signals.onDeclarersLead.notrump)
    $values = @{
        HonourLeads     = @{ top = 'Standard'; rusinow = 'Rusinow'; trelde = 'Trelde' }["$($carding.leads.suit.touchingHonours)"]
        SmallLeads      = $length["$($carding.leads.suit.length)"]
        SmallLeadsNT    = $length["$($carding.leads.notrump.length)"]
        ShortSmallLeads = @{ top = 'MUD'; low = '2-4' }["$($carding.leads.suit.fromDoubleton)"]
    }
    if ($given -notcontains $null) {
        $values.Encourage = if ($given -notcontains 'attitude') { 'DontUse' } else { @{ highEncourages = 'EncourageHigh'; lowEncourages = 'EncourageLow'; oddEncourages = 'Roman' }["$($signals.attitude)"] }
        $values.lengthSignal = if ($given -notcontains 'count') { 'DontUse' } else { @{ highLowEven = 'Normal'; highLowOdd = 'Malmo' }["$($signals.count)"] }
    }
    $file = Join-Path $seatFolder "system$other.xml"
    $text = [IO.File]::ReadAllText($file)
    foreach ($key in $values.Keys) { if ($values[$key]) { $text = $text -replace "<$key>[^<]*</$key>", "<$key>$($values[$key])</$key>" } }
    [IO.File]::WriteAllText($file, $text)
}

# Your own settings, such as how long it thinks, and the address of the table. Shark uses the address from here, not from the window.
$mine = Join-Path $env:APPDATA 'Shark Bridge\SharkBridge1_5.ini'
$settings = @(if (Test-Path -LiteralPath $mine) { Get-Content -LiteralPath $mine | Where-Object { $_ -notmatch '^(HostIPAddress|LastPlayedAgainst|disableAlerts)=' } })
$settings + 'HostIPAddress=127.0.0.1', 'disableAlerts=FALSE' | Set-Content -LiteralPath (Join-Path $appData 'Shark Bridge\SharkBridge1_5.ini') -Encoding Default

# ---- Start it, and connect ---------------------------------------------------------------------------------------------------
Write-Host "Shark Bridge at $Seat reads its opponents ($opponent) as '$(if ($card) { $card } else { 'itself' })'"
$start = New-Object System.Diagnostics.ProcessStartInfo (Join-Path $Folder 'SharkBridge.exe')
$start.WorkingDirectory = $seatFolder
$start.UseShellExecute = $false
$start.EnvironmentVariables['APPDATA'] = $appData
$start.RedirectStandardOutput = $true      # it writes a line for each file it loads
$Program = [System.Diagnostics.Process]::Start($start)
$Program.BeginOutputReadLine()

$main = Wait-For 'main window' { [AbraUi]::Windows($Program.Id) | Where-Object { [AbraUi]::Class($_) -ne '#32770' -and [AbraUi]::Title($_) -like 'PowerShark*' } | Select-Object -First 1 }
# While it loads its files, Shark forgets what it is told, so it is told again until the window is there.
$dialog = Wait-For 'window "Network Play"' {
    if ([AbraUi]::IncludeHidden) { [AbraUi]::Paint($main) }     # without it, the next command stops Shark in a container
    [AbraUi]::Choose($main, $(if ($env:ABRA_SCORING -eq 'MP') { 32856 } else { 32857 }))      # Game > Scoring
    [AbraUi]::Choose($main, 366)                                                              # Network > Connect as Robot
    Start-Sleep -Seconds 2
    [AbraUi]::Windows($Program.Id) | Where-Object { [AbraUi]::Title($_) -like 'Network Play*' } | Select-Object -First 1
}
function Get-Control([int]$id, [string]$what) {
    $control = [AbraUi]::GetDlgItem($dialog, $id)
    if ($control -eq [IntPtr]::Zero) { Stop-WithError "the window has no $what. This script was made for another version of Shark Bridge." }
    $control
}
[AbraUi]::Write((Get-Control 1439 'port'), "$Port")
[AbraUi]::Write((Get-Control 1446 'name'), 'PowerShark')
[AbraUi]::Click((Get-Control @{ North = 1906; East = 1908; South = 1910; West = 1911 }[$Seat] 'seat'))
$list = Get-Control 1891 'list of opponents'
$index = [AbraUi]::IndexInList($list, $known)
if ($index -ge 0) { [AbraUi]::Select($dialog, 1891, $list, $index) }
$noAlerts = Get-Control 1682 'box "Disable Alerts"'
if ([AbraUi]::IsTicked($noAlerts)) { [AbraUi]::Click($noAlerts) }
$exitAfter = Get-Control 1683 'box "Exit After Session"'
if (-not [AbraUi]::IsTicked($exitAfter)) { [AbraUi]::Click($exitAfter) }
[AbraUi]::ClickAndGoOn((Get-Control 1441 'button "Connect"'))
Write-Host "Shark Bridge at $Seat has connected"

# ABRA's helper stops this script and all it has started, so the script must stay here as long as the program runs.
$Program.WaitForExit()
exit $Program.ExitCode
