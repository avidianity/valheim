# Exercise mining, gathering, planting and uproot telemetry against small vanilla doubles.
$ErrorActionPreference='Stop'
. "$PSScriptRoot\loader.ps1"
$source=@'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using ValheimQoL;
using Item=ItemDrop.ItemData;

namespace UnityEngine {
    class Object {
        public string name="";
        bool destroyed;
        public static implicit operator bool(Object value){return value!=null && !value.destroyed;}
        public static void Destroy(Object value){value.destroyed=true;}
        public static GameObject Instantiate(GameObject source,Transform parent,bool world){return new GameObject(source.name);}
    }
    class Component:Object {
        public GameObject gameObject;
        public Transform transform {get{return gameObject.transform;}}
        public T GetComponent<T>() where T:class {return gameObject.GetComponent<T>();}
        public T GetComponentInParent<T>() where T:class {return gameObject.GetComponent<T>();}
    }
    class MonoBehaviour:Component {}
    class GameObject:Object {
        readonly List<Component> parts=new List<Component>();
        public Transform transform;
        public GameObject(string id=""){name=id;transform=AddComponent<Transform>();}
        public void SetActive(bool value){}
        public T AddComponent<T>() where T:Component,new(){
            var part=new T{gameObject=this,name=name};
            parts.Add(part);
            return part;
        }
        public T GetComponent<T>() where T:class {return parts.OfType<T>().FirstOrDefault();}
    }
    class Transform:Component {
        public Vector3 position,forward;
        public void SetParent(Transform parent,bool world){}
    }
    struct Vector3 {
        public float x,y,z;
        public static readonly Vector3 up=new Vector3{y=1};
        public static float Distance(Vector3 a,Vector3 b){return Math.Abs(a.x-b.x);}
        public static Vector3 operator+(Vector3 a,Vector3 b){return new Vector3{x=a.x+b.x,y=a.y+b.y,z=a.z+b.z};}
        public static Vector3 operator*(Vector3 a,float k){return new Vector3{x=a.x*k,y=a.y*k,z=a.z*k};}
    }
    struct Quaternion {public static readonly Quaternion identity=new Quaternion();}
    struct Color32 {public Color32(byte r,byte g,byte b,byte a){}}
    struct RaycastHit {public Collider collider;public Vector3 point;}
    class Collider:Component {}
    class Sprite:Object {}
    class Shader:Object {public static Shader Find(string id){return null;}}
    class Material:Object {public Material(Shader shader){}}
    class LineRenderer:Component {
        public Material sharedMaterial;
        public bool useWorldSpace,loop;
        public Color32 startColor,endColor;
        public float startWidth,endWidth;
        public int positionCount;
        public void SetPosition(int i,Vector3 point){}
    }
    class SerializeField:Attribute {}
    static class Time {public static float time;}
    static class Application {public static bool isBatchMode=false;}
    static class Physics {
        public static RaycastHit aim;
        public static bool Raycast(Vector3 from,Vector3 to,out RaycastHit hit,float range,int mask){hit=aim;return true;}
    }
    static class Mathf {
        public static float Round(float x){return (float)Math.Round(x);}
        public static float Clamp(float x,float low,float high){return Math.Max(low,Math.Min(high,x));}
    }
}

static class Stable {
    public static int GetStableHashCode(this string text){
        int hash=17;
        foreach(char c in text)hash=unchecked(hash*31+c);
        return hash;
    }
}
struct ZDOID {
    public int id;
    public static bool operator==(ZDOID a,ZDOID b){return a.id==b.id;}
    public static bool operator!=(ZDOID a,ZDOID b){return a.id!=b.id;}
    public override bool Equals(object other){return other is ZDOID && ((ZDOID)other).id==id;}
    public override int GetHashCode(){return id;}
}
static class ZDOVars {public const int s_health=1,s_pickedTime=2,s_rightItem=3,s_cheated=4;}
class ZDO {
    public int prefab,rightItem;
    public long owner=1,picked;
    public readonly Dictionary<int,float> floats=new Dictionary<int,float>();
    readonly HashSet<int> flags=new HashSet<int>();
    public int GetPrefab(){return prefab;}
    public float GetFloat(int key,float missing){float x;return floats.TryGetValue(key,out x)?x:missing;}
    public long GetLong(int key,long missing){return picked;}
    public int GetInt(int key,int missing){return key==ZDOVars.s_rightItem?rightItem:missing;}
    public bool GetBool(int key,bool missing){return flags.Contains(key);}
    public void Set(int key,bool on){if(on)flags.Add(key);else flags.Remove(key);}
}
class ZNetView:Component {
    public bool m_persistent=true;
    public ZDO data=new ZDO();
    public Action<long> request;
    public int sent;
    public bool IsValid(){return data!=null;}
    public bool IsOwner(){return data!=null && data.owner==1;}
    public bool HasOwner(){return data.owner!=0;}
    public ZDO GetZDO(){return data;}
    public void Register(string id,Action<long> callback){request=callback;}
    public void InvokeRPC(string id){sent++;}
}
class ZNet:Component {
    public static ZNet instance;
    public DateTime now=new DateTime(2030,1,1);
    public DateTime GetTime(){return now;}
    public bool IsDedicated(){return false;}
    void StopAll(bool suspending){}
}
class ZNetScene:Component {
    public static ZNetScene instance;
    public bool enabled=true;
    public readonly Dictionary<string,GameObject> prefabs=new Dictionary<string,GameObject>();
    public GameObject GetPrefab(string id){GameObject found;return prefabs.TryGetValue(id,out found)?found:null;}
    public void Destroy(GameObject target){target.GetComponent<ZNetView>().data=null;}
}
class HitData {
    public enum HitType {Undefined=0,Structural=15}
    public HitType m_hitType;
    public short m_toolTier;
    public ZDOID m_attacker;
    public bool weakWorld;
    public bool CheckToolTier(int tier,bool allowZero){
        return !(weakWorld && (tier>0 || !allowZero)) && m_toolTier>=tier;
    }
}
class Hittable:Component {public int m_minToolTier=1;}
class MineRock:Hittable {public Collider[] m_hitAreas;}
class MineRock5:Hittable {
    class HitArea {public float m_health;}
    List<HitArea> m_hitAreas=new List<HitArea>();
    public void Fill(params float[] health){m_hitAreas.AddRange(health.Select(h=>h<0?null:new HitArea{m_health=h}));}
    public void Break(int index){m_hitAreas[index].m_health=0f;}
    public void Forget(){m_hitAreas=null;}
}
class TreeBase:Hittable {}
class TreeLog:Hittable {}
class Destructible:Hittable {}
class Attack {}
class Heightmap:Component {public enum Biome {Meadows=1,Swamp=2}}
class Pickable:Component {
    public bool m_picked;
    public long m_pickedTime;
    public float m_respawnTimeMinutes;
    public GameObject m_itemPrefab;
    void SetPicked(bool state){m_picked=state;}
}
class Plant:Component {
    public enum Status {Healthy,NoSun,NoSpace}
    float GetGrowTime(){return 2400.4f;}
}
class PieceTable:MonoBehaviour {
    public List<GameObject> m_pieces=new List<GameObject>();
    public List<Piece.PieceCategory> m_categories=new List<Piece.PieceCategory>();
}
class Piece:Component {
    public enum PieceCategory {Misc}
    public class Requirement {public ItemDrop m_resItem;public int m_amount,m_amountPerLevel;public bool m_recover;}
    public PieceCategory m_category;
    public string m_name,m_description;
    public Sprite m_icon;
    public bool m_canBeRemoved,m_noInWater,m_notOnFloor,m_groundOnly,m_clipGround;
    public Requirement[] m_resources;
    public void SetInvalidPlacementHeightlight(bool on){}
}
class ItemDrop:Component {
    public class ItemData {
        public enum Skill {Swords=1,Pickaxes=12}
        public class SharedData {
            public string m_name="";
            public bool m_questItem;
            public Sprite[] m_icons={new Sprite(),new Sprite()};
            public Skill m_skillType=Skill.Pickaxes;
            public PieceTable m_buildPieces;
        }
        public SharedData m_shared=new SharedData();
        public GameObject m_dropPrefab;
        public int m_stack=1,m_quality=1,m_worldLevel,m_variant;
        public float m_durability=1;
        public bool m_cheated;
        public Sprite GetIcon(){return new Sprite();}
        public float GetMaxDurability(){return 150.9f;}
        public ItemData Clone(){return (ItemData)MemberwiseClone();}
    }
    public static int dropped;
    public Item m_itemData=new Item();
    public bool ready=true;
    public bool CanPickup(bool delay){return ready || !delay;}
    public static void DropItem(Item item,int count,Vector3 at,Quaternion turn){dropped+=count;}
}
class Inventory {
    public Item held;
    public bool room;
    public float weight;
    public bool ContainsItem(Item item){return ReferenceEquals(held,item);}
    public bool CanAddItem(Item item,int stack){return room;}
    public int GetEmptySlots(){return 3;}
    public float GetTotalWeight(){return weight;}
}
class Humanoid:Component {
    public Inventory bag=new Inventory();
    public bool teleporting,knownKey;
    public Item rightItem;
    public Inventory GetInventory(){return bag;}
    public bool IsTeleporting(){return teleporting;}
    public bool HaveUniqueKey(string id){return knownKey;}
    Item GetRightItem(){return rightItem;}
}
class MessageHud {public enum MessageType {Center}}
class Player:Humanoid {
    public enum PlacementStatus {Valid=0,MoreSpace=5,NeedCultivated=9}
    public static Player m_localPlayer;
    public float m_maxPlaceDistance=5,m_removePressedTime,limit=300;
    public int m_placeRayMask,m_buildRemoveDebt;
    public bool dead=false;
    public ZDOID GetZDOID(){return new ZDOID{id=7};}
    public float GetMaxCarryWeight(){return limit;}
    public Heightmap.Biome GetCurrentBiome(){return Heightmap.Biome.Swamp;}
    public bool IsDead(){return dead;}
    public long GetPlayerID(){return 1;}
    public void Message(MessageHud.MessageType type,string text){}
}
enum GlobalKeys {NoBuildCost}
class ZoneSystem:Component {
    public static ZoneSystem instance;
    public bool free;
    public bool GetGlobalKey(GlobalKeys key){return free;}
    public bool GetGroundHeight(Vector3 at,out float height){height=at.y;return true;}
}
class Location {public static bool IsInsideNoBuildLocation(Vector3 at){return false;}}
class GameCamera:Component {public static GameCamera instance;}
class Game {public static int m_worldLevel=0;}
static class ZLog {public static void Log(string text){}}

namespace ValheimQoL {
    static class Plugin {public static bool PlantingEnabled=true;}
    static class FeatureHandshake {public static bool PlantingAllowed=true;}
    static class BuildChests {
        public static Player requester;
        public static Player Requester(long sender){return requester;}
        public static bool WardAccess(Player player,Vector3 at){return true;}
    }
    static class Diagnostics {
        public static bool enabled=true;
        public static readonly List<KeyValuePair<DiagEvent,string>> events=new List<KeyValuePair<DiagEvent,string>>();
        public static readonly List<DiagEvent> counts=new List<DiagEvent>();
        public static readonly int[] hits=new int[4];
        public static bool Allows(DiagEvent code){return enabled;}
        public static void Event(DiagEvent code,int a=0,int b=0,int c=0,int d=0){
            events.Add(new KeyValuePair<DiagEvent,string>(code,a+","+b+","+c+","+d));
        }
        public static void Count(DiagEvent code,int n=1){counts.Add(code);}
        public static void Tally(DiagEvent code,int bucket,int n=1){
            if(code!=DiagEvent.ResourceHit)throw new Exception("Unexpected tally");
            hits[bucket]+=n;
        }
        public static long StartTimer(){return 1;}
        public static void Elapsed(DiagEvent code,long start){}
    }

    public static class MiningFarmingTests {
        static readonly Type Mining=typeof(MiningTelemetry),Farming=typeof(FarmingTelemetry),Patch=typeof(MushroomPatch);
        static Player player;
        static int assertions;

        static void Check(bool ok,string label){
            if(!ok)throw new Exception(label+" ["+string.Join(" ",Diagnostics.events.Select(e=>e.Key+":"+e.Value))+"]");
            assertions++;
        }
        static object Call(Type type,string name,params object[] args){
            try{return AccessTools.Method(type,name).Invoke(null,args);}
            catch(TargetInvocationException error){throw error.InnerException;}
        }
        static void Reset(){
            Diagnostics.events.Clear();
            Diagnostics.counts.Clear();
            Array.Clear(Diagnostics.hits,0,4);
        }
        // Each step must produce exactly this record and nothing else.
        static void Only(DiagEvent code,int a,int b,int c,int d,string label){
            Check(Diagnostics.events.Count==1 && Diagnostics.events[0].Key==code &&
                Diagnostics.events[0].Value==a+","+b+","+c+","+d,label);
            Diagnostics.events.Clear();
        }
        static void Silent(string label){Check(Diagnostics.events.Count==0,label);}
        static void Hits(string expected,string label){
            Check(string.Join(",",Diagnostics.hits)==expected,label+" "+string.Join(",",Diagnostics.hits));
            Array.Clear(Diagnostics.hits,0,4);
        }
        static T Make<T>(out ZNetView view,int prefab=50) where T:Component,new(){
            var target=new GameObject("target");
            view=target.AddComponent<ZNetView>();
            view.data.prefab=prefab;
            return target.AddComponent<T>();
        }

        static object Before(string name,Component target,ZNetView view,HitData hit){
            var args=new object[]{target,view,hit,null};
            Call(Mining,name,args);
            return args[3];
        }
        static void Strike<T>(string suffix,HitData hit,Action<ZNetView> vanilla) where T:Component,new(){
            ZNetView view;
            var target=Make<T>(out view);
            var state=Before("Before"+suffix,target,view,hit);
            vanilla(view);
            Call(Mining,"After"+suffix,view,state);
        }
        static void TestWhole<T>(string suffix,string bucket,bool allowsZero) where T:Hittable,new(){
            var hit=new HitData{m_toolTier=2,m_attacker=new ZDOID{id=7}};
            Strike<T>(suffix,hit,v=>v.data.floats[ZDOVars.s_health]=5);
            Silent(suffix+" survived");
            Hits(bucket,suffix+" hit");
            Strike<T>(suffix,hit,v=>v.data=null);
            Only(DiagEvent.ResourceDestroyed,50,2,1,-1,suffix+" destroyed with its ZDO");
            Hits(bucket,suffix+" final hit");
            Strike<T>(suffix,hit,v=>v.data.floats[ZDOVars.s_health]=0);
            Only(DiagEvent.ResourceDestroyed,50,2,1,-1,suffix+" health crossed zero");
            Hits(bucket,suffix+" crossing hit");
            hit.m_toolTier=0;
            Strike<T>(suffix,hit,v=>{});
            Only(DiagEvent.ToolTooWeak,50,0,1,1,suffix+" too hard");
            Hits("0,0,0,1",suffix+" too hard tally");
            TestWorldLevel<T>(suffix,allowsZero);
        }
        static void TestWorldLevel<T>(string suffix,bool allowsZero) where T:Hittable,new(){
            ZNetView view;
            var target=Make<T>(out view);
            target.m_minToolTier=0;
            var state=Before("Before"+suffix,target,view,new HitData{weakWorld=true});
            Call(Mining,"After"+suffix,view,state);
            Check((Diagnostics.hits[3]==0)==allowsZero,suffix+" follows vanilla tier zero rule");
            Reset();
        }
        static void TestIgnoredHits(){
            ZNetView view;
            var tree=Make<TreeBase>(out view);
            var hit=new HitData();
            view.data.owner=2;
            Call(Mining,"AfterTree",view,Before("BeforeTree",tree,view,hit));
            view.data.owner=1;
            view.data.floats[ZDOVars.s_health]=0;
            Call(Mining,"AfterTree",view,Before("BeforeTree",tree,view,hit));
            view.data.floats.Clear();
            Call(Mining,"AfterTree",view,Before("BeforeTree",tree,view,null));
            Call(Mining,"AfterTree",null,Before("BeforeTree",tree,null,hit));
            Diagnostics.enabled=false;
            Call(Mining,"AfterTree",view,Before("BeforeTree",tree,view,hit));
            Diagnostics.enabled=true;
            Silent("remote, dead, empty and disabled hits");
            Hits("0,0,0,0","ignored hits are not counted");
            Call(Mining,"AfterTree",view,Before("BeforeTree",tree,view,hit));
            Only(DiagEvent.ToolTooWeak,50,0,1,0,"another attacker");
            Player.m_localPlayer=null;
            Call(Mining,"AfterTree",view,Before("BeforeTree",tree,view,hit));
            Player.m_localPlayer=player;
            Only(DiagEvent.ToolTooWeak,50,0,1,0,"dedicated server");
            Reset();
        }
        static void StrikeArea(int area,float left,bool destroyObject,int count=6){
            ZNetView view;
            var rock=Make<MineRock>(out view);
            var areas=count>0?Enumerable.Range(0,count).Select(_=>new GameObject().AddComponent<Collider>()).ToArray():null;
            rock.m_hitAreas=areas;
            var args=new object[]{rock,view,areas,new HitData{m_toolTier=3},area,null};
            Call(Mining,"BeforeRock",args);
            view.data.floats[("Health"+area).GetStableHashCode()]=left;
            if(destroyObject)view.data=null;
            Call(Mining,"AfterRock",view,area,args[5]);
        }
        static void TestRocks(){
            StrikeArea(4,10,false);
            Silent("rock area survived");
            StrikeArea(4,0,false);
            Only(DiagEvent.ResourceDestroyed,50,3,1,4,"rock area broke");
            StrikeArea(4,0,true);
            Only(DiagEvent.ResourceDestroyed,50,3,1,4,"last rock area removed the object");
            Hits("3,0,0,0","rock hits");
            StrikeArea(-1,0,false);
            StrikeArea(256,0,false);
            StrikeArea(6,0,false,6);
            StrikeArea(1,0,false,0);
            Silent("invalid rock areas");
            Hits("0,0,0,0","invalid areas are not counted");
            TestVeins();
        }
        static void TestVeins(){
            StrikeVein(1,HitData.HitType.Undefined,false);
            Silent("vein survived");
            StrikeVein(1,HitData.HitType.Undefined,true);
            Only(DiagEvent.ResourceDestroyed,50,3,1,1,"vein area broke");
            Hits("2,0,0,0","vein hits");
            StrikeVein(1,HitData.HitType.Structural,true);
            Only(DiagEvent.ResourceDestroyed,50,3,1,1,"unsupported area collapsed");
            Hits("0,0,0,0","collapse is not a tool hit");
            StrikeVein(1,HitData.HitType.Undefined,false,0);
            Only(DiagEvent.ToolTooWeak,50,0,1,0,"weak tool on an intact area");
            Hits("0,0,0,1","weak vein hit");
            // Broken, missing, below range and past the end. None is a real hit.
            foreach(int area in new[]{0,2,-1,3})foreach(short tier in new short[]{0,3})
                StrikeVein(area,HitData.HitType.Undefined,false,tier);
            StrikeVein(1,HitData.HitType.Undefined,false,3,true);
            TestVeinGuards();
            Silent("stale vein areas");
            Hits("0,0,0,0","stale vein areas are not counted");
        }
        static void TestVeinGuards(){
            // Stale health refreshed inside DamageArea (already broken) must not log.
            ZNetView view;
            var vein=Make<MineRock5>(out view);
            vein.Fill(0,20,-1);
            var args=new object[]{vein,view,new HitData{m_toolTier=3},1,null};
            Call(Mining,"BeforeVein",args);
            vein.Break(1);
            Call(Mining,"AfterVein",vein,1,false,args[4]);
            // Diagnostics disabled bypasses reflection before touching vein fields.
            Diagnostics.enabled=false;
            var offArgs=new object[]{null,view,new HitData{m_toolTier=3},1,null};
            Call(Mining,"BeforeVein",offArgs);
            Diagnostics.enabled=true;
            // Reflection fault disables vein probe safely without throwing.
            var field=AccessTools.Field(Mining,"veinAreas");
            var saved=field.GetValue(null);
            try {
                var badArgs=new object[]{null,view,new HitData{m_toolTier=3},1,null};
                Call(Mining,"BeforeVein",badArgs);
                Check(field.GetValue(null)==null,"veinAreas cleared after reflection failure");
                Call(Mining,"BeforeVein",args);
            } finally { field.SetValue(null,saved); }
        }
        static void StrikeVein(int area,HitData.HitType type,bool broke,short tier=3,bool unloaded=false){
            ZNetView view;
            var vein=Make<MineRock5>(out view);
            vein.Fill(0,20,-1);
            if(unloaded)vein.Forget();
            var args=new object[]{vein,view,new HitData{m_toolTier=tier,m_hitType=type},area,null};
            Call(Mining,"BeforeVein",args);
            Call(Mining,"AfterVein",vein,area,broke,args[4]);
        }

        static void Swing(Humanoid who,Item weapon,float after){
            var args=new object[]{who,weapon,null};
            Call(Mining,"BeforeSwing",args);
            if(weapon!=null)weapon.m_durability=after;
            Call(Mining,"AfterSwing",weapon,args[2]);
        }
        static void TestBrokenTools(){
            var pick=new Item{m_quality=3,m_durability=1};
            pick.m_shared.m_name="$item_pickaxe";
            Swing(player,pick,0.5f);
            Silent("usable tool");
            Swing(player,pick,-0.5f);
            Only(DiagEvent.ToolBroken,"$item_pickaxe".GetStableHashCode(),3,150,12,"tool broke");
            Swing(player,pick,-1);
            pick.m_durability=1;
            Swing(new GameObject().AddComponent<Player>(),pick,0);
            Swing(player,null,0);
            Silent("already broken, other player and unarmed");
        }

        static void Pickup(GameObject target,bool result=false){
            Call(Mining,"AfterPickup",player,target,true,result);
        }
        static void TestPickup(){
            var target=new GameObject();
            Pickup(null);
            Pickup(target);
            var drop=target.AddComponent<ItemDrop>();
            var item=drop.m_itemData;
            item.m_stack=8;
            item.m_dropPrefab=new GameObject("Stone");
            player.bag.weight=150;
            Pickup(target);
            Only(DiagEvent.PickupBlocked,"Stone".GetStableHashCode(),8,3,50,"no room");
            player.limit=0;
            Pickup(target);
            Only(DiagEvent.PickupBlocked,"Stone".GetStableHashCode(),8,3,999,"no carry limit");
            player.limit=300;
            TestPickupRefusals(target,drop);
        }
        static void TestPickupRefusals(GameObject target,ItemDrop drop){
            Pickup(target,true);
            player.teleporting=true;
            Pickup(target);
            player.teleporting=false;
            drop.ready=false;
            Pickup(target);
            drop.ready=true;
            player.bag.held=drop.m_itemData;
            Pickup(target);
            player.bag.held=null;
            drop.m_itemData.m_shared.m_questItem=player.knownKey=true;
            Pickup(target);
            player.knownKey=false;
            TestBrokenVariants(target,drop.m_itemData);
            player.bag.room=true;
            Pickup(target);
            player.bag.room=false;
            Call(Mining,"AfterPickup",new GameObject().AddComponent<Player>(),target,true,false);
            Silent("failures unrelated to inventory room");
        }

        // Vanilla rejects these before it looks for room.
        static void TestBrokenVariants(GameObject target,Item item){
            var icons=item.m_shared.m_icons;
            item.m_variant=icons.Length;
            Pickup(target);
            item.m_variant=0;
            item.m_shared.m_icons=new Sprite[0];
            Pickup(target);
            item.m_shared.m_icons=null;
            Pickup(target);
            item.m_shared.m_icons=icons;
            Silent("items without a valid icon");
            item.m_variant=icons.Length-1;
            Pickup(target);
            item.m_variant=0;
            Check(Diagnostics.events.Count==1,"last variant still reports a full inventory");
            Diagnostics.events.Clear();
        }

        static void Carry(Player who,bool heavy){Call(Mining,"AfterEncumbered",who,heavy);}
        static void TestEncumbrance(){
            Carry(player,false);
            Silent("starts unburdened");
            player.bag.weight=301.6f;
            Carry(player,true);
            Only(DiagEvent.EncumberedChanged,1,302,300,3,"became encumbered");
            Carry(player,true);
            Carry(new GameObject().AddComponent<Player>(),false);
            Silent("no repeats or other players");
            Carry(player,false);
            Only(DiagEvent.EncumberedChanged,0,302,300,3,"recovered");
            Carry(player,true);
            Reset();
            Call(Mining,"ResetSession");
            Carry(player,true);
            Only(DiagEvent.EncumberedChanged,1,302,300,3,"new session starts again");
            var next=Player.m_localPlayer=new GameObject().AddComponent<Player>();
            Carry(next,false);
            Silent("respawned player starts unburdened");
            Player.m_localPlayer=player;
        }

        static void Place(Piece piece,Player.PlacementStatus status,bool result,Exception error){
            Call(Farming,"AfterPlanting",player,piece,status,result,error);
        }
        static void TestPlanting(){
            Place(null,Player.PlacementStatus.Valid,true,null);
            Place(new GameObject("wall").AddComponent<Piece>(),Player.PlacementStatus.Valid,true,null);
            Silent("not a plant");
            var sapling=new GameObject("sapling_carrot").AddComponent<Piece>();
            sapling.gameObject.AddComponent<Plant>();
            int carrot="sapling_carrot".GetStableHashCode();
            Place(sapling,Player.PlacementStatus.Valid,true,null);
            Only(DiagEvent.PlantResult,carrot,0,1,2,"vanilla crop planted");
            Place(sapling,Player.PlacementStatus.NeedCultivated,false,null);
            Only(DiagEvent.PlantResult,carrot,9,0,2,"vanilla crop refused");
            var source=new GameObject("RaspberryBush");
            var recipe=new GameObject("ValheimQoL_RaspberryBush").AddComponent<Piece>();
            var originals=(Dictionary<GameObject,GameObject>)AccessTools.Field(typeof(Planting),"Originals").GetValue(null);
            originals.Add(recipe.gameObject,source);
            int bush="RaspberryBush".GetStableHashCode();
            Place(recipe,Player.PlacementStatus.Valid,true,null);
            Only(DiagEvent.PlantResult,bush,0,3,2,"mod recipe planted");
            Place(recipe,Player.PlacementStatus.Valid,false,new Exception());
            Only(DiagEvent.PlantResult,bush,0,6,2,"mod recipe threw");
            originals.Clear();
        }

        static void Pick(ZNetView view,bool already,bool after,int bonus){
            var args=new object[]{view,already,null};
            Call(Farming,"BeforePick",args);
            if(after)view.data=null;
            Call(Farming,"AfterPick",bonus,after,args[2]);
        }
        static void TestHarvest(){
            ZNetView view;
            var crop=Make<Pickable>(out view,60);
            crop.m_respawnTimeMinutes=59.6f;
            Pick(view,true,false,0);
            Pick(view,false,false,0);
            Silent("already picked or refused");
            view.data.owner=2;
            Pick(view,false,false,0);
            view.data.owner=1;
            Silent("another owner");
            Pick(view,false,true,2);
            Only(DiagEvent.CropHarvest,60,2,0,0,"first wild harvest");
            TestCropTags(crop,view);
            Call(Farming,"BeforePick",new object[]{null,false,null});
            Silent("no network view");
        }
        static void TestCropTags(Pickable crop,ZNetView view){
            int[] tags={(int)AccessTools.Field(Patch,"Planted").GetValue(null),Planting.PlantedBerry,Planting.PlantedPickable};
            for(int i=0;i<tags.Length;i++){
                view.data=new ZDO{prefab=60,picked=ZNet.instance.now.AddMinutes(-90).Ticks};
                view.data.Set(tags[i],true);
                Call(Farming,"BeforeRegrow",crop,false,view,true);
                Only(DiagEvent.CropRegrown,60,90,60,i+1,"planted crop regrew");
                Pick(view,false,true,0);
                Only(DiagEvent.CropHarvest,60,0,90,i+1,"planted crop harvested");
            }
            view.data=new ZDO{prefab=60,picked=1};
            Call(Farming,"BeforeRegrow",crop,true,view,true);
            Call(Farming,"BeforeRegrow",crop,false,view,false);
            view.data.owner=2;
            Call(Farming,"BeforeRegrow",crop,false,view,true);
            view.data.owner=1;
            Silent("not an owned regrowth");
            Call(Farming,"BeforeRegrow",crop,false,view,true);
            Only(DiagEvent.CropRegrown,60,0,60,0,"ready at once marker");
            view.data.picked=ZNet.instance.now.AddMinutes(5).Ticks;
            Call(Farming,"BeforeRegrow",crop,false,view,true);
            Only(DiagEvent.CropRegrown,60,0,60,0,"clock moved backwards");
            view.data.picked=5;
            ZNet.instance=null;
            Call(Farming,"BeforeRegrow",crop,false,view,true);
            Only(DiagEvent.CropRegrown,60,0,60,0,"no session clock");
            ZNet.instance=new GameObject().AddComponent<ZNet>();
        }
        static void Grow(Plant plant,ZNetView view,Plant.Status before,Plant.Status after){
            var args=new object[]{before,null};
            Call(Farming,"BeforeHealth",args);
            Call(Farming,"AfterHealth",plant,120.9,view,after,args[1]);
        }
        static void TestStunted(){
            ZNetView view;
            var plant=Make<Plant>(out view,70);
            Grow(plant,view,Plant.Status.Healthy,Plant.Status.Healthy);
            Grow(plant,view,Plant.Status.NoSun,Plant.Status.NoSun);
            Grow(plant,view,Plant.Status.NoSun,Plant.Status.Healthy);
            view.data.owner=2;
            Grow(plant,view,Plant.Status.Healthy,Plant.Status.NoSun);
            view.data.owner=1;
            Silent("no owned change for the worse");
            Grow(plant,view,Plant.Status.Healthy,Plant.Status.NoSpace);
            Only(DiagEvent.CropStunted,70,2,120,2400,"plant lacks space");
            Grow(plant,view,Plant.Status.NoSpace,Plant.Status.NoSun);
            Only(DiagEvent.CropStunted,70,1,120,2400,"plant has a new problem");
        }

        static readonly int Red="Pickable_Mushroom".GetStableHashCode();
        static MushroomPatch Planted(out ZNetView view){
            var crop=Make<Pickable>(out view,Red);
            crop.m_itemPrefab=new GameObject("Mushroom");
            crop.m_itemPrefab.AddComponent<ItemDrop>();
            MushroomPatch.Mark(view);
            Silent("crop tagged");
            return crop.GetComponent<MushroomPatch>();
        }
        static void Uproot(MushroomPatch patch,Player who){
            AccessTools.Method(Patch,"Remove").Invoke(patch,new object[]{who});
        }
        static void Denied(int reason,int remote,string label){
            Check(Diagnostics.counts.SequenceEqual(new[]{DiagEvent.UprootDenied}),label+" counted once");
            Diagnostics.counts.Clear();
            Only(DiagEvent.UprootResult,Red,reason,remote,0,label);
        }
        static void TestTagFailure(){
            ZNetView view;
            Make<Pickable>(out view,Red);
            view.data.owner=2;
            MushroomPatch.Mark(view);
            Only(DiagEvent.CropTagFailed,Red,1,0,0,"tag needs the owner");
            Make<Piece>(out view,Red);
            MushroomPatch.Mark(view);
            Only(DiagEvent.CropTagFailed,Red,2,0,0,"tag needs a pickable");
            view.data.prefab=1;
            MushroomPatch.Mark(view);
            view.data=null;
            MushroomPatch.Mark(view);
            MushroomPatch.Mark(null);
            Silent("other objects are not crops");
        }
        static void TestLocalUproot(){
            ZNetView view;
            var patch=Planted(out view);
            view.data.owner=0;
            Call(Patch,"TryUproot",patch,player);
            Denied(1,0,"nobody owns the crop");
            view.data.owner=2;
            player.transform.position.x=50;
            Call(Patch,"TryUproot",patch,player);
            Denied(2,0,"remote crop out of reach");
            view.data.owner=1;
            Call(Patch,"TryUproot",patch,player);
            Denied(2,0,"own crop out of reach");
            player.transform.position.x=0;
            view.data.owner=2;
            Call(Patch,"TryUproot",patch,player);
            Check(view.sent==1,"owner asked");
            Silent("the owner reports the outcome");
            view.data.owner=1;
            Call(Patch,"TryUproot",patch,player);
            Only(DiagEvent.UprootResult,Red,0,0,MushroomPatch.Cost,"uprooted with refund");
            Check(ItemDrop.dropped==MushroomPatch.Cost && Diagnostics.counts.Contains(DiagEvent.PatchUprooted),"refund dropped");
            Diagnostics.counts.Clear();
        }
        static void TestUprootFaults(){
            ZNetView view;
            var patch=Planted(out view);
            view.data.Set((int)AccessTools.Field(Patch,"Planted").GetValue(null),false);
            Uproot(patch,player);
            Denied(4,0,"tag missing");
            patch=Planted(out view);
            patch.GetComponent<Pickable>().m_itemPrefab=null;
            Uproot(patch,player);
            Only(DiagEvent.UprootResult,Red,5,0,0,"refund item missing");
            patch=Planted(out view);
            var scene=ZNetScene.instance;
            ZNetScene.instance=null;
            Uproot(patch,player);
            ZNetScene.instance=scene;
            Only(DiagEvent.UprootResult,Red,5,0,0,"scene missing");
            ZoneSystem.instance.free=true;
            Uproot(patch,player);
            ZoneSystem.instance.free=false;
            Only(DiagEvent.UprootResult,Red,0,0,0,"free build has no refund");
            Diagnostics.counts.Clear();
        }
        static void Destroyed(MushroomPatch patch){AccessTools.Method(Patch,"OnDestroy").Invoke(patch,null);}
        static void Leave(ZNetScene scene){Call(Patch,"ClearWorld",scene);}
        static void Debt(int expected,string label){
            Check(player.m_buildRemoveDebt==expected,label+" debt "+player.m_buildRemoveDebt);
            player.m_buildRemoveDebt=0;
        }
        // Ask another peer to uproot, then destroy the crop after a delay.
        static MushroomPatch Ask(int clicks,float answer){
            ZNetView view;
            var patch=Planted(out view);
            view.data.owner=2;
            for(int i=0;i<clicks;i++)Call(Patch,"TryUproot",patch,player);
            Check(view.sent==clicks,"requests sent");
            Time.time+=answer;
            return patch;
        }
        static void TestRemoteDebt(){
            player.m_buildRemoveDebt=0;
            var patch=Ask(1,1);
            Debt(0,"request alone");
            Destroyed(patch);
            Destroyed(patch);
            Debt(1,"accepted request");
            Destroyed(Ask(3,1));
            Debt(1,"repeated request");
            patch=Ask(1,6);
            Debt(0,"denied request");
            Destroyed(patch);
            Debt(0,"crop destroyed long after a denied request");
            patch=Ask(1,1);
            player.transform.position.x=50;
            Destroyed(patch);
            player.transform.position.x=0;
            Debt(0,"crop unloaded with distance");
            TestDebtLifetime();
        }
        static void TestDebtLifetime(){
            var patch=Ask(1,1);
            Player.m_localPlayer=null;
            Destroyed(patch);
            Player.m_localPlayer=player;
            Debt(0,"no local player");
            patch=Ask(1,1);
            Leave(ZNetScene.instance);
            Destroyed(patch);
            Debt(0,"leaving the world");
            patch=Ask(1,1);
            Call(Patch,"ShutdownWorld",ZNetScene.instance);
            Destroyed(patch);
            Debt(0,"scene shutdown cleared pending debt");
            patch=Ask(1,1);
            ZNetScene.instance.enabled=false;
            Destroyed(patch);
            ZNetScene.instance.enabled=true;
            Debt(0,"scene shutdown disabled ZNetScene");
            patch=Ask(1,1);
            patch.GetComponent<ZNetView>().data.owner=1;
            Call(Patch,"TryUproot",patch,player);
            Destroyed(patch);
            Debt(1,"ownership arrived after the request");
            Reset();
        }

        static int Refund(bool placedFree,bool removedFree){
            ZNetView view;
            ZoneSystem.instance.free=placedFree;
            var patch=Planted(out view);
            ZoneSystem.instance.free=removedFree;
            ItemDrop.dropped=0;
            Uproot(patch,player);
            ZoneSystem.instance.free=false;
            Reset();
            return ItemDrop.dropped;
        }
        static void TestFreeBuildRefund(){
            Check(Refund(true,false)==0,"free crop refunds nothing once costs return");
            Check(Refund(false,true)==0,"no refund while building is free");
            Check(Refund(false,false)==MushroomPatch.Cost,"paid crop without the free flag refunds normally");
        }

        static GameObject Plantable(string id,float minutes){
            ZNetView view;
            var crop=Make<Pickable>(out view,id.GetStableHashCode());
            crop.gameObject.name=id;
            crop.m_respawnTimeMinutes=minutes;
            crop.m_itemPrefab=new GameObject("Item");
            crop.m_itemPrefab.AddComponent<ItemDrop>();
            return ZNetScene.instance.prefabs[id]=crop.gameObject;
        }
        static void TestPlantsThatNeverRegrow(){
            var tool=ZNetScene.instance.prefabs["Cultivator"]=new GameObject("Cultivator");
            var table=new GameObject().AddComponent<PieceTable>();
            tool.AddComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces=table;
            Plantable("Pickable_Thistle",0);
            Plantable("Pickable_Dandelion",240);
            Plantable("RaspberryBush",0);
            Call(typeof(Planting),"Register",ZNetScene.instance,true);
            Check(table.m_pieces.Select(p=>p.name).SequenceEqual(new[]{"ValheimQoL_RaspberryBush","ValheimQoL_Pickable_Dandelion"}),
                "only regrowing pickables become recipes");
            Call(typeof(Planting),"ClearRecipes");
            Reset();
            foreach(float minutes in new[]{0f,240f}){
                var crop=Plantable("Pickable_Thistle",minutes);
                var view=crop.GetComponent<ZNetView>();
                view.data.picked=77;
                Call(typeof(Planting),"MarkOtherPickable",view);
                var pickable=crop.GetComponent<Pickable>();
                Check(pickable.m_picked==minutes>0 && pickable.m_pickedTime==(minutes>0?77:0),"timer starts only for regrowing crops");
            }
            TestTimerWithoutNetworkData();
        }
        static void TestTimerWithoutNetworkData(){
            ZNetView view;
            var crop=Make<Pickable>(out view);
            crop.m_respawnTimeMinutes=240;
            view.data=null;
            MushroomPatch.StartPlantedTimer(crop,view);
            MushroomPatch.StartPlantedTimer(crop,null);
            Check(crop.m_picked && crop.m_pickedTime==0,"picked crop that lost its network data");
        }

        static Player.PlacementStatus Nearby(float spacing,float distance){
            var ghost=new GameObject("ghost");
            ghost.AddComponent<Piece>();
            ghost.AddComponent<MushroomPreview>().Spacing=spacing;
            ghost.transform.position.x=distance;
            var args=new object[]{ghost,Player.PlacementStatus.Valid};
            Call(Patch,"CheckSpacing",args);
            return (Player.PlacementStatus)args[1];
        }
        static void TestSpacing(){
            ZNetView view;
            Check(AccessTools.Field(typeof(MushroomPreview),"Spacing").IsDefined(typeof(SerializeField),false),
                "spacing survives cloning into the ghost");
            Leave(ZNetScene.instance);
            Planted(out view);
            Check(Nearby(1,0.7f)==Player.PlacementStatus.MoreSpace,"berry too close to a mushroom");
            Check(Nearby(0.5f,0.7f)==Player.PlacementStatus.Valid,"mushrooms may be closer");
            Leave(ZNetScene.instance);
            Make<Pickable>(out view,"RaspberryBush".GetStableHashCode());
            Call(typeof(Planting),"MarkBerry",view);
            Check(Nearby(0.5f,0.7f)==Player.PlacementStatus.MoreSpace,"mushroom too close to a berry");
            Check(Nearby(0.5f,1.1f)==Player.PlacementStatus.Valid,"mushroom clear of a berry");
            Leave(ZNetScene.instance);
            Reset();
        }

        static void TestRemoteUproot(){
            ZNetView view,avatar;
            Planted(out view);
            BuildChests.requester=null;
            view.request(2);
            Denied(3,1,"requester not found");
            var guest=BuildChests.requester=Make<Player>(out avatar);
            view.request(2);
            Denied(3,1,"requester lacks a cultivator");
            avatar.data.rightItem="Cultivator".GetStableHashCode();
            view.data.owner=2;
            view.request(2);
            Only(DiagEvent.UprootResult,Red,1,1,0,"ownership moved during the request");
            view.data.owner=1;
            view.request(0);
            Silent("no sender");
            guest.transform.position.x=50;
            view.request(2);
            Denied(2,1,"requester out of reach");
            guest.transform.position.x=0;
            view.request(2);
            Only(DiagEvent.UprootResult,Red,0,1,MushroomPatch.Cost,"remote uproot");
            view.request(2);
            Silent("duplicate request");
        }

        public static void Run(){
            player=Player.m_localPlayer=new GameObject("Player").AddComponent<Player>();
            ZNet.instance=new GameObject().AddComponent<ZNet>();
            ZNetScene.instance=new GameObject().AddComponent<ZNetScene>();
            ZoneSystem.instance=new GameObject().AddComponent<ZoneSystem>();
            TestWhole<TreeBase>("Tree","0,1,0,0",true);
            TestWhole<TreeLog>("Log","0,1,0,0",true);
            TestWhole<Destructible>("Object","0,0,1,0",false);
            TestIgnoredHits();
            TestRocks();
            TestBrokenTools();
            TestPickup();
            TestEncumbrance();
            TestPlanting();
            TestHarvest();
            TestStunted();
            TestTagFailure();
            TestLocalUproot();
            TestUprootFaults();
            TestRemoteUproot();
            TestRemoteDebt();
            TestFreeBuildRefund();
            TestPlantsThatNeverRegrow();
            TestSpacing();
            Console.WriteLine("Verified mining and farming telemetry with "+assertions+" assertions.");
        }
    }
}
'@

function Get-MethodBody([object]$Module, [string]$Type, [string]$Name) {
    $found=@($Module.GetType($Type).Methods | Where-Object Name -eq $Name)
    if ($found.Count -ne 1) { throw "Review vanilla method $Type.$Name" }
    return ,$found[0].Body.Instructions
}

# The doubles above assume these vanilla rules. Fail here if an update changes them.
function Test-VanillaTierRules([object]$Module) {
    $rules=@{ 'MineRock.RPC_Hit'=0; 'MineRock5.DamageArea'=0; 'Destructible.RPC_Damage'=0
        'TreeBase.RPC_Damage'=1; 'TreeLog.RPC_Damage'=1 }
    foreach ($rule in $rules.GetEnumerator()) {
        $type,$name=$rule.Key.Split('.')
        $check=@((Get-MethodBody $Module $type $name) | Where-Object { $_.Operand.Name -eq 'CheckToolTier' })
        if ($check.Count -ne 1 -or $check[0].Previous.OpCode.Name -ne "ldc.i4.$($rule.Value)") {
            throw "Review tool tier rule in $($rule.Key)"
        }
    }
}

function Test-VanillaBindings([object]$Module) {
    $null=Get-MethodBody $Module 'Plant' 'GetGrowTime'
    $keys=@((Get-MethodBody $Module 'MineRock' 'RPC_Hit') | Where-Object { $_.Operand -eq 'Health' })
    if (!$keys.Count) { throw 'Review MineRock area health keys' }
    $pick=@((Get-MethodBody $Module 'Pickable' 'RPC_Pick') | Where-Object { $_.Operand -eq 'RPC_SetPicked' })
    if ($pick.Count -ne 1) { throw 'Review how a harvest marks the crop as picked' }
}

function Test-VanillaGuards([object]$Module) {
    $vein=$Module.GetType('MineRock5')
    $areas=$vein.Fields | Where-Object Name -eq 'm_hitAreas'
    $health=($vein.NestedTypes | Where-Object Name -eq 'HitArea').Fields | Where-Object Name -eq 'm_health'
    if ($areas.FieldType.FullName -ne 'System.Collections.Generic.List`1<MineRock5/HitArea>' -or
        $health.FieldType.FullName -ne 'System.Single') { throw 'Review MineRock5 area health' }
    $read=@((Get-MethodBody $Module 'MineRock5' 'DamageArea') | ForEach-Object { $_.Operand.Name })
    if ('GetHitArea' -notin $read -or 'm_health' -notin $read) { throw 'Review which areas MineRock5 ignores' }
    $read=@((Get-MethodBody $Module 'Humanoid' 'Pickup') | ForEach-Object { $_.Operand.Name })
    if ('m_icons' -notin $read -or 'm_variant' -notin $read -or
        [array]::IndexOf($read,'m_variant') -gt [array]::IndexOf($read,'AddItem')) { throw 'Review the pickup icon check' }
}

function Import-TelemetryFixture([string[]]$Files, [string[]]$References) {
    if (Test-Path Function:\Import-CoveredFixture) {
        Import-CoveredFixture -Files $Files -References $References
        return
    }
    $out=Join-Path $env:TEMP ("MiningFarming-"+[guid]::NewGuid().ToString('N')+'.dll')
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library "/out:$out" @References @Files
    if ($LASTEXITCODE) { throw 'Mining and farming tests did not compile' }
    $null=Import-TestAssembly $out
    Remove-Item -LiteralPath $out
}

$game=Get-ValheimDir
$core="$game\BepInEx\core"
foreach ($dll in 'Mono.Cecil','MonoMod.Utils','0Harmony') { $null=Import-TestAssembly "$core\$dll.dll" }
$vanilla=[Mono.Cecil.AssemblyDefinition]::ReadAssembly("$game\valheim_Data\Managed\assembly_valheim.dll").MainModule
Test-VanillaTierRules $vanilla
Test-VanillaBindings $vanilla
Test-VanillaGuards $vanilla
$files=@('MiningTelemetry','FarmingTelemetry','MushroomPatch','Planting','DiagRecord' |
    ForEach-Object { (Resolve-Path "$PSScriptRoot\..\src\$_.cs").Path })
$doubles=Join-Path $env:TEMP ("MiningFarming-"+[guid]::NewGuid().ToString('N')+'.cs')
[IO.File]::WriteAllText($doubles,$source)
try { Import-TelemetryFixture ($files+$doubles) @("/reference:$core\0Harmony.dll",'/nowarn:0649') }
finally { Remove-Item -LiteralPath $doubles }
[ValheimQoL.MiningFarmingTests]::Run()
