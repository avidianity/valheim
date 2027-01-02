param([string]$Case, [string]$Directory)
$ErrorActionPreference='Stop'
$index = "$Directory\plugin.lines"
function Import-CoverageTools {
    $core = "$env:VALHEIM_DIR\BepInEx\core"
    $refs = [Collections.Generic.List[string]]::new()
    $refs.Add('System.Core.dll')
    $refs.Add('System.dll')
    foreach ($name in 'Mono.Cecil','Mono.Cecil.Pdb','Mono.Cecil.Rocks') {
        $refs.Add("$core\$name.dll")
        [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$core\$name.dll"))
    }
    Add-Type -Path "$PSScriptRoot\Instrument.cs" -ReferencedAssemblies ([string[]]$refs)
}

if ($Case -eq 'instrument') {
    Import-CoverageTools
    [Instrument]::Build("$Directory\symbols\ValheimQoL.dll","$Directory\artifacts\ValheimQoL.dll",$index)
    return
}

# Suites compiling production sources alongside test doubles use their own
# PDBs to map executed statements back to the original source files.
function Import-CoveredFixture([string]$Source,[string[]]$Files,[string[]]$References) {
    Import-CoverageTools
    $path = "$Directory\$Case"
    if ($Source) {
        [IO.File]::WriteAllText("$path.cs",$Source,[Text.Encoding]::UTF8)
        $Files=@("$path.cs")
    }
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library /optimize+ /debug:pdbonly "/out:$path.dll" @References @Files
    if ($LASTEXITCODE) { throw "Failed to compile $Case" }
    [Instrument]::Build("$path.dll","$path.probes.dll","$path.lines")
    $global:FixtureLineIndex="$path.lines"
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$path.probes.dll"))
}

& "$Directory\tests\$Case.ps1"
if ($global:FixtureLineIndex) { $index=$global:FixtureLineIndex }
$keys = [IO.File]::ReadAllLines($index)
$covered = [Collections.Generic.HashSet[string]]::new()
foreach ($assembly in [AppDomain]::CurrentDomain.GetAssemblies()) {
    $probe = $assembly.GetType('Tests.LineProbe',$false)
    if (!$probe) {continue}
    $hits = $probe.GetField('Hits').GetValue($null)
    if ($hits.Length -ne $keys.Length) { throw 'Probe index mismatch' }
    for ($i=0; $i -lt $hits.Length; $i++) {
        if ($hits[$i]) { [void]$covered.Add($keys[$i]) }
    }
}
if ($covered.Count -eq 0) { throw "No executed plugin lines found for $Case" }
[IO.File]::WriteAllLines("$Directory\$Case.hits",[string[]]$covered)
