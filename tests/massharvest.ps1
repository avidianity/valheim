# Exercise Press F to Mass Harvest tracking, hover prompts, filtering, ordering, caps, debounce, and telemetry.
$ErrorActionPreference='Stop'
. "$PSScriptRoot\loader.ps1"

$source=@'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using ValheimQoL;

namespace UnityEngine {
    public enum KeyCode { None=0, F=102, G=103 }
    public struct Vector3 {
        public float x,y,z;
        public Vector3(float a,float b,float c){x=a;y=b;z=c;}
    }
    public static class Time {
        public static float unscaledTime;
        public static int frameCount;
    }
    public class Object {
        public string name="";
        bool destroyed;
        public static implicit operator bool(Object value){return value!=null && !value.destroyed;}
        public static void Destroy(Object value){if(value!=null) value.destroyed=true;}
    }
    public class Component:Object {
        public GameObject gameObject;
        public Transform transform {get{return gameObject.transform;}}
        public T GetComponent<T>() where T:class {return gameObject.GetComponent<T>();}
        public T GetComponentInParent<T>() where T:class {return gameObject.GetComponentInParent<T>();}
    }
    public class Transform:Component {
        public Vector3 position;
        public Transform parent;
    }
    public class GameObject:Object {
        readonly List<Component> parts=new List<Component>();
        public Transform transform;
        public GameObject(string id=""){name=id;transform=AddComponent<Transform>();}
        public T AddComponent<T>() where T:Component,new(){
            var part=new T{gameObject=this,name=name};
            parts.Add(part);
            return part;
        }
        public T GetComponent<T>() where T:class {return parts.OfType<T>().FirstOrDefault();}
        public T GetComponentInParent<T>() where T:class {
            for(var t=transform;t!=null;t=t.parent){
                var found=t.gameObject.GetComponent<T>();
                if(found!=null) return found;
            }
            return null;
        }
    }
}

public class ZDO {
    public int prefab;
    public int GetPrefab(){return prefab;}
}
public class ZNetView:Component {
    public ZDO data=new ZDO();
    public bool hasOwner=true;
    public bool IsValid(){return (bool)this && data!=null;}
    public bool HasOwner(){return hasOwner;}
    public ZDO GetZDO(){return data;}
}
public class ZNetScene:Component {
    public static ZNetScene instance;
}
public class Floating:Component {
    public bool inTar;
    public bool IsInTar(){return inTar;}
}
public class Humanoid:Component {}
public static class MessageHud {
    public enum MessageType { TopLeft=1, Center=2 }
}
public class Player:Humanoid {
    public static Player m_localPlayer;
    public GameObject hovered;
    public bool attacking,dodging,dead;
    public readonly List<string> messages=new List<string>();
    public GameObject GetHoverObject(){return hovered;}
    public bool InAttack(){return attacking;}
    public bool InDodge(){return dodging;}
    public bool IsDead(){return dead;}
    public void Message(MessageHud.MessageType type,string text){
        if(type==MessageHud.MessageType.TopLeft) messages.Add(text);
    }
}
public static class InventoryGui {
    public static bool visible;
    public static bool IsVisible(){return visible;}
}
public static class ZInput {
    public static KeyCode pressed=KeyCode.None;
    public static bool GetKeyDown(KeyCode key,bool logWarning=true){return key!=KeyCode.None && pressed==key;}
}
public static class Utils {
    public static string GetPrefabName(GameObject go){
        string n=go.name;
        int paren=n.IndexOf('(');
        return paren>=0?n.Substring(0,paren):n;
    }
}
public static class Skills {
    public enum SkillType { None=0, Farming=106 }
}
public class Pickable:Component {
    public GameObject m_itemPrefab;
    public bool m_tarPreventsPicking;
    public float m_aggravateRange;
    public Skills.SkillType m_pickRaiseSkill=Skills.SkillType.Farming;
    public bool m_harvestable;
    private ZNetView m_nview;
    private Floating m_floating;
    private bool m_picked;
    private bool m_pickedLocal;
    private int m_enabled=1;
    public bool throwOnInteract;
    public bool destroyOnInteract;
    public bool keepPickedOnInteract;
    public Action<Pickable,Humanoid> onInteract;
    public int interactCount;

    public void Configure(ZNetView view,bool picked=false,bool pickedLocal=false,int enabled=1,Floating floating=null){
        m_nview=view;
        m_picked=picked;
        m_pickedLocal=pickedLocal;
        m_enabled=enabled;
        m_floating=floating;
    }
    public ZNetView View {get{return m_nview;}}
    public bool Picked {get{return m_picked;} set{m_picked=value;}}
    public bool PickedLocal {get{return m_pickedLocal;} set{m_pickedLocal=value;}}
    public bool GetPicked(){return m_picked;}
    public int GetEnabled {get{return m_enabled;}}
    public void SetPicked(bool picked){m_picked=picked;}
    public bool Interact(Humanoid user,bool repeat,bool alt){
        if(throwOnInteract) throw new InvalidOperationException("broken pickable");
        interactCount++;
        m_pickedLocal=true;
        if(!keepPickedOnInteract) m_picked=true;
        if(onInteract!=null) onInteract(this,user);
        if(destroyOnInteract){
            if(m_nview!=null) m_nview.data=null;
            UnityEngine.Object.Destroy(this);
        }
        return false;
    }
}

namespace ValheimQoL {
    internal sealed class TestLogger {
        internal readonly List<object> errors=new List<object>();
        internal void LogError(object error){errors.Add(error);}
    }
    internal static class Plugin {
        internal static bool MassHarvest=true;
        internal static bool MassHarvestSameTypeOnly=true;
        internal static float MassHarvestRange=6f;
        internal static KeyCode DepositKey=KeyCode.F;
        internal static bool inputAllowed=true;
        internal static readonly TestLogger Log=new TestLogger();
        internal static bool CameraInputAllowed(){return inputAllowed;}
    }
    internal static class BuildCamera {
        internal static bool Active;
    }
    internal static class BuildChests {
        internal static Func<Player,Vector3,bool> wardRule;
        internal static bool WardAccess(Player player,Vector3 position){
            return wardRule==null || wardRule(player,position);
        }
    }
    internal static class Diagnostics {
        internal struct Record { internal DiagEvent Code; internal int A,B,C,D; }
        internal static readonly List<Record> events=new List<Record>();
        internal static void Event(DiagEvent code,int a=0,int b=0,int c=0,int d=0){
            events.Add(new Record{Code=code,A=a,B=b,C=c,D=d});
        }
    }

    public static class MassHarvestTests {
        static readonly BindingFlags StaticFlags=BindingFlags.Static|BindingFlags.NonPublic;
        static readonly MethodInfo TrackMethod=typeof(MassHarvest).GetMethod("Track",StaticFlags);
        static readonly MethodInfo ClearPendingMethod=typeof(MassHarvest).GetMethod("ClearPending",StaticFlags);
        static readonly MethodInfo ShutdownMethod=typeof(MassHarvest).GetMethod("ShutdownWorld",StaticFlags);
        static readonly MethodInfo ClearMethod=typeof(MassHarvest).GetMethod("ClearWorld",StaticFlags);
        static readonly MethodInfo HintMethod=typeof(MassHarvest).GetMethod("HoverHint",StaticFlags);
        static readonly MethodInfo HoverMethod=typeof(MassHarvest).GetMethod("Hover",StaticFlags);
        static readonly MethodInfo PowerMethod=typeof(MassHarvest).GetMethod("SuppressGuardianPower",StaticFlags);
        static readonly FieldInfo TrackedField=typeof(MassHarvest).GetField("Tracked",StaticFlags);
        static readonly FieldInfo PendingField=typeof(MassHarvest).GetField("PendingPicks",StaticFlags);
        static readonly FieldInfo CachedHintField=typeof(MassHarvest).GetField("cachedHint",StaticFlags);
        static int assertions;

        static void Check(bool condition,string message){
            if(!condition) throw new Exception("Assertion failed: "+message);
            assertions++;
        }

        static HashSet<Pickable> TrackedSet(){return (HashSet<Pickable>)TrackedField.GetValue(null);}
        static Dictionary<Pickable,float> PendingMap(){return (Dictionary<Pickable,float>)PendingField.GetValue(null);}

        static void CallTrack(Pickable p,ZNetView view){TrackMethod.Invoke(null,new object[]{p,view});}
        static void CallSetPicked(Pickable p,bool picked){
            p.SetPicked(picked);
            ClearPendingMethod.Invoke(null,new object[]{p});
        }
        static void CallShutdown(ZNetScene scene){ShutdownMethod.Invoke(null,new object[]{scene});}
        static void CallClear(ZNetScene scene){ClearMethod.Invoke(null,new object[]{scene});}
        static void CallHover(Player p){HoverMethod.Invoke(null,new object[]{p});}
        static bool CallPower(Player p){return (bool)PowerMethod.Invoke(null,new object[]{p});}
        static string CallHint(Pickable p,ZNetView view,bool picked,int enabled,string result){
            var args=new object[]{p,view,picked,enabled,result};
            HintMethod.Invoke(null,args);
            return (string)args[4];
        }

        static Player ResetEnv(){
            var scene=new GameObject("ZNetScene").AddComponent<ZNetScene>();
            ZNetScene.instance=scene;
            CallClear(scene);
            Plugin.MassHarvest=true;
            Plugin.MassHarvestSameTypeOnly=true;
            Plugin.MassHarvestRange=6f;
            Plugin.DepositKey=KeyCode.F;
            Plugin.inputAllowed=true;
            Plugin.Log.errors.Clear();
            BuildCamera.Active=false;
            InventoryGui.visible=false;
            BuildChests.wardRule=null;
            ZInput.pressed=KeyCode.None;
            Time.unscaledTime=10f;
            Time.frameCount=1;
            Diagnostics.events.Clear();
            var player=new GameObject("Player").AddComponent<Player>();
            Player.m_localPlayer=player;
            return player;
        }

        static Pickable MakePickable(string prefab,string itemName,Vector3 pos,int prefabHash=101,
            bool track=true,bool picked=false,bool pickedLocal=false,int enabled=1,
            float aggravate=0f,bool tarPrevents=false,bool inTar=false,bool cacheFloating=false,
            Skills.SkillType skill=Skills.SkillType.Farming,bool harvestable=false,bool hasOwner=true){
            var go=new GameObject(prefab);
            go.transform.position=pos;
            var view=go.AddComponent<ZNetView>();
            view.data.prefab=prefabHash;
            view.hasOwner=hasOwner;
            Floating floating=null;
            if(inTar || cacheFloating){
                floating=go.AddComponent<Floating>();
                floating.inTar=inTar;
            }
            var pickable=go.AddComponent<Pickable>();
            pickable.m_itemPrefab=itemName!=null?new GameObject(itemName):null;
            pickable.m_aggravateRange=aggravate;
            pickable.m_tarPreventsPicking=tarPrevents;
            pickable.m_pickRaiseSkill=skill;
            pickable.m_harvestable=harvestable;
            pickable.Configure(view,picked,pickedLocal,enabled,cacheFloating?floating:null);
            if(track) CallTrack(pickable,view);
            return pickable;
        }

        static void PressHover(Player player,GameObject hover){
            player.hovered=hover;
            ZInput.pressed=Plugin.DepositKey;
            CallHover(player);
            ZInput.pressed=KeyCode.None;
        }

        static void TestTrackingAndSceneCleanup(){
            var player=ResetEnv();
            var badNoView=MakePickable("Pickable_Carrot","Carrot",new Vector3(0,0,0),10,false);
            CallTrack(null,badNoView.View);
            CallTrack(badNoView,null);
            badNoView.View.data=null;
            CallTrack(badNoView,badNoView.View);
            Check(TrackedSet().Count==0,"invalid views and nulls are not tracked");

            var a=MakePickable("Pickable_Carrot","Carrot",new Vector3(0,0,0),10);
            var b=MakePickable("Pickable_Carrot","Carrot",new Vector3(1,0,0),10);
            CallTrack(a,a.View);
            Check(TrackedSet().Count==2,"valid pickables tracked once each");

            // Destroyed entry pruned lazily during scan.
            UnityEngine.Object.Destroy(b);
            PressHover(player,a.gameObject);
            Check(TrackedSet().Count==1 && TrackedSet().Contains(a),"dead entry pruned during scan");

            // Threshold pruning during Track when crossing PruneBase (512).
            CallClear(ZNetScene.instance);
            var batch=new List<Pickable>();
            for(int i=0;i<512;i++) batch.Add(MakePickable("Pickable_Carrot","Carrot",new Vector3(i,0,0),10));
            Check(TrackedSet().Count==512,"512 pickables tracked");
            for(int i=0;i<100;i++) UnityEngine.Object.Destroy(batch[i]);
            MakePickable("Pickable_Carrot","Carrot",new Vector3(600,0,0),10);
            Check(TrackedSet().Count==413,"threshold prune clears destroyed pickables on Track");

            // Stale secondary ZNetScene OnDestroy does not clear active scene.
            var otherScene=new GameObject("OtherScene").AddComponent<ZNetScene>();
            CallClear(otherScene);
            Check(TrackedSet().Count==413,"foreign ZNetScene OnDestroy ignored");

            // Active ZNetScene Shutdown clears everything.
            CallShutdown(ZNetScene.instance);
            Check(TrackedSet().Count==0,"ZNetScene.Shutdown clears tracked pickables");

            // Active ZNetScene OnDestroy clears everything.
            MakePickable("Pickable_Carrot","Carrot",new Vector3(0,0,0),10);
            CallClear(ZNetScene.instance);
            Check(TrackedSet().Count==0,"ZNetScene.OnDestroy clears tracked pickables");
        }

        static void TestHoverPrompt(){
            ResetEnv();
            var carrot=MakePickable("Pickable_Carrot","Carrot",new Vector3(0,0,0),10);
            string expected="Carrot\n[E] Pick\n[<color=yellow><b>F</b></color>] Harvest nearby";
            string first=CallHint(carrot,carrot.View,false,1,"Carrot\n[E] Pick");
            Check(first==expected,"appends formatted F prompt");
            object cachedF=CachedHintField.GetValue(null);
            string second=CallHint(carrot,carrot.View,false,1,"Carrot\n[E] Pick");
            Check(second==expected && ReferenceEquals(cachedF,CachedHintField.GetValue(null)),"caches hint by KeyCode");

            Plugin.DepositKey=KeyCode.G;
            string changed=CallHint(carrot,carrot.View,false,1,"Carrot\n[E] Pick");
            Check(changed.EndsWith("\n[<color=yellow><b>G</b></color>] Harvest nearby"),"updates cache when key changes");

            Plugin.DepositKey=KeyCode.F;
            Plugin.MassHarvest=false;
            Check(CallHint(carrot,carrot.View,false,1,"Base")=="Base","suppressed when MassHarvest disabled");
            Plugin.MassHarvest=true;
            Plugin.DepositKey=KeyCode.None;
            Check(CallHint(carrot,carrot.View,false,1,"Base")=="Base","suppressed when DepositKey is None");
            Plugin.DepositKey=KeyCode.F;
            Check(CallHint(carrot,carrot.View,false,1,"")=="","suppressed when result is empty");
            Check(CallHint(carrot,carrot.View,false,1,null)==null,"suppressed when result is null");
            Check(CallHint(null,carrot.View,false,1,"Base")=="Base","suppressed when pickable is null");
            Check(CallHint(carrot,carrot.View,true,1,"Base")=="Base","suppressed when picked");
            Check(CallHint(carrot,carrot.View,false,0,"Base")=="Base","suppressed when disabled");
            Check(CallHint(carrot,null,false,1,"Base")=="Base","suppressed when view is null");
            carrot.View.data=null;
            Check(CallHint(carrot,carrot.View,false,1,"Base")=="Base","suppressed when view is invalid");
            carrot.View.data=new ZDO();
            carrot.View.hasOwner=false;
            Check(CallHint(carrot,carrot.View,false,1,"Base")=="Base","suppressed when unowned");
            carrot.View.hasOwner=true;
            carrot.m_aggravateRange=12f;
            Check(CallHint(carrot,carrot.View,false,1,"Base")=="Base","suppressed when m_aggravateRange > 0");
            carrot.m_aggravateRange=0f;
            // Non-harvestable progression items and null m_itemPrefab never show prompt.
            var egg=MakePickable("Pickable_DragonEgg","DragonEgg",new Vector3(1,0,0),11,true,false,false,1,0f,false,false,false,Skills.SkillType.None);
            var nullItem=MakePickable("Pickable_Empty",null,new Vector3(2,0,0),12);
            Check(CallHint(egg,egg.View,false,1,"Base")=="Base","suppressed for DragonEgg");
            Check(CallHint(nullItem,nullItem.View,false,1,"Base")=="Base","suppressed for null itemPrefab");
            // Vineberry (skill None, in HarvestableItems) and m_harvestable=true show prompt.
            var vine=MakePickable("VineGreen_berries","Vineberry",new Vector3(3,0,0),13,true,false,false,1,0f,false,false,false,Skills.SkillType.None);
            var custom=MakePickable("Pickable_Herb","CustomHerb",new Vector3(4,0,0),14,true,false,false,1,0f,false,false,false,Skills.SkillType.None,true);
            Check(CallHint(vine,vine.View,false,1,"Vine").Contains("Harvest nearby"),"vineberry shows prompt");
            Check(CallHint(custom,custom.View,false,1,"Herb").Contains("Harvest nearby"),"m_harvestable shows prompt");
        }

        static void TestInputGuardsAndNonPickables(){
            var player=ResetEnv();
            var target=MakePickable("Pickable_Carrot","Carrot",new Vector3(0,0,0),200);
            var childCollider=new GameObject("VisualCollider");
            childCollider.transform.parent=target.transform;

            // Key not pressed.
            player.hovered=target.gameObject;
            CallHover(player);
            Check(target.interactCount==0,"ignored without key press");

            // Remote player ignored.
            var remote=new GameObject("Remote").AddComponent<Player>();
            PressHover(remote,target.gameObject);
            Check(target.interactCount==0,"ignored for non-local player");

            // Feature disabled / None key.
            Plugin.MassHarvest=false; PressHover(player,target.gameObject); Plugin.MassHarvest=true;
            Plugin.DepositKey=KeyCode.None; ZInput.pressed=KeyCode.F; CallHover(player); ZInput.pressed=KeyCode.None; Plugin.DepositKey=KeyCode.F;
            Check(target.interactCount==0,"ignored when disabled or None key");

            // UI, BuildCamera, CameraInputAllowed, Dead block without eating GPower.
            InventoryGui.visible=true; PressHover(player,target.gameObject); InventoryGui.visible=false;
            BuildCamera.Active=true; PressHover(player,target.gameObject); BuildCamera.Active=false;
            Plugin.inputAllowed=false; PressHover(player,target.gameObject); Plugin.inputAllowed=true;
            player.dead=true; PressHover(player,target.gameObject); player.dead=false;
            Check(target.interactCount==0 && CallPower(player),"ignored under UI/dead without eating GPower");

            // Attacking or dodging while hovering a harvestable plant consumes F so GPower never misfires.
            Time.frameCount=20;
            player.attacking=true; PressHover(player,target.gameObject); player.attacking=false;
            Check(target.interactCount==0 && !CallPower(player),"attacking on harvestable consumes F");
            Time.frameCount=21;
            player.dodging=true; PressHover(player,target.gameObject); player.dodging=false;
            Check(target.interactCount==0 && !CallPower(player),"dodging on harvestable consumes F");
            Time.frameCount=22;

            // Non-pickable hover (chest / empty air) ignored cleanly.
            PressHover(player,null);
            PressHover(player,new GameObject("piece_chest_wood"));
            Check(target.interactCount==0 && CallPower(player),"non-pickable hover ignored and does not suppress GPower");

            // Ineligible targets (aggravate / unowned / disabled / non-harvestable) do not trigger or consume GPower.
            target.m_aggravateRange=5f; PressHover(player,target.gameObject); target.m_aggravateRange=0f;
            target.View.hasOwner=false; PressHover(player,target.gameObject); target.View.hasOwner=true;
            var egg=MakePickable("Pickable_DragonEgg","DragonEgg",new Vector3(45,0,0),202,true,false,false,1,0f,false,false,false,Skills.SkillType.None);
            PressHover(player,egg.gameObject);
            Check(target.interactCount==0 && egg.interactCount==0 && CallPower(player),"ineligible targets do not trigger");

            // Advertised harvestable blocked by ward or tar DOES consume F (suppresses GPower) and gives feedback.
            Time.frameCount=30;
            BuildChests.wardRule=(p,pos)=>false;
            PressHover(player,target.gameObject);
            BuildChests.wardRule=null;
            Check(target.interactCount==0 && !CallPower(player) && player.messages.Last()=="No access",
                "ward-blocked target consumes F and reports No access");

            Time.frameCount=31;
            var tarTarget=MakePickable("Pickable_Carrot","Carrot",new Vector3(50,0,0),201,true,false,false,1,0f,true,true,false);
            PressHover(player,tarTarget.gameObject);
            Check(tarTarget.interactCount==0 && !CallPower(player) && player.messages.Last()=="Too deep in tar",
                "tar-stuck target consumes F and reports Too deep in tar");
            player.messages.Clear();

            // Child collider resolves parent Pickable and suppresses local GPower on same frame only.
            Time.frameCount=42;
            PressHover(player,childCollider);
            Check(target.interactCount==1,"child collider resolves GetComponentInParent<Pickable>");
            Check(!CallPower(player),"suppresses local StartGuardianPower on consumed frame");
            Check(CallPower(remote),"does not suppress remote StartGuardianPower");
            Time.frameCount=43;
            Check(CallPower(player),"allows local StartGuardianPower on next frame");
        }

        static void TestRegrowthAndPendingGuard(){
            var player=ResetEnv();
            // Regrown pickable retains m_pickedLocal=true after SetPicked(false); must remain promptable and harvestable.
            var bush=MakePickable("RaspberryBush","Raspberry",new Vector3(0,0,0),250,true,false,true);
            Check(CallHint(bush,bush.View,false,1,"Bush").Contains("Harvest nearby"),"regrown pickable shows prompt");
            bush.keepPickedOnInteract=true;
            PressHover(player,bush.gameObject);
            Check(bush.interactCount==1,"regrown pickable harvests on F");
            // Pending guard blocks immediate double-pick, hides prompt, and consumes F until SetPicked or 1.5s TTL expires.
            Time.unscaledTime+=0.5f;
            Time.frameCount=60;
            Check(CallHint(bush,bush.View,false,1,"Bush")=="Bush","pending pick suppresses prompt");
            PressHover(player,bush.gameObject);
            Check(bush.interactCount==1 && !CallPower(player),"pending pick blocks re-harvest and consumes F");
            // SetPicked clears pending immediately.
            CallSetPicked(bush,false);
            Check(CallHint(bush,bush.View,false,1,"Bush").Contains("Harvest nearby"),"SetPicked clears pending guard");
            Time.frameCount=61;
            PressHover(player,bush.gameObject);
            Check(bush.interactCount==2,"harvests again once SetPicked cleared pending");
            // Without SetPicked, pending expires after 1.5s TTL.
            Time.unscaledTime+=1.6f;
            Check(CallHint(bush,bush.View,false,1,"Bush").Contains("Harvest nearby"),"pending expires after 1.5s");
            PressHover(player,bush.gameObject);
            Check(bush.interactCount==3,"harvests after pending TTL expiry");
            // Dead and expired PendingPicks entries are pruned on next Harvest.
            var doomed=MakePickable("RaspberryBush","Raspberry",new Vector3(10,0,0),251);
            doomed.keepPickedOnInteract=true;
            Time.unscaledTime+=1f;
            PressHover(player,doomed.gameObject);
            UnityEngine.Object.Destroy(doomed);
            var fresh=MakePickable("Pickable_Carrot","Carrot",new Vector3(30,0,0),252);
            Time.unscaledTime+=2f;
            PressHover(player,fresh.gameObject);
            Check(!PendingMap().ContainsKey(doomed) && !PendingMap().ContainsKey(bush),"dead and expired pending entries pruned on Harvest");
        }

        static void TestSameTypeAndAllTypes(){
            var player=ResetEnv();
            // Same itemPrefab name across different prefab names (e.g. planted vs wild barley).
            var target=MakePickable("Pickable_Barley","Barley",new Vector3(0,0,0),301);
            var wild=MakePickable("Pickable_Barley_Wild","Barley",new Vector3(2,0,0),302);
            var carrot=MakePickable("Pickable_Carrot","Carrot",new Vector3(1,0,0),303);
            var nullItem=MakePickable("Pickable_Custom(Clone)",null,new Vector3(1,0,1),304);
            PressHover(player,target.gameObject);
            Check(target.interactCount==1 && wild.interactCount==1,"same m_itemPrefab.name matched across prefabs");
            Check(carrot.interactCount==0 && nullItem.interactCount==0,"different item or missing itemPrefab skipped");

            // MassHarvestSameTypeOnly = false harvests all harvestables while excluding progression/placed items.
            Time.unscaledTime+=1f;
            Plugin.MassHarvestSameTypeOnly=false;
            var mixA=MakePickable("Pickable_Turnip","Turnip",new Vector3(40,0,0),307);
            var mixB=MakePickable("Pickable_Onion","Onion",new Vector3(42,0,0),308);
            var mixVine=MakePickable("VineGreen_berries","Vineberry",new Vector3(40,0,3),309,true,false,false,1,0f,false,false,false,Skills.SkillType.None);
            var coreStand=MakePickable("Pickable_SurtlingCoreStand","SurtlingCore",new Vector3(41,0,0),310,true,false,false,1,0f,false,false,false,Skills.SkillType.None);
            var stein=MakePickable("Pickable_DvergrStein","Tankard_dvergr",new Vector3(41,0,1),311,true,false,false,1,0f,false,false,false,Skills.SkillType.None);
            var stone=MakePickable("Placeable_Stone","Stone",new Vector3(41,0,2),312,true,false,false,1,0f,false,false,false,Skills.SkillType.None);
            var dvergerTurnip=MakePickable("Pickable_DvergerThing","Turnip",new Vector3(41,0,3),313,true,false,false,1,0f,false,false,false,Skills.SkillType.None);
            PressHover(player,mixA.gameObject);
            Check(mixA.interactCount==1 && mixB.interactCount==1 && mixVine.interactCount==1,"all-types mode harvests crops and vineberries");
            Check(coreStand.interactCount==0 && stein.interactCount==0 && stone.interactCount==0 && dvergerTurnip.interactCount==0,
                "non-harvestable progression/placed/non-farming items excluded");
        }

        static void TestSpatialBounds(){
            var player=ResetEnv();
            Plugin.MassHarvestRange=6f;
            var origin=MakePickable("Pickable_Carrot","Carrot",new Vector3(0,10,0),401);
            var horizEdge=MakePickable("Pickable_Carrot","Carrot",new Vector3(6f,10,0),401);
            var diagEdge=MakePickable("Pickable_Carrot","Carrot",new Vector3(3.6f,10,4.8f),401);
            var horizOut=MakePickable("Pickable_Carrot","Carrot",new Vector3(6.05f,10,0),401);
            var vertTop=MakePickable("Pickable_Carrot","Carrot",new Vector3(1,13f,0),401);
            var vertBottom=MakePickable("Pickable_Carrot","Carrot",new Vector3(1,7f,0),401);
            var vertHighOut=MakePickable("Pickable_Carrot","Carrot",new Vector3(1,13.05f,0),401);
            var vertLowOut=MakePickable("Pickable_Carrot","Carrot",new Vector3(1,6.95f,0),401);

            PressHover(player,origin.gameObject);
            Check(origin.interactCount==1 && horizEdge.interactCount==1 && diagEdge.interactCount==1 &&
                vertTop.interactCount==1 && vertBottom.interactCount==1,"in-bounds horizontal 6m and vertical 3m harvested");
            Check(horizOut.interactCount==0 && vertHighOut.interactCount==0 && vertLowOut.interactCount==0,
                "out-of-bounds horizontal >6m or vertical >3m excluded");
            Check(Diagnostics.events.Count==1 && Diagnostics.events[0].B==5 && Diagnostics.events[0].C==60,
                "telemetry records count=5 and range*10=60");
        }

        static void TestOrderingAndCap(){
            var player=ResetEnv();
            Plugin.MassHarvestRange=10f;
            var order=new List<Pickable>();
            var target=MakePickable("Pickable_Flax","Flax",new Vector3(0,0,0),501);
            target.onInteract=(p,u)=>order.Add(p);
            var overlap=MakePickable("Pickable_Flax","Flax",new Vector3(0,0,0),501);
            overlap.onInteract=(p,u)=>order.Add(p);

            // Spawn 75 neighbors in reverse/mixed distance order to test sorting + 64 cap.
            var neighbors=new List<Pickable>();
            for(int i=75;i>=1;i--){
                float d=i*0.1f;
                var n=MakePickable("Pickable_Flax","Flax",new Vector3(d,0,0),501);
                n.onInteract=(p,u)=>order.Add(p);
                neighbors.Add(n);
            }

            PressHover(player,target.gameObject);
            Check(order.Count==64,"capped at 64 pickables per press");
            Check(ReferenceEquals(order[0],target),"hovered target is always picked first even with overlapping neighbor");
            Check(ReferenceEquals(order[1],overlap),"zero-distance neighbor picked right after target");
            for(int i=2;i<order.Count;i++){
                Check(order[i].transform.position.x>=order[i-1].transform.position.x,"candidates sorted closest-first");
            }
            Check(player.messages.Count==1 && player.messages[0]=="Harvested 64 plants","TopLeft message shows capped count");
            Check(Diagnostics.events.Count==1 && Diagnostics.events[0].B==64 && Diagnostics.events[0].C==100,
                "telemetry records 64 harvested and range*10=100");
        }

        static void TestDebounce(){
            var player=ResetEnv();
            Time.unscaledTime=20f;
            Time.frameCount=100;
            var p1=MakePickable("Pickable_Berry","Raspberry",new Vector3(0,0,0),601);
            var p2=MakePickable("Pickable_Berry","Raspberry",new Vector3(20,0,0),601);
            var p3=MakePickable("Pickable_Berry","Raspberry",new Vector3(40,0,0),601);

            PressHover(player,p1.gameObject);
            Check(p1.interactCount==1,"first harvest runs");

            Time.unscaledTime=20.10f;
            Time.frameCount=101;
            PressHover(player,p2.gameObject);
            Check(p2.interactCount==0 && !CallPower(player),"debounced at +0.10s and suppresses GPower");

            // Double-tapping on the already-picked bush or empty air within debounce also consumes F.
            Time.unscaledTime=20.15f;
            Time.frameCount=105;
            PressHover(player,p1.gameObject);
            Check(p1.interactCount==1 && !CallPower(player),"double-tap on picked bush during debounce consumes F");
            Time.unscaledTime=20.18f;
            Time.frameCount=106;
            PressHover(player,null);
            Check(!CallPower(player),"double-tap after destroyed crop during debounce consumes F");

            Time.unscaledTime=20.24f;
            Time.frameCount=102;
            PressHover(player,p2.gameObject);
            Check(p2.interactCount==0,"still debounced at +0.24s");

            Time.unscaledTime=20.25f;
            Time.frameCount=103;
            PressHover(player,p2.gameObject);
            Check(p2.interactCount==1,"allowed at exact +0.25s");

            Time.unscaledTime=21.0f;
            Time.frameCount=104;
            PressHover(player,p3.gameObject);
            Check(p3.interactCount==1,"allowed after debounce window");
        }

        static void TestTarWardAndAggravate(){
            var player=ResetEnv();
            Plugin.MassHarvestRange=7.5f;
            var target=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(0,0,0),701);
            var okNeighbor=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(1,0,0),701);
            // Tar with cached Floating, tar with lazy GetComponent<Floating>(), non-tar Floating, no Floating, tarPrevents=false.
            var tarCached=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(2,0,0),701,true,false,false,1,0f,true,true,true);
            var tarLazy=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(2.5f,0,0),701,true,false,false,1,0f,true,true,false);
            var dryFloating=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(3,0,0),701,true,false,false,1,0f,true,false,true);
            var noFloating=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(3.5f,0,0),701,true,false,false,1,0f,true,false,false);
            var tarAllowed=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(4,0,0),701,true,false,false,1,0f,false,true,true);
            // Ward-blocked candidate.
            var warded=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(5,0,0),701);
            BuildChests.wardRule=(p,pos)=>pos.x<4.5f;
            // Excluded but NOT counted in skipped: aggravateRange > 0, picked, disabled, unowned, invalid view.
            var dvergr=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(1.5f,0,0),701,true,false,false,1,15f);
            var alreadyPicked=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(1.6f,0,0),701,true,true,false,1);
            var unowned=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(1.7f,0,0),701,true,false,false,1,0f,false,false,false,Skills.SkillType.Farming,false,false);
            var disabled=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(1.8f,0,0),701,true,false,false,0);
            var badView=MakePickable("Pickable_Cloudberry","Cloudberry",new Vector3(1.9f,0,0),701);
            badView.View.data=null;

            PressHover(player,target.gameObject);
            Check(target.interactCount==1 && okNeighbor.interactCount==1 && dryFloating.interactCount==1 &&
                noFloating.interactCount==1 && tarAllowed.interactCount==1,"5 eligible pickables harvested");
            Check(tarCached.interactCount==0 && tarLazy.interactCount==0 && warded.interactCount==0,
                "tar-stuck and ward-blocked pickables excluded");
            Check(dvergr.interactCount==0 && alreadyPicked.interactCount==0 && unowned.interactCount==0 &&
                disabled.interactCount==0 && badView.interactCount==0,"aggravate/picked/unowned/disabled/invalid excluded");
            Check(Diagnostics.events.Count==1,"emits one MassHarvest diagnostic event");
            var ev=Diagnostics.events[0];
            Check(ev.Code==DiagEvent.MassHarvest && ev.A==701 && ev.B==5 && ev.C==75 && ev.D==3,
                "DiagEvent.MassHarvest payload carries prefabHash=701, harvested=5, range10=75, skipped=3");
        }

        static void TestExceptionIsolationAndMessages(){
            var player=ResetEnv();
            // Single harvest (harvested == 1): no TopLeft message, target destroyed during Interact still reports prefab hash.
            var solo=MakePickable("Pickable_Mushroom","Mushroom",new Vector3(0,0,0),801);
            solo.destroyOnInteract=true;
            PressHover(player,solo.gameObject);
            Check(solo.interactCount==1 && player.messages.Count==0,"single harvest shows no TopLeft message");
            Check(Diagnostics.events.Count==1 && Diagnostics.events[0].A==801 && Diagnostics.events[0].B==1,
                "destroyed target preserves pre-read prefab hash");

            // Faulty pickable throws + side-effect marks a later candidate picked before its turn.
            Time.unscaledTime+=1f;
            Diagnostics.events.Clear();
            var p1=MakePickable("Pickable_Carrot","Carrot",new Vector3(20,0,0),802);
            var pBad=MakePickable("Pickable_Carrot","Carrot",new Vector3(21,0,0),802);
            pBad.throwOnInteract=true;
            var pSideEffect=MakePickable("Pickable_Carrot","Carrot",new Vector3(22,0,0),802);
            var p3=MakePickable("Pickable_Carrot","Carrot",new Vector3(23,0,0),802);
            p1.onInteract=(p,u)=>{ pSideEffect.Picked=true; };

            PressHover(player,p1.gameObject);
            Check(p1.interactCount==1 && p3.interactCount==1,"exception on pBad does not abort p3");
            Check(pSideEffect.interactCount==0,"re-check skips candidate already marked picked during loop");
            Check(Plugin.Log.errors.Count==1,"exception logged once");
            Check(CallHint(pBad,pBad.View,false,1,"Carrot").Contains("Harvest nearby"),"failed pickable cleared from pending");
            Check(player.messages.Count==1 && player.messages[0]=="Harvested 2 plants","TopLeft message shown when harvested > 1");
            Check(Diagnostics.events.Count==1 && Diagnostics.events[0].A==802 && Diagnostics.events[0].B==2 && Diagnostics.events[0].D==0,
                "telemetry records actual harvested=2");
        }

        public static void Run(){
            TestTrackingAndSceneCleanup();
            TestHoverPrompt();
            TestInputGuardsAndNonPickables();
            TestRegrowthAndPendingGuard();
            TestSameTypeAndAllTypes();
            TestSpatialBounds();
            TestOrderingAndCap();
            TestDebounce();
            TestTarWardAndAggravate();
            TestExceptionIsolationAndMessages();
            Console.WriteLine("Verified mass harvest with "+assertions+" assertions.");
        }
    }
}
'@

function Assert-VanillaPickableContract([object]$Module) {
    $pickable=$Module.GetType('Pickable')
    if (!$pickable) { throw 'Missing Pickable type' }
    if ($pickable.Methods | Where-Object Name -eq 'OnDestroy') {
        throw 'Unexpected Pickable.OnDestroy found; review tracking hooks'
    }
    foreach ($sig in @(
        'System.Void Pickable::Awake()',
        'System.Void Pickable::SetPicked(System.Boolean)',
        'System.String Pickable::GetHoverText()',
        'System.Boolean Pickable::Interact(Humanoid,System.Boolean,System.Boolean)',
        'System.Boolean Pickable::GetPicked()',
        'System.Int32 Pickable::get_GetEnabled()'
    )) {
        if (!($pickable.Methods | Where-Object FullName -eq $sig)) { throw "Missing vanilla method $sig" }
    }
    $fields=@{
        m_nview='ZNetView'; m_picked='System.Boolean'; m_pickedLocal='System.Boolean'
        m_enabled='System.Int32'; m_floating='Floating'; m_tarPreventsPicking='System.Boolean'
        m_aggravateRange='System.Single'; m_itemPrefab='UnityEngine.GameObject'
        m_pickRaiseSkill='Skills/SkillType'; m_harvestable='System.Boolean'
    }
    foreach ($entry in $fields.GetEnumerator()) {
        $match=@($pickable.Fields | Where-Object { $_.Name -eq $entry.Key -and $_.FieldType.FullName -eq $entry.Value })
        if ($match.Count -ne 1) { throw "Missing or changed Pickable.$($entry.Key) ($($entry.Value))" }
    }
}

function Assert-VanillaSceneAndPlayerContract([object]$Module) {
    foreach ($pair in @(
        @('Floating','System.Boolean Floating::IsInTar()'),
        @('ZNetScene','System.Void ZNetScene::Shutdown()'),
        @('ZNetScene','System.Void ZNetScene::OnDestroy()'),
        @('Player','System.Void Player::UpdateHover()'),
        @('Player','System.Boolean Player::StartGuardianPower()')
    )) {
        $type=$Module.GetType($pair[0])
        if (!($type.Methods | Where-Object FullName -eq $pair[1])) { throw "Missing vanilla method $($pair[1])" }
    }
}

function Invoke-MassHarvestSuite([string]$CoreDir, [string]$DoublesSource) {
    $tempRoot = Join-Path ([IO.Path]::GetTempPath()) ("ValheimQoL-MassHarvest-" + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($tempRoot)
    try {
        $stubFile = Join-Path $tempRoot 'Doubles.cs'
        [IO.File]::WriteAllText($stubFile, $DoublesSource, [Text.Encoding]::UTF8)
        $compileInputs = @(
            (Resolve-Path "$PSScriptRoot\..\src\MassHarvest.cs").Path,
            (Resolve-Path "$PSScriptRoot\..\src\DiagRecord.cs").Path,
            $stubFile
        )
        $compileArgs = @("/reference:$CoreDir\0Harmony.dll", '/nowarn:0649')
        if (Test-Path Function:\Import-CoveredFixture) {
            Import-CoveredFixture -Files $compileInputs -References $compileArgs
        } else {
            $dllPath = Join-Path $tempRoot 'MassHarvestTests.dll'
            $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
            & $csc /nologo /target:library "/out:$dllPath" @compileArgs @compileInputs
            if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE" }
            [void](Import-TestAssembly $dllPath)
        }
    } finally {
        if (Test-Path -LiteralPath $tempRoot) { [IO.Directory]::Delete($tempRoot, $true) }
    }
    [ValheimQoL.MassHarvestTests]::Run()
}

$game = Get-ValheimDir
$core = Join-Path $game 'BepInEx\core'
'Mono.Cecil','MonoMod.Utils','0Harmony' | ForEach-Object { [void](Import-TestAssembly (Join-Path $core "$_.dll")) }
$vanilla = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $game 'valheim_Data\Managed\assembly_valheim.dll')).MainModule
Assert-VanillaPickableContract $vanilla
Assert-VanillaSceneAndPlayerContract $vanilla
Invoke-MassHarvestSuite $core $source
