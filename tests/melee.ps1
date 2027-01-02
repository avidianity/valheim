# Offline angle and eligibility checks against the compiled plugin.
. "$PSScriptRoot\inventory.ps1"

function Test-MeleeTilt($tilt) {
    foreach ($angle in -90,-89,-76,-75,-70,-60,-35,-5,0,5,35,60,70,75,76,89,90) {
        $y = [single][Math]::Sin($angle * [Math]::PI / 180)
        $expected = [Math]::Sin([Math]::Max(-75,[Math]::Min(75,$angle)) * [Math]::PI / 180)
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
}

function Test-MeleeCrosshairPitch($consider, $forward) {
    foreach ($row in @(@(0.75,1,0.6),@(-0.75,1,-0.6),@(0,1,0),@(1,-1,-0.2),@(2,9,-0.2),@(0,0,-0.2),
                       @(1,2,-0.2),@(0,2,0))) {
        $delta = [UnityEngine.Vector3]::new(0,$row[0],$row[1])
        $sample = [object[]]@($delta,$forward,[single]2,[single]4,[single]::PositiveInfinity,[single]-0.2)
        $consider.Invoke($null,$sample)
        $value = $sample[5]
        if ([Math]::Abs($value-$row[2]) -gt 0.00001) {throw "Bad crosshair pitch for $row"}
    }
}

function Test-MeleeHitOrder($consider, $forward) {
    # A wall behind the player must not displace a valid point, in either order.
    $points = @(@(-0.75,1,6),@(0.75,1,5),@(0,-1,3),@(1,2,2))
    foreach ($order in @(@(0,1,2,3),@(3,2,1,0),@(2,0,3,1))) {
        $distance = [single]::PositiveInfinity
        $value = [single]0
        foreach ($index in $order) {
            $p = $points[$index]
            $delta = [UnityEngine.Vector3]::new(0,$p[0],$p[1])
            $sample = [object[]]@($delta,$forward,[single]2,[single]$p[2],$distance,$value)
            $consider.Invoke($null,$sample)
            $distance = $sample[4]
            $value = $sample[5]
        }
        if ($distance -ne 5 -or [Math]::Abs($value-0.6) -gt 0.00001) {throw 'Hit order changed pitch'}
    }
}

function Test-MeleeWeaponEligibility($supported) {
    foreach ($kind in [Enum]::GetValues([Attack+AttackType])) {
        foreach ($skill in [Enum]::GetValues([Skills+SkillType])) {
            $expected = $kind.ToString() -in 'Horizontal','Vertical' -and
                $skill.ToString() -in 'Swords','Knives','Clubs','Polearms','Spears','Axes','Unarmed'
            if ($supported.Invoke($null,@($kind,$skill,$false,$false)) -ne $expected -or
                $supported.Invoke($null,@($kind,$skill,$true,$false)) -or
                $supported.Invoke($null,@($kind,$skill,$false,$true))) {throw "Unexpected eligibility $kind / $skill"}
        }
    }
}

$null = Import-TestAssembly "$m\UnityEngine.SharedInternalsModule.dll"
$aim = $mod.GetType('ValheimQoL.MeleeAim',$true)
$forward = [UnityEngine.Vector3]::new(0,0,1)
Test-MeleeTilt $aim.GetMethod('Tilt',$flags)
Test-MeleeCrosshairPitch $aim.GetMethod('Consider',$flags) $forward
Test-MeleeHitOrder $aim.GetMethod('Consider',$flags) $forward
Test-MeleeWeaponEligibility $aim.GetMethod('Supported',$flags)
'Passed uphill, downhill, pitch limits, facing, length, crosshair and weapon eligibility checks.'
