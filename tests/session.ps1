# Check a completed, short isolated dedicated server rehearsal at Info level.
# Pass the UTC date folder containing summary.json before any files rotate.
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'

function Test-SessionRow($row, $summary) {
    if ($row.version -ne $summary.version -or
        ($row.PSObject.Properties.Name | Sort-Object) -join ',' -ne 'a,age,b,c,count,d,event,level,peer,seq,session,utc,version') {
        throw 'Unexpected version or fields'
    }
    foreach ($key in 'peer','count','a','b','c','d','age','seq') {
        if ($row.$key -isnot [int] -and $row.$key -isnot [long]) { throw "Unexpected value for $key" }
    }
}

function Test-SessionTotals($rows, $summary) {
    if ($summary.records -ne $rows.Count -or $summary.dropped) { throw 'Lost or rotated records' }
    if ($summary.errors -or $summary.warnings) { throw 'Inspect warnings or errors' }
    if ($summary.info -ne @($rows | Where-Object level -eq info).Count -or
        $summary.debug -ne @($rows | Where-Object level -eq debug).Count) { throw 'Severity totals disagree' }
    foreach ($group in $rows | Group-Object event) {
        $name = $group.Name
        if ($summary.events.$name -ne ($group.Group | Measure-Object count -Sum).Sum) { throw "Wrong total for $name" }
    }
}

function Test-ClientPeerStream($group, $hostRows) {
    $peer = $group.Group[0].peer
    $receipts = @($hostRows | Where-Object { $_.event -eq 'UploadReceived' -and $_.a -eq $peer })
    if (($receipts | Measure-Object b -Sum).Sum -ne $group.Count) { throw "Receipt mismatch for $peer" }
    if (@($group.Group | Where-Object { $_.seq -lt 1 }).Count) { throw "Missing send order from $peer" }
    foreach ($required in 'SessionStart','MapConnected','SessionEnd') {
        if ($required -notin $group.Group.event) { throw "Missing $required from $peer" }
    }
}

function Test-SessionStreams($rows) {
    $hostRows = @($rows | Where-Object peer -eq 0)
    foreach ($required in 'Handshake','PeerJoined','UploadReceived','MapConnected','Shutdown') {
        if ($required -notin $hostRows.event) { throw "Missing server event $required" }
    }
    $remote = @($rows | Where-Object peer -gt 0)
    if (!$remote.Count) { throw 'Missing client stream' }
    foreach ($group in $remote | Group-Object peer) {
        Test-ClientPeerStream $group $hostRows
    }
    return $remote.Count
}

$summary = Get-Content -LiteralPath (Join-Path $Directory 'summary.json') -Raw | ConvertFrom-Json
$files = Get-ChildItem -LiteralPath $Directory -Filter '*.jsonl' -File
$rows = @($files | Get-Content | ConvertFrom-Json | Where-Object session -eq $summary.session)
Test-SessionTotals $rows $summary
foreach ($row in $rows) { Test-SessionRow $row $summary }
$remoteCount = Test-SessionStreams $rows
"Verified $($rows.Count) records including $remoteCount uploaded records."
