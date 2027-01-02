# Windows PowerShell, .NET Framework and the same game references as build.cmd.
[CmdletBinding()]
param([switch]$ReportOnly)
$ErrorActionPreference='Stop'

function Initialize-CoverageWorkspace([string]$Root, [string]$Work) {
    foreach ($folder in 'symbols','artifacts','tests\fixtures','src','tools') {
        [void][IO.Directory]::CreateDirectory("$Work\$folder")
    }
    Copy-Item "$PSScriptRoot\*.ps1" "$Work\tests" -Force
    Copy-Item "$PSScriptRoot\fixtures\*.cs" "$Work\tests\fixtures" -Force
    Copy-Item "$Root\src\*.cs" "$Work\src" -Force
    Copy-Item "$Root\tools\PerformanceReport.ps1" "$Work\tools" -Force
}

function Invoke-CoverageWorker([string]$Ps, [string]$Worker, [string]$Case, [string]$Work) {
    & $Ps -NoProfile -ExecutionPolicy Bypass -File $Worker $Case $Work
    if ($LASTEXITCODE) { throw "Coverage failed for $Case" }
}

function Invoke-CoverageBuild([string]$Work) {
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe" ValheimQoL.csproj /nologo /v:minimal /t:Rebuild /p:DebugSymbols=true /p:DebugType=pdbonly "/p:OutputPath=$Work\symbols" "/p:IntermediateOutputPath=$Work\obj\\"
    if ($LASTEXITCODE) { throw 'Coverage build failed' }
}

function Invoke-CoverageSuites([string]$Ps, [string]$Worker, [string]$Work, [hashtable]$Lines, [object[]]$Cases) {
    foreach ($test in $Cases) {
        $case = $test.BaseName
        $result = "$Work\$case.hits"
        # A suite that exits early must never contribute hits from a prior run.
        [IO.File]::WriteAllText($result,'')
        Invoke-CoverageWorker $Ps $Worker $case $Work
        $hits = [IO.File]::ReadAllLines($result)
        if (!$hits.Length) { throw "No results for $case" }
        foreach ($key in $hits) {
            if ($Lines.ContainsKey($key)) { $Lines[$key]=1 }
        }
    }
}

function Write-LcovReport([string]$Root, [string]$Report, [hashtable]$Lines) {
    $lcov = [Collections.Generic.List[string]]::new()
    foreach ($file in Get-ChildItem src -Recurse -Filter '*.cs') {
        $path=$file.FullName.Substring($Root.Length+1).Replace('\','/')
        $numbers=@($Lines.Keys | Where-Object { $_.StartsWith($path+':') } |
            ForEach-Object { [int]$_.Split(':')[-1] } | Sort-Object)
        if (!$numbers.Count) { throw "Missing coverage symbols for $path" }
        $lcov.Add("SF:$path")
        $hit=0
        foreach ($n in $numbers) {
            $v=$Lines["${path}:$n"]
            $hit+=$v
            $lcov.Add("DA:$n,$v")
        }
        $lcov.Add("LF:$($numbers.Count)")
        $lcov.Add("LH:$hit")
        $lcov.Add('end_of_record')
        '{0,-32} {1,4}/{2,-4} {3,6:P1}' -f $path,$hit,$numbers.Count,($hit/$numbers.Count)
    }
    [IO.File]::WriteAllLines("$Report\lcov.info",$lcov)
}

function Invoke-CoverageGate([string]$Report, [hashtable]$Lines, [int]$SuiteCount, [int]$Target, [bool]$IsReportOnly) {
    $count=($Lines.Values | Measure-Object -Sum).Sum
    $pct=100*$count/$Lines.Count
    $cli="$HOME\.local\bin\codeint.exe"
    if (!(Test-Path -LiteralPath $cli)) { $cli=(Get-Command codeint.exe).Source }
    & $cli check --coverage-report artifacts/coverage/lcov.info | Out-File "$Report\codeint.txt" -Encoding utf8
    if ($LASTEXITCODE) { throw "Codeint check failed. See $Report\codeint.txt" }
    'Production line coverage {0:F2}% ({1}/{2}). Target {3}%. Suites {4}.' -f $pct,$count,$Lines.Count,$Target,$SuiteCount
    if (!$IsReportOnly -and $pct -lt $Target) { throw "Coverage below $Target%" }
}

$root = Split-Path $PSScriptRoot
$target = 95
if (!$env:VALHEIM_DIR) { $env:VALHEIM_DIR = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
$report = Join-Path $root 'artifacts\coverage'
$work = Join-Path $report 'work'
$worker = "$PSScriptRoot\coverage\Worker.ps1"
$ps = "$PSHOME\powershell.exe"
if (!(Test-Path $ps)) { $ps="$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" }
Initialize-CoverageWorkspace $root $work
Push-Location $root
try {
    Invoke-CoverageBuild $work
    Invoke-CoverageWorker $ps $worker instrument $work
    $lines = @{}
    foreach ($key in [IO.File]::ReadAllLines("$work\plugin.lines")) { $lines[$key]=0 }
    # Run each executable suite in a separate CLR. Metadata checks, helpers,
    # and a review of an existing session log cannot execute production instructions.
    $cases = @(Get-ChildItem $PSScriptRoot -File -Filter '*.ps1' |
        Where-Object BaseName -notin 'session','check','coverage','loader')
    Invoke-CoverageSuites $ps $worker $work $lines $cases
    Write-LcovReport $root $report $lines
    Invoke-CoverageGate $report $lines $cases.Count $target ([bool]$ReportOnly)
} finally { Pop-Location }
