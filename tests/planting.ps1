# Exercise overlapping scene lifetimes without launching Unity.
param([string]$PluginPath = "$PSScriptRoot\..\artifacts\ValheimQoL.dll")
$ErrorActionPreference='Stop'
. "$PSScriptRoot\loader.ps1"

function New-Placeholder([type]$type) {
    [Runtime.Serialization.FormatterServices]::GetUninitializedObject($type)
}

function Test-PlantingSpawnHook([string]$Path) {
    $module=[Mono.Cecil.AssemblyDefinition]::ReadAssembly($Path).MainModule
    $methods=$module.GetType('ValheimQoL.Planting').Methods
    $spawn=$methods | Where-Object Name -eq 'BeforeSpawn'
    $hook=$spawn.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'HarmonyPatch' }
    if ($hook.ConstructorArguments[0].Value.FullName -ne 'Game' -or
        $hook.ConstructorArguments[1].Value -ne 'SpawnPlayer' -or
        $spawn.CustomAttributes.AttributeType.Name -notcontains 'HarmonyPrefix' -or
        $spawn.Body.Instructions.Operand.Name -notcontains 'get_PlantingAllowed' -or
        $spawn.Body.Instructions.Operand.Name -notcontains 'Register' -or
        ($methods | Where-Object Name -eq 'BeginScene').Body.Instructions.Operand.Name -contains 'Register') {
        throw 'Planting must wait for compatibility before the local player is instantiated'
    }
}

function Test-PlantingSceneCleanup($owner, $table, $destroy, $register, $originals, $current, $pieces, $vanilla, $custom) {
    $old=New-Placeholder ([ZNetScene])
    $pieces.m_pieces.Add($vanilla)
    $pieces.m_pieces.Add($custom)
    $originals.Add($custom,$vanilla)
    $owner.SetValue($null,$current)
    $table.SetValue($null,$pieces)
    $register.Invoke($null,@($current,$true))
    if ($pieces.m_pieces.Count -ne 2 -or $originals.Count -ne 1) { throw 'Compatible respawn changed recipes' }
    $destroy.Invoke($null,@($old))
    if (![object]::ReferenceEquals($table.GetValue($null),$pieces) -or
        ![object]::ReferenceEquals($owner.GetValue($null),$current)) { throw 'Old scene cleared current recipes' }
    $destroy.Invoke($null,@($current))
    if ($pieces.m_pieces.Count -ne 1 -or ![object]::ReferenceEquals($pieces.m_pieces[0],$vanilla) -or
        $null -ne $table.GetValue($null) -or $null -ne $owner.GetValue($null)) { throw 'Incorrect cleanup on current scene destruction' }
}

function Test-PlantingIncompatibleSpawn($owner, $table, $register, $originals, $current, $pieces, $vanilla, $custom) {
    $register.Invoke($null,@($current,$false))
    $owner.SetValue($null,$current)
    $table.SetValue($null,$pieces)
    $pieces.m_pieces.Add($custom)
    $originals.Add($custom,$vanilla)
    $register.Invoke($null,@($current,$false))
    if ($pieces.m_pieces.Count -ne 1 -or ![object]::ReferenceEquals($pieces.m_pieces[0],$vanilla) -or
        $originals.Count -or $null -ne $owner.GetValue($null)) { throw 'Incompatible spawn retained custom recipes' }
}

$game=Get-ValheimDir
$null=Import-ValheimTestCore $game @('netstandard','UnityEngine.SharedInternalsModule','UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.PhysicsModule','assembly_utils','assembly_guiutils','SoftReferenceableAssets','Splatform','assembly_valheim')
$planting=(Import-TestAssembly $PluginPath).GetType('ValheimQoL.Planting',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$owner=$planting.GetField('owner',$flags)
$table=$planting.GetField('table',$flags)
$destroy=$planting.GetMethod('ClearScene',$flags)
$register=$planting.GetMethod('Register',$flags)
# Unity's native object hashing and equality are unavailable outside the game.
Add-Type @'
public class PlantingIdentity<T> : System.Collections.Generic.IEqualityComparer<T> {
    public bool Equals(T x,T y) { return object.ReferenceEquals(x,y); }
    public int GetHashCode(T x) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(x); }
}
'@
$field=$planting.GetField('Originals',$flags)
$comparer=[PlantingIdentity[UnityEngine.GameObject]]::new()
$originals=[Activator]::CreateInstance($field.FieldType,@($comparer))
$field.SetValue($null,$originals)
Test-PlantingSpawnHook $PluginPath
$current=New-Placeholder ([ZNetScene])
$pieces=New-Placeholder ([PieceTable])
$pieces.m_pieces=[Collections.Generic.List[UnityEngine.GameObject]]::new()
$vanilla=New-Placeholder ([UnityEngine.GameObject])
$custom=New-Placeholder ([UnityEngine.GameObject])
Test-PlantingSceneCleanup $owner $table $destroy $register $originals $current $pieces $vanilla $custom
Test-PlantingIncompatibleSpawn $owner $table $register $originals $current $pieces $vanilla $custom
'Verified planting compatibility gate, respawn, scene ownership and vanilla recipe preservation.'
