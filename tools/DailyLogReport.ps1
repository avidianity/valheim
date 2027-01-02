[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Directory,
    [string]$Session,
    [ValidateSet('Object','Text')][string]$Format='Object',
    [string]$JsonOut,
    [string]$HtmlOut
)
$ErrorActionPreference='Stop'

# Keep only the low 32 bits after each unchecked operation in GetStableHashCode.
function Get-PrefabHash([string]$Name) {
    $parts=@(5381L,5381L)
    for ($i=0; $i -lt $Name.Length -and $Name[$i] -ne 0; $i++) {
        $slot=$i % 2
        $parts[$slot]=(($parts[$slot]*33L) -bxor [long]$Name[$i]) -band 4294967295L
    }
    $bits=($parts[0]+$parts[1]*1566083941L) -band 4294967295L
    if ($bits -gt [int]::MaxValue) { $bits-=4294967296L }
    [int]$bits
}

function Get-PrefabIndex {
    $names=@'
RaspberryBush BlueberryBush CloudberryBush LingonberryBush Pickable_Mushroom Pickable_Mushroom_yellow
Pickable_Mushroom_blue Pickable_Thistle Pickable_Dandelion Pickable_SmokePuff Pickable_Fiddlehead
Pickable_Carrot Pickable_Turnip Pickable_Onion Pickable_Barley Pickable_Flax sapling_carrot sapling_turnip
sapling_onion sapling_barley sapling_flax sapling_seedcarrot sapling_seedturnip sapling_seedonion
rock4_copper MineRock_Tin silvervein MineRock_Obsidian mudpile2 rock_3 rock_4 Beech1 FirTree PineTree Oak1
Birch1 SwampTree1 YggaShoot1 AshlandsTree1 piece_chest_wood piece_chest piece_chest_blackmetal
piece_chest_private piece_chest_barrel piece_chest_grausten piece_chest_warderobe piece_chest_treasure
Cart Sled Raft Karve VikingShip VikingShip_Ashlands smelter blastfurnace charcoal_kiln windmill spinningwheel
fire_pit hearth bonfire piece_groundtorch piece_groundtorch_wood piece_walltorch piece_brazierceiling01
'@
    $index=@{}
    foreach ($name in $names -split '\s+') { $index[[string](Get-PrefabHash $name)]=$name }
    $index
}

$prefabs=Get-PrefabIndex
$domains=[ordered]@{
    Pipeline='RuntimeError ConfigSnapshot WriterEviction WriterDrainTimeout DiagnosticsDropped UploadDropped PacketRejected UploadReceived PatchFailure VersionMismatch DiagnosticConnectionFailure MapStopped MapSaveFailed MapJournalFailed SamplerFailure InventoryFailure InventoryIntegrity SlotRejected ChestMismatch BuildFailure CraftFailure RepairFailure DepositFailure ChestSaveFailed CartFailure BoatPhysicsFailure BowAimFailure ArrowRecoveryFailure'
    Combat='BlockOutcome BlockCancelDetail BlockCancelRejected BlockRecoveryCancel BlockUnfreeze BlockQueueCleared CombatStagger PlayerDeath BowClothHook BowShot BowAimSteep BowAimRestored BowAimAnomaly ArrowRecovered ArrowBroken ArrowSurfaceSummary MeleeRaised MeleeLowered MeleeFallback MeleeAimSummary ActionSpeedMaintained ActionSlowdownUnknown NeckDropBoost'
    Farming='PlantResult PlantPlaced PlantFailed PlantBlocked PlantPaid BerryPlanted BerryRestored CropHarvest CropRegrown CropStunted UprootResult PatchUprooted UprootDenied CropTagFailed MassHarvest SleepProgress'
    Mining='ResourceHit ResourceDestroyed ToolTooWeak ToolBroken PickupBlocked EncumberedChanged'
    Storage='BuildResult BuildPlaced BuildBlocked BuildMissing CraftResult CraftPaid CraftMissing CraftWaiting AccessDenied AccessTimeout QuickDeposit InventoryDeposit DepositBlocked DepositWaiting DepositTimeout DepositCancelled ChestBusy ChestStale ChestStored FuelLoaded InputLoaded ChestRefuel RefuelRejected RepairAll SlotDeferred SlotSave SlotRestore InventoryTake InventoryDeath GraveFit'
    Vehicles='BoatCapsized BoatObstructed BoatRecovered BoatDestroyed BoatQueryFull BoatPopulation CartCoopAssist CartRecovered CartUnsupported CartDetach CartExpired CartInvalid CartPopulation'
    Performance='FirstPerson BuildCamera CameraFrames CameraClip FrameWindow ClientFps RuntimeSpike SpikeContext SpikePhase WorldSave ZoneSpawnTiming'
    Other=''
}
$labels=@{
    RuntimeError='type msgHash frameHash repeats'; UploadReceived='peer accepted filtered'
    PacketRejected='peer reason'; DiagnosticConnectionFailure='stage'; MapStopped='stage'
    MapJournalFailed='stage'; MapSaveFailed='queued'; InventoryFailure='phase'
    InventoryIntegrity='phase flags unitsBefore unitsAfter'; SlotRejected='stage expected loaded'
    ChestMismatch='requested observed'; BuildFailure='stage'; RepairFailure='stage'
    DepositFailure='stage targetKind'; BlockOutcome='outcome timerMs damage flags'
    AccessDenied='scope reason prefab owner'; AccessTimeout='scope prefab waitedMs lastState'
    InventoryDeposit='moved chestsUpdated skipped remoteWaits'
    MassHarvest='prefab harvested radiusTenths skipped'
    NeckDropBoost='level tails chancePct maxRoll'
    SleepProgress='effectiveSec loaded unloaded flags'
    DepositCancelled='reason'; BuildResult='pieceHash outcome chestsUsed'; CraftResult='itemHash quality batches result'
    ChestSaveFailed='itemCount'; SlotDeferred='reason storedCount'; SlotBackup='loaded'; SlotLayoutFallback='stage'
    BlockCancelDetail='kind cooldownMs flags normPermille'; BlockCancelRejected='reason subflags stateI cooldownMs'
    CombatStagger='actor flags hpPct staminaPct'; BowClothHook='status active local'
    BowShot='rawDeg10 clampedDeg10 launchDeg10 flags'; BowAimAnomaly='units'
    ArrowSurfaceSummary='groundWoodStone creature water broken'; MeleeAimSummary='swings clamped overflow missingCamera'
    ActionSlowdownUnknown='shortNameHash tagHash inTransition nextHash'
    BowAimFailure='stage local boneMask pitch10'; ArrowRecoveryFailure='stage surface bolt'
    WriterEviction='files'; WriterDrainTimeout='units'; SamplerFailure='stage'
    CropHarvest='prefab bonus minutesSincePicked kind'; CropRegrown='prefab elapsedMinutes respawnMinutes kind'
    CropStunted='prefab status ageSeconds growSeconds'; UprootResult='prefab reason remote refunded'
    CropTagFailed='prefab reason'; ResourceDestroyed='prefab tier minTier area'
    ToolTooWeak='prefab tier minTier localAttacker'; ToolBroken='itemHash quality maxDurability skill'
    PickupBlocked='itemHash stack emptySlots weightPercent'; EncumberedChanged='encumbered weight maxWeight emptySlots'
    PlayerDeath='hitType damage flags biome'; PlantResult='prefab placementStatus flags biome'
    ResourceHit='rock treeLog other tooHard'; QuickDeposit='target moved remainingStacks reason'
    RepairAll='repaired total skipped status'; InventoryTake='sourceBefore sourceAfter packBefore packAfter'
    InventoryDeath='stacksBefore stacksAfter unitsBefore unitsAfter'; GraveFit='result bag grave slots'
    BoatDestroyed='kind flags depthCm speedCm/s'; CartCoopAssist='previousHaulers haulers baseMass effectiveMass'
    BoatCapsized='kind onboard depthCm speedCm/s'; BoatRecovered='kind invertedMs depthCm'
    BoatObstructed='kind reason depthCm invertedSeconds'; BoatPhysicsFailure='kind inverted depthCm speedCm/s'
    CartRecovered='liftCm baseMass haulers'; CartUnsupported='reason wheels'; CartDetach='reason baseMass haulers speedCm/s'
    CartFailure='stage carts boats server'; FirstPerson='enter reason reserved hiddenCount'
    BuildCamera='enter automaticExit reason peakDistCm'
    CameraFrames='frames meanUs peakUs over50ms'; CameraClip='nearMm changes hidden'
    FrameWindow='meanUs p99Us maxUs frames'; ClientFps='fpsTenths low1PctTenths'
    RuntimeSpike='frameUs fixedUs monoDeltaKiB instanceDelta'; SpikeContext='lookbackMs collections pingMs characters'
    SpikePhase='worstUpdateUs worstLateUs worstScriptsUs zoneDelta'; WorldSave='totalMs preparationMs workerMs'
    RuntimeGc='gen0 gen1 gen2 heap'; RuntimeMemory='managed allocated reserved gen0'
    RuntimeNetwork='pingMs sent received peers'; RuntimeWorld='characters instances objects zones'
    RuntimeNetQuality='local remote'; SessionHealth='heapMiB gen0'
    Startup='features'; UploadSent='records'; MapConnected='clients'; MapSaved='queued'; PinImport='pins'; PlantRecipes='recipes'
    ZoneSpawnTiming='meanUs maxUs over5ms'
}
$labels.SlotRestore=$labels.SlotSave='packStacks extraStacks packUnits extraUnits'
$labels.CartPopulation=$labels.BoatPopulation='previous current source'
$labels.SessionStart=$labels.SessionEnd='role features'
$labels.MapOpened=$labels.MapBackup='pixels'
$labels.PeerJoined=$labels.PeerLeft='peer'
$labels.UploadDropped=$labels.DiagnosticsDropped='records'
$labels.ChestStored=$labels.FuelLoaded=$labels.InputLoaded='units'
$labels.ChestRefuel=$labels.RefuelRejected='units'
$choices=@{
    RuntimeError='unknown Error Assert Exception'
    BlockOutcome='unknown block parryVanilla parryExtended parrySubTick guardBreak failed'
    DepositFailure='unknown depositEx machineRefund refuelEx'
    DepositCancelled='unknown hoverLost timeout changed destroyed inventoryCancel'
    AccessDenied='unknown build craft deposit fuel plant'
    BoatDestroyed='other Raft Karve Longship Drakkar'
    QuickDeposit='storage machine cart/sled boat'
}
$choices.AccessTimeout=$choices.AccessDenied
foreach ($event in 'BoatCapsized','BoatObstructed','BoatRecovered','BoatPhysicsFailure') {
    $choices[$event]=$choices.BoatDestroyed
}

function Get-Choice($List,$Value) {
    $names=$List.Split(' ')
    if ($Value -ge 0 -and $Value -lt $names.Length) { return $names[$Value] }
    'unknown'
}

function Format-Field($Name,$Value) {
    if ($Name -in 'prefab','pieceHash','itemHash') {
        $prefab=$prefabs[[string]$Value]
        if ($prefab) { return "$Name=$prefab ($Value)" }
    }
    "$Name=$Value"
}

function Get-Labels($Row,$Values) {
    if ($Row.event -eq 'DepositFailure' -and $Row.a -eq 2) { return 'stage requested accepted' }
    if ($Row.event -like '*Timing') { return $labels.ZoneSpawnTiming }
    if ($Row.event -like '*Window') { return $labels.FrameWindow }
    if ($labels[$Row.event]) { return $labels[$Row.event] }
    if ($Values -ne 0) { return 'a b c d' }
    'units'
}

function Format-Payload($Row) {
    $event=$Row.event
    if ($event -eq 'ConfigSnapshot') {
        return "parryWindow=$($Row.a/100) buildRadius=$($Row.b/10) uploadSeconds=$($Row.c) flags=$($Row.d)"
    }
    $values=@($Row.a,$Row.b,$Row.c,$Row.d)
    $names=Get-Labels $Row $values
    if ($names -eq 'units' -and !($values -ne 0)) { return "units=$($Row.count)" }
    if ($choices[$event]) { $values[0]=Get-Choice $choices[$event] $Row.a }
    if ($event -eq 'AccessDenied') {
        $values[1]=Get-Choice 'unknown invalid inUse busy outOfRange ward ineligible' $Row.b
        $values[3]=Get-Choice 'none local remote' $Row.d
    }
    $i=0
    $fields=foreach ($name in $names.Split(' ')) { Format-Field $name $values[$i++] }
    $fields -join ' '
}

function New-Stats {
    [pscustomobject]@{
        Rows=0; Error=0; Warn=0; Info=0; Debug=0; Malformed=0; SequenceGaps=0
        Accepted=0; Filtered=0; PlayerRows=0; DiagnosticsDropped=0; UploadDropped=0
        PacketRejected=0; WriterEviction=0; WriterDrainTimeout=0
    }
}

function Get-SessionStats($Id) {
    if (!$sessions.ContainsKey($Id)) {
        $sessions[$Id]=New-Stats
        $sessions[$Id] | Add-Member -NotePropertyMembers @{Session=$Id; Summary=$null}
    }
    $sessions[$Id]
}

function Set-SummaryDefaults($Summary) {
    foreach ($key in 'evicted','dropped') {
        if (!$Summary.PSObject.Properties[$key]) { $Summary | Add-Member NoteProperty $key 0 }
    }
    if (!$Summary.PSObject.Properties['updatedUtc']) { $Summary | Add-Member NoteProperty updatedUtc '' }
}

function Read-Summary($File) {
    try { $summary=Get-Content -Raw -LiteralPath $File.FullName -Encoding UTF8 | ConvertFrom-Json }
    catch { Write-Warning "Incomplete summary: $($File.Name)"; return }
    if (!$summary -or !$summary.PSObject.Properties['session'] -or !$summary.session) { return }
    if ($Session -and $Session -ne $summary.session) { return }
    Set-SummaryDefaults $summary
    $stats=Get-SessionStats $summary.session
    if (!$stats.Summary -or $summary.updatedUtc -ge $stats.Summary.updatedUtc) {
        $stats.Summary=$summary
    }
}

function Get-Upload($Id,$Peer) {
    $key="$Id/$Peer"
    if (!$uploads.ContainsKey($key)) {
        $uploads[$key]=[pscustomobject]@{
            Session=$Id; Peer=$Peer; Accepted=0; Filtered=0; PlayerRows=0; Difference=0
            LastSeq=0; SequenceGaps=0; MaxAgeMs=0
        }
    }
    $uploads[$key]
}

function Update-Upload($Row,$Stream,$Stats) {
    if ($Row.event -eq 'UploadReceived') {
        $batch=Get-Upload $Row.session $Row.a
        foreach ($item in ($Stats + $batch)) {
            $item.Accepted+=$Row.b
            $item.Filtered+=$Row.c
        }
    }
    if ($Stream -notlike 'player-*') { return }
    $client=Get-Upload $Row.session $Row.peer
    $client.MaxAgeMs=[Math]::Max([int]$client.MaxAgeMs,[int]$Row.age)
    foreach ($item in ($Stats + $client)) { $item.PlayerRows++ }
    if ($Row.seq -le 0) { return }
    if ($client.LastSeq -and $Row.seq -gt ($client.LastSeq+1)) {
        foreach ($item in ($Stats + $client)) { $item.SequenceGaps++ }
    }
    $client.LastSeq=$Row.seq
}

function Update-Incident($Row,$Stream,$Detail) {
    $key="$($Row.level)/$($Row.event)"
    if (!$incidents.ContainsKey($key)) {
        $incidents[$key]=[pscustomobject]@{
            Level=$Row.level; Event=$Row.event; Count=0; Streams=@()
            FirstUtc=$Row.utc; LastUtc=$Row.utc; Detail=$Detail
            SampleA=$Row.a; SampleB=$Row.b; SampleC=$Row.c; SampleD=$Row.d
        }
    }
    $issue=$incidents[$key]
    $issue.Count+=$Row.count
    if ($Stream -notin $issue.Streams) { $issue.Streams+=$Stream }
    if ($Row.utc -lt $issue.FirstUtc) { $issue.FirstUtc=$Row.utc }
    if ($Row.utc -gt $issue.LastUtc) { $issue.LastUtc=$Row.utc }
}

function Update-Performance($Row) {
    switch ($Row.event) {
        FrameWindow {
            $perf.P99FrameMs=[math]::Max([double]$perf.P99FrameMs,$Row.b/1000)
            $perf.MaxFrameMs=[math]::Max([double]$perf.MaxFrameMs,$Row.c/1000)
        }
        ClientFps {
            $fps=$Row.a/10
            if ($null -eq $perf.WorstFPS -or $fps -lt $perf.WorstFPS) { $perf.WorstFPS=$fps }
        }
        RuntimeSpike { $perf.Spikes+=$Row.count }
        WorldSave { $perf.MaxWorldSaveMs=[math]::Max([int]$perf.MaxWorldSaveMs,[int]$Row.a) }
        ZoneSpawnTiming { $perf.ZoneSpawns+=$Row.count }
    }
}

function Update-Domain($Row,$Stream) {
    $domain=$categories[$Row.event]
    if (!$domain) { $domain='Other' }
    $events=$report.$domain.Events
    if (!$events.ContainsKey($Row.event)) {
        $events[$Row.event]=[pscustomobject]@{Count=0; Detail=Format-Payload $Row}
    }
    $events[$Row.event].Count+=$Row.count
    if ($Row.level -in 'error','warn') { Update-Incident $Row $Stream (Format-Payload $Row) }
    if ($domain -eq 'Performance') { Update-Performance $Row }
    if ($Row.event -eq 'BlockOutcome') {
        $outcome=Get-Choice $choices.BlockOutcome $Row.a
        $report.Combat.Outcomes[$outcome]+=$Row.count
    }
    if ($Row.event -eq 'PlantResult') { $report.Farming.Plants[(Format-Payload $Row)]+=$Row.count }
    if ($Row.event -ne 'ResourceHit') { return }
    $report.Mining.Rock+=$Row.a
    $report.Mining.TreeLog+=$Row.b
    $report.Mining.Other+=$Row.c
    $report.Mining.TooHard+=$Row.d
}

function Test-IntField($Value) {
    $Value -is [int] -or ($Value -is [long] -and $Value -ge [int]::MinValue -and $Value -le [int]::MaxValue)
}

function Test-UtcField($Row) {
    if (!$Row.PSObject.Properties['utc']) { return $false }
    if ($Row.utc -is [DateTime]) { $Row.utc=$Row.utc.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }
    $Row.utc -is [string] -and [bool]$Row.utc
}

function Test-RequiredFields($Row) {
    foreach ($field in 'session','event','level') {
        if (!$Row.PSObject.Properties[$field] -or $Row.$field -isnot [string] -or !$Row.$field) { return $false }
    }
    if (!(Test-UtcField $Row)) { return $false }
    foreach ($field in 'peer','a','b','c','d') {
        if (!$Row.PSObject.Properties[$field] -or !(Test-IntField $Row.$field)) { return $false }
    }
    $Row.level -in 'error','warn','info','debug'
}

function Test-RowFields($Row) {
    if (!(Test-RequiredFields $Row)) { return $false }
    foreach ($field in 'count','age','seq') {
        if (!$Row.PSObject.Properties[$field]) { $Row | Add-Member NoteProperty $field $null }
        if ($null -ne $Row.$field -and !(Test-IntField $Row.$field)) { return $false }
    }
    $true
}

function Convert-LogRow([string]$Line) {
    if ($Line -notmatch '^\s*\{') { return }
    try { $row=ConvertFrom-Json -InputObject $Line } catch { return }
    if (!(Test-RowFields $row)) { return }
    if ($null -eq $row.count) { $row | Add-Member NoteProperty count 1 -Force }
    $row
}

function Read-LogLine($Line,$Stream) {
    $row=Convert-LogRow $Line
    if (!$row) {
        $streams[$Stream].Malformed++
        # A crash can leave the session intact even when the payload is truncated.
        if ($Line -match '"session"\s*:\s*"([a-f0-9]{32})"' -and (!$Session -or $Session -eq $Matches[1])) {
            (Get-SessionStats $Matches[1]).Malformed++
        }
        return
    }
    if ($Session -and $Session -ne $row.session) { return }
    $stats=@($streams[$Stream],(Get-SessionStats $row.session))
    foreach ($item in $stats) {
        $item.Rows++
        $item.($row.level)++
        if ($row.event -in $lossEvents) { $item.($row.event)+=(Get-LossCount $row) }
    }
    Update-Upload $row $Stream $stats
    Update-Domain $row $Stream
}

function Get-LossCount($Row) {
    if ($Row.event -in 'DiagnosticsDropped','UploadDropped','WriterEviction' -and $Row.a -gt 0) { return $Row.a }
    $Row.count
}

function Get-Segments($Files) {
    foreach ($file in $Files) {
        if ($file.Name -notmatch '^(server|local|player-[0-9]+)(?:\.([0-9]+))?\.jsonl$') { continue }
        [pscustomobject]@{
            Stream=$Matches[1]; Active=!$Matches[2]; Tick=$Matches[2] -as [long]; Path=$file.FullName
        }
    }
}

function Format-DailyReport {
    "Daily log report: $((Get-Item -LiteralPath $Directory).Name)"
    foreach ($s in $report.Sessions) {
        "Session $($s.Session): $($s.Rows) rows, errors=$($s.Error) warnings=$($s.Warn) malformed=$($s.Malformed) gaps=$($s.SequenceGaps)"
        if ($s.Summary) { "  Summary: dropped=$($s.Summary.dropped) evicted=$($s.Summary.evicted)" }
    }
    foreach ($s in $report.Streams) {
        "$($s.Stream): $($s.Rows) rows, errors=$($s.Error) warnings=$($s.Warn) malformed=$($s.Malformed) sequence gaps=$($s.SequenceGaps)"
        foreach ($loss in $lossEvents) { if ($s.$loss) { "  $loss=$($s.$loss)" } }
    }
    foreach ($u in $report.Uploads) {
        "$($u.Session) peer $($u.Peer): accepted=$($u.Accepted) actual=$($u.PlayerRows) filtered=$($u.Filtered) difference=$($u.Difference)"
    }
    'Incidents'
    foreach ($i in $report.Incidents) {
        "[$($i.Level)] $($i.Event) x$($i.Count) ($($i.Streams -join ', ')) $($i.FirstUtc) to $($i.LastUtc): $($i.Detail)"
    }
    "Performance: worst p99=$($perf.P99FrameMs) ms max=$($perf.MaxFrameMs) ms worst FPS=$($perf.WorstFPS) spikes=$($perf.Spikes) max save=$($perf.MaxWorldSaveMs) ms zone spawns=$($perf.ZoneSpawns)"
    Format-DomainTotals
}

function Format-DomainTotals {
    $mining=$report.Mining
    "Resource hits: rock=$($mining.Rock) tree/log=$($mining.TreeLog) other=$($mining.Other) too hard=$($mining.TooHard)"
    foreach ($group in $report.Combat.Outcomes,$report.Farming.Plants) {
        foreach ($entry in $group.GetEnumerator() | Sort-Object Name) { "$($entry.Key) x$($entry.Value)" }
    }
    foreach ($domain in $domains.Keys) {
        $events=$report.$domain.Events
        foreach ($name in $events.Keys | Sort-Object) { "$domain / $name x$($events[$name].Count), sample: $($events[$name].Detail)" }
    }
}

function Write-DailyHtml($Lines) {
    $content=foreach ($line in $Lines) {
        $safe=[System.Net.WebUtility]::HtmlEncode($line)
        "<li>$safe</li>"
    }
    @"
<!doctype html><html lang="en"><meta charset="utf-8"><title>Valheim daily diagnostics</title>
<style>body{background:#101823;color:#dbeafe;font:16px/1.6 system-ui;margin:4% auto;max-width:75rem;padding:1rem}
h1{color:#72dfd1}ul{list-style:none;padding:0}li{background:#192535;margin:.35rem 0;padding:.6rem;overflow-wrap:anywhere}
li:first-child{font-weight:bold;color:#ffc76d}</style><h1>Valheim QoL diagnostics</h1><ul>
$($content -join "`n")
</ul></html>
"@ | Set-Content -LiteralPath $HtmlOut -Encoding UTF8
}

$streams=@{}; $sessions=@{}; $incidents=@{}; $uploads=@{}; $categories=@{}
$lossEvents='DiagnosticsDropped','UploadDropped','PacketRejected','WriterEviction','WriterDrainTimeout'
$report=[pscustomobject]@{Sessions=@(); Streams=@(); Uploads=@(); Incidents=@()}
foreach ($domain in $domains.Keys) {
    $report | Add-Member NoteProperty $domain @{Events=@{}}
    foreach ($name in $domains[$domain].Split(' ')) { $categories[$name]=$domain }
}
$report.Combat.Outcomes=@{}
$report.Farming.Plants=@{}
$report.Mining+=@{Rock=0; TreeLog=0; Other=0; TooHard=0}
$report.Performance+=@{P99FrameMs=0; MaxFrameMs=0; WorstFPS=$null; Spikes=0; MaxWorldSaveMs=0; ZoneSpawns=0}
$perf=$report.Performance
function Read-Segment($Path,$Stream) {
    $share=[IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
    $file=[IO.FileStream]::new($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,$share)
    try {
        $reader=[IO.StreamReader]::new($file)
        try { while ($null -ne ($line=$reader.ReadLine())) { Read-LogLine $line $Stream } }
        finally { $reader.Dispose() }
    } finally { $file.Dispose() }
}
function Read-DailyFiles {
    $files=Get-ChildItem -LiteralPath $Directory -File
    foreach ($file in $files | Where-Object Name -Match '^summary(\.[a-f0-9]{32})?\.json$') { Read-Summary $file }
    foreach ($segment in Get-Segments $files | Sort-Object Stream,Active,Tick,Path) {
        $stream=$segment.Stream
        if (!$streams[$stream]) {
            $streams[$stream]=New-Stats
            $streams[$stream] | Add-Member NoteProperty Stream $stream
        }
        Read-Segment $segment.Path $stream
    }
}
Read-DailyFiles
foreach ($upload in $uploads.Values) { $upload.Difference=$upload.Accepted-$upload.PlayerRows }
$report.Streams=@($streams.Values | Sort-Object Stream)
$report.Sessions=@($sessions.Values | Sort-Object Session)
$report.Uploads=@($uploads.Values | Sort-Object Session,Peer)
$report.Incidents=@($incidents.Values | Sort-Object Level,@{Expression='Count';Descending=$true},Event)
if ($JsonOut) { $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $JsonOut -Encoding UTF8 }
if ($HtmlOut) { Write-DailyHtml (Format-DailyReport) }
if ($Format -eq 'Text') { Format-DailyReport } else { $report }
