# Exercise sleep time advancement against doubles that match the vanilla update rules.
$ErrorActionPreference='Stop'
. "$PSScriptRoot\loader.ps1"
$source=@'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using ValheimQoL;
namespace UnityEngine {
    class Object {
        public string name="";
        public bool destroyed;
        public static implicit operator bool(Object value){return value!=null && !value.destroyed;}
    }
    class Component:Object {
        public GameObject gameObject;
        public Transform transform {get{return gameObject.transform;}}
        public T GetComponent<T>() where T:class {return gameObject.GetComponent<T>();}
        public T GetComponentInChildren<T>(bool inactive) where T:class {return gameObject.GetComponentInChildren<T>(inactive);}
    }
    class MonoBehaviour:Component {
        public string repeating="GrowUpdate";
        public bool IsInvoking(string method){return repeating==method;}
    }
    class GameObject:Object {
        readonly List<Component> parts=new List<Component>();
        public GameObject child;
        public Transform transform;
        public GameObject(string id){name=id;transform=AddComponent<Transform>();}
        public T AddComponent<T>() where T:Component,new(){
            var part=new T{gameObject=this};
            parts.Add(part);
            return part;
        }
        public T GetComponent<T>() where T:class {return parts.OfType<T>().FirstOrDefault();}
        public T GetComponentInChildren<T>(bool inactive) where T:class {
            return GetComponent<T>() ?? (child?child.GetComponentInChildren<T>(inactive):null);
        }
    }
    class Transform:Component {public Vector3 position;}
    struct Vector3 {
        public float x;
        public static float Distance(Vector3 a,Vector3 b){return Math.Abs(a.x-b.x);}
    }
    static class Time {public static float time=500,realtimeSinceStartup;}
    static class Mathf {public static int Min(int a,int b){return Math.Min(a,b);}}
    static class Random {
        public static float roll=.9f;
        public static int rolls;
        public static float value {get{rolls++;return roll;}}
    }
}

static class StableHash {
    public static int GetStableHashCode(this string text){
        unchecked{
            int h1=5381,h2=h1;
            for(int i=0;i<text.Length;i+=2){
                h1=((h1<<5)+h1)^text[i];
                if(i+1<text.Length)h2=((h2<<5)+h2)^text[i+1];
            }
            return h1+h2*1566083941;
        }
    }
}
struct Vector2s {}
struct ZDOID {
    public int id;
    public override bool Equals(object o){return o is ZDOID && ((ZDOID)o).id==id;}
    public override int GetHashCode(){return id;}
}
static class ZDOVars {
    public static readonly int s_plantTime=1,s_lastTime=2,s_level=3,s_product=4,s_startTime=5,s_content=6,s_picked=7,s_pickedTime=8,
        s_queued=9,s_fuel=10,s_growStart=11,s_spawnTime=12,s_tameLastFeeding=13,s_tameTimeLeft=14,s_pregnant=15,
        s_lovePoints=16,s_accTime=17,cropKind=18,s_inBed=19;
}
class ZPackage {
    readonly MemoryStream bytes;
    readonly BinaryWriter writer;
    readonly BinaryReader reader;
    public ZPackage(byte[] raw=null){
        bytes=raw==null?new MemoryStream():new MemoryStream(raw);
        writer=new BinaryWriter(bytes);
        reader=new BinaryReader(bytes);
    }
    public void Write(long v){writer.Write(v);}
    public void Write(double v){writer.Write(v);}
    public void Write(int v){writer.Write(v);}
    public long ReadLong(){return reader.ReadInt64();}
    public double ReadDouble(){return reader.ReadDouble();}
    public int ReadInt(){return reader.ReadInt32();}
    public ZPackage Copy(){return new ZPackage(bytes.ToArray());}
}
class ZRpc {
    public bool connected=true,matched=true,throwOnInvoke,throwOnConnected;
    public string lastName;
    public ZPackage lastPacket;
    public readonly Dictionary<string,Action<ZRpc,ZPackage>> handlers=new Dictionary<string,Action<ZRpc,ZPackage>>();
    public bool IsConnected(){if(throwOnConnected)throw new InvalidOperationException("rpc conn");return connected;}
    public void Register<T>(string name,Action<ZRpc,T> callback){
        handlers[name]=(rpc,pkg)=>callback(rpc,(T)(object)pkg);
    }
    public void Invoke(string name,object payload){
        if(throwOnInvoke)throw new InvalidOperationException("rpc send");
        ZNet.instance.log.Add("rpc "+name);
        lastName=name;
        lastPacket=((ZPackage)payload).Copy();
    }
    public void Deliver(string name,ZRpc from,ZPackage packet){handlers[name](from,packet);}
}
// Vanilla keeps one table per type, so an int and a long can share a key.
class ZDO {
    public const long Me=10;
    public ZDOID m_uid;
    public int prefab;
    public long owner=Me;
    public Vector3 at;
    public int writes;
    public bool throwOnRead;
    readonly Dictionary<int,long> longs=new Dictionary<int,long>();
    readonly Dictionary<int,int> ints=new Dictionary<int,int>();
    readonly Dictionary<int,float> floats=new Dictionary<int,float>();
    static T Find<T>(Dictionary<int,T> table,int key,T missing){T x;return table.TryGetValue(key,out x)?x:missing;}
    public int GetPrefab(){if(throwOnRead)throw new InvalidOperationException("bad zdo");return prefab;}
    public Vector3 GetPosition(){return at;}
    public bool HasOwner(){return owner!=0;}
    public bool IsOwner(){return owner==ZNet.instance.localId;}
    public long GetOwner(){return owner;}
    public long GetLong(int key,long missing){return Find(longs,key,missing);}
    public int GetInt(int key,int missing){return Find(ints,key,missing);}
    public float GetFloat(int key,float missing){return Find(floats,key,missing);}
    public bool GetBool(int key,bool missing){return GetInt(key,missing?1:0)!=0;}
    public void Set(int key,long value){longs[key]=value;writes++;}
    public void Set(int key,int value){ints[key]=value;writes++;}
    public void Set(int key,float value){floats[key]=value;writes++;}
    public void Set(int key,bool value){ints[key]=value?1:0;writes++;}
}
class ZNetView:Component {
    public ZDO data;
    public bool IsValid(){return data!=null;}
    public bool IsOwner(){return data!=null && data.IsOwner();}
    public ZDO GetZDO(){return data;}
}
class ZNetPeer {
    public ZRpc m_rpc=new ZRpc();
    public ZDOID m_characterID;
    public bool ready=true;
    public Vector3 at;
    public bool IsReady(){return ready;}
    public Vector3 GetRefPos(){return at;}
}
class ZNet:Component {
    public static ZNet instance;
    public bool server=true,throwOnNetTime;
    public long localId=ZDO.Me;
    public double now;
    public ZRpc serverRpc;
    public readonly List<string> log=new List<string>();
    public readonly Dictionary<long,ZNetPeer> peers=new Dictionary<long,ZNetPeer>();
    public readonly List<ZDO> characters=new List<ZDO>();
    public bool IsServer(){return server;}
    public double GetTimeSeconds(){return now;}
    public DateTime GetTime(){return new DateTime(SleepTests.Ticks(now));}
    public ZRpc GetServerRPC(){return serverRpc;}
    public List<ZNetPeer> GetPeers(){return peers.Values.ToList();}
    public List<ZDO> GetAllCharacterZDOS(){return characters;}
    public ZNetPeer GetPeer(long id){ZNetPeer peer;peers.TryGetValue(id,out peer);return peer;}
    void SendNetTime(){if(throwOnNetTime)throw new InvalidOperationException("net time");log.Add("clock "+now);}
    void StopAll(bool suspending){}
}
class ZNetScene:Component {
    public static ZNetScene instance;
    public readonly Dictionary<ZDO,ZNetView> m_instances=new Dictionary<ZDO,ZNetView>();
    public readonly Dictionary<int,GameObject> m_namedPrefabs=new Dictionary<int,GameObject>();
    public bool HaveInstance(ZDO data){return m_instances.ContainsKey(data);}
    public ZNetView FindInstance(ZDO data){ZNetView view;return m_instances.TryGetValue(data,out view)?view:null;}
    public GameObject GetPrefab(int id){return m_namedPrefabs[id];}
    public GameObject GetPrefab(string id){return m_namedPrefabs.Values.First(p=>p.name==id);}
    public static bool InActiveArea(Vector3 point,Vector3 center){return Vector3.Distance(point,center)<=96;}
    void Awake(){}
    void OnDestroy(){}
}
class ZDOMan {
    public static ZDOMan instance;
    public readonly Dictionary<ZDOID,ZDO> m_objectsByID=new Dictionary<ZDOID,ZDO>();
}
class EnvMan:Component {
    public bool skipping;
    public double m_skipToTime;
    public bool IsTimeSkipping(){return skipping;}
    public void SkipToMorning(){}
}
class Game {void UpdateSleeping(){}}
class Player:Component {
    public static Player m_localPlayer;
    public float m_guardianPowerCooldown;
    public bool dead,inBed=true;
    public bool IsDead(){return dead;}
    public bool InBed(){return inBed;}
}
static class Utils {public static string GetPrefabName(GameObject target){return target.name.Split('(')[0];}}

abstract class Part:MonoBehaviour {
    public int updates;
    public bool throwOnUpdate;
    protected ZDO Data {get{return GetComponent<ZNetView>().data;}}
    protected double Since(int key){return (ZNet.instance.GetTime()-new DateTime(Data.GetLong(key,ZNet.instance.GetTime().Ticks))).TotalSeconds;}
    protected double Elapsed(){
        double seconds=Math.Max(0,Since(ZDOVars.s_lastTime));
        Data.Set(ZDOVars.s_lastTime,ZNet.instance.GetTime().Ticks);
        return seconds;
    }
    // Vanilla spawns the next stage and removes this object from the scene.
    protected void Replace(){
        var next=new ZDO{prefab=-1};
        ZNetScene.instance.m_instances.Add(next,new GameObject("next").AddComponent<ZNetView>());
        ZNetScene.instance.m_instances.Remove(Data);
        GetComponent<ZNetView>().data=null;
    }
}
class Plant:Part {
    public float m_growTime=4000;
    public bool healthy=true;
    float m_updateTime=505;
    public void SUpdate(float time,Vector2s zone){
        if(throwOnUpdate)throw new InvalidOperationException("plant update");
        if(time>m_updateTime)return;
        m_updateTime=time+10;
        updates++;
        if(Since(ZDOVars.s_plantTime)>m_growTime && healthy)Replace();
    }
}
class Beehive:Part {
    public int m_maxHoney=4;
    public float m_secPerUnit=1200;
    public bool biome=true,space=true;
    bool CheckBiome(){return biome;}
    bool HaveFreeSpace(){return space;}
    int GetHoneyLevel(){return Data.GetInt(ZDOVars.s_level,0);}
    void IncreseLevel(int i){Data.Set(ZDOVars.s_level,Math.Min(m_maxHoney,GetHoneyLevel()+i));}
    float Time(){return (float)Elapsed();}
    void UpdateBees(){
        updates++;
        float time=Time();
        float product=Data.GetFloat(ZDOVars.s_product,0f);
        product+=time;
        if(product>m_secPerUnit){
            int i=(int)(product/m_secPerUnit);
            IncreseLevel(i);
            product=0f;
        }
        Data.Set(ZDOVars.s_product,product);
    }
}
class Fermenter:Part {
    enum Status {Empty,Fermenting,Ready}
    public float m_fermentationDuration=2400;
    public bool m_exposed,m_hasRoof=true,nextExposed,nextHasRoof=true,useFreshCover,ready;
    public int coverChecks;
    Status GetStatus(){
        if(Data.GetInt(ZDOVars.s_content,0)==0)return Status.Empty;
        return Since(ZDOVars.s_startTime)>m_fermentationDuration?Status.Ready:Status.Fermenting;
    }
    void UpdateCover(float dt,bool force){
        coverChecks++;
        if(useFreshCover){m_exposed=nextExposed;m_hasRoof=nextHasRoof;}
        if((m_exposed || !m_hasRoof) && GetStatus()==Status.Fermenting)
            Data.Set(ZDOVars.s_startTime,ZNet.instance.GetTime().Ticks);
    }
    void SlowUpdate(){updates++;ready=GetStatus()==Status.Ready;}
}
class Pickable:Part {
    public float m_respawnTimeMinutes=60;
    public bool m_defaultPicked,picked=true;
    public long m_pickedTime;
    public bool GetPicked(){return picked;}
    void UpdateRespawn(){
        updates++;
        // Match vanilla: zero cached m_pickedTime overwrites ZDO with Now instead of respawning.
        if(m_pickedTime==0){m_pickedTime=ZNet.instance.GetTime().Ticks;Data.Set(ZDOVars.s_pickedTime,m_pickedTime);return;}
        double elapsed=(ZNet.instance.GetTime()-new DateTime(m_pickedTime)).TotalSeconds;
        if(m_pickedTime<=1 || elapsed>m_respawnTimeMinutes*60)picked=false;
    }
}
class Smelter:Part {
    public int m_maxFuel=20,made;
    public float m_secPerProduct=30;
    ZDO data {get{return view.data;}}
    public ZNetView view;
    void UpdateSmelter(){
        updates++;
        long now=ZNet.instance.GetTime().Ticks;
        double passed=TimeSpan.FromTicks(now-data.GetLong(ZDOVars.s_startTime,now)).TotalSeconds;
        data.Set(ZDOVars.s_startTime,now);
        float stored=Math.Min(3600f,data.GetFloat(ZDOVars.s_accTime,0f)+(float)passed);
        while(stored>=m_secPerProduct){
            stored-=m_secPerProduct;
            int queued=data.GetInt(ZDOVars.s_queued,0);
            if(queued==0)continue;
            data.Set(ZDOVars.s_queued,queued-1);
            made++;
        }
        data.Set(ZDOVars.s_accTime,stored);
    }
}
class ResourceRoot:Part {
    public float m_maxLevel=50,m_regenPerSec=.01f;
    public ZNetView m_nview;
    public float drainRequests;
    public int rejectedDrains;
    public float GetLevel(){return Data.GetFloat(ZDOVars.s_level,m_maxLevel);}
    public float Level {get{return GetLevel();}set{Data.Set(ZDOVars.s_level,Math.Min(m_maxLevel,value));}}
    public bool CanDrain(float amount){return GetLevel()>amount;}
    public bool Drain(float amount){
        if(!CanDrain(amount)){rejectedDrains++;return false;}
        drainRequests+=amount;
        if(m_nview==null || m_nview.IsOwner())Level-=amount;
        return true;
    }
    void UpdateTick(){updates++;Level+=m_regenPerSec*(float)Elapsed();}
}
class SapCollector:Part {
    public int m_maxLevel=10;
    public float m_secPerUnit=100;
    public ResourceRoot m_root,pendingRoot;
    int GetLevel(){return Data.GetInt(ZDOVars.s_level,0);}
    void IncreseLevel(int i){Data.Set(ZDOVars.s_level,Math.Min(m_maxLevel,GetLevel()+i));}
    float Time(){return (float)Elapsed();}
    void UpdateTick(){
        if(!m_root && pendingRoot)m_root=pendingRoot;
        updates++;
        float time=Time();
        if(GetLevel()>=m_maxLevel || !m_root || !m_root.CanDrain(1f))return;
        float product=Data.GetFloat(ZDOVars.s_product,0f);
        product+=time;
        if(product>m_secPerUnit){
            int count=(int)(product/m_secPerUnit);
            count=Mathf.Min((int)m_root.GetLevel(),count);
            if(count>0){
                IncreseLevel(count);
                m_root.Drain(count);
            }
            product=0f;
        }
        Data.Set(ZDOVars.s_product,product);
    }
}
class Vine:Part {
    public ZNetView m_nview;
    public long m_plantTime;
    public bool IsDoneGrowing {get;set;}
    bool UpdateGrow(){return true;}
}
class Growup:Part {
    public float m_growTime=4000;
    void GrowUpdate(){updates++;if(Since(ZDOVars.s_spawnTime)>m_growTime)Replace();}
}
class EggGrow:Part {
    public float m_growTime=1800;
    public bool warm=true;
    bool CanGrow(){return warm;}
    void GrowUpdate(){updates++;if(ZNet.instance.now>Data.GetFloat(ZDOVars.s_growStart,0f)+m_growTime)Replace();}
}
class BaseAI:Part {
    public static List<BaseAI> BaseAIInstances {get{return all;}}
    static readonly List<BaseAI> all=new List<BaseAI>();
    public bool alerted;
    public bool IsAlerted(){return alerted;}
}
class MonsterAI:BaseAI {
    public bool despawnInDay,eventCreature;
    public void SetDespawnInDay(bool value){despawnInDay=value;}
    public void SetEventCreature(bool value){eventCreature=value;}
}
class Tameable:Part {
    public float m_fedDuration=600,m_tamingTime=1800,boost=1;
    public bool tamed;
    public bool IsTamed(){return tamed;}
    public bool IsHungry(){
        long fed=Data.GetLong(ZDOVars.s_tameLastFeeding,0L);
        return (ZNet.instance.GetTime()-new DateTime(fed)).TotalSeconds>m_fedDuration;
    }
    void DecreaseRemainingTime(float seconds){Data.Set(ZDOVars.s_tameTimeLeft,Math.Max(0f,GetRemainingTime()-seconds*boost));}
    float GetRemainingTime(){return Data.GetFloat(ZDOVars.s_tameTimeLeft,m_tamingTime);}
    void Tame(){tamed=true;}
}
class Procreation:Part {
    public float m_updateInterval=10,m_totalCheckRange=10,m_partnerCheckRange=3,m_pregnancyChance=.5f;
    public int m_maxCreatures=5,m_requiredLovePoints=4;
    public GameObject m_offspring,m_seperatePartner;
    public bool m_noPartnerOffspring;
    void MakePregnant(){Data.Set(ZDOVars.s_pregnant,ZNet.instance.GetTime().Ticks);}
}
static class SpawnSystem {
    public static int GetNrOfInstances(GameObject prefab,Vector3 center,float range){
        return BaseAI.BaseAIInstances.Count(a=>a.gameObject.name==prefab.name+"(Clone)" && Vector3.Distance(center,a.transform.position)<=range);
    }
}
// Stands for every system the feature must leave alone.
class Fireplace:Part {}

namespace ValheimQoL {
    enum DiagEvent {SleepProgress}
    static class Diagnostics {
        public static readonly List<string> events=new List<string>();
        public static void Event(DiagEvent code,int a,int b,int c,int d){events.Add(a+","+b+","+c+","+d);}
    }
    static class Plugin {
        public class Logger {
            public int warnings,errors;
            public void LogWarning(string text){warnings++;}
            public void LogError(object error){errors++;}
        }
        public static readonly Logger Log=new Logger();
        public static bool SleepProgress,SleepProgressWildPickables,SleepProgressGuardianPower;
        public static float SleepProgressScale,SleepProgressMaxSeconds;
    }
    static class FeatureHandshake {
        public static bool SleepProgressAllowed;
        public static bool Matches(ZRpc rpc){return rpc!=null && rpc.matched;}
    }
    static class MushroomPatch {public static int CropKind(ZDO data){return data.GetInt(ZDOVars.cropKind,0);}}

    public static class SleepTests {
        const double Night=100000,Skip=500,Morning=Night+Skip,Extra=1000;
        static readonly Type Main=typeof(SleepProgress);
        static readonly Dictionary<string,Action<GameObject>> builders=new Dictionary<string,Action<GameObject>>();
        static EnvMan sky;
        static int assertions,nextId;

        public static long Ticks(double seconds){return (long)(seconds*TimeSpan.TicksPerSecond);}
        static void Check(bool ok,string label){
            if(!ok)throw new Exception(label+" ["+string.Join(" ",Diagnostics.events)+"]");
            assertions++;
        }
        static void Same(object actual,object expected,string label){Check(Equals(actual,expected),label+": "+actual+" instead of "+expected);}
        static object Call(Type type,string name,params object[] args){
            try{return AccessTools.Method(type,name).Invoke(null,args);}
            catch(TargetInvocationException error){throw error.InnerException;}
        }

        static void Define<T>(Action<T> setup=null) where T:Component,new(){
            Define(typeof(T).Name,target=>{var part=target.AddComponent<T>();if(setup!=null)setup(part);});
        }
        static void Define(string name,Action<GameObject> build){
            builders[name]=build;
            var prefab=new GameObject(name);
            build(prefab);
            ZNetScene.instance.m_namedPrefabs.Add(ZNetScene.instance.m_namedPrefabs.Count+1,prefab);
        }
        static void DefineAnimal(string name){
            Define(name,target=>{target.AddComponent<MonsterAI>();target.AddComponent<Tameable>();target.AddComponent<Procreation>();});
        }
        static void DefineWorld(){
            Define<Plant>();Define<Beehive>();Define<Fermenter>();Define<Pickable>();Define<ResourceRoot>();Define<SapCollector>();
            Define<Growup>();Define<EggGrow>();Define<Fireplace>();Define<Smelter>();
            Define("Vine",target=>{target.AddComponent<Vine>();target.AddComponent<Pickable>();});
            Define("OneShot",target=>target.AddComponent<Pickable>().m_respawnTimeMinutes=0);
            Define("Kiln",target=>{target.child=new GameObject("furnace");target.child.AddComponent<Smelter>().m_maxFuel=0;});
            DefineAnimal("Boar");
            DefineAnimal("Hen");
            Define("Piggy",target=>{target.AddComponent<BaseAI>();target.AddComponent<Growup>();});
            Define("Bear",target=>{target.AddComponent<BaseAI>();target.AddComponent<Tameable>();});
        }
        static void Reset(){
            ZNet.instance=new GameObject("net").AddComponent<ZNet>();
            ZNetScene.instance=new GameObject("scene").AddComponent<ZNetScene>();
            ZDOMan.instance=new ZDOMan();
            sky=new GameObject("sky").AddComponent<EnvMan>();
            Player.m_localPlayer=null;
            BaseAI.BaseAIInstances.Clear();
            Diagnostics.events.Clear();
            Plugin.Log.warnings=Plugin.Log.errors=0;
            UnityEngine.Random.roll=.9f;
            UnityEngine.Random.rolls=0;
            FeatureHandshake.SleepProgressAllowed=Plugin.SleepProgress=Plugin.SleepProgressGuardianPower=true;
            Plugin.SleepProgressWildPickables=false;
            Plugin.SleepProgressScale=3;
            Plugin.SleepProgressMaxSeconds=1800;
            DefineWorld();
            Call(Main,"BeginScene",ZNetScene.instance.m_namedPrefabs);
        }
        static ZDO Save(string name,long owner=0,float x=5000){
            var uid=new ZDOID{id=++nextId};
            var data=new ZDO{m_uid=uid,prefab=ZNetScene.instance.m_namedPrefabs.First(p=>p.Value.name==name).Key,owner=owner,at=new Vector3{x=x}};
            ZDOMan.instance.m_objectsByID.Add(uid,data);
            return data;
        }
        static T Load<T>(string name=null,long owner=ZDO.Me,float x=0) where T:Component {
            name=name??typeof(T).Name;
            var target=new GameObject(name+"(Clone)");
            target.transform.position.x=x;
            builders[name](target);
            var view=target.AddComponent<ZNetView>();
            view.data=Save(name,owner,x);
            ZNetScene.instance.m_instances.Add(view.data,view);
            var root=target.GetComponent<ResourceRoot>();
            if(root)root.m_nview=view;
            var mind=target.GetComponent<BaseAI>();
            if(mind)BaseAI.BaseAIInstances.Add(mind);
            return target.GetComponentInChildren<T>(true);
        }
        static ZDO Of(Component part){return part.GetComponent<ZNetView>().data;}
        static ZNetPeer AddPeer(long id,float x=2000,bool sleeping=true){
            var peer=new ZNetPeer{at=new Vector3{x=x},m_characterID=new ZDOID{id=(int)(9000+id)}};
            ZNet.instance.peers[id]=peer;
            var ch=new ZDO{m_uid=peer.m_characterID};
            ch.Set(ZDOVars.s_inBed,sleeping);
            ZNet.instance.characters.Add(ch);
            return peer;
        }
        static void Fall(double seconds=Night,double skipTarget=0){
            ZNet.instance.now=seconds;
            Time.time=100;
            var begin=new object[]{sky,false};
            Call(Main,"BeginSkip",begin);
            if((bool)begin[1] && skipTarget>0)sky.m_skipToTime=skipTarget;
            Call(Main,"CaptureTarget",sky.m_skipToTime,begin[1]);
        }
        static void Wake(double skipped=Skip,float real=12,double pollDelay=0){
            if(sky.m_skipToTime<=0)sky.m_skipToTime=ZNet.instance.now+skipped;
            ZNet.instance.now+=skipped+pollDelay;
            Time.time+=real;
            Finish(true,false);
            sky.m_skipToTime=0;
        }
        static void Finish(bool before,bool after){
            var args=new object[]{before,null};
            Call(Main,"BeforeSleepCheck",args);
            Call(Main,"AfterSleepCheck",after,args[1]);
        }
        static void Sleep(){Fall(Night,Morning);Wake();}
        static object[] ReadPacket(ZPackage pkg){
            var copy=pkg.Copy();
            return new object[]{copy.ReadLong(),copy.ReadDouble(),copy.ReadDouble(),copy.ReadDouble(),copy.ReadDouble(),copy.ReadDouble(),copy.ReadInt()};
        }
        static ZPackage MakePacket(long token,double start,double skipped,double eff,double extra,double real,int flags){
            var pkg=new ZPackage();
            pkg.Write(token);pkg.Write(start);pkg.Write(skipped);pkg.Write(eff);pkg.Write(extra);pkg.Write(real);pkg.Write(flags);
            return pkg.Copy();
        }

        static void TestTrigger(){
            Reset();
            var plant=Save("Plant");
            plant.Set(ZDOVars.s_plantTime,Ticks(Night));
            plant.writes=0;
            Finish(true,false);
            Fall(Night,Morning);
            Finish(false,false);
            Finish(false,true);
            Finish(true,true);
            Same(plant.writes+Diagnostics.events.Count,0,"only a finished sleep counts");
            Wake();
            Same(plant.writes,2,"finished sleep writes timer and token");
            Finish(true,false);
            Same(Diagnostics.events.Count,1,"one advance per sleep");
            Fall();
            Wake(1);
            Same(Diagnostics.events.Count,1,"no skipped time");
            Fall(Night,Morning);
            FeatureHandshake.SleepProgressAllowed=false;
            Wake();
            FeatureHandshake.SleepProgressAllowed=true;
            Finish(true,false);
            Same(Diagnostics.events.Count,1,"feature not allowed");
            ZNet.instance.server=false;
            Sleep();
            Same(Diagnostics.events.Count,1,"a client never starts an advance");
            // Post-skip UpdateSleeping polling delay does not inflate skipped time (A11).
            Reset();
            var exact=Save("Plant");
            exact.Set(ZDOVars.s_plantTime,Ticks(Night));
            Fall(Night,Morning);
            Wake(Skip,12,1.9);
            Same(Gained(exact),Extra,"polling delay excluded by captured m_skipToTime");
            // Fallback when m_skipToTime is unset still uses current network clock.
            Reset();
            var fallback=Save("Plant");
            fallback.Set(ZDOVars.s_plantTime,Ticks(Night));
            sky.m_skipToTime=0;
            Fall(Night,0);
            ZNet.instance.now+=Skip;Time.time+=12;Finish(true,false);
            Same(Gained(fallback),Extra,"unset skip target falls back to clock");
        }
        static void TestReset(){
            Reset();
            Fall(Night,Morning);
            Call(Main,"EndSession");
            Wake();
            Fall(Night,Morning);
            Call(Main,"EndScene",ZNetScene.instance);
            Wake();
            Same(Diagnostics.events.Count,0,"leaving the world forgets the sleep");
            Reset();
            var peer=AddPeer(20);
            Fall(Night,Morning);
            Call(Main,"EndScene",new GameObject("old").AddComponent<ZNetScene>());
            sky.skipping=true;
            ZNet.instance.now+=300;
            var second=new object[]{sky,false};
            Call(Main,"BeginSkip",second);
            Call(Main,"CaptureTarget",Morning+300,second[1]);
            sky.skipping=false;
            Wake(200);
            Same(ReadPacket(peer.m_rpc.lastPacket)[1],Night,"a repeated skip keeps the first start");
            Plugin.SleepProgress=false;
            Call(Main,"BeginScene",ZNetScene.instance.m_namedPrefabs);
            Same(SleepIndex.Find(Save("Plant")),null,"disabled feature indexes nothing");
        }

        static void Spans(float scale,float max,double skipped,double effective,double extra,int wireFlags,string label){
            Plugin.SleepProgressScale=scale;
            Plugin.SleepProgressMaxSeconds=max;
            var peer=ZNet.instance.peers[20];
            Fall(Night,Night+skipped);
            Wake(skipped);
            var got=ReadPacket(peer.m_rpc.lastPacket);
            Check(got.Skip(1).SequenceEqual(new object[]{Night,skipped,effective,extra,12.0,wireFlags}),label+" "+string.Join(",",got));
        }
        static void TestSpan(){
            Reset();
            var peer=AddPeer(20);
            Sleep();
            Same(string.Join("|",ZNet.instance.log),"clock "+Morning+"|rpc ValheimQoL.SleepAdvance","clock goes out before direct peer advance");
            Same(ZNet.instance.now,Morning,"the world clock stays at vanilla morning");
            Same(Diagnostics.events.Single(),"1500,0,0,8","server record");
            Spans(3,1800,700,1800,1100,2|16|32,"capped sleep");
            Spans(3,540,700,540,0,2|16|32,"a cap below the vanilla skip adds nothing");
            Spans(1,1800,700,700,0,16|32,"vanilla scale");
            Plugin.SleepProgressWildPickables=true;
            Plugin.SleepProgressGuardianPower=false;
            Spans(10,7200,700,7000,6300,1|32,"server wild and guardian settings travel on wire");
            Fall(Night,Morning);
            Wake(Skip,-5);
            Same(ReadPacket(peer.m_rpc.lastPacket)[5],0.0,"game time never goes backwards");
        }

        static void TestAuthAndFaults(){
            Reset();
            // Server never registers Receive on client connections; null/empty peers are safe.
            var srvPeer=new ZNetPeer();
            SleepProgress.Register(ZNet.instance,srvPeer);
            Same(srvPeer.m_rpc.handlers.Count,0,"server never accepts client SleepAdvance");
            ZNet.instance.server=false;
            SleepProgress.Register(ZNet.instance,null);
            SleepProgress.Register(ZNet.instance,new ZNetPeer{m_rpc=null});
            var clientPeer=new ZNetPeer();
            SleepProgress.Register(ZNet.instance,clientPeer);
            ZNet.instance.serverRpc=clientPeer.m_rpc;
            var plant=Planted(Of(Load<Plant>()));
            ZNet.instance.now=Morning;
            var rogue=new ZRpc();
            var good=MakePacket(100,Night,Skip,1500,Extra,12,0);
            clientPeer.m_rpc.Deliver("ValheimQoL.SleepAdvance",rogue,good.Copy());
            FeatureHandshake.SleepProgressAllowed=false;
            clientPeer.m_rpc.Deliver("ValheimQoL.SleepAdvance",clientPeer.m_rpc,good.Copy());
            FeatureHandshake.SleepProgressAllowed=true;
            ZNet.instance.server=true;
            clientPeer.m_rpc.Deliver("ValheimQoL.SleepAdvance",clientPeer.m_rpc,good.Copy());
            ZNet.instance.server=false;
            clientPeer.m_rpc.Deliver("ValheimQoL.SleepAdvance",clientPeer.m_rpc,null);
            clientPeer.m_rpc.Deliver("ValheimQoL.SleepAdvance",clientPeer.m_rpc,new ZPackage());
            foreach(var bad in new[]{
                MakePacket(0,Night,Skip,1500,Extra,12,0),
                MakePacket(100,double.NaN,Skip,1500,Extra,12,0),
                MakePacket(100,Night,double.PositiveInfinity,1500,Extra,12,0),
                MakePacket(100,Night,1.0,1500,Extra,12,0),
                MakePacket(100,Night,Skip,9999,Extra,12,0),
                MakePacket(100,Night,Skip,1500,1600,12,0),
                MakePacket(100,Night,Skip,1500,Extra,-1,0)
            })clientPeer.m_rpc.Deliver("ValheimQoL.SleepAdvance",clientPeer.m_rpc,bad);
            Same(plant.writes+Diagnostics.events.Count,0,"spoofed, malformed and out-of-range packets rejected");
            // Spoofed ServerFlag/GuardianFlag bits are masked out; valid monotonic token succeeds once.
            clientPeer.m_rpc.Deliver("ValheimQoL.SleepAdvance",clientPeer.m_rpc,MakePacket(100,Night,Skip,1500,Extra,12,4|8|1));
            Same(Gained(plant),Extra,"valid server ZRpc advances timers");
            Same(Diagnostics.events.Single(),"1500,1,0,1","wire mask strips spoofed ServerFlag and GuardianFlag");
            // Replay of same or older token is rejected.
            clientPeer.m_rpc.Deliver("ValheimQoL.SleepAdvance",clientPeer.m_rpc,MakePacket(100,Night,Skip,1500,Extra,12,0));
            clientPeer.m_rpc.Deliver("ValheimQoL.SleepAdvance",clientPeer.m_rpc,MakePacket(50,Night,Skip,1500,Extra,12,0));
            Same(Diagnostics.events.Count,1,"replayed sleep token rejected");
            // Broadcast skips unready/disconnected/unmatched peers and isolates per-peer & per-object faults (A4).
            Reset();
            var badPeer=AddPeer(20);badPeer.m_rpc.throwOnInvoke=true;
            var badConn=AddPeer(27);badConn.m_rpc.throwOnConnected=true;
            var okPeer=AddPeer(21);
            var offPeer=AddPeer(22);offPeer.m_rpc.connected=false;
            var waitPeer=AddPeer(23);waitPeer.ready=false;
            var vanillaPeer=AddPeer(24);vanillaPeer.m_rpc.matched=false;
            ZNet.instance.peers[25]=null;
            ZNet.instance.peers[26]=new ZNetPeer{m_rpc=null};
            ZNet.instance.throwOnNetTime=true;
            var badUnloaded=Save("Plant");badUnloaded.throwOnRead=true;
            var badUnloaded2=Save("Plant");badUnloaded2.throwOnRead=true;
            var okUnloaded=Planted(Save("Plant"));
            var badSnap=Load<Plant>();Of(badSnap).throwOnRead=true;
            var badSnap2=Load<Plant>();Of(badSnap2).throwOnRead=true;
            var badLoaded=Load<Plant>();badLoaded.throwOnUpdate=true;Planted(Of(badLoaded));
            var badLoaded2=Load<Plant>();badLoaded2.throwOnUpdate=true;Planted(Of(badLoaded2));
            var okLoaded=Load<Plant>();Planted(Of(okLoaded));
            Sleep();
            Same(okPeer.m_rpc.lastName,"ValheimQoL.SleepAdvance","healthy peer still receives broadcast after SendNetTime, Snapshot, peer and object faults");
            Check(offPeer.m_rpc.lastName==null && waitPeer.m_rpc.lastName==null && vanillaPeer.m_rpc.lastName==null,"ineligible peers skipped");
            Same(Gained(okUnloaded),Extra,"healthy unloaded object still advances");
            Same(Gained(Of(okLoaded)),Extra,"healthy loaded object still advances");
            Same(Plugin.Log.errors,5,"isolated errors for SendNetTime, unloaded, loaded, and two bad peers");
        }

        static void Rewinds(string name,int key,Action<ZDO> setup,long floor=1){
            foreach(var pair in new[]{new[]{Ticks(Night),Ticks(Night-Extra),1L},new[]{Ticks(5),floor,1L},new[]{floor,floor,0L},new[]{floor-1,floor-1,0L},new[]{0L,0L,0L}}){
                Reset();
                var data=Save(name);
                if(setup!=null)setup(data);
                data.Set(key,pair[0]);
                data.writes=0;
                Sleep();
                Same(data.GetLong(key,-1),pair[1],name+" saved time "+pair[0]);
                Same(data.writes,pair[2]==0?0:2,name+" writes for "+pair[0]);
                Same(Diagnostics.events.Single(),"1500,0,"+pair[2]+",8",name+" record");
            }
        }
        static void Stays(string name,int key,Action<ZDO> setup,string label){
            Reset();
            var data=Save(name);
            setup(data);
            data.Set(key,Ticks(Night));
            Sleep();
            Same(data.GetLong(key,-1),Ticks(Night),label);
        }
        static void TestUnloaded(){
            Rewinds("Plant",ZDOVars.s_plantTime,null);
            Rewinds("Beehive",ZDOVars.s_lastTime,d=>d.Set(ZDOVars.s_level,3));
            Rewinds("Fermenter",ZDOVars.s_startTime,d=>d.Set(ZDOVars.s_content,-77));
            Rewinds("Pickable",ZDOVars.s_pickedTime,d=>{d.Set(ZDOVars.s_picked,1);d.Set(ZDOVars.cropKind,3);},2);
            Rewinds("Smelter",ZDOVars.s_startTime,d=>{d.Set(ZDOVars.s_queued,1);d.Set(ZDOVars.s_fuel,.5f);});
            Rewinds("Kiln",ZDOVars.s_startTime,d=>d.Set(ZDOVars.s_queued,1));
            Rewinds("ResourceRoot",ZDOVars.s_lastTime,null);
            Rewinds("SapCollector",ZDOVars.s_lastTime,d=>d.Set(ZDOVars.s_level,9));
            Rewinds("Vine",ZDOVars.s_plantTime,null);
            Rewinds("Vine",ZDOVars.s_growStart,null);
            Rewinds("Growup",ZDOVars.s_spawnTime,null);
            Rewinds("Boar",ZDOVars.s_pregnant,null);
            Stays("Beehive",ZDOVars.s_lastTime,d=>d.Set(ZDOVars.s_level,4),"full hive");
            Stays("Fermenter",ZDOVars.s_startTime,d=>d.Set(ZDOVars.s_startTime,0),"tapped fermenter keeps its stale time");
            Stays("Fermenter",ZDOVars.s_startTime,d=>{d.Set(ZDOVars.s_content,-77);d.Set(SleepTimers.ShelteredKey,false);},"uncovered unloaded fermenter waits (A6)");
            Stays("Smelter",ZDOVars.s_startTime,d=>d.Set(ZDOVars.s_queued,1),"smelter without fuel");
            Stays("Smelter",ZDOVars.s_startTime,d=>d.Set(ZDOVars.s_fuel,1f),"smelter without ore");
            Stays("SapCollector",ZDOVars.s_lastTime,d=>d.Set(ZDOVars.s_level,10),"full sap collector");
            Stays("Fireplace",ZDOVars.s_startTime,d=>{},"excluded system");
        }
        static void TestUnloadedEggsAndProration(){
            foreach(var pair in new[]{new[]{100000f,99000f,1f},new[]{500f,1f,1f},new[]{1f,1f,0f},new[]{0f,0f,0f}}){
                Reset();
                var egg=Save("EggGrow");
                egg.Set(ZDOVars.s_growStart,pair[0]);
                Sleep();
                Same(egg.GetFloat(ZDOVars.s_growStart,-1),pair[1],"egg saved time "+pair[0]);
                Same(Diagnostics.events.Single(),"1500,0,"+(int)pair[2]+",8","egg changed count "+pair[0]);
            }
            // Mid-sleep timer proration (A7): egg warmed 1 s before wake-up earns 2 s bonus (not 1000 s).
            Reset();
            var lateEgg=Save("EggGrow");
            lateEgg.Set(ZDOVars.s_growStart,(float)(Morning-1));
            var midPlant=Save("Plant");
            midPlant.Set(ZDOVars.s_plantTime,Ticks(Night+250));
            var afterMorning=Save("Plant");
            afterMorning.Set(ZDOVars.s_plantTime,Ticks(Morning));
            Sleep();
            Same(lateEgg.GetFloat(ZDOVars.s_growStart,-1),(float)(Morning-3),"mid-sleep egg prorated to 2 s bonus");
            Same(midPlant.GetLong(ZDOVars.s_plantTime,-1),Ticks(Night+250-500),"mid-sleep plant prorated to 500 s bonus");
            Same(afterMorning.GetLong(ZDOVars.s_plantTime,-1),Ticks(Morning),"timer started at wake-up earns zero bonus");
            // Scale == 1 moves no timers.
            Reset();
            Plugin.SleepProgressScale=1;
            var warm=Save("EggGrow");
            warm.Set(ZDOVars.s_growStart,100000f);
            Of(Load<EggGrow>()).Set(ZDOVars.s_growStart,100000f);
            Sleep();
            Same(Diagnostics.events.Last(),"500,0,0,8","vanilla scale moves no timers");
        }
        static long Regrow(string name,int crop,bool picked,bool wild){
            Reset();
            Plugin.SleepProgressWildPickables=wild;
            var data=Save(name);
            data.Set(ZDOVars.cropKind,crop);
            if(picked)data.Set(ZDOVars.s_picked,1);
            data.Set(ZDOVars.s_pickedTime,Ticks(Night));
            Sleep();
            return (Ticks(Night)-data.GetLong(ZDOVars.s_pickedTime,0))/TimeSpan.TicksPerSecond;
        }
        static void TestPickableGate(){
            Same(Regrow("Pickable",0,true,false),0L,"wild bush needs the setting");
            Same(Regrow("Pickable",0,true,true),1000L,"wild bush with the setting");
            Same(Regrow("Vine",0,true,false),1000L,"ashvine berries advance with vines by default (M2)");
            Same(Regrow("Pickable",1,false,true),0L,"unpicked crop");
            Same(Regrow("OneShot",0,true,true),0L,"wild one-shot pickable");
            Same(Regrow("OneShot",3,true,true),0L,"planted one-shot pickable");
            Same(Regrow("OneShot",1,true,false),1000L,"planted mushroom uses the mod's timer");
            Same(Regrow("OneShot",2,true,false),1000L,"planted berry uses the mod's timer");
        }

        static ZDO Planted(ZDO data){data.Set(ZDOVars.s_plantTime,Ticks(Night));data.writes=0;return data;}
        static double Gained(ZDO data){return TimeSpan.FromTicks(Ticks(Night)-data.GetLong(ZDOVars.s_plantTime,0)).TotalSeconds;}
        static void TestPartition(){
            Reset();
            var peer=AddPeer(20,2000);
            var discPeer=AddPeer(28,2000);discPeer.m_rpc.connected=false;
            var mine=Planted(Of(Load<Plant>()));
            var loadedRemote=Planted(Of(Load<Plant>(null,20,2000)));
            var loadedUnowned=Planted(Of(Load<Plant>(null,0,120)));
            var loadedStaleRemote=Planted(Of(Load<Plant>(null,30,120)));
            var disconnectedOwned=Planted(Save("Plant",28,2010));
            var futureStamped=Planted(Save("Plant"));
            futureStamped.Set(SleepTimers.LastSleepKey,long.MaxValue);futureStamped.writes=0;
            var unownedCrop=Load<Pickable>(null,0,120);
            Of(unownedCrop).Set(ZDOVars.cropKind,1);Of(unownedCrop).Set(ZDOVars.s_picked,1);
            Of(unownedCrop).Set(ZDOVars.s_pickedTime,Ticks(Night));unownedCrop.m_pickedTime=Ticks(Night);
            var unownedVine=Load<Vine>("Vine",0,120);
            Of(unownedVine).Set(ZDOVars.s_plantTime,Ticks(Night));unownedVine.m_plantTime=Ticks(Night);
            var remote=Planted(Save("Plant",20,2050));
            var left=Planted(Save("Plant",20,9000));
            var offline=Planted(Save("Plant",30,2050));
            var stale=Planted(Save("Plant",ZDO.Me,9000));
            var free=Planted(Save("Plant"));
            Sleep();
            Same(Diagnostics.events.Single(),"1500,1,9,8","ownerless, stale and disconnected-peer objects join unloaded pass (A2/H1/M-A)");
            foreach(var data in new[]{mine,loadedUnowned,loadedStaleRemote,disconnectedOwned,left,offline,stale,free})Same(Gained(data),Extra,"advanced once");
            Same(futureStamped.writes,0,"already stamped with newer token skipped (M-F)");
            Same(unownedCrop.m_pickedTime,Ticks(Night-Extra),"unowned loaded Pickable cache synced");
            Same(unownedVine.m_plantTime,Ticks(Night-Extra),"unowned loaded Vine cache synced");
            foreach(var data in new[]{loadedRemote,remote})Same(data.writes,0,"active remote owner left to peer");
            // Remote ownership cache refresh hooks (M-A) update Pickable.m_pickedTime & Vine.m_plantTime from ZDO.
            var remoteCropView=unownedCrop.GetComponent<ZNetView>();
            Of(unownedCrop).owner=ZDO.Me;
            var pickArgs=new object[]{remoteCropView,Ticks(Night)};
            Call(typeof(SleepLoaded),"SyncPickableCache",pickArgs);
            Same((long)pickArgs[1],Ticks(Night-Extra),"Pickable prefix refreshes stale cache from replicated ZDO");
            var pickZero=new object[]{remoteCropView,0L};
            Call(typeof(SleepLoaded),"SyncPickableCache",pickZero);
            Same((long)pickZero[1],Ticks(Night-Extra),"Pickable prefix refreshes zero cache from replicated ZDO");
            var vineArgs=new object[]{unownedVine.GetComponent<ZNetView>(),Ticks(Night)};
            Of(unownedVine).owner=ZDO.Me;
            Call(typeof(SleepLoaded),"SyncVineCache",vineArgs);
            Same((long)vineArgs[1],Ticks(Night-Extra),"Vine prefix refreshes stale cache from replicated ZDO");
            FeatureHandshake.SleepProgressAllowed=false;
            var pickOff=new object[]{remoteCropView,Ticks(Night)};
            Call(typeof(SleepLoaded),"SyncPickableCache",pickOff);
            Same((long)pickOff[1],Ticks(Night),"Pickable prefix respects feature gate");
            var vineOff=new object[]{unownedVine.GetComponent<ZNetView>(),Ticks(Night)};
            Call(typeof(SleepLoaded),"SyncVineCache",vineOff);
            Same((long)vineOff[1],Ticks(Night),"Vine prefix respects feature gate");
            FeatureHandshake.SleepProgressAllowed=true;
            // Deliver to peer 20; also migrate ownership of loadedUnowned to verify anti-double-advance (A5).
            var packet=peer.m_rpc.lastPacket.Copy();
            var view=new GameObject("Plant(Clone)").AddComponent<ZNetView>();
            view.gameObject.AddComponent<Plant>();
            view.data=remote;
            ZNetScene.instance.m_instances.Add(remote,view);
            loadedUnowned.owner=20;
            ZNet.instance.server=false;
            ZNet.instance.localId=20;
            var clientPeer=new ZNetPeer();
            SleepProgress.Register(ZNet.instance,clientPeer);
            ZNet.instance.serverRpc=clientPeer.m_rpc;
            Call(Main,"EndSession");
            clientPeer.m_rpc.Deliver("ValheimQoL.SleepAdvance",clientPeer.m_rpc,packet);
            Same(Diagnostics.events.Last(),"1500,2,0,0","client advances its two owned objects and skips migrated stamped ZDO");
            foreach(var data in new[]{mine,loadedUnowned,loadedStaleRemote,left,offline,stale,free,loadedRemote,remote})
                Same(Gained(data),Extra,"still advanced exactly once");
        }

        static void TestPlants(){
            Reset();
            var young=Load<Plant>();
            var ripe=Load<Plant>();
            var stunted=Load<Plant>();
            stunted.healthy=false;
            foreach(var plant in new[]{young,ripe,stunted})Of(plant).Set(ZDOVars.s_plantTime,Ticks(Night-(plant==young?0:3000)));
            Time.time=900;
            Sleep();
            Time.time=500;
            Same(young.updates+ripe.updates+stunted.updates,3,"each plant refreshed once");
            Check(Of(young)!=null && Of(ripe)==null && Of(stunted)!=null,"only the healthy ripe plant grew");
            Same(Diagnostics.events.Single(),"1500,3,0,8","plants record");
        }
        static void TestHives(){
            Reset();
            var hives=Enumerable.Range(0,4).Select(_=>Load<Beehive>()).ToArray();
            hives[1].biome=false;
            hives[2].space=false;
            Of(hives[3]).Set(ZDOVars.s_level,4);
            foreach(var hive in hives)Of(hive).Set(ZDOVars.s_lastTime,Ticks(Night));
            Sleep();
            Same(Of(hives[0]).GetInt(ZDOVars.s_level,0),1,"honey from 1500 seconds");
            Same(string.Join(",",hives.Select(h=>h.updates)),"1,0,0,0","blocked and full hives wait");
        }
        static void TestFermenters(){
            Reset();
            var barrels=Enumerable.Range(0,6).Select(_=>Load<Fermenter>()).ToArray();
            barrels[1].m_exposed=true;
            barrels[2].m_hasRoof=false;
            // Barrel 5 had stale cached cover=ok, but fresh UpdateCover finds it uncovered (A6).
            barrels[5].useFreshCover=true;barrels[5].nextExposed=true;
            foreach(var barrel in barrels){
                Of(barrel).Set(ZDOVars.s_content,barrel==barrels[3]?0:5);
                Of(barrel).Set(ZDOVars.s_startTime,Ticks(Night-(barrel==barrels[4]?5000:1000)));
            }
            Sleep();
            Check(barrels[0].ready,"mead is ready in the morning");
            Same(string.Join(",",barrels.Select(b=>b.updates)),"1,0,0,0,0,0","only freshly covered, filled and unfinished barrels");
            Check(barrels[5].coverChecks==1 && Of(barrels[5]).GetLong(ZDOVars.s_startTime,0)==Ticks(Morning),"fresh cover check reset uncovered barrel");
            // RecordCover postfix persists shelter transitions without spamming ZDO writes.
            var view=barrels[0].GetComponent<ZNetView>();
            Of(barrels[0]).writes=0;
            Call(typeof(SleepLoaded),"RecordCover",view,false,true);
            Same(Of(barrels[0]).writes,0,"unchanged sheltered barrel avoids ZDO write");
            Call(typeof(SleepLoaded),"RecordCover",view,true,true);
            Same(Of(barrels[0]).GetBool(SleepTimers.ShelteredKey,true),false,"exposed state persisted");
            Call(typeof(SleepLoaded),"RecordCover",view,false,true);
            Same(Of(barrels[0]).GetBool(SleepTimers.ShelteredKey,false),true,"recovered shelter state persisted");
            // RecordCover skips writes when SleepProgress is disabled (L-B).
            FeatureHandshake.SleepProgressAllowed=false;
            Of(barrels[0]).writes=0;
            Call(typeof(SleepLoaded),"RecordCover",view,true,false);
            Same(Of(barrels[0]).writes,0,"RecordCover skips disabled feature");
            FeatureHandshake.SleepProgressAllowed=true;
            Call(typeof(SleepLoaded),"RecordCover",new ZNetView(),true,false);
        }
        static void TestPickables(){
            Reset();
            var crops=Enumerable.Range(0,4).Select(_=>Load<Pickable>()).ToArray();
            crops[1].picked=false;
            crops[2].m_respawnTimeMinutes=0;
            foreach(var crop in crops){
                var data=Of(crop);
                if(crop!=crops[3])data.Set(ZDOVars.cropKind,1);
                data.Set(ZDOVars.s_picked,1);
                data.Set(ZDOVars.s_pickedTime,Ticks(Night-3000));
                crop.m_pickedTime=0;
            }
            Sleep();
            Same(crops[0].m_pickedTime,Ticks(Night-4000),"cached time synced before UpdateRespawn");
            Check(!crops[0].picked,"planted crop regrew even when m_pickedTime started at 0");
            Same(string.Join(",",crops.Select(c=>c.updates)),"1,0,0,0","unpicked, one-shot and wild pickables wait");
        }
        static void TestSmelters(){
            Reset();
            Plugin.SleepProgressScale=10;
            Plugin.SleepProgressMaxSeconds=7200;
            var loads=new[]{Load<Smelter>(),Load<Smelter>("Kiln"),Load<Smelter>()};
            var views=ZNetScene.instance.m_instances.Values.ToArray();
            for(int i=0;i<3;i++){
                loads[i].view=views[i];
                views[i].data.Set(ZDOVars.s_queued,i==2?0:i==1?50:500);
                views[i].data.Set(ZDOVars.s_fuel,i==1?0f:9f);
                views[i].data.Set(ZDOVars.s_startTime,Ticks(Morning));
            }
            Sleep();
            Same(loads[0].made,150,"no time is lost to the vanilla one hour limit");
            Same(loads[0].updates,2,"long spans are split");
            Same(loads[1].made,50,"a kiln below its saved object stops when empty");
            Same(loads[1].updates,1,"an empty kiln gets no second part");
            Same(loads[2].updates,0,"idle smelter");
        }
        static void TestSap(){
            // Root refills before collector drains; remote root tracking prevents double-drain across two collectors.
            Reset();
            var sap=Load<SapCollector>();
            var root=Load<ResourceRoot>();
            sap.pendingRoot=root;
            root.Level=0;root.m_regenPerSec=0.015f;
            Of(root).Set(ZDOVars.s_lastTime,Ticks(Morning));
            Of(sap).Set(ZDOVars.s_lastTime,Ticks(Morning));
            Sleep();
            Same(Of(sap).GetInt(ZDOVars.s_level,0),10,"root refills before collector drains");
            Same(root.Level,5f,"root refilled to 15 and drained 10");
            Same(root.rejectedDrains,0,"zero rejected drains");
            // Two collectors sharing a REMOTE root coordinate via RemoteDrained (A3).
            Reset();
            var c1=Load<SapCollector>();var c2=Load<SapCollector>();
            var remoteRoot=Load<ResourceRoot>(null,20);
            c1.m_root=remoteRoot;c2.m_root=remoteRoot;
            remoteRoot.Level=5.5f;
            Of(c1).Set(ZDOVars.s_lastTime,Ticks(Morning));
            Of(c2).Set(ZDOVars.s_lastTime,Ticks(Morning));
            Sleep();
            Same(Of(c1).GetInt(ZDOVars.s_level,0)+Of(c2).GetInt(ZDOVars.s_level,0),5,"two collectors share remote root capacity");
            Same(remoteRoot.drainRequests,5f,"remote root never over-drained");
            // Detached, dry-root, and scale=1 collectors skip safely.
            Reset();
            var detached=Load<SapCollector>();Of(detached).Set(ZDOVars.s_lastTime,Ticks(Morning));
            var dry=Load<SapCollector>();var rDry=Load<ResourceRoot>();dry.m_root=rDry;rDry.Level=1f;rDry.m_regenPerSec=0f;
            Of(dry).Set(ZDOVars.s_lastTime,Ticks(Morning));Of(rDry).Set(ZDOVars.s_lastTime,Ticks(Morning));
            Sleep();
            Same(detached.updates,1,"detached collector probed once then skipped");
            Same(dry.updates,0,"dry root collector skipped");
            Plugin.SleepProgressScale=1;
            var s1=Load<SapCollector>();var r1=Load<ResourceRoot>();s1.m_root=r1;r1.Level=20.5f;
            Of(s1).Set(ZDOVars.s_lastTime,Ticks(Morning));Of(r1).Set(ZDOVars.s_lastTime,Ticks(Morning));
            Sleep();
            Same(s1.updates,0,"scale 1 leaves sap collector untouched");
        }
        static void TestVines(){
            Reset();
            var vine=Load<Vine>();
            var done=Load<Vine>();done.IsDoneGrowing=true;
            Of(vine).Set(ZDOVars.s_plantTime,Ticks(Night));
            Of(vine).Set(ZDOVars.s_growStart,Ticks(Night+100));
            Of(done).Set(ZDOVars.s_plantTime,Ticks(Night));
            vine.m_plantTime=3;done.m_plantTime=7;
            Sleep();
            Same(vine.m_plantTime,Ticks(Night-Extra),"cached vine time");
            Same(Of(vine).GetLong(ZDOVars.s_growStart,0),Ticks(Night+100-800),"mid-sleep vine growStart prorated");
            Same(done.m_plantTime,7L,"done-growing vine skipped (L1)");
            Same(Diagnostics.events.Single(),"1500,1,0,8","an object with two timers counts once");
        }
        static void TestYoung(){
            Reset();
            var calf=Load<Growup>();
            var fresh=Load<Growup>();
            fresh.repeating=null;
            var eggs=Enumerable.Range(0,3).Select(_=>Load<EggGrow>()).ToArray();
            eggs[1].warm=false;
            eggs[2].repeating=null;
            foreach(var part in new Component[]{calf,fresh})Of(part).Set(ZDOVars.s_spawnTime,Ticks(Night-3000));
            foreach(var egg in eggs)Of(egg).Set(ZDOVars.s_growStart,(float)(Night-500));
            Sleep();
            Check(Of(calf)==null && Of(eggs[0])==null,"calf grew and warm egg hatched");
            Same(fresh.updates+eggs[1].updates+eggs[2].updates,0,"cold eggs and objects before Start");
            Same(Of(eggs[1]).GetFloat(ZDOVars.s_growStart,0f),(float)(Night-500),"cold egg time");
        }

        static Tameable Animal(string name,double fed,bool tamed,float x=0){
            var animal=Load<Tameable>(name,ZDO.Me,x);
            animal.tamed=tamed;
            var young=animal.GetComponent<Procreation>();
            if(young)young.m_offspring=ZNetScene.instance.GetPrefab("Piggy");
            if(fed>0)Of(animal).Set(ZDOVars.s_tameLastFeeding,Ticks(fed));
            return animal;
        }
        static float TamingAfter(double fed,Action<Tameable> setup=null,string name="Boar"){
            Reset();
            var animal=Animal(name,fed,false);
            if(setup!=null)setup(animal);
            Sleep();
            return animal.tamed?0:Of(animal).GetFloat(ZDOVars.s_tameTimeLeft,1800);
        }
        static void TestTaming(){
            Same(TamingAfter(Night-100),1312f,"food for 500 seconds less 12 real seconds");
            Same(TamingAfter(Night+300),1212f,"a meal during the skip counts once");
            Same(TamingAfter(Night-600),1800f,"hungry at bedtime");
            Same(TamingAfter(Night-590),1800f,"food gone before the screen cleared");
            Same(TamingAfter(0),1800f,"never fed");
            Same(TamingAfter(Night-100,a=>a.GetComponent<MonsterAI>().alerted=true),1800f,"alerted");
            Same(TamingAfter(Night-100,null,"Bear"),1800f,"not a monster");
            Same(TamingAfter(Night-100,a=>a.boost=2),824f,"vanilla taming boost");
            Same(TamingAfter(Night,a=>a.m_fedDuration=5000),312f,"limited by the sleep");
            Same(TamingAfter(Night-100,a=>Of(a).Set(ZDOVars.s_tameTimeLeft,488f)),0f,"tamed in the morning");
            // Meal deduction prevents double counting after wake-up (H2) and clears despawn flags (H3).
            Reset();
            var fadeFed=Animal("Boar",Night+450,false);
            var mind=fadeFed.GetComponent<MonsterAI>();
            mind.despawnInDay=true;mind.eventCreature=true;
            Of(fadeFed).Set(ZDOVars.s_tameTimeLeft,588f);
            Sleep();
            Check(fadeFed.tamed && fadeFed.IsHungry(),"fade meal consumed so IsHungry is true at dawn (H2)");
            Check(!mind.despawnInDay && !mind.eventCreature,"night/raid despawn flags cleared on sleep taming (H3)");
            Reset();
            var shortSkip=Animal("Boar",Night,false);
            Fall(Night,Night+200);Wake(200);
            Check(shortSkip.IsHungry(),"short skip at scale 3 consumes full 600s meal");
            Reset();
            var longMeal=Animal("Boar",Night,false);
            longMeal.m_fedDuration=5000;
            Sleep();
            Same(Of(longMeal).GetLong(ZDOVars.s_tameLastFeeding,0),Ticks(Night-Extra),"long meal preserves exact 3500s remainder");
            Check(!longMeal.IsHungry(),"long meal still fed at morning");
            Reset();
            Plugin.SleepProgressScale=1;
            var animal=Animal("Boar",Night,false);
            Sleep();
            Same(Of(animal).GetFloat(ZDOVars.s_tameTimeLeft,0),1312f,"vanilla scale still credits the skip");
            Same(Diagnostics.events.Single(),"500,1,0,8","taming record");
        }

        // Returns love points and rolls used. A pregnant animal reports -1 points.
        static string Breeds(Action<Tameable[]> setup,double fed=Night-500){
            Reset();
            var pair=new[]{Animal("Boar",fed,true),Animal("Boar",fed,true,2)};
            pair[1].GetComponent<ZNetView>().data.owner=20;
            if(setup!=null)setup(pair);
            var data=Of(pair[0]);
            Sleep();
            long pregnant=data.GetLong(ZDOVars.s_pregnant,0);
            Check(pregnant==0 || pregnant==Ticks(Morning),"pregnancy starts at the morning clock");
            return (pregnant>0?-1:data.GetInt(ZDOVars.s_lovePoints,0))+" "+UnityEngine.Random.rolls;
        }
        static Action<Tameable[]> Parent(Action<Procreation> change){return pair=>change(pair[0].GetComponent<Procreation>());}
        static void TestLove(){
            Same(Breeds(null),"-1 4","pregnant after four points, then no more rolls");
            Same(Breeds(Parent(p=>p.m_requiredLovePoints=20)),"8 8","88 seconds of food give eight tries");
            Same(Breeds(Parent(p=>p.m_pregnancyChance=.95f)),"0 8","failed rolls");
            Same(Breeds(null,Night-590),"0 0","food gone before the screen cleared");
            Same(Breeds(null,Night-700),"0 0","hungry at bedtime");
            Same(Breeds(p=>p[0].tamed=false),"0 0","wild");
            Same(Breeds(p=>p[0].GetComponent<BaseAI>().alerted=true),"0 0","alerted");
            Same(Breeds(Parent(p=>p.m_maxCreatures=2)),"0 0","crowded with adults");
            Same(Breeds(pair=>{pair[0].GetComponent<Procreation>().m_maxCreatures=3;Load<Growup>("Piggy");}),"0 0","crowded with young");
            // Breeding deducts meal time used by rolls: 58 rolls (580s) + 12s real leaves 8s, not 550s (H2).
            Reset();
            var boars=new[]{Animal("Boar",Night+450,true),Animal("Boar",Night+450,true,2)};
            boars[1].GetComponent<ZNetView>().data.owner=20;
            boars[0].GetComponent<Procreation>().m_requiredLovePoints=100;
            Sleep();
            Same(Of(boars[0]).GetLong(ZDOVars.s_tameLastFeeding,0),Ticks(Morning-592),"breeding rolls deduct 580s + 12s real from meal");
            ZNet.instance.now=Morning+9;
            Check(boars[0].IsHungry(),"only 8s remainder left after exhausted breeding rolls");
            // Failed breeding rolls that still deduct meal time are counted and stamped (L-A).
            Reset();
            var failPair=new[]{Animal("Boar",Night+450,true),Animal("Boar",Night+450,true,2)};
            failPair[1].GetComponent<ZNetView>().data.owner=20;
            failPair[0].GetComponent<Procreation>().m_pregnancyChance=0.95f;
            Sleep();
            Same(Diagnostics.events.Single(),"1500,1,0,8","failed rolls with meal consumption counted (L-A)");
            Check(Of(failPair[0]).GetLong(SleepTimers.LastSleepKey,0)>0,"failed rolls stamped with LastSleepKey");
            // Two identically fed locally owned parents get symmetric love points regardless of iteration order (M-C).
            foreach(var skipLen in new[]{500.0,200.0}){
                Reset();
                var sym=new[]{Animal("Boar",Night,true),Animal("Boar",Night,true,2)};
                sym[0].GetComponent<Procreation>().m_requiredLovePoints=100;
                sym[1].GetComponent<Procreation>().m_requiredLovePoints=100;
                Fall(Night,Night+skipLen);Wake(skipLen);
                Same(Of(sym[0]).GetInt(ZDOVars.s_lovePoints,0),58,"first parent gets 58 points for skip "+skipLen);
                Same(Of(sym[1]).GetInt(ZDOVars.s_lovePoints,0),58,"second parent gets identical 58 points (M-C) for skip "+skipLen);
            }
        }
        static void TestPartners(){
            Same(Breeds(p=>p[1].transform.position.x=4),"0 0","partner too far");
            Same(Breeds(p=>{p[1].transform.position.x=4;p[0].GetComponent<Procreation>().m_partnerCheckRange=0;}),"-1 4","no range limit");
            Same(Breeds(p=>p[1].tamed=false),"0 0","wild partner");
            Same(Breeds(p=>Of(p[1]).Set(ZDOVars.s_pregnant,5L)),"0 0","pregnant partner");
            Same(Breeds(p=>Of(p[1]).Set(ZDOVars.s_tameLastFeeding,Ticks(Night-700))),"0 0","partner hungry at bedtime");
            // Partner meal overlap caps attempts (A10 / M1).
            Same(Breeds(p=>Of(p[1]).Set(ZDOVars.s_tameLastFeeding,Ticks(Night-599)),Night),"0 0","partner 1s meal gives zero rolls");
            Same(Breeds(p=>{
                p[0].GetComponent<Procreation>().m_requiredLovePoints=20;
                Of(p[1]).Set(ZDOVars.s_tameLastFeeding,Ticks(Night-548));
            },Night),"4 4","partner 52s meal limits rolls to 4");
            Same(Breeds(p=>p[1].GetComponent<ZNetView>().data=null),"0 0","partner left the scene");
            Same(Breeds(Parent(p=>p.m_noPartnerOffspring=true)),"-1 4","no partner needed");
            Same(Breeds(Parent(p=>p.m_seperatePartner=ZNetScene.instance.GetPrefab("Hen"))),"0 0","separate partner missing");
            Same(Breeds(pair=>{
                pair[0].GetComponent<Procreation>().m_seperatePartner=ZNetScene.instance.GetPrefab("Hen");
                Animal("Hen",Night-500,true).GetComponent<ZNetView>().data.owner=20;
            }),"-1 4","separate partner");
            Same(Breeds(pair=>{
                pair[0].GetComponent<Procreation>().m_seperatePartner=ZNetScene.instance.GetPrefab("Bear");
                Animal("Bear",0,false);
            }),"-1 4","vanilla accepts partners that cannot breed");
        }
        static void TestPregnant(){
            Reset();
            var animal=Animal("Boar",Night-500,true);
            Of(animal).Set(ZDOVars.s_pregnant,Ticks(Night));
            Sleep();
            Same(Of(animal).GetLong(ZDOVars.s_pregnant,0),Ticks(Night-Extra),"loaded pregnancy");
            Plugin.SleepProgressScale=1;
            Sleep();
            Same(Of(animal).GetLong(ZDOVars.s_pregnant,0),Ticks(Night-Extra),"vanilla scale leaves pregnancy alone");
            Same(UnityEngine.Random.rolls,0,"pregnant animals never roll");
        }

        static string Cooldown(float before,bool enabled=true,bool dead=false,bool inBed=true){
            Reset();
            Plugin.SleepProgressGuardianPower=enabled;
            Player.m_localPlayer=new GameObject("me").AddComponent<Player>();
            Player.m_localPlayer.m_guardianPowerCooldown=before;
            Player.m_localPlayer.dead=dead;
            Player.m_localPlayer.inBed=inBed;
            Sleep();
            return Player.m_localPlayer.m_guardianPowerCooldown+" "+Diagnostics.events.Single();
        }
        static void TestGuardianPower(){
            Same(Cooldown(2000),"512 1500,0,0,12","cooldown less the sleep that was not real time");
            Same(Cooldown(100),"0 1500,0,0,12","cooldown stops at zero");
            Same(Cooldown(0),"0 1500,0,0,8","nothing to shorten");
            Same(Cooldown(2000,false),"2000 1500,0,0,8","setting off");
            Same(Cooldown(2000,true,true,true),"2000 1500,0,0,8","dead local player gets no cooldown credit (M3)");
            Same(Cooldown(2000,true,false,false),"2000 1500,0,0,8","host not in bed gets no cooldown credit (A8)");
            Player.m_localPlayer.m_guardianPowerCooldown=50;
            Player.m_localPlayer.inBed=true;
            Plugin.SleepProgressGuardianPower=true;
            Fall(Night,Night+5);
            Wake(5,9999);
            Same(Player.m_localPlayer.m_guardianPowerCooldown,50f,"never adds time");
            // Remote late joiner vs sleeping peer + server guardian policy (A8 / M3).
            Reset();
            var sleeper=AddPeer(20,2000,true);
            var late=AddPeer(21,2000,false);
            Sleep();
            var sleepPkg=sleeper.m_rpc.lastPacket.Copy();
            var latePkg=late.m_rpc.lastPacket.Copy();
            ZNet.instance.server=false;
            var client=new ZNetPeer();
            SleepProgress.Register(ZNet.instance,client);
            ZNet.instance.serverRpc=client.m_rpc;
            Player.m_localPlayer=new GameObject("client").AddComponent<Player>();
            Player.m_localPlayer.m_guardianPowerCooldown=1000;
            Call(Main,"EndSession");
            client.m_rpc.Deliver("ValheimQoL.SleepAdvance",client.m_rpc,latePkg);
            Same(Player.m_localPlayer.m_guardianPowerCooldown,1000f,"late joiner gets no cooldown credit (A8)");
            Call(Main,"EndSession");
            client.m_rpc.Deliver("ValheimQoL.SleepAdvance",client.m_rpc,sleepPkg);
            Same(Player.m_localPlayer.m_guardianPowerCooldown,0f,"sleeping peer gets cooldown credit");
            Player.m_localPlayer.m_guardianPowerCooldown=1000;
            Call(Main,"EndSession");
            client.m_rpc.Deliver("ValheimQoL.SleepAdvance",client.m_rpc,MakePacket(999,Night,Skip,1500,Extra,12,SleepSpan.ParticipatedFlag));
            Same(Player.m_localPlayer.m_guardianPowerCooldown,1000f,"server GuardianAllowed=false blocks client cooldown (M3)");
        }

        // Runs the rewritten method, because its effect matters more than its layout.
        static Action<T> Rewrite<T>(string method,string patch){
            var body=new DynamicMethod(method,typeof(void),new[]{typeof(T)},typeof(T),true);
            var il=body.GetILGenerator();
            var original=PatchProcessor.GetOriginalInstructions(AccessTools.Method(typeof(T),method),il);
            foreach(var code in (IEnumerable<CodeInstruction>)Call(typeof(SleepRemainder),patch,original)){
                foreach(var label in code.labels)il.MarkLabel(label);
                if(code.operand==null)il.Emit(code.opcode);
                else AccessTools.Method(typeof(ILGenerator),"Emit",new[]{typeof(OpCode),OperandType(code.operand)}).Invoke(il,new[]{(object)code.opcode,code.operand});
            }
            return (Action<T>)body.CreateDelegate(typeof(Action<T>));
        }
        static Type OperandType(object operand){
            foreach(var type in new[]{typeof(MethodInfo),typeof(FieldInfo),typeof(LocalBuilder)})if(type.IsInstanceOfType(operand))return type;
            return operand.GetType();
        }
        static string Produces(Component part,Action tick,double seconds,float product){
            var data=Of(part);
            data.Set(ZDOVars.s_product,product);
            data.Set(ZDOVars.s_lastTime,Ticks(Morning-seconds));
            ZNet.instance.now=Morning;
            tick();
            return data.GetInt(ZDOVars.s_level,0)+" "+data.GetFloat(ZDOVars.s_product,-1);
        }
        static void TestRemainder(){
            Reset();
            var hive=Load<Beehive>();
            var bees=Rewrite<Beehive>("UpdateBees","KeepHoney");
            Same(Produces(hive,()=>bees(hive),2600,100),"2 300","honey keeps the time left over below capacity");
            Same(Produces(hive,()=>bees(hive),100,300),"2 400","honey below one unit");
            // Reaching full capacity discards fractional remainder (A12).
            Same(Produces(hive,()=>bees(hive),3599,400),"4 0","full hive discards remainder");
            var sap=Load<SapCollector>();
            sap.m_root=Load<ResourceRoot>();
            var drip=Rewrite<SapCollector>("UpdateTick","KeepSap");
            Same(Produces(sap,()=>drip(sap),250,0),"2 50","sap keeps the time left over");
            sap.m_root.Level=3.5f;
            Same(Produces(sap,()=>drip(sap),560,0),"5 60","a dry root never banks whole units");
            sap.m_root.Level=20.5f;
            Same(Produces(sap,()=>drip(sap),650,0),"10 0","full sap collector discards remainder (A12)");
            // H-A: unresolved root discovery on exact-3.0 root produces 2 sap and drains 2 (zero phantom sap).
            var disc=Load<SapCollector>();var r3=Load<ResourceRoot>();
            disc.pendingRoot=r3;r3.Level=3f;
            Same(Produces(disc,()=>drip(disc),500,0),"2 0","unresolved root capped strictly to 2 units on 3.0 root (H-A)");
            Same(r3.Level,1f,"exact-3 root drained cleanly to 1.0");
            Same(r3.rejectedDrains,0,"zero rejected drains on root discovery");
            // H-B: unloaded/delayed 9/10 collector on 20-sap root gains 1 and drains exact 1 (never 10).
            var late=Load<SapCollector>();var r20=Load<ResourceRoot>();
            late.m_root=r20;r20.Level=20f;Of(late).Set(ZDOVars.s_level,9);
            Same(Produces(late,()=>drip(late),1000,0),"10 0","delayed 9/10 collector fills to 10 with 0 remainder (H-B)");
            Same(r20.drainRequests,1f,"delayed 9/10 collector drains exact 1 unit");
            Same(r20.Level,19f,"root retains 19 units after capped delayed tick");
            // CapSap returns vanilla count when feature is disabled, and 0 if root null.
            FeatureHandshake.SleepProgressAllowed=false;
            Of(hive).Set(ZDOVars.s_level,0);
            Same(Produces(hive,()=>bees(hive),2600,100),"2 0","vanilla when the feature is off");
            Same(Call(typeof(SleepRemainder),"CapSap",5,late),5,"CapSap inactive when feature off");
            FeatureHandshake.SleepProgressAllowed=true;
            var noRoot=Load<SapCollector>();
            Same(Call(typeof(SleepRemainder),"CapSap",5,noRoot),0,"CapSap returns 0 without root");
            Same(Call(typeof(SleepRemainder),"Left",5f,0f),0f,"no unit length");
            TestUnknownCode();
        }
        static class OtherVars { public static readonly int s_product=4; }
        static void TestUnknownCode(){
            var hiveField=new CodeInstruction(OpCodes.Ldfld,AccessTools.Field(typeof(Beehive),"m_secPerUnit"));
            var sapField=new CodeInstruction(OpCodes.Ldfld,AccessTools.Field(typeof(SapCollector),"m_secPerUnit"));
            var prodField=new CodeInstruction(OpCodes.Ldsfld,AccessTools.Field(typeof(ZDOVars),"s_product"));
            var wrongProd=new CodeInstruction(OpCodes.Ldsfld,AccessTools.Field(typeof(OtherVars),"s_product"));
            var minCall=new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(Mathf),"Min",new[]{typeof(int),typeof(int)}));
            var ld0=new CodeInstruction(OpCodes.Ldloc_0);
            var st0=new CodeInstruction(OpCodes.Stloc_0);
            var st1=new CodeInstruction(OpCodes.Stloc_1);
            var arg0=new CodeInstruction(OpCodes.Ldarg_0);
            var ble=new CodeInstruction(OpCodes.Ble_Un_S);
            var zero=new CodeInstruction(OpCodes.Ldc_R4,0f);
            var nop=new CodeInstruction(OpCodes.Nop);
            var badCodes=new[]{
                new[]{nop,zero},
                new[]{ld0,arg0,sapField,ble,zero,st0,prodField},
                new[]{nop,arg0,hiveField,ble,zero,st0,prodField},
                new[]{ld0,arg0,hiveField,ble,zero,st0},
                new[]{ld0,arg0,hiveField,ble,zero,st0,wrongProd},
                new[]{ld0,arg0,hiveField,ble,zero,st1,prodField},
                new[]{ld0,arg0,hiveField,ble,zero,st0,zero,st0,prodField},
                new[]{new CodeInstruction(OpCodes.Ldloc,null),arg0,hiveField,ble,zero,st0,prodField},
                new[]{ld0,arg0,hiveField,ble,prodField,zero}
            };
            foreach(var code in badCodes)
                Check(((IEnumerable<CodeInstruction>)Call(typeof(SleepRemainder),"KeepHoney",new object[]{code})).SequenceEqual(code),"unknown code stays");
            // SapCollector without unique Mathf.Min cap anchor is rejected cleanly.
            var sapNoMin=new[]{ld0,arg0,sapField,ble,zero,st0,prodField};
            var sapDupMin=new[]{ld0,arg0,sapField,ble,minCall,st1,minCall,st1,zero,st0,prodField};
            foreach(var code in new[]{sapNoMin,sapDupMin})
                Check(((IEnumerable<CodeInstruction>)Call(typeof(SleepRemainder),"KeepSap",new object[]{code})).SequenceEqual(code),"bad sap cap layout stays");
            Same(Plugin.Log.warnings,badCodes.Length+2,"each unknown or ambiguous layout warns");
            // Unrelated zero store to another local after the real product wipe is ignored (A9).
            var withNoise=new[]{ld0,arg0,hiveField,ble,zero,st0,zero,st1,prodField};
            var patched=(List<CodeInstruction>)Call(typeof(SleepRemainder),"KeepHoney",new object[]{withNoise});
            Check(patched.Count==withNoise.Length+4 && patched[10].opcode==OpCodes.Ldc_R4 && patched[11].opcode==OpCodes.Stloc_1,
                "unrelated local wipe preserved untouched");
        }

        public static string Run(){
            TestTrigger();TestReset();TestSpan();TestAuthAndFaults();
            TestUnloaded();TestUnloadedEggsAndProration();TestPickableGate();TestPartition();
            TestPlants();TestHives();TestFermenters();TestPickables();TestSmelters();TestSap();TestVines();TestYoung();
            TestTaming();TestLove();TestPartners();TestPregnant();TestGuardianPower();TestRemainder();
            return "Passed "+assertions+" sleep progress assertions.";
        }
    }
}
'@

function Get-MethodBody($Module, [string]$Type, [string]$Name) {
    return ,(@($Module.GetType($Type).Methods | Where-Object { $_.Name -eq $Name -and $_.HasBody })[0].Body.Instructions)
}

function Assert-Vanilla([bool]$Ok, [string]$Message) {
    if (!$Ok) { throw "Review $Message for this game version" }
}

# The skip begins before m_sleeping is set, and m_sleeping clears before players wake.
function Test-VanillaSleep($Module) {
    $sleep=Get-MethodBody $Module 'Game' 'UpdateSleeping'
    $steps=@($sleep | Where-Object {
        $_.Operand.Name -in 'SkipToMorning' -or ($_.OpCode.Name -eq 'stfld' -and $_.Operand.Name -eq 'm_sleeping') -or
        $_.Operand -in 'SleepStart','SleepStop'
    } | ForEach-Object { if ($_.Operand -is [string]) { $_.Operand } else { $_.Operand.Name } })
    Assert-Vanilla (($steps -join ' ') -eq 'm_sleeping SleepStop SkipToMorning m_sleeping SleepStart') 'the sleep sequence'
    $skip=Get-MethodBody $Module 'EnvMan' 'UpdateTimeSkip'
    Assert-Vanilla (@($skip | Where-Object { $_.Operand.Name -eq 'SetNetTime' }).Count -eq 1) 'the time skip'
}

# Each rule here decides a clamp, a guard or an update call in the sleep files.
function Test-VanillaTimers($Module) {
    $plant=@(Get-MethodBody $Module 'Plant' 'SUpdate' | ForEach-Object { $_ })
    $gate=@($plant | Where-Object { $_.OpCode.Name -eq 'ldfld' -and $_.Operand.Name -eq 'm_updateTime' })
    Assert-Vanilla ($gate[0].Previous.Previous.OpCode.Name -eq 'ldarg.1' -and $gate[0].Next.OpCode.Name -like 'ble.un*' -and
        $gate[0].Next.Next.OpCode.Name -eq 'ret') 'the plant update gate'
    $cap=@(Get-MethodBody $Module 'Smelter' 'UpdateSmelter' | ForEach-Object { $_ } | Where-Object { $_.Operand -eq 3600 })
    Assert-Vanilla ($cap.Count -eq 2) 'the one hour smelter limit'
    $tap=@(Get-MethodBody $Module 'Fermenter' 'RPC_Tap' | ForEach-Object { $_ } | Where-Object { $_.Operand.Name -eq 's_startTime' })
    Assert-Vanilla ($tap[0].Next.Next.Next.Operand.FullName -eq 'System.Void ZDO::Set(System.Int32,System.Int32,System.Boolean)') 'the stale fermenter time'
    $status=$Module.GetType('Fermenter/Status').Fields | Where-Object { $_.Name -eq 'Fermenting' }
    Assert-Vanilla ($status.Constant -eq 1) 'the fermenter status'
    $ready=@(Get-MethodBody $Module 'Pickable' 'ShouldRespawn' | ForEach-Object { $_ } | Where-Object { $_.Operand.Name -eq 's_pickedTime' })
    Assert-Vanilla ($ready.Count -eq 1) 'the saved pickable time'
    foreach ($type in 'Growup','EggGrow') {
        $start=@(Get-MethodBody $Module $type 'Start' | ForEach-Object { $_ })
        Assert-Vanilla ('GrowUpdate' -in $start.Operand -and 'InvokeRepeating' -in $start.Operand.Name) "$type startup"
    }
}

function Test-VanillaAnimals($Module) {
    $roll=@(Get-MethodBody $Module 'Procreation' 'Procreate' | ForEach-Object { $_ } | Where-Object { $_.Operand.Name -eq 'm_pregnancyChance' })
    Assert-Vanilla ($roll.Count -eq 1 -and $roll[0].Previous.Previous.Operand.Name -eq 'get_value' -and
        $roll[0].Next.OpCode.Name -like 'bgt*' -and $roll[0].Next.Next.OpCode.Name -eq 'ret') 'the love roll'
    $taming=@(Get-MethodBody $Module 'Tameable' 'TamingUpdate' | ForEach-Object { $_ }).Operand.Name | Where-Object { $_ }
    $order='IsTamed IsHungry IsAlerted DecreaseRemainingTime GetRemainingTime Tame'.Split(' ')
    Assert-Vanilla ((($taming | Where-Object { $_ -in $order }) -join ' ') -eq ($order -join ' ')) 'the taming update'
}

# Only the listed systems advance, and the two magnitude settings stay in range.
function Test-PluginContract([string]$Path) {
    $plugin=[Mono.Cecil.AssemblyDefinition]::ReadAssembly($Path).MainModule
    $kinds=@($plugin.GetType('ValheimQoL.SleepKind').Fields | Where-Object { $_.HasConstant }).Name -join ' '
    if ($kinds -cne 'None Plant Beehive Fermenter Pickable Smelter ResourceRoot SapCollector Vine Growup EggGrow Procreation Tameable') {
        throw "Unexpected sleep systems: $kinds"
    }
    $bind=Get-MethodBody $plugin 'ValheimQoL.Plugin' 'BindSleepConfig'
    $bounds=@($bind | Where-Object { $_.Operand.Name -eq 'Clamp' } | ForEach-Object { "$($_.Previous.Previous.Operand)..$($_.Previous.Operand)" })
    if (($bounds -join ' ') -ne '1..10 540..7200') { throw "Unexpected sleep limits: $bounds" }
    $names=@($bind | Where-Object { $_.Operand -is [string] -and $_.Operand -like 'SleepProgress*' }).Operand -join ' '
    if ($names -cne 'SleepProgress SleepProgressScale SleepProgressMaxSeconds SleepProgressWildPickables SleepProgressGuardianPower') {
        throw "Unexpected sleep settings: $names"
    }
}

function Assert-RewriteOperands([string]$Type, [string]$Method, $After, [int]$At) {
    $load=$After[$At-3]; $store=$After[$At+1]
    if ($After[$At-4].opcode.Name -ne 'ldarg.0' -or $After[$At-1].operand.Name -ne 'm_secPerUnit' -or
        $load.opcode.Name.Replace('ldloc','stloc') -ne $store.opcode.Name -or
        $load.operand -ne $store.operand) { throw "Wrong remainder value in $Type.$Method" }
}

# Rewrites the installed game's own methods, without running them.
function Test-VanillaRewrite([string]$Type, [string]$Method, [string]$Patch, [string]$Helper, [int]$ExtraOps) {
    $flags=[Reflection.BindingFlags]'NonPublic,Instance,Static'
    $read=[HarmonyLib.PatchProcessor].GetMethods() | Where-Object {
        $_.Name -eq 'GetOriginalInstructions' -and $_.GetParameters()[1].ParameterType.IsByRef
    }
    $arguments=@($script:vanillaAssembly.GetType($Type,$true).GetMethod($Method,$flags),$null)
    $before=$read.Invoke($null,$arguments)
    $labels=@($before | ForEach-Object { $_.labels }).Count
    $fixture=[ValheimQoL.SleepTests].Assembly.GetType('ValheimQoL.SleepRemainder',$true)
    $after=$fixture.GetMethod($Patch,$flags).Invoke($null,@(,$before))
    $at=-1
    for ($i=0; $i -lt $after.Count; $i++) { if ($after[$i].operand.Name -eq $Helper) { $at=$i } }
    if ($at -lt 4 -or $after.Count -ne $before.Count + $ExtraOps) { throw "No remainder in $Type.$Method" }
    if (@($after | ForEach-Object { $_.labels }).Count -ne $labels) { throw "Lost a branch target in $Type.$Method" }
    Assert-RewriteOperands $Type $Method $after $at
}

$game=Get-ValheimDir
$script:vanillaAssembly=Import-ValheimTestCore $game @('netstandard','UnityEngine.CoreModule','UnityEngine','UnityEngine.PhysicsModule','assembly_utils','assembly_guiutils','SoftReferenceableAssets','Splatform','assembly_valheim')
$null=Import-TestAssembly "$game\BepInEx\core\MonoMod.RuntimeDetour.dll"
$vanilla=[Mono.Cecil.AssemblyDefinition]::ReadAssembly("$game\valheim_Data\Managed\assembly_valheim.dll").MainModule
Test-VanillaSleep $vanilla
Test-VanillaTimers $vanilla
Test-VanillaAnimals $vanilla
Test-PluginContract "$PSScriptRoot\..\artifacts\ValheimQoL.dll"
Import-SourceFixture 'SleepProgress' $source @('SleepProgress','SleepTimers','SleepLoaded','SleepAnimals','SleepRemainder') @("/reference:$game\BepInEx\core\0Harmony.dll",'/nowarn:0649')
Test-VanillaRewrite 'Beehive' 'UpdateBees' 'KeepHoney' 'LeftHive' 4
Test-VanillaRewrite 'SapCollector' 'UpdateTick' 'KeepSap' 'LeftSap' 6
[ValheimQoL.SleepTests]::Run()
