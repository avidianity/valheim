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

function Test-AreaHeaderRejection {
    # Reject invalid headers, decompression overrun and short compressed output.
    $bytes = $write.Invoke($null,@(0,[byte[]](1,2,3,4))).GetArray()
    foreach ($case in @(@(0,-1),@(0,[int]::MaxValue),@(4,0),@(4,8193),@(4,3),@(4,5),@(8,0),@(8,8449),@(8,1))) {
        $data = $bytes.Clone()
        [BitConverter]::GetBytes([int]$case[1]).CopyTo($data,$case[0])
        Assert-InvalidMapData { $read.Invoke($null,@([ZPackage]::new($data),16384,0)) } "area header $case"
    }
}

function Test-PinValidationBoundaries($copyPin) {
    $valid = $storeType.GetMethod('Valid',$flags)
    $encode = $wire.GetMethod('Pin',$flags)
    $decode = $wire.GetMethod('ReadPin',$flags)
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
    return $point
}

function Test-TinyMapBoundaries([string]$path, $point) {
    $small = $ctor.Invoke(@($path.ToString(),9))
    [void]$save.Invoke($small,$null)
    Assert-Map (!(Test-Path -LiteralPath $path)) 'Clean save created an empty map file'
    foreach ($offset in @(-1,1,[int]::MaxValue)) {
        Assert-Map (!$merge.Invoke($small,@($offset,[byte[]](1,1)))) 'Out-of-range exploration write'
    }
    Assert-Map (!$merge.Invoke($small,@(1,[byte[]](254)))) 'Padding bits marked the map dirty'
    Assert-Map ($merge.Invoke($small,@(0,[byte[]](128,255)))) 'Final pixel was ignored'
    $accepted = $edit.Invoke($small,@($point))
    $accepted.Name = 'Changed without saving'
    Assert-Map ($edit.Invoke($small,@($point)).Name -ceq $point.Name) 'Mutation of receipt changed canonical data'
    [void]$save.Invoke($small,$null)
    $snapshot = $ctor.Invoke(@($path.ToString(),9))
    Assert-Map (($area.GetValue($snapshot) -join ',') -eq '128,1') 'Padding persisted'
    $diskPin = $edit.Invoke($snapshot,@($point))
    Assert-Map ($diskPin.Revision -eq 1 -and $diskPin.Name -ceq $point.Name) 'Pin did not survive disk round trip'
    return $diskPin
}

function Test-MapSchemaCorruption([string]$path) {
    # Exercise schema checks using the standard file checksum on test fixtures.
    $original = [IO.File]::ReadAllBytes($path)
    $mutators = [ordered]@{
        checksum = { param($d,$o) $d[0] = $d[0] -bxor 1; $d }
        magic = { param($d,$o) $d[32] = 0; $d }
        count = { param($d,$o) $d[43] = 1; $d }
        area = { param($d,$o) [byte[]]$d[0..44] }
        shortPin = { param($d,$o) [byte[]]$d[0..60] }
        zeroRevision = { param($d,$o) $d[62] = 0; $d }
        oversize = { param($d,$o) $d[84] = 193; $d }
        utf8 = { param($d,$o) $d[85] = 255; $d }
        trailing = { param($d,$o) [byte[]]($d + 0) }
        duplicate = { param($d,$o) $d[40] = 2; [byte[]]($d + $o[46..($o.Length-1)]) }
    }
    $checksum = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($case in $mutators.Keys) {
            $data = & $mutators[$case] ($original.Clone()) $original
            if ($case -ne 'checksum') { $checksum.ComputeHash($data,32,$data.Length-32).CopyTo($data,0) }
            [IO.File]::WriteAllBytes($path,$data)
            Assert-InvalidMapData { $ctor.Invoke(@($path.ToString(),9)) } $case
        }
    } finally { $checksum.Dispose() }
    [IO.File]::Delete($path)
    [IO.File]::WriteAllBytes("$path.bak",$original)
    $small = $ctor.Invoke(@($path.ToString(),9))
    [void]$save.Invoke($small,$null)
    Assert-Map ((Test-Path $path) -and (Test-Path "$path.bak")) 'Recovery consumed the backup'
}

function Write-SignedMapBinary([string]$targetPath, [IO.MemoryStream]$ms, [IO.BinaryWriter]$bw, [Security.Cryptography.SHA256]$sha) {
    $bw.Flush()
    $raw = $ms.ToArray()
    $sha.ComputeHash($raw, 32, $raw.Length - 32).CopyTo($raw, 0)
    [IO.File]::WriteAllBytes($targetPath, $raw)
}

function Write-MapBinaryHeader([IO.MemoryStream]$ms, [IO.BinaryWriter]$bw, [int]$pinCount) {
    $ms.SetLength(0)
    $bw.Write([byte[]]::new(32))
    $bw.Write([int]0x01514D56); $bw.Write([int]9); $bw.Write([int]$pinCount); $bw.Write([byte[]](0,0))
}

function Write-MapBinaryPin([IO.BinaryWriter]$bw, [byte[]]$id, [single]$x, [single]$y, [single]$z, [bool]$deleted, [string]$label) {
    $bw.Write($id); $bw.Write([int]1); $bw.Write([int]0)
    $bw.Write($x); $bw.Write($y); $bw.Write($z)
    $bw.Write($false); $bw.Write($deleted)
    $bytes = [Text.Encoding]::UTF8.GetBytes($label)
    $bw.Write([byte]$bytes.Length)
    if ($bytes.Length -gt 0) { $bw.Write($bytes) }
}

function Test-MapLabelMigration([string]$root, $ms, $bw, $sha) {
    $migPath = Join-Path $root 'migrate.map'
    Write-MapBinaryHeader $ms $bw 2
    Write-MapBinaryPin $bw ([guid]::NewGuid().ToByteArray()) 1 2 3 $true 'old'
    Write-MapBinaryPin $bw ([guid]::NewGuid().ToByteArray()) 4 5 6 $false '$legacy'
    Write-SignedMapBinary $migPath $ms $bw $sha
    $migrated = $ctor.Invoke(@($migPath.ToString(), 9))
    $migPins = @($storeType.GetProperty('Pins',$instance).GetValue($migrated))
    Assert-Map ($storeType.GetProperty('Dirty',$instance).GetValue($migrated) -and $migPins.Count -eq 1 -and $migPins[0].Name -eq '_legacy') 'MigrateName did not clean legacy pin labels'
}

function Test-MapTombstoneCompaction([string]$root, $ms, $bw, $sha) {
    $compactPath = Join-Path $root 'compact.map'
    Write-MapBinaryHeader $ms $bw 32769
    Write-MapBinaryPin $bw ([guid]::NewGuid().ToByteArray()) 1 2 3 $false 'Keep'
    $gid = [byte[]]::new(16)
    for ($i = 1; $i -le 32768; $i++) {
        [BitConverter]::GetBytes([int]$i).CopyTo($gid, 0)
        Write-MapBinaryPin $bw $gid 0 0 0 $true ''
    }
    Write-SignedMapBinary $compactPath $ms $bw $sha
    $compacted = $ctor.Invoke(@($compactPath.ToString(), 9))
    $recCount = $storeType.GetField('records',$instance).GetValue($compacted).Count
    Assert-Map ($storeType.GetProperty('Dirty',$instance).GetValue($compacted) -and $recCount -eq 1) 'CompactTombstones did not prune deleted records'
}

function Test-MapSaveBufferGrowth([string]$root, $copyPin, $point) {
    $growPath = Join-Path $root 'grow.map'
    $growing = $ctor.Invoke(@($growPath.ToString(), 9))
    $null = $edit.Invoke($growing, @($point))
    $save.Invoke($growing, $null)
    for ($i = 0; $i -lt 1500; $i++) {
        $p = $copyPin.Invoke($point, $null)
        $p.Id = [guid]::NewGuid().ToString('N')
        $p.Position = [UnityEngine.Vector3]::new($i, 0, 0)
        $null = $edit.Invoke($growing, @($p))
    }
    $save.Invoke($growing, $null)
    $reloaded = $ctor.Invoke(@($growPath.ToString(), 9))
    Assert-Map ($storeType.GetField('records',$instance).GetValue($reloaded).Count -eq 1501) 'Save buffer growth lost pins'
}

function Test-MapMigrationAndCompaction([string]$root, $copyPin, $point) {
    $ms = [IO.MemoryStream]::new()
    $bw = [IO.BinaryWriter]::new($ms, [Text.UTF8Encoding]::new($false, $true))
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        Test-MapLabelMigration $root $ms $bw $sha
        Test-MapTombstoneCompaction $root $ms $bw $sha
        Test-MapSaveBufferGrowth $root $copyPin $point
    } finally {
        $bw.Dispose(); $ms.Dispose(); $sha.Dispose()
        foreach ($extra in 'migrate.map','compact.map','grow.map','grow.map.bak') {
            [IO.File]::Delete((Join-Path $root $extra))
        }
    }
}

function Test-RemovalJournalBackoff([string]$root, $diskPin) {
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
}

function Test-DelayedPinAcknowledgements($copyPin, $point, $diskPin) {
    $entries.Clear()
    $journalField.SetValue($null,$null)
    $find = $pins.GetMethod('FindEntry',$flags)
    $clientEntry = $find.Invoke($null,@($point))
    $marker = [Runtime.Serialization.FormatterServices]::GetUninitializedObject([Minimap+PinData])
    $marker.m_type = $point.Type; $marker.m_pos = $point.Position; $marker.m_name = $point.Name
    $marker.m_checked = $false; $marker.m_save = $true
    $entryType.GetField('Local',$instance).SetValue($clientEntry,$marker)
    $pendingField.SetValue($clientEntry,$point)
    $reconcile = $pins.GetMethod('Reconcile',$flags)
    $reconcile.Invoke($null,@($null,$clientEntry,$diskPin))
    Assert-Map (!$marker.m_checked -and !$marker.m_save -and !$pendingField.GetValue($clientEntry)) 'Delayed acknowledgement discarded the next edit'
    $nextPin = $pins.GetMethod('Proposal',$flags).Invoke($null,@($point.Id,$diskPin,$marker))
    Assert-Map (!$nextPin.Checked -and $nextPin.Revision -eq 1) 'Follow-up proposal targeted the wrong version'
    $ack = $pins.GetMethod('Acknowledged',$flags)
    $diffs = @{
        Checked = { param($d) $d.Checked = $false }
        Name = { param($d) $d.Name = 'Another marker' }
        Revision = { param($d) $d.Revision++ }
        Type = { param($d) $d.Type = 1 }
        Position = { param($d) $d.Position = [UnityEngine.Vector3]::new(0,0,0) }
    }
    foreach ($property in $diffs.Keys) {
        $different = $copyPin.Invoke($diskPin,$null)
        & $diffs[$property] $different
        Assert-Map (!$ack.Invoke($null,@($point,$different))) "Mismatched $property treated as acknowledgement"
    }
    $entryType.GetField('Local',$instance).SetValue($clientEntry,$null)
    $deleted = $copyPin.Invoke($diskPin,$null)
    $deleted.Deleted = $true
    $deleted.Revision++
    $reconcile.Invoke($null,@($null,$clientEntry,$deleted))
    Assert-Map ($null -eq $find.Invoke($null,@($deleted)) -and !$entries.ContainsKey($point.Id)) 'Tombstone recreated a retired client entry'
}

function Test-MapDimensionsAndSparseQueue {
    $supported = $sync.GetMethod('Supported',$flags)
    foreach ($size in 256,512,1024,2048,4096) {
        Assert-Map ($supported.Invoke($null,@(($size*$size)))) "Unsupported valid width $size"
        Assert-Map (!$supported.Invoke($null,@(($size*$size-1)))) 'Accepted incomplete map'
    }
    foreach ($size in -1,0,16384,66049,67108864,[int]::MaxValue) {
        Assert-Map (!$supported.Invoke($null,@($size))) "Accepted invalid pixel count $size"
    }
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
}

$copyPin = $pinType.GetMethod('Copy',$instance)
Test-AreaHeaderRejection
$point = Test-PinValidationBoundaries $copyPin
$root = [IO.Directory]::CreateDirectory((Join-Path $env:TEMP ('valheim-map-test-'+[guid]::NewGuid().ToString('N')))).FullName
$diskPin = $null
try {
    $path = Join-Path $root 'tiny.map'
    $diskPin = Test-TinyMapBoundaries $path $point
    Test-MapSchemaCorruption $path
    Test-MapMigrationAndCompaction $root $copyPin $point
    Test-RemovalJournalBackoff $root $diskPin
} finally {
    foreach ($name in 'tiny.map','tiny.map.bak','14.77.removals','14.77.removals.tmp') {
        [IO.File]::Delete((Join-Path $root $name))
    }
    [IO.Directory]::Delete($root)
}
'Verified malformed map packets, UTF8 limits, map format recovery, and removal-journal retries.'
Test-DelayedPinAcknowledgements $copyPin $point $diskPin
Test-MapDimensionsAndSparseQueue
'Verified delayed pin acknowledgements, map dimensions and sparse exploration scheduling.'
