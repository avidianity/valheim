$ErrorActionPreference='Stop'
$game=$env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
$m="$game\valheim_Data\Managed"
function Import-TestAssembly($path) {
    [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($path))
}
foreach($dll in 'netstandard','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.PhysicsModule','assembly_utils','assembly_guiutils','SoftReferenceableAssets','Splatform','assembly_valheim'){
    $a=Import-TestAssembly "$m\$dll.dll"
}
$null=Import-TestAssembly "$game\BepInEx\core\Mono.Cecil.dll"
$null=Import-TestAssembly "$game\BepInEx\core\MonoMod.Utils.dll"
$null=Import-TestAssembly "$game\BepInEx\core\0Harmony.dll"
$null=Import-TestAssembly "$game\BepInEx\core\BepInEx.dll"
$mod=Import-TestAssembly "$PSScriptRoot\..\artifacts\ValheimQoL.dll"
$slots=$mod.GetType('ValheimQoL.Slots',$true)
$itemType=$a.GetType('ItemDrop+ItemData',$true)
$dataType=$a.GetType('ItemDrop+ItemData+SharedData',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$storage=$mod.GetType('ValheimQoL.SlotStorage',$true)
$accept=$slots.GetMethod('Accepts',$flags)
$guard=$slots.GetMethod('WouldLoseUpgrade',$flags)
$validate=$storage.GetMethod('ValidSnapshot',$flags)
$swap=$slots.GetMethod('MoveGear',$flags)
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
$script:checks=0
function Assert-Result([bool]$ok,$case) {
    if (!$ok) {throw "Failed: $case"}
    $script:checks++
}
$kinds='Helmet','Chest','Legs','Shoulder','Utility','Trinket','Consumable','Ammo','Material'
foreach($kind in $kinds) {
    $item=New-TestItem $kind 0 1
    if ($kind -eq 'Consumable') { $item.m_shared.m_food=5 }
    for($i=-1;$i -lt 16;$i++){
        $wanted=if($i -lt 0 -or $i -ge 12){''}elseif($i -lt 6){$kinds[$i]}elseif($i -lt 9){'Consumable'}else{'Ammo'}
        Assert-Result ($accept.Invoke($null,@($i,$item)) -eq ($kind -eq $wanted)) "$kind in $i"
    }
}
$bag=[Inventory]::new('Bag',$null,8,6)
$gear=New-TestItem Helmet 0 4
$bag.GetAllItems().Add($gear)
for($n=0;$n -lt 32;$n++){
    Assert-Result (!$guard.Invoke($null,@($bag,$gear))) "upgrade with $n items"
    $bag.GetAllItems().Add((New-TestItem Material ($n%8) ($n -shr 3)))
}
Assert-Result ($guard.Invoke($null,@($bag,$gear))) 'block full bag gear upgrade'
Assert-Result (!$guard.Invoke($null,@($bag,$bag.GetAllItems()[1]))) 'allow ordinary upgrade'
$saved=[Inventory]::new('Saved',$null,8,6)
$other=New-TestItem Legs 2 4
$saved.GetAllItems().Add($other)
Assert-Result ($validate.Invoke($null,@($bag,$saved,1))) 'valid snapshot'
Assert-Result (!$validate.Invoke($null,@($bag,$saved,2))) 'missing entry'
foreach($pos in @(@(0,4),@(-1,4),@(8,4),@(1,3),@(0,6))){
    $other.m_gridPos=[Vector2i]::new($pos[0],$pos[1])
    Assert-Result (!$validate.Invoke($null,@($bag,$saved,1))) "bad or occupied cell $pos"
}
$other.m_gridPos=[Vector2i]::new(2,4)
$saved.GetAllItems().Add((New-TestItem Legs 2 4))
Assert-Result (!$validate.Invoke($null,@($bag,$saved,2))) 'duplicate cell'
$newGear=$bag.GetAllItems()[1]
$newGear.m_shared.m_itemType='Helmet'
$swap.Invoke($null,@($bag,$newGear))
Assert-Result ($bag.GetItemAt(0,4) -eq $newGear -and $bag.GetItemAt(0,0) -eq $gear -and $bag.NrOfItems() -eq 33) 'full bag swap'
$space=$slots.GetMethod('NormalSpace',$flags)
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
    Assert-Result ($first.x -eq 0 -and $first.y -eq $(if ($top) {0} else {3})) 'placement order'
}
$setupDrag=$slots.GetField('SetupDrag',$flags).GetValue($null)
Assert-Result ($setupDrag.ReturnType -eq [void] -and !$setupDrag.IsStatic -and
    ($setupDrag.GetParameters().ParameterType.FullName -join ',') -eq 'ItemDrop+ItemData,Inventory,System.Int32') 'vanilla drag cancellation signature'
$same=$slots.GetMethod('SameCell',$flags)
Assert-Result ($same.Invoke($null,@($bag,$newGear,$bag,$newGear.m_gridPos))) 'cancel same-cell drag'
Assert-Result (!$same.Invoke($null,@($bag,$newGear,$empty,$newGear.m_gridPos))) 'same coordinates in different inventory'
Assert-Result (!$same.Invoke($null,@($bag,$newGear,$bag,$gear.m_gridPos))) 'gear moved to a different cell'

$merge=$slots.GetMethod('CanMerge',$flags)
$findStack=$slots.GetMethod('BackpackStack',$flags)
$arrows=New-TestItem Ammo 1 5
$arrows.m_shared.m_maxStackSize=100
$arrows.m_stack=30
$loose=New-TestItem Ammo 0 0
$loose.m_shared.m_maxStackSize=100
$loose.m_stack=85
$recovery=[Inventory]::new('Recovery',$null,8,6)
$recovery.GetAllItems().Add($arrows)
Assert-Result (!$same.Invoke($null,@($recovery,$arrows,$recovery,$arrows.m_gridPos))) 'let vanilla clear split-stack focus'
Assert-Result (!$findStack.Invoke($null,@($recovery,'Ammo',0,[single]0))) 'ignore extra row during pickup'
$recovery.GetAllItems().Add($loose)
Assert-Result ($findStack.Invoke($null,@($recovery,'Ammo',0,[single]0)) -eq $loose) 'find ordinary partial stack'
Assert-Result ($merge.Invoke($null,@($arrows,$loose))) 'allow partial merge out of recovery row'
$loose.m_quality=2
Assert-Result (!$merge.Invoke($null,@($arrows,$loose))) 'prevent reverse quality swap'
$loose.m_quality=0
$loose.m_worldLevel=1
Assert-Result (!$merge.Invoke($null,@($arrows,$loose))) 'different world levels'
$loose.m_worldLevel=0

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

$grave.GetAllItems().Clear()
$grave.GetAllItems().Add($arrows)
$bag.GetAllItems().Remove($bag.GetItemAt(0,0)) | Out-Null
$bag.GetAllItems().Add($loose)
Assert-Result (!$fits.Invoke($null,@($bag,$grave,$false))) 'insufficient ordinary stack capacity'
$arrows.m_stack=10
Assert-Result ($fits.Invoke($null,@($bag,$grave,$false))) 'fits by ordinary merge'
$more=New-TestItem Ammo 0 0
$more.m_shared.m_maxStackSize=100
$more.m_stack=6
$grave.GetAllItems().Add($more)
Assert-Result (!$fits.Invoke($null,@($bag,$grave,$false))) 'do not reuse exact-cell merge space'
Assert-Result ($fits.Invoke($null,@($bag,$grave,$true))) 'extra ammo slot absorbs overflow'
Assert-Result ($loose.m_stack -eq 85 -and $arrows.m_stack -eq 10 -and $more.m_stack -eq 6) 'fit preserves all stack counts'
$codec=$mod.GetType('ValheimQoL.SlotSnapshot',$true)
$encode=$codec.GetMethod('Encode',$flags)
$decode=$codec.GetMethod('Decode',$flags)
$recovered=$codec.GetField('Recovered',[Reflection.BindingFlags]'NonPublic,Instance')
$bytes=$codec.GetField('Bytes',[Reflection.BindingFlags]'NonPublic,Instance')
function Assert-Rejected([string]$record) {
    try { $null=$decode.Invoke($null,@($record)) }
    catch {
        if ($_.Exception.GetBaseException() -isnot [FormatException]) { throw }
        Assert-Result $true 'reject malformed snapshot'
        return
    }
    throw 'Damaged slot snapshot was accepted'
}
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
    Assert-Rejected ($parts -join ':')
    Assert-Rejected ('17:' + $legacy.Split(':')[1])
}
foreach ($bad in '','0:','-1:AAAA','1:AA==','1:bad:checksum','1:AAAA:bogus:AAAA') {
    Assert-Rejected $bad
}
"Passed $script:checks inventory assertions."
