# Read one client or server JSONL stream, including any rotated segments.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Directory,
    [ValidatePattern('^(server|local|player-[0-9]+)$')][string]$Stream='server',
    [string]$Session
)
$ErrorActionPreference='Stop'
$files=@(Get-ChildItem -LiteralPath $Directory -File -Filter "$Stream.*jsonl" |
    Where-Object { $_.Name -match "^$Stream(\.[0-9]+)?\.jsonl$" } |
    Sort-Object @{Expression={$_.Name -eq "$Stream.jsonl"}}, Name)
if (!$files.Count) { throw "No $Stream logs in $Directory" }

# Do not load a day's worth of records into memory. A frame summary begins
# each window and its network counters close it, even across a file rotation.
$window=$null
foreach ($file in $files) {
    Get-Content -LiteralPath $file.FullName | ForEach-Object {
        if ($_ -notmatch '"event"\s*:\s*"(FrameWindow|FixedWindow|PhysicsWindow|ScriptWindow|FixedTailWindow|ClientFps|RuntimeMemory|RuntimeNetwork|RuntimeWorld|SessionEnd)"') {return}
        try { $r=ConvertFrom-Json -InputObject $_ } catch { Write-Warning "Skipping incomplete record in $($file.Name)";return }
        if ($Session -and $Session -ne $r.session) {return}
        if ($r.event -eq 'FrameWindow') {
            $window=[pscustomobject][ordered]@{
                Utc=$r.utc; Session=$r.session; Peer=$r.peer; Version=$r.version
                Frames=$r.d; MeanFrameMs=$r.a/1000; P99FrameMs=$r.b/1000; MaxFrameMs=$r.c/1000
                FPS=$null; Low1PctFPS=$null; P99FixedMs=$null; P99ScriptsMs=$null
                P99FixedTailMs=$null; P99PhysicsMs=$null
                ManagedMiB=$null; UnityUsedMiB=$null; UnityReservedMiB=$null; Collections=$null
                Characters=$null; Instances=$null; ZDOs=$null; Zones=$null
                PingMs=$null; OutBytesSec=$null; InBytesSec=$null; Peers=$null
            }
        }
        if (!$window -or $window.Session -ne $r.session -or $window.Peer -ne $r.peer) {return}
        switch ($r.event) {
            ClientFps { $window.FPS=$r.a/10; $window.Low1PctFPS=$r.b/10 }
            FixedWindow { $window.P99FixedMs=$r.b/1000 }
            ScriptWindow { $window.P99ScriptsMs=$r.b/1000 }
            FixedTailWindow { $window.P99FixedTailMs=$r.b/1000 }
            PhysicsWindow { $window.P99PhysicsMs=$r.b/1000 }
            RuntimeMemory {
                $window.ManagedMiB=$r.a/1024; $window.UnityUsedMiB=$r.b/1024
                $window.UnityReservedMiB=$r.c/1024; $window.Collections=$r.d
            }
            RuntimeWorld {
                $window.Characters=$r.a; $window.Instances=$r.b; $window.ZDOs=$r.c; $window.Zones=$r.d
            }
            RuntimeNetwork {
                $window.PingMs=$r.a; $window.OutBytesSec=$r.b
                $window.InBytesSec=$r.c; $window.Peers=$r.d
                $window
                $window=$null
            }
            SessionEnd {
                if ($window) { $window }
                $window=$null
            }
        }
    }
}
