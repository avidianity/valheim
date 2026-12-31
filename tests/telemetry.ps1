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
        'ChestRefuel','RefuelRejected','BoatStabilized','BoatCapsized','BoatObstructed','BoatRecovered','BoatPhysicsFailure',
        'BoatRecoveryTiming','BoatQueryFull','ActionSpeedMaintained','PatchUprooted','UprootDenied','PlantPaid',
        'ArrowRecovered','ArrowBroken','ArrowRecoveryFailure')
    foreach ($name in $names) {
        Assert-Probe (Invoke-Diagnostic Allows ([Enum]::Parse($events,$name))) "Missing at Info level $name"
    }
    # Exercise every transferable event in real wire-sized batches.
    $localOnly=@('Unknown','UploadSent','UploadReceived','UploadDropped','PacketRejected',
        'PeerJoined','PeerLeft','DiagnosticConnectionFailure')
    foreach ($name in $localOnly) {
        $packet=[ZPackage]::new()
        $code=[Enum]::Parse($events,$name)
        foreach ($word in @(1,[int]$code,0,0,0,0,1)) { $packet.Write([int]$word) }
        Assert-Probe ($null -eq $decode.Invoke($null,@([ZPackage]::new($packet.GetArray())))) "Accepted local code $name"
    }
    $names=@([Enum]::GetNames($events) | Where-Object { $_ -notin $localOnly })
    Set-Detail Debug
    $records=@(for ($i=0; $i -lt $names.Count; $i+=32) {
        $packet=[ZPackage]::new()
        $size=[Math]::Min(32,$names.Count-$i)
        $packet.Write([int]$size)
        for ($j=0; $j -lt $size; ++$j) {
            $code=[Enum]::Parse($events,$names[$i+$j])
            foreach ($word in @([int]$code,4,3,2,1,5)) { $packet.Write([int]$word) }
        }
        $decode.Invoke($null,@([ZPackage]::new($packet.GetArray())))
    })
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
    $critical=@('DepositFailure','DepositTimeout','CartExpired','CartInvalid','CartSendFailed','CartFailure','BoatPhysicsFailure','ArrowRecoveryFailure')
    foreach ($name in $critical) { Assert-Probe ($name -in $warnings.event) "Missing warning $name" }
    $expected=@($rows | Where-Object { $_.level -in 'error','warn' })
    Assert-Probe (($warnings.event -join ',') -eq ($expected.event -join ',')) 'Wrong severity'
    Assert-Probe ($summary.records -eq ($rows.Count+$warnings.Count) -and !$summary.dropped) 'Writer loss'
    foreach ($row in $rows) {
        $name=$row.event
        $total=if ($name -in $warnings.event) {10} else {5}
        Assert-Probe ($row.peer -eq 2 -and $row.count -eq 5 -and $summary.events.$name -eq $total) "Bad routing or summary $name"
    }
    $report="$PSScriptRoot\..\tools\PerformanceReport.ps1"
    $first=$rows | Where-Object event -in 'FrameWindow','ClientFps','FixedWindow','PhysicsWindow'
    $last=$rows | Where-Object event -in 'RuntimeMemory','RuntimeWorld','RuntimeNetwork'
    $first | ForEach-Object { $_ | ConvertTo-Json -Compress } | Set-Content "$dir\local.123.jsonl"
    $last | ForEach-Object { $_ | ConvertTo-Json -Compress } | Set-Content "$dir\local.jsonl"
    $sample=@(& $report -Directory $dir -Stream local)
    Assert-Probe ($sample.Count -eq 1 -and $sample[0].FPS -eq 0.4 -and $sample[0].P99PhysicsMs -eq 0.003 -and
        $sample[0].ManagedMiB -eq (4/1024) -and $sample[0].Zones -eq 1) 'Window across rotated segments'
    Assert-Probe (!( & $report -Directory $dir -Stream local -Session 'other')) 'Session isolation'
    "Verified $($names.Count) event types through compiled packet decoder and dedicated player logs."
} finally {
    $writer.Dispose()
    Remove-Item -LiteralPath $root -Recurse -Force
}
