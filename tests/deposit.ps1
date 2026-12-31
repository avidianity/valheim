. "$PSScriptRoot\contention.ps1" -TemporaryInventories
$null = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\valheim_Data\Managed\UnityEngine.SharedInternalsModule.dll"))
$static = [Reflection.BindingFlags]'NonPublic,Static'
$quick = $mod.GetType('ValheimQoL.QuickDeposit',$true)
$machine = $mod.GetType('ValheimQoL.MachineFill',$true)
$capacity = $machine.GetMethod('Capacity',$static)
foreach ($row in @(@(20,0,20),@(20,1.1,18),@(20,19,1),@(20,19.01,0),@(10,10,0),
    @(10,11,0),@(25,4,21),@(25,-1,0),@(25,[single]::NaN,0))) {
    if ($capacity.Invoke($null,@($row[0],[single]$row[1])) -ne $row[2]) {throw "Invalid capacity $row"}
}
Assert-CallOrder QuickDeposit Deposit Allowed Ready
Assert-CallOrder QuickDeposit Deposit Ready DepositChest
Assert-CallOrder QuickDeposit Deposit Ready Load
Assert-CallOrder QuickDeposit Grant Allowed SetOwner
Assert-CallOrder MachineFill Add Owned RemoveItem
Assert-CallOrder MachineFill Transfer Compatible Add
Assert-CallOrder MachineFill Add RemoveItem Compatible
Assert-CallOrder MachineFill Owned IsValid IsOwner
Assert-CallOrder MachineFill Add RemoveItem Refund
Assert-CallOrder QuickDeposit Deposit GetValue Allowed
$add = ($module.GetType('ValheimQoL.MachineFill').Methods | Where-Object Name -eq Add).Body.Instructions
$ops = @($add | ForEach-Object { $_.Operand.Name })
if ([array]::LastIndexOf($ops,'Owned') -le $ops.IndexOf('RemoveItem') -or $ops -contains 'GetComponent') {
    throw 'Machine handoff check missing'
}
foreach ($field in 'Queue','SetFuel') {
    if ($ops.IndexOf($field) -le $ops.IndexOf('RemoveItem')) {throw "Missing debit before $field"}
}
function New-Stack($name,$amount,$row=1,$type='Material'){
    $item=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([ItemDrop+ItemData])
    $item.m_shared=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([ItemDrop+ItemData+SharedData])
    $item.m_shared.m_itemType=$type
    $item.m_shared.m_maxStackSize=50
    $item.m_shared.m_name=$name
    $item.m_quality=1
    $item.m_stack=$amount
    $item.m_gridPos=[Vector2i]::new(0,$row)
    return $item
}
$eligible=$quick.GetMethod('Material',$static)
foreach ($type in 'Material','Consumable','Trophy','Helmet','Ammo','Tool','OneHandedWeapon'){
    foreach ($row in -1,0,3,4,5){
        $item=New-Stack Wood 8 $row $type
        if ($eligible.Invoke($null,@($item)) -ne ($type -eq 'Material' -and $row -ge 0 -and $row -lt 4)) {throw "Deposit filter $row $type"}
        $item.m_equipped=$true
        if ($eligible.Invoke($null,@($item))) {throw 'Took equipped item'}
    }
}
$writable=[Func[bool]]{return $true}
$stack=$quick.GetMethod('Stack',$static)
$bag=[Inventory]::new('Pack',$null,8,6)
$box=[Inventory]::new('Chest',$null,1,1)
$bag.GetAllItems().Add((New-Stack Wood 10))
$bag.GetAllItems().Add((New-Stack Coal 4 2))
$box.GetAllItems().Add((New-Stack Wood 47 0))
$bag.GetAllItems()[0].m_cheated=$true
if ($stack.Invoke($null,@($bag,$box,$writable)) -ne 0) {throw 'Targeted merge lost provenance'}
$bag.GetAllItems()[0].m_cheated=$false
if ($stack.Invoke($null,@($bag,$box,$writable)) -ne 3 -or $stack.Invoke($null,@($bag,$box,$writable)) -ne 0) {throw 'Partial transfer or repeat failed'}
if ($bag.CountItems('Wood',-1,$true) -ne 7 -or $bag.CountItems('Coal',-1,$true) -ne 4) {throw 'Unexpected material loss'}
$box=[Inventory]::new('Chest',$null,2,1)
if ($stack.Invoke($null,@($bag,$box,$writable)) -ne 0) {throw 'Empty chest took unmatched materials'}
$box.GetAllItems().Add((New-Stack Wood 47 0))
if ($stack.Invoke($null,@($bag,$box,$writable)) -ne 7 -or $box.CountItems('Wood',-1,$true) -ne 54 -or
    $bag.CountItems('Coal',-1,$true) -ne 4) {throw 'Spill into free chest slot failed'}
foreach ($scenario in 'AccessLost','StackRemoved') {
    $bag=[Inventory]::new('Pack',$null,8,4)
    $box=[Inventory]::new('Chest',$null,4,1)
    $box.GetAllItems().Add((New-Stack Wood 1 0))
    $bag.GetAllItems().Add((New-Stack Wood 3 1))
    $other=New-Stack Wood 6 2
    $bag.GetAllItems().Add($other)
    $gate=[Func[bool]]{
        if ($box.CountItems('Wood',-1,$true) -gt 1) {
            if ($scenario -eq 'AccessLost') {return $false}
            $null=$bag.RemoveItem($other)
        }
        return $true
    }
    if ($stack.Invoke($null,@($bag,$box,$gate)) -ne 3 -or $box.CountItems('Wood',-1,$true) -ne 4) {
        throw "Unsafe second transfer on $scenario"
    }
}
foreach ($width in 1,5) {
    $bag=[Inventory]::new('Pack',$null,8,6)
    $box=[Inventory]::new('Chest',$null,$width,1)
    $deer=New-Stack TrophyDeer 1 3 Trophy
    $stored=New-Stack TrophyDeer 7 0 Trophy
    $deer.m_shared.m_maxStackSize=$stored.m_shared.m_maxStackSize=20
    $bag.GetAllItems().Add($deer)
    $bag.GetAllItems().Add((New-Stack TrophyBoar 2 2 Trophy))
    $bag.GetAllItems().Add((New-Stack TrophyDeer 2 4 Trophy))
    $box.GetAllItems().Add($stored)
    if ($stack.Invoke($null,@($bag,$box,$writable)) -ne 1 -or $stored.m_stack -ne 8 -or
        $bag.CountItems('TrophyDeer',-1,$true) -ne 2 -or $bag.CountItems('TrophyBoar',-1,$true) -ne 2 -or
        $stack.Invoke($null,@($bag,$box,$writable)) -ne 0) {throw "Deer trophy deposit failed for width $width"}
}
foreach ($width in 1,5) {
    $bag=[Inventory]::new('Pack',$null,8,6)
    $box=[Inventory]::new('Chest',$null,$width,1)
    $buke=New-Stack Pukeberries 4 2 Consumable
    $stored=New-Stack Pukeberries 3 0 Consumable
    $buke.m_shared.m_maxStackSize=$stored.m_shared.m_maxStackSize=20
    $bag.GetAllItems().Add($buke)
    $bag.GetAllItems().Add((New-Stack Raspberry 5 1 Consumable))
    $bag.GetAllItems().Add((New-Stack Pukeberries 6 4 Consumable))
    $box.GetAllItems().Add($stored)
    if ($stack.Invoke($null,@($bag,$box,$writable)) -ne 4 -or $stored.m_stack -ne 7 -or
        $bag.CountItems('Pukeberries',-1,$true) -ne 6 -or $bag.CountItems('Raspberry',-1,$true) -ne 5 -or
        $stack.Invoke($null,@($bag,$box,$writable)) -ne 0) {throw "Consumable deposit failed for width $width"}
}
$refund=$machine.GetMethod('Refund',$static)
foreach ($case in @(@(10,0),@(10,4),@(6,2))) {
    $pack=[Inventory]::new('Pack',$null,1,1)
    $wood=New-Stack Wood 10 0
    $wood.m_customData=[Collections.Generic.Dictionary[string,string]]::new()
    $pack.GetAllItems().Add($wood)
    if (!$pack.RemoveItem($wood,$case[0])) {throw 'Debit failed'}
    $refund.Invoke($null,@($pack,$wood,$case[0],$case[1]))
    if ($pack.CountItems('Wood',-1,$true) -ne (10-$case[1])) {throw 'Machine refund mismatch'}
}
'Verified protected slots, access order, chest capacity, machine limits and refunds.'
