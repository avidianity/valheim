# Validate Harmony targets using metadata only. Does not launch Unity or install the plugin.
$ErrorActionPreference = 'Stop'
$game = $env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$game\BepInEx\core\Mono.Cecil.dll"))
$gameTypes = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$game\valheim_Data\Managed\assembly_valheim.dll").MainModule
$plugin = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$PSScriptRoot\..\artifacts\ValheimQoL.dll").MainModule
$count = 0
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
        foreach ($p in $method.Parameters) {
            $key = $p.Name
            if ($key -eq '__state') { continue }
            $expected = switch -Regex ($key) {
                '^___(.+)$' { ($type.Fields | Where-Object Name -eq $Matches[1]).FieldType }
                '^__(\d+)$' { $target.Parameters[[int]$Matches[1]].ParameterType }
                '^__instance$' { $type }
                '^__result$' { $target.ReturnType }
                '^[^_]' { ($target.Parameters | Where-Object Name -eq $key).ParameterType }
            }
            if ($expected.FullName -ne $p.ParameterType.FullName.TrimEnd('&')) {
                throw "Invalid $type.$name injection $p ($expected)"
            }
        }
        $count++
    }
}
if (!$count) { throw 'No patches discovered' }
"Verified $count Harmony targets and injected parameters."
