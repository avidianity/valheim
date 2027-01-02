# Reuse offline game assembly loading and contention checks. No live game or save files.
. "$PSScriptRoot\contention.ps1" -TemporaryInventories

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

function Import-PreviewCraftAssembly([string]$Path, [string]$GameDir) {
    # Run the same Count wrapper as the red ingredient label (-1) and the
    # craft button (quality 1). Only substitute station discovery in memory.
    $copy = [Mono.Cecil.AssemblyDefinition]::ReadAssembly([IO.MemoryStream]::new([IO.File]::ReadAllBytes($Path)))
    $buffer = [IO.MemoryStream]::new()
    try {
        $copy.MainModule.AssemblyResolver.AddSearchDirectory("$GameDir\valheim_Data\Managed")
        $copy.MainModule.AssemblyResolver.AddSearchDirectory("$GameDir\BepInEx\core")
        $preview = $copy.MainModule.GetType('ValheimQoL.CraftFromChests').Methods | Where-Object Name -eq Preview
        $preview.Body.Instructions.Clear()
        $preview.Body.Variables.Clear()
        $il = $preview.Body.GetILProcessor()
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldc_I4_1)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ret)
        $copy.Write($buffer)
        return [Reflection.Assembly]::Load($buffer.ToArray())
    } finally {
        $copy.Dispose()
        $buffer.Dispose()
    }
}

function Test-SplitCopperCrafting($ctx, $menuStock, $menuCount) {
    foreach ($stored in 5,6,9) {
        $pack = New-TestStock
        $chest = New-TestStock
        Add-TestMaterial $pack '$item_copper' 4 1
        Add-TestMaterial $chest '$item_copper' $stored 1
        $inputs.Clear()
        $inputs.Add($chest)
        $menuStock.GetType().GetMethod('Clear',$flags).Invoke($menuStock,$null)
        $menuStock.GetType().GetMethod('Add',$flags).Invoke($menuStock,@($chest))
        foreach ($q in -1,1) {
            if ($menuCount.Invoke($null,@($pack,'$item_copper',$q,$true)) -ne 4+$stored) {
                throw "Wrong combined copper count for quality $q"
            }
        }
        Test-CopperPaymentCommit $ctx $pack $chest $stored
    }
}

function Test-CopperPaymentCommit($ctx, $pack, $chest, [int]$stored) {
    $payment = [Activator]::CreateInstance($payType,$true)
    $ctx.Require.Invoke($payment,@('$item_copper',10))
    $ready = $ctx.Plan.Invoke($payment,@($pack,$inputs))
    if ($ready -ne ($stored -ge 6)) {throw 'Wrong copper eligibility'}
    if ($ready) {
        $ctx.Active.SetValue($null,$payment)
        $pack.RemoveItem('$item_copper',10,-1,$true)
        $ctx.Commit.Invoke($null,$null)
        $ctx.Active.SetValue($null,$null)
    }
    $expectPack = if ($ready) {0} else {4}
    $expectChest = if ($ready) {$stored-6} else {$stored}
    if ($pack.CountItems('$item_copper',-1,$true) -ne $expectPack -or
        $chest.CountItems('$item_copper',-1,$true) -ne $expectChest) {
        throw 'Split copper charge incorrect'
    }
}

function Test-FreshBronzePickaxe($ctx, $menuCraft, $menuStock, $menuCount) {
    # Simulate a forge producing the final four bronze using only carried inputs.
    $pack = New-TestStock
    $chest = New-TestStock
    $inputs.Clear()
    $inputs.Add($chest)
    Add-TestMaterial $chest '$item_bronze' 6 1
    Add-TestMaterial $chest '$item_roundlog' 3 1
    $menuStock.GetType().GetMethod('Clear',$flags).Invoke($menuStock,$null)
    $menuCraft.GetField('paymentView',$ctx.Static).SetValue($null,$true)
    $menuCraft.GetField('expires',$ctx.Static).SetValue($null,[single]30)
    Add-TestMaterial $pack '$item_bronze' 4 1
    $menuCraft.GetMethod('Commit',$ctx.Static).Invoke($null,$null)
    if ($menuCraft.GetField('expires',$ctx.Static).GetValue($null) -ne 0) {throw 'Forge payment leaked into the pickaxe menu'}
    $menuStock.GetType().GetMethod('Add',$flags).Invoke($menuStock,@($chest))
    $payment = [Activator]::CreateInstance($payType,$true)
    foreach ($row in @(@('$item_bronze',10),@('$item_roundlog',3))) {
        foreach ($q in -1,1) {
            if ($menuCount.Invoke($null,@($pack,$row[0],$q,$true)) -ne $row[1]) {throw 'Wrong pickaxe availability'}
        }
        $ctx.Require.Invoke($payment,@($row[0],$row[1]))
    }
    Assert-PickaxePaymentAndTooltip $ctx $pack $chest $payment
}

function Assert-PickaxePaymentAndTooltip($ctx, $pack, $chest, $payment) {
    if (!$ctx.Plan.Invoke($payment,@($pack,$inputs))) {throw 'Fresh bronze not included in pickaxe payment'}
    $ctx.Active.SetValue($null,$payment)
    $pack.RemoveItem('$item_bronze',10,-1,$true)
    $ctx.Commit.Invoke($null,$null)
    $ctx.Active.SetValue($null,$null)
    if ($pack.GetAllItems().Count -or $chest.GetAllItems().Count) {throw 'Incorrect pickaxe debit'}
    $tipType = $ctx.Craft.GetNestedType('Breakdown',[Reflection.BindingFlags]::NonPublic)
    $tip = [Activator]::CreateInstance($tipType,$true)
    $format = $tipType.GetMethod('Format',$flags)
    if ($format.Invoke($tip,@('Bronze',4,6)) -notmatch '4 .* 6 = 10$' -or
        $format.Invoke($tip,@('Bronze',5,5)) -notmatch '5 .* 5 = 10$') {throw 'Stale split tooltip'}
}

function New-MultiMaterialScenario($ctx) {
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
    foreach($inv in $inputs){[void]$ctx.Add.Invoke($ctx.Stock,@($inv))}
    return @{ Bag=$bag; Left=$left; Right=$right }
}

function Test-MultiMaterialStockAndPlan($ctx, $sc) {
    foreach($row in @(@('Wood',1,10),@('Stone',-1,5),@('Fish',1,9),@('Fish',2,4),@('Fish',-1,13),@('Fish',3,0))){
        if ($ctx.Count.Invoke($ctx.Stock,@($row[0],$row[1])) -ne $row[2]) {throw "Bad preview $row"}
    }
    if ($ctx.Example.Invoke($ctx.Stock,@('Fish',2)).m_quality -ne 2){throw 'Wrong output quality'}
    $pay = [Activator]::CreateInstance($payType,$true)
    [void]$ctx.Require.Invoke($pay,@('Wood',6))
    [void]$ctx.Require.Invoke($pay,@('Wood',3))
    [void]$ctx.Require.Invoke($pay,@('Stone',4))
    if (!$ctx.Plan.Invoke($pay,@($sc.Bag,$inputs))){throw 'Combined batch unavailable'}
    if ($null -ne $ctx.Finish.Invoke($pay,@($false))){throw 'Cancelled plan charged'}
    if ($sc.Left.CountItems('Wood',-1,$true) -ne 3){throw 'Planning spent resources'}
    $inputs.RemoveAt(1)
    if ($ctx.Plan.Invoke($pay,@($sc.Bag,$inputs)) -or $null -ne $ctx.Finish.Invoke($pay,@($true))){throw 'Stale plan reused'}
    $inputs.Add($sc.Right)
    if (!$ctx.Plan.Invoke($pay,@($sc.Bag,$inputs))){throw 'Retry failed'}
    return $pay
}

function Test-MultiMaterialCommitAndQuality($ctx, $sc, $pay) {
    $ctx.Active.SetValue($null,$pay)
    $sc.Bag.RemoveItem('Wood',9,-1,$true)
    $sc.Bag.RemoveItem('Stone',4,-1,$true)
    $ctx.Commit.Invoke($null,$null)
    $ctx.Commit.Invoke($null,$null)
    if ($sc.Bag.CountItems('Wood',-1,$true) -or $sc.Left.CountItems('Wood',-1,$true) -or
        $sc.Right.CountItems('Wood',-1,$true) -ne 3 -or $sc.Right.CountItems('Stone',-1,$true) -ne 1 -or
        $sc.Right.CountItems('Stone',-1,$false) -ne 9){throw 'Incorrect multi-material payment'}
    Test-QualityAlternativeDebit $ctx $sc
}

function Test-QualityAlternativeDebit($ctx, $sc) {
    $pay = [Activator]::CreateInstance($payType,$true)
    $ctx.Quality.SetValue($pay,2)
    $ctx.Require.Invoke($pay,@('Fish',4))
    if (!$ctx.Plan.Invoke($pay,@($sc.Bag,$inputs)) -or $payType.GetMethod('HasCheatedMaterials',$flags).Invoke($pay,$null)){
        throw 'Mixed grades or wrong provenance'
    }
    $ctx.Active.SetValue($null,$pay)
    $ctx.Craft.GetMethod('ConsumeOne',$ctx.Static).Invoke($null,@($sc.Bag,'Fish',4,2,$true))
    if ($sc.Bag.CountItems('Fish',2,$true) -or $sc.Left.CountItems('Fish',2,$true) -or
        $sc.Left.CountItems('Fish',1,$true) -ne 9 -or $sc.Right.CountItems('Fish',2,$true) -ne 1){
        throw 'Incorrect alternative ingredient debit'
    }
    if ($ctx.Plan.Invoke($pay,@($sc.Bag,$inputs))){throw 'Wrong grade substituted'}
    $ctx.Active.SetValue($null,$null)
    $ctx.StockType.GetMethod('Clear',$flags).Invoke($ctx.Stock,$null)
    if ($null -ne $ctx.Example.Invoke($ctx.Stock,@('Fish',1))){throw 'Retained stale example'}
}

function Test-StockCacheInvalidation($ctx, $left) {
    $cache = $ctx.Craft.GetField('stock',$ctx.Static).GetValue($null)
    $expiry = $ctx.Craft.GetField('expires',$ctx.Static)
    $expiry.SetValue($null,[single]12)
    $ctx.Add.Invoke($cache,@($left))
    if (!$ctx.Count.Invoke($cache,@('Fish',1))) {throw 'Missing cached fish'}
    $nextCount = $mod.GetType('ValheimQoL.BuildFromChests').GetField('nextCount',$ctx.Static)
    $nextCount.SetValue($null,[single]15)
    $mod.GetType('ValheimQoL.BuildChests').GetMethod('InvalidateMenus',$ctx.Static).Invoke($null,$null)
    if ($nextCount.GetValue($null) -ne 0) {throw 'Hammer preview survived chest change'}
    if ($expiry.GetValue($null) -ne 0 -or $ctx.Count.Invoke($cache,@('Fish',1)) -or
        $null -ne $ctx.Example.Invoke($cache,@('Fish',1))) {throw 'Chest preview survived invalidation'}
    foreach ($hook in 'UseChanged','ContentsChanged','Forget','RegisterStorage') {
        $method = $module.GetType('ValheimQoL.BuildChests').Methods | Where-Object Name -eq $hook
        if ('InvalidateMenus' -notin $method.Body.Instructions.Operand.Name) {throw "Missing stock invalidation in $hook"}
    }
}

function Read-CraftTimer($resume) {
    $timer = [object[]]@([single]-1)
    [void]$resume.Invoke($null,$timer)
    return $timer[0]
}

function Test-CraftCancelHooks($ctx, $wait, $defer, $changedCost, $resume, $original) {
    foreach ($stop in 'CancelCraft','HideMenu','NewCraft') {
        if (!$defer.Invoke($wait,@([single]10,[single]2,$original,$false))) {throw 'Transfer not deferred'}
        foreach ($row in @(@('Fish',2,4,$false),@('Fish',1,4,$true),@('Fish',2,8,$true),@('Salmon',2,4,$true))) {
            $candidate = [Activator]::CreateInstance($payType,$true)
            $ctx.Quality.SetValue($candidate,$row[1])
            $ctx.Require.Invoke($candidate,@($row[0],$row[2]))
            if ($changedCost.Invoke($wait,@($candidate)) -ne $row[3]) {throw "Bad retry cost check $row"}
        }
        $ctx.Craft.GetMethod($stop,$ctx.Static).Invoke($null,$null)
        if ((Read-CraftTimer $resume) -ne -1) {throw "Craft resumed after $stop"}
        if ($changedCost.Invoke($wait,@($candidate))) {throw "Previous cost retained after $stop"}
    }
}

function Test-CraftRetrySchedule($ctx, $wait, $defer, $due, $expired, $resume, $original) {
    if ($defer.Invoke($wait,@([single]10,[single]-1,$original,$false))) {throw 'Inactive timer revived'}
    for ($i=0; $i -lt 8; $i++) {
        $now = [single](10 + 0.25*$i)
        if (!$due.Invoke($wait,@($now,[single]2))) {throw 'Retry missed'}
        if (!$defer.Invoke($wait,@($now,[single]2,$original,$false)) -or (Read-CraftTimer $resume) -ne 2) {throw 'Wait dropped'}
        if ($due.Invoke($wait,@([single]($now+0.1),[single]2)) -or (Read-CraftTimer $resume) -ne 2) {throw 'Retry not throttled'}
    }
    Test-CraftRetryDeadline $ctx $wait $defer $due $expired $resume $original
}

function Test-CraftRetryDeadline($ctx, $wait, $defer, $due, $expired, $resume, $original) {
    if (!$expired.Invoke($wait,@([single]12)) -or $defer.Invoke($wait,@([single]12,[single]2,$original,$false))) {throw 'Deadline extended'}
    if ((Read-CraftTimer $resume) -ne -1) {throw 'Timeout resurrected timer'}
    $null = $defer.Invoke($wait,@([single]20,[single]2,$original,$false))
    if ((Read-CraftTimer $resume) -ne 2 -or !$due.Invoke($wait,@([single]20.3,[single]2))) {throw 'Retry unavailable'}
    $ctx.Craft.GetMethod('ResetWait',$ctx.Static).Invoke($null,$null)
    if ((Read-CraftTimer $resume) -ne -1) {throw 'Successful craft repeated'}
}

function Test-CraftWaitLifecycle($ctx) {
    $wait = $ctx.Craft.GetField('wait',$ctx.Static).GetValue($null)
    $defer = $wait.GetType().GetMethod('Defer',$flags)
    $due = $wait.GetType().GetMethod('Due',$flags)
    $expired = $wait.GetType().GetMethod('Expired',$flags)
    $resume = $ctx.Craft.GetMethod('Resume',$ctx.Static)
    Assert-CallOrder CraftFromChests Close ResetWait Invalidate
    Assert-CallOrder CraftFromChests Authorize Changed PrepareCraft
    $changedCost = $wait.GetType().GetMethod('Changed',$flags)
    $original = [Activator]::CreateInstance($payType,$true)
    $ctx.Quality.SetValue($original,2)
    $ctx.Require.Invoke($original,@('Fish',4))
    if ($defer.Invoke($wait,@([single]10,[single]2,$null,$false))) {throw 'Deferred without a selected ingredient'}
    if (!$defer.Invoke($wait,@([single]10,[single]2,$null,$true))) {throw 'Stale empty craft wait not deferred'}
    $ctx.Craft.GetMethod('ResetWait',$ctx.Static).Invoke($null,$null)
    Test-CraftCancelHooks $ctx $wait $defer $changedCost $resume $original
    Test-CraftRetrySchedule $ctx $wait $defer $due $expired $resume $original
}

$static = [Reflection.BindingFlags]'NonPublic,Static'
$craft = $mod.GetType('ValheimQoL.CraftFromChests',$true)
$stockType = $mod.GetType('ValheimQoL.CraftStock',$true)
$ctx = @{
    Static = $static; Craft = $craft; StockType = $stockType
    Stock = [Activator]::CreateInstance($stockType,$true)
    Active = $craft.GetField('active',$static)
    Quality = $payType.GetField('Quality',$flags)
    Add = $stockType.GetMethod('Add',$flags)
    Count = $stockType.GetMethod('Count',$flags)
    Example = $stockType.GetMethod('Example',$flags)
    Plan = $payType.GetMethod('Plan',$flags)
    Require = $payType.GetMethod('Require',$flags)
    Finish = $payType.GetMethod('Finish',$flags)
    Commit = $craft.GetMethod('Commit',$static)
}
$menu = Import-PreviewCraftAssembly $PluginPath $game
$menuCraft = $menu.GetType('ValheimQoL.CraftFromChests')
$menuStock = $menuCraft.GetField('stock',$static).GetValue($null)
$menuCount = $menuCraft.GetMethod('Count',$static)
Test-SplitCopperCrafting $ctx $menuStock $menuCount
'Verified 4 carried copper plus 5, 6 or 9 stored for a cost of 10.'
Test-FreshBronzePickaxe $ctx $menuCraft $menuStock $menuCount
'Verified fresh bronze plus stored bronze and core wood for a pickaxe.'
$sc = New-MultiMaterialScenario $ctx
$pay = Test-MultiMaterialStockAndPlan $ctx $sc
Test-MultiMaterialCommitAndQuality $ctx $sc $pay
Test-StockCacheInvalidation $ctx $sc.Left
Test-CraftWaitLifecycle $ctx
'Passed crafting stock, split payments, quality selection, cancellation, retry and duplicate commit checks.'
