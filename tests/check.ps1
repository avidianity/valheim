# Validate Harmony targets using metadata only. Does not launch Unity or install the plugin.
param([string]$DedicatedDir)
$ErrorActionPreference = 'Stop'
$game = $env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\BepInEx\core\Mono.Cecil.dll"))
$managed = if ($DedicatedDir) { Join-Path $DedicatedDir 'valheim_server_Data\Managed' } else { Join-Path $game 'valheim_Data\Managed' }
$gameTypes = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$managed\assembly_valheim.dll").MainModule
$plugin = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$PSScriptRoot\..\artifacts\ValheimQoL.dll").MainModule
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
        $transpiler = $method.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'HarmonyTranspiler' }
        if ($transpiler) {
            $il = $target.Body.Instructions
            switch ($name) {
                { $_ -in 'HaveRequirementItems','SetupRequirement','GetFirstRequiredItem' } {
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
                'DoCrafting' {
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
                'TryPlacePiece' {
                    $arms = @($il | Where-Object { $_.OpCode.Name -eq 'switch' })
                    if ($arms.Count -ne 1 -or $arms[0].Next.OpCode.Name -ne 'br' -or
                        $arms[0].Next.Operand.Operand -ne 'Placed ' -or
                        $arms[0].Previous.OpCode.Name -ne 'sub' -or
                        $arms[0].Previous.Previous.OpCode.Name -ne 'ldc.i4.1') {
                        throw 'Review placement validation before requesting chest ownership'
                    }
                }
                'PlacePiece' {
                    $hooks = @($il | Where-Object {
                        $_.Operand.FullName -eq 'UnityEngine.GameObject UnityEngine.Component::get_gameObject()'
                    })
                    $spawns = @($il | Where-Object {
                        $_.Operand.DeclaringType.FullName -eq 'UnityEngine.Object' -and
                        $_.Operand.Name -eq 'Instantiate' -and
                        ($_.Operand.ReturnType.FullName -eq 'UnityEngine.GameObject' -or
                            ($_.Operand.GenericArguments.Count -eq 1 -and $_.Operand.GenericArguments[0].FullName -eq 'UnityEngine.GameObject'))
                    })
                    if ($hooks.Count -ne 1 -or $hooks[0].Previous.OpCode.Name -ne 'ldarg.1' -or $spawns.Count -ne 1) {
                        throw 'Review planting prefab selection before building for this game version'
                    }
                }
                'UpdatePlacement' {
                    $removeWrites = @($il | Where-Object { $_.OpCode.Name -eq 'stfld' -and $_.Operand.Name -eq 'm_removePressedTime' })
                    $rayMask = @($type.Fields | Where-Object { $_.Name -eq 'm_placeRayMask' -and $_.FieldType.FullName -eq 'System.Int32' })
                    $removeDebt = @($type.Fields | Where-Object { $_.Name -eq 'm_buildRemoveDebt' -and $_.FieldType.FullName -eq 'System.Int32' })
                    $rightItem = @($gameTypes.GetType('Humanoid').Methods | Where-Object {
                        $_.Name -eq 'GetRightItem' -and !$_.IsStatic -and !$_.Parameters.Count -and
                        $_.ReturnType.FullName -eq 'ItemDrop/ItemData'
                    })
                    if (!$removeWrites.Count -or $removeWrites[0].Previous.Operand.Name -ne 'get_time' -or
                        $rayMask.Count -ne 1 -or $removeDebt.Count -ne 1 -or $rightItem.Count -ne 1 -or
                        !($gameTypes.GetType('Pickable').Methods | Where-Object {
                            $_.Name -eq 'SetPicked' -and !$_.IsStatic -and $_.Parameters.Count -eq 1 -and
                            $_.Parameters[0].ParameterType.FullName -eq 'System.Boolean' -and $_.ReturnType.FullName -eq 'System.Void'
                        }) -or
                        !($gameTypes.GetType('Pickable').Fields | Where-Object {
                            $_.Name -eq 'm_pickedTime' -and !$_.IsStatic -and $_.FieldType.FullName -eq 'System.Int64'
                        })) { throw 'Review mushroom removal input and initial growth timer' }
                }
                'UpdateGui' {
                    $resize = @($il | Where-Object {
                        $_.Operand.FullName -eq 'System.Void UnityEngine.RectTransform::SetSizeWithCurrentAnchors(UnityEngine.RectTransform/Axis,System.Single)'
                    })
                    if ($resize.Count -ne 1 -or $resize[0].Previous.Previous.OpCode.Name -ne 'ldc.i4.1') {
                        throw 'Review inventory height adjustment'
                    }
                }
                'UpdateGamepad' {
                    $start = @($il | Where-Object { $_.Operand -eq 'JoyDPadLeft' })
                    $end = @($il | Where-Object { $_.Operand.FullName -eq 'System.Boolean Vector2i::op_Inequality(Vector2i,Vector2i)' })
                    if ($start.Count -ne 1 -or $end.Count -ne 1 -or
                        $start[0].Previous.OpCode.Name -ne 'stloc.0' -or
                        $start[0].Previous.Previous.Operand.Name -ne 'm_selected' -or
                        $end[0].Previous.OpCode.Name -ne 'ldloc.0' -or
                        $end[0].Previous.Previous.Operand.Name -ne 'm_selected' -or
                        $end[0].Previous.Previous.Previous.OpCode.Name -ne 'ldarg.0' -or
                        $end[0].Offset -le $start[0].Offset) { throw 'Review controller selection handling' }
                }
                default { throw "Unchecked transpiler for $type.$name" }
            }
            $count++
            continue
        }
        foreach ($p in $method.Parameters) {
            $key = $p.Name
            if ($key -eq '__exception') {
                if ($method.CustomAttributes.AttributeType.Name -notcontains 'HarmonyFinalizer' -or
                    $p.ParameterType.FullName -ne 'System.Exception') { throw "Invalid exception parameter $method" }
                continue
            }
            if ($key -eq '__state') {
                $id = "$($method.DeclaringType.FullName) $($target.FullName)"
                if (!$states.ContainsKey($id)) { $states[$id] = @{ readers = @() } }
                $typeName = $p.ParameterType.FullName.TrimEnd('&')
                if ($p.IsOut) { $states[$id]['writer'] = $typeName }
                else { $states[$id]['readers'] += $typeName }
                continue
            }
            $expected = switch -Regex ($key) {
                '^___(.+)$' {
                    $declaring = $type
                    while ($declaring) {
                        $field = $declaring.Fields | Where-Object Name -eq $Matches[1]
                        if ($field) { $field.FieldType; break }
                        if (!$declaring.BaseType) { break }
                        $declaring = $gameTypes.GetType($declaring.BaseType.FullName)
                    }
                }
                '^__(\d+)$' { $target.Parameters[[int]$Matches[1]].ParameterType }
                '^__instance$' { $type }
                '^__result$' { $target.ReturnType }
                '^[^_]' { ($target.Parameters | Where-Object Name -eq $key).ParameterType }
            }
            if (!$expected -or $expected.FullName.TrimEnd('&') -ne $p.ParameterType.FullName.TrimEnd('&')) {
                throw "Invalid $type.$name injection $p ($expected)"
            }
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
# F must be handled after targeting and before a possible guardian power.
$player = $gameTypes.GetType('Player')
$inputLoop = ($player.Methods | Where-Object Name -eq 'Update').Body.Instructions
$hover = @($inputLoop | Where-Object { $_.Operand.Name -eq 'UpdateHover' })
$power = @($inputLoop | Where-Object { $_.Operand.Name -eq 'StartGuardianPower' })
if ($hover.Count -ne 1 -or $power.Count -ne 1 -or $hover[0].Offset -ge $power[0].Offset) {throw 'Review interaction priority'}
foreach ($sig in 'System.Int32 Smelter::GetQueueSize()', 'System.Single Smelter::GetFuel()',
    'System.Void Smelter::SetFuel(System.Single)', 'System.Void Smelter::QueueOre(System.String,System.Boolean)',
    'System.Boolean Container::CheckAccess(System.Int64)') {
    $class = ($sig.Split(' ')[1] -split '::')[0]
    $methods = @($gameTypes.GetType($class).Methods | Where-Object { !$_.IsStatic -and $_.FullName -eq $sig })
    if ($methods.Count -ne 1) {throw "Review deposit binding $sig"}
}
# Repair All uses the native eligibility predicate and panel refresh methods.
$gui = $gameTypes.GetType('InventoryGui')
$attack = $gameTypes.GetType('Attack')
$swing = ($attack.Methods | Where-Object Name -eq 'DoMeleeAttack').Body.Instructions
$direction = @($swing | Where-Object { $_.Operand.FullName -eq 'System.Void Attack::GetMeleeAttackDir(UnityEngine.Transform&,UnityEngine.Vector3&)' })
$rotation = @($swing | Where-Object { $_.Operand.Name -eq 'InverseTransformDirection' })
if ($direction.Count -ne 1 -or !$rotation.Count -or $direction[0].Offset -ge $rotation[0].Offset -or
    'm_attackHeight' -notin $swing.Operand.Name -or 'm_attackOffset' -notin $swing.Operand.Name) {
    throw 'Review melee direction and swing origin'
}
foreach ($signature in 'System.Boolean InventoryGui::CanRepair(ItemDrop/ItemData)',
    'System.Void InventoryGui::UpdateRepair()', 'System.Void InventoryGui::UpdateCraftingPanel(System.Boolean)') {
    $matchesFound = @($gui.Methods | Where-Object { !$_.IsStatic -and $_.FullName -eq $signature })
    if ($matchesFound.Count -ne 1) {throw "Repair binding changed: $signature"}
}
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
# The plugin binds the private input filter once and processes the toggle in GetCameraPosition.
$containerFields = $gameTypes.GetType('Container').Fields
foreach ($field in @{m_loading='System.Boolean';m_lastRevision='System.UInt32'}.GetEnumerator()) {
    $found = @($containerFields | Where-Object { $_.Name -eq $field.Key -and $_.IsPrivate -and
        !$_.IsStatic -and $_.FieldType.FullName -eq $field.Value })
    if ($found.Count -ne 1) { throw "Review chest synchronization field $($field.Key)" }
}
# The chest payment must be based on the same costs and run before the
# backpack debit. Valheim also checks material provenance before spawning.
$recipe = ($gameTypes.GetType('InventoryGui').Methods | Where-Object Name -eq 'UpdateRecipe').Body.Instructions
$craft = @($recipe | Where-Object { $_.Operand.Name -eq 'DoCrafting' })
if ($craft.Count -ne 1 -or $craft[0].Next.OpCode.Name -ne 'ldarg.0' -or
    $craft[0].Next.Next.OpCode.Name -ne 'ldc.r4' -or $craft[0].Next.Next.Operand -ne -1 -or
    $craft[0].Next.Next.Next.Operand.Name -ne 'm_craftTimer') {throw 'Review pending craft timer reset'}
$placement = ($player.Methods | Where-Object Name -eq 'TryPlacePiece').Body.Instructions
$tag = @($placement | Where-Object {
    $_.Operand.FullName -eq 'System.Boolean Inventory::ItemCheated(Piece/Requirement[],System.Int32,System.Boolean)'
})
$spawn = @($placement | Where-Object { $_.Operand.Name -eq 'PlacePiece' })
if ($tag.Count -ne 1 -or $spawn.Count -ne 1 -or $tag[0].Offset -ge $spawn[0].Offset) {
    throw 'Review building material provenance'
}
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
    $_.Name -eq 'TakeInput' -and !$_.IsStatic -and !$_.Parameters.Count -and
        $_.ReturnType.FullName -eq 'System.Boolean'
})
if ($filter.Count -ne 1) { throw 'Player.TakeInput signature changed' }
$camera = $gameTypes.GetType('GameCamera').Methods | Where-Object Name -eq 'UpdateCamera'
$calls = @($camera.Body.Instructions | Where-Object { $_.Operand.Name -eq 'GetCameraPosition' })
if ($calls.Count -ne 1) { throw 'Review first-person toggle timing for this game build' }
# The close-camera visibility guard depends on Player.FixedUpdate hiding the
# local LOD group. Flag upstream changes to this call for visual regression testing.
$fixed = $player.Methods | Where-Object Name -eq 'FixedUpdate'
$hide = @($fixed.Body.Instructions | Where-Object {
    $_.Operand.FullName -eq 'System.Void Character::SetVisible(System.Boolean)' -and
        $_.Previous.OpCode.Name -eq 'ldc.i4.0'
})
if ($hide.Count -ne 1) { throw 'Review close-camera equipment visibility for this game build' }
# Recoverable arrows depends on vanilla projectile hit classification, liquid
# checks, lava/interior helpers, and item drop spawning.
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
if (!$count) { throw 'No patches discovered' }
"Verified $count Harmony targets and injected parameters."
