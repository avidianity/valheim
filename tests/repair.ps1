# Use the real inventory worn-item filter and quality-based durability calculation.
. "$PSScriptRoot\inventory.ps1"

function New-WornGear($gear, $name, $durability, $quality, $row) {
    $item = New-TestItem 'Helmet' 0 $row
    $item.m_shared.m_useDurability=$true
    $item.m_shared.m_name=$name
    $item.m_shared.m_maxDurability=100
    $item.m_shared.m_durabilityPerLevel=25
    $item.m_quality=$quality
    $item.m_durability=$durability
    $gear.GetAllItems().Add($item)
    return $item
}

function Test-WorkbenchRepairs($batch, $worn, $bench, $skill, $awards, $items) {
    $call = @($worn,$bench,$skill,0)
    if ($batch.Invoke($null,$call) -ne 2 -or $call[3] -ne 2) {throw 'Incorrect repair or exclusion count'}
    Assert-WorkbenchDurabilities $items
    if ($batch.Invoke($null,$call) -ne 0 -or $call[3] -ne 2 -or $awards.Count -ne 2 -or
        $awards[0] -ne 1 -or $awards[1] -ne 0.5) {throw 'Repeated repair or incorrect skill awards'}
}

function Assert-WorkbenchDurabilities($items) {
    if ($items.broken.m_durability -ne 100 -or $items.upgraded.m_durability -ne 150) {throw 'Incorrect workbench repairs'}
    if ($items.metal.m_durability -ne 10 -or $items.unrepairable.m_durability -ne 6 -or
        $items.full.m_durability -ne 100) {throw 'Incorrect workbench repairs'}
}

function Test-ForgeRepairs($batch, $worn, $forge, $skill, $awards, $items) {
    $call = @($worn,$forge,$skill,0)
    if ($batch.Invoke($null,$call) -ne 1 -or $call[3] -ne 3 -or $items.metal.m_durability -ne 100 -or
        $items.unrepairable.m_durability -ne 6) {throw 'Wrong items repaired at forge'}
    $worn.Clear()
    if ($batch.Invoke($null,$call) -ne 0 -or $call[3] -ne 0 -or $awards.Count -ne 3) {throw 'Empty repair changed skills'}
}

$batch = $mod.GetType('ValheimQoL.RepairBatch',$true).GetMethod('Apply',$flags)
$gear = [Inventory]::new('Repair',$null,8,6)
$items = @{
    broken = New-WornGear $gear 'wood' 0 1 0
    metal = New-WornGear $gear 'metal' 10 1 1
    full = New-WornGear $gear 'wood' 100 1 2
    unrepairable = New-WornGear $gear 'other' 6 1 3
    upgraded = New-WornGear $gear 'wood' 75 3 4
}
$worn=[Collections.Generic.List[ItemDrop+ItemData]]::new()
$gear.GetWornItems($worn)
if ($worn.Count -ne 4) {throw 'Incorrect worn-item filter'}
$awards=[Collections.Generic.List[single]]::new()
$skill=[Action[single]]{param($amount) $awards.Add($amount)}
$bench=[Func[ItemDrop+ItemData,bool]]{param($item) $item.m_shared.m_name -eq 'wood'}
$forge=[Func[ItemDrop+ItemData,bool]]{param($item) $item.m_shared.m_name -eq 'metal'}
Test-WorkbenchRepairs $batch $worn $bench $skill $awards $items
Test-ForgeRepairs $batch $worn $forge $skill $awards $items
'Passed workbench, forge, extra slot, max durability, exclusions and repeated repair checks.'
