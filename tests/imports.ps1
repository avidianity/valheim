param([string]$PluginPath="$PSScriptRoot\..\artifacts\ValheimQoL.dll")
$ErrorActionPreference='Stop'
$game=$env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
$m="$game\valheim_Data\Managed"
function Import-GameAssembly($path){[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($path))}
foreach($dll in 'netstandard','UnityEngine.SharedInternalsModule','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.UIModule','Unity.TextMeshPro','gui_framework','assembly_utils','assembly_guiutils','SoftReferenceableAssets','Splatform','assembly_valheim'){
    $null=Import-GameAssembly "$m\$dll.dll"
}
$null=Import-GameAssembly "$game\BepInEx\core\MonoMod.Utils.dll"
$null=Import-GameAssembly "$game\BepInEx\core\0Harmony.dll"
$null=Import-GameAssembly "$game\BepInEx\core\BepInEx.dll"
$null=Import-GameAssembly "$game\BepInEx\core\Mono.Cecil.dll"
# Both input paths must select a visible pin before clearing ownership.
$gameAssembly=[Mono.Cecil.AssemblyDefinition]::ReadAssembly("$m\assembly_valheim.dll")
$methods=$gameAssembly.MainModule.GetType('Minimap').Methods
foreach ($name in 'OnMapLeftClick','UpdateMap') {
    $instructions=($methods | Where-Object Name -eq $name).Body.Instructions
    $writes=@($instructions | Where-Object { $_.OpCode.Name -eq 'stfld' -and $_.Operand.Name -eq 'm_ownerID' })
    $hits=@($instructions | Where-Object {
        $_.Operand.Name -eq 'GetClosestPin' -and $_.Previous.OpCode.Name -eq 'ldc.i4.1' -and
        $_.Offset -lt $writes[0].Offset
    })
    if ($writes.Count -ne 1 -or !$hits.Count) { throw "Review legacy cartography click in $name" }
}
$gameAssembly.Dispose()

# Unity Mono and Windows .NET Framework put Queue<T> in different assemblies.
$assembly=[Mono.Cecil.AssemblyDefinition]::ReadAssembly($PluginPath)
$module=$assembly.MainModule
$scope=$module.ImportReference([Collections.Generic.Queue[int]]).Scope
foreach($ref in $module.GetTypeReferences()){
    if($ref.FullName -eq 'System.Collections.Generic.Queue`1'){$ref.Scope=$scope}
}
# Substitute the Unity network check in memory. Exercise the actual patch bodies.
$plugin=$module.GetType('ValheimQoL.Plugin')
$initializer=$plugin.Methods | Where-Object Name -eq '.cctor'
if ($initializer) { $null=$plugin.Methods.Remove($initializer) }
$type=$module.GetType('ValheimQoL.MapPins')
$gate=($type.Methods | Where-Object Name -eq 'get_ProtectPrivatePins').Body
$gate.Instructions.Clear()
$il=$gate.GetILProcessor()
$il.Emit([Mono.Cecil.Cil.OpCodes]::Ldsfld,($module.GetType('ValheimQoL.Plugin').Fields | Where-Object Name -eq 'SharedMap'))
$il.Emit([Mono.Cecil.Cil.OpCodes]::Ret)
$stream=[IO.MemoryStream]::new()
$assembly.Write($stream)
$mod=[Reflection.Assembly]::Load($stream.ToArray())
$assembly.Dispose()
$stream.Dispose()
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$pins=$mod.GetType('ValheimQoL.MapPins',$true)
$gateField=$mod.GetType('ValheimQoL.Plugin').GetField('SharedMap',$flags)
$select=$pins.GetMethod('RememberImport',$flags)
$eligible=$pins.GetMethod('Eligible',$flags)
$save=$pins.GetMethod('SaveImportOwners',$flags)
$restore=$pins.GetMethod('RestoreClaims',$flags)
function New-TestPin([long]$owner) {
    $pin=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([Minimap+PinData])
    $pin.m_name='Camp'
    $pin.m_save=$true
    $pin.m_type=0
    $pin.m_ownerID=$owner
    return $pin
}
$solo=New-TestPin 25
$gateField.SetValue($null,$false)
$select.Invoke($null,@($true,$solo))
$solo.m_ownerID=0
if (!$eligible.Invoke($null,@($solo))) { throw 'Solo click changed' }
$gateField.SetValue($null,$true)
$legacy=New-TestPin 9000000001
$personal=New-TestPin 0
$select.Invoke($null,@($true,$legacy))
$legacy.m_ownerID=0
$select.Invoke($null,@($true,$legacy))
$legacy.m_checked=$true
if ($eligible.Invoke($null,@($legacy))) { throw 'Claimed legacy marker eligible' }
if (!$eligible.Invoke($null,@($personal))) { throw 'Identical personal marker excluded' }
$list=[Collections.Generic.List[Minimap+PinData]]::new()
$list.Add($legacy)
$list.Add($personal)
$argsForSave=@($list,$null)
$save.Invoke($null,$argsForSave)
try {
    if ($legacy.m_ownerID -ne 9000000001 -or $personal.m_ownerID) { throw 'Wrong owner during profile save' }
    $loaded=New-TestPin $legacy.m_ownerID
} finally { $restore.Invoke($null,@(,$argsForSave[1])) }
if ($legacy.m_ownerID -or !$legacy.m_checked) { throw 'Save changed live claim' }
if ($eligible.Invoke($null,@($loaded))) { throw 'Reload lost legacy owner' }
$select.Invoke($null,@($true,$loaded))
$loaded.m_ownerID=0
if ($eligible.Invoke($null,@($loaded))) { throw 'Reloaded marker eligible after click' }
'Passed legacy cartography selection, profile save, simulated reload and solo checks.'
