# Offline angle and eligibility checks against the compiled plugin.
. "$PSScriptRoot\inventory.ps1"
$null = Import-TestAssembly "$m\UnityEngine.SharedInternalsModule.dll"
$aim = $mod.GetType('ValheimQoL.MeleeAim',$true)
$tilt = $aim.GetMethod('Tilt',$flags)
$pitch = $aim.GetMethod('TargetPitch',$flags)
$supported = $aim.GetMethod('Supported',$flags)
$forward = [UnityEngine.Vector3]::new(0,0,1)
foreach ($angle in -89,-60,-35,-5,0,5,35,60,89) {
    $y = [single][Math]::Sin($angle * [Math]::PI / 180)
    $expected = [Math]::Max(-0.8660254,[Math]::Min(0.8660254,$y))
    foreach ($yaw in 0,45,90,180,265) {
        $a = $yaw * [Math]::PI / 180
        $v = [UnityEngine.Vector3]::new([Math]::Sin($a),0,[Math]::Cos($a))
        $d = $tilt.Invoke($null,@($v,$y))
        if ([Math]::Abs($d.y-$expected) -gt 0.00001 -or [Math]::Abs($d.sqrMagnitude-1) -gt 0.00001 -or
            [Math]::Abs($d.x*$v.z-$d.z*$v.x) -gt 0.00001 -or $d.x*$v.x+$d.z*$v.z -le 0) {
            throw "Swing changed length, yaw or pitch at $angle / $yaw"
        }
    }
}
foreach ($row in @(@(0.75,1,0.6),@(-0.75,1,-0.6),@(0,1,0),@(1,-1,-0.2),@(2,9,-0.2),@(0,0,-0.2))) {
    $delta = [UnityEngine.Vector3]::new(0,$row[0],$row[1])
    $value = $pitch.Invoke($null,@($delta,$forward,[single]2,[single]-0.2))
    if ([Math]::Abs($value-$row[2]) -gt 0.00001) {throw "Bad crosshair pitch for $row"}
}
foreach ($kind in [Enum]::GetValues([Attack+AttackType])) {
    foreach ($skill in [Enum]::GetValues([Skills+SkillType])) {
        $expected = $kind.ToString() -in 'Horizontal','Vertical' -and
            $skill.ToString() -in 'Swords','Knives','Clubs','Polearms','Spears','Axes','Unarmed'
        if ($supported.Invoke($null,@($kind,$skill,$false,$false)) -ne $expected -or
            $supported.Invoke($null,@($kind,$skill,$true,$false)) -or
            $supported.Invoke($null,@($kind,$skill,$false,$true))) {throw "Unexpected eligibility $kind / $skill"}
    }
}
'Passed uphill, downhill, pitch limits, facing, length, crosshair and weapon eligibility checks.'
