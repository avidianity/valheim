# Exercise the compiled facade and asynchronous writer without calling Unity startup.
param([string]$AssemblyPath = "$PSScriptRoot\..\artifacts\ValheimQoL.dll")
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\loader.ps1"

function Import-DiagnosticsMod([string]$Path) {
    # Windows .NET Framework resolves Queue<T> from System rather than Mono's mscorlib.
    # Retarget that reference in memory, preserving all compiled method bodies.
    $assembly = Read-RetargetedPlugin (Resolve-Path $Path).Path
    $stream = [IO.MemoryStream]::new()
    try {
        $assembly.Write($stream)
        return [Reflection.Assembly]::Load($stream.ToArray())
    } finally {
        $assembly.Dispose()
        $stream.Dispose()
    }
}

function Invoke-Diagnostic([string]$method) {
    $diag.GetMethod($method, $static).Invoke($null, $args)
}
function Set-Detail([string]$name) {
    $field = $diag.GetField('level', $static)
    $field.SetValue($null, [Enum]::Parse($field.FieldType, $name))
}
function Write-Probe([string]$name, [int]$value = 0) {
    Invoke-Diagnostic Event ([Enum]::Parse($events, $name)) $value 0 0 0
}
function Assert-Probe([bool]$ok, [string]$reason) {
    if (!$ok) { throw $reason }
}

function Invoke-DiagnosticsWorkload {
    $count = [Enum]::Parse($events, 'SlotGearMoved')
    $timer = [Enum]::Parse($events, 'SlotTiming')
    Write-Probe InventoryFailure 99
    Assert-Probe ((Invoke-Diagnostic StartTimer) -eq 0) 'Timers active before startup'
    Set-Detail Error
    Write-Probe InventoryFailure 1
    Write-Probe SlotBackup 99
    Set-Detail Warning
    Write-Probe SlotBackup 2
    Write-Probe SlotRestore 99
    Assert-Probe ((Invoke-Diagnostic StartTimer) -eq 0) 'Timers active below Info'
    Set-Detail Info
    Write-Probe SlotRestore 3
    Write-Probe SlotControllerMove 99
    Write-Probe Unknown 99
    Assert-Probe (!(Invoke-Diagnostic Allows ([Enum]::ToObject($events, 99999)))) 'Unknown event accepted'
    Set-Detail Debug
    Write-Probe SlotControllerMove 4
    Invoke-DiagnosticsBurstAndMetrics $count $timer
}

function Invoke-DiagnosticsBurstAndMetrics($count, $timer) {
    # Fix the end of the burst window so slow CI machines exercise the same cap.
    $window = $diag.GetField('window', $static)
    $window.SetValue($null, [long]::MaxValue)
    foreach ($n in 1..11) { Write-Probe SlotSave $n }
    Invoke-Diagnostic Count $count 900
    Invoke-Diagnostic ResetMetrics
    foreach ($n in 1..12) { Write-Probe SlotSave $n }
    Write-Probe GraveFit 1
    $window.SetValue($null, [long]0)
    Write-Probe SlotSave 13
    Invoke-Diagnostic Count $count 2
    Invoke-Diagnostic Count $count (-1)
    Invoke-Diagnostic Count $count 0
    Invoke-Diagnostic Tick ([single]1)
    Invoke-Diagnostic Tick ([single]60)
    Invoke-Diagnostic Count $count 5
    Invoke-Diagnostic Elapsed $timer ([long]0)
    foreach ($i in 1..2) {
        $start = Invoke-Diagnostic StartTimer
        Invoke-Diagnostic Elapsed $timer ([long]($start - [Diagnostics.Stopwatch]::Frequency / 100))
    }
    Invoke-Diagnostic Tick ([single]61)
    Invoke-Diagnostic FlushMetrics
    Invoke-DiagnosticsTallies
    Invoke-Diagnostic Count $count ([int]::MaxValue)
    Invoke-Diagnostic Count $count 1
    # A locally disabled collector must never write an incoming player record.
    $recordType = $mod.GetType('ValheimQoL.DiagRecord', $true)
    $sample = $recordType.GetConstructors($instance)[0].Invoke(@($count, 99, 0, 0, 0, 1))
    Assert-Probe (!(Invoke-Diagnostic Remote 1 $sample)) 'Disabled collector claimed a write'
    Invoke-Diagnostic Stop
    Write-Probe InventoryFailure 99
    Assert-Probe (!(Invoke-Diagnostic get_Enabled)) 'Stop left diagnostics active'
}

function Invoke-DiagnosticsTallies {
    $hit = [Enum]::Parse($events, 'ResourceHit')
    $shot = [Enum]::Parse($events, 'BowShot')
    Invoke-Diagnostic Tally $hit 0 50
    Invoke-Diagnostic ResetMetrics
    foreach ($bucket in 0..3) { Invoke-Diagnostic Tally $hit $bucket ($bucket + 1) }
    foreach ($bucket in -1,4) { Invoke-Diagnostic Tally $hit $bucket 1 }
    foreach ($amount in 0,-5) { Invoke-Diagnostic Tally $hit 1 $amount }
    Invoke-Diagnostic Tally ([Enum]::Parse($events, 'Unknown')) 0 1
    Invoke-Diagnostic FlushMetrics
    Invoke-Diagnostic FlushMetrics
    Invoke-Diagnostic Tally $shot 2 ([int]::MaxValue)
    Invoke-Diagnostic Tally $shot 2 1
    Invoke-Diagnostic Tally $shot 3 7
}

function Assert-DiagnosticsTallyRows($rows) {
    $hits = @($rows | Where-Object event -eq ResourceHit)
    Assert-Probe ($hits.Count -eq 1 -and $hits[0].count -eq 10 -and
        ($hits[0].a,$hits[0].b,$hits[0].c,$hits[0].d -join ',') -eq '1,2,3,4') 'Tally buckets, reset, guard or drain'
    $shots = @($rows | Where-Object event -eq BowShot)
    Assert-Probe ($shots.Count -eq 1 -and $shots[0].c -eq [int]::MaxValue -and $shots[0].d -eq 7 -and
        $shots[0].count -eq [int]::MaxValue) 'Tally saturation'
}

function Assert-DiagnosticRowSchema($rows) {
    foreach ($row in $rows) {
        $keys = ($row.PSObject.Properties.Name | Sort-Object) -join ','
        Assert-Probe ($keys -eq 'a,age,b,c,count,d,event,level,peer,seq,session,utc,version') 'Unexpected diagnostic fields'
        Assert-Probe ($row.peer -eq -1 -and $row.session -match '^[a-f0-9]{32}$' -and
            [Enum]::IsDefined($events, $row.event)) 'Unexpected identity or event'
        foreach ($field in 'a','b','c','d','count','age','seq') {
            Assert-Probe ($row.$field -is [int] -or $row.$field -is [long]) 'Non-numeric event payload'
        }
    }
}

function Assert-DiagnosticsOutput([string]$root) {
    $files = @(Get-ChildItem -LiteralPath $root -Recurse -Filter '*.jsonl')
    Assert-Probe ($files.Count -gt 0 -and !($files | Where-Object Name -ne 'local.jsonl')) 'Unexpected peer log'
    $rows = @($files | Get-Content | ConvertFrom-Json)
    Assert-DiagnosticRowSchema $rows
    Assert-Probe (!($rows | Where-Object a -eq 99)) 'Filtered event leaked'
    Assert-Probe (($rows[0..3].level -join ',') -eq 'error,warn,info,debug') 'Severity mapping'
    $saved = @($rows | Where-Object event -eq SlotSave)
    Assert-Probe ($saved.Count -eq 17 -and $saved[-1].a -eq 13) 'Burst cap, reset or expiry'
    $lost = @($rows | Where-Object event -eq DiagnosticsDropped)
    Assert-Probe ($lost.Count -eq 1 -and $lost[0].a -eq 4) 'Suppression accounting'
    Assert-Probe (@($rows | Where-Object event -eq GraveFit).Count -eq 1) 'Burst crossed event types'
    Assert-DiagnosticsMetricsRows $rows
    Assert-DiagnosticsTallyRows $rows
}

function Assert-DiagnosticsMetricsRows($rows) {
    $counts = @($rows | Where-Object event -eq SlotGearMoved)
    Assert-Probe ($counts.Count -eq 2 -and $counts[0].count -eq 7 -and $counts[1].count -eq [int]::MaxValue) 'Counter aggregation, reset, saturation or drain'
    $times = @($rows | Where-Object event -eq SlotTiming)
    Assert-Probe ($times.Count -eq 1 -and $times[0].count -eq 2 -and $times[0].a -ge 9900 -and
        $times[0].b -ge $times[0].a -and $times[0].c -eq 2) 'Timer average, peak or slow count'
    Assert-Probe (@($rows | Where-Object event -eq SessionHealth).Count -eq 1 -and
        $rows[-1].event -eq 'Shutdown') 'Periodic flush or shutdown'
}

$game = Get-ValheimDir
$null = Import-ValheimTestCore $game @('netstandard','UnityEngine.CoreModule','UnityEngine','Splatform','SoftReferenceableAssets','assembly_utils','assembly_valheim')
$mod = Import-DiagnosticsMod $AssemblyPath
$diag = $mod.GetType('ValheimQoL.Diagnostics', $true)
$events = $mod.GetType('ValheimQoL.DiagEvent', $true)
$storeType = $mod.GetType('ValheimQoL.DiagnosticStore', $true)
$static = [Reflection.BindingFlags]'Static,NonPublic'
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
$root = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N')))).FullName
$writer = $null
try {
    $writer = $storeType.GetConstructors($instance)[0].Invoke(@($root, 14, 1))
    $diag.GetField('store', $static).SetValue($null, $writer)
    $diag.GetField('local', $static).SetValue($null, -1)
    $diag.GetField('interval', $static).SetValue($null, 60)
    Invoke-DiagnosticsWorkload
    Assert-DiagnosticsOutput $root
    'Offline diagnostics facade tests passed.'
} finally {
    if ($writer) { $writer.Dispose() }
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
