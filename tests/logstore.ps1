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
        // Batches wait up to 250 ms, so the pause puts the repeats in a later batch.
        public static void AcrossMidnight(string root, long before, long after) {
            using (var store = new DiagnosticStore(root, 14, 1)) {
                for (int i = 0; i < 2; i++) {
                    foreach (long ticks in new [] { before, after, 0L })
                        store.Write(-1, new DiagRecord(DiagEvent.CartSent, i, 0, 0, 0, 1, 7, 9) { UtcTicks = ticks });
                    System.Threading.Thread.Sleep(600);
                }
            }
        }
        public static long Evicted(string root) {
            var store = new DiagnosticStore(root, 14, 1);
            using (store) store.Write(0, new DiagRecord(DiagEvent.CartSent, 0, 0, 0, 0, 1));
            if (store.DrainTimedOut) throw new Exception("Idle writer reported a drain timeout");
            return store.EvictedFiles;
        }
        static void Check(bool ok, string label) { if (!ok) throw new Exception(label); }
        static object Private(DiagnosticStore store, string name) {
            return typeof(DiagnosticStore).GetField(name,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(store);
        }
        static bool Put(DiagnosticStore store, DateTime at) {
            return store.Write(0, new DiagRecord(DiagEvent.CartSent, 0, 0, 0, 0, 1) { UtcTicks = at.Ticks });
        }
        public static void WriteResults(string root) {
            var store = new DiagnosticStore(root, 14, 1);
            lock (Private(store, "queue")) {
                for (int i = 0; i < 4096; i++) Check(Put(store, DateTime.UtcNow), "Queued record reported as lost");
                Check(!Put(store, DateTime.UtcNow), "Full queue claimed a write");
            }
            store.Dispose();
            Check(!Put(store, DateTime.UtcNow), "Stopped store claimed a write");
            Check(store.Dropped == 1, "Full queue accounting");
        }
        // Dates relative to now. Batches wait up to 250 ms, so pause after each step.
        public static void LateRecords(string root, DateTime now) {
            var saved = DiagnosticStore.UtcNow;
            long offset = 0;
            DiagnosticStore.UtcNow = () => now.AddDays(System.Threading.Interlocked.Read(ref offset));
            try {
                using (var store = new DiagnosticStore(root, 14, 1)) {
                    Put(store, now); Put(store, now.AddDays(-13)); Put(store, now.AddDays(-14)); Put(store, now.AddDays(-20));
                    System.Threading.Thread.Sleep(700);
                    Check(store.Dropped == 2, "Expired records must be counted as dropped");
                    Check(Folders(root, now, -13, 0), "Late record restored an expired folder");
                    // Only a late record arrives after midnight. Retention must still use the new date.
                    System.Threading.Interlocked.Exchange(ref offset, 1);
                    Put(store, now);
                    System.Threading.Thread.Sleep(700);
                    Check(Folders(root, now, 0), "Retention followed the record date");
                    System.Threading.Interlocked.Exchange(ref offset, 20);
                    Put(store, now.AddDays(20));
                    System.Threading.Thread.Sleep(700);
                    Check(Folders(root, now, 20), "Old folders after a long session");
                    Check(((System.Collections.IDictionary)Private(store, "history")).Count == 1, "Expired totals kept in memory");
                }
            } finally { DiagnosticStore.UtcNow = saved; }
        }
        static bool Folders(string root, DateTime now, params int[] ages) {
            return Directory.GetDirectories(root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal)
                .SequenceEqual(ages.Select(a => now.AddDays(a).ToString("yyyy-MM-dd")));
        }
        public static void StalledDrain(string root) {
            var store = new DiagnosticStore(root, 14, 1);
            var queue = typeof(DiagnosticStore).GetField("queue",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(store);
            lock (queue) {
                store.Write(0, new DiagRecord(DiagEvent.CartSent, 0, 0, 0, 0, 1));
                store.Dispose();
            }
            if (!store.DrainTimedOut) throw new Exception("Stalled writer not reported");
            ((System.Threading.Thread)typeof(DiagnosticStore).GetField("worker",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(store)).Join();
        }
        public static void WorkerFault(string root) {
            var saved = DiagnosticStore.StartWorker;
            DiagnosticStore.StartWorker = t => { throw new OutOfMemoryException("simulated thread failure"); };
            try {
                using (var store = new DiagnosticStore(root, 14, 1)) {
                    store.Write(0, new DiagRecord(DiagEvent.Startup, 0, 0, 0, 0, 1));
                    if (store.Dropped != 1) throw new Exception("Worker fault did not count dropped record");
                }
            } finally { DiagnosticStore.StartWorker = saved; }
        }
        public static void GuardFaults(string root, string lockedExpired, string roExpired, string deniedDir, string roDir) {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var getFiles = typeof(DiagnosticStore).GetMethod("TryGetFiles", flags);
            var delEmpty = typeof(DiagnosticStore).GetMethod("TryDeleteEmptyDir", flags);
            if (getFiles.Invoke(null, new object[] { new DirectoryInfo(Path.Combine(root, "missing-dir")) }) != null)
                throw new Exception("Missing directory did not return null");
            if (getFiles.Invoke(null, new object[] { new DirectoryInfo(deniedDir) }) != null)
                throw new Exception("Denied directory did not return null");
            delEmpty.Invoke(null, new object[] { new DirectoryInfo(roDir) });
            delEmpty.Invoke(null, new object[] { new DirectoryInfo(deniedDir) });
            using (var lockA = new FileStream(lockedExpired, FileMode.Open, FileAccess.Read, FileShare.None)) {
                Emit(root, 1);
            }
            if (!File.Exists(lockedExpired) || !File.Exists(roExpired))
                throw new Exception("Protected expired files should remain intact when deletion fails");
        }
    }
}
"@
$source = "#line 1 `"$PSScriptRoot\..\src\DiagnosticStore.cs`"`n$source`n#line 1 `"$PSScriptRoot\..\src\DiagRecord.cs`"`n" +
    $records.Replace('using System;', '') + "`n#line default`n" + $runner
if (Test-Path Function:\Import-CoveredFixture) { Import-CoveredFixture $source }
else { Add-Type $source }
function Test-LogStoreRetentionAndSummary([string]$root, [DateTime]$now, [string]$today) {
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
    Assert-InitialLogSummary $summary $server $local $player
    return @{ Old=$old; Foreign=$foreign }
}

function Assert-InitialLogSummary($summary, $server, $local, $player) {
    Assert-InitialStreamRows $server $local $player
    if ($player[1].session -ne $summary.session -or $summary.records -ne 4 -or
        $summary.errors -ne 2 -or $summary.warnings -ne 1 -or $summary.events.BuildFailure -ne 6) {
        throw 'Routing, JSON or summary failure'
    }
}

function Assert-InitialStreamRows($server, $local, $player) {
    if ($server.peer -ne 0 -or $server.d -ne -4 -or $local.peer -ne -1 -or
        $player.Count -ne 2 -or $player[1].a -ne 1 -or $player[1].level -ne 'error') {
        throw 'Routing, JSON or summary failure'
    }
}

function Test-LogStoreRotationAndOverflow([string]$root, [string]$today) {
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
}

function Test-LogStoreLockedFiles([string]$root, [string]$today, [string]$old, [string]$foreign) {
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
}

function Test-LogStoreGuardFaults([string]$root, [DateTime]$now) {
    [ValheimQoL.StoreProbe]::WorkerFault($root)
    $guardRoot = [IO.Directory]::CreateDirectory((Join-Path $root 'guards')).FullName
    $expDir = [IO.Directory]::CreateDirectory((Join-Path $guardRoot $now.AddDays(-15).ToString('yyyy-MM-dd'))).FullName
    $roDir = [IO.Directory]::CreateDirectory((Join-Path $guardRoot $now.AddDays(-3).ToString('yyyy-MM-dd'))).FullName
    $deniedDir = [IO.Directory]::CreateDirectory((Join-Path $guardRoot $now.AddDays(-4).ToString('yyyy-MM-dd'))).FullName
    $lockedExp = Join-Path $expDir 'player-01.jsonl'
    $roExp = Join-Path $expDir 'player-02.jsonl'
    [IO.File]::WriteAllText($lockedExp, 'locked')
    [IO.File]::WriteAllText($roExp, 'readonly')
    [IO.File]::SetAttributes($roExp, [IO.FileAttributes]::ReadOnly)
    ([IO.DirectoryInfo]$roDir).Attributes = ([IO.DirectoryInfo]$roDir).Attributes -bor [IO.FileAttributes]::ReadOnly
    $acl = Get-Acl $deniedDir
    $denyRule = [Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.WindowsIdentity]::GetCurrent().Name, 'ListDirectory', 'Deny')
    $acl.AddAccessRule($denyRule)
    Set-Acl $deniedDir $acl
    $resDir = [IO.Directory]::CreateDirectory((Join-Path $guardRoot $now.ToString('yyyy-MM-dd'))).FullName
    $resLocked = Join-Path $resDir 'player-01.jsonl'
    $resRo = Join-Path $resDir 'player-02.jsonl'
    [IO.File]::WriteAllBytes($resLocked, [byte[]]::new(600000))
    [IO.File]::WriteAllBytes($resRo, [byte[]]::new(600000))
    [IO.File]::SetAttributes($resRo, [IO.FileAttributes]::ReadOnly)
    $resHandle = [IO.File]::Open($resLocked, 'Open', 'Read', 'None')
    try {
        [ValheimQoL.StoreProbe]::GuardFaults($guardRoot, $lockedExp, $roExp, $deniedDir, $roDir)
    } finally {
        $resHandle.Dispose()
        $acl.RemoveAccessRule($denyRule) | Out-Null
        Set-Acl $deniedDir $acl
        ([IO.DirectoryInfo]$roDir).Attributes = [IO.FileAttributes]::Directory
        foreach ($f in $roExp, $resRo) { if (Test-Path $f) { [IO.File]::SetAttributes($f, [IO.FileAttributes]::Normal) } }
    }
}

function New-LogStoreCase([string]$root, [string]$name, [DateTime]$now) {
    $case = Join-Path $root $name
    $days = foreach ($age in 0,1) {
        [IO.Directory]::CreateDirectory((Join-Path $case $now.AddDays(-$age).ToString('yyyy-MM-dd'))).FullName
    }
    return @{ Root=$case; Today=$days[0]; Yesterday=$days[1] }
}

function Assert-DaySummary([string]$dir, [int]$records) {
    $latest = Get-Content "$dir\summary.json" -Raw | ConvertFrom-Json
    $own = Get-Content "$dir\summary.$($latest.session).json" -Raw | ConvertFrom-Json
    $rows = @(Get-Content "$dir\local.jsonl" | ConvertFrom-Json)
    if ($rows.Count -ne $records -or $latest.records -ne $records -or $own.records -ne $records -or
        $latest.events.CartSent -ne $records) { throw "Wrong UTC date or restarted totals in $dir" }
    if (@($rows | Where-Object { $_.age -ne 7 -or $_.seq -ne 9 }).Count) { throw 'Missing age or sequence' }
}

function Test-LogStoreMidnight([string]$root, [DateTime]$now) {
    $case = New-LogStoreCase $root 'midnight' $now
    [ValheimQoL.StoreProbe]::AcrossMidnight($case.Root, $now.Date.Ticks - 1, $now.Date.Ticks)
    Assert-DaySummary $case.Yesterday 2
    Assert-DaySummary $case.Today 4
}

function Test-LogStoreRestart([string]$root, [DateTime]$now) {
    $case = New-LogStoreCase $root 'restart' $now
    # Simulate a crash halfway through a row.
    [IO.File]::WriteAllText("$($case.Today)\server.jsonl", '{"utc":"2027-')
    foreach ($run in 1..2) { [ValheimQoL.StoreProbe]::Emit($case.Root, 1) }
    $lines = @(Get-Content "$($case.Today)\server.jsonl")
    if ($lines.Count -ne 3 -or $lines[0] -ne '{"utc":"2027-') { throw 'Partial row merged or blank line added' }
    $sessions = @($lines[1..2] | ConvertFrom-Json | ForEach-Object session)
    foreach ($session in $sessions) {
        $own = Get-Content "$($case.Today)\summary.$session.json" -Raw | ConvertFrom-Json
        if ($own.session -ne $session -or $own.records -ne 3) { throw 'Restart replaced an earlier session summary' }
    }
    $latest = Get-Content "$($case.Today)\summary.json" -Raw | ConvertFrom-Json
    if ($latest.session -ne $sessions[1] -or $latest.evicted -ne 0) { throw 'Latest summary' }
}

function Test-LogStoreEviction([string]$root, [DateTime]$now) {
    $case = New-LogStoreCase $root 'eviction' $now
    $old = "$($case.Yesterday)\server.jsonl"
    $live = "$($case.Today)\player-05.jsonl"
    $rotated = "$($case.Today)\player-05.123456789012345678.jsonl"
    [IO.File]::WriteAllBytes($live, [byte[]]::new(520KB))
    [IO.File]::WriteAllBytes($rotated, [byte[]]::new(520KB))
    [IO.File]::WriteAllBytes($old, [byte[]]::new(100KB))
    # Make the live stream look oldest by write time.
    [IO.File]::SetLastWriteTimeUtc($live, $now.AddDays(-2))
    $evicted = [ValheimQoL.StoreProbe]::Evicted($case.Root)
    if ($evicted -ne 2 -or (Test-Path $old) -or (Test-Path $rotated) -or !(Test-Path $live)) { throw 'Eviction order' }
    $summary = Get-Content "$($case.Today)\summary.json" -Raw | ConvertFrom-Json
    if ($summary.evicted -ne 2 -or $summary.dropped) { throw 'Eviction accounting' }
}

$root = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N')))).FullName
try {
    $now = [DateTime]::UtcNow
    $today = Join-Path $root $now.ToString('yyyy-MM-dd')
    $dirs = Test-LogStoreRetentionAndSummary $root $now $today
    Test-LogStoreRotationAndOverflow $root $today
    Test-LogStoreLockedFiles $root $today $dirs.Old $dirs.Foreign
    Test-LogStoreGuardFaults $root $now
    Test-LogStoreMidnight $root $now
    Test-LogStoreRestart $root $now
    Test-LogStoreEviction $root $now
    [ValheimQoL.StoreProbe]::WriteResults((Join-Path $root 'results'))
    [ValheimQoL.StoreProbe]::LateRecords((Join-Path $root 'late'), $now)
    [ValheimQoL.StoreProbe]::StalledDrain((Join-Path $root 'stalled'))
    'Diagnostic storage tests passed.'
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
