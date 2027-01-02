param([string]$PluginPath="$PSScriptRoot\..\artifacts\ValheimQoL.dll")
$ErrorActionPreference='Stop'
. "$PSScriptRoot\loader.ps1"

function Test-LegacyCartographyClicks([string]$ManagedDir) {
    # Both input paths must select a visible pin before clearing ownership.
    $gameAssembly=[Mono.Cecil.AssemblyDefinition]::ReadAssembly("$ManagedDir\assembly_valheim.dll")
    try {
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
    } finally { $gameAssembly.Dispose() }
}

function Import-PatchedMapPinsPlugin([string]$Path) {
    # Substitute the Unity network check in memory. Exercise the actual patch bodies.
    $assembly=Read-RetargetedPlugin $Path
    $module=$assembly.MainModule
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
    try {
        $assembly.Write($stream)
        return [Reflection.Assembly]::Load($stream.ToArray())
    } finally {
        $assembly.Dispose()
        $stream.Dispose()
    }
}

function New-TestPin([long]$owner) {
    $pin=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([Minimap+PinData])
    $pin.m_name='Camp'
    $pin.m_save=$true
    $pin.m_type=0
    $pin.m_ownerID=$owner
    return $pin
}

function Test-SoloAndLegacyClaims($gateField, $select, $eligible) {
    $solo=New-TestPin 25
    $gateField.SetValue($null,$false)
    [void]$select.Invoke($null,@($true,$solo))
    $solo.m_ownerID=0
    if (!$eligible.Invoke($null,@($solo))) { throw 'Solo click changed' }
    $gateField.SetValue($null,$true)
    $legacy=New-TestPin 9000000001
    $personal=New-TestPin 0
    [void]$select.Invoke($null,@($true,$legacy))
    $legacy.m_ownerID=0
    [void]$select.Invoke($null,@($true,$legacy))
    $legacy.m_checked=$true
    if ($eligible.Invoke($null,@($legacy))) { throw 'Claimed legacy marker eligible' }
    if (!$eligible.Invoke($null,@($personal))) { throw 'Identical personal marker excluded' }
    return @($legacy,$personal)
}

function Test-ProfileSaveAndReload($legacy, $personal, $select, $eligible, $save, $restore) {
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
}

$game=Get-ValheimDir
$null=Import-ValheimTestCore $game @('netstandard','UnityEngine.SharedInternalsModule','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.UIModule','Unity.TextMeshPro','gui_framework','assembly_utils','assembly_guiutils','SoftReferenceableAssets','Splatform','assembly_valheim')
Test-LegacyCartographyClicks "$game\valheim_Data\Managed"
$mod=Import-PatchedMapPinsPlugin $PluginPath
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$pins=$mod.GetType('ValheimQoL.MapPins',$true)
$gateField=$mod.GetType('ValheimQoL.Plugin').GetField('SharedMap',$flags)
$select=$pins.GetMethod('RememberImport',$flags)
$eligible=$pins.GetMethod('Eligible',$flags)
$save=$pins.GetMethod('SaveImportOwners',$flags)
$restore=$pins.GetMethod('RestoreClaims',$flags)
$pair=Test-SoloAndLegacyClaims $gateField $select $eligible
Test-ProfileSaveAndReload $pair[0] $pair[1] $select $eligible $save $restore
'Passed legacy cartography selection, profile save, simulated reload and solo checks.'
