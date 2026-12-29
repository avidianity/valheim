# Exercise overlapping scene lifetimes without launching Unity.
param([string]$PluginPath = "$PSScriptRoot\..\artifacts\ValheimQoL.dll")
$ErrorActionPreference='Stop'
$game=$env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
$m="$game\valheim_Data\Managed"
function Import-TestAssembly($path) {
    [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($path))
}
foreach($dll in 'netstandard','UnityEngine.SharedInternalsModule','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.PhysicsModule','assembly_utils','assembly_guiutils','SoftReferenceableAssets','Splatform','assembly_valheim'){
    $a=Import-TestAssembly "$m\$dll.dll"
}
$null=Import-TestAssembly "$game\BepInEx\core\Mono.Cecil.dll"
$null=Import-TestAssembly "$game\BepInEx\core\MonoMod.Utils.dll"
$null=Import-TestAssembly "$game\BepInEx\core\0Harmony.dll"
$null=Import-TestAssembly "$game\BepInEx\core\BepInEx.dll"
$planting=(Import-TestAssembly $PluginPath).GetType('ValheimQoL.Planting',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$owner=$planting.GetField('owner',$flags)
$table=$planting.GetField('table',$flags)
$destroy=$planting.GetMethod('ClearScene',$flags)
function New-Placeholder([type]$type) {
    [Runtime.Serialization.FormatterServices]::GetUninitializedObject($type)
}
$old=New-Placeholder ([ZNetScene])
$current=New-Placeholder ([ZNetScene])
$pieces=New-Placeholder ([PieceTable])
$pieces.m_pieces=[Collections.Generic.List[UnityEngine.GameObject]]::new()
$vanilla=New-Placeholder ([UnityEngine.GameObject])
$pieces.m_pieces.Add($vanilla)
$owner.SetValue($null,$current)
$table.SetValue($null,$pieces)
$destroy.Invoke($null,@($old))
if (![object]::ReferenceEquals($table.GetValue($null),$pieces) -or
    ![object]::ReferenceEquals($owner.GetValue($null),$current)) { throw 'Old scene cleared current recipes' }
$destroy.Invoke($null,@($current))
if ($pieces.m_pieces.Count -ne 1 -or ![object]::ReferenceEquals($pieces.m_pieces[0],$vanilla) -or
    $null -ne $table.GetValue($null) -or $null -ne $owner.GetValue($null)) { throw 'Incorrect cleanup on current scene destruction' }
'Verified planting scene ownership and vanilla recipe preservation.'
