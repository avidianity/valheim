# Exercise the actual storage and record sources without Unity or game files.
$ErrorActionPreference='Stop'
$source = Get-Content "$PSScriptRoot\..\src\DiagnosticStore.cs" -Raw
$records = Get-Content "$PSScriptRoot\..\src\DiagRecord.cs" -Raw
$runner = @"
namespace ValheimQoL {
    static class Plugin { internal const string Version = "test"; }
    public static class StoreProbe {
        public static void LockedSummary(string root) {
            var store = new DiagnosticStore(root, 14, 1);
            using (store) {
                store.Write(0, new DiagRecord(DiagEvent.CartSent, 0, 0, 0, 0, 1));
            }
            if (store.SummaryFailures != 1 || store.Dropped != 0)
                throw new Exception("Summary failure and JSONL loss must be tracked separately");
        }
        public static void Overflow(string root) {
            using (var store = new DiagnosticStore(root, 14, 1)) {
                // Hold the queue lock to simulate a stalled consumer deterministically.
                var queue = typeof(DiagnosticStore).GetField("queue",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                lock (queue.GetValue(store)) {
                    for (int i = 0; i < 5000; i++)
                        store.Write(0, new DiagRecord(DiagEvent.Startup, i, 0, 0, 0, 1));
                }
            }
        }
        public static void Emit(string root, int count) {
            var store = new DiagnosticStore(root, 14, 1);
            using (store) {
                store.Write(0, new DiagRecord(DiagEvent.Startup, 1, 2, 3, -4, 1));
                store.Write(-1, new DiagRecord(DiagEvent.MapBackup, 0, 0, 0, 0, 2));
                for (int i = 0; i < count; i++)
                    store.Write(1, new DiagRecord(DiagEvent.BuildFailure, i, 0, 0, 0, 3));
            }
            store.Dispose();
            store.Write(0, new DiagRecord());
        }
    }
}
"@
$source = "#line 1 `"$PSScriptRoot\..\src\DiagnosticStore.cs`"`n$source`n#line 1 `"$PSScriptRoot\..\src\DiagRecord.cs`"`n" +
    $records.Replace('using System;', '') + "`n#line default`n" + $runner
if (Test-Path Function:\Import-CoveredFixture) { Import-CoveredFixture $source }
else { Add-Type $source }
$root = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N')))).FullName
try {
    $now = [DateTime]::UtcNow
    $today = Join-Path $root $now.ToString('yyyy-MM-dd')
    $old = [IO.Directory]::CreateDirectory((Join-Path $root $now.AddDays(-14).ToString('yyyy-MM-dd'))).FullName
    $keep = [IO.Directory]::CreateDirectory((Join-Path $root $now.AddDays(-13).ToString('yyyy-MM-dd'))).FullName
    $foreign = [IO.Directory]::CreateDirectory((Join-Path $root 'archive')).FullName
    [IO.File]::WriteAllText("$foreign\server.jsonl",'untouched')
    [IO.File]::WriteAllText("$old\server.jsonl",'expired')
    [IO.File]::WriteAllText("$old\player-note.jsonl",'foreign')
    [IO.File]::WriteAllText("$keep\player-10.jsonl",'keep')
    [ValheimQoL.StoreProbe]::Emit($root, 2)
    if ((Test-Path "$old\server.jsonl") -or !(Test-Path "$old\player-note.jsonl") -or
        !(Test-Path "$keep\player-10.jsonl")) { throw 'Retention boundary or foreign file changed' }
    $summary = Get-Content "$today\summary.json" -Raw | ConvertFrom-Json
    $server = Get-Content "$today\server.jsonl" | ConvertFrom-Json
    $local = Get-Content "$today\local.jsonl" | ConvertFrom-Json
    $player = Get-Content "$today\player-01.jsonl" | ConvertFrom-Json
    if ($server.peer -ne 0 -or $server.d -ne -4 -or $local.peer -ne -1 -or
        $player.Count -ne 2 -or $player[1].a -ne 1 -or $player[1].level -ne 'error' -or
        $player[1].session -ne $summary.session -or $summary.records -ne 4 -or
        $summary.errors -ne 2 -or $summary.warnings -ne 1 -or $summary.events.BuildFailure -ne 6) {
        throw 'Routing, JSON or summary failure'
    }
    [ValheimQoL.StoreProbe]::Emit($root, 2)
    $lines = Get-Content "$today\server.jsonl" | ConvertFrom-Json
    if ($lines.Count -ne 2 -or $lines[0].session -eq $lines[1].session) { throw 'Session collision' }
    foreach ($i in 1..3) {
        [ValheimQoL.StoreProbe]::Emit($root, 3000)
        $size = (Get-ChildItem $root -Recurse -File | Measure-Object Length -Sum).Sum
        if ($size -gt 1MB) { throw "Disk cap exceeded at $size" }
        $last = Get-Content "$today\player-01.jsonl" -Tail 1 | ConvertFrom-Json
        if ($last.a -ne 2999) { throw 'Missing last entry after drain' }
    }
    if (!(Get-ChildItem $today -Filter 'player-01.*.jsonl')) { throw 'Expected rotated segment' }
    [ValheimQoL.StoreProbe]::Overflow($root)
    $summary = Get-Content "$today\summary.json" -Raw | ConvertFrom-Json
    if ($summary.records -ne 4096 -or $summary.dropped -ne 904) { throw 'Queue overflow accounting' }
    $handle = [IO.File]::Open("$today\server.jsonl",'Open','Read','None')
    try { [ValheimQoL.StoreProbe]::Emit($root, 1) }
    finally { $handle.Dispose() }
    $summary = Get-Content "$today\summary.json" -Raw | ConvertFrom-Json
    if ($summary.records -ne 2 -or $summary.dropped -ne 1) { throw 'Locked stream affected peer writes' }
    $handle = [IO.File]::Open("$today\summary.json",'Open','Read','None')
    try { [ValheimQoL.StoreProbe]::LockedSummary($root) }
    finally { $handle.Dispose() }
    if ((Get-Content "$today\server.jsonl" -Tail 1 | ConvertFrom-Json).event -ne 'CartSent') {
        throw 'Locked summary prevented JSONL write'
    }
    [ValheimQoL.StoreProbe]::Emit("$old\player-note.jsonl", 10)
    if ([IO.File]::ReadAllText("$old\player-note.jsonl") -ne 'foreign') { throw 'Invalid path overwritten' }
    if ([IO.File]::ReadAllText("$foreign\server.jsonl") -ne 'untouched') { throw 'Managed file outside UTC date folder changed' }
    'Diagnostic storage tests passed.'
}
finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
