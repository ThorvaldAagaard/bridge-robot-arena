# Writes what an alerted call of Micro Bridge means: one line, or nothing. Micro Bridge tells the table that a call is alerted, but not why.
# It does write the reason in its own window "Bidding Information", and this script reads it there. ABRA's helper runs it after each such
# call, with the port, the seat and the call.
param([Parameter(Mandatory)][int]$Port, [Parameter(Mandatory)][string]$Seat, [Parameter(Mandatory)][string]$Call)
$Robot = 'MicroBridge'
$ProgressPreference = 'SilentlyContinue'
try {
    . (Join-Path $PSScriptRoot '..\shared.ps1')
    [AbraUi]::IncludeHidden = $true
    $exe = Join-Path $env:LOCALAPPDATA "ABRA\MicroBridge\$Port-$Seat\seat\MBridge.exe"
    $program = Get-Process MBridge | Where-Object { $_.Path -eq $exe } | Select-Object -First 1
    $form = [AbraUi]::Windows($program.Id) | Where-Object { [AbraUi]::Class($_) -eq 'TFormInfo' } | Select-Object -First 1
    $box = [AbraUi]::Children($form) | Where-Object { [AbraUi]::Class($_) -eq 'TMemo' } | Select-Object -First 1

    # It lists all calls explained since this seat last bid, with its own as the last: "2D : Major two suiter. 2N : Lebensohl."
    # It writes 1NT where ABRA writes 1N.
    $entry = [regex]'(?:^|\s)([1-7](?:NT|[CDHSN])|XX|X|Pass)\s*:\s*'
    $until = (Get-Date).AddSeconds(3)
    do {
        $text = ([AbraUi]::Text($box) -replace '\s+', ' ').Trim()
        $last = $entry.Matches($text) | Select-Object -Last 1
        if ($last -and ($last.Groups[1].Value -replace 'NT$', 'N') -eq ($Call -replace 'NT$', 'N')) {
            $meaning = $text.Substring($last.Index + $last.Length).Trim()
            if ($meaning) { [Console]::Out.WriteLine($meaning); exit 0 }
        }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $until)
}
catch { }      # then the call is alerted without a reason
