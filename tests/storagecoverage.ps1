# Execute storage logic against temporary inventories. No Unity scene, saves or running game.
. "$PSScriptRoot\deposit.ps1"
foreach ($dll in 'MonoMod.Utils','MonoMod.RuntimeDetour','0Harmony','BepInEx') {
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\BepInEx\core\$dll.dll"))
}
foreach ($dll in 'UnityEngine.UIModule','Unity.TextMeshPro','gui_framework') {
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\valheim_Data\Managed\$dll.dll"))
}

# As in map.ps1, omit the camera input initializer from an in-memory copy.
# The Windows CLR cannot resolve Unity's default Player interface methods.
$pluginType=$module.GetType('ValheimQoL.Plugin')
$initializer=$pluginType.Methods | Where-Object Name -eq '.cctor'
if ($initializer) { [void]$pluginType.Methods.Remove($initializer) }
$stream=[IO.MemoryStream]::new()
try {
    $module.Assembly.Write($stream)
    $mod=[Reflection.Assembly]::Load($stream.ToArray())
} finally { $stream.Dispose() }

# Exercise every occupancy mask for the mixed-row food cells and ammo cells.
$slots=$mod.GetType('ValheimQoL.Slots',$true)
$enabled=$mod.GetType('ValheimQoL.Plugin',$true).GetField('EnabledSlots',$static)
$space=$slots.GetMethod('SpecialtySpace',$static)
$sort=$slots.GetMethod('SortStack',$static)
function Get-PanelCell([int]$index) { [Vector2i]::new($index % 8,4+($index -shr 3)) }
$enabled.SetValue($null,$true)
foreach ($start in 6,9) {
    foreach ($mask in 0..7) {
        $inv=[Inventory]::new('Pack',$null,8,6)
        $free=[Collections.Generic.List[Vector2i]]::new()
        foreach ($i in 0..2) {
            $position=Get-PanelCell ($start+$i)
            if ($mask -band (1 -shl $i)) {
                $existing=New-Stack Used 1
                $existing.m_gridPos=$position
                $inv.GetAllItems().Add($existing)
            } else { $free.Add($position) }
        }
        $candidate=New-Stack Arrow 4 1 Ammo
        if ($start -eq 6) {
            $candidate=New-Stack Berry 2 1 Consumable
            $candidate.m_shared.m_foodEitr=8
        }
        $inv.GetAllItems().Add($candidate)
        $params=[object[]]@($inv,$candidate,$null)
        $count=$space.Invoke($null,$params)
        if ($count -ne $free.Count) {throw "Wrong free count for start $start mask $mask"}
        $expected=if($count){$free[0]}else{[Vector2i]::new(-1,-1)}
        if (!$params[2].Equals($expected)) {throw 'SpecialtySpace returned wrong first cell'}
        $before=$candidate.m_gridPos
        $sort.Invoke($null,@($inv,$candidate))
        if (!$count) {$expected=$before}
        if (!$candidate.m_gridPos.Equals($expected)) {throw 'Sort overwrote another item or chose wrong cell'}
        $candidate.m_gridPos=[Vector2i]::new(0,0)
        $sort.Invoke($null,@($inv,$candidate))
        if ($candidate.m_gridPos.y -ne 0) {throw 'Sort displaced a hotbar item'}
    }
}
$enabled.SetValue($null,$false)
$empty=[Inventory]::new('Pack',$null,8,6)
if ($space.Invoke($null,@($empty,$candidate,$null)) -ne 0) {throw 'Disabled slots used for overflow'}
$enabled.SetValue($null,$true)
if ($space.Invoke($null,@($empty,(New-Stack Hat 1 1 Helmet),$null)) -ne 0) {throw 'Spare helmet took a specialty slot'}
'Verified slot occupancy and automatic sorting.'

# Run the placement prefix, success hook, and finalizer as a nested placement.
# Cancelling the inner operation must leave the outer payment available exactly once.
$build=$mod.GetType('ValheimQoL.BuildFromChests',$true)
$payment=$mod.GetType('ValheimQoL.BuildPayment',$true)
$planned=$build.GetField('active',$static)
$available=$build.GetField('available',$static).GetValue($null)
$bag=[Inventory]::new('Bag',$null,8,4)
$bag.GetAllItems().Add((New-Stack Wood 4))
$inputs=[Collections.Generic.List[Inventory]]::new()
foreach ($amount in 3,6) {
    $source=[Inventory]::new('Stock',$null,4,2)
    $source.GetAllItems().Add((New-Stack Wood $amount))
    $ignored=New-Stack Wood 50 0
    $ignored.m_worldLevel=-1
    $source.GetAllItems().Add($ignored)
    $inputs.Add($source)
    $build.GetMethod('AddContents',$static).Invoke($null,@($source))
}
if ($available['Wood'] -ne 9) {throw 'Hammer count included out-of-world items'}
function New-Payment([int]$cost) {
    $plan=[Activator]::CreateInstance($payment,$true)
    $null=$payment.GetMethod('Require',$flags).Invoke($plan,@('Wood',$cost))
    if (!$payment.GetMethod('Plan',$flags).Invoke($plan,@($bag,$inputs))) {throw 'Unexpected shortfall'}
    return $plan
}
$outer=New-Payment 10
$planned.SetValue($null,$outer)
$state=[object[]]@(,$null)
$build.GetMethod('BeginPlacement',$static).Invoke($null,$state)
if ($null -ne $planned.GetValue($null)) {throw 'Inner placement inherited payment'}
$planned.SetValue($null,(New-Payment 6))
$place=$build.GetMethod('AfterPlace',$static)
$place.Invoke($null,@($false))
$place.Invoke($null,@($true))
if ($inputs[0].CountItems('Wood',-1,$true) -ne 3) {throw 'Cancelled placement was charged'}
$end=$build.GetMethod('EndPlacement',$static)
$end.Invoke($null,@($state[0],[InvalidOperationException]::new('Cancelled')))
if ($planned.GetValue($null) -ne $outer) {throw 'Lost outer payment on placement exception'}
$place.Invoke($null,@($true))
$place.Invoke($null,@($true))
if ($inputs[0].CountItems('Wood',-1,$true) -or $inputs[1].CountItems('Wood',-1,$true) -ne 3 -or
    $bag.CountItems('Wood',-1,$true) -ne 4) {throw 'Incorrect payment after retry'}
$planned.SetValue($null,$null)
$end.Invoke($null,@($state[0],$null))
if ($planned.GetValue($null) -ne $outer) {throw 'Early exit dropped previous payment'}
$planned.SetValue($null,$null)
'Verified nested placements, cancellation and exact storage debit.'

# Check the finalizer restores a nested recipe and clears the private payment cache.
$craft=$mod.GetType('ValheimQoL.CraftFromChests',$true)
$active=$craft.GetField('active',$static)
$paymentView=$craft.GetField('paymentView',$static)
$expires=$craft.GetField('expires',$static)
$stateType=$craft.GetNestedType('State',[Reflection.BindingFlags]::NonPublic)
$state=[Activator]::CreateInstance($stateType)
$stateType.GetField('Entered',$flags).SetValue($state,$true)
$stateType.GetField('Previous',$flags).SetValue($state,$outer)
$active.SetValue($null,(New-Payment 5))
$expires.SetValue($null,[single]10)
$paymentView.SetValue($null,$true)
$craft.GetMethod('End',$static).Invoke($null,@($state,[InvalidOperationException]::new('Interrupted craft')))
if ($paymentView.GetValue($null) -or $expires.GetValue($null) -or $active.GetValue($null) -ne $outer) {
    throw 'Crafting cancellation leaked payment or cached stock'
}
$active.SetValue($null,$null)
$craft.GetMethod('ClearTips',$static).Invoke($null,$null)
$wait=$craft.GetField('wait',$static).GetValue($null)
$waitType=$wait.GetType()
$null=$waitType.GetMethod('Defer',$flags).Invoke($wait,@([single]100,[single]2,$outer,$false))
$finishFrame=$waitType.GetMethod('FinishFrame',$flags)
if ($finishFrame.Invoke($wait,@([single]3)) -ne 3 -or $finishFrame.Invoke($wait,@([single]-1)) -ne -1) {
    throw 'A vanilla timer change was overwritten or replayed'
}
$craft.GetMethod('Resume',$static).Invoke($null,@([single]-1))
if ($waitType.GetProperty('Pending',$flags).GetValue($wait)) {throw 'Aborted craft left a retry scheduled'}
'Verified nested crafting and timer cancellation.'

# Exercise the real IL rewriters with labelled inventory calls. Labels must
# follow newly injected arguments so existing jumps retain a balanced stack.
function New-CallList([Reflection.MethodInfo]$method) {
    $list=[Collections.Generic.List[HarmonyLib.CodeInstruction]]::new()
    $list.Add([HarmonyLib.CodeInstruction]::new([Reflection.Emit.OpCodes]::Callvirt,$method))
    return ,$list
}
$countItems=[Inventory].GetMethod('CountItems',[type[]]@([string],[int],[bool]))
$generator=[Reflection.Emit.DynamicMethod]::new('Labels',[void],[Type[]]@()).GetILGenerator()
foreach ($wrapper in 'Counts','Display','Choice','Resize') {
    $target=$craft
    $calls=New-CallList $countItems
    $expected='Count'
    if ($wrapper -eq 'Choice') {
        $getter=[Inventory].GetMethod('GetItem',[type[]]@([string],[int],[bool]))
        $calls.Add([HarmonyLib.CodeInstruction]::new([Reflection.Emit.OpCodes]::Callvirt,$getter))
    } elseif ($wrapper -eq 'Display') {
        $expected='DisplayCount'
    } elseif ($wrapper -eq 'Resize') {
        $target=$mod.GetType('ValheimQoL.SlotUI',$true)
        $calls=New-CallList ([UnityEngine.RectTransform].GetMethod('SetSizeWithCurrentAnchors'))
        $expected='SetGridSize'
    }
    $entry=$generator.DefineLabel()
    $calls[0].labels.Add($entry)
    $patched=$target.GetMethod($wrapper,$static).Invoke($null,(,$calls))
    if (!$patched[0].labels.Contains($entry)) {throw "Lost entry label in $wrapper"}
    $i=0
    if ($wrapper -in 'Resize','Display') {
        $i=1
        if ($patched[0].opcode.Name -ne 'ldarg.0' -or $patched[1].labels.Count) {throw "Incorrect argument injection in $wrapper"}
    }
    if ($patched[$i].opcode.Name -ne 'call' -or $patched[$i].operand.Name -ne $expected) {throw "Missing $expected"}
    if ($wrapper -eq 'Choice' -and $patched[1].operand.Name -ne 'Ingredient') {throw 'Ingredient lookup was not replaced'}
}
'Verified inventory resize, ingredient selection, and recipe display rewrites.'

# A chest must be inside at least one station's horizontal radius. Height
# differences and iteration order must never change access.
$buildChests=$mod.GetType('ValheimQoL.BuildChests',$true)
$covered=$buildChests.GetMethod('Covered',$static)
$rangeType=$buildChests.GetNestedType('StationRange',[Reflection.BindingFlags]::NonPublic)
$ranges=[Activator]::CreateInstance($covered.GetParameters()[0].ParameterType)
if ($covered.Invoke($null,@($ranges,[UnityEngine.Vector3]::new(0,0,0)))) {throw 'No station granted access'}
foreach ($center in -30,30) {
    $range=[Activator]::CreateInstance($rangeType)
    $rangeType.GetField('Center',$flags).SetValue($range,[UnityEngine.Vector3]::new($center,0,0))
    $rangeType.GetField('Radius',$flags).SetValue($range,[single]20)
    $ranges.Add($range)
}
foreach ($pass in 1,2) {
    foreach ($x in -50,-49,-30,-11,-10,0,10,11,30,49,50) {
        $inside=$covered.Invoke($null,@($ranges,[UnityEngine.Vector3]::new($x,50,0)))
        if ($inside -ne ([Math]::Abs([Math]::Abs($x)-30) -lt 20)) {throw "Incorrect station access at $x"}
    }
    $ranges.Reverse()
}
# An ordinary six-row container is not a player backpack. Only explicitly
# extended inventories gain the extra cells and then only at height six.
$storage=$mod.GetType('ValheimQoL.SlotStorage',$true)
$isExtended=$storage.GetMethod('Active',$static)
if ($isExtended.Invoke($null,@($empty))) {throw 'Foreign six-row inventory treated as backpack'}
$storage.GetMethod('Extend',$static).Invoke($null,@($bag))
if (!$isExtended.Invoke($null,@($bag)) -or $bag.CountItems('Wood',-1,$true) -ne 4) {throw 'Extension lost contents'}
$bag.SetHeight(4)
if ($isExtended.Invoke($null,@($bag))) {throw 'Collapsed backpack still active'}
'Verified station range and backpack registration boundaries.'
