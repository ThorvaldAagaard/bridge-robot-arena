# One seat of Ray's Bridge Game. ABRA's helper starts this with the port, the seat, the folder of raysbb.jar and java.exe; start.ps1 does
# the rest. The game joins a table by itself when it is started with a seat, but it reads the port from the file raysbb.ini beside it. So
# each seat plays from a folder of its own, with a raysbb.ini made here.
param([Parameter(Mandatory)][int]$Port, [Parameter(Mandatory)][string]$Seat, [Parameter(Mandatory)][string]$Folder, [Parameter(Mandatory)][string]$Java)
$Robot = 'RaysBridgeGame'
. (Join-Path $PSScriptRoot '..\shared.ps1')

$seatFolder = New-SeatFolder $Port $Seat
Copy-Item -LiteralPath (Join-Path $Folder 'raysbb.jar') -Destination $seatFolder

# The rules for bidding (rbgb<number>.xml) and playing (rbgp<number>.xml): newer ones beside raysbb.jar, or else those inside it. The game
# takes them out itself the first time, but shows a message for each, which nobody would answer.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $seatFolder 'raysbb.jar'))
try {
    $rules = foreach ($kind in 'rbgb', 'rbgp') {
        $number = { [int]($_.Name -replace '\D', '') }
        $loose = Get-ChildItem -LiteralPath $Folder -File | Where-Object { $_.Name -match "^$kind\d+\.xml$" } | Sort-Object $number | Select-Object -Last 1
        $packed = $zip.Entries | Where-Object { $_.FullName -match "^$kind\d+\.xml$" } | Sort-Object $number | Select-Object -Last 1
        if ($loose) { Copy-Item -LiteralPath $loose.FullName -Destination $seatFolder; $loose.Name }
        elseif ($packed) { [IO.Compression.ZipFileExtensions]::ExtractToFile($packed, (Join-Path $seatFolder $packed.Name), $true); $packed.Name }
        else { Stop-WithError "there are no $kind rules in raysbb.jar. This script was made for another version of the game." }
    }
} finally { $zip.Dispose() }

# How each side plays 1NT: 15-17 for all but Micro Bridge, which has 12-14.
$medium, $low = 'Use all conventions - medium range for notrump', 'Use all conventions - low range for notrump'
$theirs = if ($env:ABRA_OPPONENT -eq 'MicroBridge') { $low } else { $medium }
$ns, $ew = if ($Seat -in 'North', 'South') { $medium, $theirs } else { $theirs, $medium }
$file = Join-Path $seatFolder $rules[0]
$text = [IO.File]::ReadAllText($file)
$text = $text -replace '<nsconfig>[^<]*</nsconfig>', "<nsconfig>$ns</nsconfig>" -replace '<ewconfig>[^<]*</ewconfig>', "<ewconfig>$ew</ewconfig>"
[IO.File]::WriteAllText($file, $text, (New-Object Text.UTF8Encoding $false))

# The first lines are the choices the game makes itself the first time it starts. It wants the port before the address.
$player = { "<player><seat>$_</seat><biddingSystemFile>$($rules[0])</biddingSystemFile><playingSystemFile>$($rules[1])</playingSystemFile><personality>not set</personality><showDecisions>no</showDecisions><showLogic>not set</showLogic></player>" }
$ini = @"
<ini>
<editOptions>true false false false false false false false false false</editOptions>
<showSetOptions>MainGroups MainGroups</showSetOptions>
<keyOptions>true false</keyOptions>
<mainOptions>actual actual South yellow no</mainOptions>
<traceOptions>true true true true true true true true true true true</traceOptions>
<dataScrOptions>true true false true false true false</dataScrOptions>
<reviewBiddingOptions>false false true false false</reviewBiddingOptions>
<suitVariablesOptions>false false false</suitVariablesOptions>
<suitAttributeOptions>false false false</suitAttributeOptions>
<boolVarOptions>false false false</boolVarOptions>
<editVarUsageOptions>false</editVarUsageOptions>
<popNorthOptions>none none none</popNorthOptions>
<popEastOptions>none none none</popEastOptions>
<popSouthOptions>none none none</popSouthOptions>
<popWestOptions>none none none</popWestOptions>
<fldEditorOptions>false sortNameDn</fldEditorOptions>
<flrEditorOptions>false sortNameDn sortNameDn</flrEditorOptions>
<dealsEditorOptions>false false false false false true true true true false false true true false</dealsEditorOptions>
<batchOptions>true true true false true false true true true true true false false false true false true true true true</batchOptions>
<batchContracts>nc nd nh ns nn ec ed eh es en sc sd sh ss sn wc wd wh ws wn</batchContracts>
<batchDir>$seatFolder</batchDir>
<netOpt$Seat>true false false false</netOpt$Seat>
<netDst$Seat>$Port 127.0.0.1</netDst$Seat>
<netTeam$Seat>RaysBridgeGame</netTeam$Seat>
<netProt$Seat>Blue Chip Bridge Table Manager</netProt$Seat>
<netVers$Seat>18</netVers$Seat>
<debug>true false false false true true false false true true true false true 9</debug>
$(('North', 'East', 'South', 'West' | ForEach-Object $player) -join "`r`n")
</ini>
"@
[IO.File]::WriteAllText((Join-Path $seatFolder 'raysbb.ini'), $ini, [Text.Encoding]::ASCII)

Write-Host "Ray's Bridge Game starts at $Seat"
$Program = Start-Process -FilePath $Java -ArgumentList '-jar', 'raysbb.jar', $Seat, 'CLOSE' -WorkingDirectory $seatFolder -PassThru `
    -RedirectStandardOutput (Join-Path $seatFolder 'output.log') -RedirectStandardError (Join-Path $seatFolder 'errors.log')
$null = $Program.Handle      # or its exit code is lost

# ABRA's helper stops this script and all it has started, so the script must stay here as long as the program runs.
$Program.WaitForExit()
exit $Program.ExitCode
