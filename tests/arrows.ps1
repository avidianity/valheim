# Exercise recoverable arrow and bolt tracking, surface classification,
# spawn positioning, multiplayer ownership guards, and failure isolation.
$ErrorActionPreference='Stop'
$source=@'
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Item = ValheimQoL.ItemDrop.ItemData;

namespace HarmonyLib {
    class HarmonyPatch:Attribute { public HarmonyPatch(params object[] args){} }
    class HarmonyPrefix:Attribute {}
    class HarmonyPostfix:Attribute {}
    class HarmonyFinalizer:Attribute {}
}
namespace UnityEngine {
    public struct Vector2i {
        public int x,y;
        public static readonly Vector2i zero=new Vector2i();
        public Vector2i(int a,int b){x=a;y=b;}
        public override bool Equals(object o){return o is Vector2i && ((Vector2i)o).x==x && ((Vector2i)o).y==y;}
        public override int GetHashCode(){return x*31+y;}
    }
    public struct Vector3 {
        public float x,y,z;
        public static readonly Vector3 zero=new Vector3(0,0,0);
        public static readonly Vector3 up=new Vector3(0,1,0);
        public Vector3(float a,float b,float c){x=a;y=b;z=c;}
        public float sqrMagnitude { get { return x*x+y*y+z*z; } }
        public Vector3 normalized {
            get {
                float m=(float)Math.Sqrt(sqrMagnitude);
                return m>1e-5f?new Vector3(x/m,y/m,z/m):zero;
            }
        }
        public static Vector3 operator +(Vector3 a,Vector3 b){return new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);}
        public static Vector3 operator -(Vector3 a){return new Vector3(-a.x,-a.y,-a.z);}
        public static Vector3 operator *(Vector3 a,float s){return new Vector3(a.x*s,a.y*s,a.z*s);}
        public static float Dot(Vector3 a,Vector3 b){return a.x*b.x+a.y*b.y+a.z*b.z;}
    }
    public struct Quaternion {
        public float x,y,z;
        public static Quaternion Euler(float a,float b,float c){return new Quaternion{x=a,y=b,z=c};}
    }
    public static class Application { public static bool isBatchMode; }
    public static class Random {
        public static float nextValue=0.1f;
        public static float nextRange=45f;
        public static float value { get { return nextValue; } }
        public static float Range(float min,float max){return nextRange;}
    }
    public class Object {
        public string name="";
        public static implicit operator bool(Object o){return o!=null;}
    }
    public class GameObject:Object {
        public bool active=true;
        public readonly Dictionary<Type,object> components=new Dictionary<Type,object>();
        public GameObject(string label=""){name=label;}
        public T AddComponent<T>(T c) where T:class {
            components[typeof(T)]=c;
            var comp=c as Component;
            if(comp!=null) comp.gameObject=this;
            return c;
        }
        public T GetComponent<T>() where T:class {
            if(!active) return null;
            object c;
            if(components.TryGetValue(typeof(T),out c)) return (T)c;
            foreach(var kv in components) if(kv.Value is T) return (T)kv.Value;
            return null;
        }
    }
    public class Component:Object {
        public GameObject gameObject=new GameObject();
        public T GetComponent<T>() where T:class { return gameObject.GetComponent<T>(); }
    }
    public class Collider:Component {
        public GameObject hitRoot;
    }
}
namespace ValheimQoL {
    [Flags] public enum ProjectileType { None=0, Physical=1, Arrow=2, Bolt=4 }
    public enum LiquidType { Water, Tar }
    public enum DestructibleType { Default, Tree }
    public interface IHitProjectile {}
    public class ArcheryTarget:Component,IHitProjectile {}
    public class Character:Component {
        public static bool interior;
        public static bool InInterior(Vector3 p){return interior;}
    }
    public class Humanoid:Character {}
    public class Player:Humanoid {
        public static Player m_localPlayer;
    }
    public class Heightmap:Component {}
    public class TreeBase:Component {}
    public class TreeLog:Component {}
    public class Destructible:Component { public DestructibleType m_destructibleType; }
    public class WearNTear:Component {
        public enum MaterialType { Wood, Stone, Iron, HardWood, Marble, Ashstone, Ancient, Timberwood }
        public MaterialType m_materialType;
    }
    public class ZNetView:Component {
        public bool valid=true,owner=true;
        public bool IsValid(){return valid;}
        public bool IsOwner(){return owner;}
    }
    public class ZNetScene:UnityEngine.Object {
        public static ZNetScene instance=new ZNetScene();
        public readonly List<GameObject> destroyed=new List<GameObject>();
        public void Destroy(GameObject go){destroyed.Add(go);}
    }
    public class ZDOMan { public static ZDOMan instance=new ZDOMan(); }
    public class ZNet:UnityEngine.Object { public static ZNet instance=new ZNet(); }
    public class ObjectDB:UnityEngine.Object { public static ObjectDB instance=new ObjectDB(); }
    public class ZoneSystem:UnityEngine.Object {
        public static ZoneSystem instance=new ZoneSystem();
        public bool lava;
        public bool hasGroundHeight;
        public float groundHeight;
        public bool IsLava(Vector3 p,bool defaultValue=false){return lava;}
        public bool GetGroundHeight(Vector3 p,out float height){height=groundHeight;return hasGroundHeight;}
    }
    public static class Floating {
        public static float waterLevel=-100f;
        public static float tarLevel=-100f;
        public static bool throwOnQuery;
        public static float GetLiquidLevel(Vector3 p,float waveFactor,LiquidType type){
            if(throwOnQuery) throw new InvalidOperationException("liquid fault");
            return type==LiquidType.Tar?tarLevel:waterLevel;
        }
    }
    public class ItemDrop:Component {
        public class SharedData {
            public ItemData.ItemType m_itemType=ItemData.ItemType.Ammo;
            public string m_ammoType="$ammo_arrows";
        }
        public class ItemData {
            public enum ItemType { None, Material, Weapon, Ammo=9 }
            public SharedData m_shared=new SharedData();
            public GameObject m_dropPrefab;
            public bool m_equipped;
            public int m_stack=1;
            public Vector2i m_gridPos=Vector2i.zero;
            public bool m_cheated;
            public int m_quality=1;
            public ItemData Clone(){
                return new ItemData {
                    m_shared=m_shared,
                    m_dropPrefab=m_dropPrefab,
                    m_equipped=m_equipped,
                    m_stack=m_stack,
                    m_gridPos=m_gridPos,
                    m_cheated=m_cheated,
                    m_quality=m_quality
                };
            }
        }
        public struct DropRecord {
            public ItemData item;
            public int amount;
            public Vector3 pos;
            public Quaternion rot;
        }
        public static readonly List<DropRecord> drops=new List<DropRecord>();
        public static bool throwOnDrop,returnNullDrop;
        public static ItemDrop DropItem(ItemData item,int amount,Vector3 pos,Quaternion rot){
            if(throwOnDrop) throw new InvalidOperationException("drop fault");
            if(returnNullDrop) return null;
            drops.Add(new DropRecord{item=item,amount=amount,pos=pos,rot=rot});
            return new ItemDrop();
        }
    }
    public class Attack {}
    public class Projectile:Component {
        public ProjectileType m_type=ProjectileType.Arrow;
        public bool m_respawnItemOnHit;
        public ItemDrop.ItemData m_spawnItem;
        public static GameObject FindHitObject(Collider c){if(c==null)throw new NullReferenceException();return c.hitRoot;}
    }
    static class FeatureHandshake { public static bool RecoverableArrowsAllowed=true; }
    static class Plugin {
        public static LogSink Log=new LogSink();
    }
    class LogSink {
        public readonly List<object> errors=new List<object>();
        public void LogError(object e){errors.Add(e);}
    }
    static class Diagnostics {
        public static readonly List<DiagEvent> events=new List<DiagEvent>();
        public static readonly Dictionary<DiagEvent,int[]> samples=new Dictionary<DiagEvent,int[]>();
        public static readonly Dictionary<DiagEvent,int[]> tallies=new Dictionary<DiagEvent,int[]>();
        public static void Count(DiagEvent code){events.Add(code);}
        public static void Event(DiagEvent code,params int[] args){events.Add(code);samples[code]=args;}
        public static void Tally(DiagEvent code,int bucket,int amount=1){
            int[] buckets;
            if(!tallies.TryGetValue(code,out buckets)){buckets=new int[4];tallies[code]=buckets;}
            buckets[bucket]+=amount;
        }
    }
}
'@ + "`n#line 1 `"$PSScriptRoot\..\src\DiagRecord.cs`"`n" +
    ((Get-Content -Raw "$PSScriptRoot\..\src\DiagRecord.cs") -replace '^using System;', '') +
    "`n#line 7 `"$PSScriptRoot\..\src\RecoverableArrows.cs`"`n" +
    ((Get-Content -Raw "$PSScriptRoot\..\src\RecoverableArrows.cs") -replace '(?s)^.*?namespace ValheimQoL', 'namespace ValheimQoL') +
@'
#line default
namespace ValheimQoL {
    public static class ArrowTests {
        static int assertions;
        static readonly BindingFlags Flags=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
        static void Check(bool ok,string label){
            if(!ok) throw new Exception(label);
            assertions++;
        }
        static MethodInfo Method(string name){ return typeof(RecoverableArrows).GetMethod(name,Flags); }
        static void CallRecord(Attack atk,ItemDrop.ItemData ammo,Humanoid ch,bool res){
            Method("RecordAmmo").Invoke(null,new object[]{atk,ammo,ch,res});
        }
        static object CallBegin(Attack atk){
            var args=new object[]{atk,null};
            Method("BeginBurst").Invoke(null,args);
            return args[1];
        }
        static void CallEnd(object state){ Method("EndBurst").Invoke(null,new object[]{state}); }
        static void CallTrack(Projectile p){ Method("TrackPrimary").Invoke(null,new object[]{p}); }
        static object CallBefore(Projectile p,Collider c,Vector3 pt,bool water,ZNetView v,Character owner,bool didHit){
            var args=new object[]{p,c,pt,water,v,owner,didHit,null};
            Method("BeforeHit").Invoke(null,args);
            return args[7];
        }
        static void CallAfter(Projectile p,Vector3 pt,Vector3 normal,ZNetView v,Vector3 vel,bool didHit,object state){
            Method("AfterHit").Invoke(null,new object[]{p,pt,normal,v,vel,didHit,state});
        }
        static ItemDrop.ItemData MakeAmmo(string prefabName,string ammoType="$ammo_arrows",
            ItemDrop.ItemData.ItemType kind=ItemDrop.ItemData.ItemType.Ammo,bool withItemDrop=true){
            var go=new GameObject(prefabName);
            if(withItemDrop) go.AddComponent(new ItemDrop());
            return new ItemDrop.ItemData {
                m_dropPrefab=go,
                m_shared=new ItemDrop.SharedData{m_itemType=kind,m_ammoType=ammoType},
                m_equipped=true,
                m_stack=20,
                m_gridPos=new Vector2i(3,2),
                m_cheated=true,
                m_quality=2
            };
        }
        static Projectile FireArrow(Player local,ItemDrop.ItemData ammo,ProjectileType ptype=ProjectileType.Arrow){
            var atk=new Attack();
            CallRecord(atk,ammo,local,true);
            var st=CallBegin(atk);
            var proj=new GameObject("proj").AddComponent(new Projectile{m_type=ptype});
            CallTrack(proj);
            CallEnd(st);
            return proj;
        }
        static void ResetEnv(){
            Application.isBatchMode=false;
            FeatureHandshake.RecoverableArrowsAllowed=true;
            Floating.waterLevel=-100f;
            Floating.tarLevel=-100f;
            Floating.throwOnQuery=false;
            Character.interior=false;
            ZoneSystem.instance=new ZoneSystem();
            ZNetScene.instance=new ZNetScene();
            ZDOMan.instance=new ZDOMan();
            ZNet.instance=new ZNet();
            ObjectDB.instance=new ObjectDB();
            ItemDrop.drops.Clear();
            ItemDrop.throwOnDrop=false;
            ItemDrop.returnNullDrop=false;
            Diagnostics.events.Clear();
            Diagnostics.samples.Clear();
            Diagnostics.tallies.Clear();
            Plugin.Log.errors.Clear();
            UnityEngine.Random.nextValue=0.1f;
        }
        public static void Run(){
            ResetEnv();
            var local=Player.m_localPlayer=new GameObject("Local").AddComponent(new Player());
            var enemy=new GameObject("Enemy").AddComponent(new Humanoid());

            // 1. Surface chance table
            Check(Math.Abs(RecoverableArrows.Chance(RecoverableArrows.Surface.Ground)-0.90f)<1e-5f,"ground 90%");
            Check(Math.Abs(RecoverableArrows.Chance(RecoverableArrows.Surface.Wood)-0.80f)<1e-5f,"wood 80%");
            Check(Math.Abs(RecoverableArrows.Chance(RecoverableArrows.Surface.Creature)-0.60f)<1e-5f,"creature 60%");
            Check(Math.Abs(RecoverableArrows.Chance(RecoverableArrows.Surface.Water)-0.50f)<1e-5f,"water 50%");
            Check(Math.Abs(RecoverableArrows.Chance(RecoverableArrows.Surface.Stone)-0.25f)<1e-5f,"stone 25%");
            Check(RecoverableArrows.Chance(RecoverableArrows.Surface.None)==0f,"none 0%");

            // 2. Eligibility filters: FishingBait, FireArrow, non-ammo, null prefab, enemy, batchMode, handshake
            var woodArrow=MakeAmmo("ArrowWood");
            var bolt=MakeAmmo("BoltBone","$ammo_bolts");
            var fireArrow=MakeAmmo("ArrowFire");
            var bait=MakeAmmo("FishingBait","$ammo_fishingbait");
            var spear=MakeAmmo("SpearFlint","$ammo_arrows",ItemDrop.ItemData.ItemType.Weapon);
            var noPrefab=MakeAmmo("ArrowWood"); noPrefab.m_dropPrefab=null;

            var groundGo=new GameObject("terrain"); groundGo.AddComponent(new Heightmap());
            var groundCol=new Collider{hitRoot=groundGo};
            foreach(var bad in new[]{fireArrow,bait,spear,noPrefab,null}){
                var p=FireArrow(local,bad);
                var v=new ZNetView();
                var st=CallBefore(p,groundCol,new Vector3(0,1,0),false,v,local,false);
                CallAfter(p,new Vector3(0,1,0),Vector3.up,v,new Vector3(0,-10,0),true,st);
                Check(ItemDrop.drops.Count==0 && Diagnostics.events.Count==0,"ineligible ammo ignored");
            }
            // EndBurst clears unconsumed firing state (e.g. exception or zero eligible projectiles)
            var orphanAtk=new Attack();
            CallRecord(orphanAtk,woodArrow,local,true);
            var orphanSt=CallBegin(orphanAtk);
            CallEnd(orphanSt);
            var unrelated=new GameObject("unrel").AddComponent(new Projectile{m_type=ProjectileType.Arrow});
            CallTrack(unrelated);
            var hsUnrel=CallBefore(unrelated,groundCol,Vector3.zero,false,new ZNetView(),local,false);
            Check(!IsTracked(hsUnrel),"EndBurst cleared unconsumed firing state");
            // Enemy archer & null local player & failed UseAmmo & batchMode & handshake off
            var atk=new Attack();
            CallRecord(atk,woodArrow,local,false);
            Application.isBatchMode=true; CallRecord(atk,woodArrow,local,true); Application.isBatchMode=false;
            FeatureHandshake.RecoverableArrowsAllowed=false; CallRecord(atk,woodArrow,local,true); FeatureHandshake.RecoverableArrowsAllowed=true;
            CallRecord(atk,woodArrow,enemy,true);
            Player.m_localPlayer=null; CallRecord(atk,woodArrow,null,true); Player.m_localPlayer=local;
            var s0=CallBegin(atk);
            var untracked=new GameObject("u").AddComponent(new Projectile());
            CallTrack(untracked);
            CallEnd(s0);
            var view=new ZNetView();
            var hs0=CallBefore(untracked,new Collider{hitRoot=new GameObject("g")},Vector3.zero,false,view,local,false);
            CallAfter(untracked,Vector3.zero,Vector3.up,view,new Vector3(0,-1,0),true,hs0);
            Check(ItemDrop.drops.Count==0,"untracked ignored");

            // 3. Hard <= 1:1 conservation: multi-projectile burst & SpawnOnHit & spear/non-arrow ProjectileType
            CallRecord(atk,woodArrow,local,true);
            CallRecord(atk,bolt,local,true); // overwrite same attack cleanly
            var stBurst=CallBegin(atk);
            var spearProj=new GameObject("sp").AddComponent(new Projectile{m_type=ProjectileType.Arrow,m_respawnItemOnHit=true});
            var spawnItemProj=new GameObject("si").AddComponent(new Projectile{m_type=ProjectileType.Arrow,m_spawnItem=woodArrow});
            var baitProj=new GameObject("bp").AddComponent(new Projectile{m_type=ProjectileType.Physical});
            CallTrack(null);
            CallTrack(spearProj);
            CallTrack(spawnItemProj);
            CallTrack(baitProj);
            var primary=new GameObject("p1").AddComponent(new Projectile{m_type=ProjectileType.Bolt|ProjectileType.Physical});
            var extra=new GameObject("p2").AddComponent(new Projectile{m_type=ProjectileType.Bolt});
            CallTrack(primary);
            CallTrack(extra);
            CallEnd(stBurst);
            // Extra projectile must NOT be tracked
            var hsExtra=CallBefore(extra,groundCol,new Vector3(1,2,3),false,view,local,false);
            CallAfter(extra,new Vector3(1,2,3),Vector3.up,view,new Vector3(0,-10,0),true,hsExtra);
            Check(ItemDrop.drops.Count==0,"extra burst projectile not tracked");
            // Primary bolt recovers sanitized copy (m_equipped=false, m_stack=1, m_gridPos=zero, m_cheated=true)
            var hsPrim=CallBefore(primary,groundCol,new Vector3(1,2,3),false,view,local,false);
            CallAfter(primary,new Vector3(1,2,3),Vector3.up,view,new Vector3(0,-10,0),true,hsPrim);
            Check(ItemDrop.drops.Count==1,"primary bolt recovered");
            var dropped=ItemDrop.drops[0].item;
            Check(!dropped.m_equipped && dropped.m_stack==1 && dropped.m_gridPos.Equals(Vector2i.zero) &&
                dropped.m_cheated && dropped.m_quality==2 && dropped.m_dropPrefab.name=="BoltBone","sanitized bolt");
            Check(ZNetScene.instance.destroyed.Count==1 && ZNetScene.instance.destroyed[0]==primary.gameObject,"stuck projectile destroyed");
            Check(Diagnostics.events.Count==1 && Diagnostics.events[0]==DiagEvent.ArrowRecovered,"recovered metric");
            Check(Diagnostics.tallies[DiagEvent.ArrowSurfaceSummary][0]==1,"ground recovery tallied in bucket 0");

            // 4. Pass-through hit (m_didHit == false) preserves tracking until real hit
            ResetEnv();
            var passProj=FireArrow(local,woodArrow);
            var creatureGo=new GameObject("teammate"); creatureGo.AddComponent(new Character());
            var hsPass=CallBefore(passProj,new Collider{hitRoot=creatureGo},Vector3.zero,false,view,local,false);
            CallAfter(passProj,Vector3.zero,Vector3.up,view,new Vector3(0,-10,0),false,hsPass);
            Check(ItemDrop.drops.Count==0 && Diagnostics.events.Count==0,"pass-through skipped");
            UnityEngine.Random.nextValue=0.59f; // creature threshold 60%
            var hsReal=CallBefore(passProj,new Collider{hitRoot=creatureGo},Vector3.zero,false,view,local,false);
            view.valid=false; // creature hit already destroyed projectile before Postfix
            CallAfter(passProj,Vector3.zero,Vector3.up,view,new Vector3(0,-10,0),true,hsReal);
            view.valid=true;
            Check(ItemDrop.drops.Count==1 && ZNetScene.instance.destroyed.Count==0 &&
                Diagnostics.tallies[DiagEvent.ArrowSurfaceSummary][1]==1,"creature hit recovered and tallied in bucket 1");

            // 5. BeforeHit guard branches: batchMode, handshake, didHit, null/invalid/non-owner view, null local, wrong owner
            ResetEnv();
            var gProj=FireArrow(local,woodArrow);
            Application.isBatchMode=true;
            Check(!IsTracked(CallBefore(gProj,groundCol,Vector3.zero,false,view,local,false)),"batchMode guard");
            Application.isBatchMode=false;
            FeatureHandshake.RecoverableArrowsAllowed=false;
            Check(!IsTracked(CallBefore(gProj,groundCol,Vector3.zero,false,view,local,false)),"handshake guard");
            FeatureHandshake.RecoverableArrowsAllowed=true;
            Check(!IsTracked(CallBefore(gProj,groundCol,Vector3.zero,false,view,local,true)),"already didHit guard");
            Check(!IsTracked(CallBefore(gProj,groundCol,Vector3.zero,false,null,local,false)),"null view guard");
            view.valid=false;
            Check(!IsTracked(CallBefore(gProj,groundCol,Vector3.zero,false,view,local,false)),"invalid view guard");
            view.valid=true; view.owner=false;
            Check(!IsTracked(CallBefore(gProj,groundCol,Vector3.zero,false,view,local,false)),"non-owner view guard");
            view.owner=true;
            Player.m_localPlayer=null;
            Check(!IsTracked(CallBefore(gProj,groundCol,Vector3.zero,false,view,null,false)),"null local turret guard");
            Player.m_localPlayer=local;
            Check(!IsTracked(CallBefore(gProj,groundCol,Vector3.zero,false,view,enemy,false)),"wrong owner guard");

            // 6. ArcheryTarget (IHitProjectile on child collider under WearNTear Wood) -> 0%
            // Including pass-through (m_didHit == false) untracking so wall behind target cannot duplicate!
            ResetEnv();
            var targetProj=FireArrow(local,woodArrow);
            var woodParent=new GameObject("targetRoot");
            woodParent.AddComponent(new WearNTear{m_materialType=WearNTear.MaterialType.Wood});
            var targetCol=new GameObject("bull").AddComponent(new Collider{hitRoot=woodParent});
            targetCol.gameObject.AddComponent(new ArcheryTarget());
            var hsTarget=CallBefore(targetProj,targetCol,Vector3.zero,false,view,local,false);
            CallAfter(targetProj,Vector3.zero,Vector3.up,view,new Vector3(0,-10,0),true,hsTarget);
            Check(ItemDrop.drops.Count==0 && Diagnostics.events.Count==1 && Diagnostics.events[0]==DiagEvent.ArrowBroken &&
                Diagnostics.tallies[DiagEvent.ArrowSurfaceSummary][3]==1,"archery target 0% tallied in bucket 3");

            ResetEnv();
            var passTargetProj=FireArrow(local,woodArrow);
            var hsPassTarget=CallBefore(passTargetProj,targetCol,Vector3.zero,false,view,local,false);
            CallAfter(passTargetProj,Vector3.zero,Vector3.up,view,new Vector3(0,-10,0),false,hsPassTarget);
            var hsBehind=CallBefore(passTargetProj,groundCol,Vector3.zero,false,view,local,false);
            CallAfter(passTargetProj,Vector3.zero,Vector3.up,view,new Vector3(0,-10,0),true,hsBehind);
            Check(ItemDrop.drops.Count==0 && Diagnostics.events.Count==0,"IHitProjectile pass-through untracked");

            // 7. ShieldGenerator (!collider && !water) -> 0%
            ResetEnv();
            var shieldProj=FireArrow(local,woodArrow);
            var hsShield=CallBefore(shieldProj,null,Vector3.zero,false,view,local,false);
            CallAfter(shieldProj,Vector3.zero,Vector3.up,view,new Vector3(0,-10,0),true,hsShield);
            Check(ItemDrop.drops.Count==0 && Diagnostics.events[0]==DiagEvent.ArrowBroken,"shield dome 0%");

            // 8. Tar 0%, Exterior shallow water 50% (with seabed clamp), Exterior deep water 0% (surface & seabed), Interior water
            ResetEnv();
            Floating.tarLevel=5f;
            var tarProj=FireArrow(local,woodArrow);
            var hsTar=CallBefore(tarProj,groundCol,new Vector3(0,4.5f,0),false,view,local,false);
            CallAfter(tarProj,new Vector3(0,4.5f,0),Vector3.up,view,new Vector3(0,-5,0),true,hsTar);
            Check(ItemDrop.drops.Count==0 && Diagnostics.events[0]==DiagEvent.ArrowBroken,"tar 0%");

            ResetEnv();
            Floating.waterLevel=5f;
            ZoneSystem.instance.hasGroundHeight=true;
            ZoneSystem.instance.groundHeight=3.6f;
            UnityEngine.Random.nextValue=0.49f;
            var shallowProj=FireArrow(local,woodArrow);
            var hsShallow=CallBefore(shallowProj,groundCol,new Vector3(0,3.4f,0),false,view,local,false);
            CallAfter(shallowProj,new Vector3(0,3.4f,0),new Vector3(0,-1,0),view,new Vector3(0,-5,0),true,hsShallow);
            Check(ItemDrop.drops.Count==1 && Math.Abs(ItemDrop.drops[0].pos.y-3.7f)<1e-4f &&
                Diagnostics.tallies[DiagEvent.ArrowSurfaceSummary][2]==1,"shallow water 50% hit tallied in bucket 2");

            ResetEnv();
            Floating.waterLevel=5f;
            ZoneSystem.instance.hasGroundHeight=true;
            ZoneSystem.instance.groundHeight=3.8f;
            UnityEngine.Random.nextValue=0.49f;
            var shallowSurfaceProj=FireArrow(local,woodArrow);
            var hsShallowSurf=CallBefore(shallowSurfaceProj,null,new Vector3(0,4.9f,0),true,view,local,false);
            CallAfter(shallowSurfaceProj,new Vector3(0,4.9f,0),Vector3.up,view,new Vector3(0,-5,0),true,hsShallowSurf);
            Check(ItemDrop.drops.Count==1 && Plugin.Log.errors.Count==0 &&
                Diagnostics.events.Count==1 && Diagnostics.events[0]==DiagEvent.ArrowRecovered &&
                Diagnostics.tallies[DiagEvent.ArrowSurfaceSummary][2]==1,"shallow water surface hit (null collider) recovers without NRE");

            ResetEnv();
            Floating.waterLevel=5f;
            ZoneSystem.instance.hasGroundHeight=true;
            ZoneSystem.instance.groundHeight=2.0f;
            var deepSurfaceProj=FireArrow(local,woodArrow);
            var hsDeepSurf=CallBefore(deepSurfaceProj,null,new Vector3(0,4.9f,0),true,view,local,false);
            CallAfter(deepSurfaceProj,new Vector3(0,4.9f,0),Vector3.up,view,new Vector3(0,-5,0),true,hsDeepSurf);
            Check(ItemDrop.drops.Count==0 && Diagnostics.events[0]==DiagEvent.ArrowBroken,"deep ocean water surface hit 0%");

            ResetEnv();
            Floating.waterLevel=5f;
            ZoneSystem.instance.hasGroundHeight=false;
            var unknownDepthProj=FireArrow(local,woodArrow);
            var hsUnknown=CallBefore(unknownDepthProj,null,new Vector3(0,4.9f,0),true,view,local,false);
            CallAfter(unknownDepthProj,new Vector3(0,4.9f,0),Vector3.up,view,new Vector3(0,-5,0),true,hsUnknown);
            Check(ItemDrop.drops.Count==0 && Diagnostics.events[0]==DiagEvent.ArrowBroken,"unknown exterior water depth 0%");

            ResetEnv();
            Character.interior=true;
            Floating.waterLevel=5f;
            UnityEngine.Random.nextValue=0.49f;
            var intShallowProj=FireArrow(local,woodArrow);
            var hsIntSh=CallBefore(intShallowProj,groundCol,new Vector3(0,4.2f,0),false,view,local,false);
            CallAfter(intShallowProj,new Vector3(0,4.2f,0),Vector3.up,view,new Vector3(0,-5,0),true,hsIntSh);
            Check(ItemDrop.drops.Count==1,"interior shallow water 50%");

            ResetEnv();
            Character.interior=true;
            Floating.waterLevel=5f;
            var intDeepProj=FireArrow(local,woodArrow);
            var hsIntDp=CallBefore(intDeepProj,groundCol,new Vector3(0,3.0f,0),false,view,local,false);
            CallAfter(intDeepProj,new Vector3(0,3.0f,0),Vector3.up,view,new Vector3(0,-5,0),true,hsIntDp);
            Check(ItemDrop.drops.Count==0 && Diagnostics.events[0]==DiagEvent.ArrowBroken,"interior deep water 0%");

            // 9. Lava 0% outdoors, Ground 90% in interior dungeon even when XZ IsLava==true
            ResetEnv();
            ZoneSystem.instance.lava=true;
            var lavaProj=FireArrow(local,woodArrow);
            var hsLava=CallBefore(lavaProj,groundCol,new Vector3(0,1,0),false,view,local,false);
            CallAfter(lavaProj,new Vector3(0,1,0),Vector3.up,view,new Vector3(0,-5,0),true,hsLava);
            Check(ItemDrop.drops.Count==0 && Diagnostics.events[0]==DiagEvent.ArrowBroken,"lava 0%");

            ResetEnv();
            ZoneSystem.instance.lava=true;
            ZoneSystem.instance.hasGroundHeight=true;
            ZoneSystem.instance.groundHeight=50f;
            Character.interior=true;
            UnityEngine.Random.nextValue=0.89f;
            var dungeonProj=FireArrow(local,woodArrow);
            var hsDungeon=CallBefore(dungeonProj,groundCol,new Vector3(0,10,0),false,view,local,false);
            CallAfter(dungeonProj,new Vector3(0,10,0),Vector3.up,view,new Vector3(0,-5,0),true,hsDungeon);
            Check(ItemDrop.drops.Count==1 && ItemDrop.drops[0].pos.y<11f,"interior floor 90% without exterior clamp");

            // 10. Wood structures (TreeBase deactivated before AfterHit, TreeLog, Destructible.Tree, Wood/HardWood/Timberwood) -> 80%
            var woodTargets=new List<GameObject>();
            var tb=new GameObject("tree"); tb.AddComponent(new TreeBase()); woodTargets.Add(tb);
            var tl=new GameObject("log"); tl.AddComponent(new TreeLog()); woodTargets.Add(tl);
            var dt=new GameObject("stump"); dt.AddComponent(new Destructible{m_destructibleType=DestructibleType.Tree}); woodTargets.Add(dt);
            foreach(var m in new[]{WearNTear.MaterialType.Wood,WearNTear.MaterialType.HardWood,WearNTear.MaterialType.Timberwood}){
                var w=new GameObject(m.ToString()); w.AddComponent(new WearNTear{m_materialType=m}); woodTargets.Add(w);
            }
            foreach(var wt in woodTargets){
                ResetEnv();
                UnityEngine.Random.nextValue=0.79f;
                var wp=FireArrow(local,woodArrow);
                var hsW=CallBefore(wp,new Collider{hitRoot=wt},Vector3.zero,false,view,local,false);
                if(wt==tb) wt.active=false; // simulate synchronous SetActive(false) on felled tree
                CallAfter(wp,Vector3.zero,Vector3.up,view,new Vector3(0,-5,0),true,hsW);
                wt.active=true;
                Check(ItemDrop.drops.Count==1,"wood 80% for "+wt.name);
            }

            // 11. Stone / fallback / null FindHitObject -> 25%
            var stoneCols=new[]{
                new Collider{hitRoot=null},
                new Collider{hitRoot=new GameObject("rock")},
                new Collider{hitRoot=MakeDestructible(DestructibleType.Default)},
                new Collider{hitRoot=MakeWearNTear(WearNTear.MaterialType.Stone)}
            };
            foreach(var sc in stoneCols){
                ResetEnv();
                UnityEngine.Random.nextValue=0.24f;
                var sp=FireArrow(local,woodArrow);
                var hsS=CallBefore(sp,sc,Vector3.zero,false,view,local,false);
                CallAfter(sp,Vector3.zero,Vector3.up,view,new Vector3(0,-5,0),true,hsS);
                Check(ItemDrop.drops.Count==1,"stone 25% hit");
                ResetEnv();
                UnityEngine.Random.nextValue=0.25f;
                var sp2=FireArrow(local,woodArrow);
                var hsS2=CallBefore(sp2,sc,Vector3.zero,false,view,local,false);
                CallAfter(sp2,Vector3.zero,Vector3.up,view,new Vector3(0,-5,0),true,hsS2);
                Check(ItemDrop.drops.Count==0 && Diagnostics.events[0]==DiagEvent.ArrowBroken,"stone 25% miss");
            }

            // 12. SpawnPosition backface normal fallback, zero-vector fallback, and exterior ground clamp
            ResetEnv();
            ZoneSystem.instance.hasGroundHeight=true;
            ZoneSystem.instance.groundHeight=10f;
            var bfProj=FireArrow(local,woodArrow);
            var hsBf=CallBefore(bfProj,groundCol,new Vector3(0,9.5f,0),false,view,local,false);
            // Backface normal (Dot(normal, vel) > 0) -> falls back to -vel.normalized, then ground clamps to 10.1f
            CallAfter(bfProj,new Vector3(0,9.5f,0),new Vector3(0,-1,0),view,new Vector3(0,-10,0),true,hsBf);
            Check(ItemDrop.drops.Count==1 && Math.Abs(ItemDrop.drops[0].pos.y-10.1f)<1e-4f,"backface + ground clamp");

            ResetEnv();
            var zvProj=FireArrow(local,woodArrow);
            var hsZv=CallBefore(zvProj,groundCol,new Vector3(0,2f,0),false,view,local,false);
            CallAfter(zvProj,new Vector3(0,2f,0),Vector3.zero,view,Vector3.zero,true,hsZv);
            Check(ItemDrop.drops.Count==1 && Math.Abs(ItemDrop.drops[0].pos.y-2.15f)<1e-4f,"zero normal/vel fallback to up");

            // Shallow water + wading creature prioritizes Creature (60%) over Water (50%).
            ResetEnv();
            Floating.waterLevel=5f;
            ZoneSystem.instance.hasGroundHeight=true;
            ZoneSystem.instance.groundHeight=3.6f;
            UnityEngine.Random.nextValue=0.55f;
            var wadingProj=FireArrow(local,woodArrow);
            var hsWading=CallBefore(wadingProj,new Collider{hitRoot=creatureGo},new Vector3(0,4.2f,0),false,view,local,false);
            CallAfter(wadingProj,new Vector3(0,4.2f,0),Vector3.up,view,new Vector3(0,-5,0),true,hsWading);
            Check(ItemDrop.drops.Count==1,"wading creature uses 60% creature rate instead of 50% water");

            // 13. CanDrop guard, null DropItem guard & exception isolation
            ResetEnv();
            var noDropAmmo=MakeAmmo("ArrowWood","$ammo_arrows",ItemDrop.ItemData.ItemType.Ammo,false);
            var ndProj=FireArrow(local,noDropAmmo);
            var hsNd=CallBefore(ndProj,groundCol,Vector3.zero,false,view,local,false);
            CallAfter(ndProj,Vector3.zero,Vector3.up,view,new Vector3(0,-5,0),true,hsNd);
            var f3=Diagnostics.samples[DiagEvent.ArrowRecoveryFailure];
            Check(ItemDrop.drops.Count==0 && Diagnostics.events.Count==1 &&
                Diagnostics.events[0]==DiagEvent.ArrowRecoveryFailure &&
                f3[0]==3 && f3[1]==1 && f3[2]==0 && f3[3]==0,"CanDrop logs packed failure stage 3");

            ResetEnv();
            ItemDrop.returnNullDrop=true;
            var nullDropProj=FireArrow(local,bolt,ProjectileType.Bolt);
            var hsNullDrop=CallBefore(nullDropProj,groundCol,Vector3.zero,false,view,local,false);
            CallAfter(nullDropProj,Vector3.zero,Vector3.up,view,new Vector3(0,-5,0),true,hsNullDrop);
            ItemDrop.returnNullDrop=false;
            var f4=Diagnostics.samples[DiagEvent.ArrowRecoveryFailure];
            Check(ItemDrop.drops.Count==0 && ZNetScene.instance.destroyed.Count==0 &&
                Diagnostics.events.Count==1 && Diagnostics.events[0]==DiagEvent.ArrowRecoveryFailure &&
                f4[0]==4 && f4[1]==1 && f4[2]==1 && f4[3]==0,"null DropItem logs packed bolt failure stage 4");

            ResetEnv();
            ItemDrop.throwOnDrop=true;
            var errProj=FireArrow(local,woodArrow);
            var hsErr=CallBefore(errProj,groundCol,Vector3.zero,false,view,local,false);
            CallAfter(errProj,Vector3.zero,Vector3.up,view,new Vector3(0,-5,0),true,hsErr);
            var f2=Diagnostics.samples[DiagEvent.ArrowRecoveryFailure];
            Check(Diagnostics.events.Count==1 && Diagnostics.events[0]==DiagEvent.ArrowRecoveryFailure &&
                f2[0]==2 && f2[1]==1 && f2[2]==0 && f2[3]==0 &&
                Plugin.Log.errors.Count==1,"AfterHit exception packed stage 2");

            ResetEnv();
            Floating.throwOnQuery=true;
            var beforeErrProj=FireArrow(local,bolt,ProjectileType.Bolt);
            var hsBeforeErr=CallBefore(beforeErrProj,groundCol,Vector3.zero,false,view,local,false);
            Floating.throwOnQuery=false;
            var f1=Diagnostics.samples[DiagEvent.ArrowRecoveryFailure];
            Check(!IsTracked(hsBeforeErr) && Diagnostics.events.Count==1 &&
                Diagnostics.events[0]==DiagEvent.ArrowRecoveryFailure &&
                f1[0]==1 && f1[1]==0 && f1[2]==1 && f1[3]==0 && Plugin.Log.errors.Count==1,
                "BeforeHit bolt exception packed stage 1");

            Console.WriteLine("Verified recoverable arrows with "+assertions+" assertions.");
        }
        static bool IsTracked(object state){
            return (bool)state.GetType().GetField("Tracked",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(state);
        }
        static GameObject MakeDestructible(DestructibleType t){
            var go=new GameObject("dest"); go.AddComponent(new Destructible{m_destructibleType=t}); return go;
        }
        static GameObject MakeWearNTear(WearNTear.MaterialType m){
            var go=new GameObject("wnt"); go.AddComponent(new WearNTear{m_materialType=m}); return go;
        }
    }
}
'@
if (Test-Path Function:\Import-CoveredFixture) { Import-CoveredFixture $source }
else { Add-Type $source }
[ValheimQoL.ArrowTests]::Run()
