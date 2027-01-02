# Exercise two independent builders without launching Unity.
param([string]$PluginPath = "$PSScriptRoot\..\artifacts\ValheimQoL.dll", [switch]$TemporaryInventories)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\loader.ps1"

function Assert-CallOrder($type, $method, $first, $second) {
    $body = ($module.GetType("ValheimQoL.$type").Methods | Where-Object Name -eq $method).Body
    $calls = @($body.Instructions | Where-Object { $_.OpCode.Name -in 'call','callvirt' } |
        ForEach-Object { $_.Operand.Name })
    if ($calls.IndexOf($first) -lt 0 -or $calls.IndexOf($first) -ge $calls.IndexOf($second)) {
        throw "Expected $first before $second in $method"
    }
}

function Convert-ValheimAssemblyForTempInventories([string]$GameDir, [byte[]]$Bytes) {
    # Temporary inventories return immediately in Changed. Avoid JIT loading
    # Unity's default interface methods on Windows .NET Framework.
    $copy = [Mono.Cecil.AssemblyDefinition]::ReadAssembly([IO.MemoryStream]::new($Bytes))
    $buffer = [IO.MemoryStream]::new()
    try {
        $copy.MainModule.AssemblyResolver.AddSearchDirectory("$GameDir\valheim_Data\Managed")
        $changed = $copy.MainModule.GetType('Inventory').Methods | Where-Object Name -eq Changed
        $changed.Body.Instructions.Clear()
        $changed.Body.GetILProcessor().Emit([Mono.Cecil.Cil.OpCodes]::Ret)
        # Stub only the local-player inventory lookup used for achievement
        # notifications, leaving the slot/stack mutations intact.
        $slot = $copy.MainModule.GetType('Inventory').Methods | Where-Object {
            $_.Name -eq 'AddItem' -and $_.Parameters.Count -eq 5
        }
        $replacements = @{
            'Player Player::m_localPlayer' = [Mono.Cecil.Cil.OpCodes]::Ldnull
            'System.Boolean Player::m_localPlayerExists' = [Mono.Cecil.Cil.OpCodes]::Ldc_I4_0
            'Inventory Humanoid::GetInventory()' = [Mono.Cecil.Cil.OpCodes]::Nop
            'System.Void ZLog::Log(System.Object)' = [Mono.Cecil.Cil.OpCodes]::Pop
        }
        foreach ($op in $slot.Body.Instructions) {
            if ($op.Operand -and $op.Operand.FullName -and $replacements.ContainsKey($op.Operand.FullName)) {
                $op.OpCode = $replacements[$op.Operand.FullName]
                $op.Operand = $null
            }
        }
        $copy.Write($buffer)
        return ,$buffer.ToArray()
    } finally {
        $buffer.Dispose()
        $copy.Dispose()
    }
}

function Import-ContentionAssemblies([string]$GameDir, [bool]$UseTemporaryInventories) {
    foreach ($dll in 'netstandard','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.PhysicsModule','SoftReferenceableAssets','Splatform','assembly_guiutils','assembly_utils','assembly_valheim') {
        $bytes = [IO.File]::ReadAllBytes("$GameDir\valheim_Data\Managed\$dll.dll")
        if ($UseTemporaryInventories -and $dll -eq 'assembly_valheim') {
            $bytes = Convert-ValheimAssemblyForTempInventories $GameDir $bytes
        }
        [void][Reflection.Assembly]::Load($bytes)
    }
}

function Get-NextOwner($keep, $builder, $source, [long]$owner, [long]$sender, [single]$now) {
    if ($keep.Invoke($builder, @($source, $owner, $sender, $now))) { return $owner }
    return $sender
}

function Test-BuildContentionPair($intent, $flags, $wood, $stone, $other, [long]$a) {
    $begin = $intent.GetMethod('Begin', $flags)
    $include = $intent.GetMethod('Include', $flags)
    $keep = $intent.GetMethod('Keep', $flags)
    $clear = $intent.GetMethod('Clear', $flags)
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
    $w = Get-NextOwner $keep $builders[$a] $wood $a $b 10.1
    $s = Get-NextOwner $keep $builders[$b] $stone $b $a 10.1
    if ($w -ne $winner -or $s -ne $winner) { throw 'Split ownership did not converge' }
    $builder = $builders[$winner]
    if ((Get-NextOwner $keep $builder $other $winner $loser 10.5) -ne $loser) { throw 'Unrelated chest blocked' }
    foreach ($source in $wood, $stone) {
        if ((Get-NextOwner $keep $builder $source $winner $loser 11) -ne $winner) { throw 'Retry swapped ownership' }
        if ((Get-NextOwner $keep $builder $source $winner $loser 11.5) -ne $loser) { throw 'Intent did not expire' }
    }
    Test-BuildContentionRenewal $begin $include $keep $clear $builder $wood $stone $winner $loser
}

function Test-BuildContentionRenewal($begin, $include, $keep, $clear, $builder, $wood, $stone, [long]$winner, [long]$loser) {
    $begin.Invoke($builder, @([single]12))
    $include.Invoke($builder, @($stone))
    if ((Get-NextOwner $keep $builder $wood $winner $loser 12.1) -ne $loser) { throw 'Old plan retained' }
    if ((Get-NextOwner $keep $builder $stone $winner $loser 12.1) -ne $winner) { throw 'New plan ignored' }
    $clear.Invoke($builder, @())
    if ((Get-NextOwner $keep $builder $stone $winner $loser 12.2) -ne $loser) { throw 'Completed plan retained' }
}

function Add-WoodStack($wood, [int]$amount, [bool]$tagged, [int]$level) {
    $stack=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([ItemDrop+ItemData])
    $stack.m_shared=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([ItemDrop+ItemData+SharedData])
    $stack.m_shared.m_name='Wood'
    $stack.m_stack=$amount
    $stack.m_cheated=$tagged
    $stack.m_worldLevel=$level
    $wood.GetAllItems().Add($stack)
}

function Test-BuildProvenance($payType, $flags, $wood, $inputs) {
    # A later tagged stack must count only if the payment reaches it.
    $bag=[Inventory]::new('Backpack',$null,8,4)
    Add-WoodStack $wood 1 $true -1
    Add-WoodStack $wood 3 $false 0
    Add-WoodStack $wood 4 $true 0
    foreach ($cost in 1,3,4,7) {
        $pay=[Activator]::CreateInstance($payType,$true)
        $payType.GetMethod('Require',$flags).Invoke($pay,@('Wood',$cost))
        if (!$payType.GetMethod('Plan',$flags).Invoke($pay,@($bag,$inputs))) {throw 'Expected enough wood'}
        $tagged=$payType.GetMethod('HasCheatedMaterials',$flags).Invoke($pay,$null)
        if ($tagged -ne ($cost -gt 3)) {throw "Wrong provenance for $cost wood"}
    }
}

function Test-ChestReadiness($mod, $flags) {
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
}

$game = Get-ValheimDir
# Verify the actual placement and grant paths use the priority check in time.
[void](Import-TestAssembly "$game\BepInEx\core\Mono.Cecil.dll")
$module = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($PluginPath).MainModule
Assert-CallOrder BuildFromChests PrepareSources RegisterIntent PrepareChest
Assert-CallOrder BuildChests Grant Keep SetOwner
Import-ContentionAssemblies $game ([bool]$TemporaryInventories)
$mod = Import-TestAssembly $PluginPath
$intent = $mod.GetType('ValheimQoL.BuildIntent', $true)
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
$wood = [Inventory]::new('Wood', $null, 4, 2)
$stone = [Inventory]::new('Stone', $null, 4, 2)
$other = [Inventory]::new('Other', $null, 4, 2)
foreach ($a in -17L, 42L) { Test-BuildContentionPair $intent $flags $wood $stone $other $a }
'Passed simultaneous build ownership tests.'
$payType=$mod.GetType('ValheimQoL.BuildPayment',$true)
$inputs=[Collections.Generic.List[Inventory]]::new()
$inputs.Add($wood)
Test-BuildProvenance $payType $flags $wood $inputs
'Passed mixed-stack building provenance tests.'
Test-ChestReadiness $mod $flags
'Passed stale and partially loaded chest checks.'
