# Reuse the assembly loader and synthetic ItemData fixtures. No plugin startup or Unity calls.
. "$PSScriptRoot\inventory.ps1"
$auditType = $mod.GetType('ValheimQoL.InventoryDiagnostics', $true)
$instanceFlags = [Reflection.BindingFlags]'NonPublic,Instance'
$constructor = $auditType.GetConstructors($instanceFlags)[0]
$faults = $auditType.GetField('faults', $instanceFlags)
$saveAudit = $auditType.GetMethod('Saved', $instanceFlags)
$restoreAudit = $auditType.GetMethod('Restored', $instanceFlags)
$transferAudit = $auditType.GetMethod('Finish', $instanceFlags)
$backpack = [Inventory]::new('Backpack', $null, 8, 4)
$extra = [Inventory]::new('Extra', $null, 8, 6)
$live = [Inventory]::new('Live', $null, 8, 6)
$helmet = New-TestItem Helmet 0 4
$ammo = New-TestItem Ammo 0 1
$ammo.m_shared.m_maxStackSize = 100
$ammo.m_stack = 20
$backpack.GetAllItems().Add($ammo)
$extra.GetAllItems().Add($helmet)
$live.GetAllItems().AddRange($backpack.GetAllItems())
$live.GetAllItems().AddRange($extra.GetAllItems())
Assert-Result ($null -eq $auditType.GetMethod('Begin', $flags).Invoke($null, @($live, $null))) 'disabled audit'
$audit = $constructor.Invoke(@($live, $null))
$saveAudit.Invoke($audit, @($backpack, $extra))
Assert-Result ($faults.GetValue($audit) -eq 0) 'split preserves all units'
$audit = $constructor.Invoke(@($live, $null))
$extra.GetAllItems().Clear()
$saveAudit.Invoke($audit, @($backpack, $extra))
Assert-Result ($faults.GetValue($audit) -eq 8) 'missing saved equipment'
$extra.GetAllItems().Add($helmet)
$audit = $constructor.Invoke(@($backpack, $extra))
$backpack.GetAllItems().AddRange($extra.GetAllItems())
$restoreAudit.Invoke($audit, @($backpack, $extra))
Assert-Result ($faults.GetValue($audit) -eq 0) 'restore before backpack height changes'
$backpack.SetHeight(6)
$grave = [Inventory]::new('Grave', $null, 8, 6)
$audit = $constructor.Invoke(@($backpack, $grave))
$backpack.GetAllItems().RemoveAt(0)
$grave.GetAllItems().Add($ammo)
$transferAudit.Invoke($audit, @($backpack, $grave, $true))
Assert-Result ($faults.GetValue($audit) -eq 0) 'death retains worn gear'
$more = New-TestItem Ammo 0 1
$more.m_shared.m_maxStackSize = 100
$more.m_stack = 15
$backpack.GetAllItems().Add($more)
$audit = $constructor.Invoke(@($grave, $backpack))
$more.m_stack += 12
$ammo.m_stack -= 12
$transferAudit.Invoke($audit, @($grave, $backpack, $false))
Assert-Result ($faults.GetValue($audit) -eq 0) 'partial stack recovery'
$audit = $constructor.Invoke(@($grave, $backpack))
$more.m_stack++
$transferAudit.Invoke($audit, @($grave, $backpack, $false))
Assert-Result ($faults.GetValue($audit) -eq 8) 'duplicated unit'
$audit = $constructor.Invoke(@($grave, $backpack))
$more.m_shared.m_itemType = 'Material'
$transferAudit.Invoke($audit, @($grave, $backpack, $false))
Assert-Result ($faults.GetValue($audit) -eq 8) 'same total but changed item category'
$helmet.m_shared.m_maxQuality = 4
$helmet.m_quality = 3
$audit = $constructor.Invoke(@($grave, $backpack))
$helmet.m_quality = 1
$transferAudit.Invoke($audit, @($grave, $backpack, $false))
Assert-Result ($faults.GetValue($audit) -eq 8) 'lost gear upgrade despite unchanged quantity'
$grave.GetAllItems().Add((New-TestItem Ammo 0 1))
$grave.GetAllItems().Add((New-TestItem Ammo 8 1))
$grave.GetAllItems().Add($null)
$audit = $constructor.Invoke(@($grave, $null))
Assert-Result ($faults.GetValue($audit) -eq 7) 'overlap, out-of-range and missing item'
"Passed $script:checks assertions including inventory diagnostics."
