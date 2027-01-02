. "$PSScriptRoot\map.ps1"

function Send-CartSnapshot($cart, $static, $points, [double]$now=1) {
    $packet=$cart.GetMethod('Encode',$static).Invoke($null,@($points,$points.Count))
    $cart.GetMethod('Receive',$static).Invoke($null,@([ZPackage]::new($packet.GetArray()),$now))
}

function Test-CartMovement($cart, $static, $points, $received) {
    $points.Add([UnityEngine.Vector3]::new(4,5,6))
    Send-CartSnapshot $cart $static $points
    if ($received.Count -ne 1 -or $received[0].x -ne 4) {throw 'Missing cart'}
    $points[0]=[UnityEngine.Vector3]::new(10,8,-20)
    Send-CartSnapshot $cart $static $points
    if ($received.Count -ne 1 -or $received[0].z -ne -20) {throw 'Cart did not move'}
}

function Test-CartPacketValidation($cart, $static, $received) {
    foreach ($bytes in @([byte[]](1,0,0,0),[byte[]](0,0,0,0,1),[byte[]](1,2,0,0,0,0,0,0),
        [byte[]](0,0,0,0,1,2,0,0),[byte[]](0,0,0,0,1,0,0,0,0,0,192,127,0,0,0,0,0,0,0,0))){
        $rejected = $false
        try {
            $cart.GetMethod('Receive',$static).Invoke($null,@([ZPackage]::new($bytes),[double]20))
        } catch [IO.InvalidDataException] {
            $rejected = $true
        }
        if (!$rejected) { throw 'Invalid cart data accepted' }
        if ($received.Count -ne 1 -or $received[0].z -ne -20) {throw 'Bad packet erased positions'}
    }
}

function Test-CartExpiryAndCollection($cart, $static, $points, $received) {
    $expire=$cart.GetMethod('Expire',$static)
    $expire.Invoke($null,@([double]31))
    if ($received.Count) {throw 'Malformed packets kept an expired marker alive'}
    Send-CartSnapshot $cart $static $points 32
    $cart.GetField('refresh',$static).SetValue($null,$false)
    Send-CartSnapshot $cart $static $points 42
    $expire.Invoke($null,@([double]63))
    if ($received.Count -ne 1 -or $cart.GetField('refresh',$static).GetValue($null)) {throw 'Stationary heartbeat failed'}
    $collect=$cart.GetMethod('Collect',$static)
    if ($collect.Invoke($null,@([UnityEngine.Vector3]::new([single]::NaN,2,3)))) {throw 'Server collected invalid position'}
    $points.Clear()
    Send-CartSnapshot $cart $static $points
    if ($received.Count -ne 0) {throw 'Destroyed cart left a marker'}
}

function Test-CartIcons($mod, $static) {
    foreach ($field in 'rows','boatRows') {
        $rows=$mod.GetType('ValheimQoL.CartIcon').GetField($field,$static).GetValue($null)
        if ($rows.Count -ne 16) {throw "Invalid height for $field"}
        foreach ($row in $rows) {if ($row.Length -ne 16 -or $row -match '[^.#w]') {throw 'Invalid sprite'}}
        $art=$rows -join ''
        $black=($art -replace '[^#]','').Length
        if ($black -eq 0 -or ($art -replace '[^w]','').Length -le $black) {throw "Expected mostly white with black outlines for $field"}
    }
}

function Test-CartPersistenceIL([string]$PluginPath) {
    $binary=[Mono.Cecil.AssemblyDefinition]::ReadAssembly($PluginPath)
    try {
        $body=($binary.MainModule.GetType('ValheimQoL.CartMap').Methods | Where-Object Name -eq UpdateMarkers).Body.Instructions
        $save=$body | Where-Object {$_.Operand.Name -eq 'm_save'}
        if ($save.Previous.OpCode.Name -ne 'ldc.i4.0' -or $body.Operand.Name -contains 'AddPin' -or
            $body.Operand.Name -notcontains 'RemovePin') {throw 'Cart marker persistence changed'}
    } finally { $binary.Dispose() }
}

$static=[Reflection.BindingFlags]'NonPublic,Static'
$cart=$mod.GetType('ValheimQoL.CartMap',$true)
$points=[Collections.Generic.List[UnityEngine.Vector3]]::new()
$received=$cart.GetField('positions',$static).GetValue($null)
Test-CartMovement $cart $static $points $received
Test-CartPacketValidation $cart $static $received
Test-CartExpiryAndCollection $cart $static $points $received
Test-CartIcons $mod $static
Test-CartPersistenceIL "$PSScriptRoot\..\artifacts\ValheimQoL.dll"
'Verified transient cart positions, movement, removal, packet validation and sprite.'
