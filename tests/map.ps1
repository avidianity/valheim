$ErrorActionPreference='Stop'
. "$PSScriptRoot\loader.ps1"

function Assert-Map([bool]$ok,$reason) { if (!$ok) { throw $reason } }

function Test-MapHandshakeIL($module) {
    # The server sends Begin only once. Respawn can remove the avatar after Join.
    $handshake=$module.GetType('ValheimQoL.MapSync').Methods
    $acceptBody=($handshake | Where-Object Name -eq 'Accept').Body.Instructions
    if ($acceptBody.Operand.Name -contains 'm_localPlayer' -or
        $acceptBody.Operand.Name -contains 'get_m_localPlayer' -or
        $acceptBody.Operand.Name -notcontains 'joiningPlayer') { throw 'Map reply depends on a live avatar' }
    foreach ($stage in 'Connect','ResetClient') {
        $body=($handshake | Where-Object Name -eq $stage).Body.Instructions
        if (!($body | Where-Object { $_.OpCode.Name -eq 'stsfld' -and $_.Operand.Name -eq 'joiningPlayer' })) {
            throw "Map character scope missing from $stage"
        }
    }
}

function Import-HeadlessMapMod([string]$Path) {
    $assembly=Read-RetargetedPlugin $Path
    $module=$assembly.MainModule
    Test-MapHandshakeIL $module
    # The headless runner needs a test logger without initializing Unity camera input.
    $pluginType=$module.GetType('ValheimQoL.Plugin')
    $initializer=$pluginType.Methods | Where-Object Name -eq '.cctor'
    if ($initializer) { $null=$pluginType.Methods.Remove($initializer) }
    $stream=[IO.MemoryStream]::new()
    try {
        $assembly.Write($stream)
        return [Reflection.Assembly]::Load($stream.ToArray())
    } finally {
        $assembly.Dispose()
        $stream.Dispose()
    }
}

function Test-MapWireAndPending($write, $read, $pendingType, $takeBlock, $range, $instance) {
    $raw=[byte[]]::new(8192)
    [Random]::new(10).NextBytes($raw)
    $pack=$write.Invoke($null,@(128,$raw))
    $inputData=@([ZPackage]::new($pack.GetArray()),8320,0)
    $out=$read.Invoke($null,$inputData)
    if($inputData[2] -ne 128 -or [Convert]::ToBase64String($out) -cne [Convert]::ToBase64String($raw)){throw 'Map mismatch'}
    "Map packet ok"
    $bad=@([ZPackage]::new($pack.GetArray()),8319,0)
    try { $null=$read.Invoke($null,$bad); throw 'Accepted overflow' } catch {
        if ($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]) {throw}
    }
    $queue=$pendingType.GetConstructors($instance)[0].Invoke(@(524288,1024))
    $bits=$pendingType.GetField('Bits',$instance).GetValue($queue)
    $bits[524287]=128
    $markSnapshot=$pendingType.GetMethod('MarkSnapshot',$instance)
    $markSnapshot.Invoke($queue,$null)
    $markSnapshot.Invoke($queue,$null)
    Assert-Map ($takeBlock.Invoke($queue,$range) -and $range[0] -eq 524287 -and $range[1] -eq 524288) 'empty blocks delayed exploration'
    Assert-Map (!$takeBlock.Invoke($queue,$range)) 'snapshot scheduled the same block twice'
}

function Test-SubscriberRateLimits($subscriber, $store, $instance) {
    $peer=$subscriber.GetConstructors($instance)[0].Invoke(@($store))
    $allow=$subscriber.GetMethod('Allow',$instance)
    $retry=$subscriber.GetMethod('TakeResend',$instance)
    foreach($i in 1..48){Assert-Map ($allow.Invoke($peer,@([double]1,$false))) 'normal pin rate rejected'}
    Assert-Map (!$allow.Invoke($peer,@([double]1,$false))) 'pin burst not limited'
    foreach($i in 1..51){Assert-Map ($allow.Invoke($peer,@([double]1,$true))) 'normal area rate rejected'}
    Assert-Map (!$allow.Invoke($peer,@([double]1,$true))) 'burst not limited'
    Assert-Map (!$retry.Invoke($peer,@([double]1.5))) 'retry requested too early'
    Assert-Map ($allow.Invoke($peer,@([double]2,$false))) 'new window rejected'
    Assert-Map ($retry.Invoke($peer,@([double]2))) 'missing exploration retry'
    Assert-Map (!$retry.Invoke($peer,@([double]3))) 'duplicate retry'
    return $peer
}

function Test-TwoPeerMergeAndCommit($dir, $file, $create, $store, $peer) {
    $pin=[Activator]::CreateInstance($pinType,$true)
    $pin.Id=[guid]::NewGuid().ToString('N')
    $pin.Name='Forest'
    $pin.Type=6
    $pin.Position=[UnityEngine.Vector3]::new(11,2,-3)
    $packet=$wire.GetMethod('Pin',$flags).Invoke($null,@($pin))
    $reply=$wire.GetMethod('ReadPin',$flags).Invoke($null,@([ZPackage]::new($packet.GetArray())))
    Assert-Map ($reply.Id -eq $pin.Id -and $reply.Position.z -eq -3) 'pin transport'
    Assert-Map ($merge.Invoke($store,@(0,[byte[]](1,4)))) 'peer A explored'
    Assert-Map ($merge.Invoke($store,@(0,[byte[]](2,4)))) 'peer B explored'
    Assert-Map (!$merge.Invoke($store,@(0,[byte[]](1,4)))) 'duplicate changed map'
    $sync.GetField('store',$flags).SetValue($null,$store)
    $receipts=$sync.GetField('receipts',$flags).GetValue($null)
    [void]$sync.GetMethod('Edit',$flags).Invoke($null,@($null,$reply))
    Assert-Map ($receipts.Count -eq 1 -and !(Test-Path $file)) 'premature acknowledgement'
    $commit=$sync.GetMethod('CommitPins',$flags)
    $mod.GetType('ValheimQoL.Plugin',$true).GetField('Log',$flags).SetValue($null,[BepInEx.Logging.ManualLogSource]::new('Map tests'))
    $null=[IO.Directory]::CreateDirectory($dir)
    $lock=[IO.File]::Open("$file.tmp",[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        [void]$commit.Invoke($null,@([single]2))
        Assert-Map ($receipts.Count -eq 1 -and !(Test-Path $file)) 'acknowledged failed disk write'
    } finally { $lock.Dispose() }
    [void]$commit.Invoke($null,@([single]7))
    Assert-Map ($receipts.Count -eq 0 -and (Test-Path $file)) 'missing commit'
    return @{ Pin=$pin; Reply=$reply; Receipts=$receipts; Commit=$commit }
}

function Test-DuplicateAndRenameConflict($file, $create, $subscriber, $peer, $ctx) {
    $store=$ctor.Invoke($create)
    $first=$edit.Invoke($store,@($ctx.Reply))
    Assert-Map ($first.Revision -eq 1) 'create'
    $tryEdit=$storeType.GetMethod('TryEdit',$instance)
    $ctx.Reply.Id=[guid]::NewGuid().ToString('N')
    $attempt=[object[]]@($ctx.Reply,$false)
    $canonical=$tryEdit.Invoke($store,$attempt)
    Assert-Map (!$attempt[1] -and $canonical.Id -eq $first.Id) 'concurrent imports duplicated pin'
    $sync.GetField('store',$flags).SetValue($null,$store)
    $submit=$sync.GetMethod('Edit',$flags)
    [void]$submit.Invoke($null,@($null,$ctx.Reply))
    [void]$ctx.Commit.Invoke($null,@([single]8))
    $history=$subscriber.GetField('Proposals',$instance)
    $remote=$history.GetValue($peer)
    $apply=$remote.GetType().GetMethod('Apply',$instance)
    $duplicateArgs=[object[]]@($store,$ctx.Reply,$false)
    $resolved=$apply.Invoke($remote,$duplicateArgs)
    Assert-Map (!$duplicateArgs[2] -and $resolved.Id -eq $first.Id) 'peer duplicate decision'
    $mismatch=$false
    try { $null=$ctor.Invoke(@($file.ToString(),1048576)) }
    catch { $mismatch=$_.Exception.GetBaseException() -is [ArgumentException] }
    Assert-Map $mismatch 'wrong resolution treated as corrupt data'
    return @{ Store=$store; First=$first; TryEdit=$tryEdit; Canonical=$canonical; Submit=$submit; History=$history; Remote=$remote; Apply=$apply }
}

function Test-DeleteReconnectAndBackup($dir, $file, $create, $subscriber, $ctx, $st) {
    $st.First.Name='Forest camp'
    $st.First.Checked=$true
    $latest=$edit.Invoke($st.Store,@($st.First))
    $current=$storeType.GetMethod('IsCurrent',$instance)
    Assert-Map (!$current.Invoke($st.Store,@($st.Canonical))) 'stale duplicate receipt accepted after rename'
    Assert-Map ($current.Invoke($st.Store,@($latest))) 'current receipt rejected'
    $st.Submit.Invoke($null,@($null,$ctx.Reply))
    $ctx.Commit.Invoke($null,@([single]14))
    Assert-Map (@($storeType.GetProperty('Pins',$instance).GetValue($st.Store,$null)).Count -eq 1) 'retry recreated renamed marker'
    $st.First.Deleted=$true
    $attempt=[object[]]@($st.First,$true)
    $conflict=$st.TryEdit.Invoke($st.Store,$attempt)
    Assert-Map (!$attempt[1]) 'stale edit acknowledged'
    Assert-Map ($conflict.Revision -eq 2 -and $conflict.Checked -and !$conflict.Deleted) 'stale delete won'
    $save.Invoke($st.Store,$null)
    $store=$ctor.Invoke($create)
    Assert-Map ($area.GetValue($store)[0] -eq 3) 'exploration union lost'
    Assert-Map ($edit.Invoke($store,@($ctx.Pin)).Name -eq 'Forest camp') 'rejoin lost rename'
    Test-DeleteResurrectionAndBackup $dir $file $create $subscriber $ctx $st $store $latest $current
}

function Test-DeleteResurrectionAndBackup($dir, $file, $create, $subscriber, $ctx, $st, $store, $latest, $current) {
    $latest.Deleted=$true
    $null=$edit.Invoke($store,@($latest))
    $sync.GetField('store',$flags).SetValue($null,$store)
    $st.Submit.Invoke($null,@($null,$ctx.Reply))
    $ctx.Commit.Invoke($null,@([single]20))
    $store=$ctor.Invoke($create)
    Assert-Map ($edit.Invoke($store,@($ctx.Pin)).Deleted) 'resurrected deleted pin'
    Assert-Map (@($storeType.GetProperty('Pins',$instance).GetValue($store,$null)).Count -eq 0) 'retry recreated deleted marker'
    $duplicateArgs=[object[]]@($store,$ctx.Reply,$false)
    $resolved=$st.Apply.Invoke($st.Remote,$duplicateArgs)
    Assert-Map (!$duplicateArgs[2] -and !$current.Invoke($store,@($resolved))) 'peer retry resurrected deleted marker'
    $newPeer=$subscriber.GetConstructors($instance)[0].Invoke(@($store))
    $resolved=$st.Apply.Invoke($st.History.GetValue($newPeer),$duplicateArgs)
    Assert-Map ($duplicateArgs[2] -and $resolved.Id -eq $ctx.Reply.Id) 'connection retained stale decision'
    $ctx.Pin.Name='!secret'
    Assert-Map ($null -eq $edit.Invoke($store,@($ctx.Pin))) 'accepted private pin'
    [IO.File]::WriteAllBytes($file,[byte[]](1,2))
    $store=$ctor.Invoke($create)
    Assert-Map ($storeType.GetProperty('Dirty',$instance).GetValue($store,$null)) 'backup recovery failed'
    $save.Invoke($store,$null)
    Assert-Map (Test-Path "$file.corrupt") 'missing recovery evidence'
    foreach ($entry in $file,"$file.bak","$file.corrupt") { [IO.File]::Delete($entry) }
    [IO.Directory]::Delete($dir)
}

function Test-PinPrivacyAndEligibility($reply) {
    $eligible=$pins.GetMethod('Eligible',$flags)
    $local=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([Minimap+PinData])
    $local.m_name='Camp'
    $local.m_save=$true
    $local.m_type=0
    Assert-Map ($eligible.Invoke($null,@($local))) 'local marker missing'
    $local.m_save=$false
    Assert-Map (!$eligible.Invoke($null,@($local))) 'shared marker included'
    $local.m_save=$true
    $local.m_ownerID=12
    Assert-Map (!$eligible.Invoke($null,@($local))) 'other player marker included'
    $local.m_ownerID=0
    $local.m_name='  !hide'
    Assert-Map (!$eligible.Invoke($null,@($local))) 'private marker included'
    $table=$pins.GetMethod('AllowTablePin',$flags)
    foreach ($name in @('  !hide','<private>',('a' * 65))) {
        $local.m_name=$name
        Assert-Map (!$table.Invoke($null,@($local))) 'cartography table leaked local-only pin'
    }
    $local.m_name='Camp'
    Assert-Map ($table.Invoke($null,@($local))) 'cartography table lost valid pin'
    $local.m_type=4
    Assert-Map ($table.Invoke($null,@($local))) 'automatic pin changed by table filter'
    Assert-Map (!$eligible.Invoke($null,@($local))) 'automatic marker included'
    $restored=[Collections.Generic.List[Minimap+PinData]]::new()
    $local.m_type=$reply.Type
    $local.m_name=$reply.Name
    $local.m_pos=$reply.Position
    $restored.Add($local)
    $take=$pins.GetMethod('TakeRestored',$flags)
    $local.m_ownerID=12
    Assert-Map ($null -eq $take.Invoke($null,@($restored,$reply))) 'rebound another player marker'
    $local.m_ownerID=0
    Assert-Map ([object]::ReferenceEquals($local,$take.Invoke($null,@($restored,$reply)))) 'pending marker not rebound'
    Assert-Map ($null -eq $take.Invoke($null,@($restored,$reply))) 'restored marker reused twice'
    return @{ Local=$local; Table=$table; Restored=$restored }
}

function Test-DraftPrivacyAndImportBudget($create, $reply, $receipts, $priv) {
    $confirm=$pins.GetMethod('Confirmed',$flags)
    Assert-Map (!$confirm.Invoke($null,@('!secret',$true,$true))) 'cancelled draft published'
    Assert-Map (!$confirm.Invoke($null,@('',$false,$false))) 'empty dismissal published'
    Assert-Map ($confirm.Invoke($null,@('',$false,$true))) 'blank Enter lost'
    Assert-Map ($pins.GetMethod('NeedsProtection',$flags).Invoke($null,@('<hidden>'))) 'raw angle brackets missed'
    $priv.Local.m_name=$pins.GetMethod('PrivateName',$flags).Invoke($null,@(' hidden '))
    Assert-Map (!$priv.Table.Invoke($null,@($priv.Local))) 'sanitized marker leaked'
    $priv.Local.m_name='Camp'
    [void]$pins.GetField('Present',$flags).GetValue($null).Add($priv.Local)
    for ($i=0;$i -lt 1000;$i++) {
        $bulk=[Activator]::CreateInstance($entryType,$true)
        $entryType.GetField('Local',$instance).SetValue($bulk,$priv.Local)
        $entryType.GetField('Bulk',$instance).SetValue($bulk,$true)
        $entries.Add([guid]::NewGuid().ToString('N'),$bulk)
    }
    $store=$ctor.Invoke($create)
    $sync.GetField('store',$flags).SetValue($null,$store)
    $reply.Id=[guid]::NewGuid().ToString('N')
    $accepted=$edit.Invoke($store,@($reply))
    $deletion=[Activator]::CreateInstance($entryType,$true)
    $entryType.GetField('Accepted',$instance).SetValue($deletion,$accepted)
    $entries.Add($reply.Id,$deletion)
    $receipts.Clear()
    $pins.GetField('sendsLeft',$flags).SetValue($null,4)
    [void]$pins.GetMethod('DispatchChanges',$flags).Invoke($null,@($null,[single]1))
    Assert-Map ($receipts.Count -eq 4) 'incorrect import budget'
    Assert-Map ($receipts.Peek().GetType().GetField('Id',$instance).GetValue($receipts.Peek()) -eq $reply.Id) 'import delayed deletion'
    return @{ Store=$store; Accepted=$accepted; Deletion=$deletion }
}

function Test-SharedIndexAndDeferredDelete($priv, $imp) {
    $queued=[Activator]::CreateInstance($entryType,$true)
    $entryType.GetField('Bulk',$instance).SetValue($queued,$true)
    $missing=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([Minimap+PinData])
    $missing.m_save=$true
    $missing.m_name='Deleted'
    $entryType.GetField('Local',$instance).SetValue($queued,$missing)
    $entries.Add('deleted',$queued)
    $priv.Restored.Add($priv.Local)
    $capture=$pins.GetMethod('CapturePresent',$flags)
    [void]$capture.Invoke($null,@(,$priv.Restored))
    Assert-Map (!$entries.ContainsKey('deleted') -and $entries.Count -eq 1001) 'reload resurrected deleted queued pin'
    $entries.Clear()
    $already=$pins.GetMethod('AlreadyShared',$flags)
    $indexShared=$pins.GetMethod('IndexShared',$flags)
    $priv.Local.m_name=$imp.Accepted.Name
    $entryType.GetField('Pending',$instance).SetValue($imp.Deletion,$null)
    $entries.Add($imp.Accepted.Id,$imp.Deletion)
    [void]$indexShared.Invoke($null,$null)
    Assert-Map (!$already.Invoke($null,@($priv.Local))) 'merged into detached shared pin'
    $public=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([Minimap+PinData])
    $public.m_type=$imp.Accepted.Type
    $public.m_name=$imp.Accepted.Name
    $public.m_pos=$imp.Accepted.Position
    $entryType.GetField('Local',$instance).SetValue($imp.Deletion,$public)
    [void]$indexShared.Invoke($null,$null)
    Assert-Map ($already.Invoke($null,@($priv.Local))) 'missed stable shared duplicate'
    $public.m_checked=$true
    [void]$indexShared.Invoke($null,$null)
    Assert-Map (!$already.Invoke($null,@($priv.Local))) 'merged into edited shared pin'
    $public.m_checked=$false
    $tombstone=$pinType.GetMethod('Copy',$instance).Invoke($imp.Accepted,$null)
    $tombstone.Deleted=$true
    $tombstone.Revision++
    $entryType.GetField('Deferred',$instance).SetValue($imp.Deletion,$tombstone)
    [void]$indexShared.Invoke($null,$null)
    Assert-Map (!$already.Invoke($null,@($priv.Local))) 'merged into deferred deletion'
    $entryType.GetField('Local',$instance).SetValue($imp.Deletion,$null)
    [void]$pins.GetMethod('CollectResumed',$flags).Invoke($null,@($null))
    Assert-Map ($pins.GetField('resumed',$flags).GetValue($null).Contains($tombstone)) 'private rename stalled a deferred deletion'
    $entryType.GetField('Deferred',$instance).SetValue($imp.Deletion,$null)
    $entries.Clear()
    return @{ Missing=$missing; Capture=$capture; Already=$already; IndexShared=$indexShared }
}

function Test-RemovalJournalReconnect($dir, $reply, $priv, $imp, $idx) {
    $scope=@($dir.ToString(),[long]123,[long]456)
    $pending=$pinType.GetMethod('Copy',$instance).Invoke($imp.Accepted,$null)
    $pending.Checked=$true
    $echo=$edit.Invoke($imp.Store,@($pending))
    $journalField.SetValue($null,$open.Invoke($scope))
    $entryType.GetField('Local',$instance).SetValue($imp.Deletion,$priv.Local)
    $entryType.GetField('Pending',$instance).SetValue($imp.Deletion,$pending)
    $entries.Add($imp.Accepted.Id,$imp.Deletion)
    $priv.Local.m_name='!secret'
    $priv.Local.m_save=$false
    [void]$idx.Capture.Invoke($null,@(,$priv.Restored))
    Assert-Map ($priv.Local.m_save -and !$entryType.GetField('Local',$instance).GetValue($imp.Deletion)) 'lost private copy'
    $journalFile=Join-Path $dir '123.456.removals'
    Assert-Map (![IO.File]::ReadAllText($journalFile).Contains('secret')) 'persisted private text'
    Assert-Map ($retryPin.Invoke($open.Invoke($scope),@($imp.Accepted))) 'missed uncommitted edit'
    Assert-Map (!$retryPin.Invoke($open.Invoke(@($dir.ToString(),[long]124,[long]456)),@($echo))) 'wrong world'
    Assert-Map (!$retryPin.Invoke($open.Invoke(@($dir.ToString(),[long]123,[long]457)),@($echo))) 'wrong character'
    [void](Test-JournalConflictAndCreate $dir $journalFile $scope $reply $priv $imp $idx $echo)
    return ,$scope
}

function Test-JournalConflictAndCreate($dir, $journalFile, $scope, $reply, $priv, $imp, $idx, $echo) {
    $conflict=$pinType.GetMethod('Copy',$instance).Invoke($echo,$null)
    $conflict.Name='Competing edit'
    Assert-Map (!$retryPin.Invoke($open.Invoke($scope),@($conflict))) 'deleted competing revision'
    $conflict.Name=$echo.Name
    $conflict.Revision++
    Assert-Map (!$retryPin.Invoke($open.Invoke($scope),@($conflict))) 'deleted newer revision'
    $reopened=$open.Invoke($scope)
    $journalField.SetValue($null,$reopened)
    $rejoined=[Activator]::CreateInstance($entryType,$true)
    $pins.GetMethod('Reconcile',$flags).Invoke($null,@($null,$rejoined,$echo))
    $remove=$pins.GetMethod('Proposal',$flags).Invoke($null,@($echo.Id,$entryType.GetField('Accepted',$instance).GetValue($rejoined),$null))
    Assert-Map ($remove.Deleted -and $remove.Name -eq $echo.Name -and $remove.Revision -eq $echo.Revision) 'wrong delete after reconnect'
    $removed=$edit.Invoke($imp.Store,@($remove))
    Assert-Map ($removed.Deleted -and !$retryPin.Invoke($reopened,@($removed))) 'delete not resolved'
    $journal.GetMethod('Save',$instance).Invoke($reopened,$null)
    Assert-Map (!(Test-Path $journalFile)) 'kept acknowledged removal'
    $entries.Clear()
    $entryType.GetField('Accepted',$instance).SetValue($imp.Deletion,$null)
    $entryType.GetField('Local',$instance).SetValue($imp.Deletion,$idx.Missing)
    $entryType.GetField('Pending',$instance).SetValue($imp.Deletion,$reply)
    $entries.Add($reply.Id,$imp.Deletion)
    $idx.Capture.Invoke($null,@(,$priv.Restored))
    $reopened=$open.Invoke($scope)
    Assert-Map ($retryPin.Invoke($reopened,@($imp.Accepted))) 'missed removal during create'
    $journal.GetMethod('FinishSnapshot',$instance).Invoke($reopened,@(,[string[]]@()))
    $journal.GetMethod('Save',$instance).Invoke($reopened,$null)
    Assert-Map (!(Test-Path $journalFile)) 'kept absent removal'
}

function Test-DroppedCreateAndDetachedEdit($dir, $create, $scope, $receipts, $submit, $priv, $idx) {
    $journalField.SetValue($null,$open.Invoke($scope))
    $entries.Clear()
    $receipts.Clear()
    $store=$ctor.Invoke($create)
    $sync.GetField('store',$flags).SetValue($null,$store)
    $dispatch=$pins.GetMethod('DispatchChanges',$flags)
    $pins.GetField('sendsLeft',$flags).SetValue($null,4)
    $newId=[guid]::NewGuid().ToString('N')
    $draft=[Activator]::CreateInstance($entryType,$true)
    $entryType.GetField('Local',$instance).SetValue($draft,$idx.Missing)
    $entries.Add($newId,$draft)
    $priv.Restored.Add($idx.Missing)
    $idx.Capture.Invoke($null,@(,$priv.Restored))
    $dispatch.Invoke($null,@($null,[single]1))
    $original=$pendingField.GetValue($draft)
    Assert-Map ($receipts.Count -eq 1 -and $original.Name -eq 'Deleted') 'missing initial create'
    $receipts.Clear()
    $empty=$ctor.Invoke($create)
    $sync.GetField('store',$flags).SetValue($null,$empty)
    $null=$priv.Restored.Remove($idx.Missing)
    $idx.Capture.Invoke($null,@(,$priv.Restored))
    $dispatch.Invoke($null,@($null,[single]7))
    $probe=$pendingField.GetValue($draft)
    Assert-Map ($probe.Deleted -and !$probe.Name -and !$probe.Revision -and $probe.Id -eq $newId) 'retried deleted content'
    $submit.Invoke($null,@($null,$original))
    Assert-Map ($receipts.Count -eq 2 -and !$storeType.GetProperty('Dirty',$instance).GetValue($empty,$null)) 'late create republished deleted marker'
    $pins.GetMethod('Resolve',$flags).Invoke($null,@($null,$newId,$null))
    Assert-Map (!$entries.ContainsKey($newId)) 'unresolved absent create'
    Test-ProbeAndDetachedEdit $dir $store $draft $original $probe $dispatch $priv $idx
}

function Test-ProbeAndDetachedEdit($dir, $store, $draft, $original, $probe, $dispatch, $priv, $idx) {
    $existing=$edit.Invoke($store,@($probe))
    Assert-Map ($existing.Revision -eq 1 -and !$existing.Deleted) 'probe changed existing pin'
    $existing.Name='Competing edit'
    $changed=$edit.Invoke($store,@($existing))
    $result=$edit.Invoke($store,@($probe))
    Assert-Map ($result.Name -eq $changed.Name -and !$result.Deleted) 'probe removed concurrent edit'
    $newId=[guid]::NewGuid().ToString('N')
    $original.Id=$newId
    $original.Name='Public'
    $changed=$edit.Invoke($store,@($original))
    $entryType.GetField('Accepted',$instance).SetValue($draft,$changed)
    $entryType.GetField('Local',$instance).SetValue($draft,$priv.Local)
    $pendingField.SetValue($draft,$null)
    $entries.Add($newId,$draft)
    $priv.Local.m_name='Unsynced edit'
    $dispatch.Invoke($null,@($null,[single]8))
    Assert-Map ($pendingField.GetValue($draft).Name -eq 'Unsynced edit') 'missing edit'
    $priv.Local.m_name='!secret'
    $idx.Capture.Invoke($null,@(,$priv.Restored))
    $sync.GetField('store',$flags).SetValue($null,$store)
    $dispatch.Invoke($null,@($null,[single]14))
    $delete=$pendingField.GetValue($draft)
    Assert-Map ($delete.Deleted -and $delete.Revision -eq $changed.Revision -and $delete.Name -eq $changed.Name) 'retried detached edit'
    $result=$edit.Invoke($store,@($original))
    Assert-Map ($result.Deleted -and $result.Revision -eq 2) 'lost edit replayed before delete'
    $entries.Clear()
    $journal.GetMethod('Forget',$instance).Invoke($journalField.GetValue($null),@($newId))
    $journal.GetMethod('Save',$instance).Invoke($journalField.GetValue($null),$null)
    'Passed dropped create, late retry, missing echo and detached edit checks.'
    [IO.Directory]::Delete($dir)
}

function Test-SoloCartographyAndScaleIndex($priv, $imp, $idx) {
    $multiplayer=$pins.GetMethod('Multiplayer',$flags)
    Assert-Map (!$multiplayer.Invoke($null,@($true,$false))) 'solo world opted into protection'
    Assert-Map ($multiplayer.Invoke($null,@($true,$true))) 'open host skipped protection'
    Assert-Map ($multiplayer.Invoke($null,@($false,$false))) 'joining client skipped protection'
    $arguments=[object[]]@($priv.Restored,$null)
    $pins.GetMethod('FilterTable',$flags).Invoke($null,$arguments)
    Assert-Map ([object]::ReferenceEquals($priv.Restored,$arguments[0]) -and !$arguments[1]) 'filtered solo cartography'
    $pins.GetMethod('Submitting',$flags).Invoke($null,@($priv.Local,$null))
    'Passed pre-reload cancellation, offline removals, private rename recovery, conflict and solo checks.'
    $entries.Clear()
    $priv.Local.m_name='Not a duplicate'
    $priv.Local.m_save=$true
    $priv.Local.m_ownerID=0
    $a=$null; $shown=$null
    foreach($i in 1..4096) {
        $e=[Activator]::CreateInstance($entryType,$true)
        $a=$pinType.GetMethod('Copy',$instance).Invoke($imp.Accepted,$null)
        $a.Name="Marker $i"
        $shown=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([Minimap+PinData])
        $shown.m_type=$a.Type; $shown.m_name=$a.Name; $shown.m_pos=$a.Position; $shown.m_checked=$a.Checked
        $entryType.GetField('Local',$instance).SetValue($e,$shown)
        $entryType.GetField('Accepted',$instance).SetValue($e,$a)
        $entries.Add([guid]::NewGuid().ToString('N'),$e)
    }
    $args1=[object[]]@($priv.Local)
    foreach($n in 1000,4096) {
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $idx.IndexShared.Invoke($null,$null)
        for($i=0;$i -lt $n;$i++){if ($idx.Already.Invoke($null,$args1)){throw 'False duplicate'}}
        $watch.Stop()
        "Shared pin index with 4096 records and $n lookups took $($watch.Elapsed.TotalMilliseconds) ms"
    }
    Assert-Map ($idx.Already.Invoke($null,@($shown))) 'missing exact duplicate'
    $shown.m_pos=[UnityEngine.Vector3]::new($a.Position.x,($a.Position.y+1),$a.Position.z)
    Assert-Map (!$idx.Already.Invoke($null,@($shown))) 'merged markers with different heights'
}

function New-MapSpecPin($spec) {
    $p=[Activator]::CreateInstance($pinType,$true)
    $p.Id=$spec.Id; $p.Name=$spec.Name; $p.Type=$spec.Type
    $p.Position=[UnityEngine.Vector3]::new($spec.X,$spec.Y,$spec.Z); $p.Checked=$spec.Checked
    return $p
}

function Assert-BinaryGuidLayout([string]$rtFile, $specs) {
    $expectedById=@{}
    foreach ($s in $specs) { $expectedById[$s.Id]=[guid]::new($s.Id).ToByteArray() }
    $bytes=[IO.File]::ReadAllBytes($rtFile)
    $offset=44 + 8
    $seenGuids=@{}
    for ($i=0; $i -lt $specs.Count; $i++) {
        $rawGuid=[byte[]]::new(16)
        [Array]::Copy($bytes,$offset,$rawGuid,0,16)
        $parsedId=[guid]::new($rawGuid).ToString('N')
        Assert-Map ($expectedById.ContainsKey($parsedId)) "unexpected GUID bytes parsed as $parsedId"
        Assert-Map ([Convert]::ToBase64String($rawGuid) -ceq [Convert]::ToBase64String($expectedById[$parsedId])) "GUID bytes mismatch for $parsedId"
        $seenGuids[$parsedId]=$true
        $labelLen=$bytes[$offset + 38]
        $offset += 39 + $labelLen
    }
    Assert-Map ($offset -eq $bytes.Length -and $seenGuids.Count -eq $specs.Count) 'unexpected binary record layout'
}

function Assert-ReloadedRoundTripPins([string]$rtFile, $specs) {
    $pinsProp=$storeType.GetProperty('Pins',$instance)
    $reloaded=$ctor.Invoke(@($rtFile.ToString(),64))
    $loadedPins=@{}
    foreach ($lp in $pinsProp.GetValue($reloaded,$null)) { $loadedPins[$lp.Id]=$lp }
    Assert-Map ($loadedPins.Count -eq $specs.Count) 'reloaded pin count mismatch'
    foreach ($s in $specs) {
        $lp=$loadedPins[$s.Id]
        Assert-Map ($null -ne $lp) "missing reloaded pin $($s.Id)"
        Assert-Map ($lp.Name -ceq $s.Name -and $lp.Type -eq $s.Type -and $lp.Checked -eq $s.Checked) "reloaded pin fields mismatch for $($s.Id)"
        Assert-Map ($lp.Position.x -eq $s.X -and $lp.Position.y -eq $s.Y -and $lp.Position.z -eq $s.Z) "reloaded pin position mismatch for $($s.Id)"
    }
}

function Test-MapStoreRoundTrip {
    $rtDir=Join-Path $env:TEMP ('qol-map-rt-'+[guid]::NewGuid().ToString('N'))
    $rtFile=Join-Path $rtDir 'roundtrip.map'
    try {
        $rtStore=$ctor.Invoke(@($rtFile.ToString(),64))
        $specs=@(
            @{ Id='0123456789abcdef0123456789abcdef'; Name='Base'; Type=0; X=10.5; Y=2.25; Z=-4.5; Checked=$false },
            @{ Id='fedcba9876543210a1b2c3d4e5f60718'; Name="Outpost $([char]0x00C6)$([char]0x00D8)$([char]0x00C5)"; Type=2; X=-100.0; Y=15.0; Z=320.75; Checked=$true },
            @{ Id='00112233445566778899aabbccddeeff'; Name='Mine #3'; Type=6; X=0.0; Y=-12.5; Z=512.0; Checked=$false }
        )
        $r0=$edit.Invoke($rtStore,@((New-MapSpecPin $specs[0])))
        $save.Invoke($rtStore,$null)
        $firstBuf=$storeType.GetField('saveBuffer',$instance).GetValue($rtStore)
        Assert-Map ($null -ne $firstBuf) 'save buffer not allocated'
        foreach ($s in $specs[1..2]) { $null=$edit.Invoke($rtStore,@((New-MapSpecPin $s))) }
        $save.Invoke($rtStore,$null)
        Assert-Map ([object]::ReferenceEquals($firstBuf,$storeType.GetField('saveBuffer',$instance).GetValue($rtStore))) 'save buffer not reused across growth'
        $r0.Checked=$true; $specs[0].Checked=$true
        $null=$edit.Invoke($rtStore,@($r0))
        $save.Invoke($rtStore,$null)
        Assert-Map ([object]::ReferenceEquals($firstBuf,$storeType.GetField('saveBuffer',$instance).GetValue($rtStore))) 'save buffer not reused on steady save'
        Assert-BinaryGuidLayout $rtFile $specs
        Assert-ReloadedRoundTripPins $rtFile $specs
        'Passed MapStore reusable save buffer, binary GUID layout and multi-pin round-trip checks.'
    } finally {
        if (Test-Path $rtDir) { [IO.Directory]::Delete($rtDir,$true) }
    }
}

$game=Get-ValheimDir
$null=Import-ValheimTestCore $game @('netstandard','UnityEngine.SharedInternalsModule','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.UIModule','Unity.TextMeshPro','gui_framework','assembly_utils','assembly_guiutils','SoftReferenceableAssets','Splatform','assembly_valheim')
$mod=Import-HeadlessMapMod "$PSScriptRoot\..\artifacts\ValheimQoL.dll"
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$instance=[Reflection.BindingFlags]'NonPublic,Instance'
$wire=$mod.GetType('ValheimQoL.MapWire',$true)
$write=$wire.GetMethod('Area',$flags)
$read=$wire.GetMethod('ReadArea',$flags)
$storeType=$mod.GetType('ValheimQoL.MapStore',$true)
$pendingType=$mod.GetType('ValheimQoL.MapExploration+Pending',$true)
$takeBlock=$pendingType.GetMethod('Take',$instance)
$range=[object[]]@(0,0)
$ctor=$storeType.GetConstructors($instance)[0]
$edit=$storeType.GetMethod('Edit',$instance)
$merge=$storeType.GetMethod('Merge',$instance)
$save=$storeType.GetMethod('Save',$instance)
$area=$storeType.GetField('Area',$instance)
$pinType=$mod.GetType('ValheimQoL.SharedPin',$true)
$sync=$mod.GetType('ValheimQoL.MapSync',$true)
$pins=$mod.GetType('ValheimQoL.MapPins',$true)
$entries=$pins.GetField('Entries',$flags).GetValue($null)
$entryType=$pins.GetNestedType('Entry',[Reflection.BindingFlags]::NonPublic)
$pendingField=$entryType.GetField('Pending',$instance)
$journal=$mod.GetType('ValheimQoL.MapRemovals',$true)
$open=$journal.GetConstructors($instance)[0]
$retryPin=$journal.GetMethod('Retry',$instance)
$journalField=$pins.GetField('removals',$flags)

Test-MapWireAndPending $write $read $pendingType $takeBlock $range $instance
$dir=Join-Path $env:TEMP ('qol-map-'+[guid]::NewGuid().ToString('N'))
$file=Join-Path $dir 'test.map'
$create=@($file.ToString(),4194304)
$store=$ctor.Invoke($create)
$subscriber=$sync.GetNestedType('Subscriber',[Reflection.BindingFlags]::NonPublic)
$peer=Test-SubscriberRateLimits $subscriber $store $instance
$ctx=Test-TwoPeerMergeAndCommit $dir $file $create $store $peer
$st=Test-DuplicateAndRenameConflict $file $create $subscriber $peer $ctx
Test-DeleteReconnectAndBackup $dir $file $create $subscriber $ctx $st
'Passed two-peer map merge, pin transport, edits, conflicts, reconnect and backup checks.'
$priv=Test-PinPrivacyAndEligibility $ctx.Reply
'Passed privacy, personal pin eligibility and pending reload checks.'
$imp=Test-DraftPrivacyAndImportBudget $create $ctx.Reply $ctx.Receipts $priv
'Passed draft privacy and 1000-pin import scheduling checks.'
$idx=Test-SharedIndexAndDeferredDelete $priv $imp
$scope=Test-RemovalJournalReconnect $dir $ctx.Reply $priv $imp $idx
Test-DroppedCreateAndDetachedEdit $dir $create $scope $ctx.Receipts $st.Submit $priv $idx
Test-SoloCartographyAndScaleIndex $priv $imp $idx
Test-MapStoreRoundTrip
