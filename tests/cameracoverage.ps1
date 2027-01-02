# Run the compiled camera, melee and station patches against an offline scene.
# Redirect external engine types only in memory. Keep the plugin's method bodies,
# telemetry and any line probes intact. No process attaches to the running game.
$ErrorActionPreference = 'Stop'
$game = $env:VALHEIM_DIR
if (!$game) { $game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Valheim" }
$managed = "$game\valheim_Data\Managed"
$refs = @('netstandard','UnityEngine.SharedInternalsModule','UnityEngine.CoreModule') |
    ForEach-Object { "$managed\$_.dll" }
foreach ($dll in $refs + "$game\BepInEx\core\Mono.Cecil.dll") {
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll))
}

# Retain Unity's actual managed Vector2/3, Rect, KeyCode and shadow modes.
# Host-side stand-ins supply input, transforms, clocks, physics and UI.
$scene = @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace Offline {
    public class BaseUnityPlugin {}
    public class ManualLogSource {
        public readonly List<string> lines = new List<string>();
        public void LogInfo(object o) { lines.Add(o.ToString()); }
        public void LogError(object o) { lines.Add("error " + o); }
        public void LogWarning(object o) { lines.Add("warning " + o); }
    }
    public static class AccessTools {
        public static MethodInfo Method(Type type, string name, Type[] args, Type[] generics) {
            return type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
        }
    }
    public class Object {
        public string name { get; set; }
        public static implicit operator bool(Object o) { return !ReferenceEquals(o,null); }
        public static bool operator ==(Object a,Object b) { return ReferenceEquals(a,b); }
        public static bool operator !=(Object a,Object b) { return !ReferenceEquals(a,b); }
        public override int GetHashCode() { return base.GetHashCode(); }
        public override bool Equals(object o) { return ReferenceEquals(this,o); }
        public static void Destroy(Object o) { ((GameObject)o).SetActive(false); }
        public static T Instantiate<T>(T source, Transform parent, bool world) {
            return (T)(object)((RectTransform)(object)source).CloneTree(parent);
        }
    }
    public class GameObject : Object {
        public bool activeSelf { get; private set; }
        public Transform transform { get; set; }
        public GameObject() { activeSelf=true; }
        public void SetActive(bool value) { activeSelf=value; }
    }
    public class Component : Object {
        public GameObject gameObject { get; set; }
        public Transform transform { get; set; }
        public readonly List<Component> parts = new List<Component>();
        public Component() {
            gameObject = new GameObject();
            transform = this as Transform ?? new Transform();
        }
        public T GetComponent<T>() { return parts.OfType<T>().FirstOrDefault(); }
        public T GetComponentInChildren<T>(bool all) { return GetComponentsInChildren<T>(all).FirstOrDefault(); }
        public T[] GetComponentsInChildren<T>(bool all) {
            return parts.OfType<T>().Concat(transform.children.SelectMany(t=>t.GetComponentsInChildren<T>(all))).ToArray();
        }
        public void GetComponentsInChildren<T>(bool all, List<T> results) {
            results.Clear(); results.AddRange(GetComponentsInChildren<T>(all));
        }
    }
    public class Transform : Component {
        public Vector3 position { get; set; }
        public Vector3 eulerAngles { get; set; }
        public Vector3 up { get {return Vector3.up;} }
        public Vector3 forward { get {return Vector3.forward;} }
        public Vector3 right { get {return Vector3.right;} }
        public Vector3 localScale { get {return Vector3.one;} }
        public Transform parent { get; set; }
        public readonly List<Transform> children = new List<Transform>();
        public bool IsChildOf(Transform t) { return t==this || (parent && parent.IsChildOf(t)); }
        public int GetSiblingIndex(){return parent.children.IndexOf(this);}
        public Transform GetChild(int i){return children[i];}
    }
    public struct Quaternion {
        float yaw;
        public static Quaternion identity { get {return new Quaternion();} }
        public static Quaternion Euler(float x,float y,float z) {return new Quaternion {yaw=y};}
        public static Vector3 operator *(Quaternion q,Vector3 v) {
            double a=q.yaw*Math.PI/180;
            return new Vector3((float)(v.x*Math.Cos(a)+v.z*Math.Sin(a)),v.y,(float)(v.z*Math.Cos(a)-v.x*Math.Sin(a)));
        }
    }
    public struct LayerMask {
        public int value;
        public static implicit operator int(LayerMask m) { return m.value; }
        public static implicit operator LayerMask(int v) { return new LayerMask { value = v }; }
    }
    public enum LiquidType { All = 10 }
    public static class Floating {
        public static float water = -10000f;
        public static float GetLiquidLevel(Vector3 p, float refRadius = 1f, LiquidType type = LiquidType.All) { return water; }
    }
    public static class Time {
        public static float unscaledTime {get;set;}
        public static double unscaledTimeAsDouble {get{return unscaledTime;}}
        public static float unscaledDeltaTime {get;set;}
    }
    public class Renderer:Component { public ShadowCastingMode shadowCastingMode { get; set; } }
    public class Camera:Component { public float nearClipPlane { get; set; } }
    public class GameCamera:Component {
        public static bool free;
        public float m_minWaterDistance = 0.3f;
        public float m_nearClipPlaneMin = 0.1f;
        public float m_nearClipPlaneMax = 0.5f;
        public LayerMask m_blockCameraMask = 1;
        public static bool InFreeFly(){return free;}
    }
    public class Utils {
        public static Camera camera;
        public static Camera GetMainCamera(){return camera;}
    }
    public class VisEquipment:Component {public Transform m_helmet;}
    public static class ZInput {
        public static KeyCode pressed;
        public static string[] buttons = new string[0];
        public static bool GetButton(string name){return buttons.Contains(name);}
        public static bool GetKeyDown(KeyCode key,bool consume){return key==pressed;}
    }
    public class Hud:Object {
        public static Hud instance {get;set;}
        public static bool radial,picking;
        public static bool InRadial(){return radial;}
        public static bool IsPieceSelectionVisible(){return picking;}
    }
    public class ZRpc {}
    public class ZNet:Object {
        public static ZNet instance {get;set;}
        public bool IsServer(){return true;}
        public ZRpc GetServerRPC(){return null;}
    }
    public class MessageHud {public enum MessageType {TopLeft=1,Center=2}}
    public class Character:Component {
        public Transform m_eye = new Transform();
        public GameObject visual = new GameObject();
        public Vector3 look;
        public bool dead,teleport,cutscene,building,attached,bow;
        public bool IsDead(){return dead;}
        public bool IsTeleporting(){return teleport;}
        public bool InCutscene(){return cutscene;}
        public bool InPlaceMode(){return building;}
        public bool IsAttached(){return attached;}
        public bool IsDrawingBow(){return bow;}
        public Vector3 GetHeadPoint(){return new Vector3(0,2,0);}
        public Vector3 GetLookDir(){return look;}
        public GameObject GetVisual(){return visual;}
        public string lastMessage;
        public float skill;
        public void Message(MessageHud.MessageType t,string msg,int n,Sprite sprite,bool show){lastMessage=msg;}
        public void RaiseSkill(Skills.SkillType t,float amount){skill+=amount;}
        public void SetVisible(bool v){}
    }
    public class Humanoid:Character {
        public Inventory bag=new Inventory();
        public Inventory GetInventory(){return bag;}
    }
    public class Player:Humanoid {
        public static Player m_localPlayer;
        public static bool m_debugMode;
        public bool m_autoRun,acceptInput;
        public bool TakeInput(){return acceptInput;}
        public CraftingStation station;
        public CraftingStation GetCurrentCraftingStation(){return station;}
    }
    public class Collider:Component {}
    public struct RaycastHit {
        public Collider collider {get;set;}
        public Vector3 point {get;set;}
        public float distance {get;set;}
    }
    public enum QueryTriggerInteraction {UseGlobal,Ignore,Collide}
    public static class Physics {
        public static RaycastHit[] scene = new RaycastHit[0];
        public static bool blocked;
        public static bool CheckSphere(Vector3 origin,float radius,int mask) { return blocked; }
        public static int RaycastNonAlloc(Vector3 origin,Vector3 forward,RaycastHit[] hits,float limit,int mask,QueryTriggerInteraction triggers) {
            int n=Math.Min(hits.Length,scene.Length);
            Array.Copy(scene,hits,n);return n;
        }
    }
    public class Attack {
        public enum AttackType {Horizontal,Vertical}
        public AttackType m_attackType;
        public float m_attackHeight,m_attackAngle,m_attackOffset,m_attackRange;
        public bool m_pickaxeSpecial,m_harvest;
    }
    public class Skills {public enum SkillType {Swords=1,Bows=8,Crafting=107}}
    public class ItemDrop {
        public class ItemData {
            public class SharedData {public Skills.SkillType m_skillType;}
            public SharedData m_shared = new SharedData();
            public float m_durability;
            public bool eligible;
            public float GetMaxDurability(){return 100f;}
        }
    }
    public class Inventory {
        public List<ItemDrop.ItemData> items=new List<ItemDrop.ItemData>();
        public void GetWornItems(List<ItemDrop.ItemData> worn){worn.AddRange(items);}
    }
    public struct ZDOID {}
    public class EffectList {
        public int runs;
        public GameObject[] Create(Vector3 p, Quaternion q, Transform t,float scale,int variant,ZDOID id){runs++;return null;}
    }
    public class CraftingStation:Component {
        public bool m_canRepair,near,usable;
        public EffectList m_repairItemDoneEffects=new EffectList();
        public bool InUseDistance(Humanoid player){return near;}
        public bool CheckUsable(Player player,bool display){return usable;}
    }
    public class InventoryGui:Object {
        public int refresh,craft;
        public bool fail;
        public bool CanRepair(ItemDrop.ItemData item){if(fail)throw new InvalidOperationException();return item.eligible;}
        public void UpdateRepair(){refresh++;}
        public void UpdateCraftingPanel(bool reset){craft++;}
    }
    public class Behaviour:Component {public bool enabled {get;set;}}
    public class UIGamePad:Behaviour {public GameObject m_hint;}
    public class UITooltip:Behaviour {public string m_topic,m_text; public GameObject m_gamepadFocusObject;}
    public class Graphic:Behaviour {public Color color {get;set;}}
    public class Image:Graphic {}
    public class Selectable:Behaviour {
        public bool interactable {get;set;}
        public Navigation navigation {get;set;}
        public bool IsInteractable(){return interactable;}
    }
    public struct Navigation {
        public enum Mode {None}
        public Mode mode {get;set;}
    }
    public delegate void UnityAction();
    public class UnityEvent {
        UnityAction clicked;
        public void AddListener(UnityAction listener){clicked+=listener;}
        public void Invoke(){clicked();}
    }
    public class Button:Selectable {
        public class ButtonClickedEvent:UnityEvent {}
        public ButtonClickedEvent onClick {get;set;}
    }
    public class RectTransform:Transform {
        public Rect rect {get;set;}
        public Vector2 anchoredPosition {get;set;}
        public RectTransform CloneTree(Transform container) {
            var copy=new RectTransform {parent=container,rect=rect};
            copy.gameObject.transform=copy;
            var map=new Dictionary<Transform,Transform>();
            foreach(var child in children.Cast<RectTransform>()) {
                var clonedChild=child.CloneTree(copy);
                copy.children.Add(clonedChild);
                map[child]=clonedChild;
            }
            foreach(var part in parts) {
                var clone=(Component)Activator.CreateInstance(part.GetType());
                clone.transform=copy;copy.parts.Add(clone);
                var pad=part as UIGamePad;
                if(pad!=null && pad.m_hint!=null && map.ContainsKey(pad.m_hint.transform))
                    ((UIGamePad)clone).m_hint=map[pad.m_hint.transform].gameObject;
            }
            return copy;
        }
    }
}
'@


function Import-OfflineCameraMod([string]$Path, $fixture) {
    $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($Path)
    $stream=[IO.MemoryStream]::new()
    try {
        $module=$assembly.MainModule
        $scope=$module.ImportReference([Offline.Player]).Scope
        foreach ($type in $module.GetTypeReferences()) {
            if ($type.FullName -eq 'System.Collections.Generic.Queue`1') {
                $type.Scope = $module.ImportReference([Collections.Generic.Queue[object]]).Scope
                continue
            }
            if ($type.DeclaringType -or $type.Namespace -like 'System*') {continue}
            if ($fixture.GetType("Offline.$($type.Name)")) {
                $type.Namespace='Offline'
                $type.Scope=$scope
            }
        }
        $assembly.Write($stream)
        return [Reflection.Assembly]::Load($stream.ToArray())
    } finally { $assembly.Dispose();$stream.Dispose() }
}

function Get-Patch($type,$name) { $mod.GetType("ValheimQoL.$type",$true).GetMethod($name,$flags) }
function Get-State($type,$name) { $mod.GetType("ValheimQoL.$type",$true).GetField($name,$flags).GetValue($null) }
function Set-State($type,$name,$value) { $mod.GetType("ValheimQoL.$type",$true).GetField($name,$flags).SetValue($null,$value) }
function Invoke-Patch($type,$name) { (Get-Patch $type $name).Invoke($null,$args) }
function Test-Toggle($type,$name) {
    $values=[object[]]@($false)
    [void](Get-Patch $type $name).Invoke($null,$values)
    return $values[0]
}
function Assert-Scene([bool]$ok,$label) { if (!$ok) {throw "Scene check failed for $label"} }
function Assert-Point($actual,$x,$y,$z) {
    $expected=[UnityEngine.Vector3]::new($x,$y,$z)
    Assert-Scene ([UnityEngine.Vector3]::Distance($expected,$actual) -lt 0.0001) "position $actual vs $expected"
}

function Clear-DiagBursts {
    $bursts = $mod.GetType('ValheimQoL.Diagnostics',$true).GetField('bursts',$flags).GetValue($null)
    [Array]::Clear($bursts, 0, $bursts.Length)
}

function Initialize-DiagCapture {
    $storeType = $mod.GetType('ValheimQoL.DiagnosticStore', $true)
    $startField = $storeType.GetField('StartWorker', $flags)
    $startField.SetValue($null, [Action[Threading.Thread]]{ param($t) })
    $instFlags = [Reflection.BindingFlags]'Instance,NonPublic'
    $store = [Activator]::CreateInstance($storeType, $instFlags, $null, @($env:TEMP, 1, 1), $null)
    Set-State Diagnostics store $store
    Set-State Diagnostics level ([Enum]::ToObject($mod.GetType('ValheimQoL.Diagnostics+Detail', $true), 4))
    return ,$storeType.GetField('queue', $instFlags).GetValue($store)
}

function Get-LastDiagRecord($queue, [string]$code) {
    $inst = [Reflection.BindingFlags]'Instance,NonPublic,Public'
    $match = $null
    foreach ($entry in $queue) {
        $rec = $entry.GetType().GetField('Record', $inst).GetValue($entry)
        if ($rec.GetType().GetField('Code', $inst).GetValue($rec).ToString() -eq $code) { $match = $rec }
    }
    return $match
}

function Assert-DiagTuple($queue, [string]$code, [int[]]$expected, [string]$label) {
    $rec = Get-LastDiagRecord $queue $code
    Assert-Scene ($null -ne $rec) "$label missing $code"
    $inst = [Reflection.BindingFlags]'Instance,NonPublic,Public'
    $actual = @('A','B','C','D') | ForEach-Object { [int]$rec.GetType().GetField($_, $inst).GetValue($rec) }
    for ($i = 0; $i -lt 4; $i++) {
        Assert-Scene ($actual[$i] -eq $expected[$i]) "$label field $i expected $($expected[$i]) got $($actual[$i])"
    }
}

function Test-BuildCameraExitReasons($player, $other, $rig, $buildCam, $queue) {
    Clear-DiagBursts
    foreach ($case in @(@('dead',3),@('teleport',3),@('cutscene',3),@('attached',2))) {
        $state = $case[0]; $reason = $case[1]
        Assert-Scene (Test-Toggle BuildCamera Toggle) "enter before $state"
        $player.$state = $true
        Assert-Scene (!(Test-Toggle BuildCamera Toggle) -and !(Invoke-Patch BuildCamera get_Active)) "release during $state"
        Assert-DiagTuple $queue BuildCamera @(0,1,$reason,0) "build camera exit $state"
        $player.$state = $false
    }
    # Left place mode (1), owner changed (4), camera destroyed (5).
    Clear-DiagBursts
    Assert-Scene (Test-Toggle BuildCamera Toggle) 'enter before leave place mode'
    $player.building = $false
    Assert-Scene (!(Test-Toggle BuildCamera Toggle)) 'must have hammer selected'
    Assert-DiagTuple $queue BuildCamera @(0,1,1,0) 'build camera exit leftPlaceMode'
    $player.building = $true; $other.building = $true
    Assert-Scene (Test-Toggle BuildCamera Toggle) 'enter before owner change'
    [Offline.Player]::m_localPlayer = $other
    [Offline.ZInput]::pressed = [UnityEngine.KeyCode]::None
    Assert-Scene (!(Test-Toggle BuildCamera Toggle)) 'owner change releases camera'
    Assert-DiagTuple $queue BuildCamera @(0,1,4,0) 'build camera exit ownerChanged'
    [Offline.Player]::m_localPlayer = $player
    [Offline.ZInput]::pressed = [UnityEngine.KeyCode]::B
    Assert-Scene (Test-Toggle BuildCamera Toggle) 'enter before destroy'
    Invoke-Patch BuildCamera OnCameraDestroy
    Assert-Scene (!(Invoke-Patch BuildCamera get_Active)) 'camera destroy releases build camera'
    Assert-DiagTuple $queue BuildCamera @(0,1,5,0) 'build camera exit cameraDestroyed'
    $player.building = $false
    Invoke-Patch BuildCamera Move $rig $buildCam ([single]0.1) $false
    Assert-Point $rig.transform.position 0 0.6 0
}

function Test-BuildCameraScene($player, $other, $queue) {
    $player.acceptInput=$true
    $player.building=$true
    Assert-Scene (!(Test-Toggle BuildCamera Toggle)) 'camera on by default'
    [Offline.ZInput]::pressed=[UnityEngine.KeyCode]::B
    Assert-Scene (Test-Toggle BuildCamera Toggle) 'build camera start'
    $rig=[Offline.GameCamera]::new()
    $buildCam=[Offline.Camera]::new()
    $buildCam.nearClipPlane=0.3
    $move=[UnityEngine.Vector3]::forward
    $player.m_autoRun=$true
    $controls=[object[]]@($player,$move,$true,$true,$true,$true,$true)
    $route=Get-Patch BuildCamera RouteMovement
    [void]$route.Invoke($null,$controls)
    Assert-Point $controls[1] 0 0 0
    Assert-Scene (!$player.m_autoRun -and $controls[2..6] -notcontains $true) 'avatar input blocked while building'
    $controls=[object[]]@($other,$move,$true,$true,$true,$true,$true)
    [void]$route.Invoke($null,$controls)
    Assert-Point $controls[1] 0 0 1
    Assert-Scene ($controls[2..6] -notcontains $false) 'remote input preserved'
    Test-BuildCameraFlightAndGates $player $other $rig $buildCam $route $queue
}

function Test-BuildCameraFlightAndGates($player, $other, $rig, $buildCam, $route, $queue) {
    $rig.transform.eulerAngles=[UnityEngine.Vector3]::new(0,90,0)
    # Large lag spike dt=1s is clamped to 0.1s so the camera moves 0.4m instead of jumping 4m.
    Invoke-Patch BuildCamera Move $rig $buildCam ([single]1) $true
    Assert-Point $rig.transform.position 0.4 0 0
    Assert-Scene ($buildCam.nearClipPlane -eq [single]0.5) 'open air widens build camera near clip'
    [Offline.Physics]::blocked=$true
    [Offline.ZInput]::buttons=@('Run')
    Invoke-Patch BuildCamera Move $rig $buildCam ([single]0.1) $false
    Assert-Point $rig.transform.position 1.4 0 0
    Assert-Scene ($buildCam.nearClipPlane -eq [single]0.1) 'nearby wall tightens build camera near clip'
    [Offline.Physics]::blocked=$false
    [void]$route.Invoke($null,([object[]]@($player,[UnityEngine.Vector3]::zero,$false,$false,$false,$false,$false)))
    $rig.transform.position=[UnityEngine.Vector3]::zero
    [Offline.ZInput]::buttons=@('JoyJump','JoyRun')
    Invoke-Patch BuildCamera Move $rig $buildCam ([single]0.1) $true
    Assert-Point $rig.transform.position 0 1 0
    [Offline.ZInput]::buttons=@('Crouch')
    Invoke-Patch BuildCamera Move $rig $buildCam ([single]0.1) $false
    Assert-Point $rig.transform.position 0 0.6 0
    [Offline.Hud]::radial=$true
    Invoke-Patch BuildCamera Move $rig $buildCam ([single]0.1) $false
    Assert-Point $rig.transform.position 0 0.6 0
    [Offline.Hud]::radial=$false
    Assert-Scene (!(Test-Toggle BuildCamera Toggle) -and !(Invoke-Patch BuildCamera get_Active)) 'shortcut releases camera'
    Assert-DiagTuple $queue BuildCamera @(0,0,0,140) 'manual build camera exit records peak travel cm'
    [Offline.Player]::m_debugMode=$true
    Assert-Scene (!(Test-Toggle BuildCamera Toggle)) 'debug key reserved'
    [Offline.Player]::m_debugMode=$false
    Test-BuildCameraExitReasons $player $other $rig $buildCam $queue
}

function Test-FirstPersonScene($player, $other, $logger, $queue) {
    $camera=[Offline.Camera]::new()
    $camera.nearClipPlane=0.3
    $gear=[Offline.VisEquipment]::new()
    $gear.m_helmet=[Offline.Transform]::new()
    $player.parts.Add($gear)
    $helmet=[Offline.Renderer]::new(); $helmet.shadowCastingMode='On'
    $shadow=[Offline.Renderer]::new(); $shadow.shadowCastingMode='ShadowsOnly'
    $gear.m_helmet.parts.Add($helmet); $gear.m_helmet.parts.Add($shadow)
    $player.parts.Add([Offline.Renderer]::new())
    [void](Invoke-Patch FirstPerson BeginFrame)
    Assert-Scene (!(Invoke-Patch FirstPerson get_Active)) 'first person inactive initially'
    Assert-Scene (!(Test-Toggle FirstPerson ChooseView)) 'disabled first person'
    Set-State Plugin FirstPersonEnabled $true
    Set-State Plugin CameraDiagnostics $true
    [Offline.ZInput]::pressed=[UnityEngine.KeyCode]::F6
    Assert-Scene (Test-Toggle FirstPerson ChooseView) 'first person shortcut'
    [Offline.ZInput]::pressed=[UnityEngine.KeyCode]::None
    $poseResets=[ref]0
    Set-State FirstPerson BeforeEyeRead ([System.Action]{ $poseResets.Value++ })
    $position=Get-Patch FirstPerson SetPosition
    $pose=[object[]]@($camera,[single]0.3,[UnityEngine.Vector3]::zero,$true)
    [void]$position.Invoke($null,$pose)
    Assert-Scene ($poseResets.Value -eq 1) 'BeforeEyeRead resets third-person pose before reading head point'
    Assert-Point $pose[2] 0 2.15 0.071
    Assert-Scene ($camera.nearClipPlane -eq [single]0.17 -and !(Invoke-Patch FirstPerson AllowVanillaClip $camera)) 'near clipping pinned'
    [Offline.Floating]::water=2.5
    [void]$position.Invoke($null,$pose)
    Assert-Point $pose[2] 0 2.8 0.071
    [Offline.Floating]::water=-10000
    [Offline.Time]::unscaledDeltaTime=0.016
    [void](Invoke-Patch FirstPerson FinishFrame)
    Assert-Scene (Invoke-Patch FirstPerson get_Active) 'first person active after frame'
    Assert-DiagTuple $queue FirstPerson @(1,0,0,1) 'first person enter records hidden count'
    Assert-Scene ($helmet.shadowCastingMode -eq 'ShadowsOnly' -and $player.parts[1].shadowCastingMode -eq 'Off') 'hide helmet only'
    Assert-Scene (!(Invoke-Patch FirstPerson KeepHandsVisible $player $false)) 'own hands cannot disappear'
    Assert-Scene (Invoke-Patch FirstPerson KeepHandsVisible $other $false) 'other player unchanged'
    [void](Test-FirstPersonOutfitAndTeardown $player $camera $gear $helmet $shadow $position $pose $poseResets $logger $queue)
    return $camera
}

function Enter-FirstPerson($position, $pose) {
    Clear-DiagBursts
    [Offline.ZInput]::pressed = [UnityEngine.KeyCode]::F6
    Assert-Scene (Test-Toggle FirstPerson ChooseView) 're-enter first person'
    [Offline.ZInput]::pressed = [UnityEngine.KeyCode]::None
    [void]$position.Invoke($null, $pose)
    [Offline.Time]::unscaledDeltaTime = 0.016
    [void](Invoke-Patch FirstPerson FinishFrame)
}

function Test-FirstPersonExitReasonsAndOverflow($player, $camera, $position, $pose, $queue) {
    # Reason 3: attachedCameraPoint (GetCameraPosition bypassed while selected stays true).
    Enter-FirstPerson $position $pose
    [void](Invoke-Patch FirstPerson BeginFrame)
    [void](Invoke-Patch FirstPerson FinishFrame)
    Assert-DiagTuple $queue FirstPerson @(0,3,0,1) 'first person exit attachedCameraPoint'
    # Reason 2: invalidPlayer (player dead while selected).
    [void]$position.Invoke($null, $pose); [void](Invoke-Patch FirstPerson FinishFrame)
    $player.dead = $true
    [void](Invoke-Patch FirstPerson BeginFrame); [void](Invoke-Patch FirstPerson FinishFrame)
    Assert-DiagTuple $queue FirstPerson @(0,2,0,1) 'first person exit invalidPlayer'
    $player.dead = $false
    # Reason 1: buildCamera active while first person active.
    [void]$position.Invoke($null, $pose); [void](Invoke-Patch FirstPerson FinishFrame)
    Set-State BuildCamera owner $player
    [void](Invoke-Patch FirstPerson BeginFrame); [void](Invoke-Patch FirstPerson FinishFrame)
    Assert-DiagTuple $queue FirstPerson @(0,1,0,1) 'first person exit buildCamera'
    Set-State BuildCamera owner $null
    # Reason 6: disabled toggle while active.
    [void]$position.Invoke($null, $pose); [void](Invoke-Patch FirstPerson FinishFrame)
    Set-State Plugin FirstPersonEnabled $false
    [void](Invoke-Patch FirstPerson BeginFrame); [void](Invoke-Patch FirstPerson FinishFrame)
    Assert-DiagTuple $queue FirstPerson @(0,6,0,1) 'first person exit disabled'
    Set-State Plugin FirstPersonEnabled $true
    # Reason 4: noVisual while active, then reason 5: cameraDestroyed.
    Enter-FirstPerson $position $pose
    $savedVisual = $player.visual; $player.visual = $null
    [void](Invoke-Patch FirstPerson FinishFrame)
    Assert-DiagTuple $queue FirstPerson @(0,4,0,1) 'first person exit noVisual'
    $player.visual = $savedVisual
    [void]$position.Invoke($null, $pose); [void](Invoke-Patch FirstPerson FinishFrame)
    [void](Invoke-Patch FirstPerson Detach)
    Assert-DiagTuple $queue FirstPerson @(0,5,0,1) 'first person exit cameraDestroyed'
    # CameraStats sleep/suspend overflow clamping and zero dt guard.
    Clear-DiagBursts
    [Offline.Time]::unscaledDeltaTime = 0
    Invoke-Patch CameraStats Sample $camera 1
    Invoke-Patch CameraStats Reset
    Assert-DiagTuple $queue CameraFrames @(1,0,0,0) 'zero dt camera frame stats'
    [Offline.Time]::unscaledDeltaTime = 5000
    Invoke-Patch CameraStats Sample $camera 1
    Assert-DiagTuple $queue CameraFrames @(1,[int]::MaxValue,[int]::MaxValue,1) 'sleep suspend dt clamped to int.MaxValue'
}

function Test-FirstPersonOutfitAndTeardown($player, $camera, $gear, $helmet, $shadow, $position, $pose, $poseResets, $logger, $queue) {
    $player.bow=$true
    [void]$position.Invoke($null,$pose)
    Assert-Scene ($poseResets.Value -eq 2) 'BeforeEyeRead stops firing once active is true'
    Set-State FirstPerson BeforeEyeRead $null
    Assert-Point $pose[2] 0 2.2 0
    $player.bow=$false
    $camera.nearClipPlane=0.18
    [Offline.Time]::unscaledDeltaTime=0.06
    $helmet.shadowCastingMode='Off'
    Invoke-Patch FirstPerson FinishFrame
    Assert-Scene ($helmet.shadowCastingMode -eq 'ShadowsOnly') 'EnforceHidden re-hides reset renderer'
    Assert-Scene ((Get-State CameraStats frames) -eq 2 -and (Get-State CameraStats slow) -eq 1 -and
        (Get-State CameraStats changes) -eq 1) 'camera diagnostic frame sampling'
    $gear.m_helmet.parts.Clear()
    Invoke-Patch FirstPerson OutfitChanged ([Offline.VisEquipment]::new())
    Invoke-Patch FirstPerson FinishFrame
    Assert-Scene ($helmet.shadowCastingMode -eq 'ShadowsOnly') 'other outfit cannot invalidate cache'
    Invoke-Patch FirstPerson OutfitChanged $gear
    Invoke-Patch FirstPerson FinishFrame
    Assert-Scene ($helmet.shadowCastingMode -eq 'On' -and $shadow.shadowCastingMode -eq 'ShadowsOnly') 'removed gear restored'
    $gear.m_helmet.parts.Add($helmet)
    [Offline.Time]::unscaledTime=2
    [Offline.Time]::unscaledDeltaTime=10
    Invoke-Patch FirstPerson FinishFrame
    Assert-Scene ((Get-State CameraStats frames) -eq 0 -and $helmet.shadowCastingMode -eq 'ShadowsOnly') 'refresh period and diagnostics reset'
    Assert-Scene ([bool]($logger.lines -match 'frames=5 .*clipChanges=1 hidden=1')) 'camera stats emitted'
    Assert-DiagTuple $queue CameraClip @(180,1,1,0) 'CameraClip emitted cleanly'
    [Offline.ZInput]::pressed=[UnityEngine.KeyCode]::F6
    Assert-Scene (!(Test-Toggle FirstPerson ChooseView)) 'toggle off'
    Assert-Scene ($camera.nearClipPlane -eq [single]0.3 -and (Invoke-Patch FirstPerson AllowVanillaClip $camera)) 'restore vanilla clipping'
    [void](Invoke-Patch FirstPerson BeginFrame)
    Invoke-Patch FirstPerson FinishFrame
    Assert-DiagTuple $queue FirstPerson @(0,0,0,1) 'first person manual exit records reason 0 and hidden count'
    Assert-Scene ($helmet.shadowCastingMode -eq 'On' -and (Invoke-Patch FirstPerson KeepHandsVisible $player $false)) 'release renderer and hands'
    Test-FirstPersonExitReasonsAndOverflow $player $camera $position $pose $queue
    Assert-Scene (!(Get-State FirstPerson selected)) 'scene unload clears preference'
    Set-State Plugin CameraDiagnostics $false
    Invoke-Patch CameraStats Sample $camera 0
    Assert-Scene ((Get-State CameraStats frames) -eq 0) 'disabled frame tracking'
}

function New-Hit($height,$distance,$parent) {
    $hit=[Offline.RaycastHit]::new()
    $hit.point=[UnityEngine.Vector3]::new(0,$height,1)
    $hit.distance=$distance
    $hit.collider=[Offline.Collider]::new()
    $hit.collider.transform.parent=$parent
    return $hit
}

function Get-Swing($aim, $attack, $player, $weapon) {
    $call=[object[]]@($attack,$player.transform,[UnityEngine.Vector3]::forward,$player,$weapon,1)
    [void]$aim.Invoke($null,$call)
    return $call[2]
}

function Get-HitSwing($aim, $attack, $player, $weapon) {
    [void](Invoke-Patch MeleeAim BeginMeleeHit)
    try { return Get-Swing $aim $attack $player $weapon }
    finally { [void](Invoke-Patch MeleeAim EndMeleeHit) }
}

function Get-DiagMetricCount([string]$name) {
    $metrics = Get-State Diagnostics metrics
    $idx = [int][Enum]::Parse($mod.GetType('ValheimQoL.DiagEvent', $true), $name)
    $entry = $metrics.GetValue($idx)
    return [int]$entry.GetType().GetField('Count', [Reflection.BindingFlags]'Instance,NonPublic,Public').GetValue($entry)
}

function Test-MeleeTrailAndFinalizer($aim, $attack, $player, $weapon, $camera, $meleeIdx) {
    $tallies = Get-State Diagnostics tallies
    # Trail-only calls (outside DoMeleeAttack) still tilt direction without recording any telemetry.
    Assert-Point (Get-Swing $aim $attack $player $weapon) 0 -0.6 0.8
    [Offline.Utils]::camera=$camera
    [Offline.Physics]::scene=@((New-Hit 1.75 2 $null))
    Assert-Point (Get-Swing $aim $attack $player $weapon) 0 0.6 0.8
    Assert-Scene ($tallies[$meleeIdx] -eq 0 -and $tallies[$meleeIdx+1] -eq 0 -and
        $tallies[$meleeIdx+2] -eq 0 -and $tallies[$meleeIdx+3] -eq 0 -and
        (Get-DiagMetricCount MeleeFallback) -eq 0 -and (Get-DiagMetricCount MeleeRaised) -eq 0 -and
        (Get-DiagMetricCount MeleeLowered) -eq 0 -and (Get-DiagMetricCount MeleeTiming) -eq 0) 'trail-only GetMeleeAttackDir skips telemetry'
    # Finalizer cleans up meleeDepth after an exception and never underflows below zero.
    Invoke-Patch MeleeAim BeginMeleeHit
    Assert-Scene ((Get-State MeleeAim meleeDepth) -eq 1) 'BeginMeleeHit increments depth'
    try { throw 'simulated DoMeleeAttack exception' }
    catch { $null = $_ }
    finally { Invoke-Patch MeleeAim EndMeleeHit }
    Invoke-Patch MeleeAim EndMeleeHit
    Assert-Scene ((Get-State MeleeAim meleeDepth) -eq 0) 'EndMeleeHit cleans up on exception without underflow'
    Assert-Point (Get-Swing $aim $attack $player $weapon) 0 0.6 0.8
    Assert-Scene ($tallies[$meleeIdx] -eq 0 -and (Get-DiagMetricCount MeleeTiming) -eq 0) 'post-exception trail call stays quiet'
    [Offline.Utils]::camera=$null
}

function Test-MeleeAimScene($player, $camera) {
    $attack=[Offline.Attack]::new()
    $attack.m_attackHeight=1; $attack.m_attackRange=2; $attack.m_attackAngle=75
    $weapon=[Offline.ItemDrop+ItemData]::new()
    $weapon.m_shared.m_skillType='Swords'
    $aim=Get-Patch MeleeAim Aim
    $move=[UnityEngine.Vector3]::forward
    $player.look=[UnityEngine.Vector3]::new(0,-0.6,0.8)
    $meleeIdx = [int][Enum]::Parse($mod.GetType('ValheimQoL.DiagEvent', $true), 'MeleeAimSummary') * 4
    Test-MeleeTrailAndFinalizer $aim $attack $player $weapon $camera $meleeIdx
    Assert-Point (Get-HitSwing $aim $attack $player $weapon) 0 -0.6 0.8
    [Offline.Utils]::camera=$camera
    [Offline.Physics]::scene=@((New-Hit 0.25 3 $null),(New-Hit 0 1 $player.transform),(New-Hit 1.75 2 $null),(New-Hit 1 4 $null))
    Assert-Point (Get-HitSwing $aim $attack $player $weapon) 0 0.6 0.8
    foreach ($sign in -1,1) {
        $steep=New-Hit (1+1.5*$sign) 2 $null
        $steep.point=[UnityEngine.Vector3]::new(0,(1+1.5*$sign),0.5)
        [Offline.Physics]::scene=@($steep)
        Assert-Point (Get-HitSwing $aim $attack $player $weapon) 0 ($sign*0.9486833) 0.3162278
        $steep.point=[UnityEngine.Vector3]::new(0,(1+1.5*$sign),0.25)
        [Offline.Physics]::scene=@($steep)
        Assert-Point (Get-HitSwing $aim $attack $player $weapon) 0 ($sign*0.9659258) 0.258819
    }
    [Offline.Physics]::scene=[Offline.RaycastHit[]]::new(24)
    Assert-Point (Get-HitSwing $aim $attack $player $weapon) 0 -0.6 0.8
    $tallies = Get-State Diagnostics tallies
    Assert-Scene ($tallies[$meleeIdx] -eq 7 -and $tallies[$meleeIdx+1] -eq 2 -and
        $tallies[$meleeIdx+2] -eq 1 -and $tallies[$meleeIdx+3] -eq 1 -and
        (Get-DiagMetricCount MeleeFallback) -eq 2 -and (Get-DiagMetricCount MeleeRaised) -eq 3 -and
        (Get-DiagMetricCount MeleeLowered) -eq 4 -and (Get-DiagMetricCount MeleeTiming) -eq 7) 'MeleeAimSummary and hit telemetry counts'
    $attack.m_attackAngle=360; Assert-Point (Get-HitSwing $aim $attack $player $weapon) 0 0 1
    $attack.m_attackAngle=75; $attack.m_pickaxeSpecial=$true; Assert-Point (Get-HitSwing $aim $attack $player $weapon) 0 0 1
    $attack.m_pickaxeSpecial=$false; $weapon.m_shared.m_skillType='Bows'; Assert-Point (Get-HitSwing $aim $attack $player $weapon) 0 0 1
    $weapon.m_shared.m_skillType='Swords'; [Offline.GameCamera]::free=$true; Assert-Point (Get-HitSwing $aim $attack $player $weapon) 0 0 1
    [Offline.GameCamera]::free=$false
    foreach ($bad in [single]::NaN,[single]::NegativeInfinity,[single]::PositiveInfinity) {
        Assert-Point (Invoke-Patch MeleeAim Tilt $move $bad) 0 0 1
    }
    Assert-Point (Invoke-Patch MeleeAim Tilt ([UnityEngine.Vector3]::up) ([single]0.25)) 0 1 0
}

function Test-RepairAllSetup($player, $logger) {
    $gui=[Offline.InventoryGui]::new()
    $station=[Offline.CraftingStation]::new()
    $station.m_canRepair=$station.usable=$station.near=$true
    $stock=[Offline.Button]::new()
    $panel=[Offline.RectTransform]::new()
    $panel.rect=[UnityEngine.Rect]::new(0,0,50,40)
    $panel.anchoredPosition=[UnityEngine.Vector2]::new(20,80)
    $light=[Offline.Image]::new()
    $selection=[Offline.RectTransform]::new()
    foreach ($part in $stock,$light) {
        $t=[Offline.RectTransform]::new()
        $t.parent=$panel; $t.parts.Add($part); $part.transform=$t; $panel.children.Add($t)
    }
    $selection.parent=$panel; $panel.children.Add($selection)
    $hint=[Offline.RectTransform]::new(); $hint.parent=$panel; $hint.gameObject.transform=$hint; $panel.children.Add($hint)
    $pad=[Offline.UIGamePad]::new(); $pad.m_hint=$hint.gameObject
    $panel.parts.Add($pad); $panel.parts.Add([Offline.UITooltip]::new())
    $stock.interactable=$true
    [void](Invoke-Patch RepairAll Sync $gui $stock $panel $light $selection)
    Assert-Scene ($null -eq (Get-State RepairAll root)) 'station required'
    $player.station=$station
    [void](Invoke-Patch RepairAll Sync $gui $stock $panel $light $selection)
    if (Get-State RepairAll failed) {throw ($logger.lines -join "`n")}
    $root=Get-State RepairAll root
    $button=Get-State RepairAll button
    Assert-Scene ($root.anchoredPosition.x -eq 20 -and $root.anchoredPosition.y -eq 36) 'button below stock frame'
    Assert-Scene ($button.interactable -and !$root.GetChild(2).gameObject.activeSelf -and !$root.GetChild(3).gameObject.activeSelf -and
        !$root.parts[0].enabled -and $root.parts[1].m_topic -eq 'Repair all') 'clone bindings, hint and tooltip'
    return @{ Gui=$gui; Station=$station; Stock=$stock; Panel=$panel; Light=$light; Selection=$selection; Root=$root; Button=$button }
}

function Test-RepairAllClicks($player, $logger, $ui) {
    $ui.Light.gameObject.SetActive($false)
    $ui.Stock.interactable=$false
    Invoke-Patch RepairAll Sync $ui.Gui $ui.Stock $ui.Panel $ui.Light $ui.Selection
    Assert-Scene (!$ui.Button.interactable -and !(Get-State RepairAll glow).gameObject.activeSelf) 'match vanilla disabled glow'
    $wood=[Offline.ItemDrop+ItemData]::new()
    $metal=[Offline.ItemDrop+ItemData]::new()
    $wood.eligible=$true; $wood.m_durability=25
    $player.bag.items.Add($wood); $player.bag.items.Add($metal)
    $ui.Button.onClick.Invoke()
    $ui.Stock.interactable=$true
    Invoke-Patch RepairAll Sync $ui.Gui $ui.Stock $ui.Panel $ui.Light $ui.Selection
    foreach ($flag in 'near','usable','m_canRepair') {
        $ui.Station.$flag=$false; $ui.Button.onClick.Invoke(); $ui.Station.$flag=$true
    }
    Assert-Scene ($player.skill -eq 0 -and $wood.m_durability -eq 25) 'repair requires enabled button and usable station'
    $ui.Button.onClick.Invoke()
    Assert-Scene ($wood.m_durability -eq 100 -and $metal.m_durability -eq 0 -and $player.skill -eq 0.75) 'repair durability and skill'
    Assert-Scene ($ui.Gui.refresh -eq 1 -and $ui.Gui.craft -eq 1 -and $player.lastMessage -eq 'Repaired 1 item') 'repair click'
    $ui.Button.onClick.Invoke()
    Assert-Scene ($ui.Station.m_repairItemDoneEffects.runs -eq 1 -and $player.skill -eq 0.75) 'no repeated awards'
    $metal.eligible=$true; $wood.m_durability=0
    $ui.Button.onClick.Invoke()
    Assert-Scene ($player.lastMessage -eq 'Repaired 2 items' -and $player.skill -eq 2.75) 'multi-item repair'
    $ui.Gui.fail=$true; $ui.Button.onClick.Invoke()
    Assert-Scene ($logger.lines[-1] -like 'error *') 'repair listener logs exceptions'
}

function Test-RepairAllHideAndDestroy($player, $logger, $ui) {
    $player.station=$null; Invoke-Patch RepairAll Sync $ui.Gui $ui.Stock $ui.Panel $ui.Light $ui.Selection
    Assert-Scene (!$ui.Root.gameObject.activeSelf) 'hidden on leaving station'
    $player.station=$ui.Station; Invoke-Patch RepairAll Sync $ui.Gui $ui.Stock $ui.Panel $ui.Light $ui.Selection
    Assert-Scene ($ui.Root.gameObject.activeSelf -and (Get-State RepairAll root) -eq $ui.Root) 'same button when returning'
    Invoke-Patch RepairAll Destroy $ui.Gui
    Assert-Scene (!(Get-State RepairAll root) -and !$ui.Root.gameObject.activeSelf) 'panel cleaned up'
    $ui.Stock.transform=[Offline.Transform]::new(); Invoke-Patch RepairAll Sync $ui.Gui $ui.Stock $ui.Panel $ui.Light $ui.Selection
    Assert-Scene ((Get-State RepairAll failed) -and $logger.lines[-1] -like 'warning *') 'invalid panel fails closed'
    Invoke-Patch RepairAll Destroy $ui.Gui
}

function Test-RepairAllClicksAndCleanup($player, $logger, $ui) {
    Test-RepairAllClicks $player $logger $ui
    Test-RepairAllHideAndDestroy $player $logger $ui
}

Add-Type -TypeDefinition $scene -ReferencedAssemblies ($refs + 'System.Core.dll')
$mod = Import-OfflineCameraMod "$PSScriptRoot\..\artifacts\ValheimQoL.dll" ([Offline.Player].Assembly)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$logger=[Offline.ManualLogSource]::new()
Set-State Plugin Log $logger
Set-State Plugin BuildToggleAllowed $true
Set-State Plugin BuildKey ([UnityEngine.KeyCode]::B)
Set-State Plugin FirstPersonKey ([UnityEngine.KeyCode]::F6)
Set-State Plugin BuildRadius ([single]5)
Set-State Plugin VerticalMelee $true
$player=[Offline.Player]::new()
$other=[Offline.Player]::new()
[Offline.Player]::m_localPlayer=$player
[Offline.Hud]::instance=[Offline.Hud]::new()
[Offline.ZNet]::instance=[Offline.ZNet]::new()
$diagQueue = Initialize-DiagCapture
Test-BuildCameraScene $player $other $diagQueue
$camera=Test-FirstPersonScene $player $other $logger $diagQueue
Test-MeleeAimScene $player $camera
$ui=Test-RepairAllSetup $player $logger
Test-RepairAllClicksAndCleanup $player $logger $ui
'Passed build and first-person cameras, renderer restoration, frame sampling, melee and station button behavior.'
