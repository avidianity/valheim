# Windows PowerShell, .NET Framework and the same game references as build.cmd.
[CmdletBinding()]
param([switch]$ReportOnly)
$ErrorActionPreference='Stop'
$root = Split-Path $PSScriptRoot
$target = 95
if (!$env:VALHEIM_DIR) { $env:VALHEIM_DIR = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
$report = Join-Path $root 'artifacts\coverage'
$work = Join-Path $report 'work'
$worker = "$PSScriptRoot\coverage\Worker.ps1"
$ps = "$PSHOME\powershell.exe"
if (!(Test-Path $ps)) { $ps="$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" }
foreach ($folder in 'symbols','artifacts','tests\fixtures','src','tools') {
    [void][IO.Directory]::CreateDirectory("$work\$folder")
}
Copy-Item "$PSScriptRoot\*.ps1" "$work\tests" -Force
Copy-Item "$PSScriptRoot\fixtures\*.cs" "$work\tests\fixtures" -Force
Copy-Item "$root\src\*.cs" "$work\src" -Force
Copy-Item "$root\tools\PerformanceReport.ps1" "$work\tools" -Force
function Invoke-CoverageWorker([string]$Case) {
    & $ps -NoProfile -ExecutionPolicy Bypass -File $worker $Case $work
    if ($LASTEXITCODE) { throw "Coverage failed for $Case" }
}
Push-Location $root
try {
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe" ValheimQoL.csproj /nologo /v:minimal /t:Rebuild /p:DebugSymbols=true /p:DebugType=pdbonly "/p:OutputPath=$work\symbols" "/p:IntermediateOutputPath=$work\obj\\"
    if ($LASTEXITCODE) { throw 'Coverage build failed' }
    Invoke-CoverageWorker instrument
    $lines = @{}
    foreach ($key in [IO.File]::ReadAllLines("$work\plugin.lines")) { $lines[$key]=0 }
    # Run each executable suite in a separate CLR. Metadata checks and a review
    # of an existing session log cannot execute production instructions.
    $cases = Get-ChildItem $PSScriptRoot -File -Filter '*.ps1' |
        Where-Object BaseName -notin 'session','check','coverage'
    foreach ($test in $cases) {
        $case = $test.BaseName
        $result = "$work\$case.hits"
        # A suite that exits early must never contribute hits from a prior run.
        [IO.File]::WriteAllText($result,'')
        Invoke-CoverageWorker $case
        $hits = [IO.File]::ReadAllLines($result)
        if (!$hits.Length) { throw "No results for $case" }
        foreach ($key in $hits) {
            if ($lines.ContainsKey($key)) { $lines[$key]=1 }
        }
    }
    $lcov = [Collections.Generic.List[string]]::new()
    foreach ($file in Get-ChildItem src -Recurse -Filter '*.cs') {
        $path=$file.FullName.Substring($root.Length+1).Replace('\','/')
        $numbers=@($lines.Keys | Where-Object { $_.StartsWith($path+':') } |
            ForEach-Object { [int]$_.Split(':')[-1] } | Sort-Object)
        if (!$numbers.Count) { throw "Missing coverage symbols for $path" }
        $lcov.Add("SF:$path")
        $hit=0
        foreach ($n in $numbers) {
            $v=$lines["${path}:$n"]
            $hit+=$v
            $lcov.Add("DA:$n,$v")
        }
        $lcov.Add("LF:$($numbers.Count)")
        $lcov.Add("LH:$hit")
        $lcov.Add('end_of_record')
        '{0,-32} {1,4}/{2,-4} {3,6:P1}' -f $path,$hit,$numbers.Count,($hit/$numbers.Count)
    }
    [IO.File]::WriteAllLines("$report\lcov.info",$lcov)
    $count=($lines.Values | Measure-Object -Sum).Sum
    $pct=100*$count/$lines.Count
    $cli=Get-Command codeint.exe -ErrorAction SilentlyContinue
    if (!$cli) { $cli=Get-Command "$HOME\.local\bin\codeint.exe" }
    & $cli.Source check --coverage-report artifacts/coverage/lcov.info | Out-File "$report\codeint.txt" -Encoding utf8
    if ($LASTEXITCODE) { throw "Codeint check failed. See $report\codeint.txt" }
    'Production line coverage {0:F2}% ({1}/{2}). Target {3}%. Suites {4}.' -f $pct,$count,$lines.Count,$target,$cases.Count
    if (!$ReportOnly -and $pct -lt $target) { throw "Coverage below $target%" }
} finally { Pop-Location }
