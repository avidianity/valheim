# Exercise two independent builders without launching Unity.
param([string]$PluginPath = "$PSScriptRoot\..\artifacts\ValheimQoL.dll", [switch]$TemporaryInventories)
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
foreach ($dll in 'netstandard','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.PhysicsModule','SoftReferenceableAssets','Splatform','assembly_guiutils','assembly_utils','assembly_valheim') {
    $bytes = [IO.File]::ReadAllBytes("$game\valheim_Data\Managed\$dll.dll")
    if ($TemporaryInventories -and $dll -eq 'assembly_valheim') {
        # Temporary inventories return immediately in Changed. Avoid JIT loading
        # Unity's default interface methods on Windows .NET Framework.
        $copy = [Mono.Cecil.AssemblyDefinition]::ReadAssembly([IO.MemoryStream]::new($bytes))
        $copy.MainModule.AssemblyResolver.AddSearchDirectory("$game\valheim_Data\Managed")
        $changed = $copy.MainModule.GetType('Inventory').Methods | Where-Object Name -eq Changed
        $changed.Body.Instructions.Clear()
        $changed.Body.GetILProcessor().Emit([Mono.Cecil.Cil.OpCodes]::Ret)
        # The offline host has no local Player and cannot load its Unity
        # interfaces. Stub only the local-player inventory lookup used for
        # achievement notifications, leaving the slot/stack mutations intact.
        $slot = $copy.MainModule.GetType('Inventory').Methods | Where-Object {
            $_.Name -eq 'AddItem' -and $_.Parameters.Count -eq 5
        }
        foreach ($op in $slot.Body.Instructions) {
            if ($op.Operand.FullName -eq 'Player Player::m_localPlayer') {
                $op.OpCode=[Mono.Cecil.Cil.OpCodes]::Ldnull
                $op.Operand=$null
            } elseif ($op.Operand.FullName -eq 'System.Boolean Player::m_localPlayerExists') {
                $op.OpCode=[Mono.Cecil.Cil.OpCodes]::Ldc_I4_0
                $op.Operand=$null
            } elseif ($op.Operand.FullName -eq 'Inventory Humanoid::GetInventory()') {
                $op.OpCode=[Mono.Cecil.Cil.OpCodes]::Nop
                $op.Operand=$null
            } elseif ($op.Operand.FullName -eq 'System.Void ZLog::Log(System.Object)') {
                $op.OpCode=[Mono.Cecil.Cil.OpCodes]::Pop
                $op.Operand=$null
            }
        }
        $buffer = [IO.MemoryStream]::new()
        $copy.Write($buffer)
        $bytes = $buffer.ToArray()
        $buffer.Dispose()
        $copy.Dispose()
    }
    [void][Reflection.Assembly]::Load($bytes)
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
# A later tagged stack must count only if the payment reaches it.
$payType=$mod.GetType('ValheimQoL.BuildPayment',$true)
$bag=[Inventory]::new('Backpack',$null,8,4)
$inputs=[Collections.Generic.List[Inventory]]::new()
$inputs.Add($wood)
function Add-WoodStack([int]$amount,[bool]$tagged,[int]$level) {
    $stack=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([ItemDrop+ItemData])
    $stack.m_shared=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([ItemDrop+ItemData+SharedData])
    $stack.m_shared.m_name='Wood'
    $stack.m_stack=$amount
    $stack.m_cheated=$tagged
    $stack.m_worldLevel=$level
    $wood.GetAllItems().Add($stack)
}
Add-WoodStack 1 $true -1
Add-WoodStack 3 $false 0
Add-WoodStack 4 $true 0
foreach ($cost in 1,3,4,7) {
    $pay=[Activator]::CreateInstance($payType,$true)
    $payType.GetMethod('Require',$flags).Invoke($pay,@('Wood',$cost))
    if (!$payType.GetMethod('Plan',$flags).Invoke($pay,@($bag,$inputs))) {throw 'Expected enough wood'}
    $tagged=$payType.GetMethod('HasCheatedMaterials',$flags).Invoke($pay,$null)
    if ($tagged -ne ($cost -gt 3)) {throw "Wrong provenance for $cost wood"}
}
'Passed mixed-stack building provenance tests.'
# A failed load may already have stamped the newest revision. Its inventory
# cannot be charged until the game has finished deserializing and saving works.
$container=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([Container])
$loaded=$mod.GetType('ValheimQoL.ChestState',$true).GetMethod('Current',[Reflection.BindingFlags]'NonPublic,Static')
[Container].GetField('m_lastRevision',$flags).SetValue($container,[uint32]9)
foreach ($loading in $true,$false) {
    [Container].GetField('m_loading',$flags).SetValue($container,$loading)
    foreach ($revision in 8,9,10) {
        $ok=$loaded.Invoke($null,@($container,[uint32]$revision))
        if ($ok -ne (!$loading -and $revision -eq 9)) {throw "Incorrect chest readiness at $revision loading $loading"}
    }
}
'Passed stale and partially loaded chest checks.'
