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
"Passed $script:checks inventory assertions."
