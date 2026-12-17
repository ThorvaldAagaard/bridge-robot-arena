# One seat of Micro Bridge 14. ABRA's helper starts this with the port, the seat and the folder of Micro Bridge; start.ps1 does the rest.
# Micro Bridge can only join a table from its menu Network > Connect, so this script chooses that and presses OK.
#
# Micro Bridge reads its settings from MB.INI beside the program, so each seat plays from a copy in a folder of its own. It starts from
# the maker's own settings for tournaments (the folder TournametSet), with this seat, the table's address and the two systems written in.
# A system is a set of files named *.XXX in the folder bidsys. MXX and XXM are the maker's own for an unknown robot (MXX: how Micro Bridge
# bids; XXM: how it reads the other side), and MWB and WBM for WBridge5.
param([Parameter(Mandatory)][int]$Port, [Parameter(Mandatory)][string]$Seat, [Parameter(Mandatory)][string]$Folder, [int]$PlayLevel = 8)
$Robot = 'MicroBridge'
. (Join-Path $PSScriptRoot '..\shared.ps1')

# You can make better ones for other robots in Micro Bridge's own editor, NormalSet\BIN\Bsc.exe. Give them the names below, and they are used.
$opponent = $env:ABRA_OPPONENT
$pairs = @{
    WBridge5 = 'MWB', 'WBM'; QPlus = 'MWB', 'WBM'; Brill = 'MBL', 'BLM'; BBA = 'MBA', 'BAM'; BEN = 'MBE', 'BEM'; Lia = 'MLI', 'LIM'
    GIB = 'MGB', 'GBM'; BBOBen = 'MGB', 'GBM'; BridgeBaron = 'MGB', 'GBM'; Rusty = 'MGB', 'GBM'; DownTwo = 'MGB', 'GBM'; Creole = 'MGB', 'GBM'
    PowerShark = 'MSH', 'SHM'; Pidgin = 'MPI', 'PIM'; RaysBridgeGame = 'MRA', 'RAM'; RoboBridge = 'MRO', 'ROM'; BRL = 'MBR', 'BRM'; Meadowlark = 'MML', 'MLM'
}
$ours, $theirs, $systems = $null
foreach ($pair in @(if ($opponent -and $pairs.ContainsKey($opponent)) { , $pairs[$opponent] }) + , @('MXX', 'XXM')) {
    $tournament = Join-Path $Folder "TournametSet\$(if ($pair[0] -eq 'MWB') { 'vsWbridge' } else { 'vsOtherRobot' })"
    $systems = (Join-Path $tournament 'bidsys'), (Join-Path $Folder 'NormalSet\bidsys') |
        Where-Object { (Test-Path -LiteralPath "$_\CONVEN.$($pair[0])") -and (Test-Path -LiteralPath "$_\CONVEN.$($pair[1])") } | Select-Object -First 1
    if ($systems) { $ours, $theirs = $pair; break }
}
if (-not $systems) { Stop-WithError "the systems MXX and XXM are not in $tournament\bidsys." }

# ---- The seat's folder ---------------------------------------------------------------------------------------------------------
$seatFolder = New-SeatFolder $Port $Seat
$programFolder = (New-Item -ItemType Directory (Join-Path $seatFolder 'seat')).FullName
New-Item -ItemType Junction -Path (Join-Path $seatFolder 'bidsys') -Target $systems | Out-Null
New-Item -ItemType Junction -Path (Join-Path $seatFolder 'card') -Target (Join-Path $tournament 'card') | Out-Null
Copy-Item -LiteralPath (Join-Path $Folder 'NormalSet\BIN\MBridge.exe') -Destination $programFolder

$own, $other, $template = if ($Seat -in 'North', 'South') { 'NS', 'EW', 'Micro_N' } else { 'EW', 'NS', 'Micro_E' }
$values = @{
    YourSeat          = @{ North = 0; South = 1; East = 2; West = 3 }[$Seat]
    ControlNorth      = [int]($Seat -ne 'North')       # 0 = played by this program
    ControlSouth      = [int]($Seat -ne 'South')
    ControlEast       = [int]($Seat -ne 'East')
    ControlWest       = [int]($Seat -ne 'West')
    "BiddingSystem$own"   = $ours
    "BiddingSystem$other" = $theirs
    PlayLevel         = $PlayLevel
    PracticeStrategy  = [int]($env:ABRA_SCORING -ne 'MP')      # 0 = matchpoints, 1 = IMPs
    OneHandPlay       = 2
    ServerIPAddress   = '127.0.0.1'
    SocketPortNo      = $Port
    TMProgramName     = 'MicroBridge'
    TMProtocolVersion = 18
    TMAlertIgnored    = 0                              # tell the table which of its calls are alerted
    BidInfoSimpleDialog = 1                            # belongs to the line above
    SocketLog         = 1                              # MBSocket.Log: all it has said and heard
}
# How the opponents lead and signal, and whether to believe it.
$carding = Find-Carding $opponent
if ($carding) {
    $length = @{ fourthBest = 0; secondFourth = 0; fourthBestFromHonours = 0; thirdAndLowest = 1; thirdFifth = 1; count = 1; parity = 2 }
    $small = @{ top = 0; second = 1; asLength = 2 }
    foreach ($strain in @('suit', 'Suit'), @('notrump', 'Nt')) {
        $leads = $carding.leads.($strain[0]); $k = $strain[1]
        $values["LeadFromAK$k$other"] = @{ ace = 1; king = 0 }["$($leads.fromAK)"]
        $values["LengthLead$k$other"] = $length["$($leads.length)"]
        $values["LeadFromxxx$k$other"] = @{ top = 0; middle = 1; lowest = 2 }["$($leads.fromThreeSmall)"]
        $values["LeadFromxxxx$k$other"] = $small["$($leads.fromFourSmall)"]
        $values["LeadFromxxxxx$k$other"] = $small["$($leads.fromFiveSmall)"]
        $values["RusinowLead$k$other"] = @{ top = 0; rusinow = 2 }["$($leads.touchingHonours)"]
    }
    if ($carding.system -ne 'MicroBridge') { $values["LeadFrom9xxx$other"] = 0 }
    $signals = $carding.signals
    $onDeclarer = @($signals.onDeclarersLead.suit, $signals.onDeclarersLead.notrump)
    if ($onDeclarer -notcontains $null) { $values["CountSignal$other"] = [int]($onDeclarer -contains 'count') }
    if ($signals.count) { $values["UpsideDownCount$other"] = [int]($signals.count -eq 'highLowOdd') }
    if ($signals.attitude) { $values["UpsideDownAttitude$other"] = [int]($signals.attitude -eq 'lowEncourages') }
    $given = @($signals.onPartnersLead.suit, $signals.onPartnersLead.notrump, $signals.discards.suit, $signals.discards.notrump) + $onDeclarer
    $values.TrustLengthLead = [int]($null -ne $carding.leads.suit.length -or $null -ne $carding.leads.notrump.length)
    if ($given -notcontains $null) { $values.TrustAttitude = [int]($given -contains 'attitude'); $values.TrustCount = [int]($given -contains 'count') }
}
$file = Join-Path $tournament "$template\MB.INI"
$written = @{}
$lines = foreach ($line in Get-Content -LiteralPath $file) {
    if ($line -match '^([^=;\[]+?)=' -and $null -ne $values[$Matches[1]]) { $written[$Matches[1]] = $true; "$($Matches[1])=$($values[$Matches[1]])" } else { $line }
}
foreach ($key in 'YourSeat', 'SocketPortNo', 'ServerIPAddress', "BiddingSystem$own") { if (-not $written[$key]) { Stop-WithError "$file has no $key. This script was made for another version of Micro Bridge." } }
Set-Content -LiteralPath (Join-Path $programFolder 'MB.INI') -Value $lines -Encoding Default

# ---- Start it, and connect -----------------------------------------------------------------------------------------------------
Write-Host "Micro Bridge at $Seat plays $ours and reads its opponents$(if ($opponent) { " ($opponent)" }) as $theirs"
$Program = Start-Process -FilePath (Join-Path $programFolder 'MBridge.exe') -WorkingDirectory $programFolder -PassThru
$null = $Program.Handle      # or its exit code is lost
$main = Wait-For 'main window' { [AbraUi]::Windows($Program.Id) | Where-Object { [AbraUi]::Class($_) -eq 'TFormMain' } | Select-Object -First 1 }
$connect = Wait-For 'menu item "Connect..."' { $id = [AbraUi]::FindMenuItem([AbraUi]::GetMenu($main), '&Connect...'); if ($id -gt 0) { $id } }
$dialog = Wait-For 'window "Connect"' {
    [AbraUi]::Choose($main, $connect)
    Start-Sleep -Seconds 2
    [AbraUi]::Windows($Program.Id) | Where-Object { [AbraUi]::Class($_) -eq 'TDilgIPad' } | Select-Object -First 1
}
# The window's own boxes are not used: the address is in MB.INI.
$ok = Wait-For 'button "OK"' { [AbraUi]::Children($dialog) | Where-Object { [AbraUi]::Class($_) -eq 'TBitBtn' -and [AbraUi]::Title($_) -eq 'OK' } | Select-Object -First 1 }
[AbraUi]::ClickAndGoOn($ok)
Write-Host "Micro Bridge at $Seat has connected"

# ABRA's helper stops this script and all it has started, so the script must stay here as long as the program runs.
$Program.WaitForExit()
exit $Program.ExitCode
