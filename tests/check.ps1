# Validate Harmony targets using metadata only. Does not launch Unity or install the plugin.
param([string]$DedicatedDir)
$ErrorActionPreference = 'Stop'
$game = $env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\BepInEx\core\Mono.Cecil.dll"))
$managed = if ($DedicatedDir) { Join-Path $DedicatedDir 'valheim_server_Data\Managed' } else { Join-Path $game 'valheim_Data\Managed' }
$gameTypes = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$managed\assembly_valheim.dll").MainModule
$plugin = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$PSScriptRoot\..\artifacts\ValheimQoL.dll").MainModule

function Assert-SetupRequirementAnchor($target,$il,$countOp) {
    $label = @($il | Where-Object { $_.Operand.FullName -eq 'System.String UITooltip::m_text' })
    if (!$target.IsStatic -or $target.Parameters[0].ParameterType.FullName -ne 'UnityEngine.Transform' -or
        $label.Count -ne 1 -or $label[0].Offset -ge $countOp.Offset) {throw 'Review ingredient tooltip'}
}

function Assert-FirstRequiredItemAnchor($il,$countOp) {
    $choice = @($il | Where-Object {
        $_.Operand.FullName -eq 'ItemDrop/ItemData Inventory::GetItem(System.String,System.Int32,System.Boolean)'
    })
    if ($choice.Count -ne 1 -or $choice[0].Offset -le $countOp.Offset) {
        throw 'Review alternative ingredient selection'
    }
}

function Assert-CraftingCountAnchor($name,$target,$il) {
    $counts = @($il | Where-Object {
        $_.Operand.FullName -eq 'System.Int32 Inventory::CountItems(System.String,System.Int32,System.Boolean)'
    })
    if ($counts.Count -ne 1 -or $counts[0].Previous.OpCode.Name -ne 'ldc.i4.1') {
        throw "Review station material count in $name"
    }
    if ($name -eq 'SetupRequirement') { Assert-SetupRequirementAnchor $target $il $counts[0] }
    if ($name -eq 'GetFirstRequiredItem') { Assert-FirstRequiredItemAnchor $il $counts[0] }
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

function Assert-TryPlacePieceAnchor($il) {
    $arms = @($il | Where-Object { $_.OpCode.Name -eq 'switch' })
    if ($arms.Count -ne 1 -or $arms[0].Next.OpCode.Name -ne 'br' -or
        $arms[0].Next.Operand.Operand -ne 'Placed ' -or
        $arms[0].Previous.OpCode.Name -ne 'sub' -or
        $arms[0].Previous.Previous.OpCode.Name -ne 'ldc.i4.1') {
        throw 'Review placement validation before requesting chest ownership'
    }
}

function Assert-PlacePieceAnchor($target,$il) {
    $hooks = @($il | Where-Object {
        $_.Operand.FullName -eq 'UnityEngine.GameObject UnityEngine.Component::get_gameObject()'
    })
    $spawns = @($il | Where-Object {
        $_.Operand.DeclaringType.FullName -eq 'UnityEngine.Object' -and $_.Operand.Name -eq 'Instantiate'
    } | Where-Object {
        $_.Operand.ReturnType.FullName -eq 'UnityEngine.GameObject' -or
            ($_.Operand.GenericArguments.Count -eq 1 -and $_.Operand.GenericArguments[0].FullName -eq 'UnityEngine.GameObject')
    })
    if (!$target.Parameters.Count -or $target.Parameters[0].ParameterType.FullName -ne 'Piece' -or
        $hooks.Count -ne 1 -or $hooks[0].Previous.OpCode.Name -ne 'ldarg.1' -or $spawns.Count -ne 1) {
        throw 'Review planting prefab selection before building for this game version'
    }
}

function Assert-MushroomPlayerRemoveFields($type,$il,$gameTypes) {
    $removeWrites = @($il | Where-Object { $_.OpCode.Name -eq 'stfld' -and $_.Operand.Name -eq 'm_removePressedTime' })
    $rayMask = @($type.Fields | Where-Object { $_.Name -eq 'm_placeRayMask' -and $_.FieldType.FullName -eq 'System.Int32' })
    $removeDebt = @($type.Fields | Where-Object { $_.Name -eq 'm_buildRemoveDebt' -and $_.FieldType.FullName -eq 'System.Int32' })
    if (!$removeWrites.Count -or $removeWrites[0].Previous.Operand.Name -ne 'get_time' -or
        $rayMask.Count -ne 1 -or $removeDebt.Count -ne 1) {
        throw 'Review mushroom removal input and initial growth timer'
    }
}

function Assert-PickableTimerMembers($gameTypes) {
    $pickable = $gameTypes.GetType('Pickable')
    $setPicked = @($pickable.Methods | Where-Object {
        $_.Name -eq 'SetPicked' -and !$_.IsStatic -and $_.Parameters.Count -eq 1 -and
        $_.Parameters[0].ParameterType.FullName -eq 'System.Boolean' -and $_.ReturnType.FullName -eq 'System.Void'
    })
    $pickedTime = @($pickable.Fields | Where-Object {
        $_.Name -eq 'm_pickedTime' -and !$_.IsStatic -and $_.FieldType.FullName -eq 'System.Int64'
    })
    if (!$setPicked.Count -or !$pickedTime.Count) {
        throw 'Review mushroom removal input and initial growth timer'
    }
}

function Assert-MushroomPickableFields($gameTypes) {
    $rightItemByName = @($gameTypes.GetType('Humanoid').Methods | Where-Object Name -eq 'GetRightItem')
    $rightItem = @($rightItemByName | Where-Object {
        !$_.IsStatic -and !$_.Parameters.Count -and $_.ReturnType.FullName -eq 'ItemDrop/ItemData'
    })
    if ($rightItemByName.Count -ne 1 -or $rightItem.Count -ne 1) {
        throw 'Review mushroom removal input and initial growth timer'
    }
    Assert-PickableTimerMembers $gameTypes
}

function Assert-PlacementAnchor($name,$type,$target,$il,$gameTypes) {
    if ($name -eq 'TryPlacePiece') { Assert-TryPlacePieceAnchor $il; return }
    if ($name -eq 'PlacePiece') { Assert-PlacePieceAnchor $target $il; return }
    Assert-MushroomPlayerRemoveFields $type $il $gameTypes
    Assert-MushroomPickableFields $gameTypes
}

function Assert-UpdateGuiAnchor($il) {
    $resize = @($il | Where-Object {
        $_.Operand.FullName -eq 'System.Void UnityEngine.RectTransform::SetSizeWithCurrentAnchors(UnityEngine.RectTransform/Axis,System.Single)'
    })
    if ($resize.Count -ne 1 -or $resize[0].Previous.Previous.OpCode.Name -ne 'ldc.i4.1') {
        throw 'Review inventory height adjustment'
    }
}

function Assert-UpdateGamepadSequence($start,$end) {
    if ($start.Previous.OpCode.Name -ne 'stloc.0' -or
        $start.Previous.Previous.Operand.Name -ne 'm_selected' -or
        $start.Previous.Previous.Previous.OpCode.Name -ne 'ldarg.0') {
        throw 'Review controller selection handling'
    }
    if ($end.Previous.OpCode.Name -ne 'ldloc.0' -or
        $end.Previous.Previous.Operand.Name -ne 'm_selected' -or
        $end.Previous.Previous.Previous.OpCode.Name -ne 'ldarg.0' -or
        $end.Offset -le $start.Offset) {
        throw 'Review controller selection handling'
    }
}

function Assert-UiTranspilerAnchor($name,$type,$il) {
    if ($name -eq 'UpdateGui') { Assert-UpdateGuiAnchor $il; return }
    $start = @($il | Where-Object { $_.Operand -eq 'JoyDPadLeft' })
    $end = @($il | Where-Object { $_.Operand.FullName -eq 'System.Boolean Vector2i::op_Inequality(Vector2i,Vector2i)' })
    $selected = @($type.Fields | Where-Object { $_.Name -eq 'm_selected' -and !$_.IsStatic -and $_.FieldType.FullName -eq 'Vector2i' })
    $jump = @($type.Fields | Where-Object { $_.Name -eq 'jumpToNextContainer' -and !$_.IsStatic -and $_.FieldType.FullName -eq 'System.Boolean' })
    if ($start.Count -ne 1 -or $end.Count -ne 1 -or $selected.Count -ne 1 -or $jump.Count -ne 1) {
        throw 'Review controller selection handling'
    }
    Assert-UpdateGamepadSequence $start[0] $end[0]
}

function Assert-SapCapAnchor($name,$il,$unit,$wipe) {
    $caps = @($il | Where-Object {
        $_.Offset -gt $unit.Offset -and $_.Offset -lt $wipe.Offset -and
        $_.OpCode.Name -eq 'call' -and $_.Operand.FullName -eq 'System.Int32 UnityEngine.Mathf::Min(System.Int32,System.Int32)' -and
        $_.Next.OpCode.Name -like 'stloc*'
    })
    if ($caps.Count -ne 1) { throw "Review sap production cap in $name" }
}

# The last "= 0" must clear the same local that is compared with m_secPerUnit.
function Assert-RemainderAnchor($name,$il) {
    $unit = @($il | Where-Object { $_.OpCode.Name -eq 'ldfld' -and $_.Operand.Name -eq 'm_secPerUnit' })[0]
    $wipe = @($il | Where-Object {
        $_.OpCode.Name -eq 'ldc.r4' -and $_.Operand -eq 0 -and $_.Next.OpCode.Name -like 'stloc*'
    })
    if (!$unit -or $wipe.Count -ne 1 -or $wipe[0].Offset -le $unit.Offset) { throw "Review leftover production in $name" }
    $product = $unit.Previous.Previous
    $around = "$($product.OpCode.Name.Replace('ldloc','stloc')) $($product.Operand) $($unit.Previous.OpCode.Name) $($unit.Next.OpCode.Name)"
    if ($around -ne "$($wipe[0].Next.OpCode.Name) $($wipe[0].Next.Operand) ldarg.0 ble.un.s") { throw "Review leftover production in $name" }
    if ($name -eq 'UpdateTick') { Assert-SapCapAnchor $name $il $unit $wipe[0] }
}

function Assert-TranspilerAnchor($type,$name,$target,$gameTypes) {
    $il = $target.Body.Instructions
    switch ($name) {
        { $_ -in 'HaveRequirementItems','SetupRequirement','GetFirstRequiredItem' } { Assert-CraftingCountAnchor $name $target $il }
        'DoCrafting' { Assert-DoCraftingAnchor $il }
        { $_ -in 'TryPlacePiece','PlacePiece','UpdatePlacement' } { Assert-PlacementAnchor $name $type $target $il $gameTypes }
        { $_ -in 'UpdateGui','UpdateGamepad' } { Assert-UiTranspilerAnchor $name $type $il }
        { $_ -in 'UpdateBees','UpdateTick' } { Assert-RemainderAnchor $name $il }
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

function Register-HarmonyState($method,$target,$p,$states) {
    $id = "$($method.DeclaringType.FullName) $($target.FullName)"
    if (!$states.ContainsKey($id)) { $states[$id] = @{ readers = [Collections.Generic.List[string]]::new() } }
    $typeName = $p.ParameterType.FullName.TrimEnd('&')
    if ($p.IsOut) { $states[$id]['writer'] = $typeName }
    else { $states[$id]['readers'].Add($typeName) }
}

function Assert-SpecialParameter($method,$p) {
    $attrs = $method.CustomAttributes.AttributeType.Name
    if ($p.Name -eq '__exception') {
        if ($attrs -notcontains 'HarmonyFinalizer' -or
            $p.ParameterType.FullName -ne 'System.Exception') { throw "Invalid exception parameter $method" }
        return $true
    }
    if ($p.Name -eq '__runOriginal') {
        if (($attrs -notcontains 'HarmonyPrefix' -and $attrs -notcontains 'HarmonyPostfix') -or
            $p.ParameterType.FullName -ne 'System.Boolean') { throw "Invalid runOriginal parameter $method" }
        return $true
    }
    return $false
}

function Assert-PatchParameter($method,$type,$name,$target,$p,$states,$gameTypes) {
    if (Assert-SpecialParameter $method $p) { return }
    if ($p.Name -eq '__state') { Register-HarmonyState $method $target $p $states; return }
    $expected = Resolve-ExpectedInjectionType $type $target $p.Name $gameTypes
    if (!$expected -or $expected.FullName.TrimEnd('&') -ne $p.ParameterType.FullName.TrimEnd('&')) {
        throw "Invalid $type.$name injection $p ($expected)"
    }
}

function Assert-PatchParameters($method,$type,$name,$target,$states,$gameTypes) {
    foreach ($p in $method.Parameters) {
        Assert-PatchParameter $method $type $name $target $p $states $gameTypes
    }
}

function Resolve-HarmonyPatchTarget($attr,$gameTypes) {
    $values = $attr.ConstructorArguments
    $type = $gameTypes.GetType($values[0].Value.FullName)
    $name = $values[1].Value
    $targets = @($type.Methods | Where-Object Name -eq $name)
    if ($values.Count -gt 2) {
        $signature = $values[2].Value.Value.FullName -join ','
        $targets = @($targets | Where-Object { ($_.Parameters.ParameterType.FullName -join ',') -eq $signature })
    }
    if ($targets.Count -ne 1) { throw "Missing or ambiguous target $type.$name" }
    return @{ Type=$type; Name=$name; Target=$targets[0] }
}

function Test-HarmonyMethod($method,$states,$gameTypes) {
    if ($method.Name -cin @('Prepare','Cleanup','TargetMethod','TargetMethods') -and
        $method.DeclaringType.CustomAttributes.AttributeType.Name -contains 'HarmonyPatch') {
        throw "Reserved Harmony hook name on $method"
    }
    $hits = 0
    foreach ($attr in $method.CustomAttributes) {
        if ($attr.AttributeType.Name -ne 'HarmonyPatch') { continue }
        $resolved = Resolve-HarmonyPatchTarget $attr $gameTypes
        if ($method.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'HarmonyTranspiler' }) {
            Assert-TranspilerAnchor $resolved.Type $resolved.Name $resolved.Target $gameTypes
        } else {
            Assert-PatchParameters $method $resolved.Type $resolved.Name $resolved.Target $states $gameTypes
        }
        $hits++
    }
    return $hits
}

function Assert-HarmonyStates($states) {
    foreach ($id in $states.Keys) {
        if (!$states[$id].writer -or !$states[$id].readers.Count) { throw "Unpaired Harmony state for $id" }
        foreach ($reader in $states[$id].readers) {
            if ($states[$id].writer -ne $reader) { throw "Unpaired Harmony state for $id ($($states[$id].writer) vs $reader)" }
        }
    }
}

function Test-HarmonyPatches($plugin,$gameTypes) {
    $count = 0
    $states = @{}
    foreach ($method in $plugin.Types.Methods) {
        $count += Test-HarmonyMethod $method $states $gameTypes
    }
    Assert-HarmonyStates $states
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

function Test-MeleeSwingAnchor($gameTypes) {
    $swing = ($gameTypes.GetType('Attack').Methods | Where-Object Name -eq 'DoMeleeAttack').Body.Instructions
    $direction = @($swing | Where-Object { $_.Operand.FullName -eq 'System.Void Attack::GetMeleeAttackDir(UnityEngine.Transform&,UnityEngine.Vector3&)' })
    $rotation = @($swing | Where-Object { $_.Operand.Name -eq 'InverseTransformDirection' })
    if ($direction.Count -ne 1 -or !$rotation.Count -or $direction[0].Offset -ge $rotation[0].Offset -or
        'm_attackHeight' -notin $swing.Operand.Name -or 'm_attackOffset' -notin $swing.Operand.Name) {
        throw 'Review melee direction and swing origin'
    }
}

function Test-RepairSkillAnchor($gameTypes) {
    $gui = $gameTypes.GetType('InventoryGui')
    $repair = ($gui.Methods | Where-Object Name -eq 'RepairOneItem').Body.Instructions
    $awards = @($repair | Where-Object { $_.Operand.Name -eq 'RaiseSkill' })
    $skill = $gameTypes.GetType('Skills').NestedTypes | Where-Object Name -eq 'SkillType'
    $craftingId = ($skill.Fields | Where-Object Name -eq 'Crafting').Constant
    $index = $repair.IndexOf($awards[0])
    if ($awards.Count -ne 1 -or $index -lt 8 -or $repair[$index-1].OpCode.Name -ne 'sub' -or
        $repair[$index-2].OpCode.Name -ne 'div' -or $repair[$index-3].Operand.Name -ne 'GetMaxDurability') {
        throw 'Review crafting skill awarded by vanilla repair'
    }
    if ($repair[$index-5].Operand.Name -ne 'm_durability' -or $repair[$index-7].Operand -ne 1 -or
        $repair[$index-8].Operand -ne $craftingId) {
        throw 'Review crafting skill awarded by vanilla repair'
    }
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
    Test-MeleeSwingAnchor $gameTypes
    Assert-InstanceMethodSignatures $gameTypes @(
        'System.Boolean InventoryGui::CanRepair(ItemDrop/ItemData)',
        'System.Void InventoryGui::UpdateRepair()',
        'System.Void InventoryGui::UpdateCraftingPanel(System.Boolean)'
    ) 'Repair binding changed:'
    Test-RepairSkillAnchor $gameTypes
}

function Test-ZoneSystemFields($gameTypes) {
    $zoneSys = $gameTypes.GetType('ZoneSystem')
    $mZones = @($zoneSys.Fields | Where-Object { $_.Name -eq 'm_zones' -and !$_.IsStatic -and $_.FieldType.FullName -match '^System\.Collections\.Generic\.Dictionary`2<' })
    $mGenZones = @($zoneSys.Fields | Where-Object { $_.Name -eq 'm_generatedZones' -and !$_.IsStatic -and $_.FieldType.FullName -match '^System\.Collections\.Generic\.HashSet`1<' })
    if ($mZones.Count -ne 1 -or $mGenZones.Count -ne 1) { throw 'Review ZoneSystem reflection fields (m_zones/m_generatedZones)' }
}

function Test-ContainerAndZoneFields($gameTypes) {
    $containerFields = $gameTypes.GetType('Container').Fields
    foreach ($field in @{m_loading='System.Boolean';m_lastRevision='System.UInt32'}.GetEnumerator()) {
        $found = @($containerFields | Where-Object { $_.Name -eq $field.Key -and $_.IsPrivate -and
            !$_.IsStatic -and $_.FieldType.FullName -eq $field.Value })
        if ($found.Count -ne 1) { throw "Review chest synchronization field $($field.Key)" }
    }
    Test-ZoneSystemFields $gameTypes
}

function Test-ReflectedMembers($gameTypes) {
    Test-ContainerAndZoneFields $gameTypes
    foreach ($refField in @(
        @('Humanoid', 'm_hiddenLeftItem', 'ItemDrop/ItemData', $false),
        @('Humanoid', 'm_hiddenRightItem', 'ItemDrop/ItemData', $false),
        @('Humanoid', 'm_currentAttack', 'Attack', $false),
        @('Vagon', 'm_attachJoin', 'UnityEngine.ConfigurableJoint', $false),
        @('Character', 'm_animator', 'UnityEngine.Animator', $false),
        @('Container', 'm_nview', 'ZNetView', $false),
        @('Smelter', 'm_nview', 'ZNetView', $false),
        @('Pickable', 'm_nview', 'ZNetView', $false),
        @('Pickable', 'm_floating', 'Floating', $false),
        @('CraftingStation', 'm_allStations', 'System.Collections.Generic.List`1<CraftingStation>', $true),
        @('PrivateArea', 'm_allAreas', 'System.Collections.Generic.List`1<PrivateArea>', $true),
        @('Minimap', 'm_hasGenerated', 'System.Boolean', $false),
        @('Minimap', 'm_explored', 'System.Collections.BitArray', $false),
        @('Minimap', 'm_exploredOthers', 'System.Collections.BitArray', $false),
        @('Minimap', 'm_fogTexture', 'UnityEngine.Texture2D', $false),
        @('Minimap', 'm_visibleIconTypes', 'System.Boolean[]', $false),
        @('Minimap', 'm_namePin', 'Minimap/PinData', $false),
        @('Minimap', 'm_pins', 'System.Collections.Generic.List`1<Minimap/PinData>', $false),
        @('ZDOMan', 'm_objectsByID', 'System.Collections.Generic.Dictionary`2<ZDOID,ZDO>', $false),
        @('ZNetScene', 'm_instances', 'System.Collections.Generic.Dictionary`2<ZDO,ZNetView>', $false),
        @('Plant', 'm_updateTime', 'System.Single', $false),
        @('Fermenter', 'm_exposed', 'System.Boolean', $false),
        @('Fermenter', 'm_hasRoof', 'System.Boolean', $false),
        @('Pickable', 'm_pickedTime', 'System.Int64', $false),
        @('Vine', 'm_plantTime', 'System.Int64', $false),
        @('EnvMan', 'm_skipToTime', 'System.Double', $false),
        @('SapCollector', 'm_root', 'ResourceRoot', $false),
        @('ResourceRoot', 'm_nview', 'ZNetView', $false)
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
        'System.Void InventoryGrid::UpdateGui(Player,ItemDrop/ItemData)',
        'System.Void Inventory::UpdateTotalWeight()',
        'System.Int32 Inventory::CountItems(System.String,System.Int32,System.Boolean)',
        'System.Void Player::ConsumeResources(Piece/Requirement[],System.Int32,System.Int32,System.Int32)',
        'System.Void ZNet::SendNetTime()',
        'System.Void Plant::SUpdate(System.Single,Vector2s)',
        'System.Boolean Beehive::CheckBiome()',
        'System.Boolean Beehive::HaveFreeSpace()',
        'System.Int32 Beehive::GetHoneyLevel()',
        'System.Void Beehive::UpdateBees()',
        'Fermenter/Status Fermenter::GetStatus()',
        'System.Void Fermenter::UpdateCover(System.Single,System.Boolean)',
        'System.Void Fermenter::SlowUpdate()',
        'System.Void Pickable::UpdateRespawn()',
        'System.Void Smelter::UpdateSmelter()',
        'System.Void ResourceRoot::UpdateTick()',
        'System.Int32 SapCollector::GetLevel()',
        'System.Void SapCollector::UpdateTick()',
        'System.Void Growup::GrowUpdate()',
        'System.Boolean EggGrow::CanGrow()',
        'System.Void EggGrow::GrowUpdate()',
        'System.Single Tameable::GetRemainingTime()',
        'System.Void Tameable::DecreaseRemainingTime(System.Single)',
        'System.Void Tameable::Tame()',
        'System.Void Procreation::MakePregnant()'
    ) 'Review reflected method'
}

function Test-CraftTimerAnchor($gameTypes) {
    $recipe = ($gameTypes.GetType('InventoryGui').Methods | Where-Object Name -eq 'UpdateRecipe').Body.Instructions
    $craft = @($recipe | Where-Object { $_.Operand.Name -eq 'DoCrafting' })
    if ($craft.Count -ne 1 -or $craft[0].Next.OpCode.Name -ne 'ldarg.0' -or
        $craft[0].Next.Next.OpCode.Name -ne 'ldc.r4' -or $craft[0].Next.Next.Operand -ne -1 -or
        $craft[0].Next.Next.Next.Operand.Name -ne 'm_craftTimer') {throw 'Review pending craft timer reset'}
}

function Test-PlacementOrderAnchors($player) {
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
}

function Test-CraftAndPlacementAnchors($gameTypes,$player) {
    Test-CraftTimerAnchor $gameTypes
    Test-PlacementOrderAnchors $player
}

function Test-CameraVisibilityAnchors($gameTypes,$player) {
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

function Test-CraftPlaceAndCamera($gameTypes) {
    $player = $gameTypes.GetType('Player')
    Test-CraftAndPlacementAnchors $gameTypes $player
    Test-CameraVisibilityAnchors $gameTypes $player
}

function Assert-EnumFields($enumType,[string]$label,[string[]]$values) {
    if (!$enumType) { throw "Missing enum $label" }
    foreach ($val in $values) {
        if (!($enumType.Fields | Where-Object Name -eq $val)) { throw "Missing $label.$val" }
    }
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
    Assert-EnumFields ($gameTypes.GetType('ProjectileType')) 'ProjectileType' @('Arrow', 'Bolt')
    Assert-EnumFields ($gameTypes.GetType('LiquidType')) 'LiquidType' @('Water', 'Tar')
    Assert-EnumFields ($gameTypes.GetType('DestructibleType')) 'DestructibleType' @('Tree')
    $wntMat = $gameTypes.GetType('WearNTear').NestedTypes | Where-Object Name -eq 'MaterialType'
    Assert-EnumFields $wntMat 'WearNTear.MaterialType' @('Wood', 'HardWood', 'Timberwood')
}

function Test-MagicaClothBinding($managed) {
    $path = Join-Path $managed 'MagicaClothV2.dll'
    if (!(Test-Path -LiteralPath $path)) { return }
    $clothTypes = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($path).MainModule
    $manager = $clothTypes.GetType('MagicaCloth2.MagicaManager')
    $field = @($manager.Fields | Where-Object {
        $_.Name -eq 'OnPreSimulation' -and $_.IsStatic -and $_.FieldType.FullName -eq 'System.Action'
    })
    if ($field.Count -ne 1) { throw 'Review MagicaCloth2.MagicaManager.OnPreSimulation binding' }
}

$count = Test-HarmonyPatches $plugin $gameTypes
Test-DepositMeleeAndRepair $gameTypes
Test-ReflectedMembers $gameTypes
Test-CraftPlaceAndCamera $gameTypes
Test-ArrowBindings $gameTypes
Test-MagicaClothBinding $managed
if (!$count) { throw 'No patches discovered' }
"Verified $count Harmony targets and injected parameters."
