# Shared game-assembly loading helpers for offline PowerShell test suites.
function Get-ValheimDir {
    $dir = $env:VALHEIM_DIR
    if (!$dir) { $dir = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
    return $dir
}

function Import-TestAssembly([string]$Path) {
    [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Path))
}

# Compiles production files together with a suite's doubles and loads the result.
function Import-SourceFixture([string]$Name, [string]$Doubles, [string[]]$Sources, [string[]]$References) {
    $temp = Join-Path $env:TEMP ("$Name-" + [guid]::NewGuid().ToString('N'))
    $files = @($Sources | ForEach-Object { (Resolve-Path "$PSScriptRoot\..\src\$_.cs").Path }) + "$temp.cs"
    try {
        [IO.File]::WriteAllText("$temp.cs", $Doubles)
        if (Test-Path Function:\Import-CoveredFixture) {
            Import-CoveredFixture -Files $files -References $References
            return
        }
        & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library "/out:$temp.dll" @References @files
        if ($LASTEXITCODE) { throw "$Name tests did not compile" }
        $null = Import-TestAssembly "$temp.dll"
    } finally {
        foreach ($file in "$temp.cs","$temp.dll") { if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file } }
    }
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
