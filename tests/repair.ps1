# Use the real inventory worn-item filter and quality-based durability calculation.
. "$PSScriptRoot\inventory.ps1"
$batch = $mod.GetType('ValheimQoL.RepairBatch',$true).GetMethod('Apply',$flags)
$gear = [Inventory]::new('Repair',$null,8,6)
function New-WornGear($name,$durability,$quality,$row) {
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
$broken=New-WornGear 'wood' 0 1 0
$metal=New-WornGear 'metal' 10 1 1
$full=New-WornGear 'wood' 100 1 2
$unrepairable=New-WornGear 'other' 6 1 3
$upgraded=New-WornGear 'wood' 75 3 4
$worn=[Collections.Generic.List[ItemDrop+ItemData]]::new()
$gear.GetWornItems($worn)
if ($worn.Count -ne 4) {throw 'Incorrect worn-item filter'}
$awards=[Collections.Generic.List[single]]::new()
$skill=[Action[single]]{param($amount) $awards.Add($amount)}
$bench=[Func[ItemDrop+ItemData,bool]]{param($item) $item.m_shared.m_name -eq 'wood'}
$forge=[Func[ItemDrop+ItemData,bool]]{param($item) $item.m_shared.m_name -eq 'metal'}
if ($batch.Invoke($null,@($worn,$bench,$skill)) -ne 2) {throw 'Missed an eligible item'}
if ($broken.m_durability -ne 100 -or $upgraded.m_durability -ne 150 -or $metal.m_durability -ne 10 -or
    $unrepairable.m_durability -ne 6 -or $full.m_durability -ne 100) {throw 'Incorrect workbench repairs'}
if ($batch.Invoke($null,@($worn,$bench,$skill)) -ne 0 -or $awards.Count -ne 2 -or
    $awards[0] -ne 1 -or $awards[1] -ne 0.5) {throw 'Repeated repair or incorrect skill awards'}
if ($batch.Invoke($null,@($worn,$forge,$skill)) -ne 1 -or $metal.m_durability -ne 100 -or
    $unrepairable.m_durability -ne 6) {throw 'Wrong items repaired at forge'}
$worn.Clear()
if ($batch.Invoke($null,@($worn,$forge,$skill)) -ne 0 -or $awards.Count -ne 3) {throw 'Empty repair changed skills'}
'Passed workbench, forge, extra slot, max durability, exclusions and repeated repair checks.'
