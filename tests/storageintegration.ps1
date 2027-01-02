# Compile the original storage subsystems together. Doubles model a manual
# clock, two network owners, a workbench, and isolated bags of finite stock.
$ErrorActionPreference='Stop'
$source=@'
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace HarmonyLib {
    class HarmonyPatch:Attribute { public HarmonyPatch(params object[] args){} }
    class HarmonyPrefix:Attribute {}
    class HarmonyPostfix:Attribute {}
    class HarmonyFinalizer:Attribute {}
    class HarmonyTranspiler:Attribute {}
    class CodeInstruction {
        public object operand;
        public OpCode opcode;
        public List<Label> labels=new List<Label>();
        public CodeInstruction(OpCode op,object value=null){opcode=op;operand=value;}
        public bool Calls(MethodInfo method){return method.Equals(operand);}
        public CodeInstruction MoveLabelsFrom(CodeInstruction ins){
            labels.AddRange(ins.labels);ins.labels.Clear();return this;
        }
    }
    static class AccessTools {
        const BindingFlags flags=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        public static FieldInfo Field(Type t,string name){return t.GetField(name,flags);}
        public static MethodInfo Method(Type t,string name,Type[] args=null){
            return args==null?t.GetMethod(name,flags):t.GetMethod(name,flags,null,args,null);
        }
    }
}
namespace UnityEngine {
    struct Vector3 { public float x; }
    class Transform {
        public Vector3 position;
        public object component;
        public T GetComponent<T>() where T:class { return component as T; }
    }
    class Component {
        public Transform transform=new Transform();
        public string gameObject="piece_chest_wood";
        public Dictionary<Type,object> components=new Dictionary<Type,object>();
        public T GetComponent<T>() where T:class {
            object component;
            return components.TryGetValue(typeof(T),out component)?(T)component:null;
        }
        public static implicit operator bool(Component value){return value!=null;}
    }
    static class Mathf { public static float Max(float a,float b){return Math.Max(a,b);} }
    static class Time { public static float unscaledTime=1; public static double unscaledTimeAsDouble { get { return unscaledTime; } } }
}
namespace ValheimQoL {
    static class Utils {
        public static int GetStableHashCode(this string value){return value.GetHashCode();}
        public static string GetPrefabName(string s){return s;}
        public static float DistanceXZ(Vector3 a,Vector3 b){return Math.Abs(a.x-b.x);}
    }
    static class Plugin {
        public static bool ChestBuilding=true,ChestCrafting=true,ChestPlanting=true;
        internal static class Log { public static void LogError(object s){} }
    }
    static class FeatureHandshake { public static bool CompatibleWorld=true; }
    static class Game { public static int m_worldLevel=0; }
    static class Diagnostics {
        public static List<DiagEvent> seen=new List<DiagEvent>();
        public static void Count(DiagEvent code){seen.Add(code);}
        public static Dictionary<DiagEvent,int[]> samples=new Dictionary<DiagEvent,int[]>();
        public static void Event(DiagEvent code,params int[] args){seen.Add(code);samples[code]=args;}
        public static bool Allows(DiagEvent code){return true;}
        public static long StartTimer(){return 1;}
        public static void Elapsed(DiagEvent code,long start){if(start!=0)seen.Add(code);}
    }
    class Hud {}
    class InventoryGui {}
    class UITooltip:Component { public string m_text="Bronze"; }
    class MessageHud { public enum MessageType { TopLeft } }
    class PieceTable:Component {}
    class ZNetScene:Component {
        public static ZNetScene instance;
        public ItemDrop hammer=new ItemDrop("Hammer",1);
        public ItemDrop cultivator=new ItemDrop("Cultivator",1);
        public Component GetPrefab(string name){return name=="Cultivator"?cultivator:hammer;}
    }
    enum GlobalKeys { NoCraftCost,NoBuildCost }
    class ZoneSystem {
        public static ZoneSystem instance=new ZoneSystem();
        public bool free=false;
        public bool GetGlobalKey(GlobalKeys key){return free;}
    }
    class ItemDrop:Component {
        public class Data { public string m_name; public PieceTable m_buildPieces=new PieceTable(); }
        public class ItemData {
            public Data m_shared=new Data();
            public int m_stack,m_quality=1,m_worldLevel=0;
            public bool m_cheated=false;
        }
        public ItemData m_itemData=new ItemData();
        public ItemDrop(string name,int n){
            m_itemData.m_shared.m_name=name;m_itemData.m_stack=n;
            components[typeof(ItemDrop)]=this;
        }
    }
    class Inventory {
        public int NrOfItems(){return items.Count;}
        public Action m_onChanged;
        readonly List<ItemDrop.ItemData> items=new List<ItemDrop.ItemData>();
        public ItemDrop.ItemData Put(string name,int n){
            var data=new ItemDrop(name,n).m_itemData;items.Add(data);return data;
        }
        public List<ItemDrop.ItemData> GetAllItems(){return items;}
        IEnumerable<ItemDrop.ItemData> Matches(string name,int quality,bool world){
            foreach(var i in items)
                if(i.m_shared.m_name==name && (quality<0||i.m_quality==quality) &&
                    (!world||i.m_worldLevel>=Game.m_worldLevel) && i.m_stack>0)yield return i;
        }
        public int CountItems(string name,int quality=-1,bool world=true){
            int sum=0;foreach(var i in Matches(name,quality,world))sum+=i.m_stack;return sum;
        }
        public void RemoveItem(string name,int n,int quality,bool world){
            foreach(var i in Matches(name,quality,world)){
                int used=Math.Min(n,i.m_stack);i.m_stack-=used;n-=used;if(n==0)break;
            }
            if(m_onChanged!=null)m_onChanged();
        }
        public ItemDrop.ItemData GetItem(string name,int quality,bool prefab){
            foreach(var i in Matches(name,quality,true))return i;return null;
        }
    }
    class Piece:Component {
        public string m_name="Wall";
        public class Requirement {
            public ItemDrop m_resItem;
            public bool m_upgraderResource=false;
            public int cost;
            public int GetAmount(int level){return cost;}
            public Requirement(string name,int amount){cost=amount;m_resItem=new ItemDrop(name,1);}
        }
        public Requirement[] m_resources=new Requirement[0];
        public long creator=1;
        public long GetCreator(){return creator;}
        public bool IsPlacedByPlayer(){return creator!=0;}
        public GlobalKeys FreeBuildKey(){return GlobalKeys.NoBuildCost;}
    }
    class Recipe:Component {
        public ItemDrop m_item=new ItemDrop("Output",1);
        public Piece.Requirement[] m_resources=new Piece.Requirement[0];
        public bool m_requireOnlyOneIngredient=false;
    }
    class Player:Component {
        public enum RequirementMode { IsKnown,CanBuild }
        public static Player m_localPlayer;
        public static List<Player> all=new List<Player>();
        public static List<Player> GetAllPlayers(){return all;}
        public CraftingStation station;
        public PieceTable tool;
        public bool PlacementCostDisabled=false,dead=false;
        public string message="";
        public long id;
        public Inventory bag=new Inventory();
        public ItemDrop.ItemData selection=null;
        public Player(long owner){
            id=owner;all.Add(this);var view=new ZNetView();view.data.owner=owner;
            components[typeof(ZNetView)]=view;
        }
        public void Message(MessageHud.MessageType type,string text){message=text;}
        public bool IsDead(){return dead;}
        public bool IsTeleporting(){return false;}
        public bool NoCostCheat(){return false;}
        public long GetPlayerID(){return id;}
        public Inventory GetInventory(){return bag;}
        public PieceTable GetBuildTool(){return tool;}
        public CraftingStation GetCurrentCraftingStation(){return station;}
        public ItemDrop.ItemData GetFirstRequiredItem(Inventory source,Recipe r,int level,out int amount,out int extra,int batches){
            amount=r.m_resources[0].cost*batches;extra=0;return selection;
        }
        public void ConsumeResources(Piece.Requirement[] costs,int level,int quality,int batches){
            foreach(var cost in costs)bag.RemoveItem(cost.m_resItem.m_itemData.m_shared.m_name,cost.cost*batches,quality,true);
        }
    }
    class CraftingStation:Component {
        public static List<CraftingStation> m_allStations=new List<CraftingStation>();
        public string m_name="$piece_workbench";
        public bool m_upgrader=false,usable=true;
        public float GetStationBuildRange(){return 20;}
        public bool InUseDistance(Player player){return Utils.DistanceXZ(player.transform.position,transform.position)<3;}
        public bool CheckUsable(Player player,bool message){return usable;}
    }
    class PrivateArea:Component {
        public static List<PrivateArea> m_allAreas=new List<PrivateArea>();
        public float m_radius=10;
        public long permit=0;
        public static bool access=true;
        public static bool CheckAccess(Vector3 p,float radius,bool flash,bool ward){return access;}
        public bool IsEnabled(){return true;}
        public bool IsPermitted(long id){return id==permit;}
    }
    class ZDO {
        public int GetPrefab(){return 123;}
        public long m_uid=10,owner=1;
        public uint DataRevision=1;
        public int busy=0;
        public int GetInt(int key,int fallback){return busy;}
        public long GetOwner(){return owner;}
        public void SetOwner(long value){owner=value;}
    }
    class ZDOVars { public const int s_inUse=1; }
    class ZDOMan {
        public static ZDOMan instance=new ZDOMan();
        public long last;
        public void ForceSendZDO(long sender,long uid){last=sender;}
    }
    class ZNetView:Component {
        public ZDO data=new ZDO();
        public string request;
        public Dictionary<string,Action<long>> handlers=new Dictionary<string,Action<long>>();
        public bool HasOwner(){return data.owner!=0;}
        public bool IsOwner(){return data.owner==1;}
        public bool IsValid(){return true;}
        public ZDO GetZDO(){return data;}
        public void Register(string name,Action<long> callback){handlers.Add(name,callback);}
        public void InvokeRPC(string name){request=name;}
    }
    class Container:Component {
        public enum PrivacySetting { Public,Private }
        public PrivacySetting m_privacy=PrivacySetting.Public;
        // ChestState reads these native private fields by reflection.
#pragma warning disable 0414
        bool m_loading;
        uint m_lastRevision;
#pragma warning restore 0414
        public void Sync(uint revision,bool loading=false){m_lastRevision=revision;m_loading=loading;}
        public Inventory bag=new Inventory();
        public Piece piece=new Piece();
        public ZNetView view=new ZNetView();
        public Inventory GetInventory(){return bag;}
        public bool IsInUse(){return false;}
        public Container(){components[typeof(Piece)]=piece;components[typeof(ZNetView)]=view;Sync(1);}
    }
}
'@
foreach($file in 'DiagRecord','BuildPayment','BuildChests','BuildFromChests','CraftFromChests') {
    $path=(Resolve-Path "$PSScriptRoot\..\src\$file.cs").Path
    $code=(Get-Content $path -Raw) -replace '(?m)^using [^;]+;', ''
    $source+=[Environment]::NewLine+'#line 1 "'+$path+'"'+[Environment]::NewLine+$code
}
$source+=[Environment]::NewLine+@'
#line default
namespace ValheimQoL {
    public static class StorageTests {
        static readonly Type access=typeof(BuildChests),build=typeof(BuildFromChests),craft=typeof(CraftFromChests);
        static object Call(Type type,string name,params object[] args){
            return AccessTools.Method(type,name).Invoke(null,args);
        }
        static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
        static void Sample(DiagEvent code,int a,int b,int c,int d){
            var values=Diagnostics.samples[code];
            Check(values[0]==a&&values[1]==b&&values[2]==c&&values[3]==d,"payload "+code);
        }
        static Player p=new Player(1),friend=new Player(2);
        static CraftingStation bench=new CraftingStation();
        static Container chest=new Container();
        static void Register(Container c){Call(access,"Register",c,c.view,c.piece);}
        static int Count(){return (int)Call(craft,"Count",p.bag,"Bronze",1,true);}
        static void AccessRules(){
            Register(chest);Register(chest);
            Check(chest.view.handlers.Count==4&&BuildChests.IsChest(chest),"RPC registration");
            var excluded=new Container{m_privacy=Container.PrivacySetting.Private};
            Register(excluded);
            Check(excluded.view.handlers.Count==0,"private chest registration");
            var scan=BuildChests.Nearby(p,false);
            Check(scan.Count==1,"nearby chest");
            ZNetScene.instance=new ZNetScene();
            BuildChests.ClearWorld(new ZNetScene());
            Check(BuildChests.Nearby(p,false).Count==1,"stale scene did not clear active chests");
            BuildChests.ClearWorld(ZNetScene.instance);
            Check(scan.Count==0 && BuildChests.Nearby(p,false).Count==0,"release world chest references");
            chest.view.handlers.Clear();Register(chest);
            chest.view.data.busy=1;Call(access,"UseChanged",chest.view);
            Check(BuildChests.Nearby(p,false).Count==0,"open chest");
            chest.view.data.busy=0;Call(access,"UseChanged",chest.view);
            chest.transform.position.x=20;
            Check(BuildChests.Nearby(p,false).Count==0,"border");
            chest.transform.position.x=0;
            var localWard=new PrivateArea();PrivateArea.m_allAreas.Add(localWard);
            PrivateArea.access=false;
            Check(BuildChests.Nearby(p,true,bench).Count==0,"local ward");
            PrivateArea.access=true;PrivateArea.m_allAreas.Clear();
            chest.Sync(1,true);
            Check(BuildChests.Nearby(p,true).Count==0&&BuildChests.SkippedStale,"during deserialization");
            chest.Sync(1);chest.view.data.DataRevision=2;
            Check(!BuildChests.PrepareChest(chest,p,null),"stale local copy");
            chest.Sync(2);
            var ward=new PrivateArea();PrivateArea.m_allAreas.Add(ward);
            var grant=chest.view.handlers["ValheimQoL.RequestCraftChest"];
            grant(0);Sample(DiagEvent.AccessDenied,2,1,123,1);
            chest.view.data.busy=1;grant(2);Sample(DiagEvent.AccessDenied,2,2,123,1);
            Check(!BuildChests.PrepareFuelChest(chest,p),"busy fuel source");
            Sample(DiagEvent.AccessDenied,4,2,123,1);
            chest.view.handlers["ValheimQoL.RequestFuelChest"](2);
            Sample(DiagEvent.AccessDenied,4,2,123,1);
            Check(!BuildChests.PrepareChest(chest,p,null,true),"busy seed source");
            Sample(DiagEvent.AccessDenied,5,2,123,1);
            chest.view.data.busy=0;
            chest.m_privacy=Container.PrivacySetting.Private;
            Check(!BuildChests.PrepareFuelChest(chest,p),"private fuel source");
            Sample(DiagEvent.AccessDenied,4,5,123,1);
            chest.m_privacy=Container.PrivacySetting.Public;
            chest.view.data.owner=2;
            Check(!BuildChests.PrepareFuelChest(chest,p) && chest.view.request=="ValheimQoL.RequestFuelChest","remote fuel request");
            chest.view.data.owner=1;
            chest.piece.creator=0;grant(2);Sample(DiagEvent.AccessDenied,2,6,123,1);
            chest.piece.creator=1;
            grant(2);Sample(DiagEvent.AccessDenied,2,5,123,1);
            grant(2);grant(999);
            Check(chest.view.data.owner==1,"remote ward or unknown sender");
            ward.permit=2;
            BuildIntent.Current.Begin(Time.unscaledTime);BuildIntent.Current.Include(chest.bag);
            grant(2);Check(chest.view.data.owner==1,"active intent not honored");
            Sample(DiagEvent.AccessDenied,2,3,123,1);
            BuildChests.EndIntent();grant(2);
            Check(chest.view.data.owner==2&&ZDOMan.instance.last==2,"handoff");
            chest.view.data.owner=1;PrivateArea.m_allAreas.Clear();
            friend.transform.position.x=10;grant(2);
            Check(chest.view.data.owner==1,"distant station access");
            friend.transform.position.x=0;
            chest.view.handlers["ValheimQoL.RequestBuildChest"](2);
            Check(chest.view.data.owner==2,"build handoff");
            chest.view.data.owner=1;
            // Planting works without any workbench within 20 m horizontal.
            CraftingStation.m_allStations.Clear();
            Check(BuildChests.Nearby(p,false).Count==0&&BuildChests.Nearby(p,false,null,true).Count==1,"plant without workbench");
            var worldChest=new Container();worldChest.piece.creator=0;Register(worldChest);
            Check(BuildChests.Nearby(p,false,null,true).Count==1,"world chest excluded from planting");
            Call(access,"Forget",worldChest.view);
            chest.transform.position.x=19.9f;
            Check(BuildChests.Nearby(p,false,null,true).Count==1,"inside plant radius");
            chest.transform.position.x=20f;
            Check(BuildChests.Nearby(p,false,null,true).Count==0,"outside plant radius");
            chest.transform.position.x=0;
            var plantGrant=chest.view.handlers["ValheimQoL.RequestPlantChest"];
            friend.transform.position.x=20f;plantGrant(2);
            Check(chest.view.data.owner==1,"distant plant handoff denied");
            friend.transform.position.x=0;
            ward.permit=0;PrivateArea.m_allAreas.Add(ward);
            plantGrant(2);Check(chest.view.data.owner==1,"warded plant handoff denied");
            ward.permit=2;
            BuildIntent.Current.Begin(Time.unscaledTime);BuildIntent.Current.Include(chest.bag);
            plantGrant(2);Check(chest.view.data.owner==1,"plant intent contention respected");
            BuildChests.EndIntent();plantGrant(2);
            Check(chest.view.data.owner==2&&ZDOMan.instance.last==2,"plant handoff");
            chest.view.data.owner=1;PrivateArea.m_allAreas.Clear();
            CraftingStation.m_allStations.Add(bench);
        }

        static void Building(){
            var scene=new ZNetScene();Call(build,"Initialize",scene);
            p.tool=scene.hammer.m_itemData.m_shared.m_buildPieces;
            var piece=new Piece{m_resources=new[]{new Piece.Requirement("Wood",10)}};
            p.bag.Put("Wood",4);var wood=chest.bag.Put("Wood",6);wood.m_cheated=true;
            object[] state={p,Player.RequirementMode.CanBuild,null};Call(build,"Requirements",state);
            object[] count={p.bag,"Wood",-1,true,4};Call(build,"Count",count);
            Check((int)count[4]==10,"hammer requirements");
            Call(build,"EndRequirements",state[2]);Call(build,"Count",count);
            Check((int)count[4]==10,"leaked hammer override");
            object[] preview={null};Call(build,"Preview",preview);
            object[] have={p.bag,"Wood",true,false};Call(build,"Have",have);
            Check((bool)have[3],"hammer preview");Call(build,"EndPreview",preview[0]);
            chest.view.data.owner=2;
            Check(!(bool)Call(build,"AuthorizeBuild",p,piece)&&chest.view.request=="ValheimQoL.RequestBuildChest","remote build");
            Sample(DiagEvent.BuildResult,"Wall".GetStableHashCode(),5,0,0);
            Time.unscaledTime+=2;Call(build,"ObserveWait",p);
            Sample(DiagEvent.AccessTimeout,1,123,2000,1);
            chest.view.data.owner=1;
            object[] scope={null};Call(build,"BeginPlacement",scope);
            Check((bool)Call(build,"AuthorizeBuild",p,piece),"approved build");
            object[] tagged={p.bag,piece.m_resources,false};Call(build,"IncludeChestMaterials",tagged);
            Check((bool)tagged[2],"placement provenance");
            Call(build,"AfterPlace",false);
            Call(build,"EndPlacement",scope[0],new Exception("cancel"));
            Check(wood.m_stack==6,"cancelled placement charged");
            Call(build,"BeginPlacement",scope);
            Check((bool)Call(build,"AuthorizeBuild",p,piece),"retry failed");
            Call(build,"AfterPlace",true);Call(build,"AfterPlace",true);
            Call(build,"EndPlacement",scope[0],null);
            Check(wood.m_stack==0&&p.bag.CountItems("Wood")==4,"wrong chest shortfall");
            Sample(DiagEvent.BuildResult,"Wall".GetStableHashCode(),2,1,0);
            Check(!(bool)Call(build,"AuthorizeBuild",p,piece),"missing requirement ignored");
            ZoneSystem.instance.free=true;
            Check((bool)Call(build,"AuthorizeBuild",p,piece),"free-build world gated");
            ZoneSystem.instance.free=false;
            piece.m_resources[0].cost=4;
            Check((bool)Call(build,"AuthorizeBuild",p,piece),"backpack-only payment");
            Call(build,"AfterPlace",true);
            Sample(DiagEvent.BuildResult,"Wall".GetStableHashCode(),1,0,0);
            piece.m_resources=new[]{new Piece.Requirement("Wood",int.MaxValue),new Piece.Requirement("Wood",1)};
            try {Call(build,"AuthorizeBuild",p,piece);throw new Exception("overflow accepted");}
            catch(TargetInvocationException e){Check(e.InnerException is OverflowException,"wrong planning exception");}
            // Multi-material debit from the same chest invokes m_onChanged only once, even when interleaved with another chest.
            int saves=0,otherSaves=0;
            var otherBag=new Inventory();
            chest.bag.m_onChanged=()=>saves++;
            otherBag.m_onChanged=()=>otherSaves++;
            chest.bag.Put("Wood",2);otherBag.Put("Flint",1);chest.bag.Put("Stone",3);
            BuildFromChests.Debit(new List<BuildPayment.Draw>{
                new BuildPayment.Draw{Source=chest.bag,Name="Wood",Amount=2,Quality=-1},
                new BuildPayment.Draw{Source=otherBag,Name="Flint",Amount=1,Quality=-1},
                new BuildPayment.Draw{Source=chest.bag,Name="Stone",Amount=3,Quality=-1}
            });
            Check(saves==1&&otherSaves==1&&chest.bag.m_onChanged!=null&&
                chest.bag.CountItems("Wood")==0&&otherBag.CountItems("Flint")==0&&chest.bag.CountItems("Stone")==0,
                "multi-material debit did not coalesce container saves");
            SaveFault(false);
            SaveFault(true);
            chest.bag.m_onChanged=null;
            // A concurrent removal after planning must surface a mismatch.
            BuildFromChests.Debit(new List<BuildPayment.Draw>{
                new BuildPayment.Draw{Source=chest.bag,Name="Wood",Amount=1,Quality=-1}
            });
            Check(Diagnostics.seen.Contains(DiagEvent.ChestMismatch),"silent short payment");
            // A failed diagnostic measurement must never turn into a fake count.
            var oversized=new Inventory();
            oversized.Put("Wood",int.MaxValue);oversized.Put("Wood",1);
            var draw=new BuildPayment.Draw{Source=oversized,Name="Wood",Quality=-1};
            Check((int)Call(build,"Measure",draw)==-1,"overflow reported as a valid stock count");
        }
        static void SaveFault(bool permanent){
            var a=new Inventory();var b=new Inventory();
            a.Put("Wood",1);b.Put("Stone",1);
            int calls=0,saves=0;
            int failures=Diagnostics.seen.FindAll(e=>e==DiagEvent.BuildFailure).Count;
            a.m_onChanged=()=>{
                Check(b.CountItems("Stone")==0,"early save");
                if(++calls==1 || permanent)throw new InvalidOperationException();
            };
            b.m_onChanged=()=>saves++;
            BuildFromChests.Debit(new List<BuildPayment.Draw>{
                new BuildPayment.Draw{Source=a,Name="Wood",Amount=1,Quality=-1},
                new BuildPayment.Draw{Source=b,Name="Stone",Amount=1,Quality=-1}
            });
            Check(calls==2 && saves==1 && a.CountItems("Wood")==0 && b.CountItems("Stone")==0,"isolated retry");
            Check(Diagnostics.seen.Contains(DiagEvent.ChestSaveFailed)==permanent,"save failure severity");
            Check(Diagnostics.seen.FindAll(e=>e==DiagEvent.BuildFailure).Count==failures,"extra build failure");
        }
        static void PlantingFromChests(){
            int builds=Diagnostics.seen.FindAll(e=>e==DiagEvent.BuildResult).Count;
            var scene=new ZNetScene();Call(build,"Initialize",scene);
            // Remove all workbenches to prove planting needs no workbench and hammer cache stays isolated.
            CraftingStation.m_allStations.Clear();
            p.tool=scene.cultivator.m_itemData.m_shared.m_buildPieces;
            var carrot=new Piece{m_resources=new[]{new Piece.Requirement("CarrotSeeds",3)}};
            p.bag.Put("CarrotSeeds",1);
            var stored=chest.bag.Put("CarrotSeeds",4);
            object[] state={p,Player.RequirementMode.CanBuild,null};Call(build,"Requirements",state);
            object[] count={p.bag,"CarrotSeeds",-1,true,1};Call(build,"Count",count);
            Check((int)count[4]==5,"cultivator combined requirements");
            Call(build,"EndRequirements",state[2]);
            // Switching immediately to Hammer without workbench must not reuse cultivator chest cache.
            p.tool=scene.hammer.m_itemData.m_shared.m_buildPieces;
            object[] hState={p,Player.RequirementMode.CanBuild,null};Call(build,"Requirements",hState);
            object[] hCount={p.bag,"CarrotSeeds",-1,true,1};Call(build,"Count",hCount);
            Check((int)hCount[4]==1,"hammer did not inherit cultivator cache");
            Call(build,"EndRequirements",hState[2]);
            p.tool=scene.cultivator.m_itemData.m_shared.m_buildPieces;
            object[] preview={null};Call(build,"Preview",preview);
            object[] have={p.bag,"CarrotSeeds",true,false};Call(build,"Have",have);
            Check((bool)have[3],"cultivator preview");Call(build,"EndPreview",preview[0]);
            // Remote ownership requests use PlantRequest and spend nothing on wait.
            chest.view.data.owner=2;chest.view.request=null;
            Check(!(bool)Call(build,"AuthorizeBuild",p,carrot)&&
                chest.view.request=="ValheimQoL.RequestPlantChest"&&
                p.message.Contains("Try planting again"),"remote plant request");
            Check(stored.m_stack==4,"waiting plant charged chest");
            chest.view.data.owner=1;
            // Failed placement spends nothing.
            object[] scope={null};Call(build,"BeginPlacement",scope);
            Check((bool)Call(build,"AuthorizeBuild",p,carrot),"approved plant");
            Call(build,"AfterPlace",false);
            Call(build,"EndPlacement",scope[0],null);
            Check(stored.m_stack==4,"failed plant charged chest");
            // Successful placement debits exact shortfall and records PlantPaid.
            Call(build,"BeginPlacement",scope);
            Check((bool)Call(build,"AuthorizeBuild",p,carrot),"retry plant");
            Call(build,"AfterPlace",true);
            Call(build,"EndPlacement",scope[0],null);
            Check(stored.m_stack==2&&p.bag.CountItems("CarrotSeeds")==1,"exact plant shortfall");
            // Empty-cost terrain action (e.g. Cultivate) passes without touching chests.
            var cultivate=new Piece{m_resources=new Piece.Requirement[0]};
            Check((bool)Call(build,"AuthorizeBuild",p,cultivate),"zero-cost cultivate action");
            // Cheated seeds from chest propagate provenance on placement.
            stored.m_cheated=true;
            Call(build,"BeginPlacement",scope);
            Check((bool)Call(build,"AuthorizeBuild",p,carrot),"cheated seed plan");
            object[] cheated={p.bag,carrot.m_resources,false};Call(build,"IncludeChestMaterials",cheated);
            Check((bool)cheated[2],"planted chest provenance");
            Call(build,"AfterPlace",false);
            Call(build,"EndPlacement",scope[0],null);
            stored.m_cheated=false;
            // Stale chest is skipped for planting and triggers wait message when needed.
            chest.Sync(2,true);
            Check(!BuildChests.Nearby(p,true,null,true).Contains(chest)&&BuildChests.SkippedStale,"stale plant chest");
            Check(!BuildChests.PrepareChest(chest,p,null,true),"stale prepare plant");
            Check(!(bool)Call(build,"AuthorizeBuild",p,carrot)&&p.message.Contains("Try planting again"),"stale plant waits");
            Time.unscaledTime+=2;Call(build,"ObserveWait",p);
            Sample(DiagEvent.AccessTimeout,5,123,2000,2);
            Check(Diagnostics.seen.FindAll(e=>e==DiagEvent.BuildResult).Count==builds,"plant counted as build");
            chest.Sync(2);
            // Missing materials, IsKnown exclusion, and backpack-only planting.
            var pricey=new Piece{m_resources=new[]{new Piece.Requirement("CarrotSeeds",10)}};
            Check(!(bool)Call(build,"AuthorizeBuild",p,pricey),"missing plant seeds");
            object[] knownState={p,Player.RequirementMode.IsKnown,null};Call(build,"Requirements",knownState);
            object[] knownCount={p.bag,"CarrotSeeds",-1,true,1};Call(build,"Count",knownCount);
            Check((int)knownCount[4]==1,"IsKnown excludes chest seeds");
            Call(build,"EndRequirements",knownState[2]);
            var single=new Piece{m_resources=new[]{new Piece.Requirement("CarrotSeeds",1)}};
            Check((bool)Call(build,"AuthorizeBuild",p,single),"backpack-only plant");
            // Config gates: ChestPlanting=false disables planting; ChestBuilding=false keeps ChestPlanting working.
            Plugin.ChestPlanting=false;
            Check(BuildChests.Nearby(p,false,null,true).Count==0,"disabled chest planting scan");
            object[] offState={p,Player.RequirementMode.CanBuild,null};Call(build,"Requirements",offState);
            object[] offCount={p.bag,"CarrotSeeds",-1,true,1};Call(build,"Count",offCount);
            Check((int)offCount[4]==1,"disabled chest planting requirements");
            Call(build,"EndRequirements",offState[2]);
            var plantOnly=new Container();
            Plugin.ChestBuilding=false;Plugin.ChestCrafting=false;Plugin.ChestPlanting=true;
            Register(plantOnly);
            Check(plantOnly.view.handlers.Count==1&&plantOnly.view.handlers.ContainsKey("ValheimQoL.RequestPlantChest"),"plant-only RPC registration");
            Check(BuildChests.Nearby(p,false,null,true).Contains(chest),"plant scan works with ChestBuilding=false");
            object[] pOnlyState={p,Player.RequirementMode.CanBuild,null};Call(build,"Requirements",pOnlyState);
            object[] pOnlyCount={p.bag,"CarrotSeeds",-1,true,1};Call(build,"Count",pOnlyCount);
            Check((int)pOnlyCount[4]==3,"plant requirements work with ChestBuilding=false");
            Call(build,"EndRequirements",pOnlyState[2]);
            Call(access,"Forget",plantOnly.view);
            Plugin.ChestBuilding=true;Plugin.ChestCrafting=true;
            FeatureHandshake.CompatibleWorld=false;
            object[] incompat={p,Player.RequirementMode.CanBuild,null};Call(build,"Requirements",incompat);
            object[] incompatCount={p.bag,"CarrotSeeds",-1,true,1};Call(build,"Count",incompatCount);
            Check((int)incompatCount[4]==1,"incompatible world blocks chest planting");
            Call(build,"EndRequirements",incompat[2]);
            FeatureHandshake.CompatibleWorld=true;
            CraftingStation.m_allStations.Add(bench);
        }
        static bool TryCraft(Recipe recipe,int batches,bool commit){
            object[] args={p,recipe,null,true,batches,2f,null};
            bool ok=(bool)Call(craft,"Begin",args);
            if(ok&&commit){
                object[] tagged={p.bag,recipe.m_resources,false};Call(craft,"Provenance",tagged);
                Check((bool)tagged[2],"craft provenance");
                if(recipe.m_requireOnlyOneIngredient)
                    Call(craft,"ConsumeOne",p.bag,"Fish",4,2,true);
                else Call(craft,"Consume",p,recipe.m_resources,1,-1,batches);
                Call(craft,"Commit");
            }
            Call(craft,"End",args[6],null);
            return ok;
        }
        static void Crafting(){
            Call(craft,"NewCraft");
            p.bag.Put("Bronze",4);var bronze=chest.bag.Put("Bronze",6);bronze.m_cheated=true;
            var recipe=new Recipe{m_resources=new[]{new Piece.Requirement("Bronze",5)}};
            p.station=null;
            Check(Count()==4&&TryCraft(recipe,1,false),"hand crafting was changed");
            p.station=bench;
            Check(Count()==10,"split resources");
            var tip=new UITooltip();var row=new Transform{component=tip};
            object[] preview={null};
            Call(build,"Preview",preview);
            Check((int)Call(craft,"DisplayCount",p.bag,"Bronze",1,true,row)==4&&tip.m_text=="Bronze",
                "build HUD preview bypassed crafting double-count");
            Call(build,"EndPreview",preview[0]);
            Check((int)Call(craft,"DisplayCount",p.bag,"Bronze",1,true,row)==10&&
                tip.m_text.Contains("Carried 4 + nearby chests 6 = 10"),"tooltip");
            bronze.m_stack=5;Call(access,"ContentsChanged",chest.view);
            Check(Count()==9&&!TryCraft(recipe,2,false),"stale menu accepted");
            bronze.m_stack=6;
            Check(!TryCraft(recipe,0,false),"zero batch");
            chest.view.data.owner=2;
            object[] expired={p,recipe,null,true,2,-1f,null};
            Check(!(bool)Call(craft,"Begin",expired)&&p.message.Contains("timed out"),"negative timer revived");
            Call(craft,"End",expired[6],null);
            Check(!TryCraft(recipe,2,false)&&chest.view.request=="ValheimQoL.RequestCraftChest","craft ownership");
            object[] timer={-1f};Call(craft,"Resume",timer);
            Check((float)timer[0]==2f&&!TryCraft(recipe,2,false),"retry throttle");
            Time.unscaledTime+=.3f;
            Check(!TryCraft(recipe,1,false)&&p.message.Contains("changed"),"recipe changed during wait");
            Sample(DiagEvent.CraftResult,"Output".GetStableHashCode(),1,2,5);
            Check(!TryCraft(recipe,2,false),"missing second ownership request");
            Time.unscaledTime+=2;
            Check(!TryCraft(recipe,2,false)&&p.message.Contains("timed out"),"timeout");
            Sample(DiagEvent.AccessTimeout,2,123,2000,1);
            Sample(DiagEvent.CraftResult,"Output".GetStableHashCode(),1,2,4);
            Check(!TryCraft(recipe,2,false),"remote ownership missing");
            bench.usable=false;Time.unscaledTime+=.3f;
            Check(!TryCraft(recipe,2,false),"unusable station");bench.usable=true;
            Sample(DiagEvent.CraftResult,"Output".GetStableHashCode(),1,2,6);
            Check(!TryCraft(recipe,2,false),"missing ownership retry");
            chest.view.data.owner=1;Time.unscaledTime+=.3f;
            Check(TryCraft(recipe,2,true)&&Count()==0,"multi-batch debit");
            Sample(DiagEvent.CraftResult,"Output".GetStableHashCode(),1,2,2);
            var fish=chest.bag.Put("Fish",7);fish.m_quality=2;fish.m_cheated=true;
            var lower=chest.bag.Put("Fish",3);Call(access,"ContentsChanged",chest.view);
            var alternate=new Recipe{m_requireOnlyOneIngredient=true,m_resources=new[]{new Piece.Requirement("Fish",4)}};
            Check(!TryCraft(alternate,1,false),"missing selection");
            p.selection=(ItemDrop.ItemData)Call(craft,"Ingredient",p.bag,"Fish",2,false);
            Check(p.selection==fish&&TryCraft(alternate,1,true)&&fish.m_stack==3&&lower.m_stack==3,"graded ingredient");
            p.bag.Put("Bronze",5);
            Check(TryCraft(recipe,1,false),"carried material ignored");
            object[] bagCraft={p,recipe,null,false,1,2f,null};
            Call(craft,"Begin",bagCraft);Call(craft,"End",bagCraft[6],new Exception());
            Sample(DiagEvent.CraftResult,"Output".GetStableHashCode(),1,1,7);
            Call(craft,"Begin",bagCraft);Call(craft,"Consume",p,recipe.m_resources,1,-1,1);
            Call(craft,"End",bagCraft[6],null);
            Sample(DiagEvent.CraftResult,"Output".GetStableHashCode(),1,1,1);
            Call(craft,"CancelCraft");Call(craft,"HideMenu");Call(craft,"ClearTips");
            ZNetScene.instance=new ZNetScene();
            Call(craft,"OnSceneDestroy",new ZNetScene());
            Call(craft,"OnSceneDestroy",ZNetScene.instance);
            Call(craft,"Close");
        }
        static void PaymentHooks(){
            var code=new List<CodeInstruction>{
                new CodeInstruction(OpCodes.Callvirt,AccessTools.Method(typeof(Player),"ConsumeResources")),
                new CodeInstruction(OpCodes.Callvirt,AccessTools.Method(typeof(Inventory),"RemoveItem"))
            };
            var rewritten=(List<CodeInstruction>)Call(craft,"Payment",code);
            Check(((MethodInfo)rewritten[0].operand).Name=="Consume" &&
                ((MethodInfo)rewritten[1].operand).Name=="ConsumeOne","alternate recipe payment hook");
            try {Call(craft,"Payment",rewritten);throw new Exception("duplicate payment rewrite");}
            catch(TargetInvocationException e){Check(e.InnerException is InvalidOperationException,"wrong rewrite error");}
            try {Call(build,"GatePlacement",code);throw new Exception("invalid placement layout accepted");}
            catch(TargetInvocationException e){Check(e.InnerException is InvalidOperationException,"wrong placement error");}
        }
        public static void Run(){
            Player.m_localPlayer=p;p.station=bench;
            CraftingStation.m_allStations.Add(bench);
            AccessRules();
            var unrelated=new Container();
            unrelated.view.data.owner=2;
            unrelated.bag.Put("Stone",5);
            Register(unrelated);
            Building();PlantingFromChests();Crafting();PaymentHooks();
            Check(unrelated.view.request==null,"unrelated chest claimed");
            Call(access,"Forget",unrelated.view);
            Call(access,"Forget",chest.view);
            Check(BuildChests.Nearby(p,false).Count==0,"stale registered container");
            foreach(var code in new[]{DiagEvent.ChestGranted,DiagEvent.ChestDenied,DiagEvent.BuildFailure,
                DiagEvent.ChestStale,DiagEvent.BuildBlocked,DiagEvent.BuildPlaced,DiagEvent.PlantPaid,
                DiagEvent.CraftMissing,DiagEvent.CraftPaid,DiagEvent.CraftWaiting,DiagEvent.CraftTiming})
                Check(Diagnostics.seen.Contains(code),"missing "+code);
        }
    }
}
'@
if (Test-Path Function:\Import-CoveredFixture) {
    Import-CoveredFixture -Source $source
} else {
    Add-Type -TypeDefinition $source
}
[ValheimQoL.StorageTests]::Run()
'Verified integration of scanning, wards, ownership, hammer preview, split payments, grade selection, multi-craft and retries.'
