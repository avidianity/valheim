$ErrorActionPreference='Stop'
. "$PSScriptRoot\loader.ps1"

function New-TestItem($kind,[int]$x,[int]$y) {
    $item=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($itemType)
    $item.m_shared=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($dataType)
    $item.m_shared.m_itemType=$kind
    $item.m_shared.m_name="$kind"
    $item.m_shared.m_maxStackSize=1
    $item.m_stack=1
    $item.m_gridPos=[Vector2i]::new($x,$y)
    return $item
}

function Assert-Result([bool]$ok,$case) {
    if (!$ok) {throw "Failed: $case"}
    $script:checks++
}

function Test-SlotAcceptance($accept, $kinds) {
    foreach($kind in $kinds) {
        $item=New-TestItem $kind 0 1
        if ($kind -eq 'Consumable') { $item.m_shared.m_food=5 }
        for($i=-1;$i -lt 16;$i++){
            $wanted=if($i -lt 0 -or $i -ge 12){''}elseif($i -lt 6){$kinds[$i]}elseif($i -lt 9){'Consumable'}else{'Ammo'}
            Assert-Result ($accept.Invoke($null,@($i,$item)) -eq ($kind -eq $wanted)) "$kind in $i"
        }
    }
}

function Test-UpgradeProtection($guard) {
    $bag=[Inventory]::new('Bag',$null,8,6)
    $gear=New-TestItem Helmet 0 4
    $bag.GetAllItems().Add($gear)
    for($n=0;$n -lt 32;$n++){
        Assert-Result (!$guard.Invoke($null,@($bag,$gear))) "upgrade with $n items"
        $bag.GetAllItems().Add((New-TestItem Material ($n%8) ($n -shr 3)))
    }
    Assert-Result ($guard.Invoke($null,@($bag,$gear))) 'block full bag gear upgrade'
    Assert-Result (!$guard.Invoke($null,@($bag,$bag.GetAllItems()[1]))) 'allow ordinary upgrade'
    return @{ Bag=$bag; Gear=$gear }
}

function Test-SavedSnapshotValidation($storage, $validate, $flags, $bag) {
    $saved=[Inventory]::new('Saved',$null,8,6)
    $other=New-TestItem Legs 2 4
    $matchesSaved=$storage.GetMethod('MatchesSavedItem',$flags)
    $original=New-TestItem Legs 2 4
    $original.m_variant=2
    Assert-Result (!$matchesSaved.Invoke($null,@($other,$original))) 'reject variant reset to default'
    $other.m_variant=2
    Assert-Result ($matchesSaved.Invoke($null,@($other,$original))) 'preserve nondefault variant'
    $original.m_stack=2
    Assert-Result (!$matchesSaved.Invoke($null,@($other,$original))) 'reject clamped stack'
    $saved.GetAllItems().Add($other)
    Assert-Result ($validate.Invoke($null,@($bag,$saved,1))) 'valid snapshot'
    Assert-Result (!$validate.Invoke($null,@($bag,$saved,2))) 'missing entry'
    $shared=$other.m_shared
    $other.m_shared=$null
    Assert-Result (!$validate.Invoke($null,@($bag,$saved,1))) 'unmaterialized slot item'
    $other.m_shared=$shared
    Test-SnapshotEntriesAndCells $validate $bag $saved $other
}

function Test-SnapshotEntriesAndCells($validate, $bag, $saved, $other) {
    foreach($stack in -1,0,2){
        $other.m_stack=$stack
        Assert-Result (!$validate.Invoke($null,@($bag,$saved,1))) "invalid slot stack $stack"
    }
    $other.m_stack=1
    $saved.GetAllItems().Add($null)
    Assert-Result (!$validate.Invoke($null,@($bag,$saved,2))) 'null slot item'
    $saved.GetAllItems().RemoveAt(1)
    Assert-Result ($validate.Invoke($null,@($bag,$saved,1))) 'valid after failed validation'
    foreach($pos in @(@(0,4),@(-1,4),@(8,4),@(1,3),@(0,6))){
        $other.m_gridPos=[Vector2i]::new($pos[0],$pos[1])
        Assert-Result (!$validate.Invoke($null,@($bag,$saved,1))) "bad or occupied cell $pos"
    }
    $other.m_gridPos=[Vector2i]::new(2,4)
    $saved.GetAllItems().Add((New-TestItem Legs 2 4))
    Assert-Result (!$validate.Invoke($null,@($bag,$saved,2))) 'duplicate cell'
}

function Test-NormalSpaceAndSwap($slots, $swap, $flags, $bag, $gear) {
    $newGear=$bag.GetAllItems()[1]
    $newGear.m_shared.m_itemType='Helmet'
    [void]$swap.Invoke($null,@($bag,$newGear))
    Assert-Result ($bag.GetItemAt(0,4) -eq $newGear -and $bag.GetItemAt(0,0) -eq $gear -and $bag.NrOfItems() -eq 33) 'full bag swap'
    $space=$slots.GetMethod('NormalSpace',$flags)
    $empty=$null
    foreach ($top in $true,$false) {
        $full=$space.Invoke($null,@($bag,$top))
        Assert-Result ($full.x -eq -1 -and $full.y -eq -1) 'full backpack'
        for ($cell=0;$cell -lt 32;$cell++) {
            $savedItem=$bag.GetItemAt(($cell%8),($cell -shr 3))
            $null=$bag.GetAllItems().Remove($savedItem)
            $found=$space.Invoke($null,@($bag,$top))
            Assert-Result ($found.x -eq ($cell%8) -and $found.y -eq ($cell -shr 3)) "find cell $cell"
            $bag.GetAllItems().Add($savedItem)
        }
        $empty=[Inventory]::new('Empty',$null,8,6)
        $first=$space.Invoke($null,@($empty,$top))
        $expectY = if ($top) {0} else {3}
        Assert-Result ($first.x -eq 0 -and $first.y -eq $expectY) 'placement order'
    }
    return @{ NewGear=$newGear; Empty=$empty }
}

function Test-SplitDropAndSameCell($slots, $flags, $bag, $gear, $newGear, $empty) {
    $setupDrag=$slots.GetField('SetupDrag',$flags).GetValue($null)
    Assert-Result ($setupDrag.ReturnType -eq [void] -and !$setupDrag.IsStatic -and
        ($setupDrag.GetParameters().ParameterType.FullName -join ',') -eq 'ItemDrop+ItemData,Inventory,System.Int32') 'vanilla drag cancellation signature'
    $split=$slots.GetField('SetSplitDropping',$flags).GetValue($null)
    $instance=[Reflection.BindingFlags]'NonPublic,Public,Instance'
    $gui=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([InventoryGui])
    $focus=[InventoryGrid].GetField('m_showDropFocus',$instance)
    $grids=foreach ($field in 'm_playerGrid','m_containerGrid') {
        $grid=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([InventoryGrid])
        [InventoryGui].GetField($field,$instance).SetValue($gui,$grid)
        $grid
    }
    foreach ($state in $true,$false) {
        [void]$split.Invoke($gui,@($state))
        foreach ($grid in $grids) {
            Assert-Result ($focus.GetValue($grid) -eq $state) "split drop focus $state"
        }
    }
    $same=$slots.GetMethod('CancelSameCell',$flags)
    Assert-Result ($same.Invoke($null,@($bag,$newGear,$bag,$newGear.m_gridPos,$true))) 'cancel same-cell drag'
    Assert-Result (!$same.Invoke($null,@($bag,$newGear,$empty,$newGear.m_gridPos,$true))) 'same coordinates in different inventory'
    Assert-Result (!$same.Invoke($null,@($bag,$newGear,$bag,$gear.m_gridPos,$true))) 'gear moved to a different cell'
    Assert-Result (!$same.Invoke($null,@($bag,$gear,$bag,$gear.m_gridPos,$false))) 'ordinary backpack stays vanilla'
    return $same
}

function Test-RecoveryMergeAndStack($slots, $flags, $bag, $same) {
    $merge=$slots.GetMethod('CanMerge',$flags)
    $findStack=$slots.GetMethod('FindWritableStack',$flags)
    $arrows=New-TestItem Ammo 1 5
    $arrows.m_shared.m_maxStackSize=100
    $arrows.m_stack=30
    $loose=New-TestItem Ammo 0 0
    $loose.m_shared.m_maxStackSize=100
    $loose.m_stack=85
    $recovery=[Inventory]::new('Recovery',$null,8,6)
    $recovery.GetAllItems().Add($arrows)
    $food=New-TestItem Consumable 6 4
    $food.m_shared.m_food=5
    foreach ($stack in $arrows,$food) {
        Assert-Result (!$same.Invoke($null,@($bag,$stack,$bag,$stack.m_gridPos,$true))) 'allowed stack stays vanilla'
        Assert-Result ($same.Invoke($null,@($bag,$stack,$bag,$stack.m_gridPos,$false))) 'cancel stack in removal mode'
    }
    foreach ($x in 4..7) {
        $extra=New-TestItem Ammo $x 5
        Assert-Result ($same.Invoke($null,@($bag,$extra,$bag,$extra.m_gridPos,$true))) 'cancel recovery cell'
    }
    Assert-Result (!$findStack.Invoke($null,@($recovery,'Ammo',0,[single]0,$false))) 'ignore extra row during removal'
    foreach ($pos in @(@(4,5),@(6,4))) {
        $legacy=New-TestItem Ammo $pos[0] $pos[1]
        $legacy.m_shared.m_maxStackSize=100
        $recovery.GetAllItems().Insert(0,$legacy)
        Assert-Result ($findStack.Invoke($null,@($recovery,'Ammo',0,[single]0,$true)) -eq $arrows) 'skip read-only stack and fill valid ammo slot'
    }
    $recovery.GetAllItems().Add($loose)
    Assert-Result ($findStack.Invoke($null,@($recovery,'Ammo',0,[single]0,$false)) -eq $loose) 'find ordinary partial stack'
    Assert-Result ($merge.Invoke($null,@($arrows,$loose))) 'allow partial merge out of recovery row'
    $loose.m_quality=2
    Assert-Result (!$merge.Invoke($null,@($arrows,$loose))) 'prevent reverse quality swap'
    $loose.m_quality=0
    $loose.m_worldLevel=1
    Assert-Result (!$merge.Invoke($null,@($arrows,$loose))) 'different world levels'
    $loose.m_worldLevel=0
    return @{ Arrows=$arrows; Loose=$loose; Recovery=$recovery }
}

function Test-GraveRecoveryFit($mod, $flags, $kinds, $bag, $empty, $rec) {
    $fits=$mod.GetType('ValheimQoL.GraveRecovery',$true).GetMethod('Fits',$flags)
    $grave=[Inventory]::new('Grave',$null,8,6)
    for($i=0;$i -lt 44;$i++){
        $kind=if ($i -lt 32) {'Material'} elseif ($i -lt 38) {$kinds[$i-32]} elseif ($i -lt 41) {'Consumable'} else {'Ammo'}
        $item=New-TestItem $kind ($i%8) ($i -shr 3)
        if ($kind -eq 'Consumable') { $item.m_shared.m_food=5 }
        $grave.GetAllItems().Add($item)
    }
    Assert-Result ($fits.Invoke($null,@($empty,$grave,$true))) 'full 44-cell grave'
    Assert-Result (!$fits.Invoke($null,@($empty,$grave,$false))) 'disabled rows unavailable'
    $empty.GetAllItems().Add((New-TestItem Helmet 0 4))
    Assert-Result (!$fits.Invoke($null,@($empty,$grave,$true))) 'occupied gear slot with full backpack'
    $empty.GetAllItems().Clear()
    $grave.GetItemAt(0,4).m_shared.m_itemType='Material'
    Assert-Result (!$fits.Invoke($null,@($empty,$grave,$true))) 'invalid gear cannot use spare helmet cell'
    Assert-Result ($empty.NrOfItems() -eq 0 -and $grave.NrOfItems() -eq 44) 'fit check does not transfer'
    Test-GraveOverflowMerge $fits $bag $grave $rec
}

function Test-GraveOverflowMerge($fits, $bag, $grave, $rec) {
    $grave.GetAllItems().Clear()
    $grave.GetAllItems().Add($rec.Arrows)
    $bag.GetAllItems().Remove($bag.GetItemAt(0,0)) | Out-Null
    $bag.GetAllItems().Add($rec.Loose)
    Assert-Result (!$fits.Invoke($null,@($bag,$grave,$false))) 'insufficient ordinary stack capacity'
    $rec.Arrows.m_stack=10
    Assert-Result ($fits.Invoke($null,@($bag,$grave,$false))) 'fits by ordinary merge'
    $more=New-TestItem Ammo 0 0
    $more.m_shared.m_maxStackSize=100
    $more.m_stack=6
    $grave.GetAllItems().Add($more)
    Assert-Result (!$fits.Invoke($null,@($bag,$grave,$false))) 'do not reuse exact-cell merge space'
    Assert-Result ($fits.Invoke($null,@($bag,$grave,$true))) 'extra ammo slot absorbs overflow'
    Assert-Result ($rec.Loose.m_stack -eq 85 -and $rec.Arrows.m_stack -eq 10 -and $more.m_stack -eq 6) 'fit preserves all stack counts'
    $bag.GetAllItems().Add($rec.Recovery.GetItemAt(6,4))
    foreach ($x in 1..3) { $bag.GetAllItems().Add((New-TestItem Ammo $x 5)) }
    Assert-Result (!$fits.Invoke($null,@($bag,$grave,$true))) 'grave cannot refill ammo in an incompatible food slot'
}

function Assert-RejectedSnapshot($decode, [string]$record) {
    try { $null=$decode.Invoke($null,@($record)) }
    catch {
        if ($_.Exception.GetBaseException() -isnot [FormatException]) { throw }
        Assert-Result $true 'reject malformed snapshot'
        return
    }
    throw 'Damaged slot snapshot was accepted'
}

function Test-SlotSnapshotCodec($mod, $flags, $empty) {
    $codec=$mod.GetType('ValheimQoL.SlotSnapshot',$true)
    $encode=$codec.GetMethod('Encode',$flags)
    $decode=$codec.GetMethod('Decode',$flags)
    $recovered=$codec.GetField('Recovered',[Reflection.BindingFlags]'NonPublic,Instance')
    $bytes=$codec.GetField('Bytes',[Reflection.BindingFlags]'NonPublic,Instance')
    # Synthetic serialized bytes for the envelope only. Unity reads the item records in game.
    $header=[ZPackage]::new()
    $empty.Save($header)
    Assert-Result ($header.GetPos() -eq 6) 'installed game inventory header size'
    $random=[Random]::new(42)
    foreach ($n in 1..16) {
        $raw=[byte[]]::new(6 + 256*$n)
        $random.NextBytes($raw)
        $header.GetArray().CopyTo($raw,0)
        [BitConverter]::GetBytes([uint16]$n).CopyTo($raw,4)
        $legacy="$n" + ':' + [Convert]::ToBase64String($raw)
        $record=$encode.Invoke($null,@($raw,$n))
        $parts=$record.Split(':')
        foreach ($text in $legacy,$record) {
            $sample=$decode.Invoke($null,@($text))
            Assert-Result (!$recovered.GetValue($sample)) 'intact snapshot'
            Assert-Result ([Convert]::ToBase64String($bytes.GetValue($sample)) -eq $parts[1]) 'preserve exact payload'
        }
        $parts[1]='!bad!'
        $sample=$decode.Invoke($null,@(($parts -join ':')))
        Assert-Result ($recovered.GetValue($sample)) 'recover damaged primary'
        Assert-Result ([Convert]::ToBase64String($bytes.GetValue($sample)) -eq $parts[3]) 'verified mirror'
        $parts[3]=[Convert]::ToBase64String([byte[]](1,2,3))
        Assert-RejectedSnapshot $decode ($parts -join ':')
        Assert-RejectedSnapshot $decode ('17:' + $legacy.Split(':')[1])
    }
    foreach ($bad in '','0:','-1:AAAA','1:AA==','1:bad:checksum','1:AAAA:bogus:AAAA') {
        Assert-RejectedSnapshot $decode $bad
    }
}

function Add-BuildStack($inv,$name,$count) {
    $stack=New-TestItem Material ($inv.NrOfItems()) 0
    $stack.m_shared.m_name=$name
    $stack.m_shared.m_maxStackSize=50
    $stack.m_stack=$count
    $inv.GetAllItems().Add($stack)
}

function Get-Charge($charges,$inv,$name) {
    $total=0
    $fields=[Reflection.BindingFlags]'NonPublic,Instance'
    foreach($charge in $charges){
        if($charge.GetType().GetField('Source',$fields).GetValue($charge) -eq $inv -and
            $charge.GetType().GetField('Name',$fields).GetValue($charge) -eq $name){
            $total+=$charge.GetType().GetField('Amount',$fields).GetValue($charge)
        }
    }
    return $total
}

function Test-BuildPaymentCharges($mod) {
    # Building splits each cost across the backpack and eligible chests.
    $paymentType=$mod.GetType('ValheimQoL.BuildPayment',$true)
    $methods=[Reflection.BindingFlags]'NonPublic,Instance'
    $require=$paymentType.GetMethod('Require',$methods)
    $plan=$paymentType.GetMethod('Plan',$methods)
    $finish=$paymentType.GetMethod('Finish',$methods)
    $bag=[Inventory]::new('Builder',$null,8,4)
    $sources=[Collections.Generic.List[Inventory]]::new()
    $sources.Add([Inventory]::new('First',$null,4,2))
    $sources.Add([Inventory]::new('Second',$null,4,2))
    Add-BuildStack $bag Wood 2
    Add-BuildStack $sources[0] Wood 3
    Add-BuildStack $sources[1] Wood 8
    $pay=[Activator]::CreateInstance($paymentType,$true)
    $require.Invoke($pay,@('Wood',5))
    $require.Invoke($pay,@('Wood',2))
    $require.Invoke($pay,@('Stone',1))
    Assert-Result (!$plan.Invoke($pay,@($bag,$sources))) 'missing secondary material'
    Assert-Result ($null -eq $finish.Invoke($pay,@($true))) 'no charge on shortage'
    Add-BuildStack $sources[1] Stone 4
    Assert-Result ($plan.Invoke($pay,@($bag,$sources))) 'combined chest and bag resources'
    Assert-Result ($null -eq $finish.Invoke($pay,@($false))) 'rejected placement costs nothing'
    Assert-Result ($plan.Invoke($pay,@($bag,$sources))) 'retry placement'
    $hasCheated=$paymentType.GetMethod('HasCheatedMaterials',$methods)
    Assert-Result (!$hasCheated.Invoke($pay,$null)) 'ordinary build materials'
    $sources[1].GetItemAt(0,0).m_cheated=$true
    Assert-Result ($hasCheated.Invoke($pay,$null)) 'cheated wood from second chest'
    $sources[1].GetItemAt(0,0).m_cheated=$false
    Add-BuildStack $sources[1] Coal 1
    $sources[1].GetItemAt(2,0).m_cheated=$true
    Assert-Result (!$hasCheated.Invoke($pay,$null)) 'ignore unrelated cheated coal'
    $charges=$finish.Invoke($pay,@($true))
    Assert-Result ($null -eq $finish.Invoke($pay,@($true))) 'cannot double charge'
    Assert-Result ((Get-Charge $charges $bag Wood) -eq 0) 'backpack left to vanilla'
    Assert-Result ((Get-Charge $charges $sources[0] Wood) -eq 3) 'first chest exhausted'
    Assert-Result ((Get-Charge $charges $sources[1] Wood) -eq 2) 'only shortfall from second chest'
    Assert-Result ((Get-Charge $charges $sources[1] Stone) -eq 1) 'secondary cost'
}

$game=Get-ValheimDir
$m="$game\valheim_Data\Managed"
$a=Import-ValheimTestCore $game @('netstandard','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.PhysicsModule','assembly_utils','assembly_guiutils','SoftReferenceableAssets','Splatform','assembly_valheim')
$mod=Import-TestAssembly "$PSScriptRoot\..\artifacts\ValheimQoL.dll"
$slots=$mod.GetType('ValheimQoL.Slots',$true)
$itemType=$a.GetType('ItemDrop+ItemData',$true)
$dataType=$a.GetType('ItemDrop+ItemData+SharedData',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$storage=$mod.GetType('ValheimQoL.SlotStorage',$true)
$script:checks=0
$kinds='Helmet','Chest','Legs','Shoulder','Utility','Trinket','Consumable','Ammo','Material'
Test-SlotAcceptance ($slots.GetMethod('Accepts',$flags)) $kinds
$upg=Test-UpgradeProtection ($slots.GetMethod('WouldLoseUpgrade',$flags))
Test-SavedSnapshotValidation $storage ($storage.GetMethod('ValidSnapshot',$flags)) $flags $upg.Bag
$swapOut=Test-NormalSpaceAndSwap $slots ($slots.GetMethod('MoveGear',$flags)) $flags $upg.Bag $upg.Gear
$same=Test-SplitDropAndSameCell $slots $flags $upg.Bag $upg.Gear $swapOut.NewGear $swapOut.Empty
$rec=Test-RecoveryMergeAndStack $slots $flags $upg.Bag $same
Test-GraveRecoveryFit $mod $flags $kinds $upg.Bag $swapOut.Empty $rec
Test-SlotSnapshotCodec $mod $flags $swapOut.Empty
Test-BuildPaymentCharges $mod
"Passed $script:checks inventory assertions."
