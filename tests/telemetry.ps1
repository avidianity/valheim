# Exercise the compiled decoder, severity filter, peer routing and JSON writer together.
. "$PSScriptRoot\diagnostics.ps1"
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\valheim_Data\Managed\UnityEngine.SharedInternalsModule.dll"))
$root = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N')))).FullName
$writer = $storeType.GetConstructors($instance)[0].Invoke(@($root, 14, 1))
function Test-InfoEvents([object]$events) {
    $names=@('QuickDeposit','DepositFailure','DepositBlocked','DepositWaiting','DepositTimeout',
        'DepositCancelled','DepositTiming','ChestStored','FuelLoaded','InputLoaded','CartScanTiming',
        'CartPopulation','BoatPopulation','CartSent','CartReceived','CartRendered','CartExpired','CartInvalid',
        'CartSendFailed','CartFailure','MeleeTiming','MeleeRaised','MeleeLowered','MeleeFallback',
        'ChestRefuel','RefuelRejected','BoatStabilized','BoatCapsized','BoatObstructed','BoatRecovered','BoatPhysicsFailure',
        'BoatRecoveryTiming','BoatQueryFull','ActionSpeedMaintained','PatchUprooted','UprootDenied','PlantPaid',
        'ArrowRecovered','ArrowBroken','ArrowRecoveryFailure',
        'UpdateWindow','LateUpdateWindow','RuntimeGc','RuntimeNetQuality','SpikePhase','ZoneSpawnTiming',
        'BowAimTiming','BowAimRestored','BowAimSteep','BowAimFailure',
        'BlockRecoveryCancel','BlockUnfreeze','BlockQueueCleared',
        'CartCoopAssist','BerryPlanted','BerryRestored','BoatDestroyed','ChestBusy','ChestStale') + $newEvents
    foreach ($name in $names) {
        Assert-Probe (Invoke-Diagnostic Allows ([Enum]::Parse($events,$name))) "Missing at Info level $name"
    }
}

# The shared event contract. Names and order must match the release notes and readers.
$newEvents=@('RuntimeError','ConfigSnapshot','WriterEviction','WriterDrainTimeout',
    'PlantResult','CropHarvest','CropRegrown','CropStunted','UprootResult','CropTagFailed',
    'ResourceHit','ResourceDestroyed','ToolTooWeak','ToolBroken','PickupBlocked','EncumberedChanged',
    'BlockOutcome','BlockCancelDetail','BlockCancelRejected','CombatStagger','PlayerDeath',
    'BowClothHook','BowShot','ArrowSurfaceSummary','MeleeAimSummary',
    'ActionSlowdownUnknown','BowAimAnomaly','CartDetach',
    'AccessDenied','AccessTimeout','CraftResult','BuildResult','ChestSaveFailed','SlotDeferred',
    'InventoryDeposit','MassHarvest','NeckDropBoost','SleepProgress')

function Test-NewEventContract([object]$events) {
    $first=[int][Enum]::Parse($events,'BoatDestroyed')+1
    $tail=@([Enum]::GetNames($events) | Select-Object -Skip $first)
    Assert-Probe (($tail -join ',') -eq ($newEvents -join ',')) 'Event contract changed'
    $errors=@('RuntimeError','ChestSaveFailed')
    $warnings=@('WriterEviction','WriterDrainTimeout','CropStunted','CropTagFailed','ToolTooWeak','ToolBroken',
        'PickupBlocked','PlayerDeath','BowClothHook','BowAimAnomaly','AccessTimeout','SlotDeferred','CartUnsupported')
    $severity=$mod.GetType('ValheimQoL.DiagRecord',$true).GetMethod('Severity',$static)
    foreach ($name in $newEvents + 'CartUnsupported','ChestBusy','ChestStale') {
        $want=if ($name -in $errors) {1} elseif ($name -in $warnings) {2} else {3}
        Assert-Probe ($severity.Invoke($null,@([Enum]::Parse($events,$name))) -eq $want) "Severity of $name"
    }
}

function Get-DecodedWireRecords([object]$decode,[object]$events,[string[]]$localOnly) {
    foreach ($name in $localOnly) {
        $packet=[ZPackage]::new()
        $code=[Enum]::Parse($events,$name)
        foreach ($word in @(1,[int]$code,0,0,0,0,1,0,1)) { $packet.Write([int]$word) }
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
            foreach ($word in @([int]$code,4,3,2,1,5,250,($i+$j+1))) { $packet.Write([int]$word) }
        }
        $decode.Invoke($null,@([ZPackage]::new($packet.GetArray())))
    })
    Assert-Probe ($records.Count -eq $names.Count) 'Incomplete decoded batch'
    return @{ Names=$names; Records=$records }
}

function Assert-PeerLogs([string]$dir,[string[]]$names) {
    $rows=@(Get-Content "$dir\player-02.jsonl" | ConvertFrom-Json)
    $warnings=@(Get-Content "$dir\player-03.jsonl" | ConvertFrom-Json)
    $summary=Get-Content "$dir\summary.json" -Raw | ConvertFrom-Json
    Assert-Probe (!(Test-Path "$dir\player-04.jsonl")) 'Off still recorded data'
    Assert-Probe (($rows.event -join ',') -eq ($names -join ',')) 'Lost or misrouted event'
    $critical=@('DepositFailure','DepositTimeout','CartExpired','CartInvalid','CartSendFailed','CartFailure','BoatPhysicsFailure','BowAimFailure','ArrowRecoveryFailure')
    foreach ($name in $critical) { Assert-Probe ($name -in $warnings.event) "Missing warning $name" }
    $expected=@($rows | Where-Object { $_.level -in 'error','warn' })
    Assert-Probe (($warnings.event -join ',') -eq ($expected.event -join ',')) 'Wrong severity'
    Assert-Probe ($summary.records -eq ($rows.Count+$warnings.Count) -and !$summary.dropped) 'Writer loss'
    foreach ($row in $rows) {
        $name=$row.event
        $total=if ($name -in $warnings.event) {10} else {5}
        Assert-Probe ($row.peer -eq 2 -and $row.count -eq 5 -and $row.age -eq 250 -and $row.seq -ge 1 -and $summary.events.$name -eq $total) "Bad routing or summary $name"
    }
    return $rows
}

function Test-RotatedPerformanceWindows([string]$report,[string]$dir,[object[]]$rows) {
    $first=$rows | Where-Object event -in 'FrameWindow','ClientFps','UpdateWindow','LateUpdateWindow','FixedWindow','PhysicsWindow'
    $last=@($rows | Where-Object event -in 'RuntimeMemory','RuntimeGc','RuntimeWorld','RuntimeNetQuality') +
        @($rows | Where-Object event -eq 'RuntimeNetwork')
    $first | ForEach-Object { $_ | ConvertTo-Json -Compress } | Set-Content "$dir\local.123.jsonl"
    $last | ForEach-Object { $_ | ConvertTo-Json -Compress } | Set-Content "$dir\local.jsonl"
    $sample=@(& $report -Directory $dir -Stream local)
    Assert-Probe ($sample.Count -eq 1 -and $sample[0].FPS -eq 0.4 -and $sample[0].P99UpdateMs -eq 0.003 -and
        $sample[0].P99LateUpdateMs -eq 0.003 -and $sample[0].P99PhysicsMs -eq 0.003) 'Window across rotated segments'
    Assert-Probe ($sample[0].ManagedMiB -eq (4/1024) -and $sample[0].HeapMiB -eq (1/1024) -and
        $sample[0].Gen1 -eq 3 -and $sample[0].Gen2 -eq 2) 'Memory and GC across rotated segments'
    Assert-Probe ($sample[0].LocalQuality -eq 0.4 -and $sample[0].RemoteQuality -eq 0.3 -and
        $sample[0].Zones -eq 1) 'Network and zones across rotated segments'
    Assert-Probe (!(& $report -Directory $dir -Stream local -Session 'other')) 'Session isolation'
}

function Test-BoehmAndRotationWindows([string]$report,[string]$dir) {
    # Verify Boehm GC (-1 gen1/gen2), unavailable RuntimeWorld (-1 ZDOs/Zones), net quality (-1),
    # Collections fallback from RuntimeGc, partial SessionEnd window, and numeric rotation order (9 before 10).
    @(
        '{"utc":"2027-01-01T00:00:00Z","session":"boehm","peer":0,"version":"0.5.7","event":"FrameWindow","a":16000,"b":18000,"c":20000,"d":60}',
        '{"utc":"2027-01-01T00:00:00Z","session":"boehm","peer":0,"version":"0.5.7","event":"RuntimeGc","a":7,"b":-1,"c":-1,"d":1024}'
    ) | Set-Content "$dir\server.9.jsonl"
    @(
        '{"utc":"2027-01-01T00:00:00Z","session":"boehm","peer":0,"version":"0.5.7","event":"RuntimeWorld","a":2,"b":5,"c":-1,"d":-1}',
        '{"utc":"2027-01-01T00:00:00Z","session":"boehm","peer":0,"version":"0.5.7","event":"RuntimeNetQuality","a":-1,"b":-1,"c":0,"d":0}',
        '{"utc":"2027-01-01T00:00:00Z","session":"boehm","peer":0,"version":"0.5.7","event":"RuntimeNetwork","a":0,"b":0,"c":0,"d":0}'
    ) | Set-Content "$dir\server.10.jsonl"
    @(
        '{"utc":"2027-01-01T00:01:00Z","session":"boehm","peer":0,"version":"0.5.7","event":"FrameWindow","a":15000,"b":16000,"c":17000,"d":30}',
        '{"utc":"2027-01-01T00:01:00Z","session":"boehm","peer":0,"version":"0.5.7","event":"SessionEnd","a":1,"b":0,"c":0,"d":0}'
    ) | Set-Content "$dir\server.jsonl"
    $boehm=@(& $report -Directory $dir -Stream server)
    Assert-Probe ($boehm.Count -eq 2 -and $boehm[0].Collections -eq 7 -and $null -eq $boehm[0].Gen1 -and
        $null -eq $boehm[0].Gen2) 'Numeric rotation and Boehm GC sentinels mapped to null'
    Assert-Probe ($null -eq $boehm[0].ZDOs -and $null -eq $boehm[0].Zones -and
        $null -eq $boehm[0].LocalQuality -and $null -eq $boehm[0].RemoteQuality -and
        $boehm[1].Frames -eq 30) 'Partial SessionEnd and unavailable sentinels mapped to null'
}

function Test-UnclosedFrameWindows([string]$report,[string]$dir) {
    # Verify unclosed FrameWindow flushed before next FrameWindow (crash/lost packet) and at EOF (midnight split).
    @(
        '{"utc":"2027-01-01T23:58:00Z","session":"unclosed","peer":1,"version":"0.5.7","event":"FrameWindow","a":14000,"b":16000,"c":18000,"d":45}',
        '{"utc":"2027-01-01T23:58:00Z","session":"unclosed","peer":1,"version":"0.5.7","event":"RuntimeMemory","a":1024,"b":2048,"c":4096,"d":3}',
        '{"utc":"2027-01-01T23:59:00Z","session":"unclosed","peer":1,"version":"0.5.7","event":"FrameWindow","a":13000,"b":15000,"c":17000,"d":50}'
    ) | Set-Content "$dir\player-09.jsonl"
    $unclosed=@(& $report -Directory $dir -Stream player-09)
    Assert-Probe ($unclosed.Count -eq 2 -and $unclosed[0].Frames -eq 45 -and $unclosed[0].ManagedMiB -eq 1 -and
        $null -eq $unclosed[0].PingMs -and $unclosed[1].Frames -eq 50 -and $null -eq $unclosed[1].ManagedMiB) 'Unclosed FrameWindow flushed on next FrameWindow and EOF'
}

function Test-EdgePerformanceWindows([string]$report,[string]$dir) {
    Test-BoehmAndRotationWindows $report $dir
    Test-UnclosedFrameWindows $report $dir
}

try {
    $diag.GetField('store',$static).SetValue($null,$writer)
    Invoke-Diagnostic set_Central $true
    Set-Detail Info
    $wire=$mod.GetType('ValheimQoL.DiagnosticWire',$true)
    $decode=$wire.GetMethod('Decode',$static)
    Test-InfoEvents $events
    Test-NewEventContract $events
    # Exercise every transferable event in real wire-sized batches.
    $localOnly=@('Unknown','UploadSent','UploadReceived','UploadDropped','PacketRejected',
        'PeerJoined','PeerLeft','DiagnosticConnectionFailure','WriterEviction','WriterDrainTimeout')
    $batch=Get-DecodedWireRecords $decode $events $localOnly
    $names=$batch.Names
    $records=$batch.Records
    foreach ($record in $records) { Assert-Probe (Invoke-Diagnostic Remote 2 $record) 'Debug filtered a record' }
    Set-Detail Warning
    foreach ($record in $records) { $null=Invoke-Diagnostic Remote 3 $record }
    Set-Detail Off
    foreach ($record in $records) { Assert-Probe (!(Invoke-Diagnostic Remote 4 $record)) 'Off claimed a write' }
    $writer.Dispose()
    $dir=(Get-ChildItem $root -Directory | Select-Object -First 1).FullName
    $rows=Assert-PeerLogs $dir $names
    $report="$PSScriptRoot\..\tools\PerformanceReport.ps1"
    Test-RotatedPerformanceWindows $report $dir $rows
    Test-EdgePerformanceWindows $report $dir
    "Verified $($names.Count) event types through compiled packet decoder and dedicated player logs."
} finally {
    $writer.Dispose()
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
