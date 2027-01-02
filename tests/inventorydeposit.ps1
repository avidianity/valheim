# Drive the Tab inventory deposit, its prompt and the ownership handoff against small vanilla doubles.
$ErrorActionPreference='Stop'
. "$PSScriptRoot\loader.ps1"
$source=@'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ValheimQoL;
using Item=ItemDrop.ItemData;

namespace UnityEngine {
    class Object {
        public string name="";
        public bool destroyed;
        public static implicit operator bool(Object value){return value!=null && !value.destroyed;}
        public static void Destroy(Object value){value.destroyed=true;}
        public static GameObject Instantiate(GameObject source,Transform parent,bool world){
            var copy=new GameObject(source.name);
            copy.AddComponent<RectTransform>().SetParent(parent,world);
            var label=copy.AddComponent<TMP_Text>();
            label.font=source.GetComponent<TMP_Text>().font;
            return copy;
        }
    }
    class Component:Object {
        public GameObject gameObject;
        public Transform transform {get{return gameObject.transform;}}
        public T GetComponent<T>() where T:class {return gameObject.GetComponent<T>();}
        public T GetComponentInParent<T>() where T:class {return gameObject.GetComponent<T>();}
    }
    class GameObject:Object {
        readonly List<Component> parts=new List<Component>();
        public Transform transform;
        public int layer;
        public bool activeSelf=true;
        public bool activeInHierarchy {get{return activeSelf;}}
        public GameObject(string id=""){name=id;transform=AddComponent<Transform>();}
        public void SetActive(bool value){activeSelf=value;}
        public T AddComponent<T>() where T:Component,new(){
            var part=new T{gameObject=this,name=name};
            parts.Add(part);
            if(part is RectTransform)transform=part as Transform;
            return part;
        }
        public T GetComponent<T>() where T:class {return parts.OfType<T>().LastOrDefault();}
        public T GetComponentInParent<T>() where T:class {return GetComponent<T>();}
    }
    class Transform:Component {
        public Vector3 position;
        public Transform parent;
        public void SetParent(Transform value,bool world){parent=value;}
    }
    class RectTransform:Transform {
        public Vector2 anchorMin,anchorMax,pivot,anchoredPosition,sizeDelta,offsetMin,offsetMax;
    }
    struct Vector2 {
        public float x,y;
        public static readonly Vector2 zero=new Vector2(),one=new Vector2(1,1);
        public Vector2(float a,float b){x=a;y=b;}
    }
    struct Vector3 {
        public float x,y,z;
        public static float Distance(Vector3 a,Vector3 b){
            return (float)Math.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z));
        }
    }
    struct Vector4 {public Vector4(float a,float b,float c,float d){}}
    struct Color {public float a;public Color(float r,float g,float b,float alpha){a=alpha;}}
    struct Color32 {public byte a;public Color32(byte r,byte g,byte b,byte alpha){a=alpha;}}
    struct Rect {public Rect(float x,float y,float w,float h){}}
    enum TextureFormat {RGBA32}
    enum TextureWrapMode {Clamp}
    enum SpriteMeshType {FullRect}
    class Texture2D:Object {
        public TextureWrapMode wrapMode;
        public Color32[] pixels;
        public Texture2D(int w,int h,TextureFormat format,bool mipmaps){}
        public void SetPixels32(Color32[] value){pixels=value;}
        public void Apply(bool mipmaps,bool release){}
    }
    class Sprite:Object {
        public Texture2D texture;
        public static Sprite Create(Texture2D t,Rect r,Vector2 p,float scale,uint extrude,SpriteMeshType type,Vector4 border){
            return new Sprite{texture=t};
        }
    }
    enum KeyCode {None,F,G,Mouse0=323,Mouse1=324,Mouse2=325,Mouse3=326,Mouse4=327}
    static class Time {public static float unscaledTime=10;public static int frameCount=1;}
    static class Mathf {
        public static float Max(float a,float b){return Math.Max(a,b);}
        public static float Sqrt(float x){return (float)Math.Sqrt(x);}
        public static float Clamp01(float x){return Math.Max(0,Math.Min(1,x));}
    }
}
namespace UnityEngine.UI {
    class Image:Component {
        public enum Type {Simple,Sliced}
        public Type type;
        public Sprite sprite;
        public Color color;
        public bool raycastTarget=true;
    }
}
namespace UnityEngine.EventSystems {
    class EventSystem:Object {
        public static EventSystem current;
        public GameObject currentSelectedGameObject;
        public bool pointerOver;
        public bool IsPointerOverGameObject(){return pointerOver;}
    }
}
namespace TMPro {
    enum TextAlignmentOptions {Center}
    enum TextWrappingModes {Normal,NoWrap}
    class TMP_Text:Component {
        public RectTransform rectTransform {get{return (RectTransform)transform;}}
        public string font="",written="";
        public int writes;
        public string text {get{return written;} set{written=value;writes++;}}
        public bool raycastTarget=true,richText,enableAutoSizing;
        public float fontSize;
        public float preferredWidth {get{return written.Length*8;}}
        public TextAlignmentOptions alignment;
        public TextWrappingModes textWrappingMode;
    }
    class TMP_InputField:Component {public bool isFocused;}
}

static class Utils {
    public static string GetPrefabName(GameObject target){return target.name;}
    public static float DistanceXZ(Vector3 a,Vector3 b){
        return (float)Math.Sqrt((a.x-b.x)*(a.x-b.x)+(a.z-b.z)*(a.z-b.z));
    }
}
struct ZDOID:IComparable<ZDOID> {
    public int id;
    public int CompareTo(ZDOID other){return id.CompareTo(other.id);}
}
static class ZDOVars {public const int s_inUse=1,s_cheatedQueued=2;}
class ZDO {
    public ZDOID m_uid;
    public long owner=1;
    public int busy;
    public uint DataRevision=1;
    public int GetPrefab(){return 500+m_uid.id;}
    public int GetInt(int key,int missing){return busy;}
    public bool GetBool(int key,bool missing){return missing;}
    public long GetOwner(){return owner;}
    public void SetOwner(long value){owner=value;}
}
class ZDOMan {
    public static ZDOMan instance=new ZDOMan();
    public long sentTo;
    public void ForceSendZDO(long peer,ZDOID id){sentTo=peer;}
}
class ZNetView:Component {
    public ZDO data=new ZDO();
    public readonly Dictionary<string,Action<long>> handlers=new Dictionary<string,Action<long>>();
    public readonly List<string> requests=new List<string>();
    public bool IsValid(){return data!=null;}
    public bool IsOwner(){return data.owner==1;}
    public bool HasOwner(){return data.owner!=0;}
    public ZDO GetZDO(){return data;}
    public void Register(string id,Action<long> callback){handlers.Add(id,callback);}
    public void InvokeRPC(string id){requests.Add(id);}
}
class ZNetScene:Component {public static ZNetScene instance;}
class ZNet:Component {}
class Piece:Component {
    public long creator=1;
    public long GetCreator(){return creator;}
    public bool IsPlacedByPlayer(){return creator!=0;}
}
class CraftingStation:Component {
    static List<CraftingStation> m_allStations=new List<CraftingStation>();
    public string m_name="";
    public float GetStationBuildRange(){return 20;}
    public bool InUseDistance(Player player){return false;}
}
class PrivateArea:Component {
    static List<PrivateArea> m_allAreas=new List<PrivateArea>();
    public float m_radius=100;
    public static bool open=true;
    public static List<PrivateArea> All {get{return m_allAreas;}}
    public static bool CheckAccess(Vector3 at,float radius,bool flash,bool ward){return open;}
    bool IsEnabled(){return true;}
    bool IsPermitted(long id){return open;}
}
interface Interactable {}
class Switch:Component,Interactable {}
class ShipControlls:Component {public bool HaveValidUser(){return false;}}
class Ship:Component {public ShipControlls m_shipControlls;}
class Vagon:Component,Interactable {public Container m_container;public bool InUse(){return false;}}
class Fireplace:Component {}
class Smelter:Component {
    ZNetView m_nview=null;
    public class Conversion {public ItemDrop m_from;}
    public Switch m_addOreSwitch,m_addWoodSwitch;
    public ItemDrop m_fuelItem;
    public List<Conversion> m_conversion=new List<Conversion>();
    public ZNetView View(){return m_nview;}
}
class Container:Component,Interactable {
    public enum PrivacySetting {Private,Public}
    public PrivacySetting m_privacy=PrivacySetting.Public;
    public ZNetView m_rootObjectOverride;
    public Vagon m_wagon;
    public ZNetView m_nview;
    public Inventory bag=new Inventory(4,2);
    public bool open;
    public int loads;
    public Action onSync;
    bool m_loading=false;
    uint m_lastRevision=1;
    public void Loading(bool value){m_loading=value;}
    public bool IsInUse(){return open;}
    public Inventory GetInventory(){return bag;}
    bool CheckAccess(long id){return true;}
    void CheckForChanges(){loads++;if(!m_loading)m_lastRevision=m_nview.data.DataRevision;if(onSync!=null)onSync();}
}
struct Cell {public int x,y;}
class ItemDrop:Component {
    public class ItemData {
        public class SharedData {public string m_name;public int m_maxStackSize=50;}
        public SharedData m_shared;
        public GameObject m_dropPrefab=null;
        public int m_stack,m_quality=1,m_worldLevel;
        public bool m_equipped,m_cheated;
        public Cell m_gridPos;
        public bool IsSameType(Item other){return m_shared.m_name==other.m_shared.m_name;}
        public Item Part(int count,Cell at){
            var copy=(Item)MemberwiseClone();
            copy.m_stack=count;copy.m_gridPos=at;copy.m_equipped=false;
            return copy;
        }
    }
}
class Inventory {
    readonly int width,height;
    readonly List<Item> items=new List<Item>();
    public Action m_onChanged;
    public Inventory(int w,int h){width=w;height=h;}
    public int GetWidth(){return width;}
    public int GetHeight(){return height;}
    public Item GetItemAt(int x,int y){return items.FirstOrDefault(i=>i.m_gridPos.x==x && i.m_gridPos.y==y);}
    public List<Item> GetAllItems(){return items;}
    public int GetEmptySlots(){return width*height-items.Count;}
    public bool ContainsItem(Item item){return items.Contains(item);}
    public bool ContainsItemByName(string name){return items.Any(i=>i.m_shared.m_name==name);}
    public int CountItems(string name,int quality=-1,bool world=true){
        return items.Where(i=>name==null || i.m_shared.m_name==name).Sum(i=>i.m_stack);
    }
    public Item Put(string name,int count,int x=0,int y=1){
        var item=new Item{m_shared=new Item.SharedData{m_name=name},m_stack=count,m_gridPos=new Cell{x=x,y=y}};
        items.Add(item);
        return item;
    }
    void Debit(Item item,int count){
        item.m_stack-=count;
        if(item.m_stack<=0)items.Remove(item);
        if(m_onChanged!=null)m_onChanged();
    }
    // Match vanilla MoveItemToThis: AddItem invokes m_onChanged BEFORE removing from source.
    public void MoveItemToThis(Inventory from,Item item){
        int moved=0;
        foreach(var stack in items.Where(s=>s.IsSameType(item) && s.m_quality==item.m_quality)){
            int room=Math.Min(item.m_stack-moved,stack.m_shared.m_maxStackSize-stack.m_stack);
            if(room<=0) continue;
            stack.m_stack+=room;stack.m_cheated|=item.m_cheated;moved+=room;
        }
        int rest=item.m_stack-moved;
        if(rest>0){
            items.Add(item.Part(rest,NextFree()));
            moved+=rest;
        }
        if(moved>0 && m_onChanged!=null) m_onChanged();
        if(moved>0) from.Debit(item,moved);
    }
    Cell NextFree(){
        for(int y=0;y<height;y++)
            for(int x=0;x<width;x++)
                if(GetItemAt(x,y)==null)return new Cell{x=x,y=y};
        return new Cell{x=-1,y=-1};
    }
    public bool MoveItemToThis(Inventory from,Item item,int count,int x,int y){
        var existing=GetItemAt(x,y);
        if(existing!=null) existing.m_stack+=count;
        else items.Add(item.Part(count,new Cell{x=x,y=y}));
        if(m_onChanged!=null) m_onChanged();
        from.Debit(item,count);
        return true;
    }
}
class Character:Component {}
class Humanoid:Character {
    protected Item m_hiddenLeftItem,m_hiddenRightItem;
    public Inventory bag=new Inventory(8,6);
    public Inventory GetInventory(){return bag;}
}
class MessageHud {public enum MessageType {TopLeft}}
class Player:Humanoid {
    public static Player m_localPlayer;
    public static readonly List<Player> all=new List<Player>();
    public static List<Player> GetAllPlayers(){return all;}
    public float m_maxInteractDistance=5;
    public bool dead,cutscene,teleporting;
    public Item queued;
    public readonly List<string> messages=new List<string>();
    public void Sheath(Item left,Item right){m_hiddenLeftItem=left;m_hiddenRightItem=right;}
    public bool IsEquipActionQueued(Item item){return ReferenceEquals(queued,item);}
    public bool IsDead(){return dead;}
    public bool InCutscene(){return cutscene;}
    public bool IsTeleporting(){return teleporting;}
    public bool InAttack(){return false;}
    public bool InDodge(){return false;}
    public long GetPlayerID(){return 9;}
    public GameObject GetHoverObject(){return null;}
    public CraftingStation GetCurrentCraftingStation(){return null;}
    public void Message(MessageHud.MessageType type,string text){messages.Add(text);}
}
class Chat:Component {
    public static Chat instance;
    public bool visible,focused,throwFocus;
    public bool IsChatDialogWindowVisible(){return visible;}
    public bool HasFocus(){if(throwFocus)throw new InvalidOperationException();return focused;}
}
static class Console {
    public static bool visible;
    public static bool IsVisible(){return visible;}
}
static class TextInput {public static bool visible;public static bool IsVisible(){return visible;}}
static class Menu {public static bool visible;public static bool IsVisible(){return visible;}}
class TextViewer:Component {public static TextViewer instance;public bool visible;public bool IsVisible(){return visible;}}
static class UnifiedPopup {public static bool visible;public static bool IsVisible(){return visible;}}
static class GameCamera {public static bool freeFly;public static bool InFreeFly(){return freeFly;}}
static class Minimap {public static bool open;public static bool IsOpen(){return open;}}
static class Hud {public static bool radial;public static bool InRadial(){return radial;}}
class VariantDialog:Component {}
class SplitDialog:Component {public bool IsActive {get;set;}}
class InventoryGrid:Component {
    public int guiUpdates;
    public bool throwOnGui;
    void UpdateGui(Player player,Item drag){if(throwOnGui)throw new InvalidOperationException();guiUpdates++;}
}
class InventoryGui:Component {
    public static InventoryGui instance;
    public static bool visible=true;
    public static bool IsVisible(){return visible;}
    public Transform m_inventoryRoot;
    public TMP_Text m_weight;
    public SplitDialog m_splitDialog=new SplitDialog();
    public VariantDialog m_variantDialog;
    public InventoryGrid m_playerGrid=new InventoryGrid();
    public bool IsSkillsPanelOpen {get;set;}
    public bool IsTrophisPanelOpen {get;set;}
    public bool IsAchievementsPanelOpen {get;set;}
    public bool IsTextPanelOpen {get;set;}
    public Item dragged;
    public int craftUpdates;
    void UpdateCraftingPanel(bool focus){craftUpdates++;}
    void SetupDragItem(Item item,Inventory bag,int count){dragged=item;}
}
static class ZInput {public static bool pressed;public static bool GetKeyDown(KeyCode key,bool log){return pressed;}}
static class Game {public static int m_worldLevel=0;}

namespace ValheimQoL {
    static class Plugin {
        public class Logger {public int errors;public void LogError(object value){errors++;}}
        public static Logger Log=new Logger();
        public static bool ChestBuilding,ChestCrafting,ChestPlanting,InventoryDeposit=true;
        public static float InventoryDepositRange=20;
        public static KeyCode DepositKey=KeyCode.F;
        public static bool CameraInputAllowed(){return true;}
    }
    static class BuildCamera {public static bool Active=false;}
    static class FeatureHandshake {public static bool CompatibleWorld=true;}
    static class SlotBags {public static bool dedicated=true;public static bool Active(Inventory bag){return dedicated;}}
    static class MachineFill {public static int Load(Inventory bag,Smelter machine,Switch input,ZNetView view){return 0;}}
    class BuildPayment {public bool Uses(Inventory bag){return false;}}
    static class BuildFromChests {
        public static int invalidated;
        public static void Invalidate(){invalidated++;}
        public static void ClearWorld(){}
    }
    static class CraftFromChests {public static void Invalidate(){}}
    static class Diagnostics {
        public static readonly List<string> events=new List<string>();
        public static void Event(DiagEvent code,int a=0,int b=0,int c=0,int d=0){
            events.Add(code+":"+a+","+b+","+c+","+d);
        }
        public static bool Allows(DiagEvent code){return true;}
        public static void Count(DiagEvent code,int n=1){}
        public static long StartTimer(){return 1;}
        public static void Elapsed(DiagEvent code,long start){}
    }

    public static class InventoryDepositTests {
        const string Rpc="ValheimQoL.DepositNearbyAccess";
        static readonly Type Feature=typeof(InventoryDeposit),Access=typeof(BuildChests);
        static InventoryGui gui;
        static Player player;
        static int assertions,ids;

        static void Check(bool ok,string label){
            if(!ok)throw new Exception(label+" ["+string.Join(" ",Diagnostics.events)+"] ["+
                string.Join(" | ",player.messages)+"] ["+Text()+"]");
            assertions++;
        }
        static object Call(Type type,string name,params object[] args){
            try{return AccessTools.Method(type,name).Invoke(null,args);}
            catch(TargetInvocationException error){throw error.InnerException;}
        }
        static GameObject Root(){return (GameObject)AccessTools.Field(typeof(DepositHint),"root").GetValue(null);}
        static TMP_Text Label(){return (TMP_Text)AccessTools.Field(typeof(DepositHint),"label").GetValue(null);}
        static string Text(){return Shown()?Label().text:"hidden";}
        static bool Shown(){return Root() && Root().activeSelf;}
        static void Frame(float seconds=0.02f,bool press=false,int shownFrames=5,bool splitting=false,
            float craftTimer=-1f,Container openChest=null,bool? wasBlocked=null,Item dragItem=null){
            Time.unscaledTime+=seconds;
            ZInput.pressed=press;
            bool blocked;
            if(wasBlocked.HasValue) blocked=wasBlocked.Value;
            else{
                var before=new object[]{gui,splitting,craftTimer,dragItem,false};
                AccessTools.Method(Feature,"BeforeUpdate").Invoke(null,before);
                blocked=(bool)before[4];
            }
            Call(Feature,"Tick",gui,shownFrames,splitting,craftTimer,openChest,dragItem,blocked);
            ZInput.pressed=false;
        }
        static void Press(){Frame(0.02f,true);}
        static void Said(string text){
            Check(player.messages.Count==1 && player.messages[0]==text,"message: "+text);
            player.messages.Clear();
        }
        static void Logged(string record){
            Check(Diagnostics.events.Contains(record),"event "+record);
            Diagnostics.events.Clear();
        }
        static Container Chest(float x,string stock=null,int count=1,long owner=1,string prefab="piece_chest_wood"){
            var target=new GameObject(prefab);
            target.transform.position.x=x;
            var view=target.AddComponent<ZNetView>();
            view.data.m_uid.id=++ids;
            view.data.owner=owner;
            var chest=target.AddComponent<Container>();
            chest.m_nview=view;
            if(stock!=null)chest.bag.Put(stock,count,0,0);
            Call(Access,"Register",chest,view,target.AddComponent<Piece>());
            return chest;
        }
        static Player Person(long owner){
            var body=new GameObject("Player");
            body.AddComponent<ZNetView>().data.owner=owner;
            var person=body.AddComponent<Player>();
            Player.all.Add(person);
            return person;
        }
        static int Wood(Container chest){return chest.bag.CountItems("Wood");}
        static void Fresh(bool open=true){
            Call(Feature,"EndSession");
            BuildChests.ClearWorld();
            Player.all.Clear();
            player=Player.m_localPlayer=Person(1);
            gui=InventoryGui.instance=new GameObject("Gui").AddComponent<InventoryGui>();
            gui.m_inventoryRoot=new GameObject("root").transform;
            var weight=new GameObject("weight");
            weight.layer=5;
            weight.AddComponent<RectTransform>();
            gui.m_weight=weight.AddComponent<TMP_Text>();
            gui.m_weight.font="Averia";
            GameCamera.freeFly=Minimap.open=Hud.radial=false;
            Diagnostics.events.Clear();
            if(open) Frame(0.02f);
        }

        static void FirstOpenGuard(){
            Fresh(false);
            Chest(3,"Wood");player.bag.Put("Wood",5);
            // Vanilla initializes m_shownFrames=9999; local openFrames still gates frame 1.
            Frame(0.02f,true,9999);
            Check(player.messages.Count==0 && Diagnostics.events.Count==0,"first opening frame gated even when shownFrames=9999");
            Frame(0.02f,true,9999);
            Said("Deposited 5 items into 1 chest");
            Logged("InventoryDeposit:5,1,0,0");
            Call(Feature,"Close");
            player.bag.Put("Wood",3);
            Frame(0.02f,true,5);
            Check(player.messages.Count==0,"reopen frame 1 gated");
            Frame(0.02f,true,5);
            Said("Deposited 3 items into 1 chest");
            Logged("InventoryDeposit:3,1,0,0");
        }

        static void HintLayout(){
            Fresh(false);Frame();
            Check(!Root(),"no prompt object away from base");
            Chest(3);Frame(0.3f);
            Check(Text()=="[<color=yellow><b>F</b></color>] Deposit Nearby (1 chest)","singular prompt");
            var area=(RectTransform)Root().transform;
            Check(area.parent==gui.m_inventoryRoot && area.anchorMin.x==0.5f && area.anchorMin.y==0 && area.anchorMax.x==0.5f &&
                area.anchorMax.y==0 && area.pivot.x==0.5f && area.pivot.y==0 && area.anchoredPosition.x==0 &&
                area.anchoredPosition.y==83 && area.sizeDelta.y==26 && area.sizeDelta.x>26 && Root().layer==5,
                "bottom center anchoring between KeyHints (80) and Adrenaline (111.3)");
            var image=Root().GetComponent<Image>();
            var pixels=image.sprite.texture.pixels;
            Check(!image.raycastTarget && image.color.a>0 && image.color.a<1 && image.type==Image.Type.Sliced &&
                pixels[0].a==0 && pixels[13*26+13].a==255,"translucent pill");
            Check(!Label().raycastTarget && Label().font=="Averia" && Label().transform.parent==area,"cloned vanilla label");
            Chest(4);Chest(25);Frame(0.1f);
            Check(Text().Contains("1 chest)"),"scan throttled");
            int writes=Label().writes;
            Frame(0.2f);
            Check(Text().Contains("(2 chests)") && Label().writes==writes+1,"plural prompt within range");
            Frame(0.3f);
            Check(Label().writes==writes+1,"unchanged text not rewritten");
            Plugin.DepositKey=KeyCode.G;Frame();
            Check(Text().StartsWith("[<color=yellow><b>G</b>"),"key change");
            Plugin.DepositKey=KeyCode.F;
            player.transform.position.x=500;Frame(0.3f);
            Check(!Shown(),"prompt hidden without chests");
        }
        static void Suppressed(string label,Action<bool> set){
            set(true);Press();
            Check(!Shown() && player.messages.Count==0 && Diagnostics.events.Count==0,"suppressed by "+label);
            set(false);Frame(0.3f);
            Check(Shown(),"restored after "+label);
        }
        static void HintSuppression(){
            Fresh();Chest(3,"Wood");player.bag.Put("Wood",5);Frame();
            Suppressed("skills",on=>gui.IsSkillsPanelOpen=on);
            Suppressed("trophies",on=>gui.IsTrophisPanelOpen=on);
            Suppressed("achievements",on=>gui.IsAchievementsPanelOpen=on);
            Suppressed("texts",on=>gui.IsTextPanelOpen=on);
            Suppressed("split dialog",on=>gui.m_splitDialog.IsActive=on);
            gui.m_variantDialog=new GameObject("variant").AddComponent<VariantDialog>();
            gui.m_variantDialog.gameObject.SetActive(false);
            Suppressed("variant dialog",on=>gui.m_variantDialog.gameObject.SetActive(on));
            Chat.instance=new Chat{visible=true};
            Frame();Check(Shown(),"visible chat log without focus does not block");
            Suppressed("chat focus",on=>Chat.instance.focused=on);
            Chat.instance=null;
            Suppressed("console",on=>global::Console.visible=on);
            Suppressed("text input",on=>TextInput.visible=on);
            Suppressed("menu",on=>Menu.visible=on);
            TextViewer.instance=new TextViewer();
            Suppressed("text viewer",on=>TextViewer.instance.visible=on);
            TextViewer.instance=null;
            Suppressed("unified popup",on=>UnifiedPopup.visible=on);
            Suppressed("freefly",on=>GameCamera.freeFly=on);
            Suppressed("minimap",on=>Minimap.open=on);
            Suppressed("radial hud",on=>Hud.radial=on);
            OverlayEdgeSuppression();
        }
        static void OverlayEdgeSuppression(){
            EventSystem.current=new EventSystem();
            Frame();Check(Shown(),"nothing selected");
            var box=EventSystem.current.currentSelectedGameObject=new GameObject();
            Frame();Check(Shown(),"button selected");
            var field=box.AddComponent<TMP_InputField>();
            Suppressed("focused field",on=>field.isFocused=on);
            EventSystem.current=null;
            // Primary mouse buttons Mouse0..Mouse2 suppress prompt & trigger; side Mouse3 works.
            foreach(var badMouse in new[]{KeyCode.Mouse0,KeyCode.Mouse1,KeyCode.Mouse2}){
                Plugin.DepositKey=badMouse;Press();
                Check(!Shown() && player.messages.Count==0,"primary mouse binding unsupported");
            }
            Plugin.DepositKey=KeyCode.Mouse3;Frame();Frame();
            Press();Said("Deposited 5 items into 1 chest");Logged("InventoryDeposit:5,1,0,0");player.bag.Put("Wood",5);
            Plugin.DepositKey=KeyCode.F;
            Suppressed("config",on=>Plugin.InventoryDeposit=!on);
            Suppressed("no key",on=>Plugin.DepositKey=on?KeyCode.None:KeyCode.F);
            Suppressed("handshake",on=>FeatureHandshake.CompatibleWorld=!on);
            Suppressed("closed inventory",on=>InventoryGui.visible=!on);
            Suppressed("death",on=>player.dead=on);
            Suppressed("cutscene",on=>player.cutscene=on);
            Suppressed("teleport",on=>player.teleporting=on);
            // Active split drag suppresses; stale m_isSplitDropping after right-click cancel (null dragItem) does NOT.
            var activeDrag=player.bag.GetAllItems()[0];
            Frame(0.02f,true,5,true,-1f,null,null,activeDrag);
            Check(!Shown() && player.messages.Count==0,"active split drop");
            Frame(0.02f,true,5,true,-1f,null,null,null);
            Said("Deposited 5 items into 1 chest");Logged("InventoryDeposit:5,1,0,0");player.bag.Put("Wood",5);
            Frame(0.02f,true,5,false,0.2f);
            Check(!Shown() && player.messages.Count==0,"active crafting timer");
            Frame(0.02f,true,5,false,-1f,null,true);
            Check(player.messages.Count==0,"escape-dismissed overlay blocks same-frame trigger");
            Frame(0.02f,true,1);
            Check(!Shown() && player.messages.Count==0,"first shown frame gated");
            Player.m_localPlayer=null;Frame();
            Check(!Shown(),"no local player");
            Player.m_localPlayer=player;
        }
        static void Teardown(){
            Fresh(false);Chest(3);Frame();
            Call(Feature,"Close");
            Check(!Shown() && Root(),"Hide keeps the prompt for reuse");
            Frame();Check(Shown(),"reopened without waiting for a scan");
            var old=Root();
            Call(Feature,"OnGuiDestroy",new InventoryGui());
            Check(Shown(),"stale gui ignored");
            Call(Feature,"OnGuiDestroy",gui);
            Check(!Root() && !old,"gui destroyed");
            Frame();Check(Shown() && Root()!=old,"prompt recreated");
            Call(Feature,"EndSession");
            Check(!Root(),"session ended");
        }

        static void ImmediateOrder(){
            Fresh();
            var far=Chest(18,"Wood",1);
            var tie=Chest(-6,"Wood",40);var near=Chest(6,"Wood",40);
            foreach(var chest in new[]{far,tie,near})chest.bag=Full(Wood(chest));
            var carried=player.bag.Put("Wood",15);
            gui.dragged=carried;
            int invalidated=BuildFromChests.invalidated;
            Press();
            Check(Wood(tie)==50 && Wood(near)==45 && Wood(far)==1,"closest first, then lowest id");
            Check(gui.dragged==null && gui.m_playerGrid.guiUpdates==1 && gui.craftUpdates==1 &&
                BuildFromChests.invalidated>invalidated,"grid refreshed directly without UpdateGamepad and drag released");
            Said("Deposited 15 items into 2 chests");
            Logged("InventoryDeposit:15,2,0,0");
            Chest(1,"Coin");player.bag.Put("Coin",1);Press();
            Said("Deposited 1 item into 1 chest");
            player.bag.Put("Coin",1);player.transform.position.x=18;
            Press();Said("Deposited 1 item into 1 chest");
            player.bag.Put("Wood",2);player.transform.position.x=0;
            far.transform.position.y=300;Press();
            Said("Deposited 2 items into 1 chest");
            Check(Wood(near)==47,"beyond interaction distance");
        }
        static Inventory Full(int count){
            var bag=new Inventory(1,1);
            bag.Put("Wood",count,0,0);
            return bag;
        }
        static void Protection(){
            Fresh();
            var chest=Chest(2,"Wood",45);
            chest.bag.Put("AncientSeed",2,1,0);
            player.bag.Put("Wood",1,0,0);
            var worn=player.bag.Put("Wood",2);worn.m_equipped=true;
            var left=player.bag.Put("Wood",3);var right=player.bag.Put("Wood",4);
            player.Sheath(left,right);
            player.queued=player.bag.Put("Wood",5);
            player.bag.Put("Wood",6,0,4);player.bag.Put("Wood",7,0,5);
            Press();
            Said("No matching items for nearby chests");
            Logged("InventoryDeposit:0,0,0,0");
            Check(player.bag.CountItems("Wood")==28 && Wood(chest)==45 && gui.m_playerGrid.guiUpdates==0,"protected items stay");
            player.bag.Put("Wood",10);player.bag.Put("AncientSeed",3,1,2);player.bag.Put("Stone",8,2,2);
            Press();
            Said("Deposited 13 items into 1 chest");
            Check(Wood(chest)==55 && chest.bag.GetAllItems().Count==3 && chest.bag.CountItems("AncientSeed")==5 &&
                player.bag.CountItems("Stone")==8,"partial stack, new slot, seeds and unmatched items");
            // Free-slot generic MoveItemToThis follows vanilla conversion; full-grid path blocks cheated->clean merge.
            var freeChest=Chest(3,"Copper",10);
            player.bag.Put("Copper",4).m_cheated=true;
            Press();player.messages.Clear();
            Check(freeChest.bag.CountItems("Copper")==14 && freeChest.bag.GetAllItems()[0].m_cheated,"free-slot follows vanilla MoveItemToThis");
            chest.bag=Full(40);
            player.bag.Put("Wood",4).m_cheated=true;
            Press();player.messages.Clear();
            Check(Wood(chest)==40,"full-grid provenance never merged into a clean stack");
        }
        static void Eligible(){
            Fresh();
            player.bag.Put("Wood",5);
            Press();Said("No accessible chests nearby");
            Logged("InventoryDeposit:0,0,0,0");
            Chest(1,"Wood",1,1,"Cart");Chest(1,"Wood",1,1,"piece_pot1");Chest(1,"Wood",1,1,"piece_chest_private");
            var secret=Chest(1,"Wood");secret.m_privacy=Container.PrivacySetting.Private;
            var open=Chest(1,"Wood");open.open=true;
            var remote=Chest(1,"Wood");remote.m_nview.data.busy=1;
            Chest(1,"Wood").GetComponent<Piece>().creator=0;
            Chest(1,"Wood",1,0);
            Chest(1).bag=null;
            Chest(1,"Wood").m_nview.data=null;
            Chest(20.5f,"Wood");
            Press();Said("No accessible chests nearby");
            var edge=Chest(20,"Wood");
            var ward=new GameObject().AddComponent<PrivateArea>();
            PrivateArea.All.Add(ward);PrivateArea.open=false;
            Press();Said("No accessible chests nearby");
            PrivateArea.open=true;Press();
            Said("Deposited 5 items into 1 chest");
            Check(Wood(edge)==6,"inclusive range");
            PrivateArea.All.Clear();
            Check(BuildChests.NearbyInRange(null,20).Count==0,"no player");
        }

        static void Handoff(){
            Fresh();
            var mine=Chest(3,"Coin");
            var near=Chest(8,"Wood",1,2);var far=Chest(19,"Stone",1,2);
            player.bag.Put("Coin",4);player.bag.Put("Wood",30);player.bag.Put("Stone",20);player.bag.Put("Food",1);
            Press();
            Check(mine.bag.CountItems("Coin")==5 && player.messages.Count==0,"own chest filled at once");
            Check(Text()=="[<color=yellow><b>F</b></color>] Depositing... (1/3) \u00B7 Press F to cancel","pending prompt");
            Check(near.m_nview.requests.SequenceEqual(new[]{Rpc}) && far.m_nview.requests.Count==1 &&
                mine.m_nview.requests.Count==0,"dedicated request");
            Check(BuildIntent.Deposit.Keep(near.bag,1,2,Time.unscaledTime+1.9f) &&
                !BuildIntent.Current.Keep(near.bag,1,2,Time.unscaledTime),"deposit intent independent with 2s duration");
            Frame(0.1f);Check(near.m_nview.requests.Count==1,"request throttled");
            Frame(0.2f);Check(near.m_nview.requests.Count==2,"request repeated");
            near.m_nview.data.owner=1;near.m_nview.data.DataRevision=7;near.Loading(true);
            Frame();Check(Wood(near)==1,"waits for deserialization");
            near.Loading(false);gui.IsSkillsPanelOpen=true;
            Frame();Check(Wood(near)==1 && !Shown(),"paused behind a dialog");
            gui.IsSkillsPanelOpen=false;
            Frame();
            Check(Wood(near)==31 && near.loads==1 && Text().Contains("(2/3)"),"arrival refreshed and filled");
            Check(!BuildIntent.Deposit.Keep(near.bag,1,2,Time.unscaledTime) &&
                BuildIntent.Deposit.Keep(far.bag,1,2,Time.unscaledTime),"settled chest released immediately while far waits");
            far.m_nview.data.owner=1;Frame();
            Said("Deposited 54 items into 3 chests");
            Logged("InventoryDeposit:54,3,0,2");
            Check(!BuildIntent.Deposit.Keep(far.bag,1,2,Time.unscaledTime) && Text().Contains("3 chests"),"wave released");
            // Locally owned chest with bumped revision syncs synchronously without entering Pending.
            mine.m_nview.data.DataRevision=4;
            player.bag.Put("Coin",2);
            Press();
            Said("Deposited 2 items into 1 chest");
            Logged("InventoryDeposit:2,1,0,0");
            Check(mine.loads==1 && mine.bag.CountItems("Coin")==7,"owned stale chest synced immediately");
        }
        static void OpenContainerExcluded(){
            Fresh();
            var mine=Chest(2,"Wood",1,1);
            var other=Chest(4,"Wood",1,2);
            player.bag.Put("Wood",3);
            Frame(0.02f,true,5,false,-1f,mine);
            Check(Wood(mine)==1,"open chest excluded from scan");
            Frame(0.02f,false,5,false,-1f,other);
            Said("Nearby chests busy");
            Logged("InventoryDeposit:0,0,1,1");
        }
        static void Losses(){
            Fresh();
            var mine=Chest(1,"Wood");
            var lost=new[]{Chest(2,"Wood",1,2),Chest(3,"Wood",1,2),Chest(4,"Wood",1,2),Chest(5,"Wood",1,2)};
            player.bag.Put("Wood",5);player.bag.Put("Food",1);
            Press();
            lost[0].m_nview.data.busy=1;
            lost[1].m_nview.destroyed=true;
            Call(Access,"Forget",lost[2].m_nview);
            Frame();Check(Text().Contains("(4/5)"),"busy and destroyed chests dropped");
            player.transform.position.x=-16;
            Frame();
            Said("Deposited 5 items into 1 chest (4 busy)");
            Logged("InventoryDeposit:5,1,4,4");
            Check(Wood(mine)==6,"own chest kept");
            player.transform.position.x=0;
            // The backpack can run dry while later chests are still on their way.
            Fresh();
            var first=Chest(2,"Wood",1,2);var second=Chest(3,"Wood",1,2);
            player.bag.Put("Wood",5);Press();
            first.m_nview.data.owner=1;Frame();
            Said("Deposited 5 items into 1 chest");
            Logged("InventoryDeposit:5,1,0,2");
            Chest(1,"Wood");player.bag.Put("Wood",5);
            int requests=second.m_nview.requests.Count;
            Press();
            Said("Deposited 5 items into 1 chest");
            Check(second.m_nview.requests.Count==requests,"empty backpack requests nothing");
            Logged("InventoryDeposit:5,1,0,0");
        }
        static void AccessLostMidway(){
            Fresh();
            var chest=Chest(2,"Wood");
            player.bag.Put("Wood",5);player.bag.Put("Wood",6);
            chest.bag.m_onChanged=()=>chest.open=true;
            Press();
            Check(player.bag.CountItems("Wood")==6 && Wood(chest)==6,"transfer stops when access ends");
            Said("Deposited 5 items into 1 chest");
        }
        static void DeadlineAndSnapshot(){
            // Expired batch behind a dialog expires immediately and does NOT deposit late arrivals.
            Fresh();
            var slow=Chest(2,"Wood",1,2);
            player.bag.Put("Wood",2);
            Press();
            gui.IsSkillsPanelOpen=true;
            slow.m_nview.data.owner=1;
            player.bag.Put("Wood",3);
            Frame(2.5f);
            Said("Nearby chests busy");
            Logged("InventoryDeposit:0,0,1,1");
            gui.IsSkillsPanelOpen=false;
            Frame();
            Check(Wood(slow)==1 && player.bag.CountItems("Wood")==5,"expired batch never deposits late arrival");
            // Starting a craft cancels a pending deposit wave so crafted outputs stay in backpack.
            slow.m_nview.data.owner=2;
            Press();
            Frame(0.02f,false,5,false,0.2f);
            Check(Diagnostics.events.Contains("DepositCancelled:5,0,0,0"),"crafting cancels pending wave");
            Logged("InventoryDeposit:0,0,1,1");
            slow.m_nview.data.owner=1;
            Frame();
            Check(Wood(slow)==1,"cancelled wave ignores later arrival after craft");
            // Snapshot excludes newly acquired stacks AND newly merged quantity on existing stacks (B2).
            slow.m_nview.data.owner=2;
            player.bag.GetAllItems().Clear();
            var stack=player.bag.Put("Wood",2);
            Press();
            player.bag.Put("Wood",4);
            stack.m_stack+=4;
            slow.m_nview.data.owner=1;
            Frame();
            Said("Deposited 2 items into 1 chest");
            Logged("InventoryDeposit:2,1,0,1");
            Check(Wood(slow)==3 && stack.m_stack==4 && player.bag.CountItems("Wood")==8,"newly acquired stack and merged quantity untouched");
            // Capped move into an empty slot when chest stack is already full, and capped move when chest grid is full.
            Fresh();
            var fullStackChest=Chest(2,"Wood",50,2);
            var grown=player.bag.Put("Wood",2);
            Press();
            grown.m_stack=6;
            fullStackChest.m_nview.data.owner=1;
            Frame();
            Said("Deposited 2 items into 1 chest");
            Check(Wood(fullStackChest)==52 && fullStackChest.bag.GetAllItems().Count==2 && grown.m_stack==4,"capped move places exact snapshot amount in empty slot");
            Fresh();
            var fullGrid=Chest(2,"Wood",50,2);fullGrid.bag=Full(50);
            var grown2=player.bag.Put("Wood",2);
            Press();grown2.m_stack=6;fullGrid.m_nview.data.owner=1;
            Frame();
            Said("No matching items for nearby chests");
            Check(Wood(fullGrid)==50 && grown2.m_stack==6,"capped move stops cleanly on full grid");
            // Callback adding back to source stack cannot defeat snapshot budget across chests (M-D).
            Fresh();
            var cA=Chest(2,"Wood",49);cA.bag=Full(49);
            var cB=Chest(4,"Wood",1);
            var budget=player.bag.Put("Wood",2);
            cA.bag.m_onChanged=()=>budget.m_stack+=1;
            Press();
            Said("Deposited 2 items into 2 chests");
            Check(Wood(cA)==50 && Wood(cB)==2 && budget.m_stack==1,"committed transfer count prevents exceeding snapshot budget (M-D)");
        }
        static void Timeouts(){
            Fresh();
            var slow=Chest(2,"Wood",1,2);
            player.bag.Put("Wood",5);
            Press();Frame(1.9f);
            Check(player.messages.Count==0,"still waiting");
            Frame(0.1f);
            Said("Nearby chests busy");
            Check(Diagnostics.events.Any(e=>e.StartsWith("AccessTimeout:3,"+slow.m_nview.data.GetPrefab()+",20") && e.EndsWith(",1")),
                "remote timeout");
            Logged("InventoryDeposit:0,0,1,1");
            Chest(1,"Coin");
            Press();Frame(2.1f);
            Said("No matching items for nearby chests (1 busy)");
            Logged("InventoryDeposit:0,0,1,1");
            slow.m_nview.data.owner=1;slow.m_nview.data.DataRevision=9;slow.Loading(true);
            Press();Frame(2.1f);
            Check(Diagnostics.events.Any(e=>e.StartsWith("AccessTimeout:3,") && e.EndsWith(",2")),"stale timeout");
            player.messages.Clear();slow.Loading(false);
            // Invalidated ZDO (ResetZDO) on pending chest at expiry logs normal AccessTimeout instead of DepositFailure (B3).
            Fresh();
            var gone=Chest(2,"Wood",1,2);
            player.bag.Put("Wood",3);
            Press();
            gone.m_nview.data=null;
            Frame(2.1f);
            Said("Nearby chests busy");
            Check(Diagnostics.events.Any(e=>e.StartsWith("AccessTimeout:3,0,21") && e.EndsWith(",1")) &&
                !Diagnostics.events.Any(e=>e.StartsWith("DepositFailure:")),"invalidated pending view expires cleanly");
            Logged("InventoryDeposit:0,0,1,1");
        }
        static void Cancelled(){
            Fresh();
            var slow=Chest(2,"Wood",1,2);
            player.bag.Put("Wood",5);
            Press();Press();
            Said("Deposit cancelled");
            Check(Diagnostics.events.Contains("DepositCancelled:5,0,0,0"),"cancel reason logged");
            Logged("InventoryDeposit:0,0,1,1");
            slow.m_nview.data.owner=1;Frame();
            Check(Wood(slow)==1 && Text().Contains("Nearby") && !BuildIntent.Deposit.Keep(slow.bag,1,2,Time.unscaledTime),
                "late arrival ignored");
            slow.m_nview.data.owner=2;
            Chest(1,"Coin");player.bag.Put("Coin",3);
            Press();Press();Said("Deposited 3 items into 1 chest (1 busy)");
            foreach(var ending in new Action[]{()=>Call(Feature,"Close"),()=>Call(Feature,"OnGuiDestroy",gui),
                ()=>Call(Feature,"EndSession"),()=>{player.dead=true;Frame();player.dead=false;}}){
                Frame();Press();Diagnostics.events.Clear();ending();
                Check(!Shown() && player.messages.Count==0 && !BuildIntent.Deposit.Keep(slow.bag,1,2,Time.unscaledTime),"clean ending");
                Check(Diagnostics.events.Contains("DepositCancelled:5,0,0,0"),"ending cancel reason");
                Logged("InventoryDeposit:0,0,1,1");
            }
            player.bag.Put("Coin",2);Frame();Press();
            Player.m_localPlayer=null;Call(Feature,"Close");
            Check(player.messages.Count==0,"no message without a player");
            Player.m_localPlayer=player;
        }
        static void Faults(){
            // Destination callback throwing on FIRST transfer conserves items (zero duplication!) and refreshes grid.
            Fresh();
            var first=Chest(1,"Wood",1);
            player.bag.Put("Wood",3);
            int saved=0;
            first.bag.m_onChanged=()=>{ saved=Wood(first); throw new InvalidOperationException("save hook"); };
            int errors=Plugin.Log.errors;
            Press();Frame();Frame();
            Check(saved==4 && Wood(first)==4 && player.bag.CountItems("Wood")==0,"no item duplication on m_onChanged exception");
            Check(Plugin.Log.errors==errors+1 && !Shown() && gui.m_playerGrid.guiUpdates==1,"first-transfer fault logged once and refreshed");
            Check(!Diagnostics.events.Any(e=>e.StartsWith("InventoryDeposit:")),"no success summary after fault");
            Logged("DepositFailure:1,4,0,0");
            // Prefix respects pause and recovers afterward.
            Frame(5f);Check(Shown(),"recovered after pause");
            // Source callback throwing still persists mutated destination chest in finally (B1).
            Fresh();
            var dst=Chest(1,"Wood",1);
            player.bag.Put("Wood",3);
            int dstSaves=0;
            dst.bag.m_onChanged=()=>dstSaves++;
            player.bag.m_onChanged=()=>{ throw new InvalidOperationException("source hook"); };
            Press();
            Check(dstSaves==1 && Wood(dst)==4 && player.bag.CountItems("Wood")==0,"source callback exception still persists chest save (B1)");
            Logged("DepositFailure:1,4,0,0");
            player.bag.m_onChanged=null;
            FaultRecoveryEdges();
        }
        static void FaultRecoveryEdges(){
            // Refresh throwing inside AbortFault does not mask DepositFailure or escape Tick.
            Fresh();
            var slow=Chest(2,"Wood",1,2);
            player.bag.Put("Wood",5);
            Press();
            slow.m_nview.data.owner=1;
            gui.m_playerGrid.throwOnGui=true;
            int errors=Plugin.Log.errors;
            Frame();
            Check(Plugin.Log.errors==errors+1 && !BuildIntent.Deposit.Keep(slow.bag,1,2,Time.unscaledTime),"refresh fault caught safely");
            Logged("DepositFailure:1,4,0,0");
            gui.m_playerGrid.throwOnGui=false;
            // Prefix overlay fault fails closed without throwing out of BeforeUpdate.
            Frame(5f);
            Chat.instance=new Chat{throwFocus=true};
            var before=new object[]{gui,false,-1f,null,false};
            AccessTools.Method(Feature,"BeforeUpdate").Invoke(null,before);
            Check((bool)before[4],"prefix fails closed on overlay exception");
            Chat.instance=null;
            // Reentrant Close() inside m_onChanged during SettlePending reports accurate moved/updated and keeps hint hidden (B4).
            Fresh();
            var a=Chest(2,"Wood",1,2);var b=Chest(3,"Coin",1,2);
            player.bag.Put("Wood",5);player.bag.Put("Wood",4);player.bag.Put("Coin",2);
            Press();
            a.m_nview.data.owner=1;b.m_nview.data.owner=1;
            a.bag.m_onChanged=()=>Call(Feature,"Close");
            Frame();
            Check(Diagnostics.events.Contains("InventoryDeposit:5,1,1,2") &&
                Diagnostics.events.Contains("DepositCancelled:5,0,0,0") && !Shown() &&
                player.bag.CountItems("Wood")==4 && b.bag.CountItems("Coin")==1,
                "reentrant Close during Settle reports exact totals and stays hidden (B4)");
            a.bag.m_onChanged=null;player.messages.Clear();Diagnostics.events.Clear();
            // Reentrant Close() when the ONLY pending chest completes emits exact Finish (0 skipped) and stays hidden.
            Fresh();
            var solo=Chest(2,"Wood",1,2);
            player.bag.Put("Wood",2);
            Press();
            solo.m_nview.data.owner=1;
            solo.bag.m_onChanged=()=>Call(Feature,"Close");
            Frame();
            Check(Diagnostics.events.Contains("InventoryDeposit:2,1,0,1") && !Shown() && Wood(solo)==3,
                "reentrant Close on final pending chest records accurate completion (B4)");
            solo.bag.m_onChanged=null;player.messages.Clear();Diagnostics.events.Clear();
            // Reentrant Close() during Begin reports moved items accurately, halts further chests, and stays hidden.
            var c=Chest(1,"Stone",1,1);var d=Chest(4,"Stone",1,1);
            player.bag.Put("Stone",3);
            c.bag.m_onChanged=()=>Call(Feature,"Close");
            Frame();Press();
            Check(Diagnostics.events.Contains("InventoryDeposit:3,1,0,0") && !Shown() && d.bag.CountItems("Stone")==1,
                "reentrant Close during Begin halts cleanly with accurate summary (B4)");
            // Reentrant Close() during chest synchronization (CheckForChanges) cancels cleanly without DepositFailure (M-E).
            Fresh();
            var syncChest=Chest(2,"Wood",1,2);
            player.bag.Put("Wood",3);
            Press();
            syncChest.m_nview.data.owner=1;
            syncChest.m_nview.data.DataRevision=9;
            syncChest.onSync=()=>Call(Feature,"Close");
            Frame();
            Check(Diagnostics.events.Contains("DepositCancelled:5,0,0,0") &&
                Diagnostics.events.Contains("InventoryDeposit:0,0,1,1") &&
                !Diagnostics.events.Any(e=>e.StartsWith("DepositFailure:")) && !Shown() && Wood(syncChest)==1,
                "reentrant Close during CheckForChanges never triggers DepositFailure (M-E)");
        }

        static void Denied(Container chest,long sender,int reason,string label){
            var view=chest.m_nview;
            Diagnostics.events.Clear();
            view.handlers[Rpc](sender);
            Check(view.data.owner==1,label);
            Logged("AccessDenied:3,"+reason+","+view.data.GetPrefab()+",1");
        }
        static void Grants(){
            Fresh();
            var guest=Person(2);
            var chest=Chest(0,"Wood");
            var view=chest.m_nview;
            Check(view.handlers.Count==1,"registered with every material feature off");
            Denied(chest,0,1,"missing sender");
            Denied(chest,77,1,"unknown sender");
            FeatureHandshake.CompatibleWorld=false;Denied(chest,2,1,"incompatible");FeatureHandshake.CompatibleWorld=true;
            guest.transform.position.x=40.1f;Denied(chest,2,4,"out of range");
            guest.transform.position.x=40;
            view.data.busy=1;Denied(chest,2,2,"replicated use");view.data.busy=0;
            chest.open=true;Denied(chest,2,2,"local use");chest.open=false;
            chest.m_privacy=Container.PrivacySetting.Private;Denied(chest,2,5,"private");
            chest.m_privacy=Container.PrivacySetting.Public;
            var piece=chest.GetComponent<Piece>();
            piece.creator=0;Denied(chest,2,6,"world chest");piece.creator=1;
            PrivateArea.All.Add(new GameObject().AddComponent<PrivateArea>());PrivateArea.open=false;
            Denied(chest,2,5,"ward");
            PrivateArea.open=true;
            chest.Loading(true);Denied(chest,2,3,"loading");chest.Loading(false);
            BuildIntent.Current.Begin(Time.unscaledTime);BuildIntent.Current.Include(chest.bag);
            Denied(chest,2,3,"reserved by build intent");
            BuildChests.EndIntent();
            BuildIntent.Deposit.Begin(Time.unscaledTime);BuildIntent.Deposit.Include(chest.bag);
            Denied(chest,2,3,"reserved by deposit intent");
            BuildIntent.Deposit.Clear();
            view.handlers[Rpc](2);
            Check(view.data.owner==2 && ZDOMan.instance.sentTo==2,"handoff at 40 m");
            PrivateArea.All.Clear();
        }
        public static void Run(){
            Fresh();
            FirstOpenGuard();
            HintLayout();
            HintSuppression();
            Teardown();
            ImmediateOrder();
            Protection();
            Eligible();
            Handoff();
            OpenContainerExcluded();
            Losses();
            AccessLostMidway();
            DeadlineAndSnapshot();
            Timeouts();
            Cancelled();
            Faults();
            Grants();
            System.Console.WriteLine("Verified nearby inventory deposit "+assertions+" assertions.");
        }
    }
}
'@

function Assert-GuiMember([object]$Gui, [string]$Signature) {
    $members=@($Gui.Methods)+@($Gui.Fields)
    if (@($members | Where-Object FullName -eq $Signature).Count -ne 1) { throw "Review $Signature" }
}

# The doubles assume these private members. Fail if an update changes them.
function Test-VanillaInventoryGui([object]$Module) {
    $gui=$Module.GetType('InventoryGui')
    foreach ($signature in 'System.Void InventoryGui::UpdateCraftingPanel(System.Boolean)',
        'System.Void InventoryGui::SetupDragItem(ItemDrop/ItemData,Inventory,System.Int32)',
        'System.Int32 InventoryGui::m_shownFrames',
        'System.Boolean InventoryGui::m_isSplitDropping',
        'System.Single InventoryGui::m_craftTimer',
        'Container InventoryGui::m_currentContainer',
        'VariantDialog InventoryGui::m_variantDialog',
        'InventoryGrid InventoryGui::m_playerGrid',
        'ItemDrop/ItemData InventoryGui::m_dragItem',
        'UnityEngine.Transform InventoryGui::m_inventoryRoot',
        'TMPro.TMP_Text InventoryGui::m_weight') { Assert-GuiMember $gui $signature }
    Assert-GuiMember ($Module.GetType('InventoryGrid')) 'System.Void InventoryGrid::UpdateGui(Player,ItemDrop/ItemData)'
    $hide=($gui.Methods | Where-Object Name -eq 'Hide').Body.Instructions
    $reset=@($hide | Where-Object { $_.OpCode.Name -eq 'stfld' -and $_.Operand.Name -eq 'm_shownFrames' })
    if ($reset.Count -ne 1 -or $reset[0].Previous.OpCode.Name -ne 'ldc.i4.0') { throw 'Review how Hide marks the inventory closed' }
}

$core="$(Get-ValheimDir)\BepInEx\core"
foreach ($dll in 'Mono.Cecil','MonoMod.Utils','0Harmony') { $null=Import-TestAssembly "$core\$dll.dll" }
$stream=[IO.MemoryStream]::new([IO.File]::ReadAllBytes("$(Get-ValheimDir)\valheim_Data\Managed\assembly_valheim.dll"))
Test-VanillaInventoryGui ([Mono.Cecil.AssemblyDefinition]::ReadAssembly($stream).MainModule)

$doubles=Join-Path $env:TEMP "InventoryDeposit-$([guid]::NewGuid().ToString('N')).cs"
$sources='InventoryDeposit','BuildChests','QuickDeposit','DiagRecord' | ForEach-Object { "$PSScriptRoot\..\src\$_.cs" }
$files=@($doubles)+(Resolve-Path $sources).Path
[IO.File]::WriteAllText($doubles,$source)
try {
    if (Test-Path Function:\Import-CoveredFixture) {
        Import-CoveredFixture -Files $files -References "/reference:$core\0Harmony.dll",'/nowarn:0649'
    }
    else { Add-Type -Path $files -ReferencedAssemblies 'System.Core',"$core\0Harmony.dll" -IgnoreWarnings }
}
finally { Remove-Item -LiteralPath $doubles }
[ValheimQoL.InventoryDepositTests]::Run()
