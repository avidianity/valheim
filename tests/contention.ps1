# Exercise two independent builders without launching Unity.
param([string]$PluginPath = "$PSScriptRoot\..\artifacts\ValheimQoL.dll")
$ErrorActionPreference = 'Stop'
$game = $env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
# Verify the actual placement and grant paths use the priority check in time.
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\BepInEx\core\Mono.Cecil.dll"))
$module = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($PluginPath).MainModule
function Assert-CallOrder($type, $method, $first, $second) {
    $body = ($module.GetType("ValheimQoL.$type").Methods | Where-Object Name -eq $method).Body
    $calls = @($body.Instructions | Where-Object { $_.OpCode.Name -in 'call','callvirt' } |
        ForEach-Object { $_.Operand.Name })
    if ($calls.IndexOf($first) -lt 0 -or $calls.IndexOf($first) -ge $calls.IndexOf($second)) {
        throw "Expected $first before $second in $method"
    }
}
Assert-CallOrder BuildFromChests PrepareSources RegisterIntent PrepareChest
Assert-CallOrder BuildChests Grant Keep SetOwner
foreach ($dll in 'netstandard','UnityEngine.CoreModule','UnityEngine','assembly_utils','assembly_valheim') {
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\valheim_Data\Managed\$dll.dll"))
}
$mod = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($PluginPath))
$intent = $mod.GetType('ValheimQoL.BuildIntent', $true)
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
$begin = $intent.GetMethod('Begin', $flags)
$include = $intent.GetMethod('Include', $flags)
$keep = $intent.GetMethod('Keep', $flags)
$clear = $intent.GetMethod('Clear', $flags)
$wood = [Inventory]::new('Wood', $null, 4, 2)
$stone = [Inventory]::new('Stone', $null, 4, 2)
$other = [Inventory]::new('Other', $null, 4, 2)

function Get-NextOwner($builder, $source, [long]$owner, [long]$sender, [single]$now) {
    if ($keep.Invoke($builder, @($source, $owner, $sender, $now))) { return $owner }
    return $sender
}

foreach ($a in -17L, 42L) {
    $b = 25L
    $winner = [Math]::Min($a, $b)
    $loser = [Math]::Max($a, $b)
    $builders = @{}
    foreach ($id in $a, $b) {
        $builder = [Activator]::CreateInstance($intent, $true)
        $builders[$id] = $builder
        $begin.Invoke($builder, @([single]10))
        $include.Invoke($builder, @($wood))
        $include.Invoke($builder, @($stone))
    }
    # Each builder requests the chest held by the other.
    $w = Get-NextOwner $builders[$a] $wood $a $b 10.1
    $s = Get-NextOwner $builders[$b] $stone $b $a 10.1
    if ($w -ne $winner -or $s -ne $winner) { throw 'Split ownership did not converge' }
    $builder = $builders[$winner]
    if ((Get-NextOwner $builder $other $winner $loser 10.5) -ne $loser) { throw 'Unrelated chest blocked' }
    foreach ($source in $wood, $stone) {
        if ((Get-NextOwner $builder $source $winner $loser 11) -ne $winner) { throw 'Retry swapped ownership' }
    }
    foreach ($source in $wood, $stone) {
        if ((Get-NextOwner $builder $source $winner $loser 11.5) -ne $loser) { throw 'Intent did not expire' }
    }
    $begin.Invoke($builder, @([single]12))
    $include.Invoke($builder, @($stone))
    if ((Get-NextOwner $builder $wood $winner $loser 12.1) -ne $loser) { throw 'Old plan retained' }
    if ((Get-NextOwner $builder $stone $winner $loser 12.1) -ne $winner) { throw 'New plan ignored' }
    $clear.Invoke($builder, @())
    if ((Get-NextOwner $builder $stone $winner $loser 12.2) -ne $loser) { throw 'Completed plan retained' }
}
'Passed simultaneous build ownership tests.'
