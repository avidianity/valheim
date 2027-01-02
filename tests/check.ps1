# Validate Harmony targets using metadata only. Does not launch Unity or install the plugin.
param([string]$DedicatedDir)
$ErrorActionPreference = 'Stop'
$game = $env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\BepInEx\core\Mono.Cecil.dll"))
$managed = if ($DedicatedDir) { Join-Path $DedicatedDir 'valheim_server_Data\Managed' } else { Join-Path $game 'valheim_Data\Managed' }
$gameTypes = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$managed\assembly_valheim.dll").MainModule
$plugin = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$PSScriptRoot\..\artifacts\ValheimQoL.dll").MainModule

function Assert-CraftingCountAnchor($name,$target,$il) {
    $counts = @($il | Where-Object {
        $_.Operand.FullName -eq 'System.Int32 Inventory::CountItems(System.String,System.Int32,System.Boolean)'
    })
    if ($counts.Count -ne 1 -or $counts[0].Previous.OpCode.Name -ne 'ldc.i4.1') {
        throw "Review station material count in $name"
    }
    if ($name -eq 'SetupRequirement') {
        $label = @($il | Where-Object { $_.Operand.FullName -eq 'System.String UITooltip::m_text' })
        if (!$target.IsStatic -or $target.Parameters[0].ParameterType.FullName -ne 'UnityEngine.Transform' -or
            $label.Count -ne 1 -or $label[0].Offset -ge $counts[0].Offset) {throw 'Review ingredient tooltip'}
    }
    if ($name -eq 'GetFirstRequiredItem') {
        $choice = @($il | Where-Object {
            $_.Operand.FullName -eq 'ItemDrop/ItemData Inventory::GetItem(System.String,System.Int32,System.Boolean)'
        })
        if ($choice.Count -ne 1 -or $choice[0].Offset -le $counts[0].Offset) {
            throw 'Review alternative ingredient selection'
        }
    }
}

function Assert-DoCraftingAnchor($il) {
    $single = @($il | Where-Object {
        $_.Operand.FullName -eq 'System.Void Inventory::RemoveItem(System.String,System.Int32,System.Int32,System.Boolean)'
    })
    $normal = @($il | Where-Object {
        $_.Operand.FullName -eq 'System.Void Player::ConsumeResources(Piece/Requirement[],System.Int32,System.Int32,System.Int32)'
    })
    $added = @($il | Where-Object { $_.Operand.Name -eq 'AddItem' })[-1]
    if (!$added -or $single.Count -ne 1 -or $normal.Count -ne 1 -or
        $single[0].Offset -le $added.Offset -or $normal[0].Offset -le $added.Offset -or
        $single[0].Next.Operand.Offset -ne $normal[0].Next.Offset) {
        throw 'Review successful crafting payment paths'
    }
}

function Assert-PlacementAnchor($name,$type,$target,$il,$gameTypes) {
    if ($name -eq 'TryPlacePiece') {
        $arms = @($il | Where-Object { $_.OpCode.Name -eq 'switch' })
        if ($arms.Count -ne 1 -or $arms[0].Next.OpCode.Name -ne 'br' -or
            $arms[0].Next.Operand.Operand -ne 'Placed ' -or
            $arms[0].Previous.OpCode.Name -ne 'sub' -or
            $arms[0].Previous.Previous.OpCode.Name -ne 'ldc.i4.1') {
            throw 'Review placement validation before requesting chest ownership'
        }
        return
    }
    if ($name -eq 'PlacePiece') {
        $hooks = @($il | Where-Object {
            $_.Operand.FullName -eq 'UnityEngine.GameObject UnityEngine.Component::get_gameObject()'
        })
        $spawns = @($il | Where-Object {
            $_.Operand.DeclaringType.FullName -eq 'UnityEngine.Object' -and
            $_.Operand.Name -eq 'Instantiate' -and
            ($_.Operand.ReturnType.FullName -eq 'UnityEngine.GameObject' -or
                ($_.Operand.GenericArguments.Count -eq 1 -and $_.Operand.GenericArguments[0].FullName -eq 'UnityEngine.GameObject'))
        })
        if (!$target.Parameters.Count -or $target.Parameters[0].ParameterType.FullName -ne 'Piece' -or
            $hooks.Count -ne 1 -or $hooks[0].Previous.OpCode.Name -ne 'ldarg.1' -or $spawns.Count -ne 1) {
            throw 'Review planting prefab selection before building for this game version'
        }
        return
    }
    $removeWrites = @($il | Where-Object { $_.OpCode.Name -eq 'stfld' -and $_.Operand.Name -eq 'm_removePressedTime' })
    $rayMask = @($type.Fields | Where-Object { $_.Name -eq 'm_placeRayMask' -and $_.FieldType.FullName -eq 'System.Int32' })
    $removeDebt = @($type.Fields | Where-Object { $_.Name -eq 'm_buildRemoveDebt' -and $_.FieldType.FullName -eq 'System.Int32' })
    $rightItemByName = @($gameTypes.GetType('Humanoid').Methods | Where-Object Name -eq 'GetRightItem')
    $rightItem = @($rightItemByName | Where-Object {
        !$_.IsStatic -and !$_.Parameters.Count -and $_.ReturnType.FullName -eq 'ItemDrop/ItemData'
    })
    $setPicked = @($gameTypes.GetType('Pickable').Methods | Where-Object {
        $_.Name -eq 'SetPicked' -and !$_.IsStatic -and $_.Parameters.Count -eq 1 -and
        $_.Parameters[0].ParameterType.FullName -eq 'System.Boolean' -and $_.ReturnType.FullName -eq 'System.Void'
    })
    $pickedTime = @($gameTypes.GetType('Pickable').Fields | Where-Object {
        $_.Name -eq 'm_pickedTime' -and !$_.IsStatic -and $_.FieldType.FullName -eq 'System.Int64'
    })
    if (!$removeWrites.Count -or $removeWrites[0].Previous.Operand.Name -ne 'get_time' -or
        $rayMask.Count -ne 1 -or $removeDebt.Count -ne 1 -or $rightItemByName.Count -ne 1 -or
        $rightItem.Count -ne 1 -or !$setPicked.Count -or !$pickedTime.Count) {
        throw 'Review mushroom removal input and initial growth timer'
    }
}

function Assert-UiTranspilerAnchor($name,$type,$il) {
    if ($name -eq 'UpdateGui') {
        $resize = @($il | Where-Object {
            $_.Operand.FullName -eq 'System.Void UnityEngine.RectTransform::SetSizeWithCurrentAnchors(UnityEngine.RectTransform/Axis,System.Single)'
        })
        if ($resize.Count -ne 1 -or $resize[0].Previous.Previous.OpCode.Name -ne 'ldc.i4.1') {
            throw 'Review inventory height adjustment'
        }
        return
    }
    $start = @($il | Where-Object { $_.Operand -eq 'JoyDPadLeft' })
    $end = @($il | Where-Object { $_.Operand.FullName -eq 'System.Boolean Vector2i::op_Inequality(Vector2i,Vector2i)' })
    $selected = @($type.Fields | Where-Object { $_.Name -eq 'm_selected' -and !$_.IsStatic -and $_.FieldType.FullName -eq 'Vector2i' })
    $jump = @($type.Fields | Where-Object { $_.Name -eq 'jumpToNextContainer' -and !$_.IsStatic -and $_.FieldType.FullName -eq 'System.Boolean' })
    if ($start.Count -ne 1 -or $end.Count -ne 1 -or $selected.Count -ne 1 -or $jump.Count -ne 1 -or
        $start[0].Previous.OpCode.Name -ne 'stloc.0' -or
        $start[0].Previous.Previous.Operand.Name -ne 'm_selected' -or
        $start[0].Previous.Previous.Previous.OpCode.Name -ne 'ldarg.0' -or
        $end[0].Previous.OpCode.Name -ne 'ldloc.0' -or
        $end[0].Previous.Previous.Operand.Name -ne 'm_selected' -or
        $end[0].Previous.Previous.Previous.OpCode.Name -ne 'ldarg.0' -or
        $end[0].Offset -le $start[0].Offset) { throw 'Review controller selection handling' }
}

function Assert-TranspilerAnchor($type,$name,$target,$gameTypes) {
    $il = $target.Body.Instructions
    switch ($name) {
        { $_ -in 'HaveRequirementItems','SetupRequirement','GetFirstRequiredItem' } { Assert-CraftingCountAnchor $name $target $il }
        'DoCrafting' { Assert-DoCraftingAnchor $il }
        { $_ -in 'TryPlacePiece','PlacePiece','UpdatePlacement' } { Assert-PlacementAnchor $name $type $target $il $gameTypes }
        { $_ -in 'UpdateGui','UpdateGamepad' } { Assert-UiTranspilerAnchor $name $type $il }
        default { throw "Unchecked transpiler for $type.$name" }
    }
}

function Resolve-ExpectedInjectionType($type,$target,$key,$gameTypes) {
    switch -Regex ($key) {
        '^___(.+)$' {
            $declaring = $type
            while ($declaring) {
                $field = $declaring.Fields | Where-Object Name -eq $Matches[1]
                if ($field) { return $field.FieldType }
                if (!$declaring.BaseType) { break }
                $declaring = $gameTypes.GetType($declaring.BaseType.FullName)
            }
        }
        '^__(\d+)$' { return $target.Parameters[[int]$Matches[1]].ParameterType }
        '^__instance$' { return $type }
        '^__result$' { return $target.ReturnType }
        '^[^_]' { return ($target.Parameters | Where-Object Name -eq $key).ParameterType }
    }
    return $null
}

function Assert-PatchParameters($method,$type,$name,$target,$states,$gameTypes) {
    foreach ($p in $method.Parameters) {
        $key = $p.Name
        if ($key -eq '__exception') {
            if ($method.CustomAttributes.AttributeType.Name -notcontains 'HarmonyFinalizer' -or
                $p.ParameterType.FullName -ne 'System.Exception') { throw "Invalid exception parameter $method" }
            continue
        }
        if ($key -eq '__state') {
            $id = "$($method.DeclaringType.FullName) $($target.FullName)"
            if (!$states.ContainsKey($id)) { $states[$id] = @{ readers = [Collections.Generic.List[string]]::new() } }
            $typeName = $p.ParameterType.FullName.TrimEnd('&')
            if ($p.IsOut) { $states[$id]['writer'] = $typeName }
            else { $states[$id]['readers'].Add($typeName) }
            continue
        }
        $expected = Resolve-ExpectedInjectionType $type $target $key $gameTypes
        if (!$expected -or $expected.FullName.TrimEnd('&') -ne $p.ParameterType.FullName.TrimEnd('&')) {
            throw "Invalid $type.$name injection $p ($expected)"
        }
    }
}

function Test-HarmonyPatches($plugin,$gameTypes) {
    $count = 0
    $states = @{}
    foreach ($method in $plugin.Types.Methods) {
        if ($method.Name -cin @('Prepare','Cleanup','TargetMethod','TargetMethods') -and
            $method.DeclaringType.CustomAttributes.AttributeType.Name -contains 'HarmonyPatch') {
            throw "Reserved Harmony hook name on $method"
        }
        foreach ($attr in $method.CustomAttributes) {
            if ($attr.AttributeType.Name -ne 'HarmonyPatch') { continue }
            $values = $attr.ConstructorArguments
            $type = $gameTypes.GetType($values[0].Value.FullName)
            $name = $values[1].Value
            $targets = @($type.Methods | Where-Object Name -eq $name)
            if ($values.Count -gt 2) {
                $signature = $values[2].Value.Value.FullName -join ','
                $targets = @($targets | Where-Object { ($_.Parameters.ParameterType.FullName -join ',') -eq $signature })
            }
            if ($targets.Count -ne 1) { throw "Missing or ambiguous target $type.$name" }
            $target = $targets[0]
            if ($method.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'HarmonyTranspiler' }) {
                Assert-TranspilerAnchor $type $name $target $gameTypes
            } else {
                Assert-PatchParameters $method $type $name $target $states $gameTypes
            }
            $count++
        }
    }
    foreach ($id in $states.Keys) {
        if (!$states[$id].writer -or !$states[$id].readers.Count) { throw "Unpaired Harmony state for $id" }
        foreach ($reader in $states[$id].readers) {
            if ($states[$id].writer -ne $reader) { throw "Unpaired Harmony state for $id ($($states[$id].writer) vs $reader)" }
        }
    }
    return $count
}

function Assert-InstanceMethodSignatures($gameTypes,[string[]]$signatures,[string]$label) {
    foreach ($sig in $signatures) {
        $parts = $sig.Split(' ')[1] -split '::'
        $class = $parts[0]
        $methodName = $parts[1].Split('(')[0]
        $byName = @($gameTypes.GetType($class).Methods | Where-Object Name -eq $methodName)
        if ($byName.Count -ne 1 -or $byName[0].IsStatic -or $byName[0].FullName -ne $sig) { throw "$label $sig" }
    }
}

function Assert-InstructionOrder($il,[scriptblock]$firstPred,[scriptblock]$secondPred,[string]$message) {
    $first = @($il | Where-Object $firstPred)
    $second = @($il | Where-Object $secondPred)
    if ($first.Count -ne 1 -or $second.Count -ne 1 -or $first[0].Offset -ge $second[0].Offset) { throw $message }
}

function Test-DepositMeleeAndRepair($gameTypes) {
    $player = $gameTypes.GetType('Player')
    $inputLoop = ($player.Methods | Where-Object Name -eq 'Update').Body.Instructions
    Assert-InstructionOrder $inputLoop { $_.Operand.Name -eq 'UpdateHover' } { $_.Operand.Name -eq 'StartGuardianPower' } 'Review interaction priority'

    Assert-InstanceMethodSignatures $gameTypes @(
        'System.Int32 Smelter::GetQueueSize()', 'System.Single Smelter::GetFuel()',
        'System.Void Smelter::SetFuel(System.Single)', 'System.Void Smelter::QueueOre(System.String,System.Boolean)',
        'System.Boolean Container::CheckAccess(System.Int64)', 'System.Void Container::CheckForChanges()'
    ) 'Review deposit binding'

    $swing = ($gameTypes.GetType('Attack').Methods | Where-Object Name -eq 'DoMeleeAttack').Body.Instructions
    $direction = @($swing | Where-Object { $_.Operand.FullName -eq 'System.Void Attack::GetMeleeAttackDir(UnityEngine.Transform&,UnityEngine.Vector3&)' })
    $rotation = @($swing | Where-Object { $_.Operand.Name -eq 'InverseTransformDirection' })
    if ($direction.Count -ne 1 -or !$rotation.Count -or $direction[0].Offset -ge $rotation[0].Offset -or
        'm_attackHeight' -notin $swing.Operand.Name -or 'm_attackOffset' -notin $swing.Operand.Name) {
        throw 'Review melee direction and swing origin'
    }

    Assert-InstanceMethodSignatures $gameTypes @(
        'System.Boolean InventoryGui::CanRepair(ItemDrop/ItemData)',
        'System.Void InventoryGui::UpdateRepair()',
        'System.Void InventoryGui::UpdateCraftingPanel(System.Boolean)'
    ) 'Repair binding changed:'

    $gui = $gameTypes.GetType('InventoryGui')
    $repair = ($gui.Methods | Where-Object Name -eq 'RepairOneItem').Body.Instructions
    $awards = @($repair | Where-Object { $_.Operand.Name -eq 'RaiseSkill' })
    $skill = $gameTypes.GetType('Skills').NestedTypes | Where-Object Name -eq 'SkillType'
    $craftingId = ($skill.Fields | Where-Object Name -eq 'Crafting').Constant
    $index = $repair.IndexOf($awards[0])
    if ($awards.Count -ne 1 -or $index -lt 8 -or $repair[$index-1].OpCode.Name -ne 'sub' -or
        $repair[$index-2].OpCode.Name -ne 'div' -or $repair[$index-3].Operand.Name -ne 'GetMaxDurability' -or
        $repair[$index-5].Operand.Name -ne 'm_durability' -or $repair[$index-7].Operand -ne 1 -or
        $repair[$index-8].Operand -ne $craftingId) {
        throw 'Review crafting skill awarded by vanilla repair'
    }
}

function Test-ReflectedMembers($gameTypes) {
    $containerFields = $gameTypes.GetType('Container').Fields
    foreach ($field in @{m_loading='System.Boolean';m_lastRevision='System.UInt32'}.GetEnumerator()) {
        $found = @($containerFields | Where-Object { $_.Name -eq $field.Key -and $_.IsPrivate -and
            !$_.IsStatic -and $_.FieldType.FullName -eq $field.Value })
        if ($found.Count -ne 1) { throw "Review chest synchronization field $($field.Key)" }
    }
    foreach ($refField in @(
        @('Humanoid', 'm_hiddenLeftItem', 'ItemDrop/ItemData', $false),
        @('Humanoid', 'm_hiddenRightItem', 'ItemDrop/ItemData', $false),
        @('Humanoid', 'm_currentAttack', 'Attack', $false),
        @('Vagon', 'm_attachJoin', 'UnityEngine.ConfigurableJoint', $false),
        @('Character', 'm_animator', 'UnityEngine.Animator', $false),
        @('Container', 'm_nview', 'ZNetView', $false),
        @('Smelter', 'm_nview', 'ZNetView', $false),
        @('CraftingStation', 'm_allStations', 'System.Collections.Generic.List`1<CraftingStation>', $true),
        @('PrivateArea', 'm_allAreas', 'System.Collections.Generic.List`1<PrivateArea>', $true),
        @('Minimap', 'm_hasGenerated', 'System.Boolean', $false),
        @('Minimap', 'm_explored', 'System.Collections.BitArray', $false),
        @('Minimap', 'm_exploredOthers', 'System.Collections.BitArray', $false),
        @('Minimap', 'm_fogTexture', 'UnityEngine.Texture2D', $false),
        @('Minimap', 'm_visibleIconTypes', 'System.Boolean[]', $false),
        @('Minimap', 'm_namePin', 'Minimap/PinData', $false),
        @('Minimap', 'm_pins', 'System.Collections.Generic.List`1<Minimap/PinData>', $false)
    )) {
        $found = @($gameTypes.GetType($refField[0]).Fields | Where-Object {
            $_.Name -eq $refField[1] -and $_.IsStatic -eq $refField[3] -and $_.FieldType.FullName -eq $refField[2]
        })
        if ($found.Count -ne 1) { throw "Review reflected field $($refField[0]).$($refField[1]) ($($refField[2]))" }
    }
    Assert-InstanceMethodSignatures $gameTypes @(
        'System.Boolean PrivateArea::IsEnabled()',
        'System.Boolean PrivateArea::IsPermitted(System.Int64)',
        'System.Boolean Minimap::ExploreOthers(System.Int32,System.Int32)',
        'Minimap/PinData Minimap::GetClosestPinToCursor()',
        'System.Void Minimap::ShowPinNameInput(UnityEngine.Vector3)',
        'System.Void Fireplace::RPC_AddFuel(System.Int64)',
        'System.Void InventoryGui::SetupDragItem(ItemDrop/ItemData,Inventory,System.Int32)',
        'System.Void InventoryGui::set_IsSplitDropping(System.Boolean)',
        'System.Void Inventory::UpdateTotalWeight()',
        'System.Int32 Inventory::CountItems(System.String,System.Int32,System.Boolean)',
        'System.Void Player::ConsumeResources(Piece/Requirement[],System.Int32,System.Int32,System.Int32)'
    ) 'Review reflected method'
    $zoneSys = $gameTypes.GetType('ZoneSystem')
    $mZones = @($zoneSys.Fields | Where-Object { $_.Name -eq 'm_zones' -and !$_.IsStatic -and $_.FieldType.FullName -match '^System\.Collections\.Generic\.Dictionary`2<' })
    $mGenZones = @($zoneSys.Fields | Where-Object { $_.Name -eq 'm_generatedZones' -and !$_.IsStatic -and $_.FieldType.FullName -match '^System\.Collections\.Generic\.HashSet`1<' })
    if ($mZones.Count -ne 1 -or $mGenZones.Count -ne 1) { throw 'Review ZoneSystem reflection fields (m_zones/m_generatedZones)' }
}

function Test-CraftPlaceAndCamera($gameTypes) {
    $player = $gameTypes.GetType('Player')
    $recipe = ($gameTypes.GetType('InventoryGui').Methods | Where-Object Name -eq 'UpdateRecipe').Body.Instructions
    $craft = @($recipe | Where-Object { $_.Operand.Name -eq 'DoCrafting' })
    if ($craft.Count -ne 1 -or $craft[0].Next.OpCode.Name -ne 'ldarg.0' -or
        $craft[0].Next.Next.OpCode.Name -ne 'ldc.r4' -or $craft[0].Next.Next.Operand -ne -1 -or
        $craft[0].Next.Next.Next.Operand.Name -ne 'm_craftTimer') {throw 'Review pending craft timer reset'}

    $placement = ($player.Methods | Where-Object Name -eq 'TryPlacePiece').Body.Instructions
    Assert-InstructionOrder $placement {
        $_.Operand.FullName -eq 'System.Boolean Inventory::ItemCheated(Piece/Requirement[],System.Int32,System.Boolean)'
    } { $_.Operand.Name -eq 'PlacePiece' } 'Review building material provenance'

    $update = ($player.Methods | Where-Object Name -eq 'UpdatePlacement').Body.Instructions
    $attempt = @($update | Where-Object { $_.Operand.Name -eq 'TryPlacePiece' })
    $debit = @($update | Where-Object { $_.Operand.Name -eq 'ConsumeResources' })
    if ($attempt.Count -ne 1 -or $debit.Count -ne 1 -or $attempt[0].Offset -ge $debit[0].Offset -or
        $debit[0].Previous.OpCode.Name -ne 'ldc.i4.1' -or
        $debit[0].Previous.Previous.OpCode.Name -ne 'ldc.i4.m1' -or
        $debit[0].Previous.Previous.Previous.OpCode.Name -ne 'ldc.i4.0') {
        throw 'Review hammer costs and payment order'
    }

    $filter = @($player.Methods | Where-Object {
        $_.Name -eq 'TakeInput' -and !$_.IsStatic -and !$_.Parameters.Count -and $_.ReturnType.FullName -eq 'System.Boolean'
    })
    if ($filter.Count -ne 1) { throw 'Player.TakeInput signature changed' }

    $camera = $gameTypes.GetType('GameCamera').Methods | Where-Object Name -eq 'UpdateCamera'
    $calls = @($camera.Body.Instructions | Where-Object { $_.Operand.Name -eq 'GetCameraPosition' })
    if ($calls.Count -ne 1) { throw 'Review first-person toggle timing for this game build' }

    $fixed = $player.Methods | Where-Object Name -eq 'FixedUpdate'
    $hide = @($fixed.Body.Instructions | Where-Object {
        $_.Operand.FullName -eq 'System.Void Character::SetVisible(System.Boolean)' -and $_.Previous.OpCode.Name -eq 'ldc.i4.0'
    })
    if ($hide.Count -ne 1) { throw 'Review close-camera equipment visibility for this game build' }
}

function Test-ArrowBindings($gameTypes) {
    foreach ($sig in 'UnityEngine.GameObject Projectile::FindHitObject(UnityEngine.Collider)',
        'System.Boolean Character::InInterior(UnityEngine.Vector3)',
        'System.Single Floating::GetLiquidLevel(UnityEngine.Vector3,System.Single,LiquidType)',
        'ItemDrop ItemDrop::DropItem(ItemDrop/ItemData,System.Int32,UnityEngine.Vector3,UnityEngine.Quaternion)') {
        $class = ($sig.Split(' ')[1] -split '::')[0]
        $methods = @($gameTypes.GetType($class).Methods | Where-Object { $_.IsStatic -and $_.FullName -eq $sig })
        if ($methods.Count -ne 1) { throw "Review recoverable arrows binding $sig" }
    }
    $lava = @($gameTypes.GetType('ZoneSystem').Methods | Where-Object {
        !$_.IsStatic -and $_.FullName -eq 'System.Boolean ZoneSystem::IsLava(UnityEngine.Vector3,System.Boolean)'
    })
    if ($lava.Count -ne 1) { throw 'Review recoverable arrows binding ZoneSystem::IsLava' }
    if (!$gameTypes.GetType('IHitProjectile')) { throw 'Review IHitProjectile interface' }
    foreach ($enumCheck in @{
        'ProjectileType' = @('Arrow', 'Bolt')
        'LiquidType' = @('Water', 'Tar')
        'DestructibleType' = @('Tree')
    }.GetEnumerator()) {
        $enumType = $gameTypes.GetType($enumCheck.Key)
        if (!$enumType) { throw "Missing enum $($enumCheck.Key)" }
        foreach ($val in $enumCheck.Value) {
            if (!($enumType.Fields | Where-Object Name -eq $val)) { throw "Missing $($enumCheck.Key).$val" }
        }
    }
    $wntMat = $gameTypes.GetType('WearNTear').NestedTypes | Where-Object Name -eq 'MaterialType'
    foreach ($val in 'Wood', 'HardWood', 'Timberwood') {
        if (!$wntMat -or !($wntMat.Fields | Where-Object Name -eq $val)) { throw "Missing WearNTear.MaterialType.$val" }
    }
}

$count = Test-HarmonyPatches $plugin $gameTypes
Test-DepositMeleeAndRepair $gameTypes
Test-ReflectedMembers $gameTypes
Test-CraftPlaceAndCamera $gameTypes
Test-ArrowBindings $gameTypes
if (!$count) { throw 'No patches discovered' }
"Verified $count Harmony targets and injected parameters."
