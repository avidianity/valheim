# Shared game-assembly loading helpers for offline PowerShell test suites.
function Get-ValheimDir {
    $dir = $env:VALHEIM_DIR
    if (!$dir) { $dir = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
    return $dir
}

function Import-TestAssembly([string]$Path) {
    [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Path))
}

function Import-ValheimTestCore([string]$GameDir, [string[]]$ManagedNames) {
    $managed = "$GameDir\valheim_Data\Managed"
    $last = $null
    foreach ($dll in $ManagedNames) {
        $last = Import-TestAssembly "$managed\$dll.dll"
    }
    foreach ($core in 'Mono.Cecil','MonoMod.Utils','0Harmony','BepInEx') {
        $null = Import-TestAssembly "$GameDir\BepInEx\core\$core.dll"
    }
    return $last
}

function Read-RetargetedPlugin([string]$PluginPath) {
    $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($PluginPath)
    $module = $assembly.MainModule
    $scope = $module.ImportReference([Collections.Generic.Queue[int]]).Scope
    foreach ($ref in $module.GetTypeReferences()) {
        if ($ref.FullName -eq 'System.Collections.Generic.Queue`1') { $ref.Scope = $scope }
    }
    return $assembly
}
