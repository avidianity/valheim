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
