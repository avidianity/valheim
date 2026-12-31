# Reuse offline game assembly loading and contention checks. No live game or save files.
. "$PSScriptRoot\contention.ps1" -TemporaryInventories
$static = [Reflection.BindingFlags]'NonPublic,Static'
$craft = $mod.GetType('ValheimQoL.CraftFromChests',$true)
$stockType = $mod.GetType('ValheimQoL.CraftStock',$true)
$stock = [Activator]::CreateInstance($stockType,$true)
$active = $craft.GetField('active',$static)
$quality = $payType.GetField('Quality',$flags)
$add = $stockType.GetMethod('Add',$flags)
$count = $stockType.GetMethod('Count',$flags)
$example = $stockType.GetMethod('Example',$flags)
$plan = $payType.GetMethod('Plan',$flags)
$require = $payType.GetMethod('Require',$flags)
$finish = $payType.GetMethod('Finish',$flags)
$commit = $craft.GetMethod('Commit',$static)
function New-TestStock {
    $inv = [Inventory]::new('Craft',$null,8,4)
    [Inventory].GetField('m_temoraryInventory',[Reflection.BindingFlags]'NonPublic,Public,Instance').SetValue($inv,$true)
    return $inv
}
function Add-TestMaterial($inv,$name,$units,$level,$world=0,$tagged=$false) {
    $item = [Runtime.Serialization.FormatterServices]::GetUninitializedObject([ItemDrop+ItemData])
    $item.m_shared = [Runtime.Serialization.FormatterServices]::GetUninitializedObject([ItemDrop+ItemData+SharedData])
    $item.m_shared.m_name=$name
    $item.m_quality=$level
    $item.m_stack=$units
    $item.m_worldLevel=$world
    $item.m_cheated=$tagged
    $inv.GetAllItems().Add($item)
}
# Run the same Count wrapper as the red ingredient label (-1) and the
# craft button (quality 1). Only substitute station discovery in memory.
$copy = [Mono.Cecil.AssemblyDefinition]::ReadAssembly([IO.MemoryStream]::new([IO.File]::ReadAllBytes($PluginPath)))
$copy.MainModule.AssemblyResolver.AddSearchDirectory("$game\valheim_Data\Managed")
$copy.MainModule.AssemblyResolver.AddSearchDirectory("$game\BepInEx\core")
$preview = $copy.MainModule.GetType('ValheimQoL.CraftFromChests').Methods | Where-Object Name -eq Preview
$preview.Body.Instructions.Clear()
$preview.Body.Variables.Clear()
$il = $preview.Body.GetILProcessor()
$il.Emit([Mono.Cecil.Cil.OpCodes]::Ldc_I4_1)
$il.Emit([Mono.Cecil.Cil.OpCodes]::Ret)
$buffer = [IO.MemoryStream]::new()
$copy.Write($buffer)
$menu = [Reflection.Assembly]::Load($buffer.ToArray())
$copy.Dispose()
$buffer.Dispose()
$menuCraft = $menu.GetType('ValheimQoL.CraftFromChests')
$menuStock = $menuCraft.GetField('stock',$static).GetValue($null)
$menuCount = $menuCraft.GetMethod('Count',$static)
foreach ($stored in 5,6,9) {
    $pack = New-TestStock
    $chest = New-TestStock
    Add-TestMaterial $pack '$item_copper' 4 1
    Add-TestMaterial $chest '$item_copper' $stored 1
    $inputs.Clear()
    $inputs.Add($chest)
    $menuStock.GetType().GetMethod('Clear',$flags).Invoke($menuStock,$null)
    $menuStock.GetType().GetMethod('Add',$flags).Invoke($menuStock,@($chest))
    foreach ($q in -1,1) {
        $total = $menuCount.Invoke($null,@($pack,'$item_copper',$q,$true))
        if ($total -ne 4+$stored) {throw "Wrong combined copper count for quality $q"}
    }
    $payment = [Activator]::CreateInstance($payType,$true)
    $require.Invoke($payment,@('$item_copper',10))
    $ready = $plan.Invoke($payment,@($pack,$inputs))
    if ($ready -ne ($stored -ge 6)) {throw 'Wrong copper eligibility'}
    if ($ready) {
        $active.SetValue($null,$payment)
        $pack.RemoveItem('$item_copper',10,-1,$true)
        $commit.Invoke($null,$null)
        $active.SetValue($null,$null)
    }
    if ($pack.CountItems('$item_copper',-1,$true) -ne $(if ($ready) {0} else {4}) -or
        $chest.CountItems('$item_copper',-1,$true) -ne $(if ($ready) {$stored-6} else {$stored})) {
        throw 'Split copper charge incorrect'
    }
}
'Verified 4 carried copper plus 5, 6 or 9 stored for a cost of 10.'
# Simulate a forge producing the final four bronze using only carried inputs.
# Its payment view omitted a syncing chest. Vanilla rebuilds the recipe list
# immediately after Commit, before the DoCrafting finalizer can run.
$pack = New-TestStock
$chest = New-TestStock
$inputs.Clear()
$inputs.Add($chest)
Add-TestMaterial $chest '$item_bronze' 6 1
Add-TestMaterial $chest '$item_roundlog' 3 1
$menuStock.GetType().GetMethod('Clear',$flags).Invoke($menuStock,$null)
$menuCraft.GetField('paymentView',$static).SetValue($null,$true)
$menuCraft.GetField('expires',$static).SetValue($null,[single]30)
Add-TestMaterial $pack '$item_bronze' 4 1
$menuCraft.GetMethod('Commit',$static).Invoke($null,$null)
if ($menuCraft.GetField('expires',$static).GetValue($null) -ne 0) {throw 'Forge payment leaked into the pickaxe menu'}
$menuStock.GetType().GetMethod('Add',$flags).Invoke($menuStock,@($chest))
$payment = [Activator]::CreateInstance($payType,$true)
foreach ($row in @(@('$item_bronze',10),@('$item_roundlog',3))) {
    foreach ($q in -1,1) {
        if ($menuCount.Invoke($null,@($pack,$row[0],$q,$true)) -ne $row[1]) {throw 'Wrong pickaxe availability'}
    }
    $require.Invoke($payment,@($row[0],$row[1]))
}
if (!$plan.Invoke($payment,@($pack,$inputs))) {throw 'Fresh bronze not included in pickaxe payment'}
$active.SetValue($null,$payment)
$pack.RemoveItem('$item_bronze',10,-1,$true)
$commit.Invoke($null,$null)
$active.SetValue($null,$null)
if ($pack.GetAllItems().Count -or $chest.GetAllItems().Count) {throw 'Incorrect pickaxe debit'}
$tipType = $craft.GetNestedType('Breakdown',[Reflection.BindingFlags]::NonPublic)
$tip = [Activator]::CreateInstance($tipType,$true)
$format = $tipType.GetMethod('Format',$flags)
if ($format.Invoke($tip,@('Bronze',4,6)) -notmatch '4 .* 6 = 10$' -or
    $format.Invoke($tip,@('Bronze',5,5)) -notmatch '5 .* 5 = 10$') {throw 'Stale split tooltip'}
'Verified fresh bronze plus stored bronze and core wood for a pickaxe.'
$bag = New-TestStock
$left = New-TestStock
$right = New-TestStock
$inputs.Clear()
$inputs.Add($left)
$inputs.Add($right)
Add-TestMaterial $bag Wood 2 1
Add-TestMaterial $left Wood 3 1
Add-TestMaterial $right Wood 7 1
Add-TestMaterial $right Stone 5 1
Add-TestMaterial $right Stone 8 1 -1
Add-TestMaterial $left Fish 9 1 0 $true
Add-TestMaterial $left Fish 1 2
Add-TestMaterial $right Fish 3 2
Add-TestMaterial $bag Fish 1 2
foreach($inv in $inputs){$add.Invoke($stock,@($inv))}
foreach($row in @(@('Wood',1,10),@('Stone',-1,5),@('Fish',1,9),@('Fish',2,4),@('Fish',-1,13),@('Fish',3,0))){
    if ($count.Invoke($stock,@($row[0],$row[1])) -ne $row[2]) {throw "Bad preview $row"}
}
if ($example.Invoke($stock,@('Fish',2)).m_quality -ne 2){throw 'Wrong output quality'}
$pay = [Activator]::CreateInstance($payType,$true)
$require.Invoke($pay,@('Wood',6))
$require.Invoke($pay,@('Wood',3))
$require.Invoke($pay,@('Stone',4))
if (!$plan.Invoke($pay,@($bag,$inputs))){throw 'Combined batch unavailable'}
if ($null -ne $finish.Invoke($pay,@($false))){throw 'Cancelled plan charged'}
if ($left.CountItems('Wood',-1,$true) -ne 3){throw 'Planning spent resources'}
$inputs.RemoveAt(1)
if ($plan.Invoke($pay,@($bag,$inputs)) -or $null -ne $finish.Invoke($pay,@($true))){throw 'Stale plan reused'}
$inputs.Add($right)
if (!$plan.Invoke($pay,@($bag,$inputs))){throw 'Retry failed'}
$active.SetValue($null,$pay)
# Mirror vanilla ConsumeResources before charging the remainder.
$bag.RemoveItem('Wood',9,-1,$true)
$bag.RemoveItem('Stone',4,-1,$true)
$commit.Invoke($null,$null)
$commit.Invoke($null,$null)
if ($bag.CountItems('Wood',-1,$true) -or $left.CountItems('Wood',-1,$true) -or
    $right.CountItems('Wood',-1,$true) -ne 3 -or $right.CountItems('Stone',-1,$true) -ne 1 -or
    $right.CountItems('Stone',-1,$false) -ne 9){throw 'Incorrect multi-material payment'}
$pay = [Activator]::CreateInstance($payType,$true)
$quality.SetValue($pay,2)
$require.Invoke($pay,@('Fish',4))
if (!$plan.Invoke($pay,@($bag,$inputs)) -or $payType.GetMethod('HasCheatedMaterials',$flags).Invoke($pay,$null)){
    throw 'Mixed grades or wrong provenance'
}
$active.SetValue($null,$pay)
$craft.GetMethod('ConsumeOne',$static).Invoke($null,@($bag,'Fish',4,2,$true))
if ($bag.CountItems('Fish',2,$true) -or $left.CountItems('Fish',2,$true) -or
    $left.CountItems('Fish',1,$true) -ne 9 -or $right.CountItems('Fish',2,$true) -ne 1){
    throw 'Incorrect alternative ingredient debit'
}
if ($plan.Invoke($pay,@($bag,$inputs))){throw 'Wrong grade substituted'}
$active.SetValue($null,$null)
$stockType.GetMethod('Clear',$flags).Invoke($stock,$null)
if ($null -ne $example.Invoke($stock,@('Fish',1))){throw 'Retained stale example'}
# The open chest path must evict both the count and the sample used by
# alternative recipes before the next scheduled menu refresh.
$cache = $craft.GetField('stock',$static).GetValue($null)
$expiry = $craft.GetField('expires',$static)
$expiry.SetValue($null,[single]12)
$add.Invoke($cache,@($left))
if (!$count.Invoke($cache,@('Fish',1))) {throw 'Missing cached fish'}
$nextCount = $mod.GetType('ValheimQoL.BuildFromChests').GetField('nextCount',$static)
$nextCount.SetValue($null,[single]15)
$mod.GetType('ValheimQoL.BuildChests').GetMethod('InvalidateMenus',$static).Invoke($null,$null)
if ($nextCount.GetValue($null) -ne 0) {throw 'Hammer preview survived chest change'}
if ($expiry.GetValue($null) -ne 0 -or $count.Invoke($cache,@('Fish',1)) -or
    $null -ne $example.Invoke($cache,@('Fish',1))) {throw 'Chest preview survived invalidation'}
foreach ($hook in 'UseChanged','ContentsChanged','Forget','RegisterStorage') {
    $method = $module.GetType('ValheimQoL.BuildChests').Methods | Where-Object Name -eq $hook
    if ('InvalidateMenus' -notin $method.Body.Instructions.Operand.Name) {throw "Missing stock invalidation in $hook"}
}
# Simulate the vanilla timer reset immediately after each attempted craft.
$wait = $craft.GetField('wait',$static).GetValue($null)
$defer = $wait.GetType().GetMethod('Defer',$flags)
$due = $wait.GetType().GetMethod('Due',$flags)
$expired = $wait.GetType().GetMethod('Expired',$flags)
$resume = $craft.GetMethod('Resume',$static)
function Read-CraftTimer {
    $timer = [object[]]@([single]-1)
    $resume.Invoke($null,$timer)
    return $timer[0]
}
# Scene teardown references Unity's CraftingStation. Check its call without
# loading Unity's default interface methods into Windows PowerShell.
Assert-CallOrder CraftFromChests Close ResetWait Invalidate
Assert-CallOrder CraftFromChests Authorize Changed PrepareCraft
$changedCost = $wait.GetType().GetMethod('Changed',$flags)
$original = [Activator]::CreateInstance($payType,$true)
$quality.SetValue($original,2)
$require.Invoke($original,@('Fish',4))
if ($defer.Invoke($wait,@([single]10,[single]2,$null,$false))) {throw 'Deferred without a selected ingredient'}
if (!$defer.Invoke($wait,@([single]10,[single]2,$null,$true))) {throw 'Stale empty craft wait not deferred'}
$craft.GetMethod('ResetWait',$static).Invoke($null,$null)
foreach ($stop in 'CancelCraft','HideMenu','NewCraft') {
    if (!$defer.Invoke($wait,@([single]10,[single]2,$original,$false))) {throw 'Transfer not deferred'}
    foreach ($row in @(@('Fish',2,4,$false),@('Fish',1,4,$true),@('Fish',2,8,$true),@('Salmon',2,4,$true))) {
        $candidate = [Activator]::CreateInstance($payType,$true)
        $quality.SetValue($candidate,$row[1])
        $require.Invoke($candidate,@($row[0],$row[2]))
        if ($changedCost.Invoke($wait,@($candidate)) -ne $row[3]) {throw "Bad retry cost check $row"}
    }
    $craft.GetMethod($stop,$static).Invoke($null,$null)
    if ((Read-CraftTimer) -ne -1) {throw "Craft resumed after $stop"}
    if ($changedCost.Invoke($wait,@($candidate))) {throw "Previous cost retained after $stop"}
}
if ($defer.Invoke($wait,@([single]10,[single]-1,$original,$false))) {throw 'Inactive timer revived'}
for ($i=0; $i -lt 8; $i++) {
    $now = [single](10 + 0.25*$i)
    if (!$due.Invoke($wait,@($now,[single]2))) {throw 'Retry missed'}
    if (!$defer.Invoke($wait,@($now,[single]2,$original,$false)) -or (Read-CraftTimer) -ne 2) {throw 'Wait dropped'}
    if ($due.Invoke($wait,@([single]($now+0.1),[single]2)) -or (Read-CraftTimer) -ne 2) {throw 'Retry not throttled'}
}
if (!$expired.Invoke($wait,@([single]12)) -or $defer.Invoke($wait,@([single]12,[single]2,$original,$false))) {throw 'Deadline extended'}
if ((Read-CraftTimer) -ne -1) {throw 'Timeout resurrected timer'}
$null = $defer.Invoke($wait,@([single]20,[single]2,$original,$false))
if ((Read-CraftTimer) -ne 2 -or !$due.Invoke($wait,@([single]20.3,[single]2))) {throw 'Retry unavailable'}
$craft.GetMethod('ResetWait',$static).Invoke($null,$null)
if ((Read-CraftTimer) -ne -1) {throw 'Successful craft repeated'}
'Passed crafting stock, split payments, quality selection, cancellation, retry and duplicate commit checks.'
