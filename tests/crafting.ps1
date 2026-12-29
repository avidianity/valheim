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
$craft.GetMethod('Invalidate',$static).Invoke($null,$null)
if ($expiry.GetValue($null) -ne 0 -or $count.Invoke($cache,@('Fish',1)) -or
    $null -ne $example.Invoke($cache,@('Fish',1))) {throw 'Chest preview survived invalidation'}
foreach ($hook in 'UseChanged','ContentsChanged','Forget') {
    $method = $module.GetType('ValheimQoL.BuildChests').Methods | Where-Object Name -eq $hook
    if ('Invalidate' -notin $method.Body.Instructions.Operand.Name) {throw "Missing stock invalidation in $hook"}
}
'Passed crafting stock, split payments, quality selection, cancellation, retry and duplicate commit checks.'
