# Run production game hooks against a deterministic, isolated world.
$ErrorActionPreference='Stop'
$game=$env:VALHEIM_DIR
if (!$game) { $game="${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
$core="$game\BepInEx\core"
foreach ($dll in 'Mono.Cecil','MonoMod.Utils','0Harmony') {
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$core\$dll.dll"))
}
$files=@('Plugin','Network','ActionMovement','BlockCancel','BowAim','CartMap','CartIcon','CartHandling','BoatPhysics','MachineFill','QuickDeposit','FuelFromChests','Planting','MushroomPatch',
    'SlotSnapshot','Slots','GraveRecovery','InventoryDiagnostics','SlotStorage','SlotUI','DiagRecord','Performance' |
    ForEach-Object { (Resolve-Path "$PSScriptRoot\..\src\$_.cs").Path })
$files+=@(Get-ChildItem "$PSScriptRoot\fixtures\*.cs" | ForEach-Object FullName)
$refs=@("/reference:$core\0Harmony.dll",'/nowarn:0649')
if (Test-Path Function:\Import-CoveredFixture) {
    Import-CoveredFixture -Files $files -References $refs
} else {
    $out=Join-Path $env:TEMP ("WorldTests-"+[guid]::NewGuid().ToString('N')+'.dll')
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library "/out:$out" @refs @files
    if ($LASTEXITCODE) {throw 'World tests did not compile'}
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes($out))
    Remove-Item -LiteralPath $out
}
[ValheimQoL.WorldTests]::Run()
