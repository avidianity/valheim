$ErrorActionPreference='Stop'
$game=$env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
$m="$game\valheim_Data\Managed"
function Import-GameAssembly($path){[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($path))}
foreach($dll in 'netstandard','UnityEngine.SharedInternalsModule','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.UIModule','Unity.TextMeshPro','gui_framework','assembly_utils','assembly_guiutils','SoftReferenceableAssets','Splatform','assembly_valheim'){
    $null=Import-GameAssembly "$m\$dll.dll"
}
$null=Import-GameAssembly "$game\BepInEx\core\0Harmony.dll"
$mod=Import-GameAssembly "$PSScriptRoot\..\artifacts\ValheimQoL.dll"
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$wire=$mod.GetType('ValheimQoL.MapWire',$true)
$write=$wire.GetMethod('Area',$flags)
$read=$wire.GetMethod('ReadArea',$flags)
$raw=[byte[]]::new(8192)
[Random]::new(10).NextBytes($raw)
$pack=$write.Invoke($null,@(128,$raw))
$inputData=@([ZPackage]::new($pack.GetArray()),8320,0)
$out=$read.Invoke($null,$inputData)
if($inputData[2] -ne 128 -or [Convert]::ToBase64String($out) -cne [Convert]::ToBase64String($raw)){throw 'Map mismatch'}
"Map packet ok"
function Assert-Map([bool]$ok,$reason) { if (!$ok) { throw $reason } }
$bad=@([ZPackage]::new($pack.GetArray()),8319,0)
try { $null=$read.Invoke($null,$bad); throw 'Accepted overflow' } catch {
    if ($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]) {throw}
}
$storeType=$mod.GetType('ValheimQoL.MapStore',$true)
$instance=[Reflection.BindingFlags]'NonPublic,Instance'
$ctor=$storeType.GetConstructors($instance)[0]
$edit=$storeType.GetMethod('Edit',$instance)
$merge=$storeType.GetMethod('Merge',$instance)
$save=$storeType.GetMethod('Save',$instance)
$area=$storeType.GetField('Area',$instance)
$pinType=$mod.GetType('ValheimQoL.SharedPin',$true)
$dir=Join-Path $env:TEMP ('qol-map-'+[guid]::NewGuid().ToString('N'))
$file=Join-Path $dir 'test.map'
$create=@($file.ToString(),4194304)
$store=$ctor.Invoke($create)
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
$first=$edit.Invoke($store,@($reply))
Assert-Map ($first.Revision -eq 1) 'create'
$tryEdit=$storeType.GetMethod('TryEdit',$instance)
$reply.Id=[guid]::NewGuid().ToString('N')
$attempt=[object[]]@($reply,$false)
$canonical=$tryEdit.Invoke($store,$attempt)
Assert-Map (!$attempt[1] -and $canonical.Id -eq $first.Id) 'concurrent imports duplicated pin'
$save.Invoke($store,$null)
$mismatch=$false
try { $null=$ctor.Invoke(@($file.ToString(),1048576)) }
catch { $mismatch=$_.Exception.GetBaseException() -is [ArgumentException] }
Assert-Map $mismatch 'wrong resolution treated as corrupt data'
$first.Name='Forest camp'
$first.Checked=$true
$latest=$edit.Invoke($store,@($first))
$first.Deleted=$true
$attempt=[object[]]@($first,$true)
$conflict=$tryEdit.Invoke($store,$attempt)
Assert-Map (!$attempt[1]) 'stale edit acknowledged'
Assert-Map ($conflict.Revision -eq 2 -and $conflict.Checked -and !$conflict.Deleted) 'stale delete won'
$save.Invoke($store,$null)
$store=$ctor.Invoke($create)
Assert-Map ($area.GetValue($store)[0] -eq 3) 'exploration union lost'
Assert-Map ($edit.Invoke($store,@($pin)).Name -eq 'Forest camp') 'rejoin lost rename'
$latest.Deleted=$true
$removed=$edit.Invoke($store,@($latest))
$save.Invoke($store,$null)
$store=$ctor.Invoke($create)
Assert-Map ($edit.Invoke($store,@($pin)).Deleted) 'resurrected deleted pin'
$pin.Name='!secret'
Assert-Map ($null -eq $edit.Invoke($store,@($pin))) 'accepted private pin'
[IO.File]::WriteAllBytes($file,[byte[]](1,2))
$store=$ctor.Invoke($create)
Assert-Map ($storeType.GetProperty('Dirty',$instance).GetValue($store,$null)) 'backup recovery failed'
$save.Invoke($store,$null)
Assert-Map (Test-Path "$file.corrupt") 'missing recovery evidence'
foreach ($entry in $file,"$file.bak","$file.corrupt") { [IO.File]::Delete($entry) }
[IO.Directory]::Delete($dir)
'Passed two-peer map merge, pin transport, edits, conflicts, reconnect and backup checks.'
$eligible=$mod.GetType('ValheimQoL.MapPins',$true).GetMethod('Eligible',$flags)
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
$local.m_name='Camp'
$local.m_type=4
Assert-Map (!$eligible.Invoke($null,@($local))) 'automatic marker included'
'Passed personal pin eligibility checks.'
