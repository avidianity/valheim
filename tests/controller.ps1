$ErrorActionPreference='Stop'
. "$PSScriptRoot\loader.ps1"

function Get-Cell([int]$index) {
    [Vector2i]::new(($index % 8),($index -shr 3))
}

function Test-BackpackSelection($backpack) {
    $count=0
    foreach ($column in 0..8) {
        foreach ($savedRow in 0..5) {
            $pos=$backpack.Invoke($null,@([Vector2i]::new($column,$savedRow)))
            if ($pos.x -ne @(0,1,2,3,4,5,6,7,7)[$column] -or $pos.y -ne @(0,1,2,3,3,3)[$savedRow]) {
                throw "Chest return at column $column with saved row $savedRow"
            }
            $count++
        }
    }
    return $count
}

function Set-RecoveryBag($bag, $itemType, [int]$mask) {
    $bag.GetAllItems().Clear()
    foreach ($y in 0..3) {
        if ($mask -band (1 -shl $y)) {
            $item=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($itemType)
            $item.m_gridPos=Get-Cell (44+$y)
            $bag.GetAllItems().Add($item)
        }
    }
}

function Test-EmptyRecoveryFocus($move, $bag, $rows, [int]$y, $origin) {
    $actual=$move.Invoke($null,@($bag,$origin,0,0))
    if ($actual.x+8*$actual.y -ne $rows[$y][10]) { throw 'Focus stayed on empty recovery cell' }
    $actual=$move.Invoke($null,@($bag,$origin,-1,0))
    if ($actual.x+8*$actual.y -ne $rows[$y][10]) { throw 'Left skipped a column after recovery' }
    return 2
}

function Test-CellDirections($move, $bag, $rows, [int]$mask, [int]$y, [int]$x, $origin) {
    $count=0
    foreach ($delta in @(@(1,0),@(-1,0),@(0,1),@(0,-1))) {
        $nx=$x+$delta[0]
        $ny=$y+$delta[1]
        $expected=$rows[$y][$x]
        $inBounds=$nx -ge 0 -and $nx -lt 12 -and $ny -ge 0 -and $ny -lt 4
        if ($inBounds -and ($nx -lt 11 -or ($mask -band (1 -shl $ny)))) {
            $expected=$rows[$ny][$nx]
        }
        $actual=$move.Invoke($null,@($bag,$origin,$delta[0],$delta[1]))
        if ($actual.x+8*$actual.y -ne $expected) {
            throw "Incorrect move from ($x,$y) by ($delta) with recovery mask $mask expected $expected actual $($actual.x),$($actual.y) origin $($origin.x),$($origin.y)"
        }
        $count++
    }
    return $count
}

function Test-ControllerMask($move, $bag, $itemType, $rows, [int]$mask) {
    Set-RecoveryBag $bag $itemType $mask
    $count=0
    foreach ($y in 0..3) {
        foreach ($x in 0..11) {
            $origin=Get-Cell $rows[$y][$x]
            if ($x -eq 11 -and !($mask -band (1 -shl $y))) {
                $count += Test-EmptyRecoveryFocus $move $bag $rows $y $origin
            } else {
                $count += Test-CellDirections $move $bag $rows $mask $y $x $origin
            }
        }
    }
    return $count
}

function Test-ControllerRewrite([string]$GameDir, $move) {
    # Exercise the actual Harmony rewrite without installing hooks or launching Unity.
    $null=Import-TestAssembly "$GameDir\BepInEx\core\MonoMod.RuntimeDetour.dll"
    $read=[HarmonyLib.PatchProcessor].GetMethods() | Where-Object {
        $_.Name -eq 'GetOriginalInstructions' -and $_.GetParameters()[1].ParameterType.IsByRef
    }
    $target=[InventoryGrid].GetMethod('UpdateGamepad',[Reflection.BindingFlags]'NonPublic,Instance')
    $parameters=@($target,$null)
    $original=$read.Invoke($null,$parameters)
    $rewrite=$move.DeclaringType.GetMethod('Directions',[Reflection.BindingFlags]'NonPublic,Static')
    $patched=$rewrite.Invoke($null,@($original,$parameters[1]))
    $hooks=@($patched | Where-Object { $_.operand.Name -eq 'Navigate' })
    if ($hooks.Count -ne 1) { throw 'Controller movement hook missing or ambiguous' }
    return $parameters[1]
}

function New-PlacementProbe($generator) {
    $original=[Collections.Generic.List[HarmonyLib.CodeInstruction]]::new()
    $errors=[Reflection.Emit.Label[]]@(1..14 | ForEach-Object { $generator.DefineLabel() })
    $success=$generator.DefineLabel()
    $original.Add([HarmonyLib.CodeInstruction]::new([Reflection.Emit.OpCodes]::Switch,$errors))
    $original.Add([HarmonyLib.CodeInstruction]::new([Reflection.Emit.OpCodes]::Br,$success))
    foreach ($label in $errors) {
        $arm=[HarmonyLib.CodeInstruction]::new([Reflection.Emit.OpCodes]::Ldc_I4_0)
        $arm.labels.Add($label)
        $original.Add($arm)
        $original.Add([HarmonyLib.CodeInstruction]::new([Reflection.Emit.OpCodes]::Ret))
    }
    $arm=[HarmonyLib.CodeInstruction]::new([Reflection.Emit.OpCodes]::Ldstr,'Placed ')
    $arm.labels.Add($success)
    $original.Add($arm)
    return ,$original
}

function Test-PlacementGate($move, $generator) {
    # Validate the chest check on the valid branch only, after ghost refresh.
    # Windows .NET Framework cannot load Player's default interface methods.
    # check.ps1 verifies the actual switch layout for both game assemblies.
    $original=New-PlacementProbe $generator
    $builder=$move.DeclaringType.Assembly.GetType('ValheimQoL.BuildFromChests',$true)
    $gate=$builder.GetMethod('GatePlacement',[Reflection.BindingFlags]'NonPublic,Static')
    $patched=$gate.Invoke($null,@(,$original))
    $branch=@($patched | Where-Object { $_.opcode.Name -eq 'switch' })
    $index=$patched.IndexOf($branch[0])
    $valid=$patched[$index+4]
    if ($branch.Count -ne 1 -or $patched[$index+3].operand.Name -ne 'AuthorizeBuild' -or
        $valid.opcode.Name -ne 'brtrue' -or $patched[$index+5].opcode.Name -ne 'ldc.i4.0' -or
        $patched[$index+6].opcode.Name -ne 'ret') { throw 'Incorrect placement gate' }
    Assert-PlacementBranches $patched $branch[0] $index $valid
}

function Assert-PlacementBranches($patched, $switchOp, [int]$index, $valid) {
    $place=@($patched | Where-Object { $_.operand -is [string] -and $_.operand -ceq 'Placed ' })
    if (!$place[0].labels.Contains($valid.operand)) { throw 'Successful build bypasses vanilla placement' }
    foreach ($label in $switchOp.operand) {
        $errorArm=@($patched | Where-Object { $_.labels.Contains($label) })
        if ($errorArm.Count -ne 1 -or $patched.IndexOf($errorArm[0]) -le $index+6) {
            throw 'Invalid position can request chest ownership'
        }
    }
}

$game=Get-ValheimDir
$a=Import-ValheimTestCore $game @('netstandard','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.PhysicsModule','assembly_utils','assembly_guiutils','SoftReferenceableAssets','Splatform','assembly_valheim')
$mod=Import-TestAssembly "$PSScriptRoot\..\artifacts\ValheimQoL.dll"
$move=$mod.GetType('ValheimQoL.SlotUI',$true).GetMethod('Move',[Reflection.BindingFlags]'NonPublic,Static')
$bag=[Inventory]::new('Bag',$null,8,6)
$itemType=$a.GetType('ItemDrop+ItemData',$true)

# Expected storage indices in visual order, including optional recovery cells.
$rows=@(
    ,@(0,1,2,3,4,5,6,7,32,33,34,44)
    ,@(8,9,10,11,12,13,14,15,35,36,37,45)
    ,@(16,17,18,19,20,21,22,23,38,39,40,46)
    ,@(24,25,26,27,28,29,30,31,41,42,43,47)
)
$backpack=$move.DeclaringType.GetMethod('BackpackSelection',[Reflection.BindingFlags]'NonPublic,Static')
$checks=Test-BackpackSelection $backpack
foreach ($mask in 0..15) { $checks += Test-ControllerMask $move $bag $itemType $rows $mask }
"Passed $checks controller movement assertions."
$generator=Test-ControllerRewrite $game $move
"Verified controller rewrite against installed game."
Test-PlacementGate $move $generator
'Verified placement branches bypass chest requests on all vanilla errors.'
