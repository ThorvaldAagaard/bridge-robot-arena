# One seat of Q-Plus Bridge 17. ABRA's helper starts this with the port, the seat and the folder of Q-Plus; start.ps1 does the rest.
# Q-Plus can only join a table from its window "Connect to Table Manager", so this script fills it in and presses the buttons.
#
# All seats run from the installation itself: Q-Plus is activated there, and copies of it disturb each other. Q-Plus reads how the two
# sides bid, lead and signal from files in its folder CONFIG when it starts. So the seats start one at a time, and each writes the files
# it needs first. start.ps1 keeps your own files and puts them back.
param([Parameter(Mandatory)][int]$Port, [Parameter(Mandatory)][string]$Seat, [Parameter(Mandatory)][string]$Folder, [string]$System = 'Q-SY2-X')
$Robot = 'QPlus'
. (Join-Path $PSScriptRoot '..\shared.ps1')

# ---- Which system the opponents play ------------------------------------------------------------------------------------------------
# The first of these that is in Q-Plus's folder CONFIG\BIDRULE. ABRA brings those in "cards"; the others are Q-Plus's own.
$opponents = @{
    Brill = 'C-BRILL'; Lia = 'C-LIA'; MicroBridge = 'C-MICRO'; Meadowlark = 'C-MEADOW'; QPlus = 'Q-SY2-X'
    WBridge5 = 'C-WBRI5', 'Q-SY2-X'; BRL = 'C-WBRI5', 'Q-SY2-X'; 'BRL-WBridge' = 'C-WBRI5', 'Q-SY2-X'
    BEN = 'C-BEN', 'C-GIBBO'; BBA = 'C-BEN', 'C-GIBBO'; PowerShark = 'C-SHARK', 'A-SAYC-I'; RoboBridge = 'C-ROBO', 'A-SAYC-I'
    RaysBridgeGame = 'A-SAYC-I'; Pidgin = 'B-ACL-B'
}
$opponent = $env:ABRA_OPPONENT
$rules = Join-Path $Folder 'CONFIG\BIDRULE'
$cards = Join-Path $PSScriptRoot 'cards'
# Any other robot is read as GIB, which plays the most common 2/1.
$theirs = @(if ($opponent -and $opponents.ContainsKey($opponent)) { $opponents[$opponent] }) + 'C-GIBBO' |
    Where-Object { (Test-Path -LiteralPath "$rules\$_.RCE") -or (Test-Path -LiteralPath "$cards\$_.RCE") } | Select-Object -First 1
if (-not (Test-Path -LiteralPath "$rules\$System.RCE")) { Stop-WithError "there is no system $System in $rules." }

# ---- How a side leads and signals, in Q-Plus's own codes ----------------------------------------------------------------------------
function Get-Code($codes, $value, $otherwise) { $code = $codes["$value"]; if ($code) { $code } else { $otherwise } }
function Get-QPlusCarding($carding) {
    $leads = foreach ($strain in 'suit', 'notrump') {
        $l = $carding.leads.$strain
        '-hi{0}-lo{1}-ln{2}-lwN-3c{3}-' -f (Get-Code @{ ace = 'A'; king = 'K'; aceForCount = 'C' } $l.fromAK 'A'),
            (Get-Code @{ True = '2'; False = '1' } $l.secondFromNothing '2'),
            (Get-Code @{ fourthBest = '4'; secondFourth = '4'; fourthBestFromHonours = '4'; thirdFifth = '5'; thirdAndLowest = '5'; count = '5'; arbitrary = 'X' } $l.length '4'),
            (Get-Code @{ top = 'H'; middle = 'M'; lowest = 'L' } $l.fromThreeSmall 'H')
    }
    $s = $carding.signals
    $partner = Get-Code @{ attitude = 'A'; count = 'C'; none = 'N' } $s.onPartnersLead.suit 'A'
    $signals = '-ld{0}-lwN-pa{0}-pwN-dc{1}-ma{2}-mc{3}-pc{4}-dsN-dnN-' -f $partner,
        (Get-Code @{ none = 'N'; count = 'C'; suitPreference = 'S' } $s.onDeclarersLead.suit 'C'),
        (Get-Code @{ highEncourages = 'H'; lowEncourages = 'L'; oddEncourages = 'O' } $s.attitude 'H'),
        (Get-Code @{ highLowEven = 'H'; highLowOdd = 'L' } $s.count 'H'),
        (Get-Code @{ True = 'Y'; False = 'N' } $s.residualCount 'Y')
    $leads[0], $leads[1], $signals
}

# Q-Plus talks to the table through a small program, Q-NET.EXE. One that is left from an earlier Q-Plus takes the next one's connection.
function Stop-LostHelpers {
    $running = @(Get-CimInstance Win32_Process -Filter "Name='QBRIDGE.EXE'" | ForEach-Object ProcessId)
    Get-CimInstance Win32_Process -Filter "Name='Q-NET.EXE'" | Where-Object { $running -notcontains $_.ParentProcessId } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}

$oneAtATime = New-Object System.Threading.Mutex($false, 'Local\AbraQPlus')
try { if (-not $oneAtATime.WaitOne(80000)) { Stop-WithError 'another seat is still starting.' } } catch [System.Threading.AbandonedMutexException] { }
$Deadline = (Get-Date).AddSeconds(60)
try {
    foreach ($card in Get-ChildItem -LiteralPath $cards -Filter *.RCE) {
        if (-not (Test-Path -LiteralPath (Join-Path $rules $card.Name))) { Copy-Item -LiteralPath $card.FullName -Destination $rules }
    }
    $isNorthSouth = $Seat -in 'North', 'South'
    $ns, $ew = if ($isNorthSouth) { $System, $theirs } else { $theirs, $System }
    [IO.File]::WriteAllText("$rules\DEFAULT.BRS", "# Q-plus Bridge default bidding systems:`r`nN/S $ns`r`nE/W $ew`r`n", [Text.Encoding]::ASCII)

    $own = Find-Carding 'QPlus'
    $other = Find-Carding $opponent
    if (-not $other) { $other = $own }
    if ($own) {
        $file = Join-Path $Folder 'CONFIG\B-AUTO.CFB'
        $lines = @(if (Test-Path -LiteralPath $file) { Get-Content -LiteralPath $file } else { '# Q-plus Bridge configuration file' })
        foreach ($side in 'N/S', 'E/W') {
            $values = Get-QPlusCarding $(if (($side -eq 'N/S') -eq $isNorthSouth) { $own } else { $other })
            $keys = "conv.lead.$side.Suit", "conv.lead.$side.Notrump", "conv.signals.$side"
            foreach ($i in 0..2) {
                $lines = @($lines | Where-Object { $_ -notmatch "^\s*$([regex]::Escape($keys[$i]))\s*=" }) + "$($keys[$i]) = $($values[$i])"
            }
        }
        [IO.File]::WriteAllLines($file, [string[]]$lines, [Text.Encoding]::ASCII)
    }

    # ---- Start it, and connect ---------------------------------------------------------------------------------------------------------
    Stop-LostHelpers
    Write-Host "Q-Plus at $Seat plays $System and reads its opponents$(if ($opponent) { " ($opponent)" }) as $theirs"
    $Program = Start-Process -FilePath (Join-Path $Folder 'QBRIDGE.EXE') -WorkingDirectory $Folder -PassThru
    $null = $Program.Handle      # or its exit code is lost

    # A window "Login" comes first, and says whether Q-Plus is activated. In a container the main window is there too, behind it.
    $started = Get-Date
    $first = Wait-For 'window "Login"' {
        $open = [AbraUi]::Windows($Program.Id)
        $login = $open | Where-Object { [AbraUi]::Title($_) -like '*Login*' } | Select-Object -First 1
        if ($login) { $login } elseif (-not [AbraUi]::IncludeHidden -or $started -lt (Get-Date).AddSeconds(-10)) { $open | Where-Object { [AbraUi]::Class($_) -eq 'OWL_Window' } | Select-Object -First 1 }
    }
    if ([AbraUi]::Children($first) | Where-Object { [AbraUi]::Title($_) -like '*activation is necessary*' }) {
        Stop-WithError 'it is not activated on this computer. Start Q-Plus by hand once, and activate it.'
    }
    if ([AbraUi]::Class($first) -ne 'OWL_Window') { [AbraUi]::Choose($first, 1) }      # OK
    $main = Wait-For 'main window' { [AbraUi]::Windows($Program.Id) | Where-Object { [AbraUi]::Class($_) -eq 'OWL_Window' } | Select-Object -First 1 }
    $dialog = Wait-For 'window "Connect to Table Manager"' {
        [AbraUi]::Choose($main, 2509)      # Network > Connect to table manager...
        Start-Sleep -Seconds 2
        [AbraUi]::Children($main) | Where-Object { [AbraUi]::Class($_) -eq '#32770' -and [AbraUi]::Title($_) -eq 'Connect to Table Manager' } | Select-Object -First 1
    }
    $controls = [AbraUi]::Children($dialog)
    function Get-Control([int]$id, [string]$what) {
        $control = $controls | Where-Object { [AbraUi]::GetDlgCtrlID($_) -eq $id } | Select-Object -First 1
        if (-not $control) { Stop-WithError "the window has no $what. This script was made for another version of Q-Plus." }
        $control
    }
    # As it opens, the window fills in what it used last time, also over what is written. So it is written until it stays.
    function Write-Box([int]$id, [string]$text, [string]$what) {
        $box = Get-Control $id $what
        $null = Wait-For "'$text' in the $what" {
            if ([AbraUi]::Text($box) -ne $text) { [AbraUi]::Write($box, $text); Start-Sleep -Milliseconds 400 }
            Start-Sleep -Milliseconds 400
            [AbraUi]::Text($box) -eq $text
        }
    }
    Write-Box 1001 '127.0.0.1' 'address'
    Write-Box 162 "$Port" 'port'
    [AbraUi]::Choose($dialog, 201, (Get-Control 201 'button "Connect"'))
    $messages = Get-Control 99 'list of messages'
    $null = Wait-For 'connection to the table' { @([AbraUi]::ListItems($messages)) -match 'Connected to server' }
    Write-Box 212 'QPlus' 'team name'
    [AbraUi]::Select($dialog, 213, (Get-Control 213 'list of players'), @{ North = 0; East = 1; South = 2; West = 3 }[$Seat])
    [AbraUi]::Tick((Get-Control 207 'box "Join as computer player"'))
    Start-Sleep -Milliseconds 300
    [AbraUi]::Choose($dialog, 206, (Get-Control 206 'button "Join game"'))
    Write-Host "Q-Plus at $Seat has connected"
    Start-Sleep -Seconds 2
}
finally { $oneAtATime.ReleaseMutex() }

# ABRA's helper stops this script and all it has started, so the script must stay here as long as the program runs.
$Program.WaitForExit()
exit $Program.ExitCode
