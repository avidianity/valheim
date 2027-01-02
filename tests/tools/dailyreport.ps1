Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$tools=Join-Path $PSScriptRoot '..\..\tools'
$reportTool=Join-Path $tools 'DailyLogReport.ps1'
$downloadTool=Join-Path $tools 'DownloadDailyLogs.ps1'
$root=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
$date='2026-03-01'
$day=Join-Path $root $date
$dest=Join-Path $root 'archive'
$first='a'*32
$second='b'*32

function Assert-Equal($Actual,$Expected,$Label) {
    if ($Actual -ne $Expected) { throw "$Label expected '$Expected', got '$Actual'" }
}

function Add-Row($Event,[int]$A=0,[int]$B=0,[int]$C=0,[int]$D=0,$Level='info',$File='server',$Seq=0,$Id=$first,$Count=1) {
    $row=@{
        utc='2026-03-01T00:00:01Z'; session=$Id; version='0.5.7'; peer=0
        level=$Level; event=$Event; count=$Count; a=$A; b=$B; c=$C; d=$D
    }
    if ($File -like 'player-*') { $row.peer=1 }
    if ($Seq) { $row.seq=$Seq; $row.age=29; $row.version='0.5.8' }
    $row | ConvertTo-Json -Compress | Add-Content -LiteralPath "$day\$File.jsonl" -Encoding UTF8
}

function New-Logs {
    $null=[IO.Directory]::CreateDirectory($day)
    @{session=$first; dropped=7; evicted=3} | ConvertTo-Json | Set-Content "$day\summary.$first.json"
    @{session=$second; dropped=1} | ConvertTo-Json | Set-Content "$day\summary.json"
    Add-Row RuntimeError 3 123 456 2 error player-01.9 1
    Add-Row RuntimeError 1 321 654 1 error player-01.10 4
    Add-Row BlockOutcome 3 240 25 1 debug player-01 5
    Add-Row PlayerDeath 1 50 2 8 warn player-01 12 $second
    Add-Row UploadReceived 1 4 2
    Add-Row UploadDropped 6 -Level warn
    Add-Row PacketRejected 9 2 -Level warn
    Add-Row '<script>&' -Level warn -Count 8
    Add-Row ConfigSnapshot 25 75 30 2 -File local
    Add-Content "$day\player-01.jsonl" "{`"session`":`"$first`","
    Set-Content "$day\server..jsonl" 'invalid'
    Set-Content "$day\foreign.jsonl" 'invalid'
    Set-Content "$day\summary.fake.json" 'invalid'
}

function Add-Gameplay {
    Add-Row BlockOutcome 5
    Add-Row BlockOutcome 6
    Add-Row BlockOutcome -1
    Add-Row BlockOutcome 99
    Add-Row WriterEviction 8
    Add-Row AccessDenied 4 5 1809630058 2
    Add-Row DepositFailure 2 15 6
    Add-Row SpikePhase 20 30 40 -5
    foreach ($event in 'ChestStored','FuelLoaded','InputLoaded','ChestRefuel','RefuelRejected') {
        Add-Row $event -Count 17
    }
    Add-Row PlantResult 1809630058 0 3 1
    Add-Row ResourceHit 3 4 5 6
    Add-Row ResourceHit 1 0 2 1
    Add-Row ToolTooWeak
    Add-Row AccessTimeout 5 1809630058 2300 1 -Level warn
    Add-Row QuickDeposit 2 14
    Add-Row InventoryDeposit 15 3 2 1
    Add-Row MassHarvest 1809630058 8 60 3
    Add-Row NeckDropBoost 2 4 100 2
    Add-Row SleepProgress 1500 12 340 8
    Add-Row BoatDestroyed 3 2 40 500
    Add-Row CartCoopAssist 1 2 100
    Add-Row FrameWindow 16000 20000 45000 60
    Add-Row ClientFps 590 450
    Add-Row ClientFps 550 400
    Add-Row RuntimeSpike 60000
    Add-Row WorldSave 450
    Add-Row WorldSave 230
    Add-Row ZoneSpawnTiming 500 1400 -Count 5
}

function Test-Streams($Report) {
    Assert-Equal $Report.Streams.Count 3 'managed streams'
    Assert-Equal $Report.Sessions.Count 2 'sessions'
    $one=$Report.Sessions[0]
    Assert-Equal $one.Summary.dropped 7 'historical drops'
    Assert-Equal $one.Summary.evicted 3 'historical evictions'
    Assert-Equal $Report.Sessions[1].Summary.dropped 1 'latest summary'
    Assert-Equal $one.UploadDropped 6 'upload loss'
    Assert-Equal $one.PacketRejected 1 'rejected packets'
    Assert-Equal $one.Malformed 1 'session truncation'
    Assert-Equal $one.SequenceGaps 1 'sequence jump'
    Assert-Equal $Report.Sessions[1].SequenceGaps 0 'restart'
    $player=$Report.Streams | Where-Object Stream -eq player-01
    Assert-Equal $player.Rows 4 'active and rotated'
    Assert-Equal $player.Error 2 'error rows'
    Assert-Equal $player.Debug 1 'debug rows'
    Assert-Equal $player.Malformed 1 'partial line'
    Assert-Equal $Report.Uploads[0].Difference 1 'accepted minus written'
    Assert-Equal $Report.Uploads[0].Filtered 2 'filtered count'
    Assert-Equal $Report.Uploads[0].MaxAgeMs 29 'event age'
    Assert-Equal $Report.Incidents[0].SampleB 123 'numeric rotation order'
    Assert-Equal $Report.Incidents[0].Count 2 'incident count'
    Assert-Equal ($Report.Incidents[0].Detail -match 'Exception') $true 'runtime error'
    Assert-Equal $Report.Incidents[1].Count 8 'warning rank'
}

function Test-Domains($Report) {
    Assert-Equal $Report.Combat.Outcomes.parryExtended 1 'extended parry'
    Assert-Equal $Report.Combat.Events.PlayerDeath.Count 1 'deaths'
    Assert-Equal ($Report.Farming.Events.PlantResult.Detail -match 'RaspberryBush') $true 'stable hash'
    Assert-Equal $Report.Mining.Rock 4 'rock hits'
    Assert-Equal $Report.Mining.TooHard 7 'hard targets'
    Assert-Equal $Report.Mining.Events.ToolTooWeak.Count 1 'weak tools'
    Assert-Equal $Report.Storage.Events.AccessTimeout.Count 1 'timeouts'
    Assert-Equal $Report.Storage.Events.QuickDeposit.Detail 'target=cart/sled moved=14 remainingStacks=0 reason=0' 'deposit'
    Assert-Equal $Report.Vehicles.Events.CartCoopAssist.Count 1 'cart assist'
    Assert-Equal ($Report.Vehicles.Events.BoatDestroyed.Detail -match 'Longship') $true 'boat type'
    Assert-Equal $Report.Performance.P99FrameMs 20 'p99'
    Assert-Equal $Report.Performance.MaxFrameMs 45 'maximum'
    Assert-Equal $Report.Performance.WorstFPS 55 'worst FPS'
    Assert-Equal $Report.Performance.Spikes 1 'spikes'
    Assert-Equal $Report.Performance.MaxWorldSaveMs 450 'save time'
    Assert-Equal $Report.Performance.ZoneSpawns 5 'zone count'
}

function Test-Payloads($Report) {
    Assert-Equal $Report.Combat.Outcomes.guardBreak 1 'guard break'
    Assert-Equal $Report.Combat.Outcomes.failed 1 'failed block'
    Assert-Equal $Report.Combat.Outcomes.unknown 2 'unknown outcomes'
    Assert-Equal $Report.Sessions[0].WriterEviction 8 'evicted files'
    $storage=$Report.Storage.Events
    foreach ($event in 'ChestStored','FuelLoaded','InputLoaded','ChestRefuel','RefuelRejected') {
        Assert-Equal $storage[$event].Detail 'units=17' $event
    }
    Assert-Equal $storage.AccessDenied.Detail 'scope=fuel reason=ward prefab=RaspberryBush (1809630058) owner=remote' 'access denial'
    Assert-Equal $storage.InventoryDeposit.Detail 'moved=15 chestsUpdated=3 skipped=2 remoteWaits=1' 'inventory deposit'
    Assert-Equal $Report.Farming.Events.MassHarvest.Detail 'prefab=RaspberryBush (1809630058) harvested=8 radiusTenths=60 skipped=3' 'mass harvest'
    Assert-Equal $Report.Combat.Events.NeckDropBoost.Detail 'level=2 tails=4 chancePct=100 maxRoll=2' 'Neck tails'
    Assert-Equal $Report.Farming.Events.SleepProgress.Detail 'effectiveSec=1500 loaded=12 unloaded=340 flags=8' 'Sleep progress'
    Assert-Equal $storage.AccessTimeout.Detail 'scope=plant prefab=RaspberryBush (1809630058) waitedMs=2300 lastState=1' 'access timeout'
    Assert-Equal $Report.Pipeline.Events.DepositFailure.Detail 'stage=machineRefund requested=15 accepted=6' 'machine refund'
    Assert-Equal $Report.Performance.Events.SpikePhase.Detail 'worstUpdateUs=20 worstLateUs=30 worstScriptsUs=40 zoneDelta=-5' 'spike'
    Assert-Equal $Report.Vehicles.Events.CartCoopAssist.Detail 'previousHaulers=1 haulers=2 baseMass=100 effectiveMass=0' 'cart'
}

function Test-LiveLogs {
    $path="$day\player-01.jsonl"
    $legacy=@{session=$second;peer=2;event='ChestStored';level='info';utc='2026-03-01T00:00:02Z';a=0;b=0;c=0;d=0}
    $legacy | ConvertTo-Json -Compress | Add-Content -LiteralPath $path -Encoding UTF8
    $writer=[IO.File]::Open($path,'Append','Write','Read')
    try {
        $live=& $reportTool $day -Session $second
        Assert-Equal $live.Storage.Events.ChestStored.Detail 'units=1' 'legacy row without count'
        Assert-Equal ($live.Uploads | Where-Object Peer -eq 2).MaxAgeMs 0 'legacy age'
        $sync=& $downloadTool -LocalSource $root -Destination $dest -Date $date
        Assert-Equal $sync.DownloadedFiles 5 'live copy'
    } finally { $writer.Dispose() }
    $exclusive=[IO.File]::Open($path,'Open','ReadWrite','None')
    $exclusive.Dispose()
}

function Test-FieldLayouts {
    $null=. $reportTool $day
    $row=[pscustomobject]@{event='DepositFailure';a=1;b=2;c=3;d=4;count=7}
    Assert-Equal (Format-Payload $row) 'stage=depositEx targetKind=2' 'deposit exception'
    $row.a=3
    Assert-Equal (Format-Payload $row) 'stage=refuelEx targetKind=2' 'refuel exception'
    $row.a=4
    $row.event='DepositCancelled'
    Assert-Equal (Format-Payload $row) 'reason=destroyed' 'destroyed target'
    $row.a=5
    Assert-Equal (Format-Payload $row) 'reason=inventoryCancel' 'inventory cancel'
    $row.a=4
    $cases=@{
        RepairAll='repaired=4 total=2 skipped=3 status=4'
        FirstPerson='enter=4 reason=2 reserved=3 hiddenCount=4'
        BuildCamera='enter=4 automaticExit=2 reason=3 peakDistCm=4'
        BoatPopulation='previous=4 current=2 source=3'
        CartPopulation='previous=4 current=2 source=3'
        CartCoopAssist='previousHaulers=4 haulers=2 baseMass=3 effectiveMass=4'
        CraftResult='itemHash=4 quality=2 batches=3 result=4'
        BuildResult='pieceHash=4 outcome=2 chestsUsed=3'
        SlotDeferred='reason=4 storedCount=2'
        ChestSaveFailed='itemCount=4'
        ConfigSnapshot='parryWindow=0.04 buildRadius=0.2 uploadSeconds=3 flags=4'
        RuntimeError='type=unknown msgHash=2 frameHash=3 repeats=4'
    }
    foreach ($key in $cases.Keys) {
        $row.event=$key
        Assert-Equal (Format-Payload $row) $cases[$key] $key
    }
    $row.a=1809630058
    foreach ($key in 'CropHarvest','CropRegrown','CropStunted','UprootResult','CropTagFailed','ResourceDestroyed','ToolTooWeak','ToolBroken','PickupBlocked') {
        $row.event=$key
        Assert-Equal ((Format-Payload $row) -match 'RaspberryBush') $true $key
    }
    $ps7=[pscustomobject]@{
        session='0123456789abcdef0123456789abcdef'; event='Startup'; level='info'
        utc=[DateTime]::new(2026,3,1,0,0,0,[DateTimeKind]::Utc)
        peer=[long]0; a=[long]1; b=[long]0; c=[long]0; d=[long]0; count=[long]2; age=[long]5; seq=[long]1
    }
    Assert-Equal (Test-RowFields $ps7) $true 'PowerShell 7 JSON types'
    Assert-Equal $ps7.utc '2026-03-01T00:00:00Z' 'DateTime utc normalized'
}

function Test-Formats {
    $filtered=& $reportTool $day -Session $first -HtmlOut "$root\out.html" -JsonOut "$root\out.json"
    Assert-Equal $filtered.Sessions.Count 1 'filter summaries'
    Assert-Equal $filtered.Uploads.Count 1 'filter uploads'
    Assert-Equal $filtered.Combat.Events.ContainsKey('PlayerDeath') $false 'filter rows'
    $html=Get-Content "$root\out.html" -Raw
    Assert-Equal ($html -match '&lt;script&gt;&amp;') $true 'escaped HTML'
    Assert-Equal ($html -match '<script>') $false 'no active content'
    $json=Get-Content "$root\out.json" -Raw | ConvertFrom-Json
    Assert-Equal $json.Sessions[0].PlayerRows 3 'JSON player rows'
    $text=& $reportTool $day -Format Text
    Assert-Equal (($text -join ' ') -match 'RuntimeError x2') $true 'text incidents'
}

function Test-Download {
    $options=@{LocalSource=$root; Destination=$dest; Date=$date; Days=2; GenerateReport=$true}
    $plan=& $downloadTool @options -DryRun
    Assert-Equal (Test-Path $dest) $false 'dry run'
    Assert-Equal $plan.Dates[1] '2026-02-28' 'UTC days'
    $copy=& $downloadTool @options
    Assert-Equal $copy.DownloadedFiles 7 'managed copies only'
    Assert-Equal ($copy.Bytes -gt 0) $true 'download bytes'
    Assert-Equal (Test-Path "$dest\$date\server..jsonl") $false 'invalid filename'
    Assert-Equal (Test-Path "$dest\$date\daily-report.html") $true 'HTML archive'
    Assert-Equal (Test-Path "$dest\$date\daily-report.json") $true 'JSON archive'
    Add-Row PlantPlaced
    $repeat=& $downloadTool @options
    Assert-Equal $repeat.SkippedFiles 2 'unchanged rotations'
    Assert-Equal $repeat.DownloadedFiles 5 'refresh active files and summaries'
    $json=Get-Content "$dest\$date\daily-report.json" -Raw | ConvertFrom-Json
    Assert-Equal $json.Farming.Events.PlantPlaced.Count 1 'refreshed report'
    Add-Row ToolBroken -File player-01.10
    Assert-Equal (& $downloadTool @options).SkippedFiles 1 'changed rotation'
}

function Test-Listings {
    $null=. $downloadTool -LocalSource $root -Destination $dest -DryRun
    $unix=Convert-Listing '-rw-r--r-- 1 owner group 122 Jan 01 10:00 player-01.9.jsonl'
    $dos=Convert-Listing '01-02-27  04:31PM      456 server.jsonl'
    Assert-Equal $unix.Length 122 'Unix LIST size'
    Assert-Equal $dos.Name 'server.jsonl' 'DOS LIST filename'
    foreach ($stamp in 'Jan  1 2027','2027-01-01 12:34','2027-01-01 12:34:56') {
        Assert-Equal (Convert-Listing "-rw-r--r-- 1 o g 12 $stamp local.jsonl").Name 'local.jsonl' $stamp
    }
    Assert-Equal (Convert-Listing '01/02/27 04:31:59 PM 457 local.jsonl').Length 457 'DOS seconds'
    foreach ($bad in '../server.jsonl','..\server.jsonl','local..jsonl','player-01/../server.jsonl','summary.json.bak') {
        Assert-Equal (Test-ManagedName $bad) $false 'unsafe listing'
    }
}

function Test-FtpOptions {
    $null=. $downloadTool -LocalSource $root -Destination $dest -DryRun
    $FtpHost='localhost'
    $Credential=[pscredential]::new('test',[Security.SecureString]::new())
    $arguments=@{RemoteRoot=$true;FtpPort=$true}
    $old=$env:VALHEIM_FTP_SSL
    try {
        $env:VALHEIM_FTP_SSL='1'
        foreach ($RemoteRoot in '/','') {
            $settings=Get-FtpSettings
            $request=New-FtpRequest '2026-03-01/' ([Net.WebRequestMethods+Ftp]::ListDirectoryDetails)
            Assert-Equal $request.RequestUri.AbsolutePath '/2026-03-01/' 'FTP root'
            Assert-Equal $request.EnableSsl $true 'environment SSL'
            Assert-Equal $request.KeepAlive $false 'no keepalive'
            Assert-Equal $request.Timeout 30000 'connect timeout'
            Assert-Equal $request.ReadWriteTimeout 60000 'transfer timeout'
        }
        $arguments.UseSsl=$true
        Assert-Equal (Get-FtpSettings).Ssl $false 'explicit SSL override'
        $arguments.Remove('UseSsl')
        $env:VALHEIM_FTP_SSL='false'
        $ConfigPath="$root\ftp.json"
        Set-Content $ConfigPath '{"useSsl":true}'
        Assert-Equal (Get-FtpSettings).Ssl $false 'environment precedence'
        $env:VALHEIM_FTP_SSL=$null
        Assert-Equal (Get-FtpSettings).Ssl $true 'partial config'
        $ConfigPath=''
        Assert-Equal (Get-FtpSettings).Ssl $false 'SSL default'
    } finally { $env:VALHEIM_FTP_SSL=$old }
}

function Test-MissingFtpDay {
    $null=. $downloadTool -LocalSource $root -Destination $dest -DryRun
    $LocalSource=''
    function Open-FtpResponse($Relative,$Method) {
        $response=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([Net.FtpWebResponse])
        [Net.FtpWebResponse].GetField('m_StatusCode','Instance,NonPublic').SetValue($response,$status)
        throw [Net.WebException]::new('LIST failed',$null,[Net.WebExceptionStatus]::ProtocolError,$response)
    }
    $status=[Net.FtpStatusCode]::ActionNotTakenFileUnavailable
    Assert-Equal @(Get-DayFiles 'missing').Count 0 'skip 550'
    $status=[Net.FtpStatusCode]::NotLoggedIn
    $failed=$false
    try { Get-DayFiles 'denied' } catch [Net.WebException] { $failed=$true }
    Assert-Equal $failed $true 'propagate authentication failure'
}

function Test-Errors {
    $message=''
    try { & $downloadTool -Destination $dest -FtpHost '' -DryRun } catch { $message=$_.Exception.Message }
    Assert-Equal ($message -match 'Missing FTP host') $true 'missing host'
    $old=$env:VALHEIM_FTP_USER
    try {
        $env:VALHEIM_FTP_USER=$null
        & $downloadTool -Destination $dest -FtpHost ([guid]::NewGuid().ToString('N')) -DryRun
    } catch { $message=$_.Exception.Message }
    finally { $env:VALHEIM_FTP_USER=$old }
    Assert-Equal ($message -match 'Missing FTP credentials') $true 'missing credentials'
    try { & $downloadTool -Destination $dest -LocalSource $root -Date '../2026-01-01' } catch { $message=$_.Exception.Message }
    Assert-Equal ($message -match 'Date') $true 'unsafe date'
}

try {
    New-Logs
    Add-Gameplay
    $daily=& $reportTool $day
    Test-Streams $daily
    Test-Domains $daily
    Test-Payloads $daily
    Test-FieldLayouts
    Test-Formats
    Test-Download
    Test-LiveLogs
    Test-Listings
    Test-FtpOptions
    Test-MissingFtpDay
    Test-Errors
    'Passed daily log streaming, triage, export and offline sync tests.'
} finally {
    if (Test-Path $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
