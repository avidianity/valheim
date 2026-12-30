# Exercise the compiled decoder, severity filter, peer routing and JSON writer together.
. "$PSScriptRoot\diagnostics.ps1"
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\valheim_Data\Managed\UnityEngine.SharedInternalsModule.dll"))
$root = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N')))).FullName
$writer = $storeType.GetConstructors($instance)[0].Invoke(@($root, 14, 1))
try {
    $diag.GetField('store',$static).SetValue($null,$writer)
    Invoke-Diagnostic set_Central $true
    Set-Detail Info
    $wire=$mod.GetType('ValheimQoL.DiagnosticWire',$true)
    $decode=$wire.GetMethod('Decode',$static)
    $names=@('QuickDeposit','DepositFailure','DepositBlocked','DepositWaiting','DepositTimeout',
        'DepositCancelled','DepositTiming','ChestStored','FuelLoaded','InputLoaded','CartScanTiming',
        'CartPopulation','BoatPopulation','CartSent','CartReceived','CartRendered','CartExpired','CartInvalid',
        'CartSendFailed','CartFailure','MeleeTiming','MeleeRaised','MeleeLowered','MeleeFallback',
        'ChestRefuel','RefuelRejected','BoatStabilized','BoatCapsized','BoatObstructed','BoatRecovered','BoatPhysicsFailure')
    $packet=[ZPackage]::new()
    $packet.Write([int]$names.Count)
    foreach ($name in $names) {
        $code=[Enum]::Parse($events,$name)
        Assert-Probe (Invoke-Diagnostic Allows $code) "Missing at Info level $name"
        foreach ($word in @([int]$code,4,3,2,1,5)) { $packet.Write([int]$word) }
    }
    $records=$decode.Invoke($null,@([ZPackage]::new($packet.GetArray())))
    Assert-Probe ($records.Count -eq $names.Count) 'Incomplete decoded batch'
    foreach ($record in $records) { Invoke-Diagnostic Remote 2 $record }
    Set-Detail Warning
    foreach ($record in $records) { Invoke-Diagnostic Remote 3 $record }
    Set-Detail Off
    foreach ($record in $records) { Invoke-Diagnostic Remote 4 $record }
    $writer.Dispose()
    $dir=(Get-ChildItem $root -Directory | Select-Object -First 1).FullName
    $rows=@(Get-Content "$dir\player-02.jsonl" | ConvertFrom-Json)
    $warnings=@(Get-Content "$dir\player-03.jsonl" | ConvertFrom-Json)
    $summary=Get-Content "$dir\summary.json" -Raw | ConvertFrom-Json
    Assert-Probe (!(Test-Path "$dir\player-04.jsonl")) 'Off still recorded data'
    Assert-Probe (($rows.event -join ',') -eq ($names -join ',')) 'Lost or misrouted event'
    Assert-Probe (($warnings.event -join ',') -eq 'DepositFailure,DepositTimeout,CartExpired,CartInvalid,CartSendFailed,CartFailure,BoatPhysicsFailure') 'Wrong severity'
    Assert-Probe ($summary.records -eq ($rows.Count+$warnings.Count) -and !$summary.dropped) 'Writer loss'
    foreach ($row in $rows) {
        $name=$row.event
        $total=if ($name -in $warnings.event) {10} else {5}
        Assert-Probe ($row.peer -eq 2 -and $row.count -eq 5 -and $summary.events.$name -eq $total) "Bad routing or summary $name"
    }
    "Verified $($names.Count) event types through compiled packet decoder and dedicated player logs."
} finally {
    $writer.Dispose()
    Remove-Item -LiteralPath $root -Recurse -Force
}
