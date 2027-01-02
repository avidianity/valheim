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

function Add-Row($Event,$A=0,$B=0,$C=0,$D=0,$Level='info',$File='server',$Seq=0,$Id=$first,$Count=1) {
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
    Add-Row PlantResult 1809630058 0 3 1
    Add-Row ResourceHit 3 4 5 6
    Add-Row ResourceHit 1 0 2 1
    Add-Row ToolTooWeak
    Add-Row AccessTimeout -Level warn
    Add-Row QuickDeposit 2 14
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
    Assert-Equal $Report.Storage.Events.QuickDeposit.Detail 'target=cart/sled items=14' 'deposit'
    Assert-Equal $Report.Vehicles.Events.CartCoopAssist.Count 1 'cart assist'
    Assert-Equal ($Report.Vehicles.Events.BoatDestroyed.Detail -match 'Longship') $true 'boat type'
    Assert-Equal $Report.Performance.P99FrameMs 20 'p99'
    Assert-Equal $Report.Performance.MaxFrameMs 45 'maximum'
    Assert-Equal $Report.Performance.WorstFPS 55 'worst FPS'
    Assert-Equal $Report.Performance.Spikes 1 'spikes'
    Assert-Equal $Report.Performance.MaxWorldSaveMs 450 'save time'
    Assert-Equal $Report.Performance.ZoneSpawns 5 'zone count'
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
    foreach ($bad in '../server.jsonl','..\server.jsonl','local..jsonl','player-01/../server.jsonl','summary.json.bak') {
        Assert-Equal (Test-ManagedName $bad) $false 'unsafe listing'
    }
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
    Test-Formats
    Test-Download
    Test-Listings
    Test-Errors
    'Passed daily log streaming, triage, export and offline sync tests.'
} finally {
    if (Test-Path $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
