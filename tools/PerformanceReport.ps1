# Read one client or server JSONL stream, including any rotated segments.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Directory,
    [ValidatePattern('^(server|local|player-[0-9]+)$')][string]$Stream='server',
    [string]$Session
)
$ErrorActionPreference='Stop'

$script:WindowEventPattern='"event"\s*:\s*"(FrameWindow|UpdateWindow|LateUpdateWindow|FixedWindow|PhysicsWindow|ScriptWindow|FixedTailWindow|ClientFps|RuntimeMemory|RuntimeGc|RuntimeNetQuality|RuntimeNetwork|RuntimeWorld|SessionEnd)"'
$script:TimingFields=@{
    UpdateWindow='P99UpdateMs'
    LateUpdateWindow='P99LateUpdateMs'
    FixedWindow='P99FixedMs'
    ScriptWindow='P99ScriptsMs'
    FixedTailWindow='P99FixedTailMs'
    PhysicsWindow='P99PhysicsMs'
}

function Get-PerformanceFiles([string]$Path,[string]$Name) {
    $files=@(Get-ChildItem -LiteralPath $Path -File -Filter "$Name.*jsonl" |
        Where-Object { $_.Name -match "^$Name(\.([0-9]+))?\.jsonl$" } |
        Sort-Object @{Expression={$_.Name -eq "$Name.jsonl"}}, @{Expression={
            if ($_.Name -match '\.([0-9]+)\.jsonl$') { [long]$Matches[1] } else { [long]::MaxValue }
        }}, Name)
    if (!$files.Count) { throw "No $Name logs in $Path" }
    $files
}

function Get-OptionalMetric($Value,[double]$Divisor=0) {
    if ($Value -lt 0) { return $null }
    if ($Divisor -gt 0) { return $Value / $Divisor }
    $Value
}

function New-PerformanceWindow($Record) {
    [pscustomobject][ordered]@{
        Utc=$Record.utc; Session=$Record.session; Peer=$Record.peer; Version=$Record.version
        Frames=$Record.d; MeanFrameMs=$Record.a/1000; P99FrameMs=$Record.b/1000; MaxFrameMs=$Record.c/1000
        FPS=$null; Low1PctFPS=$null; P99UpdateMs=$null; P99LateUpdateMs=$null
        P99FixedMs=$null; P99ScriptsMs=$null; P99FixedTailMs=$null; P99PhysicsMs=$null
        ManagedMiB=$null; HeapMiB=$null; UnityUsedMiB=$null; UnityReservedMiB=$null
        Collections=$null; Gen1=$null; Gen2=$null
        Characters=$null; Instances=$null; ZDOs=$null; Zones=$null
        PingMs=$null; LocalQuality=$null; RemoteQuality=$null
        OutBytesSec=$null; InBytesSec=$null; Peers=$null
    }
}

function Set-RuntimeMetric($Window,$Record) {
    switch ($Record.event) {
        ClientFps {
            $Window.FPS=$Record.a/10
            $Window.Low1PctFPS=$Record.b/10
        }
        RuntimeMemory {
            $Window.ManagedMiB=$Record.a/1024
            $Window.UnityUsedMiB=$Record.b/1024
            $Window.UnityReservedMiB=$Record.c/1024
            $Window.Collections=$Record.d
        }
        RuntimeGc {
            if ($null -eq $Window.Collections) { $Window.Collections=$Record.a }
            $Window.Gen1=Get-OptionalMetric $Record.b
            $Window.Gen2=Get-OptionalMetric $Record.c
            $Window.HeapMiB=$Record.d/1024
        }
        RuntimeWorld {
            $Window.Characters=$Record.a
            $Window.Instances=$Record.b
            $Window.ZDOs=Get-OptionalMetric $Record.c
            $Window.Zones=Get-OptionalMetric $Record.d
        }
        RuntimeNetQuality {
            $Window.LocalQuality=Get-OptionalMetric $Record.a 10
            $Window.RemoteQuality=Get-OptionalMetric $Record.b 10
        }
    }
}

function Invoke-PerformanceRecord([hashtable]$State,$Record) {
    if ($Record.event -eq 'FrameWindow') {
        if ($State.Window) { $State.Window }
        $State.Window=New-PerformanceWindow $Record
        return
    }
    $window=$State.Window
    if (!$window -or $window.Session -ne $Record.session -or $window.Peer -ne $Record.peer) { return }
    $timingField=$script:TimingFields[$Record.event]
    if ($timingField) {
        $window.$timingField=$Record.b/1000
        return
    }
    if ($Record.event -eq 'RuntimeNetwork') {
        $window.PingMs=$Record.a
        $window.OutBytesSec=$Record.b
        $window.InBytesSec=$Record.c
        $window.Peers=$Record.d
        $window
        $State.Window=$null
        return
    }
    if ($Record.event -eq 'SessionEnd') {
        $window
        $State.Window=$null
        return
    }
    Set-RuntimeMetric $window $Record
}

function Read-PerformanceLine([string]$Line,[string]$FileName,[string]$SessionFilter,[hashtable]$State) {
    if ($Line -notmatch $script:WindowEventPattern) { return }
    try { $record=ConvertFrom-Json -InputObject $Line } catch { Write-Warning "Skipping incomplete record in $FileName"; return }
    if ($SessionFilter -and $SessionFilter -ne $record.session) { return }
    Invoke-PerformanceRecord $State $record
}

# Do not load a day's worth of records into memory. A frame summary begins
# each window and its network counters close it, even across a file rotation.
$state=@{ Window=$null }
foreach ($file in Get-PerformanceFiles $Directory $Stream) {
    Get-Content -LiteralPath $file.FullName | ForEach-Object {
        Read-PerformanceLine $_ $file.Name $Session $state
    }
}
if ($state.Window) { $state.Window }
