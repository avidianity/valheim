# Exercise sleep time advancement against small doubles that keep the vanilla update rules.
$ErrorActionPreference='Stop'
. "$PSScriptRoot\loader.ps1"
$source=@'
using System;
using System.Collections.Generic;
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
    static class Random {
        public static float roll=.9f;
        public static int rolls;
        public static float value {get{rolls++;return roll;}}
    }
}

struct Vector2s {}
struct ZDOID {public int id;}
static class ZDOVars {
    public const int s_plantTime=1,s_lastTime=2,s_level=3,s_product=4,s_startTime=5,s_content=6,s_picked=7,s_pickedTime=8,
        s_queued=9,s_fuel=10,s_growStart=11,s_spawnTime=12,s_tameLastFeeding=13,s_tameTimeLeft=14,s_pregnant=15,
        s_lovePoints=16,s_accTime=17,cropKind=18;
}
// Vanilla keeps one table per type, so an int and a long can share a key.
class ZDO {
    public const long Me=10;
    public int prefab;
    public long owner=Me;
    public Vector3 at;
    public int writes;
    readonly Dictionary<int,long> longs=new Dictionary<int,long>();
    readonly Dictionary<int,int> ints=new Dictionary<int,int>();
    readonly Dictionary<int,float> floats=new Dictionary<int,float>();
    static T Find<T>(Dictionary<int,T> table,int key,T missing){T x;return table.TryGetValue(key,out x)?x:missing;}
    public int GetPrefab(){return prefab;}
    public Vector3 GetPosition(){return at;}
    public bool HasOwner(){return owner!=0;}
    public long GetOwner(){return owner;}
    public long GetLong(int key,long missing){return Find(longs,key,missing);}
    public int GetInt(int key,int missing){return Find(ints,key,missing);}
    public float GetFloat(int key,float missing){return Find(floats,key,missing);}
    public bool GetBool(int key,bool missing){return GetInt(key,missing?1:0)!=0;}
    public void Set(int key,long value){longs[key]=value;writes++;}
    public void Set(int key,int value){ints[key]=value;writes++;}
    public void Set(int key,float value){floats[key]=value;writes++;}
}
class ZNetView:Component {
    public ZDO data;
    public bool IsValid(){return data!=null;}
    public bool IsOwner(){return data!=null && data.owner==ZRoutedRpc.instance.id;}
    public ZDO GetZDO(){return data;}
}
class ZNetPeer {
    public Vector3 at;
    public Vector3 GetRefPos(){return at;}
}
class ZNet:Component {
    public static ZNet instance;
    public bool server=true;
    public double now;
    public readonly List<string> log=new List<string>();
    public readonly Dictionary<long,ZNetPeer> peers=new Dictionary<long,ZNetPeer>();
    public bool IsServer(){return server;}
    public double GetTimeSeconds(){return now;}
    public DateTime GetTime(){return new DateTime(SleepTests.Ticks(now));}
    public ZNetPeer GetPeer(long id){ZNetPeer peer;peers.TryGetValue(id,out peer);return peer;}
    void SendNetTime(){log.Add("clock "+now);}
    void StopAll(bool suspending){}
}
class ZNetScene:Component {
    public static ZNetScene instance;
    public readonly Dictionary<ZDO,ZNetView> m_instances=new Dictionary<ZDO,ZNetView>();
    public readonly Dictionary<int,GameObject> m_namedPrefabs=new Dictionary<int,GameObject>();
    public bool HaveInstance(ZDO data){return m_instances.ContainsKey(data);}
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
class RoutedMethod<T,U,V,B,K> {public delegate void Method(long sender,T a,U b,V c,B d,K e);}
class ZRoutedRpc {
    public const long Everybody=0;
    public static ZRoutedRpc instance;
    public long id=ZDO.Me,server=ZDO.Me;
    public string method;
    public object[] sent;
    Delegate handler;
    long GetServerPeerID(){return server;}
    public void Register<T,U,V,B,K>(string name,RoutedMethod<T,U,V,B,K>.Method f){
        if(handler!=null)throw new ArgumentException("duplicate "+name);
        method=name;
        handler=f;
    }
    // Vanilla runs the sender's own handler before it returns.
    public void InvokeRoutedRPC(long target,string name,params object[] args){
        ZNet.instance.log.Add("rpc "+target+" "+name);
        sent=args;
        Deliver(id,args);
    }
    public void Deliver(long sender,params object[] args){handler.DynamicInvoke(new object[]{sender}.Concat(args).ToArray());}
}
class EnvMan:Component {
    public bool skipping;
    public bool IsTimeSkipping(){return skipping;}
    public void SkipToMorning(){}
}
class Game {void UpdateSleeping(){}}
class Player:Component {
    public static Player m_localPlayer;
    public float m_guardianPowerCooldown;
}
static class Utils {public static string GetPrefabName(GameObject target){return target.name.Split('(')[0];}}

abstract class Part:MonoBehaviour {
    public int updates;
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
    void IncreseLevel(int i){Data.Set(ZDOVars.s_level,Math.Min(m_maxHoney,Data.GetInt(ZDOVars.s_level,0)+i));}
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
    public bool m_exposed,m_hasRoof=true,ready;
    Status GetStatus(){
        if(Data.GetInt(ZDOVars.s_content,0)==0)return Status.Empty;
        return Since(ZDOVars.s_startTime)>m_fermentationDuration?Status.Ready:Status.Fermenting;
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
        long time=Data.GetLong(ZDOVars.s_pickedTime,0);
        if(time<=1 || Since(ZDOVars.s_pickedTime)>m_respawnTimeMinutes*60)picked=false;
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
    public float Level {get{return Data.GetFloat(ZDOVars.s_level,m_maxLevel);}set{Data.Set(ZDOVars.s_level,Math.Min(m_maxLevel,value));}}
    void UpdateTick(){updates++;Level+=m_regenPerSec*(float)Elapsed();}
}
class SapCollector:Part {
    public int m_maxLevel=10;
    public float m_secPerUnit=100;
    public ResourceRoot m_root;
    void IncreseLevel(int i){Data.Set(ZDOVars.s_level,Math.Min(m_maxLevel,Data.GetInt(ZDOVars.s_level,0)+i));}
    float Time(){return (float)Elapsed();}
    void UpdateTick(){
        updates++;
        float time=Time();
        if(Data.GetInt(ZDOVars.s_level,0)>=m_maxLevel || m_root.Level<=1f)return;
        float product=Data.GetFloat(ZDOVars.s_product,0f);
        product+=time;
        if(product>m_secPerUnit){
            int count=(int)(product/m_secPerUnit);
            count=Math.Min((int)m_root.Level,count);
            if(count>0){
                IncreseLevel(count);
                m_root.Level-=count;
            }
            product=0f;
        }
        Data.Set(ZDOVars.s_product,product);
    }
}
class Vine:Part {public long m_plantTime;}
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
class MonsterAI:BaseAI {}
class Tameable:Part {
    public float m_fedDuration=600,m_tamingTime=1800,boost=1;
    public bool tamed;
    public bool IsTamed(){return tamed;}
    void DecreaseRemainingTime(float seconds){Data.Set(ZDOVars.s_tameTimeLeft,Math.Max(0f,GetRemainingTime()-seconds*boost));}
    float GetRemainingTime(){return Data.GetFloat(ZDOVars.s_tameTimeLeft,m_tamingTime);}
    void Tame(){tamed=true;}
}
class Procreation:Part {
    public float m_updateInterval=10,m_totalCheckRange=10,m_partnerCheckRange=3,m_pregnancyChance=.5f;
    public int m_maxCreatures=5,m_requiredLovePoints=4;
    public GameObject m_offspring,m_seperatePartner,m_noPartnerOffspring;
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
        public class Logger {public int warnings;public void LogWarning(string text){warnings++;}}
        public static readonly Logger Log=new Logger();
        public static bool SleepProgress,SleepProgressWildPickables,SleepProgressGuardianPower;
        public static float SleepProgressScale,SleepProgressMaxSeconds;
    }
    static class FeatureHandshake {public static bool SleepProgressAllowed;}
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
            ZRoutedRpc.instance=new ZRoutedRpc();
            sky=new GameObject("sky").AddComponent<EnvMan>();
            Player.m_localPlayer=null;
            BaseAI.BaseAIInstances.Clear();
            Diagnostics.events.Clear();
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
            var data=new ZDO{prefab=ZNetScene.instance.m_namedPrefabs.First(p=>p.Value.name==name).Key,owner=owner,at=new Vector3{x=x}};
            ZDOMan.instance.m_objectsByID.Add(new ZDOID{id=++nextId},data);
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
            var mind=target.GetComponent<BaseAI>();
            if(mind)BaseAI.BaseAIInstances.Add(mind);
            return target.GetComponentInChildren<T>(true);
        }
        static ZDO Of(Component part){return part.GetComponent<ZNetView>().data;}

        static void Fall(double seconds=Night){
            ZNet.instance.now=seconds;
            Time.realtimeSinceStartup=100;
            Call(Main,"BeginSkip",sky);
        }
        static void Wake(double skipped=Skip,float real=12){
            ZNet.instance.now+=skipped;
            Time.realtimeSinceStartup+=real;
            Finish(true,false);
        }
        static void Finish(bool before,bool after){
            var args=new object[]{before,null};
            Call(Main,"BeforeSleepCheck",args);
            Call(Main,"AfterSleepCheck",after,args[1]);
        }
        static void Sleep(){Fall();Wake();}

        static void TestTrigger(){
            Reset();
            var plant=Save("Plant");
            plant.Set(ZDOVars.s_plantTime,Ticks(Night));
            plant.writes=0;
            Finish(true,false);
            Fall();
            Finish(false,false);
            Finish(false,true);
            Finish(true,true);
            Same(plant.writes+Diagnostics.events.Count,0,"only a finished sleep counts");
            Wake();
            Same(plant.writes,1,"finished sleep");
            Finish(true,false);
            Same(Diagnostics.events.Count,1,"one advance per sleep");
            Fall();
            Wake(1);
            Same(Diagnostics.events.Count,1,"no skipped time");
            Fall();
            FeatureHandshake.SleepProgressAllowed=false;
            Wake();
            FeatureHandshake.SleepProgressAllowed=true;
            Finish(true,false);
            Same(Diagnostics.events.Count,1,"feature not allowed");
            ZNet.instance.server=false;
            Sleep();
            Same(Diagnostics.events.Count,1,"a client never starts an advance");
        }
        static void TestReset(){
            Reset();
            Fall();
            Call(Main,"EndSession");
            Wake();
            Fall();
            Call(Main,"EndScene",ZNetScene.instance);
            Wake();
            Same(Diagnostics.events.Count,0,"leaving the world forgets the sleep");
            Reset();
            Fall();
            Call(Main,"EndScene",new GameObject("old").AddComponent<ZNetScene>());
            sky.skipping=true;
            ZNet.instance.now+=300;
            Call(Main,"BeginSkip",sky);
            sky.skipping=false;
            Wake(200);
            Same(ZRoutedRpc.instance.sent[0],Night,"a repeated skip keeps the first start");
            Plugin.SleepProgress=false;
            ZRoutedRpc.instance=new ZRoutedRpc();
            Call(Main,"BeginScene",ZNetScene.instance.m_namedPrefabs);
            Same(ZRoutedRpc.instance.method,null,"disabled feature adds no message");
        }

        static void Spans(float scale,float max,double skipped,double effective,double extra,int flags,string label){
            Plugin.SleepProgressScale=scale;
            Plugin.SleepProgressMaxSeconds=max;
            Fall();
            Wake(skipped);
            var sent=ZRoutedRpc.instance.sent;
            Check(sent.SequenceEqual(new object[]{Night,effective,extra,12.0,flags}),label+" "+string.Join(",",sent));
        }
        static void TestSpan(){
            Reset();
            Sleep();
            Same(string.Join("|",ZNet.instance.log),"clock "+Morning+"|rpc 0 ValheimQoL.SleepAdvance","clock goes out before the advance");
            Same(ZNet.instance.now,Morning,"the world clock stays at vanilla morning");
            Same(Diagnostics.events.Single(),"1500,0,0,8","server record");
            Spans(3,1800,700,1800,1100,2,"capped sleep");
            Spans(3,540,700,540,0,2,"a cap below the vanilla skip adds nothing");
            Spans(1,1800,700,700,0,0,"vanilla scale");
            Plugin.SleepProgressWildPickables=true;
            Spans(10,7200,700,7000,6300,1,"server's wild setting travels with the advance");
            Fall();
            Wake(Skip,-5);
            Same(ZRoutedRpc.instance.sent[3],0.0,"real time never goes backwards");
        }

        static void Rewinds(string name,int key,Action<ZDO> setup,long floor=1){
            foreach(var pair in new[]{new[]{Ticks(Night),Ticks(Night-Extra)},new[]{Ticks(5),floor},new[]{floor,floor},new[]{floor-1,floor-1},new[]{0L,0L}}){
                Reset();
                var data=Save(name);
                if(setup!=null)setup(data);
                data.Set(key,pair[0]);
                data.writes=0;
                Sleep();
                Same(data.GetLong(key,-1),pair[1],name+" saved time "+pair[0]);
                Same(data.writes,pair[0]<floor?0:1,name+" writes for "+pair[0]);
                Same(Diagnostics.events.Single(),"1500,0,"+data.writes+",8",name+" record");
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
            Stays("Smelter",ZDOVars.s_startTime,d=>d.Set(ZDOVars.s_queued,1),"smelter without fuel");
            Stays("Smelter",ZDOVars.s_startTime,d=>d.Set(ZDOVars.s_fuel,1f),"smelter without ore");
            Stays("SapCollector",ZDOVars.s_lastTime,d=>d.Set(ZDOVars.s_level,10),"full sap collector");
            Stays("Fireplace",ZDOVars.s_startTime,d=>{},"excluded system");
        }
        static void TestUnloadedEggs(){
            foreach(var pair in new[]{new[]{100000f,99000f},new[]{500f,1f},new[]{1f,1f},new[]{0f,0f}}){
                Reset();
                var egg=Save("EggGrow");
                egg.Set(ZDOVars.s_growStart,pair[0]);
                Sleep();
                Same(egg.GetFloat(ZDOVars.s_growStart,-1),pair[1],"egg saved time "+pair[0]);
            }
            Plugin.SleepProgressScale=1;
            var warm=Save("EggGrow");
            warm.Set(ZDOVars.s_growStart,100000f);
            Load<EggGrow>();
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
            ZNet.instance.peers[20]=new ZNetPeer{at=new Vector3{x=2000}};
            var mine=Planted(Of(Load<Plant>()));
            var loadedRemote=Planted(Of(Load<Plant>(null,20)));
            var loadedUnowned=Planted(Of(Load<Plant>(null,0)));
            var remote=Planted(Save("Plant",20,2050));
            var left=Planted(Save("Plant",20,9000));
            var offline=Planted(Save("Plant",30,2050));
            var stale=Planted(Save("Plant",ZDO.Me,9000));
            var free=Planted(Save("Plant"));
            Sleep();
            Same(Diagnostics.events.Single(),"1500,1,4,8","loaded and unloaded counts");
            foreach(var data in new[]{mine,left,offline,stale,free})Same(Gained(data),Extra,"advanced exactly once");
            foreach(var data in new[]{loadedRemote,loadedUnowned,remote})Same(data.writes,0,"left to its owner");
            // The same message now reaches the peer that owns the other two.
            var sent=ZRoutedRpc.instance.sent;
            var scene=ZNetScene.instance;
            var view=new GameObject("Plant(Clone)").AddComponent<ZNetView>();
            view.gameObject.AddComponent<Plant>();
            view.data=remote;
            scene.m_instances.Add(remote,view);
            ZNet.instance.server=false;
            ZRoutedRpc.instance.id=20;
            ZRoutedRpc.instance.Deliver(ZDO.Me,sent);
            Same(Diagnostics.events.Last(),"1500,2,0,0","client record");
            foreach(var data in new[]{mine,left,offline,stale,free,loadedRemote,remote})Same(Gained(data),Extra,"still exactly once");
        }
        static void TestSender(){
            Reset();
            var plant=Planted(Of(Load<Plant>()));
            var args=new object[]{Night,1500.0,1000.0,12.0,0};
            ZNet.instance.now=Morning;
            ZRoutedRpc.instance.Deliver(20,args);
            FeatureHandshake.SleepProgressAllowed=false;
            ZRoutedRpc.instance.Deliver(ZDO.Me,args);
            FeatureHandshake.SleepProgressAllowed=true;
            Same(plant.writes+Diagnostics.events.Count,0,"only a matching server may advance time");
            ZRoutedRpc.instance.Deliver(ZDO.Me,args);
            Same(Gained(plant),Extra,"server message");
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
            var barrels=Enumerable.Range(0,5).Select(_=>Load<Fermenter>()).ToArray();
            barrels[1].m_exposed=true;
            barrels[2].m_hasRoof=false;
            foreach(var barrel in barrels){
                Of(barrel).Set(ZDOVars.s_content,barrel==barrels[3]?0:5);
                Of(barrel).Set(ZDOVars.s_startTime,Ticks(Night-(barrel==barrels[4]?5000:1000)));
            }
            Sleep();
            Check(barrels[0].ready,"mead is ready in the morning");
            Same(string.Join(",",barrels.Select(b=>b.updates)),"1,0,0,0,0","only covered, filled and unfinished barrels");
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
                crop.m_pickedTime=7;
            }
            Sleep();
            Same(crops[0].m_pickedTime,Ticks(Night-4000),"cached time follows the saved one");
            Check(!crops[0].picked,"planted crop regrew");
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
            Reset();
            var sap=Load<SapCollector>();
            var root=Load<ResourceRoot>();
            sap.m_root=root;
            root.Level=0;
            Of(root).Set(ZDOVars.s_lastTime,Ticks(Morning));
            Of(sap).Set(ZDOVars.s_lastTime,Ticks(Morning));
            Sleep();
            Same(Of(sap).GetInt(ZDOVars.s_level,0),10,"the root refills before the collector drains it");
            Same(root.updates*10+sap.updates,11,"one update each");
        }
        static void TestVines(){
            Reset();
            var vine=Load<Vine>();
            Of(vine).Set(ZDOVars.s_plantTime,Ticks(Night));
            Of(vine).Set(ZDOVars.s_growStart,Ticks(Night+100));
            vine.m_plantTime=3;
            Sleep();
            Same(vine.m_plantTime,Ticks(Night-Extra),"cached vine time");
            Same(Of(vine).GetLong(ZDOVars.s_growStart,0),Ticks(Night+100-Extra),"vine growth start");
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
        }
        static void TestPartners(){
            Same(Breeds(p=>p[1].transform.position.x=4),"0 0","partner too far");
            Same(Breeds(p=>{p[1].transform.position.x=4;p[0].GetComponent<Procreation>().m_partnerCheckRange=0;}),"-1 4","no range limit");
            Same(Breeds(p=>p[1].tamed=false),"0 0","wild partner");
            Same(Breeds(p=>Of(p[1]).Set(ZDOVars.s_pregnant,5L)),"0 0","pregnant partner");
            Same(Breeds(p=>Of(p[1]).Set(ZDOVars.s_tameLastFeeding,Ticks(Night-700))),"0 0","partner hungry at bedtime");
            Same(Breeds(p=>p[1].GetComponent<ZNetView>().data=null),"0 0","partner left the scene");
            Same(Breeds(Parent(p=>p.m_noPartnerOffspring=p.m_offspring)),"-1 4","no partner needed");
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

        static string Cooldown(float before,bool enabled=true){
            Reset();
            Plugin.SleepProgressGuardianPower=enabled;
            Player.m_localPlayer=new GameObject("me").AddComponent<Player>();
            Player.m_localPlayer.m_guardianPowerCooldown=before;
            Sleep();
            return Player.m_localPlayer.m_guardianPowerCooldown+" "+Diagnostics.events.Single();
        }
        static void TestGuardianPower(){
            Same(Cooldown(2000),"512 1500,0,0,12","cooldown less the sleep that was not real time");
            Same(Cooldown(100),"0 1500,0,0,12","cooldown stops at zero");
            Same(Cooldown(0),"0 1500,0,0,8","nothing to shorten");
            Same(Cooldown(2000,false),"2000 1500,0,0,8","setting off");
            Player.m_localPlayer.m_guardianPowerCooldown=50;
            Plugin.SleepProgressGuardianPower=true;
            Fall();
            Wake(5,9999);
            Same(Player.m_localPlayer.m_guardianPowerCooldown,50f,"never adds time");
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
            Same(Produces(hive,()=>bees(hive),2600,100),"2 300","honey keeps the time left over");
            Same(Produces(hive,()=>bees(hive),100,300),"2 400","honey below one unit");
            var sap=Load<SapCollector>();
            sap.m_root=Load<ResourceRoot>();
            var drip=Rewrite<SapCollector>("UpdateTick","KeepSap");
            Same(Produces(sap,()=>drip(sap),250,0),"2 50","sap keeps the time left over");
            sap.m_root.Level=3;
            Same(Produces(sap,()=>drip(sap),560,0),"5 60","a dry root never banks whole units");
            FeatureHandshake.SleepProgressAllowed=false;
            Same(Produces(hive,()=>bees(hive),2600,100),"4 0","vanilla when the feature is off");
            FeatureHandshake.SleepProgressAllowed=true;
            Same(Call(typeof(SleepRemainder),"Left",5f,0f),0f,"no unit length");
            TestUnknownCode();
        }
        static void TestUnknownCode(){
            var field=new CodeInstruction(OpCodes.Ldfld,AccessTools.Field(typeof(Beehive),"m_secPerUnit"));
            var zero=new CodeInstruction(OpCodes.Ldc_R4,0f);
            var nop=new CodeInstruction(OpCodes.Nop);
            foreach(var code in new[]{new[]{nop,zero},new[]{zero,nop,nop,field,nop},new[]{nop,nop,field,zero,nop}})
                Check(((IEnumerable<CodeInstruction>)Call(typeof(SleepRemainder),"KeepHoney",new object[]{code})).SequenceEqual(code),"unknown code stays");
            Same(Plugin.Log.warnings,3,"each unknown layout warns");
        }

        public static string Run(){
            TestTrigger();TestReset();TestSpan();
            TestUnloaded();TestUnloadedEggs();TestPickableGate();TestPartition();TestSender();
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

# Rewrites the installed game's own methods, without running them.
function Test-VanillaRewrite([string]$Type, [string]$Method, [string]$Patch) {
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
    for ($i=0; $i -lt $after.Count; $i++) { if ($after[$i].operand.Name -eq 'Left') { $at=$i } }
    if ($at -lt 3 -or $after.Count -ne $before.Count + 3) { throw "No remainder in $Type.$Method" }
    if (@($after | ForEach-Object { $_.labels }).Count -ne $labels) { throw "Lost a branch target in $Type.$Method" }
    $load=$after[$at-3]; $store=$after[$at+1]
    if ($after[$at-1].operand.Name -ne 'm_secPerUnit' -or $load.opcode.Name.Replace('ldloc','stloc') -ne $store.opcode.Name -or
        $load.operand -ne $store.operand) { throw "Wrong remainder value in $Type.$Method" }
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
Test-VanillaRewrite 'Beehive' 'UpdateBees' 'KeepHoney'
Test-VanillaRewrite 'SapCollector' 'UpdateTick' 'KeepSap'
[ValheimQoL.SleepTests]::Run()
