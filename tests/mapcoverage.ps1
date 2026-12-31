# Extend the compiled plugin harness with wire, storage and journal boundaries.
. "$PSScriptRoot\map.ps1"
function Assert-InvalidMapData([scriptblock]$action, [string]$case) {
    try { $null = & $action }
    catch {
        for ($errorDetail = $_.Exception; $errorDetail; $errorDetail = $errorDetail.InnerException) {
            if ($errorDetail -is [IO.InvalidDataException]) { return }
        }
        throw
    }
    throw "Accepted malformed map data ($case)"
}

# Reject invalid headers, decompression overrun and short compressed output.
$bytes = $write.Invoke($null,@(0,[byte[]](1,2,3,4))).GetArray()
foreach ($case in @(@(0,-1),@(0,[int]::MaxValue),@(4,0),@(4,8193),@(4,3),@(4,5),@(8,0),@(8,8449),@(8,1))) {
    $data = $bytes.Clone()
    [BitConverter]::GetBytes([int]$case[1]).CopyTo($data,$case[0])
    Assert-InvalidMapData { $read.Invoke($null,@([ZPackage]::new($data),16384,0)) } "area header $case"
}
$valid = $storeType.GetMethod('Valid',$flags)
$encode = $wire.GetMethod('Pin',$flags)
$decode = $wire.GetMethod('ReadPin',$flags)
$copyPin = $pinType.GetMethod('Copy',$instance)
$point = [Activator]::CreateInstance($pinType,$true)
$point.Id = '1234567890abcdef1234567890abcdef'
$point.Type = 6
$point.Name = ([string][char]0x7530) * 64
$point.Position = [UnityEngine.Vector3]::new(-12000,10000,12000)
$point.Checked = $true
$payload = $encode.Invoke($null,@($point)).GetArray()
$roundTrip = $decode.Invoke($null,@([ZPackage]::new($payload)))
Assert-Map ($roundTrip.Checked -and $roundTrip.Name -ceq $point.Name -and $roundTrip.Position.Equals($point.Position)) 'Maximum UTF8 label and position round trip'
foreach ($data in @([byte[]]($payload + 0),[byte[]]::new(513))) {
    Assert-InvalidMapData { $decode.Invoke($null,@([ZPackage]::new($data))) } 'pin trailing bytes or oversize'
}
$invalid = @{
    Id = @('',$point.Id.ToUpperInvariant(),('0'*32),('x'*32))
    Revision = @(-1)
    Name = @(' !mine','wood>','<b>','$trader',('new'+[char]10+'line'),('z'*65))
    Type = @(-1,4,5,7,8,17)
    Position = @([UnityEngine.Vector3]::new([single]::NaN,0,0),[UnityEngine.Vector3]::new(0,-10001,0),
        [UnityEngine.Vector3]::new(12001,0,0),[UnityEngine.Vector3]::new(0,0,-12001))
}
foreach ($field in $invalid.Keys) {
    foreach ($value in $invalid[$field]) {
        $probe = $copyPin.Invoke($point,$null)
        $probe.$field = $value
        Assert-Map (!$valid.Invoke($null,@($probe))) "Accepted invalid $field"
        $data = $encode.Invoke($null,@($probe)).GetArray()
        Assert-InvalidMapData { $decode.Invoke($null,@([ZPackage]::new($data))) } "invalid pin $field"
    }
}
$probe = $copyPin.Invoke($point,$null)
$probe.Name = [string][char]0xd800
Assert-Map (!$valid.Invoke($null,@($probe))) 'Unpaired surrogate reached the map writer'

# A 9-pixel map exercises the trailing byte mask and exact storage boundaries.
$root = [IO.Directory]::CreateDirectory((Join-Path $env:TEMP ('valheim-map-test-'+[guid]::NewGuid().ToString('N')))).FullName
try {
    $path = Join-Path $root 'tiny.map'
    $small = $ctor.Invoke(@($path.ToString(),9))
    $save.Invoke($small,$null)
    Assert-Map (!(Test-Path -LiteralPath $path)) 'Clean save created an empty map file'
    foreach ($offset in @(-1,1,[int]::MaxValue)) {
        Assert-Map (!$merge.Invoke($small,@($offset,[byte[]](1,1)))) 'Out-of-range exploration write'
    }
    Assert-Map (!$merge.Invoke($small,@(1,[byte[]](254)))) 'Padding bits marked the map dirty'
    Assert-Map ($merge.Invoke($small,@(0,[byte[]](128,255)))) 'Final pixel was ignored'
    $accepted = $edit.Invoke($small,@($point))
    $accepted.Name = 'Changed without saving'
    Assert-Map ($edit.Invoke($small,@($point)).Name -ceq $point.Name) 'Mutation of receipt changed canonical data'
    $save.Invoke($small,$null)
    $snapshot = $ctor.Invoke(@($path.ToString(),9))
    Assert-Map (($area.GetValue($snapshot) -join ',') -eq '128,1') 'Padding persisted'
    $diskPin = $edit.Invoke($snapshot,@($point))
    Assert-Map ($diskPin.Revision -eq 1 -and $diskPin.Name -ceq $point.Name) 'Pin did not survive disk round trip'

    # Exercise schema checks using the standard file checksum on test fixtures.
    $original = [IO.File]::ReadAllBytes($path)
    $checksum = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($case in 'checksum','magic','count','area','shortPin','zeroRevision','oversize','utf8','trailing','duplicate') {
            $data = $original.Clone()
            switch ($case) {
                'checksum' { $data[0] = $data[0] -bxor 1 }
                'magic' { $data[32] = 0 }
                'count' { $data[43] = 1 }
                'area' { $data = [byte[]]$data[0..44] }
                'shortPin' { $data = [byte[]]$data[0..60] }
                'zeroRevision' { $data[62] = 0 }
                'oversize' { $data[84] = 193 }
                'utf8' { $data[85] = 255 }
                'trailing' { $data = [byte[]]($data + 0) }
                'duplicate' { $data[40] = 2; $data = [byte[]]($data + $original[46..($original.Length-1)]) }
            }
            if ($case -ne 'checksum') { $checksum.ComputeHash($data,32,$data.Length-32).CopyTo($data,0) }
            [IO.File]::WriteAllBytes($path,$data)
            Assert-InvalidMapData { $ctor.Invoke(@($path.ToString(),9)) } $case
        }
    } finally { $checksum.Dispose() }

    [IO.File]::Delete($path)
    [IO.File]::WriteAllBytes("$path.bak",$original)
    $small = $ctor.Invoke(@($path.ToString(),9))
    $save.Invoke($small,$null)
    Assert-Map ((Test-Path $path) -and (Test-Path "$path.bak")) 'Recovery consumed the backup'

    # A busy removal journal delays persistence until a later retry.
    $journalArgs = @($root,[long]14,[long]77)
    $removal = $open.Invoke($journalArgs)
    $journalPath = Join-Path $root '14.77.removals'
    $handle = [IO.File]::Open("$journalPath.tmp",'CreateNew','Write','None')
    $remember = $journal.GetMethod('Remember',$instance)
    try { $remember.Invoke($removal,@($diskPin.Id,$diskPin,$null)) }
    finally { $handle.Dispose() }
    $persist = $journal.GetMethod('Save',$instance)
    $persist.Invoke($removal,$null)
    Assert-Map (!(Test-Path $journalPath)) 'Journal backoff bypassed'
    $journal.GetField('retryAfter',$instance).SetValue($removal,[datetime]::MinValue)
    $persist.Invoke($removal,$null)
    [IO.File]::AppendAllText($journalPath,"broken entries here")
    $handle = [IO.File]::Open($journalPath,'Open','Read','None')
    try {
        $unreadable = $open.Invoke($journalArgs)
        Assert-Map (!$retryPin.Invoke($unreadable,@($diskPin))) 'Locked journal allowed a removal'
    } finally { $handle.Dispose() }
    $reopened = $open.Invoke($journalArgs)
    Assert-Map ($retryPin.Invoke($reopened,@($diskPin))) 'Journal retry lost pending removal'
    $finish = $journal.GetMethod('FinishSnapshot',$instance)
    $finish.Invoke($reopened,(,[string[]]@($diskPin.Id)))
    $finish.Invoke($reopened,(,[string[]]@()))
    Assert-Map ($retryPin.Invoke($reopened,@($diskPin))) 'Second snapshot pruned a valid removal'
} finally {
    foreach ($name in 'tiny.map','tiny.map.bak','14.77.removals','14.77.removals.tmp') {
        [IO.File]::Delete((Join-Path $root $name))
    }
    [IO.Directory]::Delete($root)
}
'Verified malformed map packets, UTF8 limits, map format recovery, and removal-journal retries.'

# Simulate a delayed create acknowledgement after a second click. An older
# echo must not overwrite the newly checked local marker.
$entries.Clear()
$journalField.SetValue($null,$null)
$find = $pins.GetMethod('FindEntry',$flags)
$clientEntry = $find.Invoke($null,@($point))
$marker = [Runtime.Serialization.FormatterServices]::GetUninitializedObject([Minimap+PinData])
$marker.m_type = $point.Type
$marker.m_pos = $point.Position
$marker.m_name = $point.Name
$marker.m_checked = $false
$marker.m_save = $true
$entryType.GetField('Local',$instance).SetValue($clientEntry,$marker)
$pendingField.SetValue($clientEntry,$point)
$reconcile = $pins.GetMethod('Reconcile',$flags)
$reconcile.Invoke($null,@($null,$clientEntry,$diskPin))
Assert-Map (!$marker.m_checked -and !$marker.m_save -and !$pendingField.GetValue($clientEntry)) 'Delayed acknowledgement discarded the next edit'
$nextPin = $pins.GetMethod('Proposal',$flags).Invoke($null,@($point.Id,$diskPin,$marker))
Assert-Map (!$nextPin.Checked -and $nextPin.Revision -eq 1) 'Follow-up proposal targeted the wrong version'
$ack = $pins.GetMethod('Acknowledged',$flags)
foreach ($property in 'Checked','Name','Revision','Type','Position') {
    $different = $copyPin.Invoke($diskPin,$null)
    switch ($property) {
        'Checked' { $different.Checked = $false }
        'Name' { $different.Name = 'Another marker' }
        'Revision' { $different.Revision++ }
        'Type' { $different.Type = 1 }
        'Position' { $different.Position = [UnityEngine.Vector3]::new(0,0,0) }
    }
    Assert-Map (!$ack.Invoke($null,@($point,$different))) "Mismatched $property treated as acknowledgement"
}
$entryType.GetField('Local',$instance).SetValue($clientEntry,$null)
$deleted = $copyPin.Invoke($diskPin,$null)
$deleted.Deleted = $true
$deleted.Revision++
$reconcile.Invoke($null,@($null,$clientEntry,$deleted))
Assert-Map ($null -eq $find.Invoke($null,@($deleted)) -and !$entries.ContainsKey($point.Id)) 'Tombstone recreated a retired client entry'

# Different square texture sizes cannot share exploration data. Reject odd
# widths and non-square areas before allocating the shared map.
$supported = $sync.GetMethod('Supported',$flags)
foreach ($size in 256,512,1024,2048,4096) {
    Assert-Map ($supported.Invoke($null,@(($size*$size)))) "Unsupported valid width $size"
    Assert-Map (!$supported.Invoke($null,@(($size*$size-1)))) 'Accepted incomplete map'
}
foreach ($size in -1,0,16384,66049,67108864,[int]::MaxValue) {
    Assert-Map (!$supported.Invoke($null,@($size))) "Accepted invalid pixel count $size"
}
# Queued exploration deltas are sparse, deduplicated, and reusable on the
# same block even when the last block has less than a full chunk of data.
$queue = $pendingType.GetConstructors($instance)[0].Invoke(@(9,4))
$bits = $pendingType.GetField('Bits',$instance).GetValue($queue)
$mark = $pendingType.GetMethod('Mark',$instance)
foreach ($i in 8,1,3,1,6) {
    $bits[$i] = 1
    $mark.Invoke($queue,@($i))
}
foreach ($span in @(@(8,9),@(1,4),@(6,7))) {
    Assert-Map ($takeBlock.Invoke($queue,$range) -and $range[0] -eq $span[0] -and $range[1] -eq $span[1]) 'Wrong exploration block or trim'
}
Assert-Map (!$takeBlock.Invoke($queue,$range)) 'Repeated changes emitted a duplicate block'
$mark.Invoke($queue,@(6))
Assert-Map ($takeBlock.Invoke($queue,$range) -and $range[0] -eq 6) 'Unable to reschedule delivered exploration'
'Verified delayed pin acknowledgements, map dimensions and sparse exploration scheduling.'
