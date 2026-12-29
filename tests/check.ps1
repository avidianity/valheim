# Validate Harmony targets using metadata only. Does not launch Unity or install the plugin.
$ErrorActionPreference = 'Stop'
$game = $env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\BepInEx\core\Mono.Cecil.dll"))
$gameTypes = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$game\valheim_Data\Managed\assembly_valheim.dll").MainModule
$plugin = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$PSScriptRoot\..\artifacts\ValheimQoL.dll").MainModule
$count = 0
$states = @{}
foreach ($method in $plugin.Types.Methods) {
    foreach ($attr in $method.CustomAttributes) {
        if ($attr.AttributeType.Name -ne 'HarmonyPatch') { continue }
        $values = $attr.ConstructorArguments
        $type = $gameTypes.GetType($values[0].Value.FullName)
        $name = $values[1].Value
        $targets = @($type.Methods | Where-Object Name -eq $name)
        if ($values.Count -gt 2) {
            $signature = $values[2].Value.Value.FullName -join ','
            $targets = @($targets | Where-Object { ($_.Parameters.ParameterType.FullName -join ',') -eq $signature })
        }
        if ($targets.Count -ne 1) { throw "Missing or ambiguous target $type.$name" }
        $target = $targets[0]
        $transpiler = $method.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'HarmonyTranspiler' }
        if ($transpiler) {
            $hooks = @($target.Body.Instructions | Where-Object {
                $_.Operand.FullName -eq 'UnityEngine.GameObject UnityEngine.Component::get_gameObject()'
            })
            if ($name -ne 'PlacePiece' -or $hooks.Count -ne 1 -or
                $hooks[0].Previous.OpCode.Name -ne 'ldarg.1') {
                throw 'Review planting prefab selection before building for this game version'
            }
            $count++
            continue
        }
        foreach ($p in $method.Parameters) {
            $key = $p.Name
            if ($key -eq '__state') {
                $id = "$($method.DeclaringType.FullName) $($target.FullName)"
                if (!$states.ContainsKey($id)) { $states[$id] = @{} }
                $side = if ($p.IsOut) { 'writer' } else { 'reader' }
                $states[$id][$side] = $p.ParameterType.FullName.TrimEnd('&')
                continue
            }
            $expected = switch -Regex ($key) {
                '^___(.+)$' { ($type.Fields | Where-Object Name -eq $Matches[1]).FieldType }
                '^__(\d+)$' { $target.Parameters[[int]$Matches[1]].ParameterType }
                '^__instance$' { $type }
                '^__result$' { $target.ReturnType }
                '^[^_]' { ($target.Parameters | Where-Object Name -eq $key).ParameterType }
            }
            if (!$expected -or $expected.FullName.TrimEnd('&') -ne $p.ParameterType.FullName.TrimEnd('&')) {
                throw "Invalid $type.$name injection $p ($expected)"
            }
        }
        $count++
    }
}
foreach ($id in $states.Keys) {
    if ($states[$id].writer -ne $states[$id].reader) { throw "Unpaired Harmony state for $id" }
}
# The plugin binds the private input filter once and processes the toggle in GetCameraPosition.
$player = $gameTypes.GetType('Player')
$filter = @($player.Methods | Where-Object {
    $_.Name -eq 'TakeInput' -and !$_.IsStatic -and !$_.Parameters.Count -and
        $_.ReturnType.FullName -eq 'System.Boolean'
})
if ($filter.Count -ne 1) { throw 'Player.TakeInput signature changed' }
$camera = $gameTypes.GetType('GameCamera').Methods | Where-Object Name -eq 'UpdateCamera'
$calls = @($camera.Body.Instructions | Where-Object { $_.Operand.Name -eq 'GetCameraPosition' })
if ($calls.Count -ne 1) { throw 'Review first-person toggle timing for this game build' }
# The close-camera visibility guard depends on Player.FixedUpdate hiding the
# local LOD group. Flag upstream changes to this call for visual regression testing.
$fixed = $player.Methods | Where-Object Name -eq 'FixedUpdate'
$hide = @($fixed.Body.Instructions | Where-Object {
    $_.Operand.FullName -eq 'System.Void Character::SetVisible(System.Boolean)' -and
        $_.Previous.OpCode.Name -eq 'ldc.i4.0'
})
if ($hide.Count -ne 1) { throw 'Review close-camera equipment visibility for this game build' }
if (!$count) { throw 'No patches discovered' }
"Verified $count Harmony targets and injected parameters."
