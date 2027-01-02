. "$PSScriptRoot\contention.ps1" -TemporaryInventories
$null = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\valheim_Data\Managed\UnityEngine.SharedInternalsModule.dll"))
$static = [Reflection.BindingFlags]'NonPublic,Static'
$quick = $mod.GetType('ValheimQoL.QuickDeposit',$true)
$machine = $mod.GetType('ValheimQoL.MachineFill',$true)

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

function Test-MachineCapacityAndOrders {
    $capacity = $machine.GetMethod('Capacity',$static)
    foreach ($row in @(@(20,0,20),@(20,1.1,18),@(20,19,1),@(20,19.01,0),@(10,10,0),
        @(10,11,0),@(25,4,21),@(25,-1,0),@(25,[single]::NaN,0))) {
        if ($capacity.Invoke($null,@($row[0],[single]$row[1])) -ne $row[2]) {throw "Invalid capacity $row"}
    }
    foreach ($order in @(
        @('QuickDeposit','Deposit','Allowed','Ready'),
        @('QuickDeposit','Deposit','Ready','DepositChest'),
        @('QuickDeposit','Deposit','Ready','Load'),
        @('QuickDeposit','Grant','Allowed','SetOwner'),
        @('MachineFill','Add','Owned','RemoveItem'),
        @('MachineFill','Transfer','Compatible','Add'),
        @('MachineFill','Add','RemoveItem','Compatible'),
        @('MachineFill','Owned','IsValid','IsOwner'),
        @('MachineFill','Add','RemoveItem','Refund'),
        @('QuickDeposit','Deposit','GetValue','Allowed')
    )) {
        Assert-CallOrder $order[0] $order[1] $order[2] $order[3]
    }
    $add = ($module.GetType('ValheimQoL.MachineFill').Methods | Where-Object Name -eq Add).Body.Instructions
    $ops = @($add | ForEach-Object { $_.Operand.Name })
    if ([array]::LastIndexOf($ops,'Owned') -le $ops.IndexOf('RemoveItem') -or $ops -contains 'GetComponent') {
        throw 'Machine handoff check missing'
    }
    foreach ($field in 'Queue','SetFuel') {
        if ($ops.IndexOf($field) -le $ops.IndexOf('RemoveItem')) {throw "Missing debit before $field"}
    }
}

function Test-PackEligibility($eligible,$markSlots) {
    $dedicatedBag=[Inventory]::new('Pack',$null,8,6)
    $markSlots.Invoke($null,@($dedicatedBag))
    $haldorBag=[Inventory]::new('Pack',$null,8,6)
    foreach ($type in 'Material','Consumable','Trophy','Misc','Helmet','Ammo','Tool','OneHandedWeapon'){
        foreach ($row in -1,0,3,4,5,6){
            $item=New-Stack Wood 8 $row $type
            if ($eligible.Invoke($null,@($dedicatedBag,$item)) -ne ($row -ge 0 -and $row -lt 4)) {throw "Dedicated filter $row $type"}
            if ($eligible.Invoke($null,@($haldorBag,$item)) -ne ($row -ge 0 -and $row -lt 6)) {throw "Haldor filter $row $type"}
            $item.m_equipped=$true
            if ($eligible.Invoke($null,@($dedicatedBag,$item)) -or $eligible.Invoke($null,@($haldorBag,$item))) {throw 'Took equipped item'}
        }
    }
}

function Test-WoodStackTransfers($stack,$markSlots,$writable) {
    $bag=[Inventory]::new('Pack',$null,8,6)
    $markSlots.Invoke($null,@($bag))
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
}

function Test-WoodStackAccessGates($stack) {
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
}

function Test-WoodStackAndGates($stack,$markSlots,$writable) {
    Test-WoodStackTransfers $stack $markSlots $writable
    Test-WoodStackAccessGates $stack
}

function Test-DedicatedCategoryDeposit($stack,$markSlots,$writable,[hashtable]$spec) {
    foreach ($width in 1,5) {
        $bag=[Inventory]::new('Pack',$null,8,6)
        $markSlots.Invoke($null,@($bag))
        $box=[Inventory]::new('Chest',$null,$width,1)
        $packItem=New-Stack $spec.Item $spec.PackAmt $spec.PackRow $spec.Type
        $stored=New-Stack $spec.Item $spec.ChestAmt 0 $spec.Type
        $packItem.m_shared.m_maxStackSize=$stored.m_shared.m_maxStackSize=20
        $bag.GetAllItems().Add($packItem)
        $bag.GetAllItems().Add((New-Stack $spec.Other $spec.OtherAmt $spec.OtherRow $spec.Type))
        $bag.GetAllItems().Add((New-Stack $spec.Item $spec.DedAmt 4 $spec.Type))
        $box.GetAllItems().Add($stored)
        $moved=$stack.Invoke($null,@($bag,$box,$writable))
        $repeat=$stack.Invoke($null,@($bag,$box,$writable))
        if ($moved -ne $spec.PackAmt -or $stored.m_stack -ne ($spec.ChestAmt+$spec.PackAmt) -or
            $bag.CountItems($spec.Item,-1,$true) -ne $spec.DedAmt -or
            $bag.CountItems($spec.Other,-1,$true) -ne $spec.OtherAmt -or $repeat -ne 0) {
            throw "$($spec.Label) failed for width $width"
        }
    }
}

function Test-MiscAndProtectedAmmo($stack,$markSlots,$writable) {
    foreach ($width in 1,5) {
        $bag=[Inventory]::new('Pack',$null,8,6)
        $markSlots.Invoke($null,@($bag))
        $box=[Inventory]::new('Chest',$null,$width,1)
        $seed=New-Stack AncientSeed 3 2 Misc
        $stored=New-Stack AncientSeed 2 0 Misc
        $seed.m_shared.m_maxStackSize=$stored.m_shared.m_maxStackSize=20
        $bag.GetAllItems().Add($seed)
        $equipped=New-Stack ArrowWood 20 1 Ammo
        $equipped.m_equipped=$true
        $bag.GetAllItems().Add($equipped)
        $bag.GetAllItems().Add((New-Stack ArrowWood 50 5 Ammo))
        $box.GetAllItems().Add($stored)
        if ($width -eq 5) { $box.GetAllItems().Add((New-Stack ArrowWood 10 0 Ammo)) }
        if ($stack.Invoke($null,@($bag,$box,$writable)) -ne 3 -or $stored.m_stack -ne 5 -or
            $bag.CountItems('AncientSeed',-1,$true) -ne 0 -or $bag.CountItems('ArrowWood',-1,$true) -ne 70) {
            throw "Misc deposit or equipped/dedicated protection failed for width $width"
        }
    }
}

function Test-HaldorFishAndRefunds($stack,$writable) {
    # Haldor-expanded 6-row vanilla backpack (Dedicated Slots inactive) deposits rows 4-5 normally.
    $haldor=[Inventory]::new('Pack',$null,8,6)
    $box=[Inventory]::new('Chest',$null,5,1)
    $box.GetAllItems().Add((New-Stack Oat 5 0 Consumable))
    $haldor.GetAllItems().Add((New-Stack Oat 7 5 Consumable))
    if ($stack.Invoke($null,@($haldor,$box,$writable)) -ne 7 -or $box.CountItems('Oat',-1,$true) -ne 12 -or
        $haldor.CountItems('Oat',-1,$true) -ne 0) {throw 'Haldor-expanded backpack row 5 not deposited'}
    # Full-chest partial merge must respect quality (e.g. tiered Fish stacks).
    $bag=[Inventory]::new('Pack',$null,8,4)
    $box=[Inventory]::new('Chest',$null,1,1)
    $fishQ2=New-Stack Fish1 2 1 Fish
    $fishQ2.m_quality=2
    $fishQ1=New-Stack Fish1 2 0 Fish
    $fishQ1.m_quality=1
    $fishQ2.m_shared.m_maxStackSize=$fishQ1.m_shared.m_maxStackSize=20
    $bag.GetAllItems().Add($fishQ2)
    $box.GetAllItems().Add($fishQ1)
    if ($stack.Invoke($null,@($bag,$box,$writable)) -ne 0) {throw 'Merged incompatible item qualities in full chest'}
    $fishQ2.m_quality=1
    if ($stack.Invoke($null,@($bag,$box,$writable)) -ne 2 -or $fishQ1.m_stack -ne 4) {throw 'Matching Fish quality deposit failed'}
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
}

Test-MachineCapacityAndOrders
$eligible=$quick.GetMethod('InPack',$static)
$markSlots=$mod.GetType('ValheimQoL.SlotBags',$true).GetMethod('Mark',$static)
Test-PackEligibility $eligible $markSlots
$writable=[Func[bool]]{return $true}
$stack=$quick.GetMethod('Stack',$static)
Test-WoodStackAndGates $stack $markSlots $writable
Test-DedicatedCategoryDeposit $stack $markSlots $writable @{
    Item='TrophyDeer'; PackAmt=1; PackRow=3; ChestAmt=7; Type='Trophy'
    Other='TrophyBoar'; OtherAmt=2; OtherRow=2; DedAmt=2; Label='Deer trophy deposit'
}
Test-DedicatedCategoryDeposit $stack $markSlots $writable @{
    Item='Pukeberries'; PackAmt=4; PackRow=2; ChestAmt=3; Type='Consumable'
    Other='Raspberry'; OtherAmt=5; OtherRow=1; DedAmt=6; Label='Consumable deposit'
}
Test-MiscAndProtectedAmmo $stack $markSlots $writable
Test-HaldorFishAndRefunds $stack $writable
'Verified protected slots, access order, chest capacity, machine limits and refunds.'
